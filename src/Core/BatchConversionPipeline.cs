using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace EasyCdMp3.Core
{
    public sealed class BatchConversionPipeline
    {
        public const int MaxExpandDepth = 8;
        public const int MaxExpandedFiles = 1000;

        private static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".wav",
            ".flac",
            ".m4a",
            ".aac",
            ".wma",
            ".mp3",
            ".mp4"
        };

        private readonly IAudioTranscoder _transcoder;
        private readonly IFileSystem _fileSystem;
        private readonly DiagnosticLogger _logger;

        public BatchConversionPipeline(
            IAudioTranscoder transcoder,
            IFileSystem fileSystem,
            DiagnosticLogger logger)
        {
            if (transcoder == null)
            {
                throw new ArgumentNullException("transcoder");
            }
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }

            _transcoder = transcoder;
            _fileSystem = fileSystem;
            _logger = logger;
        }

        public static bool IsSupportedExtension(string pathOrExtension)
        {
            if (string.IsNullOrWhiteSpace(pathOrExtension))
            {
                return false;
            }

            string ext = pathOrExtension.StartsWith(".", StringComparison.Ordinal)
                ? pathOrExtension
                : Path.GetExtension(pathOrExtension);

            if (string.IsNullOrEmpty(ext))
            {
                return false;
            }
            return SupportedExtensions.Contains(ext);
        }

        public List<ConversionItem> BuildConversionItems(
            IList<string> rootPaths,
            CancellationToken cancellationToken,
            out List<string> warnings)
        {
            warnings = new List<string>();
            List<ConversionItem> items = new List<ConversionItem>();
            if (rootPaths == null || rootPaths.Count == 0)
            {
                return items;
            }

            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Stack<DirEntry> pendingDirs = new Stack<DirEntry>();
            bool hitLimit = false;

            for (int i = 0; i < rootPaths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string raw = rootPaths[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(raw);
                }
                catch (Exception)
                {
                    warnings.Add("無効なパスをスキップしました。");
                    continue;
                }

                if (IsReparsePoint(fullPath))
                {
                    warnings.Add("リンク（ショートカット等）の参照先はスキップしました。");
                    continue;
                }

                if (_fileSystem.DirectoryExists(fullPath))
                {
                    pendingDirs.Push(new DirEntry(fullPath, 0));
                }
                else if (_fileSystem.FileExists(fullPath))
                {
                    TryAddFileItem(fullPath, items, seenPaths, warnings);
                    if (items.Count >= MaxExpandedFiles)
                    {
                        hitLimit = true;
                        break;
                    }
                }
                else
                {
                    warnings.Add("見つからないパスをスキップしました。");
                }
            }

            while (pendingDirs.Count > 0 && !hitLimit)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DirEntry current = pendingDirs.Pop();

                string[] files;
                try
                {
                    files = _fileSystem.GetFiles(current.Path);
                }
                catch (Exception ex)
                {
                    LogWarn("Failed to enumerate files: " + ex.GetType().Name);
                    warnings.Add("読み取れないフォルダをスキップしました。");
                    continue;
                }

                if (files != null)
                {
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < files.Length; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string filePath = files[i];
                        if (IsReparsePoint(filePath))
                        {
                            continue;
                        }

                        TryAddFileItem(filePath, items, seenPaths, warnings);
                        if (items.Count >= MaxExpandedFiles)
                        {
                            hitLimit = true;
                            break;
                        }
                    }
                }

                if (hitLimit)
                {
                    break;
                }

                if (current.Depth >= MaxExpandDepth)
                {
                    warnings.Add("階層が深すぎるサブフォルダ（深度 8 超過）はスキップしました。");
                    continue;
                }

                string[] subDirs;
                try
                {
                    subDirs = _fileSystem.GetDirectories(current.Path);
                }
                catch (Exception ex)
                {
                    LogWarn("Failed to enumerate subdirectories: " + ex.GetType().Name);
                    continue;
                }

                if (subDirs != null)
                {
                    Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = subDirs.Length - 1; i >= 0; i--)
                    {
                        string subDir = subDirs[i];
                        if (IsReparsePoint(subDir))
                        {
                            warnings.Add("リンクフォルダ（ReparsePoint）をスキップしました。");
                            continue;
                        }
                        pendingDirs.Push(new DirEntry(subDir, current.Depth + 1));
                    }
                }
            }

            if (hitLimit)
            {
                warnings.Add(string.Format(CultureInfo.InvariantCulture, "一度に追加できる最大件数（{0} 件）に達したため、残りはスキップしました。", MaxExpandedFiles));
            }

            return items;
        }

        public BatchConversionResult Execute(
            BatchConversionRequest request,
            IProgressSink progress,
            CancellationToken cancellationToken)
        {
            BatchConversionResult batch = new BatchConversionResult();
            if (request == null || request.InputPaths == null || request.InputPaths.Count == 0)
            {
                batch.Status = JobCompletionStatus.Failed;
                batch.ErrorCode = AppErrorCode.InputFileNotFound;
                batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.InputFileNotFound);
                return batch;
            }

            AudioQuality quality = QualityPresets.NormalizeOrDefault(request.Quality);
            List<string> expandWarnings;
            List<ConversionItem> items;
            try
            {
                items = BuildConversionItems(request.InputPaths, cancellationToken, out expandWarnings);
            }
            catch (OperationCanceledException)
            {
                batch.Status = JobCompletionStatus.Cancelled;
                batch.ErrorCode = AppErrorCode.Cancelled;
                batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.Cancelled);
                return batch;
            }

            for (int i = 0; i < expandWarnings.Count; i++)
            {
                batch.Warnings.Add(expandWarnings[i]);
                ReportEvent(progress, JobProgressKind.Warning, 0, items.Count, 0, 0, expandWarnings[i], string.Empty, null, expandWarnings[i]);
            }

            batch.Items = items;
            if (items.Count == 0)
            {
                batch.Status = JobCompletionStatus.Failed;
                batch.ErrorCode = AppErrorCode.UnsupportedInputFormat;
                batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.UnsupportedInputFormat);
                return batch;
            }

            if (request.OutputMode == ConvertOutputMode.CustomDirectory)
            {
                if (string.IsNullOrWhiteSpace(request.OutputDirectory))
                {
                    batch.Status = JobCompletionStatus.Failed;
                    batch.ErrorCode = AppErrorCode.OutputPathInvalid;
                    batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.OutputPathInvalid);
                    return batch;
                }

                try
                {
                    if (!_fileSystem.DirectoryExists(request.OutputDirectory))
                    {
                        _fileSystem.CreateDirectory(request.OutputDirectory);
                    }
                    if (!_fileSystem.IsDirectoryWritable(request.OutputDirectory))
                    {
                        batch.Status = JobCompletionStatus.Failed;
                        batch.ErrorCode = AppErrorCode.OutputAccessDenied;
                        batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.OutputAccessDenied);
                        return batch;
                    }
                }
                catch (Exception ex)
                {
                    LogWarn("Custom output directory check failed: " + ex.GetType().Name);
                    batch.Status = JobCompletionStatus.Failed;
                    batch.ErrorCode = AppErrorCode.OutputAccessDenied;
                    batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.OutputAccessDenied);
                    return batch;
                }
            }

            // 出力先フォルダ別空き容量事前見積もり
            Dictionary<string, List<double>> estimatesByDir = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                ConversionItem item = items[i];
                string targetDir = ResolveTargetDirectory(request, item.SourcePath);
                if (string.IsNullOrWhiteSpace(targetDir))
                {
                    continue;
                }

                double est = item.EstimatedDurationSeconds.HasValue
                    ? Math.Max(0.0, item.EstimatedDurationSeconds.Value) * (quality.BitrateKbps * 1000.0 / 8.0)
                    : Math.Max(0.0, item.FileSizeBytes);

                List<double> list;
                if (!estimatesByDir.TryGetValue(targetDir, out list))
                {
                    list = new List<double>();
                    estimatesByDir[targetDir] = list;
                }
                list.Add(est);
            }

            foreach (KeyValuePair<string, List<double>> pair in estimatesByDir)
            {
                long required = RipPipeline.CalculateRequiredFreeSpaceBytes(pair.Value);
                long freeSpace = _fileSystem.GetAvailableFreeSpace(pair.Key);
                if (freeSpace >= 0 && freeSpace < required)
                {
                    batch.Status = JobCompletionStatus.Failed;
                    batch.ErrorCode = AppErrorCode.DiskFull;
                    batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.DiskFull);
                    return batch;
                }
            }

            int total = items.Count;
            for (int i = 0; i < total; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    for (int rest = i; rest < total; rest++)
                    {
                        items[rest].Status = ConversionItemStatus.Cancelled;
                    }
                    batch.Status = JobCompletionStatus.Cancelled;
                    batch.ErrorCode = AppErrorCode.Cancelled;
                    batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.Cancelled);
                    ReportEvent(progress, JobProgressKind.Cancelled, i, total, 0, CalcOverall(i, 0, total), batch.UserMessage, string.Empty, AppErrorCode.Cancelled, string.Empty);
                    return batch;
                }

                ConversionItem item = items[i];
                item.Status = ConversionItemStatus.Running;

                ConversionItemResult itemResult = new ConversionItemResult();
                itemResult.Id = item.Id;
                itemResult.SourcePath = item.SourcePath;

                string fileName = Path.GetFileName(item.SourcePath);
                ReportEvent(
                    progress,
                    JobProgressKind.ItemStarted,
                    i,
                    total,
                    0,
                    CalcOverall(i, 0, total),
                    string.Format(CultureInfo.InvariantCulture, "変換中 ({0}/{1}): {2}", i + 1, total, fileName),
                    string.Empty,
                    null,
                    string.Empty);

                AtomicFileWriter writer = null;
                try
                {
                    if (!_fileSystem.FileExists(item.SourcePath))
                    {
                        throw new AppException(AppErrorCode.InputFileNotFound, "Source file missing before conversion.");
                    }

                    string targetDir = ResolveTargetDirectory(request, item.SourcePath);
                    if (!_fileSystem.IsDirectoryWritable(targetDir))
                    {
                        throw new AppException(AppErrorCode.OutputAccessDenied, "Target directory is not writable.");
                    }

                    string parentDir;
                    string baseName;
                    string initialCandidate = OutputPathResolver.ResolveConversionOutputPath(
                        _fileSystem,
                        targetDir,
                        item.SourcePath,
                        out parentDir,
                        out baseName);

                    TrackMetadata metadata = PrepareMetadataForItem(item, request.PreserveExistingTags, itemResult, batch, progress, i, total);

                    writer = new AtomicFileWriter(_fileSystem, parentDir, baseName, _logger);
                    string tempEncodePath = writer.CreateEncodeTempPath();

                    int itemIndex = i;
                    Action<int> pctCb = delegate(int pct)
                    {
                        int clamped = Math.Min(100, Math.Max(0, pct));
                        ReportEvent(
                            progress,
                            JobProgressKind.Progress,
                            itemIndex,
                            total,
                            clamped,
                            CalcOverall(itemIndex, clamped, total),
                            string.Format(CultureInfo.InvariantCulture, "変換中 ({0}/{1}): {2}%", itemIndex + 1, total, clamped),
                            string.Empty,
                            null,
                            string.Empty);
                    };

                    Action<string> warnCb = delegate(string warning)
                    {
                        if (!string.IsNullOrEmpty(warning))
                        {
                            itemResult.Warnings.Add(warning);
                            batch.Warnings.Add(warning);
                            ReportEvent(progress, JobProgressKind.Warning, itemIndex, total, 0, CalcOverall(itemIndex, 0, total), warning, string.Empty, null, warning);
                        }
                    };

                    _transcoder.TranscodeFileToMp3(
                        item.SourcePath,
                        quality,
                        tempEncodePath,
                        pctCb,
                        warnCb,
                        cancellationToken);

                    cancellationToken.ThrowIfCancellationRequested();

                    if (metadata != null && metadata.HasAnyField())
                    {
                        try
                        {
                            string tempTaggedPath = writer.CreateTagTempPath();
                            Id3v2Builder.WriteTaggedMp3File(_fileSystem, tempEncodePath, tempTaggedPath, metadata);
                            writer.SwitchActiveTempPath(tempTaggedPath, true);
                        }
                        catch (AppException tagEx)
                        {
                            // タグ付与失敗時（不正カバー等）は画像を除いてテキストタグのみ試行するか警告して変換出力を優先
                            if (tagEx.ErrorCode == AppErrorCode.InvalidCoverImage && metadata.CoverImageBytes != null)
                            {
                                metadata.CoverImageBytes = null;
                                metadata.CoverMimeType = null;
                                string warnMsg = ErrorCatalog.Get(AppErrorCode.InvalidCoverImage).Message + "（ジャケット画像をスキップして続行しました）";
                                itemResult.Warnings.Add(warnMsg);
                                batch.Warnings.Add(warnMsg);
                                if (metadata.HasAnyField())
                                {
                                    string tempTaggedRetry = writer.CreateTagTempPath();
                                    Id3v2Builder.WriteTaggedMp3File(_fileSystem, tempEncodePath, tempTaggedRetry, metadata);
                                    writer.SwitchActiveTempPath(tempTaggedRetry, true);
                                }
                            }
                            else
                            {
                                throw;
                            }
                        }
                    }

                    string committedPath = writer.Commit(initialCandidate);
                    item.Status = ConversionItemStatus.Succeeded;
                    item.OutputPath = committedPath;
                    item.AppliedBitrateKbps = quality.BitrateKbps;

                    itemResult.Status = ConversionItemStatus.Succeeded;
                    itemResult.OutputPath = committedPath;
                    itemResult.AppliedBitrateKbps = quality.BitrateKbps;
                    batch.Results.Add(itemResult);
                    batch.SucceededCount++;

                    ReportEvent(progress, JobProgressKind.ItemCompleted, i, total, 100, CalcOverall(i, 100, total), "変換完了", committedPath, null, string.Empty);
                }
                catch (OperationCanceledException)
                {
                    item.Status = ConversionItemStatus.Cancelled;
                    itemResult.Status = ConversionItemStatus.Cancelled;
                    itemResult.ErrorCode = AppErrorCode.Cancelled;
                    itemResult.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.Cancelled);
                    batch.Results.Add(itemResult);
                    for (int rest = i + 1; rest < total; rest++)
                    {
                        items[rest].Status = ConversionItemStatus.Cancelled;
                    }
                    batch.Status = JobCompletionStatus.Cancelled;
                    batch.ErrorCode = AppErrorCode.Cancelled;
                    batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.Cancelled);
                    ReportEvent(progress, JobProgressKind.Cancelled, i, total, 0, CalcOverall(i, 0, total), batch.UserMessage, string.Empty, AppErrorCode.Cancelled, string.Empty);
                    return batch;
                }
                catch (AppException ex)
                {
                    RecordItemFailure(item, itemResult, batch, progress, i, total, ex.ErrorCode, ex.TechnicalDetail, ex.HResult);
                }
                catch (UnauthorizedAccessException ex)
                {
                    RecordItemFailure(item, itemResult, batch, progress, i, total, AppErrorCode.OutputAccessDenied, ex.GetType().Name, ex.HResult);
                }
                catch (IOException ex)
                {
                    AppErrorCode fallback = AtomicFileWriter.IsCollisionHResult(ex.HResult)
                        ? AppErrorCode.OutputFileCollision
                        : AppErrorCode.UnsupportedInputFormat;
                    AppErrorCode code = AtomicFileWriter.ClassifyIoErrorCode(ex.HResult, fallback);
                    RecordItemFailure(item, itemResult, batch, progress, i, total, code, ex.GetType().Name, ex.HResult);
                }
                catch (Exception ex)
                {
                    RecordItemFailure(item, itemResult, batch, progress, i, total, AppErrorCode.Unknown, ex.GetType().Name, ex.HResult);
                }
                finally
                {
                    if (writer != null)
                    {
                        writer.Dispose();
                    }
                }
            }

            if (batch.SucceededCount == 0)
            {
                batch.Status = JobCompletionStatus.Failed;
                batch.ErrorCode = AppErrorCode.UnsupportedInputFormat;
                batch.UserMessage = "すべてのファイルの変換に失敗しました。";
            }
            else if (batch.FailedCount > 0 || batch.Warnings.Count > 0)
            {
                batch.Status = JobCompletionStatus.CompletedWithWarnings;
                batch.UserMessage = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} 件の変換が完了しました（失敗 {1} 件・お知らせ {2} 件）。",
                    batch.SucceededCount,
                    batch.FailedCount,
                    batch.Warnings.Count);
            }
            else
            {
                batch.Status = JobCompletionStatus.Completed;
                batch.UserMessage = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} 件すべての変換が完了しました。",
                    batch.SucceededCount);
            }

            ReportEvent(progress, JobProgressKind.Finished, total, total, 100, 100, batch.UserMessage, string.Empty, null, string.Empty);
            return batch;
        }

        private TrackMetadata PrepareMetadataForItem(
            ConversionItem item,
            bool preserveExistingTags,
            ConversionItemResult itemResult,
            BatchConversionResult batch,
            IProgressSink progress,
            int index,
            int total)
        {
            string defaultTitle = Path.GetFileNameWithoutExtension(item.SourcePath) ?? string.Empty;
            TrackMetadata metadata = new TrackMetadata();
            metadata.Title = defaultTitle;

            if (preserveExistingTags && string.Equals(item.Extension, ".mp3", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    TrackMetadata existing = Id3v2Reader.ReadFromFile(_fileSystem, item.SourcePath, _logger);
                    if (existing != null)
                    {
                        if (!string.IsNullOrEmpty(existing.Title))
                        {
                            metadata.Title = existing.Title;
                        }
                        metadata.Artist = existing.Artist ?? string.Empty;
                        metadata.Album = existing.Album ?? string.Empty;
                        metadata.TrackNumber = existing.TrackNumber;
                        metadata.TrackTotal = existing.TrackTotal;
                        metadata.Year = existing.Year;
                        metadata.CoverImageBytes = existing.CoverImageBytes;
                        metadata.CoverMimeType = existing.CoverMimeType;
                    }
                }
                catch (AppException ex)
                {
                    string warn = "既存タグの読み取りをスキップし、ファイル名を曲名として続行しました。";
                    LogWarn("Skipped unreadable ID3v2 tag: " + ex.ErrorCode.ToString());
                    itemResult.Warnings.Add(warn);
                    batch.Warnings.Add(warn);
                    ReportEvent(progress, JobProgressKind.Warning, index, total, 0, CalcOverall(index, 0, total), warn, string.Empty, ex.ErrorCode, ex.TechnicalDetail);
                }
                catch (Exception ex)
                {
                    string warn = "既存タグの読み取りをスキップし、ファイル名を曲名として続行しました。";
                    LogWarn("Skipped unreadable ID3v2 tag: " + ex.GetType().Name);
                    itemResult.Warnings.Add(warn);
                    batch.Warnings.Add(warn);
                    ReportEvent(progress, JobProgressKind.Warning, index, total, 0, CalcOverall(index, 0, total), warn, string.Empty, AppErrorCode.InvalidId3Tag, ex.GetType().Name);
                }
            }

            return metadata;
        }

        private void RecordItemFailure(
            ConversionItem item,
            ConversionItemResult itemResult,
            BatchConversionResult batch,
            IProgressSink progress,
            int index,
            int total,
            AppErrorCode code,
            string detail,
            int hresult)
        {
            string msg = ErrorCatalog.FormatUserMessage(code);
            item.Status = ConversionItemStatus.Failed;
            item.ErrorCode = code;
            item.UserMessage = msg;

            itemResult.Status = ConversionItemStatus.Failed;
            itemResult.ErrorCode = code;
            itemResult.UserMessage = msg;
            batch.Results.Add(itemResult);
            batch.FailedCount++;

            if (_logger != null)
            {
                _logger.LogError("BatchConversionPipeline", code, detail + " ext=" + item.Extension, null, hresult);
            }

            ReportEvent(progress, JobProgressKind.ItemFailed, index, total, 0, CalcOverall(index, 0, total), msg, string.Empty, code, detail);
        }

        private void TryAddFileItem(
            string fullPath,
            List<ConversionItem> items,
            HashSet<string> seenPaths,
            List<string> warnings)
        {
            string fileName = Path.GetFileName(fullPath);
            if (string.IsNullOrEmpty(fileName))
            {
                return;
            }

            // 一時出力ファイル (.ec.<12hex>.t/.g.mp3) は再変換対象から除外
            if (AtomicFileWriter.IsTempFileName(fileName))
            {
                return;
            }

            string ext = Path.GetExtension(fileName);
            if (!IsSupportedExtension(ext))
            {
                return;
            }

            if (!seenPaths.Add(fullPath))
            {
                return;
            }

            long size = 0;
            try
            {
                size = _fileSystem.GetFileSize(fullPath);
            }
            catch (Exception ex)
            {
                LogWarn("Failed to stat file: " + ex.GetType().Name);
                warnings.Add("サイズを取得できないファイルをスキップしました。");
                return;
            }

            ConversionItem item = new ConversionItem();
            item.Id = (items.Count + 1).ToString(CultureInfo.InvariantCulture);
            item.SourcePath = fullPath;
            item.Extension = ext.ToLowerInvariant();
            item.FileSizeBytes = size;
            item.Status = ConversionItemStatus.Pending;
            items.Add(item);
        }

        private bool IsReparsePoint(string path)
        {
            try
            {
                FileAttributes attrs = _fileSystem.GetAttributes(path);
                return (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ResolveTargetDirectory(BatchConversionRequest request, string sourceFilePath)
        {
            if (request.OutputMode == ConvertOutputMode.CustomDirectory)
            {
                return request.OutputDirectory;
            }
            return Path.GetDirectoryName(sourceFilePath);
        }

        private void LogWarn(string message)
        {
            if (_logger != null)
            {
                _logger.LogWarning("BatchConversionPipeline", message);
            }
        }

        private static int CalcOverall(int index, int itemPercent, int total)
        {
            if (total <= 0)
            {
                return 0;
            }
            return (int)Math.Min(100, Math.Max(0, ((index * 100) + itemPercent) / total));
        }

        private static void ReportEvent(
            IProgressSink progress,
            JobProgressKind kind,
            int index,
            int count,
            int itemPct,
            int overallPct,
            string statusText,
            string outputPath,
            AppErrorCode? errorCode,
            string detail)
        {
            if (progress == null)
            {
                return;
            }

            JobProgressEvent ev = new JobProgressEvent();
            ev.Kind = kind;
            ev.ItemIndex = index;
            ev.ItemCount = count;
            ev.ItemPercent = itemPct;
            ev.OverallPercent = overallPct;
            ev.StatusText = statusText ?? string.Empty;
            ev.OutputPath = outputPath ?? string.Empty;
            ev.ErrorCode = errorCode;
            ev.Detail = detail ?? string.Empty;
            progress.Report(ev);
        }

        private struct DirEntry
        {
            public readonly string Path;
            public readonly int Depth;

            public DirEntry(string path, int depth)
            {
                Path = path;
                Depth = depth;
            }
        }
    }
}
