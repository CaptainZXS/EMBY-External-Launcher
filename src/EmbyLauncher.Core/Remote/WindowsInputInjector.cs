using System.Runtime.InteropServices;

namespace EmbyLauncher.Core.Remote;

public sealed record RemoteInputResult(bool Ok, string? Error = null)
{
    public static RemoteInputResult Success() => new(true);
    public static RemoteInputResult Fail(string error) => new(false, error);
}

public enum RemoteMouseAction
{
    Move,
    LeftClick,
    RightClick,
    DoubleClick,
    MiddleClick,
    LeftDown,
    LeftUp,
    RightDown,
    RightUp,
    Wheel
}

public sealed record RemoteMouseCommand(RemoteMouseAction Action, int Dx = 0, int Dy = 0, int Delta = 0)
{
    public const int MaxMoveDelta = 2000;
    public const int MaxWheelDelta = 1200;

    public static bool TryParseAction(string? text, out RemoteMouseAction action)
    {
        action = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        switch (text.Trim().ToLowerInvariant())
        {
            case "move": action = RemoteMouseAction.Move; return true;
            case "leftclick": action = RemoteMouseAction.LeftClick; return true;
            case "rightclick": action = RemoteMouseAction.RightClick; return true;
            case "doubleclick": action = RemoteMouseAction.DoubleClick; return true;
            case "middleclick": action = RemoteMouseAction.MiddleClick; return true;
            case "leftdown": action = RemoteMouseAction.LeftDown; return true;
            case "leftup": action = RemoteMouseAction.LeftUp; return true;
            case "rightdown": action = RemoteMouseAction.RightDown; return true;
            case "rightup": action = RemoteMouseAction.RightUp; return true;
            case "wheel": action = RemoteMouseAction.Wheel; return true;
            default: return false;
        }
    }

    public bool Validate(out string error)
    {
        error = string.Empty;
        if (Action == RemoteMouseAction.Move &&
            (Math.Abs(Dx) > MaxMoveDelta || Math.Abs(Dy) > MaxMoveDelta))
        {
            error = $"Mouse movement delta must be between -{MaxMoveDelta} and {MaxMoveDelta}.";
            return false;
        }
        if (Action == RemoteMouseAction.Wheel && Math.Abs(Delta) > MaxWheelDelta)
        {
            error = $"Mouse wheel delta must be between -{MaxWheelDelta} and {MaxWheelDelta}.";
            return false;
        }
        return true;
    }
}

public interface IRemoteInputInjector
{
    RemoteInputResult InjectKeyChord(RemoteKeyGesture gesture);
    RemoteInputResult InjectMouse(RemoteMouseCommand command);
    void ReleaseAllInputs();
}

public interface IRemoteCommandExecutor
{
    Task<RemoteCommandResult> ExecuteKeyboardActionAsync(string actionId, CancellationToken ct = default);
    Task<RemoteCommandResult> ExecuteMouseActionAsync(RemoteMouseCommand command, CancellationToken ct = default);
    void ReleaseAllInputs();
}

/// <summary>
/// Executes whitelisted logical actions with the user's saved key bindings and
/// validates mouse commands before passing them to the Windows input injector.
/// </summary>
public sealed class RemoteInputExecutor : IRemoteCommandExecutor
{
    private readonly RemoteKeyBindingStore _bindings;
    private readonly IRemoteInputInjector _injector;
    private readonly EmbyLauncher.Core.Services.AppLogger? _logger;

    public RemoteInputExecutor(RemoteKeyBindingStore bindings, IRemoteInputInjector injector,
        EmbyLauncher.Core.Services.AppLogger? logger = null)
    {
        _bindings = bindings;
        _injector = injector;
        _logger = logger;
    }

    public Task<RemoteCommandResult> ExecuteKeyboardActionAsync(string actionId, CancellationToken ct = default)
    {
        var definition = RemoteCommands.Get(actionId);
        if (definition is null)
            return Task.FromResult(RemoteCommandResult.Fail("UNKNOWN_COMMAND",
                "Unknown action. Only predefined logical actions are accepted."));
        var gesture = _bindings.GetGesture(definition.Id);
        if (gesture is null)
            return Task.FromResult(RemoteCommandResult.Fail("NO_BINDING",
                $"No key binding is configured for \"{definition.Label}\"."));
        try
        {
            var result = _injector.InjectKeyChord(gesture.Value);
            if (result.Ok)
            {
                _logger?.Debug("Remote", $"Injected action {definition.Id} ({gesture.Value.ToDisplayString()}).");
                return Task.FromResult(RemoteCommandResult.Success());
            }
            _logger?.Warning("Remote", $"Key injection failed for {definition.Id}: {result.Error}");
            return Task.FromResult(RemoteCommandResult.Fail("INJECTION_FAILED",
                result.Error ?? "Windows rejected the key input."));
        }
        catch (Exception ex)
        {
            _logger?.Warning("Remote", $"Key injection failed for {definition.Id}: {ex.Message}");
            try { _injector.ReleaseAllInputs(); } catch { /* best effort */ }
            return Task.FromResult(RemoteCommandResult.Fail("INJECTION_FAILED",
                "Windows rejected the key input."));
        }
    }

