using System.Net;
using Emby.ApiClient.Api;
using Emby.ApiClient.Client;

namespace EmbyLauncher.Core.Services;

/// <summary>Common fields shared by every API outcome.</summary>
public abstract class ApiResultBase
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public bool PermissionDenied { get; init; }
}

/// <summary>A uniform outcome for an API operation: never throws at the UI.</summary>
public sealed class ApiResult<T> : ApiResultBase
{
    public T? Value { get; init; }

    public static ApiResult<T> Ok(T value) => new() { Success = true, Value = value };
    public static ApiResult<T> Fail(string message, bool permissionDenied = false) =>
        new() { Success = false, Message = message, PermissionDenied = permissionDenied };
}

public sealed class ServerDashboardInfo
{
    public string ServerName { get; init; } = "—";
    public string Version { get; init; } = "—";
    public string ServerId { get; init; } = "—";
    public string OperatingSystem { get; init; } = "Not reported";
    public string LocalAddress { get; init; } = "Not reported";
    public string WebSocketPort { get; init; } = "Not reported";
    public bool HasPendingRestart { get; init; }
    public bool SupportsLibraryMonitor { get; init; }
    public int UserCount { get; init; }
    public int LibraryCount { get; init; }
    public int SessionCount { get; init; }
    public string SessionsDetail { get; init; } = string.Empty;
    public string PremiereStatus { get; init; } = "Not reported by the server API";
    public string ProgramDataPath { get; init; } = "Not reported";
    public string TranscodingTempPath { get; init; } = "Not reported";
    public string LogPath { get; init; } = "Not reported";
}

/// <summary>
/// All administrative Emby operations in one place, implemented exclusively
/// with the official generated service APIs. Every call returns an
/// <see cref="ApiResult{T}"/> so a 401/403 is surfaced as a permission error
/// instead of pretending the operation succeeded.
/// </summary>
public sealed class ServerAdministrationService
{
    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;

    public ServerAdministrationService(EmbyApiClient api, AppLogger logger)
    {
        _api = api;
        _logger = logger;
    }

    private Emby.ApiClient.Client.ApiClient Client => _api.OfficialClient;

    private string? UserId => _api.UserId;

    // ------------------------------------------------------------ plumbing

    private async Task<ApiResult<T>> ExecuteAsync<T>(Func<Task<RestSharp.RestResponse<T>>> call,
        string operation)
    {
        try
        {
            var response = await call().ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _logger.Warning("Server", $"{operation}: permission denied ({(int)response.StatusCode}).");
                return ApiResult<T>.Fail(
                    $"Permission denied. The connected account cannot perform '{operation}' on this server.",
                    permissionDenied: true);
            }
            if (!response.IsSuccessful)
            {
                var body = response.Content is { Length: > 0 } content
                    ? AppLogger.Redact(content.Length > 200 ? content[..200] : content)
                    : response.ErrorMessage ?? string.Empty;
                return ApiResult<T>.Fail($"HTTP {(int?)response.StatusCode ?? 0}: {body}");
            }
            if (response.Data is null)
                return ApiResult<T>.Fail("The server returned an empty response.");
            return ApiResult<T>.Ok(response.Data);
        }
        catch (UnauthorizedException ex)
        {
            return ApiResult<T>.Fail(ex.Message, permissionDenied: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning("Server", $"{operation} failed: {ex.Message}");
            return ApiResult<T>.Fail(ex.Message);
        }
    }

    private async Task<ApiResult<bool>> ExecuteAsync(Func<Task<RestSharp.RestResponse<object>>> call,
        string operation)
    {
        var result = await ExecuteAsync<object>(call, operation).ConfigureAwait(false);
        return result.Success
            ? ApiResult<bool>.Ok(true)
            : ApiResult<bool>.Fail(result.Message, result.PermissionDenied);
    }

    private void RequireUser()
    {
        if (string.IsNullOrWhiteSpace(UserId))
            throw new InvalidOperationException("No user context is available for this connection.");
    }

