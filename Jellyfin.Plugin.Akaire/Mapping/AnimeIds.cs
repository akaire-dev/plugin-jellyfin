using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Akaire.Mapping;

// Which MyAnimeList entry (and which of its episodes) the library's ids mean.
//
// akaire files releases under MyAnimeList's entries, one per season or cour. TMDB, TVDB and IMDb
// number a show's episodes by their own seasons instead, so one of their seasons may hold two MAL
// entries (a second cour starts at their episode 13). Those ids go through imdb-mal-mapping
// (github.com/rosset-nocpes/imdb-mal-mapping), which knows each entry's IMDb/TVDB and TMDB season
// and where in it the entry starts. Ids of catalogues with an entry per season, as MAL has
// (AniDB, AniList, Kitsu), go through Fribb's anime-lists.

/// <summary>A catalogue whose ids name a whole show (or a film).</summary>
public enum ShowCatalogue
{
    Imdb,
    Tvdb,
    Tmdb,
    TmdbMovie,
}

/// <summary>A MAL entry and its own episode number (null: a film, or the whole entry).</summary>
public readonly record struct Target(int Mal, double? Episode);

/// <summary>An entry of imdb-mal-mapping's <c>index.json</c>: the fields read here.</summary>
public sealed record MappedEntry
{
    public int MalId { get; init; }

    public string? ImdbId { get; init; }

    public List<string>? ImdbIds { get; init; }

    public string? Type { get; init; }

    /// <summary>Gets the IMDb/TVDB season; 0 is specials, absent for films and long shows.</summary>
    public int? Season { get; init; }

    public int? EpisodeOffset { get; init; }

    public int? TvdbId { get; init; }

    public int? TmdbId { get; init; }

    public string? TmdbType { get; init; }

    public int? TmdbSeason { get; init; }

    public int? TmdbEpisodeOffset { get; init; }

    [JsonIgnore]
    public bool IsMovie => Type == "MOVIE";
}

/// <summary>imdb-mal-mapping's entries by IMDb, TVDB and TMDB id.</summary>
public sealed class ShowIndex
{
    private readonly Dictionary<ShowCatalogue, Dictionary<string, List<MappedEntry>>> _by = new();

    public ShowIndex(IEnumerable<MappedEntry> entries)
    {
        foreach (var catalogue in Enum.GetValues<ShowCatalogue>())
        {
            _by[catalogue] = new Dictionary<string, List<MappedEntry>>(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var e in entries)
        {
            foreach (var imdb in e.ImdbIds is { Count: > 0 } ids ? ids : new List<string?> { e.ImdbId }.OfType<string>().ToList())
            {
                Add(ShowCatalogue.Imdb, imdb, e);
            }

            if (e.TvdbId is { } tvdb)
            {
                Add(ShowCatalogue.Tvdb, tvdb.ToString(System.Globalization.CultureInfo.InvariantCulture), e);
            }

            if (e.TmdbId is { } tmdb)
            {
                Add(e.TmdbType == "movie" ? ShowCatalogue.TmdbMovie : ShowCatalogue.Tmdb, tmdb.ToString(System.Globalization.CultureInfo.InvariantCulture), e);
            }
        }
    }

    public static ShowIndex Empty { get; } = new(Array.Empty<MappedEntry>());

    /// <summary>
    /// The entries holding <paramref name="season"/>'s <paramref name="episode"/> of a show, in
    /// <paramref name="catalogue"/>'s numbering (IMDb's follows TVDB's); without an episode, its films.
    /// </summary>
    public IReadOnlyList<Target> Resolve(ShowCatalogue catalogue, string id, int? season, double? episode, bool movie)
    {
        if (!_by[catalogue].TryGetValue(id, out var entries) || entries.Count == 0)
        {
            return Array.Empty<Target>();
        }

        if (catalogue == ShowCatalogue.TmdbMovie)
        {
            return entries.Select(e => new Target(e.MalId, null)).ToList();
        }

        if (movie || episode is null)
        {
            var films = entries.Where(e => e.IsMovie).ToList();
            if (catalogue == ShowCatalogue.Imdb)
            {
                var own = films.Where(e => string.Equals(e.ImdbId, id, StringComparison.OrdinalIgnoreCase)).ToList();
                if (own.Count > 0)
                {
                    films = own;
                }
            }

            if (films.Count == 0 && entries.Count == 1)
            {
                films = entries;
            }

            return films.Select(e => new Target(e.MalId, null)).ToList();
        }

        bool tmdb = catalogue == ShowCatalogue.Tmdb;
        int? SeasonOf(MappedEntry e) => tmdb ? e.TmdbSeason ?? e.Season : e.Season;
        int OffsetOf(MappedEntry e) => tmdb && e.TmdbSeason is not null ? e.TmdbEpisodeOffset ?? 0 : e.EpisodeOffset ?? 0;

        var wanted = season ?? 1;
        var ep = episode.Value;
        var before = entries.Where(e => !e.IsMovie && SeasonOf(e) == wanted && OffsetOf(e) < ep).ToList();
        if (before.Count > 0)
        {
            var last = before.Max(OffsetOf);
            return before.Where(e => OffsetOf(e) == last).Select(e => new Target(e.MalId, ep - last)).ToList();
        }

        // Long shows (One Piece, Naruto) have no seasons here: their episodes are the entry's.
        var series = entries.Where(e => !e.IsMovie && SeasonOf(e) != 0).ToList();
        if (series.Count == 1 && SeasonOf(series[0]) is null && wanted <= 1)
        {
            return new[] { new Target(series[0].MalId, ep) };
        }

        return Array.Empty<Target>();
    }

    private void Add(ShowCatalogue catalogue, string id, MappedEntry entry)
    {
        var map = _by[catalogue];
        if (!map.TryGetValue(id, out var list))
        {
            map[id] = list = new List<MappedEntry>();
        }

        list.Add(entry);
    }
}

/// <summary>A row of Fribb's anime-lists as kept on disk.</summary>
public sealed record SeasonRow(int Mal, int? Anilist, int? Anidb, int? Kitsu);

/// <summary>Fribb's anime-lists: AniDB, AniList and Kitsu ids, one per season like MAL's.</summary>
public sealed class SeasonLists
{
    private readonly Dictionary<string, int> _anilist = new();
    private readonly Dictionary<string, int> _anidb = new();
    private readonly Dictionary<string, int> _kitsu = new();

    public SeasonLists(IEnumerable<SeasonRow> rows)
    {
        foreach (var row in rows)
        {
            if (row.Anilist is { } anilist)
            {
                _anilist[anilist.ToString(System.Globalization.CultureInfo.InvariantCulture)] = row.Mal;
            }

            if (row.Anidb is { } anidb)
            {
                _anidb[anidb.ToString(System.Globalization.CultureInfo.InvariantCulture)] = row.Mal;
            }

            if (row.Kitsu is { } kitsu)
            {
                _kitsu[kitsu.ToString(System.Globalization.CultureInfo.InvariantCulture)] = row.Mal;
            }
        }
    }

    public static SeasonLists Empty { get; } = new(Array.Empty<SeasonRow>());

    public int? Mal(string catalogue, string id) => catalogue switch
    {
        "anilist" => _anilist.TryGetValue(id, out var m) ? m : null,
        "anidb" => _anidb.TryGetValue(id, out var m) ? m : null,
        "kitsu" => _kitsu.TryGetValue(id, out var m) ? m : null,
        _ => null,
    };
}
