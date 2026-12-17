using LinuxSplit.Configuration;

namespace LinuxSplit.Community;

/// <summary>An index entry with its source and its state on this installation.</summary>
public sealed record CatalogItem(CommunitySource Source, CommunityEntry Entry, EntryState State, InstallRecord? Record);

/// <summary>Search and filters of the community browser (UI-independent).</summary>
public sealed record CatalogFilter
{
    public string Query { get; init; } = "";
    public ContentType? Type { get; init; }
    public string Game { get; init; } = "";
    public string Category { get; init; } = "";
    public EntryState? State { get; init; }
    /// <summary>"Installed" also matches entries with an update or a newer installed version.</summary>
    public bool InstalledAny { get; init; }
}

public static class CommunityCatalog
{
    /// <summary>Entries matching every filter; the query matches name, games, categories, author, tags and description (all words).</summary>
    public static IReadOnlyList<CatalogItem> Filter(IEnumerable<CatalogItem> items, CatalogFilter f)
    {
        var words = f.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. items.Where(i =>
        {
            var e = i.Entry;
            if (f.Type is { } t && e.Type != t) return false;
            if (f.Game.Length > 0 && !e.Games.Any(g => AutosplitterModeResolver.SameGame(g, f.Game))) return false;
            if (f.Category.Length > 0 && !e.Categories.Any(c => AutosplitterModeResolver.Normalize(c) == AutosplitterModeResolver.Normalize(f.Category))) return false;
            if (f.InstalledAny && i.State is not (EntryState.Installed or EntryState.UpdateAvailable or EntryState.InstalledNewer)) return false;
            if (f.State is { } s && i.State != s) return false;
            if (words.Length == 0) return true;
            string text = string.Join(" ", [e.Name, e.Author, e.Description, .. e.Games, .. e.Categories, .. e.Tags, .. e.Platforms]);
            return words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        })
        .OrderBy(i => i.State == EntryState.Incompatible)
        .ThenBy(i => i.Entry.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Distinct games (or categories) for the filter lists.</summary>
    public static IReadOnlyList<string> Games(IEnumerable<CatalogItem> items) =>
        [.. items.SelectMany(i => i.Entry.Games).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    public static IReadOnlyList<string> Categories(IEnumerable<CatalogItem> items, string game = "") =>
        [.. items.Where(i => game.Length == 0 || i.Entry.Games.Any(g => AutosplitterModeResolver.SameGame(g, game)))
            .SelectMany(i => i.Entry.Categories).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    public static string StateText(EntryState s) => s switch
    {
        EntryState.Available => "Available",
        EntryState.Installed => "Installed",
        EntryState.UpdateAvailable => "Update available",
        EntryState.InstalledNewer => "Installed (newer)",
        _ => "Incompatible",
    };
}

/// <summary>
/// Checks a whole index the way LinuXSplit would install it — for index maintainers and contributors
/// (<c>LinuxSplit.Probe community-validate</c>) and the automated tests. Uses throw-away stores; nothing is
/// installed into the user's data.
/// </summary>
public static class CommunityValidator
{
    public static async Task<(int Valid, List<string> Problems)> ValidateAsync(CommunitySource source, CommunityClient client, string scratch)
    {
        var problems = new List<string>();
        var result = await client.LoadAsync(source, refresh: true);
        if (result.Index is null) return (0, [result.Error ?? "The index could not be loaded."]);
        if (result.Error is not null) problems.Add(result.Error);
        problems.AddRange(result.Index.Warnings);
        Directory.CreateDirectory(scratch);
        var installer = new CommunityInstaller(new LinuxSplit.Visual.VisualProfileStore(Path.Combine(scratch, "visual")),
            new LinuxSplit.Web.ThemeStore(Path.Combine(scratch, "themes")), new ConfigStore(Path.Combine(scratch, "config")), Path.Combine(scratch, "records.json"));
        int valid = 0;
        foreach (var e in result.Index.Entries)
        {
            if (e.IncompatibleReason is { } why) { problems.Add($"{e.Id}: {why}"); continue; }
            try
            {
                string file = await client.DownloadAsync(e);
                using var plan = installer.Inspect(source, e, file);
                problems.AddRange(plan.Warnings.Select(w => $"{e.Id}: {w}"));
                foreach (var p in e.Previews)
                    if (await client.PreviewAsync(p, allowNetwork: true) is null) problems.Add($"{e.Id}: preview {p.Url} could not be loaded");
                valid++;
            }
            catch (Exception ex) when (ex is CommunityException or IOException or HttpRequestException or TaskCanceledException)
            {
                problems.Add($"{e.Id}: {ex.Message}");
            }
        }
        return (valid, problems);
    }
}
