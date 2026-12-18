using System.Runtime.InteropServices;
using System.Windows;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Thin wrapper over WPF's native clipboard access (Win32 clipboard via the
/// System.Windows.Clipboard class). Retries briefly because the clipboard can
/// be locked for a few milliseconds by another application.
/// </summary>
public static class ClipboardService
{
    private const int MaxAttempts = 4;
    private const int RetryDelayMs = 20;

    /// <summary>Copies text to the Windows clipboard. Returns false when there is nothing to copy or the clipboard stays locked.</summary>
    public static bool TryCopy(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                Clipboard.SetText(value, TextDataFormat.UnicodeText);
                return true;
            }
            catch (ExternalException) when (attempt < MaxAttempts - 1)
            {
                // Clipboard is temporarily held by another process (COMException
                // derives from ExternalException). Try again on the STA thread.
                System.Threading.Thread.Sleep(RetryDelayMs);
            }
            catch (Exception)
            {
                return false;
            }
        }
        return false;
    }
}
