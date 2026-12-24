using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Akaire.Api;
using Jellyfin.Plugin.Akaire.Configuration;
using Jellyfin.Plugin.Akaire.Mapping;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Akaire;

/// <summary>
/// Jellyfin's subtitle search answered from akaire: the item's ids become MAL entries and episodes
/// (<see cref="Resolver"/>), and each public release of them one subtitle.
/// </summary>
public class AkaireSubtitleProvider : ISubtitleProvider
{
    /// <summary>ISO 639-2, as Jellyfin names subtitle languages.</summary>
    public const string Language = "ukr";

    private readonly IHttpClientFactory _http;
    private readonly ILibraryManager _library;
    private readonly Datasets _datasets;
    private readonly ILogger<AkaireSubtitleProvider> _logger;

    public AkaireSubtitleProvider(IHttpClientFactory http, ILibraryManager library, Datasets datasets, ILogger<AkaireSubtitleProvider> logger)
    {
        _http = http;
        _library = library;
        _datasets = datasets;
        _logger = logger;
    }

    public string Name => "akaire";

    public IEnumerable<VideoContentType> SupportedMediaTypes => new[] { VideoContentType.Episode, VideoContentType.Movie };

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        if (!IsUkrainian(request))
        {
            return Array.Empty<RemoteSubtitleInfo>();
        }

        var config = Config;
        var api = Client(config);

        var (known, titles) = Describe(request, config);
        try
        {
            var releases = await Find(api, known, titles, config.SearchByName, cancellationToken).ConfigureAwait(false);
            var format = Format(config);
            return releases.Select(r => new RemoteSubtitleInfo
            {
                Id = r.Id + ":" + format,
                ProviderName = Name,
                Name = Describe(r),
                Format = format,
                ThreeLetterISOLanguageName = Language,
                Author = r.Author,
                Comment = r.Anime.Title,
                DateCreated = r.PublishedAt,
                DownloadCount = r.DownloadCount,
                IsHashMatch = false,
                Forced = false,
                HearingImpaired = false,
            }).ToList();
        }
        catch (AkaireException e)
        {
            _logger.LogWarning("akaire answered {Status} {Code}: {Message}", e.Status, e.Code, e.Message);
            return Array.Empty<RemoteSubtitleInfo>();
        }
    }

    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        var parts = id.Split(':', 2);
        var format = parts.Length > 1 && parts[1] is "ass" or "srt" ? parts[1] : "ass";
        var api = Client(Config);
        var release = await api.Release(parts[0], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("akaire: release " + parts[0] + " is gone or not public");
        var url = format == "srt" ? release.Files.Srt : release.Files.Ass;
        return new SubtitleResponse
        {
            Format = format,
            Language = Language,
            IsForced = false,
            Stream = await api.Download(url, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>The releases a video means, each once, most downloaded first.</summary>
    internal async Task<List<Release>> Find(AkaireClient api, Known known, IReadOnlyList<string> titles, bool byName, CancellationToken ct)
    {
        var releases = new List<Release>();
        foreach (var target in await Resolver.Resolve(known, _datasets, ct).ConfigureAwait(false))
        {
            releases = await ReleasesOf(api, target, ct).ConfigureAwait(false);
            if (releases.Count > 0)
            {
                break;
            }
        }

        if (releases.Count == 0 && byName)
        {
            foreach (var title in titles)
            {
                if (Titles.Pick(await api.SearchAnime(title, ct).ConfigureAwait(false), title, known.Season) is not { } card)
                {
                    continue;
                }

                releases = await api.ReleasesOfAnime(card.Id, known.Movie ? null : known.Episode, ct).ConfigureAwait(false);
                if (known.Movie || known.Episode is null)
                {
                    var films = releases.Where(r => r.Episode is null).ToList();
                    releases = films.Count > 0 ? films : releases;
                }

                if (releases.Count > 0)
                {
                    break;
                }
            }
        }

        return releases
            .DistinctBy(r => r.Id)
            .OrderByDescending(r => r.DownloadCount)
            .ThenByDescending(r => r.PublishedAt)
            .ToList();
    }

    private static async Task<List<Release>> ReleasesOf(AkaireClient api, Target target, CancellationToken ct)
    {
        if (target.Episode is not null)
        {
            return await api.ReleasesByMal(target.Mal, target.Episode, ct).ConfigureAwait(false);
        }

        // A film: its releases are filed without an episode.
        var all = await api.ReleasesByMal(target.Mal, null, ct).ConfigureAwait(false);
        var films = all.Where(r => r.Episode is null).ToList();
        return films.Count > 0 ? films : all.Where(r => r.Episode == 1).ToList();
    }

    /// <summary>What the library knows of the item being searched for, and its titles to look up.</summary>
    private (Known Known, IReadOnlyList<string> Titles) Describe(SubtitleSearchRequest request, PluginConfiguration config)
    {
        var item = string.IsNullOrEmpty(request.MediaPath) ? null : _library.FindByPath(request.MediaPath, false);
        var titles = new List<string?>();
        Known known;
        if (request.ContentType == VideoContentType.Movie)
        {
            var ids = new Dictionary<string, string>(item?.ProviderIds ?? request.ProviderIds, StringComparer.OrdinalIgnoreCase);
            known = new Known { ShowIds = ids, Movie = true };
            titles.Add(item?.OriginalTitle);
            titles.Add(item?.Name ?? request.Name);
        }
        else
        {
            var episode = item as Episode;
            var series = episode?.Series;
            known = new Known
            {
                SeasonIds = Copy(episode?.Season?.ProviderIds),
                ShowIds = Copy(series?.ProviderIds),
                Season = request.ParentIndexNumber,
                Episode = request.IndexNumber,
                Numbering = config.Numbering == "tvdb" ? "tvdb" : "tmdb",
            };
            titles.Add(series?.OriginalTitle);
            titles.Add(request.SeriesName);
        }

        return (known, titles.OfType<string>().Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static Dictionary<string, string> Copy(Dictionary<string, string>? ids) =>
        ids is null ? new Dictionary<string, string>() : new Dictionary<string, string>(ids, StringComparer.OrdinalIgnoreCase);

    private AkaireClient Client(PluginConfiguration config)
    {
        return new AkaireClient(_http.CreateClient(AkaireClient.HttpClientName), AkaireClient.ApiUrl, config.ApiKey);
    }

    private static bool IsUkrainian(SubtitleSearchRequest request) =>
        string.Equals(request.Language, Language, StringComparison.OrdinalIgnoreCase)
        || string.Equals(request.TwoLetterISOLanguageName, "uk", StringComparison.OrdinalIgnoreCase);

    private static string Format(PluginConfiguration config) => config.Format == "srt" ? "srt" : "ass";

    /// <summary>How a release reads in Jellyfin's list: team · label · version.</summary>
    internal static string Describe(Release release)
    {
        var parts = new List<string> { release.Author };
        if (!string.IsNullOrEmpty(release.Label))
        {
            parts.Add(release.Label);
        }

        if (release.Version > 1)
        {
            parts.Add("v" + release.Version.ToString(CultureInfo.InvariantCulture));
        }

        return string.Join(" · ", parts);
    }
}
