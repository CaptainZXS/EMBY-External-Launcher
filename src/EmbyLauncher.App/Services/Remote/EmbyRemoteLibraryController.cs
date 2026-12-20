using System.Windows;
using Emby.ApiClient.Model;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Remote;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.Services.Remote;

/// <summary>
/// App-layer implementation of library playback and external-player settings for
/// Media Remote. Library item selection launches the configured external player
/// (PotPlayer by default when enabled) with authenticated Emby streaming URLs,
/// or falls back to the launcher's normal in-app players when the external
/// player is disabled.
/// </summary>
public sealed class EmbyRemoteLibraryController : IRemoteLibraryController
{
    private readonly MainViewModel _main;
    private readonly RemotePlayerSettingsService _playerSettings;
    private readonly EmbyRemotePlaybackController _stateReader;

    public EmbyRemoteLibraryController(MainViewModel main)
    {
        _main = main;
        _playerSettings = new RemotePlayerSettingsService(main.Settings, main.Logger);
        _stateReader = new EmbyRemotePlaybackController(main);
    }

    public Task<RemotePlayerConfiguration> GetPlayerConfigurationAsync(CancellationToken ct = default) =>
        Task.FromResult(_playerSettings.GetConfiguration());

    public Task<RemoteCommandResult> UpdatePlayerConfigurationAsync(RemotePlayerSettingsUpdate? update,
        CancellationToken ct = default) =>
        Task.FromResult(_playerSettings.Apply(update));

    public async Task<RemoteCommandResult> PlayItemAsync(string itemId, IReadOnlyList<string>? queueItemIds,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(itemId))
            return RemoteCommandResult.Fail("BAD_REQUEST", "A media itemId is required.");
        try
        {
            var api = _main.Connection.Api;
            if (api is null)
                return RemoteCommandResult.Fail("EMBY_NOT_CONFIGURED",
                    "Connect to your Emby server in Emby External Launcher on the PC first.");

            BaseItemDto? item;
            try
            {
                item = await api.GetItemWithFieldsAsync(itemId, null, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _main.Logger.Warning("Remote", $"Library item lookup failed for '{itemId}': {ex.Message}");
                item = null;
            }
            if (item is null || string.IsNullOrWhiteSpace(item.Id))
                return RemoteCommandResult.Fail("ITEM_NOT_FOUND",
                    "The selected Emby item was not found on this server.");

            var queue = BuildQueue(item, queueItemIds);
            var externalEnabled = !_main.Settings.Current.Playback.UseInternalVideoPlayer;
            if (externalEnabled)
            {
                var playback = _main.Connection.Playback;
                if (playback is null)
                    return RemoteCommandResult.Fail("NO_PLAYBACK", "Playback is not ready on the PC yet.");

                // External players manage their own window: close any floating PiP.
                PictureInPictureService.Close();
                _main.VideoPlayerVm?.NotifyExternalPlaybackChanged();
                var ok = await playback.StartExternalForcedAsync(item, queue, ct).ConfigureAwait(false);
                _main.VideoPlayerVm?.NotifyExternalPlaybackChanged();
                var state = await _stateReader.GetStateAsync(ct).ConfigureAwait(false);
                if (!ok)
                {
                    var message = playback.LastError ?? "The external player could not be started.";
                    var code = message.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                               message.Contains("PotPlayer", StringComparison.OrdinalIgnoreCase)
                        ? "PLAYER_NOT_INSTALLED"
                        : "PLAYER_ERROR";
                    return RemoteCommandResult.Fail(code, message, state);
                }
                return RemoteCommandResult.Success(state);
            }

            // External player disabled: use the launcher's normal in-app players.
            await RunOnUiAsync(() => _main.PlayItemAsync(item, false, queue)).ConfigureAwait(false);
            var stateAfter = await _stateReader.GetStateAsync(ct).ConfigureAwait(false);
            if (_main.Connection.Playback?.Session.HasSession != true)
                return RemoteCommandResult.Fail("PLAYER_ERROR",
                    "The media could not be started in the launcher on the PC.", stateAfter);
            return RemoteCommandResult.Success(stateAfter);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return RemoteCommandResult.Fail("SERVER_SHUTDOWN", "The request was cancelled.");
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Remote", $"Library item playback failed: {ex.Message}");
            return RemoteCommandResult.Fail("PLAYER_ERROR", "The media could not be started on the PC.");
        }
    }

    private static List<BaseItemDto>? BuildQueue(BaseItemDto current, IReadOnlyList<string>? queueItemIds)
    {
        if (queueItemIds is null || queueItemIds.Count == 0) return null;
        if (!queueItemIds.Any(id => string.Equals(id, current.Id, StringComparison.OrdinalIgnoreCase)))
            return null;
        var result = new List<BaseItemDto>(queueItemIds.Count);
        foreach (var id in queueItemIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            result.Add(string.Equals(id, current.Id, StringComparison.OrdinalIgnoreCase)
                ? current
                : new BaseItemDto { Id = id, Name = string.Empty, Type = string.Empty, MediaType = string.Empty });
        }
        return result.Count > 0 ? result : null;
    }

    private static Task RunOnUiAsync(Func<Task> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return action();
        return dispatcher.InvokeAsync(action).Task.Unwrap();
    }
}
