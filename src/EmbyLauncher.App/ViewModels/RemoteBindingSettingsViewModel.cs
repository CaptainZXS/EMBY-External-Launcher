using System.Collections.ObjectModel;
using System.Windows.Input;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Remote;

namespace EmbyLauncher.App.ViewModels;

public enum RemoteBindingCaptureOutcome
{
    Ignored,
    ModifierOnly,
    Invalid,
    Applied,
    Conflict
}

public sealed class RemoteBindingRowViewModel : ObservableObject
{
    private string _gesture = string.Empty;
    private bool _isRecording;

    public RemoteBindingRowViewModel(string actionId, string label, string category, string defaultGesture)
    {
        ActionId = actionId;
        Label = label;
        Category = category;
        DefaultGesture = defaultGesture;
    }

    public string ActionId { get; }
    public string Label { get; }
    public string Category { get; }
    public string DefaultGesture { get; }

    public string Gesture
    {
        get => _gesture;
        set
        {
            if (!Set(ref _gesture, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(DisplayGesture));
            OnPropertyChanged(nameof(HasGesture));
        }
    }

    public bool HasGesture => !string.IsNullOrWhiteSpace(_gesture);

    public bool IsRecording
    {
        get => _isRecording;
        set
        {
            if (!Set(ref _isRecording, value)) return;
            OnPropertyChanged(nameof(DisplayGesture));
            OnPropertyChanged(nameof(RecordButtonText));
        }
    }

    public string RecordButtonText => IsRecording ? "Cancel" : "Record Key";

    public string DisplayGesture
    {
        get
        {
            if (IsRecording) return "Press a key or key combination…";
            if (string.IsNullOrWhiteSpace(_gesture)) return "Not set";
            return RemoteKeyGesture.TryParse(_gesture, out var gesture)
                ? gesture.ToDisplayString()
                : _gesture;
        }
    }
}

public sealed class RemoteBindingGroupViewModel
{
    public RemoteBindingGroupViewModel(string title, IEnumerable<RemoteBindingRowViewModel> items)
    {
        Title = title;
        Items = new ObservableCollection<RemoteBindingRowViewModel>(items);
    }

    public string Title { get; }
    public ObservableCollection<RemoteBindingRowViewModel> Items { get; }
}

public sealed partial class SettingsViewModel
{
    private RemoteBindingRowViewModel? _recordingRemoteBinding;
    private string _remoteRecordingHint = string.Empty;
    private string _remoteBindingStatus = "No unsaved changes.";
    private bool _hasRemoteBindingChanges;

    public ObservableCollection<RemoteBindingGroupViewModel> RemoteBindingGroups { get; } = new();
    public RemoteBindingRowViewModel? RecordingRemoteBinding => _recordingRemoteBinding;
    public bool IsRecordingRemoteBinding => _recordingRemoteBinding is not null;
    public string RemoteRecordingHint { get => _remoteRecordingHint; private set => Set(ref _remoteRecordingHint, value); }
    public string RemoteBindingStatus { get => _remoteBindingStatus; private set => Set(ref _remoteBindingStatus, value); }
    public bool HasRemoteBindingChanges
    {
        get => _hasRemoteBindingChanges;
        private set
        {
            if (!Set(ref _hasRemoteBindingChanges, value)) return;
            SaveRemoteBindingsCommand?.RaiseCanExecuteChanged();
            CancelRemoteBindingsCommand?.RaiseCanExecuteChanged();
        }
    }
    public RemoteKeyGesture? PendingRemoteRecordingGesture { get; private set; }
    public string PendingRemoteRecordingDisplay => PendingRemoteRecordingGesture?.ToDisplayString() ?? string.Empty;

    public RelayCommand? ToggleRecordRemoteBindingCommand { get; private set; }
    public RelayCommand? ClearRemoteBindingCommand { get; private set; }
    public RelayCommand? ResetRemoteBindingCommand { get; private set; }
    public RelayCommand? RestoreDefaultRemoteBindingsCommand { get; private set; }
    public RelayCommand? SaveRemoteBindingsCommand { get; private set; }
    public RelayCommand? CancelRemoteBindingsCommand { get; private set; }
    public RelayCommand? CancelRemoteRecordingCommand { get; private set; }

