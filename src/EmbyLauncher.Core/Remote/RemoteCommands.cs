namespace EmbyLauncher.Core.Remote;

/// <summary>One whitelisted logical remote action. Android sends the stable ID, never a key code.</summary>
public sealed record RemoteCommandDefinition(string Id, string Label, string DefaultGesture, string Category)
{
    public string Shortcut => DefaultGesture;
}

/// <summary>
/// Central whitelist for the Emby Remote protocol. Clients can only send these
/// logical IDs (or explicit uppercase aliases); arbitrary key codes, text,
/// URLs, shell commands or paths are never accepted.
/// </summary>
public static class RemoteCommands
{
    public const string ServiceName = "emby-launcher-remote";
    public const string Version = "1.0.0";
    public const string DiscoveryProbe = "who is EmbyLauncherRemote?";
    public const int DefaultPort = 8765;

    private static readonly IReadOnlyList<RemoteCommandDefinition> AllCommands = new[]
    {
        new RemoteCommandDefinition("nav.back", "Back", "Alt+Left", "Navigation"),
        new RemoteCommandDefinition("nav.backAlt", "Back (alternate)", "Alt+B", "Navigation"),
        new RemoteCommandDefinition("nav.forward", "Forward", "Alt+Right", "Navigation"),
        new RemoteCommandDefinition("nav.home", "Home", "Home", "Navigation"),
        new RemoteCommandDefinition("nav.scrollUp", "Page Up", "PageUp", "Navigation"),
        new RemoteCommandDefinition("nav.scrollDown", "Page Down", "PageDown", "Navigation"),
        new RemoteCommandDefinition("nav.end", "End", "End", "Navigation"),

        new RemoteCommandDefinition("play.toggle", "Play / Pause", "Space", "Playback"),
        new RemoteCommandDefinition("play.toggleAlt", "Play / Pause (alternate)", "Ctrl+P", "Playback"),
        new RemoteCommandDefinition("play.selected", "Play Selected", "Ctrl+Shift+P", "Playback"),
        new RemoteCommandDefinition("play.stop", "Stop", "Ctrl+Shift+S", "Playback"),
        new RemoteCommandDefinition("play.previous", "Previous", "Ctrl+B", "Playback"),
        new RemoteCommandDefinition("play.next", "Next", "Ctrl+F", "Playback"),
        new RemoteCommandDefinition("play.rewind", "Rewind", "Shift+Left", "Playback"),
        new RemoteCommandDefinition("play.fastForward", "Fast Forward", "Shift+Right", "Playback"),
        new RemoteCommandDefinition("play.skipBackward", "Skip Backward", "Ctrl+Shift+B", "Playback"),
        new RemoteCommandDefinition("play.skipForward", "Skip Forward", "Ctrl+Shift+F", "Playback"),
        new RemoteCommandDefinition("play.rewindArrow", "Rewind (arrow)", "Left", "Playback"),
        new RemoteCommandDefinition("play.fastForwardArrow", "Fast Forward (arrow)", "Right", "Playback"),

        new RemoteCommandDefinition("chapter.previous", "Previous Chapter", "Ctrl+PageUp", "Chapters"),
        new RemoteCommandDefinition("chapter.next", "Next Chapter", "Ctrl+PageDown", "Chapters"),

        new RemoteCommandDefinition("volume.up", "Volume Up", "F10", "Audio"),
        new RemoteCommandDefinition("volume.down", "Volume Down", "F9", "Audio"),
        new RemoteCommandDefinition("volume.mute", "Mute", "F8", "Audio"),
        new RemoteCommandDefinition("volume.muteAlt", "Mute (alternate)", "M", "Audio"),

        new RemoteCommandDefinition("play.audio", "Next Audio Track", "Ctrl+Shift+A", "Audio Tracks"),
        new RemoteCommandDefinition("play.subtitle", "Toggle / Cycle Subtitles", "Ctrl+U", "Subtitles"),
        new RemoteCommandDefinition("play.fullscreen", "Fullscreen", "F", "Display")
    };

    private static readonly IReadOnlyDictionary<string, RemoteCommandDefinition> ById =
        AllCommands.ToDictionary(c => c.Id, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> Aliases = BuildAliases();

    private static Dictionary<string, string> BuildAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var command in AllCommands)
        {
            aliases[command.Id] = command.Id;
            var generated = command.Id.Replace('.', '_').ToUpperInvariant();
            if (!aliases.ContainsKey(generated)) aliases[generated] = command.Id;
        }
        aliases["NEXT_CHAPTER"] = "chapter.next";
        aliases["PREVIOUS_CHAPTER"] = "chapter.previous";
        aliases["PLAY_PAUSE"] = "play.toggle";
        aliases["PLAY_TOGGLE"] = "play.toggle";
        aliases["NEXT_AUDIO_TRACK"] = "play.audio";
        aliases["TOGGLE_SUBTITLES"] = "play.subtitle";
        aliases["CYCLE_SUBTITLES"] = "play.subtitle";
        aliases["FULLSCREEN"] = "play.fullscreen";
        return aliases;
    }

    public static IReadOnlyList<RemoteCommandDefinition> All => AllCommands;

    public static RemoteCommandDefinition? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var trimmed = id.Trim();
        if (ById.TryGetValue(trimmed, out var exact)) return exact;
        if (Aliases.TryGetValue(trimmed, out var canonical) && ById.TryGetValue(canonical, out var found))
            return found;
        return null;
    }

    public static string? CanonicalActionId(string? id) => Get(id)?.Id;

    public static Dictionary<string, object> Catalog(RemoteKeyBindingStore? bindings = null) =>
        AllCommands.ToDictionary(
            c => c.Id,
            c => (object)new
            {
                label = c.Label,
                shortcut = bindings is not null
                    ? bindings.GetGesture(c.Id)?.ToDisplayString() ?? "Not set"
                    : RemoteKeyGesture.Parse(c.DefaultGesture).ToDisplayString(),
                category = c.Category
            },
            StringComparer.Ordinal);
}
