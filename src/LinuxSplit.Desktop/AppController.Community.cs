using LinuxSplit.Community;

namespace LinuxSplit.Desktop;

/// <summary>
/// Phase 12: optional community content. Off until the user adds an index source; indexes are only downloaded when
/// the user refreshes. Installation goes through the existing package validators and stores and never activates
/// anything (see <see cref="CommunityInstaller"/>).
/// </summary>
public sealed partial class AppController
{
    private CommunityClient? _community;
    private CommunityInstaller? _communityInstaller;

    public CommunityClient Community => _community ??= new CommunityClient(Autosplitters.CacheRoot);

    public CommunityInstaller CommunityInstaller =>
        _communityInstaller ??= new CommunityInstaller(VisualProfiles, Themes, Store, Path.Combine(Store.Root, "community-installed.json"));

    /// <summary>Tells open windows and displays that installed content changed (themes, layouts, visual autosplitters).</summary>
    public void NotifyChanged() => Notify();

    public IReadOnlyList<CommunitySource> CommunitySources()
    {
        var list = new List<CommunitySource>();
        foreach (var location in Settings.CommunitySources)
            try { list.Add(CommunitySource.Parse(location)); }
            catch (CommunityException) { } // shown as invalid in the Sources dialog
        return list;
    }

    /// <summary>Adds an index source (validated). Throws <see cref="CommunityException"/> with a readable reason.</summary>
    public CommunitySource AddCommunitySource(string location)
    {
        var source = CommunitySource.Parse(location);
        lock (_saveLock)
        {
            if (Settings.CommunitySources.Any(s => s.Trim() == source.Location.Trim())) return source;
            Settings.CommunitySources = [.. Settings.CommunitySources, source.Location];
            Store.SaveSettings(Settings);
        }
        return source;
    }

    public void RemoveCommunitySource(string location)
    {
        lock (_saveLock)
        {
            Settings.CommunitySources = [.. Settings.CommunitySources.Where(s => s != location)];
            Store.SaveSettings(Settings);
        }
    }
}
