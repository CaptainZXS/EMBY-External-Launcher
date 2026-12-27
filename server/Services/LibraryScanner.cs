using System.Security.Cryptography;
using System.Text;
using EmbyLauncher.Server.Core;
using EmbyLauncher.Server.Models;
using EmbyLauncher.Server.Storage;

namespace EmbyLauncher.Server.Services;

/// <summary>
/// Incremental library scanner: discovers real files in registered folders,
/// extracts technical metadata, persists indexed records, tracks progress and
/// reports per-file errors without aborting the scan.
/// </summary>
public sealed class LibraryScanner
{
    private readonly ServerDatabase _db;
    private readonly MediaProbeService _probe;

    public LibraryScanner(ServerDatabase db, MediaProbeService probe)
    {
        _db = db;
        _probe = probe;
    }

    public ScanProgressDto StartScan(string libraryId)
    {
        var library = _db.GetLibrary(libraryId) ?? throw new ServerException(404, "NOT_FOUND", "Library not found.");
        var progress = new ScanProgressDto
        {
            ScanId = ServerCrypto.NewId(),
            LibraryId = libraryId,
            Status = "running",
            CurrentLibrary = library.Name,
            StartedAt = ServerDatabase.UtcNow()
        };
        _db.UpsertScan(progress);
        _ = Task.Run(() => RunScanAsync(progress, library));
        return progress;
    }

    private void RunScanAsync(ScanProgressDto progress, LibraryDto library)
    {
        try
        {
            var folders = library.FolderIds
                .Select(id => _db.GetFolder(id))
                .Where(f => f is not null)
                .Select(f => f!)
                .ToList();

            var discovered = new List<(RegisteredFolderDto Folder, string FullPath, string RelativePath, FileInfo Info)>();
            foreach (var folder in folders)
            {
                try
                {
                    if (folder.Kind != "path" || !Directory.Exists(folder.Reference))
                    {
                        _db.SetFolderAvailability(folder.Id, false);
                        _db.MarkFolderItemsUnavailable(folder.Id, true);
                        progress.ErrorDetails.Add($"Registered folder '{folder.Name}' is unavailable: {folder.Reference}");
                        progress.Errors++;
                        continue;
                    }
                    _db.SetFolderAvailability(folder.Id, true);
                    _db.MarkFolderItemsUnavailable(folder.Id, false);
                    foreach (var file in Directory.EnumerateFiles(folder.Reference, "*", SearchOption.AllDirectories))
                    {
                        var ext = Path.GetExtension(file);
                        if (!MediaNames.IsSupported(ext)) continue;
                        try
                        {
                            var info = new FileInfo(file);
                            var relative = Path.GetRelativePath(folder.Reference, file);
                            discovered.Add((folder, file, relative, info));
                        }
                        catch (Exception ex)
                        {
                            progress.ErrorDetails.Add($"Could not read '{file}': {ex.Message}");
                            progress.Errors++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _db.SetFolderAvailability(folder.Id, false);
                    progress.ErrorDetails.Add($"Folder '{folder.Name}' scan error: {ex.Message}");
                    progress.Errors++;
                }
            }

            progress.FilesDiscovered = discovered.Count;
            progress.FilesRemaining = discovered.Count;
            _db.UpsertScan(progress);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in discovered)
            {
                try
                {
                    var signature = BuildSignature(entry.FullPath, entry.Info.Length, entry.Info.LastWriteTimeUtc);
                    seen.Add(signature);
                    var relative = entry.RelativePath.Replace('\\', '/');
                    var id = StableId(library.Id, entry.Folder.Id, relative);
                    var existing = _db.GetMediaItem(id);
                    if (existing is not null && string.Equals(existing.ScanSignature, signature, StringComparison.Ordinal))
                    {
                        // Unchanged file: keep indexed metadata and artwork untouched.
                    }
                    else
                    {
                        var item = new MediaItemDto
                        {
                            Id = id,
                            LibraryId = library.Id,
                            FolderId = entry.Folder.Id,
                            Title = MediaNames.TitleFromFileName(entry.Info.Name),
                            OriginalFileName = entry.Info.Name,
                            FilePath = relative,
                            FileReference = entry.FullPath,
                            FileSize = entry.Info.Length,
                            MediaType = MediaNames.MediaTypeFor(entry.Info.Extension),
                            Container = entry.Info.Extension.TrimStart('.').ToLowerInvariant(),
                            DateModified = entry.Info.LastWriteTimeUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                            ScanSignature = signature
                        };

                        var probe = _probe.Probe(entry.FullPath);
                        probe.ApplyTo(item);
                        if (!string.IsNullOrWhiteSpace(probe.Title) && library.Type == "music")
                            item.Title = probe.Title;
                        MediaNames.ApplyHierarchy(item, relative, library.Type, probe.Title, probe.Artist, probe.Album);
                        if (!probe.Success && !string.IsNullOrWhiteSpace(probe.Warning))
                        {
                            progress.ErrorDetails.Add($"Metadata unavailable for '{entry.Info.Name}': {probe.Warning}");
                            progress.Errors++;
                        }
                        _db.UpsertMediaItem(item);
                    }
                }
                catch (Exception ex)
                {
                    progress.ErrorDetails.Add($"Failed to index '{entry.FullPath}': {ex.Message}");
                    progress.Errors++;
                }
                finally
                {
                    progress.FilesProcessed++;
                    progress.FilesRemaining = Math.Max(0, progress.FilesDiscovered - progress.FilesProcessed);
                    _db.UpsertScan(progress);
                }
            }

            try
            {
                _db.MarkLibraryItemsMissing(library.Id, seen);
            }
            catch (Exception ex)
            {
                progress.ErrorDetails.Add("Could not prune removed files: " + ex.Message);
                progress.Errors++;
            }

            progress.Status = progress.Errors > 0 ? "completed_with_errors" : "completed";
            progress.Completed = true;
            progress.FinishedAt = ServerDatabase.UtcNow();
            progress.FilesRemaining = 0;
            _db.UpsertScan(progress);
        }
        catch (Exception ex)
        {
            progress.ErrorDetails.Add("Scan aborted: " + ex.Message);
            progress.Errors++;
            progress.Status = "failed";
            progress.Completed = true;
            progress.FinishedAt = ServerDatabase.UtcNow();
            _db.UpsertScan(progress);
        }
    }

    public static string BuildSignature(string path, long size, DateTime lastWriteUtc) =>
        $"{path}|{size}|{lastWriteUtc.Ticks}";

    private static string StableId(string libraryId, string folderId, string relativePath)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{libraryId}|{folderId}|{relativePath}"));
        return new Guid(bytes[..16]).ToString("N");
    }
}
