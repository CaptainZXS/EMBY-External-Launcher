using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class SettingsView : UserControl
{
    private Window? _hookedWindow;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => HookWindow();
        Unloaded += (_, _) => UnhookWindow();
        DataContextChanged += (_, _) => HookWindow();
    }

    private void HookWindow()
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(window, _hookedWindow)) return;
        UnhookWindow();
        _hookedWindow = window;
        if (_hookedWindow is not null) _hookedWindow.PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    private void UnhookWindow()
    {
        if (_hookedWindow is null) return;
        _hookedWindow.PreviewKeyDown -= OnWindowPreviewKeyDown;
        _hookedWindow = null;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || !vm.IsRecordingRemoteBinding) return;

        if (e.Key == Key.Escape)
        {
            vm.CancelRemoteBindingRecording();
            e.Handled = true;
            return;
        }

        var actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
        var outcome = vm.CaptureRemoteWpfKey(actualKey, Keyboard.Modifiers, out var conflictRow);
        e.Handled = true;
        if (outcome == RemoteBindingCaptureOutcome.Conflict && conflictRow is not null)
        {
            var gesture = vm.PendingRemoteRecordingDisplay;
            var message = $"{(string.IsNullOrWhiteSpace(gesture) ? "This key combination" : gesture)} is already assigned to \"{conflictRow.Label}\".\n\nReplace that existing binding?";
            var result = MessageBox.Show(Window.GetWindow(this), message, "Key binding conflict",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result == MessageBoxResult.Yes)
                vm.ConfirmReplacePendingRemoteBinding(conflictRow);
            else
                vm.KeepRecordingAfterConflict(conflictRow);
        }
    }
}
