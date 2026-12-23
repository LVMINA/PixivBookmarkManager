using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Entities;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services.Helpers;

namespace PixivBookmarkManager.Core.Services;

public class DownloadService : IDownloadService
{
    private static readonly Regex IllustIdBeforePageRegex = new(@"(?<!\d)(\d{4,12})(?=_p\d+(?:[^\d]|$)|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AnyNumberTokenRegex = new(@"(?<!\d)(\d{4,12})(?!\d)", RegexOptions.Compiled);
    private static readonly Regex FolderUserIdPrefixRegex = new(@"^(\d+)(?:_|$)", RegexOptions.Compiled);
    private static readonly HashSet<string> AllowedMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".mp4", ".webm"
    };
    private const int MaxRecentErrors = 50;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ISqliteWriteLock _dbWriteLock;
    private readonly object _stateLock = new();
    private CancellationTokenSource? _cts;

    private bool _isRunning;
    private int _totalIllusts;
    private int _completedIllusts;
    private int _skippedIllusts;
    private int _failedIllusts;
    private long? _currentIllustId;
    private string? _currentFileName;
    private string? _downloadRoot;
    private readonly List<string> _recentErrors = new();

    public DownloadService(IServiceScopeFactory scopeFactory, ISqliteWriteLock? writeLock = null)
    {
        _scopeFactory = scopeFactory;
        _dbWriteLock = writeLock ?? new SqliteWriteLock();
    }

    public DownloadStatusDto GetStatus()
    {
        lock (_stateLock)
        {
            return new DownloadStatusDto(
                _isRunning,
                _totalIllusts,
                _completedIllusts,
                _skippedIllusts,
                _failedIllusts,
                _currentIllustId,
                _currentFileName,
                _recentErrors.ToList(),
                _downloadRoot);
        }
    }

    public void CancelDownload()
    {
        lock (_stateLock)
        {
            _cts?.Cancel();
        }
    }

    public Task<bool> StartBatchDownloadAsync(BatchDownloadRequest request, CancellationToken ct = default)
    {
        var ids = (request.IllustIds ?? new List<long>()).Distinct().ToList();
        if (ids.Count == 0)
        {
            return Task.FromResult(false);
        }

        CancellationTokenSource runCts;
        lock (_stateLock)
        {
            if (_isRunning)
            {
                return Task.FromResult(false);
            }

            _isRunning = true;
            _totalIllusts = ids.Count;
            _completedIllusts = 0;
            _skippedIllusts = 0;
            _failedIllusts = 0;
            _currentIllustId = null;
            _currentFileName = null;
            _recentErrors.Clear();
            // Do NOT link the caller's HTTP request CancellationToken here,
            // otherwise the background batch is cancelled as soon as the POST response completes.
            _cts = new CancellationTokenSource();
            runCts = _cts;
        }

        _ = Task.Run(() => RunBatchAsync(ids, request.SkipExisting, runCts), CancellationToken.None);
        return Task.FromResult(true);
    }

    public async Task<ReconcileResultDto> ReconcileLocalFilesAsync(CancellationToken ct = default)
    {
        using var writeGuard = await _dbWriteLock.AcquireAsync(ct);
        using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            var settings = await settingsService.GetSettingsAsync(ct);

            var effectiveRoot = SettingsService.ResolveEffectiveDownloadRoot(settings.DownloadRoot);

            var knownIllusts = await db.Illusts
                .Include(i => i.DownloadedFiles)
                .ToDictionaryAsync(i => i.IllustId, ct);

            var scannedFiles = 0;
            var newlyMarkedDownloaded = 0;
            var markedMissing = 0;
            var now = DateTime.UtcNow;

            if (!Directory.Exists(effectiveRoot))
            {
                foreach (var illust in knownIllusts.Values)
                {
                    if (illust.DownloadedFiles.Count > 0)
                    {
                        db.DownloadedFiles.RemoveRange(illust.DownloadedFiles);
                    }
                    if (illust.IsDownloaded)
                    {
                        illust.IsDownloaded = false;
                        markedMissing++;
                    }
                }

                await db.SaveChangesAsync(ct);
                return new ReconcileResultDto(0, 0, 0, markedMissing);
            }

            var rootFull = Path.GetFullPath(effectiveRoot);
            var files = Directory.EnumerateFiles(rootFull, "*.*", SearchOption.AllDirectories).ToList();

            var existingFilesByRel = new Dictionary<string, DownloadedFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var ill in knownIllusts.Values)
            {
                foreach (var df in ill.DownloadedFiles)
                {
                    existingFilesByRel[df.RelativePath] = df;
                }
            }

