using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Reusable Windows-style context menu infrastructure.
///
/// Attach <see cref="KindProperty"/> to any FrameworkElement (directly in XAML
/// or through a style). On right-click the menu is rebuilt from the element's
/// kind and data context, so only relevant actions appear and unavailable
/// ones are disabled instead of performing invalid operations.
///
/// Text fields use WPF's routed ApplicationCommands, which deliver native
/// editing behaviour (including Ctrl+C/V/X/A/Z/Y) to the focused TextBox.
/// All custom copy payloads come from Core's secret-free CopyPayload helper.
/// </summary>
public static class ContextMenuBehavior
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind",
        typeof(ContextMenuKind),
        typeof(ContextMenuBehavior),
        new PropertyMetadata(ContextMenuKind.None, OnKindChanged));

    public static void SetKind(DependencyObject element, ContextMenuKind value) =>
        element.SetValue(KindProperty, value);

    public static ContextMenuKind GetKind(DependencyObject element) =>
        (ContextMenuKind)element.GetValue(KindProperty);

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        element.ContextMenuOpening -= OnContextMenuOpening;
        if ((ContextMenuKind)e.NewValue == ContextMenuKind.None) return;

        element.ContextMenu ??= new ContextMenu();
        element.ContextMenuOpening += OnContextMenuOpening;
    }

    private static void OnContextMenuOpening(object? sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement element || element.ContextMenu is null) return;

        var kind = GetKind(element);

        // Routed editing commands act on the focused element. Right-clicking a
        // text field normally focuses it, but make that explicit so Cut/Copy/
        // Paste never target a different field.
        if (kind == ContextMenuKind.TextBox && element is TextBoxBase text && !text.IsFocused)
            text.Focus();

        var items = BuildItems(kind, element);
        element.ContextMenu.Items.Clear();
        foreach (var item in items)
            element.ContextMenu.Items.Add(item);

        // Nothing relevant for this element: suppress an empty menu.
        e.Handled = items.Count == 0;
    }

    internal static List<object> BuildItems(ContextMenuKind kind, FrameworkElement element) => kind switch
    {
        ContextMenuKind.TextBox => TextEditingItems(),
        ContextMenuKind.Text => TextItems(element),
        ContextMenuKind.Profile => ProfileItems(ResolveProfile(element)),
        ContextMenuKind.ConnectionInfo => ProfileItems(App.Connection?.Profile),
        ContextMenuKind.MediaItem => MediaItems(element),
        ContextMenuKind.InfoRow => InfoRowItems(element.DataContext),
        ContextMenuKind.LogEntry => LogEntryItems(element.DataContext),
        _ => new List<object>()
    };

    // ------------------------------------------------------------------ sets

    private static List<object> TextEditingItems() => new()
    {
        CreateItem("Cut", ApplicationCommands.Cut, "Ctrl+X", icon: "✂"),
        CreateItem("Copy", ApplicationCommands.Copy, "Ctrl+C", icon: "⧉"),
        CreateItem("Paste", ApplicationCommands.Paste, "Ctrl+V", icon: "📋"),
        CreateItem("Select All", ApplicationCommands.SelectAll, "Ctrl+A", icon: "▤"),
        CreateSeparator(),
        CreateItem("Undo", ApplicationCommands.Undo, "Ctrl+Z", icon: "↶"),
        CreateItem("Redo", ApplicationCommands.Redo, "Ctrl+Y", icon: "↷"),
        CreateSeparator(),
        CreateItem("Delete", ApplicationCommands.Delete, "Del", icon: "✕")
    };

    private static List<object> TextItems(FrameworkElement element)
    {
        var text = GetText(element);
        return new List<object>
        {
            CreateItem("Copy", CopyCommand(text), "Ctrl+C", icon: "⧉")
        };
    }

    /// <summary>
    /// Actions shared by saved profiles and live server information. Every
    /// value is non-secret; credentials are never part of these payloads.
    /// </summary>
    private static List<object> ProfileItems(ServerProfile? profile)
    {
        var address = CopyPayload.Address(profile?.Url);
        var host = CopyPayload.Host(profile?.Url);
        var port = CopyPayload.Port(profile?.Url);
        var serverId = App.Connection?.ServerId;
        var userId = profile?.UserId ?? App.Connection?.Api?.UserId;
        var summary = CopyPayload.ConnectionSummary(
            profile,
            serverId,
            App.MainVm?.Dashboard.ServerName,
            App.Connection?.Profile?.Username);

        return new List<object>
        {
            CreateItem("Copy connection name", CopyCommand(profile?.Name), icon: "⌂"),
            CreateItem("Copy server address", CopyCommand(address), icon: "🌐"),
            CreateItem("Copy IP / hostname", CopyCommand(host), icon: "◎"),
            CreateItem("Copy port", CopyCommand(port), icon: "⚡"),
            CreateItem("Copy username", CopyCommand(profile?.Username), icon: "☺"),
            CreateItem("Copy user ID", CopyCommand(userId), icon: "◈"),
            CreateItem("Copy server ID", CopyCommand(serverId), icon: "▣"),
            CreateSeparator(),
            CreateItem("Copy relevant information", CopyCommand(summary), icon: "☰")
        };
    }

    private static List<object> MediaItems(FrameworkElement element)
    {
        var item = ResolveItem(element);
        var tile = element.DataContext as ItemTile;
        var api = App.Connection?.Api;
        var authorized = api?.IsAuthenticated == true;
        var mediaUrl = authorized && item?.Id is not null
            ? CopyPayload.SafeMediaUrl(api!.BaseUrl, item.Id, item.MediaSources?.FirstOrDefault()?.Id)
            : string.Empty;
        var path = item is null ? string.Empty : CopyPayload.FilePath(item);
        var info = item is null ? string.Empty : CopyPayload.MediaInfo(item);
        var canUseItem = item?.Id is not null && authorized;

        var play = new RelayCommand(_ => PlayFromMenu(item), _ => canUseItem && App.MainVm is not null);
        var favorite = new RelayCommand(_ => _ = ToggleFavoriteAsync(item, tile),
            _ => canUseItem && tile is not null);
        var played = new RelayCommand(_ => _ = TogglePlayedAsync(item, tile),
            _ => canUseItem && tile is not null);

        return new List<object>
        {
            CreateItem("Play", play),
            CreateItem("Toggle favorite", favorite),
            CreateItem("Toggle watched", played),
            CreateSeparator(),
            CreateItem("Copy title", CopyCommand(item?.Name)),
            CreateItem("Copy media information", CopyCommand(info)),
            CreateItem("Copy file path", CopyCommand(path)),
            CreateItem("Copy media URL", CopyCommand(mediaUrl))
        };
    }

    private static void PlayFromMenu(BaseItemDto? item)
    {
        if (item is null || App.MainVm is null) return;
        var libraryItems = PlaybackQueueNavigator.NormalizeVideoQueue(
            App.MainVm.Library.Items.Select(t => t.Item));
        var queue = libraryItems.Any(i => string.Equals(i.Id, item.Id, StringComparison.OrdinalIgnoreCase))
            ? libraryItems
            : null;
        _ = App.MainVm.PlayItemAsync(item, false, queue, App.MainVm.Library.CurrentFolder);
    }

    private static async Task ToggleFavoriteAsync(BaseItemDto? item, ItemTile? tile)
    {
        var api = App.Connection?.Api;
        if (item?.Id is null || api is null) return;
        var next = !(item.UserData?.IsFavorite ?? false);
        try
        {
            await api.SetFavoriteAsync(item.Id, next);
            tile?.ApplyUserData(favorite: next);
        }
        catch (Exception ex)
        {
            App.Logger?.Warning("Library", $"Could not update favorite state: {ex.Message}");
        }
    }

    private static async Task TogglePlayedAsync(BaseItemDto? item, ItemTile? tile)
    {
        var api = App.Connection?.Api;
        if (item?.Id is null || api is null) return;
        var next = !(item.UserData?.Played ?? false);
        try
        {
            await api.SetPlayedAsync(item.Id, next);
            tile?.ApplyUserData(played: next);
        }
        catch (Exception ex)
        {
            App.Logger?.Warning("Library", $"Could not update played state: {ex.Message}");
        }
    }

    private static List<object> InfoRowItems(object? dataContext)
    {
        if (dataContext is not KeyValuePair<string, string> row) return new List<object>();
        return new List<object>
        {
            CreateItem("Copy value", CopyCommand(row.Value), icon: "⧉"),
            CreateItem("Copy key", CopyCommand(row.Key), icon: "⌁"),
            CreateItem("Copy key and value", CopyCommand($"{row.Key}: {row.Value}"), icon: "☰")
        };
    }

    private static List<object> LogEntryItems(object? dataContext)
    {
        if (dataContext is not LogEntry entry) return new List<object>();
        return new List<object>
        {
            CreateItem("Copy message", CopyCommand(entry.Message), icon: "⧉"),
            CreateItem("Copy category", CopyCommand(entry.Category), icon: "⌁"),
            CreateItem("Copy full entry", CopyCommand(entry.ToString()), icon: "☰")
        };
    }

    // --------------------------------------------------------------- helpers

    private static ServerProfile? ResolveProfile(FrameworkElement element) => element.DataContext switch
    {
        ProfileCardViewModel card => card.Profile,
        SetupViewModel setup => setup.SelectedProfile?.Profile,
        ServerProfile profile => profile,
        _ => App.Connection?.Profile
    };

    private static BaseItemDto? ResolveItem(FrameworkElement element) => element.DataContext switch
    {
        ItemTile tile => tile.Item,
        DetailsViewModel details => details.Item,
        BaseItemDto item => item,
        _ => null
    };

    private static string? GetText(FrameworkElement element) => element switch
    {
        TextBlock block => block.Text,
        TextBox box => box.Text,
        PasswordBox => null, // never offer a copy of a password
        _ => element.DataContext switch
        {
            string text => text,
            KeyValuePair<string, string> row => row.Value,
            _ => element.DataContext?.ToString()
        }
    };

    private static MenuItem CreateItem(string header, ICommand command, string? gesture = null,
        bool enabled = true, string? icon = null)
    {
        var item = new MenuItem
        {
            Header = header,
            InputGestureText = gesture ?? string.Empty,
            Command = command,
            IsEnabled = enabled
        };
        if (icon is not null) item.Icon = icon;
        return item;
    }

    private static Separator CreateSeparator() => new();

    /// <summary>A copy action that disables itself when there is nothing to copy.</summary>
    private static ICommand CopyCommand(string? value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value;
        return new RelayCommand(
            _ => { if (text is not null) ClipboardService.TryCopy(text); },
            _ => text is not null);
    }
}
