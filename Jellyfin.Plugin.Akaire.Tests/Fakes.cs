using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Akaire.Mapping;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Akaire.Tests;

/// <summary>Answers requests with a function, recording them.</summary>
public sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer;

    public FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) => _answer = answer;

    public List<string> Asked { get; } = new();

    public HttpClient CreateClient(string name) => new(this, false);

    public static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Asked.Add(request.RequestUri!.PathAndQuery);
        return Task.FromResult(_answer(request));
    }
}

public static class Fixtures
{
    public const string Api = "https://example.convex.site/v1";
    public const string Key = "akr_test";

    /// <summary>imdb-mal-mapping's entries: Attack on Titan's split third season, a show TMDB numbers apart, a film, One Piece.</summary>
    public static readonly object Mapping = new
    {
        schema = 1,
        hash = "h1",
        builtAt = "2026-12-14T00:00:00.000Z",
        count = 6,
        anime = new Dictionary<string, object>
        {
            ["35760"] = new { malId = 35760, imdbId = "tt2560140", type = "TV", season = 3, tvdbId = 267440, tmdbId = 1429, tmdbType = "tv", tmdbSeason = 3, title = "x", source = "fribb" },
            ["38524"] = new { malId = 38524, imdbId = "tt2560140", type = "TV", season = 3, episodeOffset = 12, tvdbId = 267440, tmdbId = 1429, tmdbType = "tv", tmdbSeason = 3, tmdbEpisodeOffset = 12, source = "fribb" },
            ["90001"] = new { malId = 90001, imdbId = "tt9000000", type = "TV", season = 1, tvdbId = 900, tmdbId = 9000, tmdbType = "tv", tmdbSeason = 1, source = "fribb" },
            ["90002"] = new { malId = 90002, imdbId = "tt9000000", type = "TV", season = 2, tvdbId = 900, tmdbId = 9000, tmdbType = "tv", tmdbSeason = 1, tmdbEpisodeOffset = 12, source = "fribb" },
            ["32281"] = new { malId = 32281, imdbId = "tt5311514", type = "MOVIE", tmdbId = 372058, tmdbType = "movie", source = "fribb" },
            ["21"] = new { malId = 21, imdbId = "tt0388629", type = "TV", tvdbId = 81797, tmdbId = 37854, tmdbType = "tv", source = "fribb" },
        },
    };

    public static readonly object[] Lists =
    {
        new { type = "TV", mal_id = 52991, anilist_id = 154587, anidb_id = 17617, kitsu_id = 46474, anime_planet_id = "frieren" },
        new { type = "TV", mal_id = 48583, kitsu_id = 44240 },
        new { type = "TV", anidb_id = 1 },
    };

    public static object Release(string id, int mal, double? episode, int downloads = 10, string? label = null, bool team = true) => new
    {
        id,
        anime = new { id = "anime" + mal, title = "Фрірен", titleOriginal = "Sousou no Frieren" },
        episode,
        label,
        team = team ? new { id = "t1", slug = "sixteen-frames", name = "Шістнадцять кадрів", verified = true } : null,
        uploader = new { id = "u1", username = "oksana", name = "Оксана" },
        version = 2,
        publishedAt = "2026-10-03T18:20:00.000Z",
        downloadCount = downloads,
        thankCount = 1,
        files = new
        {
            ass = "https://example.convex.site/download?id=" + id + "&format=ass",
            srt = "https://example.convex.site/download?id=" + id + "&format=srt",
            vtt = "https://example.convex.site/download?id=" + id + "&format=vtt",
        },
    };

    /// <summary>akaire, the two datasets and the files, from <paramref name="releases"/>.</summary>
    public static FakeHttp Web(IReadOnlyList<object> releases, params object[] cards)
    {
        var elements = releases.Select(r => JsonSerializer.SerializeToElement(r)).ToList();
        return new FakeHttp(request =>
        {
            var url = request.RequestUri!;
            var path = url.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(url.Query);
            if (url.Host == "raw.githubusercontent.com" && path.EndsWith("manifest.json", StringComparison.Ordinal))
            {
                return FakeHttp.Json(new { schema = 1, hash = "h1", builtAt = "x", count = 6 });
            }

            if (url.Host == "raw.githubusercontent.com" && path.EndsWith("index.json", StringComparison.Ordinal))
            {
                return FakeHttp.Json(Mapping);
            }

            if (url.Host == "raw.githubusercontent.com")
            {
                return FakeHttp.Json(Lists);
            }

            if (path == "/download")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[Script Info]\nTitle: " + query["id"] + " " + query["format"] + "\n") };
            }

            if (request.Headers.TryGetValues("X-API-Key", out var keys) && keys.Single() != Key)
            {
                return FakeHttp.Json(new { error = new { code = "invalid_key", message = "ключ", param = (string?)null } }, HttpStatusCode.Unauthorized);
            }

            var episode = query["episode"];
            bool Match(JsonElement r) => episode is null || (r.GetProperty("episode").ValueKind == JsonValueKind.Number && r.GetProperty("episode").GetDouble() == double.Parse(episode, System.Globalization.CultureInfo.InvariantCulture));
            object Page(IEnumerable<JsonElement> data) => new { data = data.ToList(), pagination = new { limit = 50, nextCursor = (string?)null, nextUrl = (string?)null } };

            if (path == "/v1/releases")
            {
                var mal = query["mal"]!;
                return FakeHttp.Json(Page(elements.Where(r => r.GetProperty("anime").GetProperty("id").GetString() == "anime" + mal && Match(r))));
            }

            if (path.StartsWith("/v1/releases/", StringComparison.Ordinal))
            {
                var found = elements.FirstOrDefault(r => r.GetProperty("id").GetString() == path.Split('/').Last());
                return found.ValueKind == JsonValueKind.Undefined
                    ? FakeHttp.Json(new { error = new { code = "not_found", message = "Не знайдено.", param = (string?)null } }, HttpStatusCode.NotFound)
                    : FakeHttp.Json(new { data = found });
            }

            if (path == "/v1/anime")
            {
                return FakeHttp.Json(new { data = cards });
            }

            if (path.StartsWith("/v1/anime/", StringComparison.Ordinal))
            {
                var anime = path.Split('/')[3];
                return FakeHttp.Json(Page(elements.Where(r => r.GetProperty("anime").GetProperty("id").GetString() == anime && Match(r))));
            }

            return FakeHttp.Json(new { error = new { code = "not_found", message = "Не знайдено.", param = (string?)null } }, HttpStatusCode.NotFound);
        });
    }

    public static Datasets Datasets(FakeHttp http, string folder, Func<DateTime>? now = null) =>
        new(http, NullLogger<Datasets>.Instance, () => folder, now ?? (() => DateTime.UtcNow));

    public static string TempFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "akaire-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