            var presentRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matchedPagesByIllust = new Dictionary<long, HashSet<int>>();

            foreach (var filePath in files)
            {
                ct.ThrowIfCancellationRequested();

                var ext = Path.GetExtension(filePath);
                if (!AllowedMediaExtensions.Contains(ext))
                {
                    continue;
                }

                scannedFiles++;

                var info = new FileInfo(filePath);
                if (!info.Exists || info.Length <= 0)
                {
                    continue;
                }

                var relPath = Path.GetRelativePath(rootFull, filePath);
                var fileName = Path.GetFileNameWithoutExtension(filePath);
                var parentDirName = Path.GetFileName(Path.GetDirectoryName(filePath) ?? string.Empty);

                long illustId;
                Illust illust;
                if (existingFilesByRel.TryGetValue(relPath, out var trackedDf) &&
                    knownIllusts.TryGetValue(trackedDf.IllustId, out var trackedIllust))
                {
                    illustId = trackedDf.IllustId;
                    illust = trackedIllust;
                }
                else if (TryResolveIllustIdFromFileName(fileName, parentDirName, knownIllusts, out illustId))
                {
                    illust = knownIllusts[illustId];
                }
                else
                {
                    continue;
                }

                presentRelPaths.Add(relPath);

                int pageIndex;
                if (existingFilesByRel.TryGetValue(relPath, out var existingDf))
                {
                    pageIndex = existingDf.PageIndex;
                    existingDf.FileSize = info.Length;
                    existingDf.DownloadedAt = info.LastWriteTimeUtc;
                }
                else
                {
                    pageIndex = ParsePageIndex(fileName);
                    var df = new DownloadedFile
                    {
                        IllustId = illustId,
                        PageIndex = pageIndex,
                        RelativePath = relPath,
                        FileSize = info.Length,
                        DownloadedAt = info.LastWriteTimeUtc
                    };
                    db.DownloadedFiles.Add(df);
                    existingFilesByRel[relPath] = df;
                }

                if (!matchedPagesByIllust.TryGetValue(illustId, out var pageSet))
                {
                    pageSet = new HashSet<int>();
                    matchedPagesByIllust[illustId] = pageSet;
                }
                pageSet.Add(pageIndex);
            }

            var completeIllustCount = 0;
            foreach (var illust in knownIllusts.Values)
            {
                if (illust.DownloadedFiles.Count > 0)
                {
                    var missing = illust.DownloadedFiles
                        .Where(df => !presentRelPaths.Contains(df.RelativePath))
                        .ToList();

                    foreach (var m in missing)
                    {
                        db.DownloadedFiles.Remove(m);
                    }
                }

                var requiredPages = illust.IllustType == 2 ? 1 : Math.Max(1, illust.PageCount);
                var isComplete = matchedPagesByIllust.TryGetValue(illust.IllustId, out var pages) &&
                                 pages.Count >= requiredPages;

                if (isComplete)
                {
                    completeIllustCount++;
                    if (!illust.IsDownloaded)
                    {
                        illust.IsDownloaded = true;
                        illust.SyncedAt = now;
                        newlyMarkedDownloaded++;
                    }
                }
                else if (illust.IsDownloaded)
                {
                    illust.IsDownloaded = false;
                    markedMissing++;
                }
            }

            await db.SaveChangesAsync(ct);