    // ----------------------------------------------------------- dashboard

    public async Task<ServerDashboardInfo> GetDashboardAsync(CancellationToken ct = default)
    {
        var systemApi = new SystemServiceApi(Client);
        var info = await systemApi.GetSystemInfo().ConfigureAwait(false);
        var data = info.Data;

        var usersResult = await GetUsersAsync(ct).ConfigureAwait(false);
        var librariesResult = await GetLibrariesAsync(ct).ConfigureAwait(false);
        var sessionsResult = await GetSessionsAsync(ct).ConfigureAwait(false);

        var sessions = sessionsResult.Value ?? new List<SessionSessionInfo>();
        return new ServerDashboardInfo
        {
            ServerName = data?.ServerName ?? "—",
            Version = data?.Version ?? "—",
            ServerId = data?.Id ?? "—",
            OperatingSystem = data?.OperatingSystemDisplayName ?? data?.OperatingSystem ?? "Not reported",
            LocalAddress = data?.LocalAddresses is { Count: > 0 } addresses
                ? string.Join(", ", addresses)
                : data?.LocalAddress ?? "Not reported",
            WebSocketPort = data?.WebSocketPortNumber?.ToString() ?? "Not reported",
            HasPendingRestart = data?.HasPendingRestart == true,
            SupportsLibraryMonitor = data?.SupportsLibraryMonitor == true,
            UserCount = usersResult.Value?.Count ?? 0,
            LibraryCount = librariesResult.Value?.Count ?? 0,
            SessionCount = sessions.Count,
            SessionsDetail = sessions.Count == 0
                ? "No active sessions"
                : string.Join(" · ", sessions.Select(s =>
                    $"{s.UserName ?? s.DeviceName ?? "Session"} ({s._Client ?? s.DeviceName ?? "client"})")),
            ProgramDataPath = data?.ProgramDataPath ?? "Not reported",
            TranscodingTempPath = data?.TranscodingTempPath ?? "Not reported",
            LogPath = data?.LogPath ?? "Not reported"
        };
    }