    private void InitializeRemoteBindings()
    {
        ToggleRecordRemoteBindingCommand = new RelayCommand(obj =>
        {
            if (obj is RemoteBindingRowViewModel row) ToggleRecordRemoteBinding(row);
        });
        ClearRemoteBindingCommand = new RelayCommand(obj =>
        {
            if (obj is RemoteBindingRowViewModel row) ClearRemoteBinding(row);
        });
        ResetRemoteBindingCommand = new RelayCommand(obj =>
        {
            if (obj is RemoteBindingRowViewModel row) ResetRemoteBinding(row);
        });
        RestoreDefaultRemoteBindingsCommand = new RelayCommand(_ => RestoreDefaultRemoteBindings());
        SaveRemoteBindingsCommand = new RelayCommand(_ => SaveRemoteBindings(), _ => HasRemoteBindingChanges);
        CancelRemoteBindingsCommand = new RelayCommand(_ => CancelRemoteBindings(), _ => HasRemoteBindingChanges || IsRecordingRemoteBinding);
        CancelRemoteRecordingCommand = new RelayCommand(_ => CancelRemoteBindingRecording());
        ReloadRemoteBindings();
    }

    private static readonly string[] RemoteBindingCategoryOrder =
    {
        "Navigation", "Playback", "Chapters", "Audio", "Audio Tracks", "Subtitles", "Display"
    };

    public void ReloadRemoteBindings()
    {
        CancelRecordingInternal();
        RemoteBindingGroups.Clear();
        var map = new RemoteKeyBindingStore(_main.Settings.Current.Remote.KeyBindings).SnapshotCompact();
        var byCategory = RemoteCommands.All
            .GroupBy(c => string.IsNullOrWhiteSpace(c.Category) ? "Other" : c.Category)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var orderedTitles = new List<string>();
        foreach (var title in RemoteBindingCategoryOrder)
            if (byCategory.ContainsKey(title)) orderedTitles.Add(title);
        foreach (var title in byCategory.Keys)
            if (!orderedTitles.Contains(title, StringComparer.Ordinal)) orderedTitles.Add(title);

        foreach (var category in orderedTitles)
        {
            var rows = byCategory[category].Select(command =>
            {
                var effective = map.TryGetValue(command.Id, out var value) ? value : command.DefaultGesture;
                return new RemoteBindingRowViewModel(command.Id, command.Label, command.Category, command.DefaultGesture)
                {
                    Gesture = string.IsNullOrWhiteSpace(effective)
                        ? string.Empty
                        : RemoteKeyGesture.TryParse(effective, out var gesture)
                            ? gesture.ToShortcutString()
                            : RemoteKeyGesture.Parse(command.DefaultGesture).ToShortcutString()
                };
            }).ToList();
            RemoteBindingGroups.Add(new RemoteBindingGroupViewModel(category, rows));
        }
        PendingRemoteRecordingGesture = null;
        RemoteRecordingHint = string.Empty;
        HasRemoteBindingChanges = false;
        RemoteBindingStatus = "No unsaved changes.";
        NotifyRemoteRecordingProperties();
    }

    private IEnumerable<RemoteBindingRowViewModel> AllRemoteBindingRows() =>
        RemoteBindingGroups.SelectMany(group => group.Items);

