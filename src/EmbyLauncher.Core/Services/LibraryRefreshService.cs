using System.Net;
using Emby.ApiClient.Api;
using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;
using RestSharp;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Real Emby library refresh coordinator. Sends POST Library/Refresh, identifies
/// the corresponding scheduled scan task and polls GET ScheduledTasks for real
/// progress/state until the server reports completion, failure or cancellation.
/// No item counts or progress percentages are simulated.
/// </summary>
public sealed class LibraryRefreshService
{
    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;
    private readonly int _pollMilliseconds;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LibraryRefreshService(EmbyApiClient api, AppLogger logger, int pollMilliseconds = 800)
    {
        _api = api;
        _logger = logger;
        _pollMilliseconds = Math.Clamp(pollMilliseconds, 50, 10000);
    }

    public bool IsMonitoring { get; private set; }
    public TaskInfo? LastTask { get; private set; }

    public static bool IsScanTask(TaskInfo task)
    {
        var key = task.Key ?? string.Empty;
        var name = task.Name ?? string.Empty;
        return key.Contains("RefreshLibrary", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Scan Media Library", StringComparison.OrdinalIgnoreCase) ||
               (name.Contains("Library", StringComparison.OrdinalIgnoreCase) &&
                name.Contains("Scan", StringComparison.OrdinalIgnoreCase));
    }

    public async Task<TaskInfo?> FindScanTaskAsync(CancellationToken ct = default)
    {
        var api = new ScheduledTaskServiceApi(_api.OfficialClient);
        var response = await api.GetScheduledtasks(null, null).WaitAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessful || response.Data is null) return null;
        return response.Data.FirstOrDefault(IsScanTask);
    }

    public async Task<TaskInfo?> CheckExistingScanAsync(CancellationToken ct = default)
    {
        var task = await FindScanTaskAsync(ct).ConfigureAwait(false);
        return task is { State: TaskState.Running or TaskState.Cancelling } ? task : null;
    }

    /// <summary>
    /// Starts a real server-side library scan (or attaches to an already running
    /// one) and reports server task progress until the server finishes.
    /// </summary>
    public async Task<LibraryRefreshProgress> RefreshAsync(
        IProgress<LibraryRefreshProgress> progress, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        IsMonitoring = true;
        try
        {
            return await RefreshCoreAsync(progress, ct).ConfigureAwait(false);
        }
        finally
        {
            IsMonitoring = false;
            _gate.Release();
        }
    }

    /// <summary>Attaches progress monitoring to a scan already running on the server.</summary>
    public async Task<LibraryRefreshProgress> MonitorRunningAsync(
        IProgress<LibraryRefreshProgress> progress, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        IsMonitoring = true;
        try
        {
            var task = await CheckExistingScanAsync(ct).ConfigureAwait(false);
            if (task is null)
                return new LibraryRefreshProgress { State = LibraryRefreshState.Idle, Message = "No library scan is running on the server." };
            LastTask = task;
            progress.Report(new LibraryRefreshProgress
            {
                State = LibraryRefreshState.Scanning,
                TaskName = task.Name ?? "Scan Media Library",
                ProgressPercent = task.CurrentProgressPercentage,
                Message = "Monitoring the running Emby library scan."
            });
            return await MonitorTaskAsync(task.Id, task, observedRunning: true, minStartUtc: null,
                progress, ct).ConfigureAwait(false);
        }
        finally
        {
            IsMonitoring = false;
            _gate.Release();
        }
    }

