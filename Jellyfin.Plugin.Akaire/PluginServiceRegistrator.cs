using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Jellyfin.Plugin.Akaire.Api;
using Jellyfin.Plugin.Akaire.Mapping;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Subtitles;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Akaire;

/// <summary>
/// Registers the subtitle provider: Jellyfin finds subtitle providers only among its services.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHttpClient(AkaireClient.HttpClientName, c =>
        {
            c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("akaire-jellyfin", typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0"));
            c.Timeout = System.TimeSpan.FromSeconds(60);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });

        serviceCollection.AddSingleton<Datasets>();
        serviceCollection.AddSingleton<ISubtitleProvider, AkaireSubtitleProvider>();
    }
}