    private Dictionary<string, string> CurrentRemoteBindingMap() =>
        AllRemoteBindingRows().ToDictionary(
            row => row.ActionId,
            row => string.IsNullOrWhiteSpace(row.Gesture)
                ? string.Empty
                : RemoteKeyGesture.TryParse(row.Gesture, out var gesture)
                    ? gesture.ToShortcutString()
                    : row.Gesture,
            StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, string> SavedEffectiveRemoteBindingMap() =>
        new RemoteKeyBindingStore(_main.Settings.Current.Remote.KeyBindings).SnapshotCompact();

    private void UpdateRemoteBindingDirtyState()
    {
        var saved = SavedEffectiveRemoteBindingMap();
        var current = CurrentRemoteBindingMap();
        var changed = RemoteCommands.All.Any(command =>
        {
            saved.TryGetValue(command.Id, out var savedValue);
            current.TryGetValue(command.Id, out var currentValue);
            return !string.Equals(savedValue ?? string.Empty, currentValue ?? string.Empty, StringComparison.Ordinal);
        });
        HasRemoteBindingChanges = changed;
        OnPropertyChanged(nameof(IsRecordingRemoteBinding));
        OnPropertyChanged(nameof(RecordingRemoteBinding));
    }

    public void ToggleRecordRemoteBinding(RemoteBindingRowViewModel? row)
    {
        if (row is null) return;
        if (ReferenceEquals(_recordingRemoteBinding, row))
        {
            CancelRemoteBindingRecording("Recording cancelled.");
            return;
        }
        CancelRecordingInternal();
        _recordingRemoteBinding = row;
        row.IsRecording = true;
        PendingRemoteRecordingGesture = null;
        RemoteRecordingHint = $"Recording \"{row.Label}\" — press a key or key combination… (Esc to cancel)";
        RemoteBindingStatus = "Recording key binding…";
        NotifyRemoteRecordingProperties();
    }

    public void CancelRemoteBindingRecording(string message = "Recording cancelled.")
    {
        if (_recordingRemoteBinding is null) return;
        CancelRecordingInternal();
        RemoteBindingStatus = message;
        NotifyRemoteRecordingProperties();
    }

    private void CancelRecordingInternal()
    {
        if (_recordingRemoteBinding is not null) _recordingRemoteBinding.IsRecording = false;
        _recordingRemoteBinding = null;
        PendingRemoteRecordingGesture = null;
        RemoteRecordingHint = string.Empty;
        NotifyRemoteRecordingProperties();
    }

    private void NotifyRemoteRecordingProperties()
    {
        OnPropertyChanged(nameof(RecordingRemoteBinding));
        OnPropertyChanged(nameof(IsRecordingRemoteBinding));
        OnPropertyChanged(nameof(PendingRemoteRecordingGesture));
        OnPropertyChanged(nameof(PendingRemoteRecordingDisplay));
        CancelRemoteRecordingCommand?.RaiseCanExecuteChanged();
        CancelRemoteBindingsCommand?.RaiseCanExecuteChanged();
    }

    public RemoteBindingCaptureOutcome CaptureRemoteWpfKey(Key key, ModifierKeys modifiers,
        out RemoteBindingRowViewModel? conflictRow)
    {
        conflictRow = null;
        var row = _recordingRemoteBinding;
        if (row is null) return RemoteBindingCaptureOutcome.Ignored;

        if (IsWpfModifierKey(key))
        {
            var held = FormatModifiers(ToRemoteModifiers(modifiers));
            RemoteRecordingHint = string.IsNullOrEmpty(held)
                ? $"Recording \"{row.Label}\" — press a key or key combination… (Esc to cancel)"
                : $"Recording \"{row.Label}\" — modifiers held: {held}. Press a non-modifier key… (Esc to cancel)";
            return RemoteBindingCaptureOutcome.ModifierOnly;
        }

        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey <= 0 || virtualKey > ushort.MaxValue)
        {
            RemoteRecordingHint = "That key is not supported. Press another key or Esc to cancel.";
            return RemoteBindingCaptureOutcome.Invalid;
        }
        var gesture = RemoteKeyTokens.FromVirtualKey((ushort)virtualKey, ToRemoteModifiers(modifiers));
        if (gesture is null)
        {
            RemoteRecordingHint = "That key is not supported. Press another key or Esc to cancel.";
            return RemoteBindingCaptureOutcome.Invalid;
        }
        PendingRemoteRecordingGesture = gesture;
        OnPropertyChanged(nameof(PendingRemoteRecordingGesture));
        OnPropertyChanged(nameof(PendingRemoteRecordingDisplay));

        var canonical = gesture.Value.ToShortcutString();
        conflictRow = AllRemoteBindingRows().FirstOrDefault(other =>
            !ReferenceEquals(other, row) &&
            !string.IsNullOrWhiteSpace(other.Gesture) &&
            string.Equals(other.Gesture, canonical, StringComparison.Ordinal));
        if (conflictRow is not null)
        {
            RemoteRecordingHint = $"{gesture.Value.ToDisplayString()} is already assigned to \"{conflictRow.Label}\". Choose Replace or press another key.";
            RemoteBindingStatus = "Key binding conflict — choose Replace existing or press another key.";
            return RemoteBindingCaptureOutcome.Conflict;
        }

        ApplyGestureToRecordingRow(gesture.Value);
        return RemoteBindingCaptureOutcome.Applied;
    }