    private async Task<LibraryRefreshProgress> RefreshCoreAsync(
        IProgress<LibraryRefreshProgress> progress, CancellationToken ct)
    {
        progress.Report(new LibraryRefreshProgress
        {
            State = LibraryRefreshState.Requesting,
            Message = "Contacting Emby to start a library refresh..."
        });
        var before = await FindScanTaskAsync(ct).ConfigureAwait(false);
        if (before is not null) LastTask = before;
        var baselineStart = before?.LastExecutionResult?.StartTimeUtc;
        var taskName = before?.Name ?? "Scan Media Library";

        if (before is { State: TaskState.Running or TaskState.Cancelling })
        {
            progress.Report(new LibraryRefreshProgress
            {
                State = LibraryRefreshState.Scanning,
                TaskName = taskName,
                ProgressPercent = before.CurrentProgressPercentage,
                Message = "A library scan is already running on the server; monitoring real progress."
            });
            return await MonitorTaskAsync(before.Id, before, observedRunning: true, minStartUtc: null,
                progress, ct).ConfigureAwait(false);
        }

        // Official documented endpoint: POST Library/Refresh.
        var libraryApi = new LibraryServiceApi(_api.OfficialClient);
        var triggeredAtUtc = DateTimeOffset.UtcNow;
        RestResponse<object> request;
        try
        {
            request = await libraryApi.PostLibraryRefresh().WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (UnauthorizedException ex)
        {
            return Failed("Permission denied. " + ex.Message);
        }
        catch (Exception ex)
        {
            return Failed("Could not request a library refresh: " + ex.Message);
        }
        if (request.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return Failed("Permission denied. The connected account cannot refresh the library on this server.");
        if (!request.IsSuccessful)
            return Failed("The Emby server rejected the refresh request (HTTP " + (int?)request.StatusCode + ").");

        _logger.Info("Storage", "POST Library/Refresh accepted by the Emby server.");

        // Wait briefly for the server to expose the scan task as Running or to
        // record a new execution result; never duplicate a running refresh.
        TaskInfo? active = null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            await DelayAsync(Math.Min(400, _pollMilliseconds), ct).ConfigureAwait(false);
            var current = await FindScanTaskAsync(ct).ConfigureAwait(false);
            if (current is null) continue;
            LastTask = current;
            if (current.State is TaskState.Running or TaskState.Cancelling ||
                IsNewResult(current, baselineStart, triggeredAtUtc))
            {
                active = current;
                break;
            }
        }

        if (active is null && before is not null)
        {
            // Some servers queue the refresh task without transitioning through
            // Running quickly; starting the known scan task guarantees progress.
            var taskApi = new ScheduledTaskServiceApi(_api.OfficialClient);
            RestResponse<object> startResponse;
            try
            {
                startResponse = await taskApi.PostScheduledtasksRunningById(before.Id).WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                return Failed("Could not start the Emby library scan task: " + ex.Message);
            }
            if (startResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Failed("Permission denied. The connected account cannot start the library scan task.");
            if (!startResponse.IsSuccessful)
                return Failed("The Emby server rejected starting the library scan task (HTTP " + (int?)startResponse.StatusCode + ").");
            _logger.Info("Storage", "Started the library scan task '" + before.Name + "'.");
            active = await FindScanTaskAsync(ct).ConfigureAwait(false);
        }

        if (active is null)
        {
            return new LibraryRefreshProgress
            {
                State = LibraryRefreshState.Completed,
                TaskName = taskName,
                Message = "Emby accepted the refresh request, but this server did not expose a library scan task for progress reporting. Library data will be reloaded."
            };
        }

        progress.Report(new LibraryRefreshProgress
        {
            State = LibraryRefreshState.Scanning,
            TaskName = active.Name ?? taskName,
            ProgressPercent = active.CurrentProgressPercentage,
            Message = "Emby is scanning the library."
        });
        return await MonitorTaskAsync(active.Id, active,
            observedRunning: active.State is TaskState.Running or TaskState.Cancelling,
            minStartUtc: triggeredAtUtc, progress, ct).ConfigureAwait(false);

        LibraryRefreshProgress Failed(string message)
        {
            _logger.Warning("Storage", message);
            return new LibraryRefreshProgress { State = LibraryRefreshState.Failed, Message = message, ServerReportedFailure = true };
        }
    }

    private static bool IsNewResult(TaskInfo task, DateTimeOffset? baselineStart, DateTimeOffset triggeredAtUtc)
    {
        var result = task.LastExecutionResult;
        if (result is null) return false;
        if (baselineStart is { } baseline && result.StartTimeUtc is { } start && start > baseline)
            return true;
        return result.StartTimeUtc is { } triggeredStart &&
               triggeredStart >= triggeredAtUtc - TimeSpan.FromSeconds(10);
    }

    private async Task<LibraryRefreshProgress> MonitorTaskAsync(
        string taskId, TaskInfo initial, bool observedRunning, DateTimeOffset? minStartUtc,
        IProgress<LibraryRefreshProgress> progress, CancellationToken ct)
    {
        var task = initial;
        var sawRunning = observedRunning;
        var taskName = task.Name ?? "Scan Media Library";
        var idleDeadline = DateTimeOffset.UtcNow.AddSeconds(90);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (task.State is TaskState.Running or TaskState.Cancelling) sawRunning = true;
            var result = task.LastExecutionResult;
            var hasFinishedResult = result is not null && result.EndTimeUtc is not null;
            var resultBelongsToThisRun = result is not null &&
                (minStartUtc is null || (result.StartTimeUtc ?? result.EndTimeUtc) >= minStartUtc.Value - TimeSpan.FromSeconds(10));
            var finished = task.State == TaskState.Idle && hasFinishedResult &&
                           (sawRunning || resultBelongsToThisRun);
            if (finished) break;

            if (!sawRunning && !hasFinishedResult && DateTimeOffset.UtcNow > idleDeadline)
            {
                return new LibraryRefreshProgress
                {
                    State = LibraryRefreshState.MonitoringStopped,
                    TaskName = taskName,
                    Message = "Emby accepted the refresh request, but the scan task did not report progress or a result. Reload storage after the server finishes."
                };
            }

            progress.Report(new LibraryRefreshProgress
            {
                State = task.State == TaskState.Cancelling ? LibraryRefreshState.Completing : LibraryRefreshState.Scanning,
                TaskName = taskName,
                ProgressPercent = task.CurrentProgressPercentage,
                Message = task.CurrentProgressPercentage is { } pct
                    ? $"{taskName} — {pct:0}%"
                    : taskName + (task.State == TaskState.Running ? " — running" : " — queued")
            });
            await DelayAsync(_pollMilliseconds, ct).ConfigureAwait(false);
            var latest = await FindScanTaskAsync(ct).ConfigureAwait(false);
            if (latest is not null && string.Equals(latest.Id, taskId, StringComparison.OrdinalIgnoreCase))
                task = latest;
            else
            {
                var byId = new ScheduledTaskServiceApi(_api.OfficialClient);
                var single = await byId.GetScheduledtasksById(taskId).WaitAsync(ct).ConfigureAwait(false);
                if (single.IsSuccessful && single.Data is not null) task = single.Data;
            }
            LastTask = task;
        }

        var finalResult = task.LastExecutionResult!;
        var status = finalResult.Status;
        if (status == TaskCompletionStatus.Failed)
        {
            var error = string.IsNullOrWhiteSpace(finalResult.ErrorMessage)
                ? finalResult.LongErrorMessage ?? "The server reported a failed library scan."
                : finalResult.ErrorMessage;
            return new LibraryRefreshProgress
            {
                State = LibraryRefreshState.Failed,
                TaskName = taskName,
                ProgressPercent = task.CurrentProgressPercentage,
                Message = "Library scan failed: " + error,
                ServerReportedFailure = true
            };
        }
        if (status is TaskCompletionStatus.Cancelled or TaskCompletionStatus.Aborted)
        {
            return new LibraryRefreshProgress
            {
                State = LibraryRefreshState.Cancelled,
                TaskName = taskName,
                ProgressPercent = task.CurrentProgressPercentage,
                Message = "The server cancelled the library scan.",
                ServerReportedCancellation = true
            };
        }
        return new LibraryRefreshProgress
        {
            State = LibraryRefreshState.Completed,
            TaskName = taskName,
            ProgressPercent = 100,
            Message = "Emby reported the library scan as completed."
        };
    }

    /// <summary>Requests server-side cancellation via DELETE ScheduledTasks/Running/{id}.</summary>
    public async Task<bool> StopScanAsync(CancellationToken ct = default)
    {
        var task = await FindScanTaskAsync(ct).ConfigureAwait(false);
        if (task is null || task.State is not (TaskState.Running or TaskState.Cancelling)) return false;
        try
        {
            var api = new ScheduledTaskServiceApi(_api.OfficialClient);
            var response = await api.DeleteScheduledtasksRunningById(task.Id).WaitAsync(ct).ConfigureAwait(false);
            if (response.IsSuccessful)
            {
                _logger.Info("Storage", "Requested cancellation of the library scan task '" + task.Name + "'.");
                return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning("Storage", "Could not stop the library scan: " + ex.Message);
            return false;
        }
    }

    private static async Task DelayAsync(int milliseconds, CancellationToken ct)
    {
        try { await Task.Delay(milliseconds, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    }
}
