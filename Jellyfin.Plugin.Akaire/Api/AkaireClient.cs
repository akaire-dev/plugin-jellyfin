using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Akaire.Api;

/// <summary>
/// akaire refused or failed. <see cref="Status"/> 0 means it could not be reached.
/// </summary>
public sealed class AkaireException : Exception
{
    public AkaireException(int status, string? code, string message, Exception? inner = null)
        : base(message, inner)
    {
        Status = status;
        Code = code;
    }

    public int Status { get; }

    public string? Code { get; }
}

/// <summary>
/// A client for akaire's public API (<see cref="ApiUrl"/>): only the calls a player needs. A key
/// (<c>X-API-Key</c>) is optional: with one, requests count against its account (600 a minute)
/// instead of the address (60).
/// </summary>
public sealed class AkaireClient
{
    public const string HttpClientName = "akaire";

    /// <summary>akaire's public API.</summary>
    public const string ApiUrl = "https://api.akaire.pp.ua/v1";

    /// <summary>At most this many pages of one list: a single episode never has more releases.</summary>
    private const int MaxPages = 4;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string? _key;

    public AkaireClient(HttpClient http, string apiUrl, string? key)
    {
        _http = http;
        _base = apiUrl.TrimEnd('/');
        _key = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    /// <summary>Releases of the title MyAnimeList knows as <paramref name="mal"/>, of one episode or (null) all.</summary>
    public Task<List<Release>> ReleasesByMal(int mal, double? episode, CancellationToken ct)
    {
        var query = "mal=" + mal.ToString(CultureInfo.InvariantCulture) + "&limit=50";
        if (episode is { } e)
        {
            query += "&episode=" + Number(e);
        }

        return All<Release>("/releases?" + query, ct);
    }

    public Task<List<Release>> ReleasesOfAnime(string animeId, double? episode, CancellationToken ct)
    {
        var query = "limit=50";
        if (episode is { } e)
        {
            query += "&episode=" + Number(e);
        }

        return All<Release>("/anime/" + Uri.EscapeDataString(animeId) + "/releases?" + query, ct);
    }

    /// <summary>Cards whose titles match <paramref name="q"/> (Ukrainian, romaji or English), best first.</summary>
    public async Task<IReadOnlyList<Anime>> SearchAnime(string q, CancellationToken ct)
    {
        var page = await Get<Page<Anime>>("/anime?q=" + Uri.EscapeDataString(q), ct).ConfigureAwait(false);
        return page?.Data ?? Array.Empty<Anime>();
    }

    /// <summary>One public release; null when it is gone.</summary>
    public async Task<Release?> Release(string id, CancellationToken ct)
    {
        var one = await Get<One<Release>>("/releases/" + Uri.EscapeDataString(id), ct).ConfigureAwait(false);
        return one?.Data;
    }

    /// <summary>A file under <c>/download</c>, read whole.</summary>
    public async Task<Stream> Download(string url, CancellationToken ct)
    {
        using var response = await Send(new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
        var copy = new MemoryStream();
        await response.Content.CopyToAsync(copy, ct).ConfigureAwait(false);
        copy.Position = 0;
        return copy;
    }

    private async Task<List<T>> All<T>(string path, CancellationToken ct)
    {
        var items = new List<T>();
        string? cursor = null;
        for (var i = 0; i < MaxPages; i++)
        {
            var url = cursor is null ? path : path + "&cursor=" + Uri.EscapeDataString(cursor);
            var page = await Get<Page<T>>(url, ct).ConfigureAwait(false);
            if (page is null)
            {
                break;
            }

            items.AddRange(page.Data);
            cursor = page.Pagination?.NextCursor;
            if (cursor is null)
            {
                break;
            }
        }

        return items;
    }

    /// <summary>The answer to a GET of the API; null for 404.</summary>
    private async Task<T?> Get<T>(string path, CancellationToken ct)
        where T : class
    {
        var request = new HttpRequestMessage(HttpMethod.Get, _base + path);
        request.Headers.Accept.ParseAdd("application/json");
        if (_key is not null)
        {
            request.Headers.Add("X-API-Key", _key);
        }

        try
        {
            using var response = await Send(request, ct).ConfigureAwait(false);
            return await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false);
        }
        catch (AkaireException e) when (e.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new AkaireException(0, null, e.Message, e);
        }
        finally
        {
            request.Dispose();
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            Problem? problem = null;
            try
            {
                problem = (await response.Content.ReadFromJsonAsync<ErrorBody>(Json, ct).ConfigureAwait(false))?.Error;
            }
            catch (JsonException)
            {
            }
            catch (NotSupportedException)
            {
            }

            throw new AkaireException(
                (int)response.StatusCode,
                problem?.Code,
                problem?.Message ?? "akaire answered " + (int)response.StatusCode);
        }
    }

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
}
