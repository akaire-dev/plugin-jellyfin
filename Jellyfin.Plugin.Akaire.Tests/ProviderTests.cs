using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Akaire.Api;
using Jellyfin.Plugin.Akaire.Mapping;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Akaire.Tests;

public class ProviderTests
{
    private static readonly object[] Releases =
    {
        Fixtures.Release("r1", 38524, 3, downloads: 3),
        Fixtures.Release("r2", 38524, 3, downloads: 30, label: "BD", team: false),
        Fixtures.Release("r4", 52991, 4),
        Fixtures.Release("f1", 32281, null),
        Fixtures.Release("f2", 32281, 1),
    };

    private static (AkaireSubtitleProvider Provider, AkaireClient Api, FakeHttp Web) Make(string key = Fixtures.Key)
    {
        var web = Fixtures.Web(Releases, new Anime("anime52991", "Фрірен", "Sousou no Frieren", "Frieren"));
        var provider = new AkaireSubtitleProvider(web, null!, Fixtures.Datasets(web, Fixtures.TempFolder()), NullLogger<AkaireSubtitleProvider>.Instance);
        return (provider, new AkaireClient(web.CreateClient("akaire"), Fixtures.Api + "/", key), web);
    }

    [Fact]
    public async Task FindsTheSecondCourMostDownloadedFirst()
    {
        var (provider, api, web) = Make();
        var known = new Known { ShowIds = new Dictionary<string, string> { ["Tmdb"] = "1429" }, Season = 3, Episode = 15 };
        var found = await provider.Find(api, known, new[] { "Shingeki no Kyojin" }, true, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "r2", "r1" }, found.Select(r => r.Id));
        Assert.Equal("Оксана · BD · v2", AkaireSubtitleProvider.Describe(found[0]));
        Assert.Contains("/v1/releases?mal=38524&limit=50&episode=3", web.Asked);
    }

    [Fact]
    public async Task FallsBackToTheTitle()
    {
        var (provider, api, _) = Make();
        var known = new Known { ShowIds = new Dictionary<string, string> { ["Tvdb"] = "1" }, Season = 1, Episode = 4 };
        Assert.Equal(new[] { "r4" }, (await provider.Find(api, known, new[] { "Frieren" }, true, TestContext.Current.CancellationToken)).Select(r => r.Id));
        Assert.Empty(await provider.Find(api, known, new[] { "Frieren" }, false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FilmsTakeReleasesWithoutAnEpisode()
    {
        var (provider, api, _) = Make();
        var known = new Known { ShowIds = new Dictionary<string, string> { ["Tmdb"] = "372058", ["Imdb"] = "tt5311514" }, Movie = true };
        Assert.Equal(new[] { "f1" }, (await provider.Find(api, known, Array.Empty<string>(), true, TestContext.Current.CancellationToken)).Select(r => r.Id));
    }

    [Fact]
    public async Task ClientReportsRefusalsAndDownloads()
    {
        var (_, api, _) = Make();
        Assert.Equal("r4", (await api.Release("r4", TestContext.Current.CancellationToken))?.Id);
        Assert.Null(await api.Release("missing", TestContext.Current.CancellationToken));
        using var reader = new StreamReader(await api.Download("https://example.convex.site/download?id=r4&format=srt", TestContext.Current.CancellationToken));
        Assert.Equal("[Script Info]\nTitle: r4 srt\n", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));

        var (_, noKey, _) = Make(key: "");
        Assert.Single(await noKey.ReleasesByMal(52991, 4, TestContext.Current.CancellationToken));
        var (_, revoked, _) = Make(key: "akr_revoked");
        var refused = await Assert.ThrowsAsync<AkaireException>(() => revoked.ReleasesByMal(1, 1, TestContext.Current.CancellationToken));
        Assert.Equal((401, "invalid_key"), (refused.Status, refused.Code));
    }
}
