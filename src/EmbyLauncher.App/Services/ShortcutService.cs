using System.Windows;
using System.Windows.Input;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Translates the persisted shortcut list into real WPF <see cref="KeyBinding"/>s
/// on the main window. Actions without a global command are skipped rather than
/// bound to a no-op.
/// </summary>
public static class ShortcutService
{
    public static int Apply(Window window, KeyboardSettings settings, MainViewModel main)
    {
        window.InputBindings.Clear();
        var applied = 0;
        foreach (var shortcut in settings.Shortcuts)
        {
            if (!TryParseGesture(shortcut.Gesture, out var gesture)) continue;
            var command = ResolveCommand(shortcut.Action, main);
            if (command is null) continue;
            window.InputBindings.Add(new KeyBinding(command, gesture));
            applied++;
        }
        return applied;
    }

    public static ICommand? ResolveCommand(string action, MainViewModel main) => action switch
    {
        "Go home" => main.NavigateDashboardCommand,
        "Go to libraries" => main.NavigateLibrariesCommand,
        "Open settings" => main.NavigateSettingsCommand,
        "Focus search" => main.NavigateSearchCommand,
        "Back" => main.Library.BackCommand,
        _ => null
    };

    /// <summary>Parses gestures such as "Ctrl+F", "Alt+Left" or "Space".</summary>
    public static bool TryParseGesture(string? text, out KeyGesture gesture)
    {
        gesture = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var modifiers = ModifierKeys.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!TryParseModifier(parts[i], out var modifier)) return false;
            modifiers |= modifier;
        }
        if (!Enum.TryParse<Key>(parts[^1], true, out var key)) return false;
        gesture = new KeyGesture(key, modifiers);
        return true;
    }

    private static bool TryParseModifier(string text, out ModifierKeys modifier)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "ctrl" or "control": modifier = ModifierKeys.Control; return true;
            case "alt": modifier = ModifierKeys.Alt; return true;
            case "shift": modifier = ModifierKeys.Shift; return true;
            case "win" or "windows" or "cmd": modifier = ModifierKeys.Windows; return true;
            default: modifier = ModifierKeys.None; return false;
        }
    }
}