    public void ConfirmReplacePendingRemoteBinding(RemoteBindingRowViewModel conflictRow)
    {
        if (_recordingRemoteBinding is null || PendingRemoteRecordingGesture is null) return;
        conflictRow.Gesture = string.Empty;
        var gesture = PendingRemoteRecordingGesture.Value;
        ApplyGestureToRecordingRow(gesture, conflictRow.Label);
    }

    public void KeepRecordingAfterConflict(RemoteBindingRowViewModel conflictRow)
    {
        if (_recordingRemoteBinding is null || PendingRemoteRecordingGesture is null) return;
        RemoteRecordingHint = $"{PendingRemoteRecordingGesture.Value.ToDisplayString()} is already assigned to \"{conflictRow.Label}\". Press another key or Esc to cancel.";
        RemoteBindingStatus = "Key binding conflict — choose Replace existing or press another key.";
    }

    private void ApplyGestureToRecordingRow(RemoteKeyGesture gesture, string? replacedLabel = null)
    {
        var row = _recordingRemoteBinding;
        if (row is null) return;
        row.Gesture = gesture.ToShortcutString();
        row.IsRecording = false;
        _recordingRemoteBinding = null;
        PendingRemoteRecordingGesture = null;
        RemoteRecordingHint = string.Empty;
        RemoteBindingStatus = replacedLabel is null
            ? $"Recorded {gesture.ToDisplayString()} for \"{row.Label}\". Click Save Changes to apply."
            : $"Replaced \"{replacedLabel}\" binding with {gesture.ToDisplayString()} for \"{row.Label}\". Click Save Changes to apply.";
        UpdateRemoteBindingDirtyState();
        NotifyRemoteRecordingProperties();
    }

    public void ClearRemoteBinding(RemoteBindingRowViewModel? row)
    {
        if (row is null) return;
        if (ReferenceEquals(_recordingRemoteBinding, row)) CancelRecordingInternal();
        if (string.IsNullOrEmpty(row.Gesture))
        {
            RemoteBindingStatus = $"\"{row.Label}\" is already unbound.";
            return;
        }
        row.Gesture = string.Empty;
        RemoteBindingStatus = $"Cleared binding for \"{row.Label}\". Click Save Changes to apply.";
        UpdateRemoteBindingDirtyState();
    }

    public void ResetRemoteBinding(RemoteBindingRowViewModel? row)
    {
        if (row is null) return;
        if (ReferenceEquals(_recordingRemoteBinding, row)) CancelRecordingInternal();
        var definition = RemoteCommands.Get(row.ActionId);
        if (definition is null) return;
        var defaultCanonical = RemoteKeyGesture.Parse(definition.DefaultGesture).ToShortcutString();
        var conflicted = AllRemoteBindingRows().FirstOrDefault(other =>
            !ReferenceEquals(other, row) &&
            !string.IsNullOrWhiteSpace(other.Gesture) &&
            string.Equals(other.Gesture, defaultCanonical, StringComparison.Ordinal));
        if (conflicted is not null) conflicted.Gesture = string.Empty;
        row.Gesture = defaultCanonical;
        RemoteBindingStatus = conflicted is null
            ? $"Reset \"{row.Label}\" to {RemoteKeyGesture.Parse(defaultCanonical).ToDisplayString()}. Click Save Changes to apply."
            : $"Reset \"{row.Label}\"; cleared conflicting binding on \"{conflicted.Label}\". Click Save Changes to apply.";
        UpdateRemoteBindingDirtyState();
        NotifyRemoteRecordingProperties();
    }

