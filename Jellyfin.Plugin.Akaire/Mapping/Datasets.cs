using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Akaire.Api;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Akaire.Mapping;

/// <summary>
/// Both mappings, downloaded into the plugin's data folder when missing or old and kept in memory:
/// imdb-mal-mapping is checked for a new build once a day (its small manifest first), Fribb's list
/// once a week and only once an id needs it. A failed download keeps the copy there is.
/// </summary>
public class Datasets
{
    public static readonly string[] MappingUrls =
    {
        "https://raw.githubusercontent.com/rosset-nocpes/imdb-mal-mapping/data/v1/",
        "https://cdn.jsdelivr.net/gh/rosset-nocpes/imdb-mal-mapping@data/v1/",
    };

    public const string ListsUrl = "https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-mini.json";

    private const int MappingSchema = 1;
    private static readonly TimeSpan MappingMaxAge = TimeSpan.FromDays(1);
    private static readonly TimeSpan ListsMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    private readonly IHttpClientFactory _http;
    private readonly ILogger<Datasets> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Func<string> _folder;
    private readonly Func<DateTime> _now;

    private ShowIndex? _shows;
    private string? _showsHash;
    private DateTime _showsCheckedAt;
    private SeasonLists? _lists;
    private DateTime _listsCheckedAt;

    public Datasets(IHttpClientFactory http, ILogger<Datasets> logger)
        : this(http, logger, () => Plugin.Instance?.DataFolderPath ?? Path.GetTempPath(), () => DateTime.UtcNow)
    {
    }

    internal Datasets(IHttpClientFactory http, ILogger<Datasets> logger, Func<string> folder, Func<DateTime> now)
    {
        _http = http;
        _logger = logger;
        _folder = folder;
        _now = now;
    }

    public async Task<ShowIndex> Shows(CancellationToken ct)
    {
        if (_shows is not null && _now() - _showsCheckedAt < MappingMaxAge)
        {
            return _shows;
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_shows is not null && _now() - _showsCheckedAt < MappingMaxAge)
            {
                return _shows;
            }

            var path = Path.Combine(_folder(), "imdb-mal-mapping.json");
            if (_shows is null && Read<KeptMapping>(path) is { } kept)
            {
                Use(kept.Hash, kept.Anime, kept.CheckedAt);
                if (_now() - _showsCheckedAt < MappingMaxAge)
                {
                    return _shows!;
                }
            }

            await RefreshMapping(path, ct).ConfigureAwait(false);
            return _shows ?? ShowIndex.Empty;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<SeasonLists> Lists(CancellationToken ct)
    {
        if (_lists is not null && _now() - _listsCheckedAt < ListsMaxAge)
        {
            return _lists;
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lists is not null && _now() - _listsCheckedAt < ListsMaxAge)
            {
                return _lists;
            }

            var path = Path.Combine(_folder(), "anime-lists.json");
            if (_lists is null && Read<KeptLists>(path) is { } kept)
            {
                _lists = new SeasonLists(kept.Rows);
                _listsCheckedAt = kept.CheckedAt;
                if (_now() - _listsCheckedAt < ListsMaxAge)
                {
                    return _lists;
                }
            }

            try
            {
                using var json = await GetJson(ListsUrl, ct).ConfigureAwait(false);
                var rows = SlimLists(json.RootElement);
                _lists = new SeasonLists(rows);
                _listsCheckedAt = _now();
                Write(path, new KeptLists(_listsCheckedAt, rows));
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogWarning(e, "anime-lists could not be downloaded");
                _listsCheckedAt = _now() - ListsMaxAge + RetryAfter;
            }

            return _lists ?? SeasonLists.Empty;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal static List<SeasonRow> SlimLists(JsonElement root)
    {
        var rows = new List<SeasonRow>();
        foreach (var e in root.EnumerateArray())
        {
            if (Int(e, "mal_id") is not { } mal)
            {
                continue;
            }

            var row = new SeasonRow(mal, Int(e, "anilist_id"), Int(e, "anidb_id"), Int(e, "kitsu_id"));
            if (row.Anilist is not null || row.Anidb is not null || row.Kitsu is not null)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private async Task RefreshMapping(string path, CancellationToken ct)
    {
        foreach (var url in MappingUrls)
        {
            try
            {
                using var manifest = await GetJson(url + "manifest.json", ct).ConfigureAwait(false);
                var root = manifest.RootElement;
                if (!root.TryGetProperty("schema", out var schema) || schema.GetInt32() != MappingSchema)
                {
                    continue;
                }

                var hash = root.GetProperty("hash").GetString();
                if (_shows is null || hash != _showsHash)
                {
                    using var index = await GetJson(url + "index.json", ct).ConfigureAwait(false);
                    var anime = index.RootElement.GetProperty("anime").Deserialize<Dictionary<string, MappedEntry>>(AkaireClient.Json)
                        ?? new Dictionary<string, MappedEntry>();
                    Use(hash, anime.Values.ToList(), _now());
                }
                else
                {
                    _showsCheckedAt = _now();
                }

                Write(path, new KeptMapping(_showsCheckedAt, _showsHash, _entries));
                return;
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException or InvalidOperationException or KeyNotFoundException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogWarning(e, "imdb-mal-mapping could not be downloaded from {Url}", url);
            }
        }

        // Try again later rather than on every search.
        _showsCheckedAt = _now() - MappingMaxAge + RetryAfter;
    }

    private List<MappedEntry> _entries = new();

    private void Use(string? hash, List<MappedEntry> entries, DateTime checkedAt)
    {
        _entries = entries;
        _shows = new ShowIndex(entries);
        _showsHash = hash;
        _showsCheckedAt = checkedAt;
    }

    private async Task<JsonDocument> GetJson(string url, CancellationToken ct)
    {
        var client = _http.CreateClient(AkaireClient.HttpClientName);
        using var response = await client.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        }
    }

    private static T? Read<T>(string path)
        where T : class
    {
        try
        {
            using var file = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(file, AkaireClient.Json);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Write<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Written aside and moved, so a crash never leaves half a file.
            var temporary = path + ".tmp";
            using (var file = File.Create(temporary))
            {
                JsonSerializer.Serialize(file, value, KeepOptions);
            }

            File.Move(temporary, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "Could not keep {Path}", path);
        }
    }

    private static readonly JsonSerializerOptions KeepOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record KeptMapping(DateTime CheckedAt, string? Hash, List<MappedEntry> Anime);

    private sealed record KeptLists(DateTime CheckedAt, List<SeasonRow> Rows);
}
