using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Akaire.Configuration;

/// <summary>
/// The plugin's settings, set on its page in the dashboard.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the API key (akaire → Налаштування → Ключі API), optional: with one, requests
    /// count against its account (600 a minute) instead of the server's address (60).
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the format of the files saved: <c>ass</c> (styled) or <c>srt</c>.</summary>
    public string Format { get; set; } = "ass";

    /// <summary>
    /// Gets or sets whose seasons the libraries number episodes by: <c>tmdb</c> (Jellyfin's default)
    /// or <c>tvdb</c> (the TVDB plugin). IMDb ids follow TVDB's.
    /// </summary>
    public string Numbering { get; set; } = "tmdb";

    /// <summary>Gets or sets a value indicating whether titles are looked up by name when no id answers.</summary>
    public bool SearchByName { get; set; } = true;
}