    public async Task<ApiResult<List<SessionSessionInfo>>> GetSessionsAsync(CancellationToken ct = default)
    {
        try
        {
            var sessions = await _api.GetSessionsAsync(ct).ConfigureAwait(false);
            return ApiResult<List<SessionSessionInfo>>.Ok(sessions);
        }
        catch (UnauthorizedException ex)
        {
            return ApiResult<List<SessionSessionInfo>>.Fail(ex.Message, permissionDenied: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ApiResult<List<SessionSessionInfo>>.Fail(ex.Message);
        }
    }

    // --------------------------------------------------------------- users

    public async Task<ApiResult<List<UserDto>>> GetUsersAsync(CancellationToken ct = default)
    {
        var api = new UserServiceApi(Client);
        var result = await ExecuteAsync(() => api.GetUsersQuery(null, null, null, null, null, null),
            "list users").ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<UserDto>>.Ok(result.Value?.Items ?? new List<UserDto>())
            : ApiResult<List<UserDto>>.Fail(result.Message, result.PermissionDenied);
    }

    public async Task<ApiResult<UserDto>> CreateUserAsync(string name, string? password,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return ApiResult<UserDto>.Fail("A user name is required.");
        var api = new UserServiceApi(Client);
        var created = await ExecuteAsync(
            () => api.PostUsersNew(new CreateUserByName { Name = name.Trim() }),
            "create user").ConfigureAwait(false);
        if (!created.Success || created.Value is null)
            return ApiResult<UserDto>.Fail(created.Message, created.PermissionDenied);

        if (!string.IsNullOrWhiteSpace(password))
        {
            var pwd = await ExecuteAsync(
                () => api.PostUsersByIdPassword(
                    new UpdateUserPassword { Id = created.Value.Id, NewPw = password },
                    created.Value.Id),
                "set password").ConfigureAwait(false);
            if (!pwd.Success)
                return ApiResult<UserDto>.Fail($"User created, but the password could not be set: {pwd.Message}",
                    pwd.PermissionDenied);
        }

        _logger.Info("Server", $"Created user '{name}'.");
        return ApiResult<UserDto>.Ok(created.Value);
    }

    public async Task<ApiResult<bool>> DeleteUserAsync(string userId, CancellationToken ct = default)
    {
        var api = new UserServiceApi(Client);
        var result = await ExecuteAsync(() => api.PostUsersByIdDelete(userId), "delete user")
            .ConfigureAwait(false);
        if (result.Success) _logger.Info("Server", $"Deleted user {userId}.");
        return result;
    }

    public async Task<ApiResult<UserDto>> SetUserAdministratorAsync(string userId, bool isAdmin,
        CancellationToken ct = default)
    {
        var api = new UserServiceApi(Client);
        var user = await ExecuteAsync(() => api.GetUsersById(userId), "load user").ConfigureAwait(false);
        if (!user.Success || user.Value is null)
            return ApiResult<UserDto>.Fail(user.Message, user.PermissionDenied);

        var policy = user.Value.Policy ?? new UserPolicy();
        policy.IsAdministrator = isAdmin;
        var saved = await ExecuteAsync(() => api.PostUsersByIdPolicy(policy, userId), "update permissions")
            .ConfigureAwait(false);
        return saved.Success
            ? ApiResult<UserDto>.Ok(user.Value)
            : ApiResult<UserDto>.Fail(saved.Message, saved.PermissionDenied);
    }

    /// <summary>
    /// Renames a user through the official /Users/{Id} endpoint. Emby accepts
    /// this for administrators (or the user themselves, depending on policy),
    /// and the API's 401/403 is surfaced as a permission error.
    /// </summary>
    public async Task<ApiResult<UserDto>> SaveUserNameAsync(string userId, string name,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return ApiResult<UserDto>.Fail("A user name is required.");
        var api = new UserServiceApi(Client);
        var user = await ExecuteAsync(() => api.GetUsersById(userId), "load user").ConfigureAwait(false);
        if (!user.Success || user.Value is null)
            return ApiResult<UserDto>.Fail(user.Message, user.PermissionDenied);

        user.Value.Name = name.Trim();
        var saved = await ExecuteAsync(() => api.PostUsersById(user.Value, userId), "save account")
            .ConfigureAwait(false);
        return saved.Success
            ? ApiResult<UserDto>.Ok(user.Value)
            : ApiResult<UserDto>.Fail(saved.Message, saved.PermissionDenied);
    }

    // ------------------------------------------------------------ libraries

    public async Task<ApiResult<List<VirtualFolderInfo>>> GetLibrariesAsync(CancellationToken ct = default)
    {
        var api = new LibraryStructureServiceApi(Client);
        var result = await ExecuteAsync(() => api.GetLibraryVirtualfoldersQuery(null, null),
            "list libraries").ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<VirtualFolderInfo>>.Ok(result.Value?.Items ?? new List<VirtualFolderInfo>())
            : ApiResult<List<VirtualFolderInfo>>.Fail(result.Message, result.PermissionDenied);
    }

    /// <summary>
    /// Creates a real server-side library. Paths are server filesystem paths
    /// (the client machine's paths are meaningless unless shared with Emby).
    /// </summary>
    public async Task<ApiResult<bool>> AddLibraryAsync(string name, string collectionType,
        IEnumerable<string> serverPaths, string metadataLanguage = "en",
        bool realtimeMonitor = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return ApiResult<bool>.Fail("A library name is required.");
        var paths = serverPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        if (paths.Count == 0)
            return ApiResult<bool>.Fail("At least one server-side media path is required.");

        var api = new LibraryStructureServiceApi(Client);
        var body = new LibraryAddVirtualFolder
        {
            Name = name.Trim(),
            CollectionType = collectionType,
            RefreshLibrary = true,
            Paths = paths,
            LibraryOptions = new LibraryOptions
            {
                PreferredMetadataLanguage = metadataLanguage,
                ContentType = collectionType,
                EnableRealtimeMonitor = realtimeMonitor,
                PathInfos = paths.Select(p => new MediaPathInfo { Path = p }).ToList()
            }
        };
        var result = await ExecuteAsync(() => api.PostLibraryVirtualfolders(body), "add library")
            .ConfigureAwait(false);
        if (result.Success) _logger.Info("Server", $"Added library '{name}' ({collectionType}).");
        return result;
    }

    public async Task<ApiResult<bool>> RemoveLibraryAsync(string name, bool refresh = true,
        CancellationToken ct = default)
    {
        var api = new LibraryStructureServiceApi(Client);
        var result = await ExecuteAsync(
            () => api.PostLibraryVirtualfoldersDelete(new LibraryRemoveVirtualFolder { Id = name }),
            "remove library").ConfigureAwait(false);
        if (result.Success) _logger.Info("Server", $"Removed library '{name}'.");
        return result;
    }

    /// <summary>Triggers a real library scan on the server.</summary>
    public async Task<ApiResult<bool>> RefreshLibraryAsync(CancellationToken ct = default)
    {
        var api = new LibraryServiceApi(Client);
        var result = await ExecuteAsync(() => api.PostLibraryRefresh(), "refresh library")
            .ConfigureAwait(false);
        if (result.Success) _logger.Info("Server", "Library refresh requested.");
        return result;
    }

    /// <summary>Available content types / metadata readers for the add-library form.</summary>
    public async Task<ApiResult<LibraryOptionsResult>> GetLibraryOptionsAsync(CancellationToken ct = default)
    {
        var api = new LibraryServiceApi(Client);
        return await ExecuteAsync(() => api.GetLibrariesAvailableoptions(), "library options")
            .ConfigureAwait(false);
    }

    // -------------------------------------------------------- scheduled tasks

    public async Task<ApiResult<List<TaskInfo>>> GetTasksAsync(CancellationToken ct = default)
    {
        var api = new ScheduledTaskServiceApi(Client);
        var result = await ExecuteAsync(() => api.GetScheduledtasks(null, null), "list tasks")
            .ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<TaskInfo>>.Ok(result.Value ?? new List<TaskInfo>())
            : ApiResult<List<TaskInfo>>.Fail(result.Message, result.PermissionDenied);
    }

    public async Task<ApiResult<bool>> StartTaskAsync(string taskId, CancellationToken ct = default)
    {
        var api = new ScheduledTaskServiceApi(Client);
        return await ExecuteAsync(() => api.PostScheduledtasksRunningById(taskId), "start task")
            .ConfigureAwait(false);
    }

    public async Task<ApiResult<bool>> StopTaskAsync(string taskId, CancellationToken ct = default)
    {
        var api = new ScheduledTaskServiceApi(Client);
        return await ExecuteAsync(() => api.DeleteScheduledtasksRunningById(taskId), "stop task")
            .ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- logs

    public async Task<ApiResult<List<LogFile>>> GetLogFilesAsync(CancellationToken ct = default)
    {
        var api = new SystemServiceApi(Client);
        var result = await ExecuteAsync(() => api.GetSystemLogsQuery(null, null), "list logs")
            .ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<LogFile>>.Ok(result.Value?.Items ?? new List<LogFile>())
            : ApiResult<List<LogFile>>.Fail(result.Message, result.PermissionDenied);
    }

    public async Task<ApiResult<List<string>>> GetLogLinesAsync(string name, CancellationToken ct = default)
    {
        var api = new SystemServiceApi(Client);
        var result = await ExecuteAsync(() => api.GetSystemLogsByNameLines(name), "read log")
            .ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<string>>.Ok(result.Value?.Items ?? new List<string>())
            : ApiResult<List<string>>.Fail(result.Message, result.PermissionDenied);
    }

    // -------------------------------------------------------- configuration

    public async Task<ApiResult<ServerConfiguration>> GetConfigurationAsync(CancellationToken ct = default)
    {
        var api = new ConfigurationServiceApi(Client);
        return await ExecuteAsync(() => api.GetSystemConfiguration(), "read configuration")
            .ConfigureAwait(false);
    }

    public async Task<ApiResult<bool>> SaveServerNameAsync(string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return ApiResult<bool>.Fail("A server name is required.");
        var api = new ConfigurationServiceApi(Client);
        var config = await ExecuteAsync(() => api.GetSystemConfiguration(), "read configuration")
            .ConfigureAwait(false);
        if (!config.Success || config.Value is null)
            return ApiResult<bool>.Fail(config.Message, config.PermissionDenied);

        config.Value.ServerName = name.Trim();
        var saved = await ExecuteAsync(() => api.PostSystemConfiguration(config.Value), "save configuration")
            .ConfigureAwait(false);
        if (saved.Success) _logger.Info("Server", "Server name updated.");
        return saved;
    }

    // -------------------------------------------------------------- live tv

    public async Task<ApiResult<LiveTvLiveTvInfo>> GetLiveTvInfoAsync(CancellationToken ct = default)
    {
        var api = new LiveTvServiceApi(Client);
        return await ExecuteAsync(() => api.GetLivetvInfo(), "live tv info").ConfigureAwait(false);
    }

    public async Task<ApiResult<List<LiveTvTunerHostInfo>>> GetTunerHostsAsync(CancellationToken ct = default)
    {
        var api = new LiveTvServiceApi(Client);
        var result = await ExecuteAsync(() => api.GetLivetvTunerhosts(), "tuner hosts").ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<LiveTvTunerHostInfo>>.Ok(result.Value ?? new List<LiveTvTunerHostInfo>())
            : ApiResult<List<LiveTvTunerHostInfo>>.Fail(result.Message, result.PermissionDenied);
    }

    // ---------------------------------------------------------- conversions

    public async Task<ApiResult<List<SyncJob>>> GetSyncJobsAsync(CancellationToken ct = default)
    {
        var api = new SyncServiceApi(Client);
        var result = await ExecuteAsync(() => api.GetSyncJobs(), "list conversions").ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<SyncJob>>.Ok(result.Value?.Items ?? new List<SyncJob>())
            : ApiResult<List<SyncJob>>.Fail(result.Message, result.PermissionDenied);
    }

    public async Task<ApiResult<List<ActivityLogEntry>>> GetActivityLogAsync(int limit = 50,
        CancellationToken ct = default)
    {
        var api = new ActivityLogServiceApi(Client);
        var result = await ExecuteAsync(
            () => api.GetSystemActivitylogEntries(0, limit, null), "activity log").ConfigureAwait(false);
        return result.Success
            ? ApiResult<List<ActivityLogEntry>>.Ok(result.Value?.Items ?? new List<ActivityLogEntry>())
            : ApiResult<List<ActivityLogEntry>>.Fail(result.Message, result.PermissionDenied);
    }

    // ------------------------------------------------------------- profile

    public async Task<ApiResult<UserDto>> GetActiveUserAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(UserId))
            return ApiResult<UserDto>.Fail("No user context is available for this connection.");
        var api = new UserServiceApi(Client);
        return await ExecuteAsync(() => api.GetUsersById(UserId), "load account").ConfigureAwait(false);
    }

    public string GetUserImageUrl(UserDto user, int size = 120) =>
        string.IsNullOrWhiteSpace(user.PrimaryImageTag)
            ? string.Empty
            : _api.GetImageUrl(user.Id, "Primary", user.PrimaryImageTag, size);

    public string GetItemImageUrl(string itemId, string type, string? tag, int size) =>
        _api.GetImageUrl(itemId, type, tag, size);
}