    public void RestoreDefaultRemoteBindings()
    {
        CancelRecordingInternal();
        foreach (var row in AllRemoteBindingRows())
        {
            var definition = RemoteCommands.Get(row.ActionId);
            row.Gesture = definition is null
                ? string.Empty
                : RemoteKeyGesture.Parse(definition.DefaultGesture).ToShortcutString();
        }
        RemoteBindingStatus = "Default bindings restored in the editor. Click Save Changes to apply.";
        UpdateRemoteBindingDirtyState();
        NotifyRemoteRecordingProperties();
    }

    public void SaveRemoteBindings()
    {
        CancelRecordingInternal();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in AllRemoteBindingRows())
        {
            if (string.IsNullOrWhiteSpace(row.Gesture))
            {
                map[row.ActionId] = string.Empty;
                continue;
            }
            if (!RemoteKeyGesture.TryParse(row.Gesture, out var gesture))
            {
                RemoteBindingStatus = $"Invalid key combination for \"{row.Label}\".";
                return;
            }
            var canonical = gesture.ToShortcutString();
            if (seen.TryGetValue(canonical, out var otherLabel))
            {
                RemoteBindingStatus = $"{gesture.ToDisplayString()} is assigned to both \"{otherLabel}\" and \"{row.Label}\". Resolve the conflict before saving.";
                return;
            }
            seen[canonical] = row.Label;
            map[row.ActionId] = canonical;
            row.Gesture = canonical;
        }
        var previous = new Dictionary<string, string>(_main.Settings.Current.Remote.KeyBindings,
            StringComparer.OrdinalIgnoreCase);
        _main.Settings.Current.Remote.KeyBindings = map;
        var save = _main.Settings.Save();
        if (!save.Success)
        {
            _main.Settings.Current.Remote.KeyBindings = previous;
            RemoteBindingStatus = "Could not save key bindings: " + (save.Error ?? "storage error");
            _main.Logger.Warning("Remote", RemoteBindingStatus);
            _main.ShowToast(RemoteBindingStatus);
            return;
        }
        HasRemoteBindingChanges = false;
        RemoteBindingStatus = "Key bindings saved and applied to the Remote server.";
        NotifyRemoteRecordingProperties();
    }

    public void CancelRemoteBindings()
    {
        CancelRecordingInternal();
        ReloadRemoteBindings();
        RemoteBindingStatus = "Changes discarded.";
    }

    public Dictionary<string, string> BuildRemoteBindingMapForSave() => CurrentRemoteBindingMap();

    private static bool IsWpfModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or
        Key.System or Key.None;

    private static RemoteKeyModifiers ToRemoteModifiers(ModifierKeys modifiers)
    {
        var result = RemoteKeyModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= RemoteKeyModifiers.Ctrl;
        if (modifiers.HasFlag(ModifierKeys.Alt)) result |= RemoteKeyModifiers.Alt;
        if (modifiers.HasFlag(ModifierKeys.Shift)) result |= RemoteKeyModifiers.Shift;
        if (modifiers.HasFlag(ModifierKeys.Windows)) result |= RemoteKeyModifiers.Win;
        return result;
    }

    private static string FormatModifiers(RemoteKeyModifiers modifiers)
    {
        var parts = new List<string>(4);
        if (modifiers.HasFlag(RemoteKeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (modifiers.HasFlag(RemoteKeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(RemoteKeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(RemoteKeyModifiers.Win)) parts.Add("Win");
        return string.Join(" + ", parts);
    }
}
