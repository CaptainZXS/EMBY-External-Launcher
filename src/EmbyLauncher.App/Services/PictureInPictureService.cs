using System.Windows;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.App.Views;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Owns the single borderless Picture-in-Picture window for the built-in video
/// player. The main window is hidden while PiP is active and restored when the
/// user returns to the normal player or closes PiP. The existing playback
/// engine/session is reused; nothing is recreated.
/// </summary>
public static class PictureInPictureService
{
    private static VideoPlayerViewModel? _vm;
    private static Window? _mainWindow;
    private static PictureInPictureWindow? _window;
    private static bool _shuttingDown;

    public static bool IsOpen => _window is not null;
    public static PictureInPictureWindow? CurrentWindow => _window;

    public static void Initialize(VideoPlayerViewModel vm, Window mainWindow)
    {
        _vm = vm;
        _mainWindow = mainWindow;
        _shuttingDown = false;
    }

    public static void Toggle(VideoPlayerViewModel vm)
    {
        if (IsOpen) Close();
        else Open(vm);
    }

    public static bool Open(VideoPlayerViewModel vm)
    {
        if (IsOpen) return true;
        if (!vm.IsPictureInPictureAvailable)
        {
            App.Logger?.Info("PiP", "Picture-in-Picture is only available for the built-in player.");
            return false;
        }
        var main = _mainWindow ?? Application.Current?.MainWindow;
        if (main is null) return false;
        try
        {
            var mode = App.Settings?.Current.PictureInPicture.PinMode ?? PipPinMode.Always;
            var window = new PictureInPictureWindow(vm, mode);
            window.Closed += (_, _) => OnWindowClosed(window, vm, main);
            _window = window;
            _vm = vm;
            _mainWindow = main;
            vm.IsPictureInPictureActive = true;
            main.Hide();
            window.Show();
            window.Activate();
            App.Logger?.Info("PiP", $"Picture-in-Picture opened (pin mode {mode}).");
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.Warning("PiP", $"Could not open Picture-in-Picture: {ex.Message}");
            _window = null;
            vm.IsPictureInPictureActive = false;
            try { if (!main.IsVisible) main.Show(); } catch { /* best effort */ }
            return false;
        }
    }

    public static void Close()
    {
        var window = _window;
        if (window is null) return;
        try { window.Close(); }
        catch (Exception ex)
        {
            App.Logger?.Warning("PiP", $"Could not close Picture-in-Picture: {ex.Message}");
            if (_vm is not null && _mainWindow is not null)
                OnWindowClosed(window, _vm, _mainWindow);
        }
    }

    private static void OnWindowClosed(PictureInPictureWindow window, VideoPlayerViewModel vm, Window main)
    {
        if (!ReferenceEquals(_window, window)) return;
        _window = null;
        vm.IsPictureInPictureActive = false;
        if (_shuttingDown) return;
        try
        {
            if (!main.IsVisible) main.Show();
            main.WindowState = WindowState.Maximized;
            main.Activate();
        }
        catch (Exception ex)
        {
            App.Logger?.Warning("PiP", $"Could not restore main window after PiP: {ex.Message}");
        }
    }

    public static void SavePinMode(PipPinMode mode)
    {
        if (App.Settings is null) return;
        var previous = App.Settings.Current.PictureInPicture.PinMode;
        if (previous == mode) return;
        App.Settings.Current.PictureInPicture.PinMode = mode;
        var save = App.Settings.Save();
        if (!save.Success)
        {
            App.Settings.Current.PictureInPicture.PinMode = previous;
            App.Logger?.Warning("PiP", "Could not save picture-in-picture pin mode: " + save.Error);
        }
    }

    /// <summary>Called during application exit so closing PiP does not re-show the main window.</summary>
    public static void PrepareShutdown()
    {
        _shuttingDown = true;
        var window = _window;
        _window = null;
        try { window?.Close(); } catch { /* app is exiting */ }
    }
}
