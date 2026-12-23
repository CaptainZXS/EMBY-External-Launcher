using EmbyLauncher.Core.Models;

namespace EmbyLauncher.App.ViewModels;

/// <summary>
/// Resolves the library destination for a Home page section heading using the
/// real Emby user-view list (library IDs) and the server's section metadata.
/// The result is an existing library item, so the Library page can open it
/// through its normal <c>OpenLibrary</c> path without any duplicate query logic.
/// </summary>
public static class HomeSectionNavigation
{
    /// <summary>
    /// Resolves a Home section heading to a specific collection/container
    /// (BoxSet, folder, playlist) when the section is backed by one. A section
    /// whose ParentId is the collection itself, or whose title names the
    /// collection, opens that collection instead of its whole library.
    /// </summary>
    public static BaseItemDto? ResolveCollectionTarget(
        IReadOnlyList<BaseItemDto>? containers,
        string? parentId,
        string? title)
    {
        if (containers is null || containers.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(parentId))
        {
            var byParent = containers.FirstOrDefault(c =>
                string.Equals(c.Id, parentId, StringComparison.OrdinalIgnoreCase));
            if (byParent is not null) return byParent;
        }

        var sectionTitle = title?.Trim() ?? string.Empty;
        if (sectionTitle.Length >= 3)
        {
            var byTitle = containers
                .Where(c => !string.IsNullOrWhiteSpace(c.Name) && c.Name!.Trim().Length >= 3)
                .OrderByDescending(c => c.Name!.Trim().Length)
                .FirstOrDefault(c =>
                    string.Equals(c.Name!.Trim(), sectionTitle, StringComparison.OrdinalIgnoreCase) ||
                    sectionTitle.Contains(c.Name!.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    c.Name!.Trim().Contains(sectionTitle, StringComparison.OrdinalIgnoreCase));
            if (byTitle is not null) return byTitle;
        }

        return null;
    }

    public static BaseItemDto? ResolveLibraryTarget(
        IReadOnlyList<BaseItemDto>? libraries,
        string? collectionType,
        string? parentId,
        string? title,
        IReadOnlyList<BaseItemDto>? items = null)
    {
        if (libraries is null || libraries.Count == 0) return null;

        // 1. A section explicitly attached to a library/folder.
        if (!string.IsNullOrWhiteSpace(parentId))
        {
            var byParent = libraries.FirstOrDefault(l =>
                string.Equals(l.Id, parentId, StringComparison.OrdinalIgnoreCase));
            if (byParent is not null) return byParent;
        }

        // 2. Server-provided collection type (movies, tvshows, music, ...).
        var sectionCollection = NormalizeCollectionType(collectionType);
        if (sectionCollection.Length > 0)
        {
            var byCollection = FindByCollection(libraries, sectionCollection);
            if (byCollection is not null) return byCollection;
        }

        // 3. The section title names a library or a well-known media family.
        var sectionTitle = title?.Trim() ?? string.Empty;
        if (sectionTitle.Length > 0)
        {
            var byName = libraries
                .Where(l => !string.IsNullOrWhiteSpace(l.Name) && l.Name!.Trim().Length >= 3)
                .OrderByDescending(l => l.Name!.Length)
                .FirstOrDefault(l => sectionTitle.Contains(l.Name!.Trim(), StringComparison.OrdinalIgnoreCase));
            if (byName is not null) return byName;

            foreach (var candidate in CollectionKeywordsForTitle(sectionTitle))
            {
                var match = FindByCollection(libraries, candidate);
                if (match is not null) return match;
            }
        }

        if (items is null || items.Count == 0) return null;

        // 4. Items all belong to one library folder.
        var parentIds = items
            .Select(i => i.ParentId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (parentIds.Count == 1)
        {
            var byItemParent = libraries.FirstOrDefault(l =>
                string.Equals(l.Id, parentIds[0], StringComparison.OrdinalIgnoreCase));
            if (byItemParent is not null) return byItemParent;
        }

        // 5. Infer the library family from the items when the section metadata
        //    did not carry a collection type (for example "Latest Movies").
        var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var itemCollection = NormalizeCollectionType(item.CollectionType);
            if (itemCollection.Length > 0) families.Add(itemCollection);
            var family = FamilyForItemType(item.Type);
            if (family.Length > 0) families.Add(family);
        }
        if (families.Count == 1)
        {
            var byItems = FindByCollection(libraries, families.First());
            if (byItems is not null) return byItems;
        }

        return null;
    }

    private static BaseItemDto? FindByCollection(IReadOnlyList<BaseItemDto> libraries, string normalized) =>
        libraries.FirstOrDefault(l =>
            string.Equals(NormalizeCollectionType(l.CollectionType), normalized, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> CollectionKeywordsForTitle(string title)
    {
        var lower = title.ToLowerInvariant();
        if (lower.Contains("movie") || lower.Contains("film")) yield return "movies";
        if (lower.Contains("tv") || lower.Contains("series") || lower.Contains("show")) yield return "tvshows";
        if (lower.Contains("music video")) yield return "musicvideos";
        else if (lower.Contains("music") || lower.Contains("album") || lower.Contains("artist") || lower.Contains("song"))
            yield return "music";
        if (lower.Contains("collection") || lower.Contains("box set") || lower.Contains("boxset")) yield return "boxsets";
        if (lower.Contains("home video")) yield return "homevideos";
        if (lower.Contains("playlist")) yield return "playlists";
        if (lower.Contains("photo")) yield return "photos";
        if (lower.Contains("book")) yield return "books";
        if (lower.Contains("live tv") || lower.Contains("livetv")) yield return "livetv";
    }

    private static string FamilyForItemType(string? type)
    {
        switch ((type ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "movie":
                return "movies";
            case "series":
            case "season":
            case "episode":
                return "tvshows";
            case "audio":
            case "musicalbum":
            case "musicartist":
                return "music";
            case "musicvideo":
                return "musicvideos";
            case "boxset":
                return "boxsets";
            case "book":
                return "books";
            case "photo":
                return "photos";
            case "playlist":
                return "playlists";
            default:
                return string.Empty;
        }
    }

    private static string NormalizeCollectionType(string? value)
    {
        var text = (value ?? string.Empty).Trim().ToLowerInvariant();
        return text switch
        {
            "movie" or "movies" => "movies",
            "tv" or "tvshows" or "tv show" or "tv shows" or "show" or "shows" or "series" => "tvshows",
            "audio" or "music" or "album" or "albums" => "music",
            "boxset" or "boxsets" or "collection" or "collections" => "boxsets",
            "musicvideo" or "musicvideos" => "musicvideos",
            "homevideo" or "homevideos" => "homevideos",
            "book" or "books" => "books",
            "photo" or "photos" => "photos",
            "playlist" or "playlists" => "playlists",
            _ => text
        };
    }
}
