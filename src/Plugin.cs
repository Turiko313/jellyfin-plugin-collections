using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.CollectionsAudit;

public sealed class Configuration : BasePluginConfiguration { }

public sealed class Plugin(IApplicationPaths paths, IXmlSerializer xml)
    : BasePlugin<Configuration>(paths, xml), IHasWebPages
{
    public override Guid Id => new("af64a994-53f6-4d63-91d2-8d4309ea761f");
    public override string Name => "Collections sans doublons";
    public override string Description => "Comparer, fusionner et restaurer les collections TMDb.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "collectionsAudit",
            EmbeddedResourcePath = "Jellyfin.Plugin.CollectionsAudit.dashboard.html",
            EnableInMainMenu = true,
            MenuSection = "server",
            MenuIcon = "collections_bookmark",
            DisplayName = Name
        };
    }
}
