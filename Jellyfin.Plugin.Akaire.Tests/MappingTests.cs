using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Akaire.Api;
using Jellyfin.Plugin.Akaire.Mapping;
using Xunit;

namespace Jellyfin.Plugin.Akaire.Tests;

public class MappingTests
{
    private static ShowIndex Shows()
    {
        var anime = JsonSerializer.SerializeToElement(Fixtures.Mapping).GetProperty("anime")
            .Deserialize<Dictionary<string, MappedEntry>>(AkaireClient.Json)!;
        return new ShowIndex(anime.Values);
    }

    [Fact]
    public void TvdbAndImdbSeasonsSplitIntoEntries()
    {
        var shows = Shows();
        Assert.Equal(new[] { new Target(35760, 5) }, shows.Resolve(ShowCatalogue.Tvdb, "267440", 3, 5, false));
        Assert.Equal(new[] { new Target(38524, 1) }, shows.Resolve(ShowCatalogue.Imdb, "tt2560140", 3, 13, false));
        Assert.Empty(shows.Resolve(ShowCatalogue.Tvdb, "267440", 2, 1, false));
    }

    [Fact]
    public void TmdbHasItsOwnNumbering()
    {
        var shows = Shows();
        Assert.Equal(new[] { new Target(90002, 2) }, shows.Resolve(ShowCatalogue.Tmdb, "9000", 1, 14, false));
        Assert.Equal(new[] { new Target(90002, 2) }, shows.Resolve(ShowCatalogue.Tvdb, "900", 2, 2, false));
    }

    [Fact]
    public void FilmsAndLongShows()
    {
        var shows = Shows();
        Assert.Equal(new[] { new Target(32281, null) }, shows.Resolve(ShowCatalogue.TmdbMovie, "372058", null, null, true));
        Assert.Equal(new[] { new Target(32281, null) }, shows.Resolve(ShowCatalogue.Imdb, "tt5311514", null, null, true));
        Assert.Equal(new[] { new Target(21, 1100) }, shows.Resolve(ShowCatalogue.Tvdb, "81797", 1, 1100, false));
    }

    [Fact]
    public async Task ResolverTriesSeasonIdsFirstAndLoadsFribbOnlyForThem()
    {
        var web = Fixtures.Web(Array.Empty<object>());
        var datasets = Fixtures.Datasets(web, Fixtures.TempFolder());
        var ct = TestContext.Current.CancellationToken;

        var aot = new Known { ShowIds = Ids(("Tmdb", "1429"), ("Tvdb", "267440")), Season = 3, Episode = 15 };
        Assert.Equal(new[] { new Target(38524, 3) }, await Resolver.Resolve(aot, datasets, ct));
        Assert.DoesNotContain(web.Asked, a => a.Contains("anime-list", StringComparison.Ordinal));

        var anidbSeason = new Known { SeasonIds = Ids(("AniDB", "17617")), ShowIds = Ids(("Tvdb", "1")), Season = 2, Episode = 3 };
        Assert.Equal(new[] { new Target(52991, 3) }, await Resolver.Resolve(anidbSeason, datasets, ct));

        // A series' AniList id is its first season's: not used for the second.
        var anilistShow = new Known { ShowIds = Ids(("AniList", "154587")), Season = 2, Episode = 3 };
        Assert.Empty(await Resolver.Resolve(anilistShow, datasets, ct));
        Assert.Equal(new[] { new Target(52991, 3) }, await Resolver.Resolve(anilistShow with { Season = 1 }, datasets, ct));

        var mal = new Known { ShowIds = Ids(("MyAnimeList", "5")), Season = 1, Episode = 2 };
        Assert.Equal(new[] { new Target(5, 2) }, await Resolver.Resolve(mal, datasets, ct));

        var tvdbNumbering = new Known { ShowIds = Ids(("Tmdb", "9000"), ("Tvdb", "900")), Season = 2, Episode = 2, Numbering = "tvdb" };
        Assert.Equal(new[] { new Target(90002, 2) }, await Resolver.Resolve(tvdbNumbering, datasets, ct));
    }

    [Fact]
    public async Task DatasetsAreKeptAndCheckedDaily()
    {
        var folder = Fixtures.TempFolder();
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var web = Fixtures.Web(Array.Empty<object>());
        await Fixtures.Datasets(web, folder, () => now).Shows(TestContext.Current.CancellationToken);
        Assert.Equal(2, web.Asked.Count);
        Assert.True(File.Exists(Path.Combine(folder, "imdb-mal-mapping.json")));
        Assert.DoesNotContain("\"title\"", await File.ReadAllTextAsync(Path.Combine(folder, "imdb-mal-mapping.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // A restart reads the kept copy; a day later only the manifest is asked again.
        var restarted = Fixtures.Web(Array.Empty<object>());
        var shows = await Fixtures.Datasets(restarted, folder, () => now.AddHours(1)).Shows(TestContext.Current.CancellationToken);
        Assert.Empty(restarted.Asked);
        Assert.Equal(new[] { new Target(38524, 1) }, shows.Resolve(ShowCatalogue.Imdb, "tt2560140", 3, 13, false));
        var later = Fixtures.Web(Array.Empty<object>());
        await Fixtures.Datasets(later, folder, () => now.AddDays(2)).Shows(TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "/rosset-nocpes/imdb-mal-mapping/data/v1/manifest.json" }, later.Asked);
    }

    [Fact]
    public void TitlesPickTheSeason()
    {
        Assert.Equal(2, Titles.SeasonOf("Kusuriya no Hitorigoto 2nd Season"));
        Assert.Equal(2, Titles.SeasonOf("Монолог фармацевтки 2"));
        Assert.Equal(3, Titles.SeasonOf("Mob Psycho 100 III"));
        Assert.Equal(1, Titles.SeasonOf("Sousou no Frieren"));
        var cards = new[]
        {
            new Anime("a", "Монолог фармацевтки", "Kusuriya no Hitorigoto", null),
            new Anime("b", "Монолог фармацевтки 2", "Kusuriya no Hitorigoto 2nd Season", null),
        };
        Assert.Equal("b", Titles.Pick(cards, "Kusuriya no Hitorigoto", 2)?.Id);
        Assert.Equal("a", Titles.Pick(cards, "Kusuriya no Hitorigoto", 1)?.Id);
        Assert.Null(Titles.Pick(Array.Empty<Anime>(), "x", null));
    }

    private static Dictionary<string, string> Ids(params (string Key, string Value)[] ids) =>
        ids.ToDictionary(i => i.Key, i => i.Value, StringComparer.OrdinalIgnoreCase);
}
