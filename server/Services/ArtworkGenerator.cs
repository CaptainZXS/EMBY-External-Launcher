using System.Diagnostics;
using System.Globalization;
using EmbyLauncher.Server.Core;
using EmbyLauncher.Server.Models;
using EmbyLauncher.Server.Storage;

namespace EmbyLauncher.Server.Services;

/// <summary>
/// Manual artwork generation. Extracts a frame at 65% of the video timeline
/// (inside the required 60–70% window), creates landscape and portrait variants,
/// resizes/compresses to <= 50 KB and stores hybrid image files + DB references.
/// </summary>
public sealed class ArtworkGenerator
{
    public const double TimelineFraction = 0.65;
    public const long MaxArtworkBytes = 50 * 1024;

    private readonly ServerDatabase _db;
    private readonly MediaProbeService _probe;
    private readonly string _artworkDirectory;

    public ArtworkGenerator(ServerDatabase db, MediaProbeService probe, string artworkDirectory)
    {
        _db = db;
        _probe = probe;
        _artworkDirectory = artworkDirectory;
        Directory.CreateDirectory(_artworkDirectory);
    }

    public ArtworkJobDto StartItemJob(string itemId, string? variant)
    {
        if (_db.GetMediaItem(itemId) is null)
            throw new ServerException(404, "NOT_FOUND", "Media item not found.");
        return StartJob("item", itemId, new List<string> { itemId }, variant);
    }

    public ArtworkJobDto StartLibraryJob(string libraryId, string? variant)
    {
        if (_db.GetLibrary(libraryId) is null)
            throw new ServerException(404, "NOT_FOUND", "Library not found.");
        var items = _db.GetMediaItems(libraryId: libraryId, limit: 5000);
        return StartJob("library", libraryId, items.Select(i => i.Id).ToList(), variant);
    }

    private ArtworkJobDto StartJob(string scope, string targetId, List<string> itemIds, string? variant)
    {
        var allowed = string.IsNullOrWhiteSpace(variant)
            ? new[] { "landscape", "portrait" }
            : new[] { variant };
        if (allowed.Any(v => v is not ("landscape" or "portrait")))
            throw new ServerException(400, "BAD_REQUEST", "variant must be landscape or portrait.");

        var job = new ArtworkJobDto
        {
            JobId = ServerCrypto.NewId(),
            Scope = scope,
            TargetId = targetId,
            Status = "running",
            Total = itemIds.Count
        };
        _db.UpsertArtworkJob(job);
        _ = Task.Run(() =>
        {
            foreach (var itemId in itemIds)
            {
                try
                {
                    var item = _db.GetMediaItem(itemId);
                    if (item is null) continue;
                    if (item.MediaType != "video")
                    {
                        job.Errors.Add($"Artwork extraction supports video items only: {item.OriginalFileName}");
                        job.Failed++;
                        continue;
                    }
                    foreach (var v in allowed)
                    {
                        Generate(item, v);
                    }
                    job.Succeeded++;
                }
                catch (Exception ex)
                {
                    job.Failed++;
                    job.Errors.Add($"{itemId}: {ex.Message}");
                }
                finally
                {
                    job.Processed++;
                    _db.UpsertArtworkJob(job);
                }
            }
            job.Status = job.Failed > 0
                ? (job.Succeeded > 0 ? "completed_with_errors" : "failed")
                : "completed";
            job.Completed = true;
            _db.UpsertArtworkJob(job);
        });
        return job;
    }

    public ArtworkRecordDto Generate(MediaItemDto item, string variant)
    {
        var ffmpeg = _probe.FfmpegPath
            ?? throw new InvalidOperationException("ffmpeg was not found; artwork extraction is unavailable.");
        var duration = item.DurationSeconds ?? _probe.Probe(item.FileReference).DurationSeconds;
        if (duration is null || duration.Value <= 0.2)
            throw new InvalidOperationException("Video duration is unknown; cannot select a 60–70% frame.");
        var position = Math.Clamp(duration.Value * TimelineFraction, 0, Math.Max(0, duration.Value - 0.1));

        var width = variant == "landscape" ? 640 : 360;
        var height = variant == "landscape" ? 360 : 540;
        var targetName = $"{item.Id}_{variant}.jpg";
        var targetPath = Path.Combine(_artworkDirectory, targetName);
        var tempPath = Path.Combine(_artworkDirectory, targetName + ".tmp.jpg");

        byte[]? best = null;
        var attemptWidth = width;
        var attemptHeight = height;
        var usedWidth = width;
        var usedHeight = height;
        for (var scale = 0; scale < 3 && best is null; scale++)
        {
            for (var q = 4; q <= 16; q += 2)
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                var args = $"-hide_banner -loglevel error -ss {position.ToString("F3", CultureInfo.InvariantCulture)} " +
                           $"-i \"{item.FileReference}\" -frames:v 1 " +
                           $"-vf \"scale={attemptWidth}:{attemptHeight}:force_original_aspect_ratio=increase,crop={attemptWidth}:{attemptHeight}\" " +
                           $"-f image2 -vcodec mjpeg -q:v {q} -y \"{tempPath}\"";
                RunFfmpeg(ffmpeg, args);
                if (!File.Exists(tempPath)) continue;
                var bytes = File.ReadAllBytes(tempPath);
                if (bytes.Length > 0 && bytes[0] == 0xFF && bytes[1] == 0xD8)
                {
                    best = bytes;
                    usedWidth = attemptWidth;
                    usedHeight = attemptHeight;
                    if (bytes.Length <= MaxArtworkBytes) break;
                    // Keep the smallest valid image if every quality is too large.
                }
            }
            attemptWidth = (int)Math.Round(attemptWidth * 0.75);
            attemptHeight = (int)Math.Round(attemptHeight * 0.75);
        }
        if (best is null)
            throw new InvalidOperationException($"ffmpeg could not extract a frame at {position:F1}s.");
        if (best.Length > MaxArtworkBytes)
            throw new InvalidOperationException(
                $"Artwork could not be compressed below 50 KB ({best.Length} bytes).");

        File.WriteAllBytes(targetPath, best);
        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }

        var record = new ArtworkRecordDto
        {
            Id = ServerCrypto.NewId(),
            ItemId = item.Id,
            Variant = variant,
            FilePath = targetName,
            Width = usedWidth,
            Height = usedHeight,
            Bytes = best.Length,
            SourcePositionSeconds = Math.Round(position, 3),
            GeneratedAt = ServerDatabase.UtcNow()
        };
        _db.UpsertArtwork(record);
        return record;
    }

    private static void RunFfmpeg(string ffmpeg, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Could not launch ffmpeg.");
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(30000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new TimeoutException("ffmpeg frame extraction timed out.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException("ffmpeg failed: " + error.Trim());
    }
}
