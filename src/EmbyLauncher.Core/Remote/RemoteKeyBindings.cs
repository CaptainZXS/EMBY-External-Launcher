using System.Globalization;

namespace EmbyLauncher.Core.Remote;

[Flags]
public enum RemoteKeyModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8
}

/// <summary>Parsed keyboard gesture used by the configurable remote key bindings.</summary>
public readonly record struct RemoteKeyGesture(RemoteKeyModifiers Modifiers, string KeyToken)
{
    public string ToShortcutString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(RemoteKeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(RemoteKeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(RemoteKeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(RemoteKeyModifiers.Win)) parts.Add("Win");
        parts.Add(KeyToken);
        return string.Join("+", parts);
    }

    public string ToDisplayString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(RemoteKeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(RemoteKeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(RemoteKeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(RemoteKeyModifiers.Win)) parts.Add("Win");
        parts.Add(KeyToken);
        return string.Join(" + ", parts);
    }

    public override string ToString() => ToDisplayString();

    public static bool TryParse(string? text, out RemoteKeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(string.IsNullOrWhiteSpace)) return false;

        var modifiers = RemoteKeyModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!TryParseModifier(parts[i], out var modifier)) return false;
            modifiers |= modifier;
        }

        var keyPart = parts[^1];
        if (RemoteKeyTokens.TryNormalizeToken(keyPart, out var token))
        {
            gesture = new RemoteKeyGesture(modifiers, token);
            return true;
        }
        return false;
    }

    public static RemoteKeyGesture Parse(string text) =>
        TryParse(text, out var gesture)
            ? gesture
            : throw new FormatException($"Invalid key gesture: {text}");

    private static bool TryParseModifier(string token, out RemoteKeyModifiers modifier)
    {
        switch (token.Trim().ToLowerInvariant())
        {
            case "ctrl":
            case "control":
                modifier = RemoteKeyModifiers.Ctrl;
                return true;
            case "alt":
                modifier = RemoteKeyModifiers.Alt;
                return true;
            case "shift":
                modifier = RemoteKeyModifiers.Shift;
                return true;
            case "win":
            case "windows":
            case "meta":
            case "super":
                modifier = RemoteKeyModifiers.Win;
                return true;
            default:
                modifier = RemoteKeyModifiers.None;
                return false;
        }
    }
}

public readonly record struct RemoteKeyTokenDefinition(ushort VirtualKey, bool Extended);

public static class RemoteKeyTokens
{
    private static readonly Dictionary<string, RemoteKeyTokenDefinition> Tokens =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<ushort, string> Reverse = new();

    static RemoteKeyTokens()
    {
        for (var i = 0; i < 26; i++)
        {
            var ch = (char)('A' + i);
            Add(ch.ToString(), (ushort)(0x41 + i), false);
        }
        for (var i = 0; i < 10; i++)
            Add(i.ToString(CultureInfo.InvariantCulture), (ushort)(0x30 + i), false);
        for (var i = 1; i <= 24; i++)
            Add("F" + i, (ushort)(0x6F + i), false);

        Add("Space", 0x20, false);
        Add("Enter", 0x0D, false);
        Add("Tab", 0x09, false);
        Add("Esc", 0x1B, false);
        Add("Backspace", 0x08, false);
        Add("Delete", 0x2E, true);
        Add("Insert", 0x2D, true);
        Add("Home", 0x24, true);
        Add("End", 0x23, true);
        Add("PageUp", 0x21, true);
        Add("PageDown", 0x22, true);
        Add("Left", 0x25, true);
        Add("Up", 0x26, true);
        Add("Right", 0x27, true);
        Add("Down", 0x28, true);
        Add("PrintScreen", 0x2C, true);
        Add("Pause", 0x13, false);
        Add("CapsLock", 0x14, false);
        Add("NumLock", 0x90, true);
        Add("ScrollLock", 0x91, false);
        Add("Apps", 0x5D, true);

        Add("NumPad0", 0x60, false);
        Add("NumPad1", 0x61, false);
        Add("NumPad2", 0x62, false);
        Add("NumPad3", 0x63, false);
        Add("NumPad4", 0x64, false);
        Add("NumPad5", 0x65, false);
        Add("NumPad6", 0x66, false);
        Add("NumPad7", 0x67, false);
        Add("NumPad8", 0x68, false);
        Add("NumPad9", 0x69, false);
        Add("Multiply", 0x6A, false);
        Add("Add", 0x6B, false);
        Add("Separator", 0x6C, false);
        Add("Subtract", 0x6D, false);
        Add("Decimal", 0x6E, false);
        Add("Divide", 0x6F, true);

        Add("MediaNextTrack", 0xB0, true);
        Add("MediaPreviousTrack", 0xB1, true);
        Add("MediaStop", 0xB2, true);
        Add("MediaPlayPause", 0xB3, true);
        Add("VolumeMute", 0xAD, true);
        Add("VolumeDown", 0xAE, true);
        Add("VolumeUp", 0xAF, true);

        Add("OemSemicolon", 0xBA, false);
        Add("OemPlus", 0xBB, false);
        Add("OemComma", 0xBC, false);
        Add("OemMinus", 0xBD, false);
        Add("OemPeriod", 0xBE, false);
        Add("OemQuestion", 0xBF, false);
        Add("OemTilde", 0xC0, false);
        Add("OemOpenBrackets", 0xDB, false);
        Add("OemPipe", 0xDC, false);
        Add("OemCloseBrackets", 0xDD, false);
        Add("OemQuotes", 0xDE, false);
        Add("OemBackslash", 0xE2, false);

        Aliases["Escape"] = "Esc";
        Aliases["Return"] = "Enter";
        Aliases["Spacebar"] = "Space";
        Aliases["Del"] = "Delete";
        Aliases["Ins"] = "Insert";
        Aliases["PgUp"] = "PageUp";
        Aliases["PgDn"] = "PageDown";
        Aliases["Prior"] = "PageUp";
        Aliases["Next"] = "PageDown";
        Aliases["LButton"] = "OemOpenBrackets";
        Aliases["RButton"] = "OemCloseBrackets";
        Aliases[";"] = "OemSemicolon";
        Aliases["="] = "OemPlus";
        Aliases[","] = "OemComma";
        Aliases["-"] = "OemMinus";
        Aliases["."] = "OemPeriod";
        Aliases["/"] = "OemQuestion";
        Aliases["`"] = "OemTilde";
        Aliases["["] = "OemOpenBrackets";
        Aliases["\\"] = "OemPipe";
        Aliases["]"] = "OemCloseBrackets";
        Aliases["'"] = "OemQuotes";
    }

