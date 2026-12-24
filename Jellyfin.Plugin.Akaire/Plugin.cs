using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Akaire.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Akaire;

/// <summary>
/// Ukrainian anime subtitles from akaire.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>Gets the running plugin, once the server has made it.</summary>
    public static Plugin? Instance { get; private set; }

    public override string Name => "akaire";

    public override Guid Id => Guid.Parse("6f3c1f9e-6c2b-4b8e-9a51-3d7e0a2c4b18");

    public override string Description => "Українські субтитри до аніме з akaire.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "akaire",
            EmbeddedResourcePath = GetType().Namespace + ".Web.akaire.html",
        };
    }
}