            return new ReconcileResultDto(scannedFiles, completeIllustCount, newlyMarkedDownloaded, markedMissing);
    }

    private async Task RunBatchAsync(List<long> illustIds, bool skipExisting, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            SettingsDto settings;
            using (var scope = _scopeFactory.CreateScope())
            {
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                settings = await settingsService.GetSettingsAsync(token);
            }

            var effectiveRoot = SettingsService.ResolveEffectiveDownloadRoot(settings.DownloadRoot);
            settings.DownloadRoot = effectiveRoot;
            lock (_stateLock)
            {
                _downloadRoot = effectiveRoot;
            }

            Directory.CreateDirectory(effectiveRoot);

            var concurrency = Math.Clamp(settings.DownloadConcurrency, 1, 10);
            using var gate = new SemaphoreSlim(concurrency, concurrency);

            var tasks = illustIds.Select(async illustId =>
            {
                await gate.WaitAsync(token);
                try
                {
                    await DownloadSingleIllustAsync(illustId, settings, skipExisting, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    RecordError($"Illust {illustId}: {ex.Message}");
                    lock (_stateLock)
                    {
                        _failedIllusts++;
                    }
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            RecordError("下载任务已取消。");
        }
        catch (Exception ex)
        {
            RecordError(ex.Message);
            lock (_stateLock)
            {
                if (_completedIllusts == 0 && _skippedIllusts == 0 && _failedIllusts == 0)
                {
                    _failedIllusts = illustIds.Count;
                }
            }
        }
        finally
        {
            lock (_stateLock)
            {
                _isRunning = false;
                _currentIllustId = null;
                _currentFileName = null;
                _cts?.Dispose();
                _cts = null;
            }
        }
    }

    private async Task DownloadSingleIllustAsync(
        long illustId,
        SettingsDto settings,
        bool skipExisting,
        CancellationToken ct)
    {
        Illust? illust;
        IPixivApiClient apiClient;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            illust = await db.Illusts
                .AsNoTracking()
                .Include(i => i.Artist)
                .Include(i => i.DownloadedFiles)
                .FirstOrDefaultAsync(i => i.IllustId == illustId, ct);
        }

        if (illust is null || !illust.IsAvailable)
        {
            lock (_stateLock) { _skippedIllusts++; }
            return;
        }

        lock (_stateLock) { _currentIllustId = illustId; }

        // Map already-tracked files that genuinely exist on disk so skipExisting never re-downloads
        // even if the user later changed FileTemplate or FolderTemplate.
        var verifiedLocalByPage = new Dictionary<int, (string RelativePath, long FileSize)>();
        foreach (var group in illust.DownloadedFiles.GroupBy(df => df.PageIndex))
        {
            foreach (var df in group)
            {
                if (MediaProxyService.TryResolveSafeLocalPath(settings.DownloadRoot, df.RelativePath, out var existingFull))
                {
                    verifiedLocalByPage[group.Key] = (df.RelativePath, new FileInfo(existingFull).Length);
                    break;
                }
            }
        }

        var folderName = ArtistFolderResolver.ResolveFolderName(
            settings.DownloadRoot,
            illust.UserId,
            illust.Artist?.UserName ?? "unknown",
            illust.Artist?.FolderName,
            settings.FolderTemplate);

        var targetDir = Path.Combine(settings.DownloadRoot, folderName);
        Directory.CreateDirectory(targetDir);

        var downloadedRecords = new List<(int PageIndex, string RelativePath, long FileSize)>();

        if (illust.IllustType == 2)
        {
            // Ugoira
            if (skipExisting && verifiedLocalByPage.Count > 0)
            {
                var firstLocal = verifiedLocalByPage.OrderBy(kv => kv.Key).First();
                downloadedRecords.Add((firstLocal.Key, firstLocal.Value.RelativePath, firstLocal.Value.FileSize));
                await PersistDownloadStateAsync(illust.IllustId, illust.UserId, folderName, downloadedRecords, ct);
                lock (_stateLock) { _skippedIllusts++; }
                return;
            }

            var format = string.IsNullOrWhiteSpace(settings.UgoiraFormat) ? "mp4" : settings.UgoiraFormat.Trim().ToLowerInvariant();
            if (format is not ("mp4" or "gif" or "webm"))
            {
                format = "mp4";
            }

            var fileName = FileNameSanitizer.FormatFileName(
                settings.FileTemplate,
                illust.IllustId,
                0,
                illust.Title,
                illust.UserId,
                illust.Artist?.UserName ?? "unknown",
                format);

            var destPath = Path.Combine(targetDir, fileName);
            lock (_stateLock) { _currentFileName = fileName; }

            if (skipExisting && File.Exists(destPath) && new FileInfo(destPath).Length > 0)
            {
                var existingInfo = new FileInfo(destPath);
                downloadedRecords.Add((0, Path.GetRelativePath(settings.DownloadRoot, destPath), existingInfo.Length));
                await PersistDownloadStateAsync(illust.IllustId, illust.UserId, folderName, downloadedRecords, ct);
                lock (_stateLock) { _skippedIllusts++; }
                return;
            }

            using var apiScope = _scopeFactory.CreateScope();
            apiClient = apiScope.ServiceProvider.GetRequiredService<IPixivApiClient>();

            await DownloadUgoiraAsync(apiClient, illust.IllustId, destPath, settings.FfmpegPath, format, ct);
            var fi = new FileInfo(destPath);
            var relPath = Path.GetRelativePath(settings.DownloadRoot, destPath);
            downloadedRecords.Add((0, relPath, fi.Length));
        }
        else
        {
            // Fast-path skip: if all expected pages already exist on disk per DB records, avoid even calling Pixiv API.
            var expectedPages = Math.Max(1, illust.PageCount);
            if (skipExisting && Enumerable.Range(0, expectedPages).All(verifiedLocalByPage.ContainsKey))
            {
                foreach (var pageIdx in Enumerable.Range(0, expectedPages))
                {
                    var local = verifiedLocalByPage[pageIdx];
                    downloadedRecords.Add((pageIdx, local.RelativePath, local.FileSize));
                }
                await PersistDownloadStateAsync(illust.IllustId, illust.UserId, folderName, downloadedRecords, ct);
                lock (_stateLock) { _skippedIllusts++; }
                return;
            }

            using var apiScope = _scopeFactory.CreateScope();
            apiClient = apiScope.ServiceProvider.GetRequiredService<IPixivApiClient>();

            // Illust / Manga (single or multi-page)
            var pageUrls = await apiClient.GetIllustPagesAsync(illust.IllustId, ct);
            if (pageUrls.Count == 0)
            {
                throw new InvalidOperationException("No original page URLs returned.");
            }

            var anyDownloaded = false;
            for (var pageIdx = 0; pageIdx < pageUrls.Count; pageIdx++)
            {
                ct.ThrowIfCancellationRequested();

                if (skipExisting && verifiedLocalByPage.TryGetValue(pageIdx, out var trackedLocal))
                {
                    downloadedRecords.Add((pageIdx, trackedLocal.RelativePath, trackedLocal.FileSize));
                    continue;
                }

                var pageUrl = pageUrls[pageIdx];
                var ext = GetExtensionFromUrl(pageUrl, "jpg");
                var fileName = FileNameSanitizer.FormatFileName(
                    settings.FileTemplate,
                    illust.IllustId,
                    pageIdx,
                    illust.Title,
                    illust.UserId,
                    illust.Artist?.UserName ?? "unknown",
                    ext);

                var destPath = Path.Combine(targetDir, fileName);
                lock (_stateLock) { _currentFileName = fileName; }

                if (skipExisting && File.Exists(destPath) && new FileInfo(destPath).Length > 0)
                {
                    var existingInfo = new FileInfo(destPath);
                    downloadedRecords.Add((pageIdx, Path.GetRelativePath(settings.DownloadRoot, destPath), existingInfo.Length));
                    continue;
                }

                var tmpPath = destPath + $".{Guid.NewGuid():N}.part";
                long writtenBytes;
                try
                {
                    writtenBytes = await apiClient.DownloadToFileAsync(pageUrl, tmpPath, ct);
                    if (writtenBytes <= 0)
                    {
                        throw new InvalidOperationException($"Downloaded empty image for illust {illust.IllustId} page {pageIdx}.");
                    }
                    File.Move(tmpPath, destPath, overwrite: true);
                }
                catch
                {
                    TryDeleteFile(tmpPath);
                    throw;
                }

                downloadedRecords.Add((pageIdx, Path.GetRelativePath(settings.DownloadRoot, destPath), writtenBytes));
                anyDownloaded = true;
            }

            if (!anyDownloaded && skipExisting)
            {
                await PersistDownloadStateAsync(illust.IllustId, illust.UserId, folderName, downloadedRecords, ct);
                lock (_stateLock) { _skippedIllusts++; }
                return;
            }
        }

        await PersistDownloadStateAsync(illust.IllustId, illust.UserId, folderName, downloadedRecords, ct);
        lock (_stateLock)
        {
            _completedIllusts++;
        }
    }

    private static async Task DownloadUgoiraAsync(
        IPixivApiClient apiClient,
        long illustId,
        string destPath,
        string ffmpegPath,
        string format,
        CancellationToken ct)
    {
        var meta = await apiClient.GetUgoiraMetaAsync(illustId, ct);
        if (string.IsNullOrWhiteSpace(meta.OriginalSrc) || meta.Frames.Count == 0)
        {
            throw new InvalidOperationException("Invalid ugoira metadata.");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"pbm_ugoira_{illustId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var zipPath = Path.Combine(tempDir, "frames.zip");
            var zipSize = await apiClient.DownloadToFileAsync(meta.OriginalSrc, zipPath, ct);
            if (zipSize <= 0)
            {
                throw new InvalidOperationException("Downloaded empty ugoira zip archive.");
            }
            ZipFile.ExtractToDirectory(zipPath, tempDir, overwriteFiles: true);

            var concatPath = Path.Combine(tempDir, "frames.ffconcat");
            var concatContent = BuildFfconcatContent(tempDir, meta.Frames);
            await File.WriteAllTextAsync(concatPath, concatContent, new UTF8Encoding(false), ct);

            // Render to a temp output inside tempDir with proper extension, then atomically replace destPath.
            var tempOutPath = Path.Combine(tempDir, $"output.{format}");
            var exe = string.IsNullOrWhiteSpace(ffmpegPath) ? "ffmpeg" : ffmpegPath;

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                }
            };

            proc.StartInfo.ArgumentList.Add("-y");
            proc.StartInfo.ArgumentList.Add("-f");
            proc.StartInfo.ArgumentList.Add("concat");
            proc.StartInfo.ArgumentList.Add("-safe");
            proc.StartInfo.ArgumentList.Add("0");
            proc.StartInfo.ArgumentList.Add("-i");
            proc.StartInfo.ArgumentList.Add(concatPath);

            if (!string.Equals(format, "gif", StringComparison.OrdinalIgnoreCase))
            {
                proc.StartInfo.ArgumentList.Add("-vsync");
                proc.StartInfo.ArgumentList.Add("vfr");
                // Ensure even width/height required by yuv420p encoders (H.264 / VP9).
                proc.StartInfo.ArgumentList.Add("-vf");
                proc.StartInfo.ArgumentList.Add("pad=ceil(iw/2)*2:ceil(ih/2)*2");
                proc.StartInfo.ArgumentList.Add("-pix_fmt");
                proc.StartInfo.ArgumentList.Add("yuv420p");
                if (string.Equals(format, "mp4", StringComparison.OrdinalIgnoreCase))
                {
                    proc.StartInfo.ArgumentList.Add("-movflags");
                    proc.StartInfo.ArgumentList.Add("+faststart");
                }
            }

            proc.StartInfo.ArgumentList.Add(tempOutPath);

            proc.Start();
            try
            {
                // Drain BOTH stdout and stderr concurrently to avoid OS pipe buffer deadlocks.
                var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
                var stderrTask = proc.StandardError.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct);
                var stderr = await stderrTask;
                _ = await stdoutTask;

                if (proc.ExitCode != 0)
                {
                    throw new InvalidOperationException($"ffmpeg exited with code {proc.ExitCode}: {stderr}");
                }
            }
            catch
            {
                TryKillProcessTree(proc);
                throw;
            }
            finally
            {
                if (!proc.HasExited)
                {
                    TryKillProcessTree(proc);
                }
            }

            var outInfo = new FileInfo(tempOutPath);
            if (!outInfo.Exists || outInfo.Length <= 0)
            {
                throw new InvalidOperationException("ffmpeg finished without producing a valid output file.");
            }

            // Stage in destination directory before atomic rename (handles cross-volume temp/target).
            var stagedPath = destPath + $".{Guid.NewGuid():N}.part";
            try
            {
                File.Copy(tempOutPath, stagedPath, overwrite: true);
                File.Move(stagedPath, destPath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(stagedPath);
                throw;
            }
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup failure.
            }
        }
    }

    internal static string BuildFfconcatContent(string tempDir, IReadOnlyList<PixivUgoiraFrame> frames)
    {
        if (frames.Count == 0)
        {
            throw new InvalidOperationException("Ugoira metadata contains no frames.");
        }

        var rootWithSep = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;

        var sb = new StringBuilder();
        sb.AppendLine("ffconcat version 1.0");
        string? lastRelativeEscaped = null;

        foreach (var frame in frames)
        {
            var relEscaped = ValidateAndEscapeFramePath(rootWithSep, tempDir, frame.File);
            lastRelativeEscaped = relEscaped;
            var durationSec = Math.Max(1, frame.Delay) / 1000.0;
            sb.AppendLine($"file '{relEscaped}'");
            sb.AppendLine(FormattableString.Invariant($"duration {durationSec:F4}"));
        }

        // Repeat last frame so ffmpeg respects its duration
        if (lastRelativeEscaped is not null)
        {
            sb.AppendLine($"file '{lastRelativeEscaped}'");
        }

        return sb.ToString();
    }

    private static string ValidateAndEscapeFramePath(string rootWithSep, string tempDir, string frameFile)
    {
        if (string.IsNullOrWhiteSpace(frameFile) || Path.IsPathRooted(frameFile))
        {
            throw new InvalidOperationException($"Invalid ugoira frame path: '{frameFile}'.");
        }

        var fullPath = Path.GetFullPath(Path.Combine(tempDir, frameFile));
        if (!fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Ugoira frame path escapes temp directory: '{frameFile}'.");
        }

        var relative = Path.GetRelativePath(tempDir, fullPath).Replace('\\', '/');
        return relative.Replace("'", "'\\''", StringComparison.Ordinal);
    }

    private async Task PersistDownloadStateAsync(
        long illustId,
        long userId,
        string folderName,
        List<(int PageIndex, string RelativePath, long FileSize)> records,
        CancellationToken ct)
    {
        using var writeGuard = await _dbWriteLock.AcquireAsync(ct);
        using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;

            var artist = await db.Artists.FirstOrDefaultAsync(a => a.UserId == userId, ct);
            if (artist is not null && string.IsNullOrWhiteSpace(artist.FolderName))
            {
                artist.FolderName = folderName;
                artist.UpdatedAt = now;
            }

            var illust = await db.Illusts
                .Include(i => i.DownloadedFiles)
                .FirstOrDefaultAsync(i => i.IllustId == illustId, ct);

            if (illust is not null)
            {
                var dedupRecords = records
                    .GroupBy(r => r.PageIndex)
                    .Select(g => g.Last())
                    .ToList();

                illust.IsDownloaded = dedupRecords.Count > 0;
                illust.SyncedAt = now;

                var existingByPage = illust.DownloadedFiles.ToLookup(df => df.PageIndex);
                foreach (var rec in dedupRecords)
                {
                    var pageMatches = existingByPage[rec.PageIndex].ToList();
                    if (pageMatches.Count > 0)
                    {
                        var primary = pageMatches.FirstOrDefault(df =>
                                          string.Equals(df.RelativePath, rec.RelativePath, StringComparison.OrdinalIgnoreCase))
                                      ?? pageMatches[0];

                        primary.RelativePath = rec.RelativePath;
                        primary.FileSize = rec.FileSize;
                        primary.DownloadedAt = now;

                        foreach (var extra in pageMatches)
                        {
                            if (!ReferenceEquals(extra, primary))
                            {
                                db.DownloadedFiles.Remove(extra);
                            }
                        }
                    }
                    else
                    {
                        db.DownloadedFiles.Add(new DownloadedFile
                        {
                            IllustId = illustId,
                            PageIndex = rec.PageIndex,
                            RelativePath = rec.RelativePath,
                            FileSize = rec.FileSize,
                            DownloadedAt = now
                        });
                    }
                }
            }

            await db.SaveChangesAsync(ct);
    }

    private void RecordError(string message)
    {
        lock (_stateLock)
        {
            if (_recentErrors.Count >= MaxRecentErrors)
            {
                _recentErrors.RemoveAt(0);
            }
            _recentErrors.Add(message);
        }
    }

    private static void TryKillProcessTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(1500);
            }
        }
        catch
        {
            // Ignore race if process already exited.
        }
    }

    private static string GetExtensionFromUrl(string url, string fallback)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var ext = Path.GetExtension(uri.AbsolutePath).TrimStart('.');
            if (!string.IsNullOrWhiteSpace(ext))
            {
                return ext.ToLowerInvariant();
            }
        }
        return fallback;
    }

    internal static bool TryResolveIllustIdFromFileName(
        string fileNameWithoutExt,
        string? parentDirName,
        IReadOnlyDictionary<long, Illust> knownIllusts,
        out long illustId)
    {
        illustId = 0;
        if (string.IsNullOrWhiteSpace(fileNameWithoutExt) || knownIllusts.Count == 0)
        {
            return false;
        }

        long? folderUserId = null;
        if (!string.IsNullOrWhiteSpace(parentDirName))
        {
            var folderMatch = FolderUserIdPrefixRegex.Match(parentDirName);
            if (folderMatch.Success && long.TryParse(folderMatch.Groups[1].Value, out var uid))
            {
                folderUserId = uid;
            }
        }

        // Priority 1: digits immediately preceding "_p{N}" or at end of file stem.
        foreach (Match match in IllustIdBeforePageRegex.Matches(fileNameWithoutExt))
        {
            if (long.TryParse(match.Groups[1].Value, out var cand) && knownIllusts.ContainsKey(cand))
            {
                illustId = cand;
                return true;
            }
        }

        // Priority 2: any 4-12 digit token matching a known IllustId, preferring artist match and longer IDs.
        var candidates = new List<(long Id, int Length, bool ArtistMatch, bool IsFolderUserId)>();
        foreach (Match match in AnyNumberTokenRegex.Matches(fileNameWithoutExt))
        {
            var token = match.Groups[1].Value;
            if (long.TryParse(token, out var cand) && knownIllusts.TryGetValue(cand, out var ill))
            {
                candidates.Add((
                    cand,
                    token.Length,
                    folderUserId.HasValue && ill.UserId == folderUserId.Value,
                    folderUserId.HasValue && cand == folderUserId.Value));
            }
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        illustId = candidates
            .OrderByDescending(c => c.ArtistMatch && !c.IsFolderUserId)
            .ThenBy(c => c.IsFolderUserId)
            .ThenByDescending(c => c.Length)
            .First()
            .Id;
        return true;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }

    private static int ParsePageIndex(string fileNameWithoutExt)
    {
        var match = Regex.Match(fileNameWithoutExt, @"_p(\d+)", RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var page))
        {
            return page;
        }
        return 0;
    }
}
