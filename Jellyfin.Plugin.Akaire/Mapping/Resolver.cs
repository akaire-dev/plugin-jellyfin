using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Akaire.Api;

namespace Jellyfin.Plugin.Akaire.Mapping;

/// <summary>What the library knows of a video. Season and episode are in the library's numbering.</summary>
public sealed record Known
{
    /// <summary>Gets ids of catalogues with an entry per season (mal, anilist, anidb, kitsu), of the season itself.</summary>
    public IReadOnlyDictionary<string, string> SeasonIds { get; init; } = new Dictionary<string, string>();

    /// <summary>Gets the show's (or the film's) ids, by Jellyfin's provider names (Tmdb, Tvdb, Imdb, AniList, …).</summary>
    public IReadOnlyDictionary<string, string> ShowIds { get; init; } = new Dictionary<string, string>();

    public int? Season { get; init; }

    public double? Episode { get; init; }

    public bool Movie { get; init; }

    /// <summary>Gets whose seasons the library uses: <c>tmdb</c> or <c>tvdb</c>.</summary>
    public string Numbering { get; init; } = "tmdb";
}

/// <summary>Turns what the library knows into MAL entries.</summary>
public static class Resolver
{
    private static readonly string[] PerSeason = { "anilist", "anidb", "kitsu" };

    public static async Task<IReadOnlyList<Target>> Resolve(Known known, Datasets datasets, CancellationToken ct)
    {
        var episode = known.Movie ? null : known.Episode;

        // A season's own ids, then the show's when the show is a single season.
        var perSeason = new List<IReadOnlyDictionary<string, string>> { known.SeasonIds };
        if (known.Movie || (known.Season ?? 1) <= 1)
        {
            perSeason.Add(known.ShowIds);
        }

        foreach (var ids in perSeason)
        {
            if (Id(ids, "mal", "myanimelist") is { } mal && int.TryParse(mal, out var malId))
            {
                return new[] { new Target(malId, episode) };
            }

            foreach (var catalogue in PerSeason)
            {
                if (Id(ids, catalogue) is { } value
                    && (await datasets.Lists(ct).ConfigureAwait(false)).Mal(catalogue, value) is { } found)
                {
                    return new[] { new Target(found, episode) };
                }
            }
        }

        var order = known.Movie
            ? new[] { ShowCatalogue.TmdbMovie, ShowCatalogue.Imdb }
            : known.Numbering == "tvdb"
                ? new[] { ShowCatalogue.Tvdb, ShowCatalogue.Imdb, ShowCatalogue.Tmdb }
                : new[] { ShowCatalogue.Tmdb, ShowCatalogue.Tvdb, ShowCatalogue.Imdb };
        foreach (var catalogue in order)
        {
            var name = catalogue switch
            {
                ShowCatalogue.Imdb => "imdb",
                ShowCatalogue.Tvdb => "tvdb",
                _ => "tmdb",
            };
            if (Id(known.ShowIds, name) is not { } value)
            {
                continue;
            }

            var shows = await datasets.Shows(ct).ConfigureAwait(false);
            var targets = shows.Resolve(catalogue, value, known.Season, episode, known.Movie);
            if (targets.Count > 0)
            {
                return targets;
            }
        }

        return Array.Empty<Target>();
    }

    private static string? Id(IReadOnlyDictionary<string, string> ids, params string[] names)
    {
        foreach (var (key, value) in ids)
        {
            if (!string.IsNullOrWhiteSpace(value) && names.Any(n => string.Equals(n, key, StringComparison.OrdinalIgnoreCase)))
            {
                return value.Trim();
            }
        }

        return null;
    }
}

/// <summary>Finding a card by its title when no id answers.</summary>
public static partial class Titles
{
    private static readonly Dictionary<string, int> Roman = new() { ["II"] = 2, ["III"] = 3, ["IV"] = 4, ["V"] = 5, ["VI"] = 6 };

    /// <summary>Lowercase letters and digits only, in any script: titles compared loosely.</summary>
    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>The season a card's title names (<c>2nd Season</c>, <c>Season 2</c>, <c>II</c>, a trailing <c>2</c>); else 1.</summary>
    public static int SeasonOf(string title)
    {
        foreach (var pattern in new[] { OrdinalSeason(), WordSeason(), ShortSeason(), TrailingDigit(), UkrainianSeason() })
        {
            var match = pattern.Match(title);
            if (match.Success)
            {
                var group = match.Groups[1].Success ? match.Groups[1] : match.Groups[2];
                return int.Parse(group.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        var roman = RomanSeason().Match(title);
        return roman.Success ? Roman[roman.Groups[1].Value] : 1;
    }

    /// <summary>
    /// The card among <paramref name="cards"/> (a search's answers, best first) that a show of
    /// <paramref name="title"/> and <paramref name="season"/> most likely is.
    /// </summary>
    public static Anime? Pick(IReadOnlyList<Anime> cards, string title, int? season)
    {
        var wanted = Normalize(title);
        Anime? best = null;
        var bestScore = double.NegativeInfinity;
        for (var rank = 0; rank < cards.Count; rank++)
        {
            var card = cards[rank];
            var titles = new[] { card.Title, card.TitleOriginal, card.TitleEnglish }.OfType<string>().ToList();
            var seasonOk = titles.Any(t => SeasonOf(t) == (season is null or 0 ? 1 : season));
            var exact = titles.Any(t => Normalize(t) == wanted);
            var starts = wanted.Length > 2 && titles.Any(t => Normalize(t).StartsWith(wanted, StringComparison.Ordinal));
            var score = (seasonOk ? 4 : 0) + (exact ? 2 : starts ? 1 : 0) - (rank * 0.1);
            if (score > bestScore)
            {
                best = card;
                bestScore = score;
            }
        }

        return best;
    }

    [GeneratedRegex(@"\b(\d{1,2})(?:st|nd|rd|th)\s+season\b", RegexOptions.IgnoreCase)]
    private static partial Regex OrdinalSeason();

    [GeneratedRegex(@"\bseason\s*(\d{1,2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex WordSeason();

    [GeneratedRegex(@"\bS(\d{1,2})\b")]
    private static partial Regex ShortSeason();

    [GeneratedRegex(@"\s(\d)$")]
    private static partial Regex TrailingDigit();

    [GeneratedRegex(@"сезон\s*(\d{1,2})|(\d{1,2})\s*сезон", RegexOptions.IgnoreCase)]
    private static partial Regex UkrainianSeason();

    [GeneratedRegex(@"\s(II|III|IV|V|VI)$")]
    private static partial Regex RomanSeason();
}
