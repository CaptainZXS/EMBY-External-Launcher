namespace EmbyLauncher.App.Services;

/// <summary>Selects which set of actions a right-click menu offers for an element.</summary>
public enum ContextMenuKind
{
    None = 0,
    /// <summary>Read-only text: Copy.</summary>
    Text,
    /// <summary>Editable text field: full Windows editing actions.</summary>
    TextBox,
    /// <summary>Saved connection profile.</summary>
    Profile,
    /// <summary>Active connection / server information.</summary>
    ConnectionInfo,
    /// <summary>Library tile or media-details screen.</summary>
    MediaItem,
    /// <summary>Key/value server-information row.</summary>
    InfoRow,
    /// <summary>Diagnostics log row.</summary>
    LogEntry
}