    private static readonly Dictionary<string, string> Aliases =
        new(StringComparer.OrdinalIgnoreCase);

    private static void Add(string token, ushort vk, bool extended)
    {
        Tokens[token] = new RemoteKeyTokenDefinition(vk, extended);
        if (!Reverse.ContainsKey(vk)) Reverse[vk] = token;
    }

    public static bool TryNormalizeToken(string? token, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(token)) return false;
        var trimmed = token.Trim();
        if (Aliases.TryGetValue(trimmed, out var aliased)) trimmed = aliased;
        if (!Tokens.ContainsKey(trimmed)) return false;
        canonical = trimmed.Length == 1 && char.IsLetter(trimmed[0])
            ? trimmed.ToUpperInvariant()
            : trimmed;
        return true;
    }

    public static bool TryGetDefinition(string token, out RemoteKeyTokenDefinition definition)
    {
        definition = default;
        if (!TryNormalizeToken(token, out var canonical)) return false;
        return Tokens.TryGetValue(canonical, out definition);
    }

    public static bool TryGetToken(ushort virtualKey, out string token)
    {
        if (Reverse.TryGetValue(virtualKey, out var found))
        {
            token = found;
            return true;
        }
        token = string.Empty;
        return false;
    }

    public static bool IsModifierVirtualKey(ushort vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    public static RemoteKeyGesture? FromVirtualKey(ushort virtualKey, RemoteKeyModifiers modifiers)
    {
        if (IsModifierVirtualKey(virtualKey)) return null;
        if (!TryGetToken(virtualKey, out var token)) return null;
        return new RemoteKeyGesture(modifiers, token);
    }
}

public readonly record struct RemoteKeyChordEvent(ushort VirtualKey, bool Extended, bool IsKeyUp);

public static class RemoteKeyChordBuilder
{
    public static IReadOnlyList<RemoteKeyChordEvent> Build(RemoteKeyGesture gesture)
    {
        if (!RemoteKeyTokens.TryGetDefinition(gesture.KeyToken, out var baseDef))
            throw new FormatException($"Unsupported key token: {gesture.KeyToken}");

        var events = new List<RemoteKeyChordEvent>(12);
        var downModifiers = new List<(RemoteKeyModifiers Flag, ushort Vk)>();
        void AddModifier(RemoteKeyModifiers flag, ushort vk)
        {
            if (!gesture.Modifiers.HasFlag(flag)) return;
            downModifiers.Add((flag, vk));
            events.Add(new RemoteKeyChordEvent(vk, false, false));
        }

        AddModifier(RemoteKeyModifiers.Ctrl, 0x11);
        AddModifier(RemoteKeyModifiers.Alt, 0x12);
        AddModifier(RemoteKeyModifiers.Shift, 0x10);
        AddModifier(RemoteKeyModifiers.Win, 0x5B);

        events.Add(new RemoteKeyChordEvent(baseDef.VirtualKey, baseDef.Extended, false));
        events.Add(new RemoteKeyChordEvent(baseDef.VirtualKey, baseDef.Extended, true));

        for (var i = downModifiers.Count - 1; i >= 0; i--)
            events.Add(new RemoteKeyChordEvent(downModifiers[i].Vk, false, true));
        return events;
    }