    public Task<RemoteCommandResult> ExecuteMouseActionAsync(RemoteMouseCommand command, CancellationToken ct = default)
    {
        if (!command.Validate(out var error))
            return Task.FromResult(RemoteCommandResult.Fail("BAD_REQUEST", error));
        try
        {
            var result = _injector.InjectMouse(command);
            if (result.Ok) return Task.FromResult(RemoteCommandResult.Success());
            _logger?.Warning("Remote", $"Mouse injection failed for {command.Action}: {result.Error}");
            return Task.FromResult(RemoteCommandResult.Fail("INJECTION_FAILED",
                result.Error ?? "Windows rejected the mouse input."));
        }
        catch (Exception ex)
        {
            _logger?.Warning("Remote", $"Mouse injection failed for {command.Action}: {ex.Message}");
            try { _injector.ReleaseAllInputs(); } catch { /* best effort */ }
            return Task.FromResult(RemoteCommandResult.Fail("INJECTION_FAILED",
                "Windows rejected the mouse input."));
        }
    }

    public void ReleaseAllInputs()
    {
        try { _injector.ReleaseAllInputs(); } catch (Exception ex) { _logger?.Debug("Remote", $"Input release warning: {ex.Message}"); }
    }
}

/// <summary>
/// Native Windows keyboard/mouse input injection via user32.dll SendInput.
/// Key chords are atomic; mouse buttons are tracked so a disconnect or server
/// stop can release any held button safely.
/// </summary>
public sealed class WindowsInputInjector : IRemoteInputInjector
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    private readonly object _sync = new();
    private bool _leftDown;
    private bool _rightDown;
    private bool _middleDown;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint cInputs, INPUT[] pInputs, int cbSize);

    /// <summary>Exposed for native layout verification on the current architecture.</summary>
    public static int NativeInputSize => Marshal.SizeOf<INPUT>();

    public RemoteInputResult InjectKeyChord(RemoteKeyGesture gesture)
    {
        IReadOnlyList<RemoteKeyChordEvent> events;
        try
        {
            events = RemoteKeyChordBuilder.Build(gesture);
        }
        catch (Exception ex)
        {
            return RemoteInputResult.Fail(ex.Message);
        }
        if (events.Count == 0) return RemoteInputResult.Fail("No key events were generated.");
        var inputs = events.Select(ToKeyInput).ToArray();
        try
        {
            var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (sent == inputs.Length) return RemoteInputResult.Success();
            ReleaseChordSafely(gesture);
            return RemoteInputResult.Fail($"Windows accepted {sent} of {inputs.Length} key events. No keys were left held.");
        }
        catch (Exception ex)
        {
            ReleaseChordSafely(gesture);
            return RemoteInputResult.Fail("Windows key injection failed: " + ex.Message);
        }
    }

    public RemoteInputResult InjectMouse(RemoteMouseCommand command)
    {
        if (!command.Validate(out var validationError))
            return RemoteInputResult.Fail(validationError);
        try
        {
            lock (_sync)
            {
                switch (command.Action)
                {
                    case RemoteMouseAction.Move:
                        return SendMouseBatch(MouseInput(command.Dx, command.Dy, 0, MOUSEEVENTF_MOVE));
                    case RemoteMouseAction.LeftClick:
                        return SendMouseBatch(
                            MouseInput(0, 0, 0, MOUSEEVENTF_LEFTDOWN),
                            MouseInput(0, 0, 0, MOUSEEVENTF_LEFTUP));
                    case RemoteMouseAction.RightClick:
                        return SendMouseBatch(
                            MouseInput(0, 0, 0, MOUSEEVENTF_RIGHTDOWN),
                            MouseInput(0, 0, 0, MOUSEEVENTF_RIGHTUP));
                    case RemoteMouseAction.MiddleClick:
                        return SendMouseBatch(
                            MouseInput(0, 0, 0, MOUSEEVENTF_MIDDLEDOWN),
                            MouseInput(0, 0, 0, MOUSEEVENTF_MIDDLEUP));
                    case RemoteMouseAction.DoubleClick:
                    {
                        var first = SendMouseBatch(
                            MouseInput(0, 0, 0, MOUSEEVENTF_LEFTDOWN),
                            MouseInput(0, 0, 0, MOUSEEVENTF_LEFTUP));
                        if (!first.Ok) return first;
                        Thread.Sleep(35);
                        return SendMouseBatch(
                            MouseInput(0, 0, 0, MOUSEEVENTF_LEFTDOWN),
                            MouseInput(0, 0, 0, MOUSEEVENTF_LEFTUP));
                    }
                    case RemoteMouseAction.LeftDown:
                    {
                        var result = SendMouseBatch(MouseInput(0, 0, 0, MOUSEEVENTF_LEFTDOWN));
                        if (result.Ok) _leftDown = true;
                        else ReleaseMouseButtonsLocked();
                        return result;
                    }
                    case RemoteMouseAction.LeftUp:
                    {
                        _leftDown = false;
                        return SendMouseBatch(MouseInput(0, 0, 0, MOUSEEVENTF_LEFTUP));
                    }
                    case RemoteMouseAction.RightDown:
                    {
                        var result = SendMouseBatch(MouseInput(0, 0, 0, MOUSEEVENTF_RIGHTDOWN));
                        if (result.Ok) _rightDown = true;
                        else ReleaseMouseButtonsLocked();
                        return result;
                    }
                    case RemoteMouseAction.RightUp:
                    {
                        _rightDown = false;
                        return SendMouseBatch(MouseInput(0, 0, 0, MOUSEEVENTF_RIGHTUP));
                    }
                    case RemoteMouseAction.Wheel:
                        return SendMouseBatch(MouseInput(0, 0, unchecked((uint)command.Delta), MOUSEEVENTF_WHEEL));
                    default:
                        return RemoteInputResult.Fail("Unknown mouse action.");
                }
            }
        }
        catch (Exception ex)
        {
            ReleaseMouseButtons();
            return RemoteInputResult.Fail("Windows mouse injection failed: " + ex.Message);
        }
    }

    public void ReleaseAllInputs()
    {
        ReleaseMouseButtons();
        try
        {
            var inputs = RemoteKeyChordBuilder.ReleaseAllModifiers().Select(ToKeyInput).ToArray();
            if (inputs.Length > 0) SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
        catch { /* best effort */ }
    }

    private void ReleaseMouseButtons()
    {
        lock (_sync) ReleaseMouseButtonsLocked();
    }

    private void ReleaseMouseButtonsLocked()
    {
        var inputs = new List<INPUT>(3);
        if (_leftDown) inputs.Add(MouseInput(0, 0, 0, MOUSEEVENTF_LEFTUP));
        if (_rightDown) inputs.Add(MouseInput(0, 0, 0, MOUSEEVENTF_RIGHTUP));
        if (_middleDown) inputs.Add(MouseInput(0, 0, 0, MOUSEEVENTF_MIDDLEUP));
        _leftDown = false;
        _rightDown = false;
        _middleDown = false;
        if (inputs.Count == 0) return;
        try { SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>()); }
        catch { /* fail-safe */ }
    }

    private static RemoteInputResult SendMouseBatch(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return RemoteInputResult.Success();
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length
            ? RemoteInputResult.Success()
            : RemoteInputResult.Fail($"Windows accepted {sent} of {inputs.Length} mouse events.");
    }

    private void ReleaseChordSafely(RemoteKeyGesture gesture)
    {
        try
        {
            var release = RemoteKeyChordBuilder.BuildReleaseChord(gesture).Select(ToKeyInput).ToArray();
            if (release.Length > 0) SendInput((uint)release.Length, release, Marshal.SizeOf<INPUT>());
        }
        catch { /* best effort */ }
    }

    private static INPUT ToKeyInput(RemoteKeyChordEvent evt)
    {
        var flags = (evt.Extended ? KEYEVENTF_EXTENDEDKEY : 0u) |
                    (evt.IsKeyUp ? KEYEVENTF_KEYUP : 0u);
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = evt.VirtualKey,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
    }

    private static INPUT MouseInput(int dx, int dy, uint mouseData, uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new INPUTUNION
        {
            mi = new MOUSEINPUT
            {
                dx = dx,
                dy = dy,
                mouseData = mouseData,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = UIntPtr.Zero
            }
        }
    };
}
