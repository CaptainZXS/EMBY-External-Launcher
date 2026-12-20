using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Remote;

namespace EmbyLauncher.App.Services.Remote;

/// <summary>
/// Routes logical remote actions to the configured Windows key injection, while
/// preserving direct playback control when Emby External Launcher itself is the
/// active foreground media player. Mouse actions always go through the native
/// Windows mouse injector into the currently active foreground application.
/// </summary>
public sealed class RemoteCommandRouter : IRemoteCommandExecutor
{
    private readonly MainViewModel _main;
    private readonly EmbyRemotePlaybackController _directPlayback;
    private readonly RemoteInputExecutor _inputExecutor;

    public RemoteCommandRouter(MainViewModel main, RemoteKeyBindingStore bindings,
        IRemoteInputInjector injector)
    {
        _main = main;
        _directPlayback = new EmbyRemotePlaybackController(main);
        _inputExecutor = new RemoteInputExecutor(bindings, injector, main.Logger);
    }

    public async Task<RemoteCommandResult> ExecuteKeyboardActionAsync(string actionId, CancellationToken ct = default)
    {
        var definition = RemoteCommands.Get(actionId);
        if (definition is null)
            return RemoteCommandResult.Fail("UNKNOWN_COMMAND",
                "Unknown action. Only predefined logical actions are accepted.");

        if (await ShouldUseDirectLauncherControlAsync(definition, ct).ConfigureAwait(false))
            return await _directPlayback.ExecuteAsync(definition.Id, ct).ConfigureAwait(false);

        return await _inputExecutor.ExecuteKeyboardActionAsync(definition.Id, ct).ConfigureAwait(false);
    }

    public Task<RemoteCommandResult> ExecuteMouseActionAsync(RemoteMouseCommand command, CancellationToken ct = default) =>
        _inputExecutor.ExecuteMouseActionAsync(command, ct);

    public void ReleaseAllInputs() => _inputExecutor.ReleaseAllInputs();

    private async Task<bool> ShouldUseDirectLauncherControlAsync(RemoteCommandDefinition definition,
        CancellationToken ct)
    {
        var playback = _main.Connection.Playback;
        if (!IsLauncherForeground())
        {
            // A managed external-player session belongs to the launcher even
            // while the external window is foreground: transport commands
            // (including previous/next content swapping) must drive that
            // session through its adapter instead of injecting raw keys.
            return playback?.IsExternalPlayback == true &&
                   playback.Session.HasSession &&
                   IsExternalTransportCommand(definition.Id);
        }
        try
        {
            var state = await _directPlayback.GetStateAsync(ct).ConfigureAwait(false);
            if (state.HasMedia) return true;
        }
        catch { /* fall through to key injection */ }

        if (_main.CurrentPage is AppPage.VideoPlayer or AppPage.AudioPlayer) return true;
        return definition.Id.StartsWith("nav.", StringComparison.Ordinal) ||
               definition.Id == "play.selected";
    }

    private static bool IsExternalTransportCommand(string id) => id is
        "play.toggle" or "play.toggleAlt" or "play.stop" or "play.previous" or "play.next" or
        "play.rewind" or "play.rewindArrow" or "play.fastForward" or "play.fastForwardArrow" or
        "play.skipBackward" or "play.skipForward";

    private static bool IsLauncherForeground()
    {
        try
        {
            var window = Application.Current?.MainWindow;
            if (window is null) return false;
            var handle = new WindowInteropHelper(window).Handle;
            return handle != IntPtr.Zero && GetForegroundWindow() == handle;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