    public static IReadOnlyList<RemoteKeyChordEvent> BuildReleaseChord(RemoteKeyGesture gesture)
    {
        if (!RemoteKeyTokens.TryGetDefinition(gesture.KeyToken, out var baseDef))
            return Array.Empty<RemoteKeyChordEvent>();
        var events = new List<RemoteKeyChordEvent>(6)
        {
            new(baseDef.VirtualKey, baseDef.Extended, true),
            new(0x5B, false, true),
            new(0x10, false, true),
            new(0x12, false, true),
            new(0x11, false, true)
        };
        return events;
    }

    public static IReadOnlyList<RemoteKeyChordEvent> ReleaseAllModifiers() => new[]
    {
        new RemoteKeyChordEvent(0x5B, false, true),
        new RemoteKeyChordEvent(0x10, false, true),
        new RemoteKeyChordEvent(0x12, false, true),
        new RemoteKeyChordEvent(0x11, false, true)
    };
}

/// <summary>
/// Thread-safe snapshot of the latest saved Windows key bindings. The remote
/// server uses it for command execution and catalog hints; changing bindings
/// updates connected Android clients without rebuilding the APK.
/// </summary>
public sealed class RemoteKeyBindingStore
{
    private readonly object _lock = new();
    private Dictionary<string, RemoteKeyGesture?> _bindings = new(StringComparer.Ordinal);
    private string _snapshot = string.Empty;

    public event EventHandler? Changed;

    public RemoteKeyBindingStore(IReadOnlyDictionary<string, string>? initial = null)
    {
        UpdateFromSettings(initial, raiseChanged: false);
    }

    public static Dictionary<string, string> Defaults() =>
        RemoteCommands.All.ToDictionary(
            c => c.Id,
            c => c.DefaultGesture,
            StringComparer.OrdinalIgnoreCase);

    public void UpdateFromSettings(IReadOnlyDictionary<string, string>? map, bool raiseChanged = true)
    {
        var next = new Dictionary<string, RemoteKeyGesture?>(StringComparer.Ordinal);
        foreach (var command in RemoteCommands.All)
        {
            string? raw = null;
            var found = false;
            if (map is not null)
            {
                foreach (var pair in map)
                {
                    if (!string.Equals(pair.Key, command.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    raw = pair.Value;
                    found = true;
                    break;
                }
            }
            if (!found) raw = command.DefaultGesture;
            next[command.Id] = string.IsNullOrWhiteSpace(raw)
                ? null
                : RemoteKeyGesture.TryParse(raw, out var parsed) ? parsed : RemoteKeyGesture.Parse(command.DefaultGesture);
        }

        var snapshot = string.Join("\n", next.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key + "=" + (p.Value?.ToShortcutString() ?? string.Empty)));
        bool changed;
        lock (_lock)
        {
            changed = !string.Equals(_snapshot, snapshot, StringComparison.Ordinal);
            _bindings = next;
            _snapshot = snapshot;
        }
        if (raiseChanged && changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public RemoteCommandDefinition? ResolveAction(string? actionId)
    {
        var definition = RemoteCommands.Get(actionId);
        return definition;
    }

    public RemoteKeyGesture? GetGesture(string actionId)
    {
        var definition = RemoteCommands.Get(actionId);
        if (definition is null) return null;
        lock (_lock) return _bindings.TryGetValue(definition.Id, out var gesture) ? gesture : null;
    }

    public string GetShortcutDisplay(string actionId)
    {
        var gesture = GetGesture(actionId);
        return gesture?.ToDisplayString() ?? "Not set";
    }

    public Dictionary<string, string> SnapshotCompact()
    {
        lock (_lock)
        {
            return _bindings.ToDictionary(
                pair => pair.Key,
                pair => pair.Value?.ToShortcutString() ?? string.Empty,
                StringComparer.OrdinalIgnoreCase);
        }
    }

    public Dictionary<string, string> SnapshotDisplay()
    {
        lock (_lock)
        {
            return _bindings.ToDictionary(
                pair => pair.Key,
                pair => pair.Value?.ToDisplayString() ?? string.Empty,
                StringComparer.OrdinalIgnoreCase);
        }
    }

    public Dictionary<string, string> CatalogShortcuts() =>
        RemoteCommands.All.ToDictionary(
            c => c.Id,
            c => GetGesture(c.Id)?.ToDisplayString() ?? "Not set",
            StringComparer.Ordinal);
}
