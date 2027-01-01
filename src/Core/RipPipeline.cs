using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace EasyCdMp3.Core
{
    public sealed class RipPipeline
    {
        public const int InitialChunkSectors = 26;
        public const int CdSampleRate = 44100;
        public const int CdChannels = 2;
        public const int CdBitsPerSample = 16;
        public const int SectorSize = CdTocParser.SectorSizeBytes;
        public const long MinRequiredFreeSpaceBytes = 32L * 1024L * 1024L;
        public const long FreeSpaceBufferBytes = 16L * 1024L * 1024L;

        private static readonly int[] ChunkSizes = new int[] { 26, 16, 8, 1 };
        private static readonly int[] RetryDelaysMs = new int[] { 100, 250, 500 };

        private readonly ICdDriveBackend _cdBackend;
        private readonly IAudioTranscoder _transcoder;
        private readonly IFileSystem _fileSystem;
        private readonly IClock _clock;
        private readonly DiagnosticLogger _logger;

        public RipPipeline(
            ICdDriveBackend cdBackend,
            IAudioTranscoder transcoder,
            IFileSystem fileSystem,
            IClock clock,
            DiagnosticLogger logger)
        {
            if (cdBackend == null)
            {
                throw new ArgumentNullException("cdBackend");
            }
            if (transcoder == null)
            {
                throw new ArgumentNullException("transcoder");
            }
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }

            _cdBackend = cdBackend;
            _transcoder = transcoder;
            _fileSystem = fileSystem;
            _clock = clock ?? new SystemClock();
            _logger = logger;
        }

        public static long CalculateRequiredFreeSpaceBytes(IList<double> estimatedSizesBytes)
        {
            double total = 0.0;
            double maxSingle = 0.0;
            if (estimatedSizesBytes != null)
            {
                for (int i = 0; i < estimatedSizesBytes.Count; i++)
                {
                    double size = Math.Max(0.0, estimatedSizesBytes[i]);
                    total += size;
                    if (size > maxSingle)
                    {
                        maxSingle = size;
                    }
                }
            }

            double peak = Math.Max(total, maxSingle);
            long computed = (long)Math.Ceiling(peak * 2.2) + FreeSpaceBufferBytes;
            return Math.Max(MinRequiredFreeSpaceBytes, computed);
        }

        public RipBatchResult Execute(RipRequest request, IProgressSink progress, CancellationToken cancellationToken)
        {
            RipBatchResult batch = new RipBatchResult();
            if (request == null || request.Toc == null || request.SelectedTracks == null || request.SelectedTracks.Count == 0)
            {
                return FailBatch(batch, AppErrorCode.NoTracksSelected, "No tracks selected for ripping.");
            }

            AudioQuality quality = QualityPresets.NormalizeOrDefault(request.Quality);
            if (string.IsNullOrWhiteSpace(request.OutputDirectory))
            {
                return FailBatch(batch, AppErrorCode.OutputPathInvalid, "Output directory is empty.");
            }

            // オーディオトラックのみ対象（データトラック誤読取防止）
            List<CdTrack> targetTracks = new List<CdTrack>();
            for (int i = 0; i < request.SelectedTracks.Count; i++)
            {
                CdTrack track = request.SelectedTracks[i];
                if (track != null && track.IsAudio && track.SectorCount > 0)
                {
                    targetTracks.Add(track);
                }
            }

            if (targetTracks.Count == 0)
            {
                return FailBatch(batch, AppErrorCode.CdDataOnly, "Selected tracks contain no audio tracks.");
            }

            // ジャケット画像事前検証
            string verifiedCoverMime = null;
            if (request.CoverImageBytes != null && request.CoverImageBytes.Length > 0)
            {
                ImageValidationResult imgCheck = ImageValidator.Validate(request.CoverImageBytes, request.CoverMimeType);
                if (!imgCheck.IsValid)
                {
                    return FailBatch(batch, AppErrorCode.InvalidCoverImage, imgCheck.Reason);
                }
                verifiedCoverMime = imgCheck.MimeType;
            }

            // 各トラックの出力パス事前検証＆推定サイズ算出
            string albumDir = null;
            List<string> baseNames = new List<string>(targetTracks.Count);
            List<double> estimatedSizes = new List<double>(targetTracks.Count);
            double coverLen = (request.CoverImageBytes != null) ? request.CoverImageBytes.Length : 0.0;

            try
            {
                for (int i = 0; i < targetTracks.Count; i++)
                {
                    CdTrack track = targetTracks[i];
                    string parentDir;
                    string baseName;
                    OutputPathResolver.ResolveRipOutputPath(
                        _fileSystem,
                        request.OutputDirectory,
                        request.AlbumTitle,
                        track.TrackNumber,
                        track.Title,
                        out parentDir,
                        out baseName);

                    albumDir = parentDir;
                    baseNames.Add(baseName);
                    double audioEst = Math.Max(0.0, track.DurationSeconds) * (quality.BitrateKbps * 1000.0 / 8.0);
                    estimatedSizes.Add(audioEst + coverLen);
                }
            }
            catch (AppException ex)
            {
                return FailBatch(batch, ex.ErrorCode, ex.TechnicalDetail);
            }

            batch.OutputDirectory = albumDir;

            // 保存先作成・書込可確認
            try
            {
                if (!_fileSystem.DirectoryExists(request.OutputDirectory))
                {
                    _fileSystem.CreateDirectory(request.OutputDirectory);
                }
                if (!_fileSystem.DirectoryExists(albumDir))
                {
                    _fileSystem.CreateDirectory(albumDir);
                }
                if (!_fileSystem.IsDirectoryWritable(albumDir))
                {
                    return FailBatch(batch, AppErrorCode.OutputAccessDenied, "Album output directory is not writable.");
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                return FailBatch(batch, AppErrorCode.OutputAccessDenied, ex.GetType().Name);
            }
            catch (IOException ex)
            {
                return FailBatch(batch, AppErrorCode.OutputAccessDenied, ex.GetType().Name);
            }

            // 空き容量事前チェック
            long requiredBytes = CalculateRequiredFreeSpaceBytes(estimatedSizes);
            long freeSpace = _fileSystem.GetAvailableFreeSpace(albumDir);
            if (freeSpace >= 0 && freeSpace < requiredBytes)
            {
                return FailBatch(
                    batch,
                    AppErrorCode.DiskFull,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Insufficient space: free={0}, required={1}",
                        freeSpace,
                        requiredBytes));
            }

            // セッション内で学習・維持するチャンクサイズ（26 -> 16 -> 8 -> 1）
            int learnedChunkSectors = InitialChunkSectors;
            byte[] readBuffer = new byte[InitialChunkSectors * SectorSize];

            int totalTracks = targetTracks.Count;
            for (int i = 0; i < totalTracks; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    batch.Status = JobCompletionStatus.Cancelled;
                    batch.ErrorCode = AppErrorCode.Cancelled;
                    batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.Cancelled);
                    ReportEvent(progress, JobProgressKind.Cancelled, i, totalTracks, 0, CalcOverall(i, 0, totalTracks), batch.UserMessage, null, AppErrorCode.Cancelled, string.Empty);
                    return batch;
                }

                CdTrack track = targetTracks[i];
                string baseName = baseNames[i];
                RipTrackResult trackResult = new RipTrackResult();
                trackResult.TrackNumber = track.TrackNumber;
                trackResult.Title = track.Title;

                ReportEvent(
                    progress,
                    JobProgressKind.ItemStarted,
                    i,
                    totalTracks,
                    0,
                    CalcOverall(i, 0, totalTracks),
                    string.Format(CultureInfo.InvariantCulture, "トラック {0:D2} を取り込み中…", track.TrackNumber),
                    string.Empty,
                    null,
                    string.Empty);

                AtomicFileWriter writer = null;
                try
                {
                    string parentDir;
                    string resolvedBase;
                    string initialCandidate = OutputPathResolver.ResolveRipOutputPath(
                        _fileSystem,
                        request.OutputDirectory,
                        request.AlbumTitle,
                        track.TrackNumber,
                        track.Title,
                        out parentDir,
                        out resolvedBase);

                    writer = new AtomicFileWriter(_fileSystem, parentDir, resolvedBase, _logger);
                    string tempEncodePath = writer.CreateEncodeTempPath();

                    Action<string> warningCb = delegate(string warning)
                    {
                        if (!string.IsNullOrEmpty(warning))
                        {
                            trackResult.Warnings.Add(warning);
                            batch.Warnings.Add(warning);
                            ReportEvent(progress, JobProgressKind.Warning, i, totalTracks, 0, CalcOverall(i, 0, totalTracks), warning, string.Empty, null, warning);
                        }
                    };

                    int trackIndex = i;
                    int trackTotalSectors = track.SectorCount;
                    int startLba = track.StartLba;
                    int endLba = track.EndLbaExclusive;

                    _transcoder.EncodePcmToMp3(
                        CdSampleRate,
                        CdChannels,
                        CdBitsPerSample,
                        quality,
                        tempEncodePath,
                        delegate(IPcmStreamWriter pcmWriter)
                        {
                            int currentLba = startLba;
                            int remaining = endLba - startLba;
                            int lastReportedPercent = -1;

                            while (remaining > 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();

                                int sectorsRead = ReadSectorsWithRetry(
                                    request.DriveLetter,
                                    currentLba,
                                    remaining,
                                    readBuffer,
                                    ref learnedChunkSectors,
                                    cancellationToken);

                                int bytesRead = sectorsRead * SectorSize;
                                pcmWriter.WritePcm(readBuffer, 0, bytesRead);

                                currentLba += sectorsRead;
                                remaining -= sectorsRead;

                                int done = trackTotalSectors - remaining;
                                int itemPct = (int)Math.Min(100L, Math.Max(0L, ((long)done * 100L) / Math.Max(1, trackTotalSectors)));
                                if (itemPct != lastReportedPercent)
                                {
                                    lastReportedPercent = itemPct;
                                    ReportEvent(
                                        progress,
                                        JobProgressKind.Progress,
                                        trackIndex,
                                        totalTracks,
                                        itemPct,
                                        CalcOverall(trackIndex, itemPct, totalTracks),
                                        string.Format(CultureInfo.InvariantCulture, "トラック {0:D2} を取り込み中… ({1}%)", track.TrackNumber, itemPct),
                                        string.Empty,
                                        null,
                                        string.Empty);
                                }
                            }

                            pcmWriter.Complete();
                        },
                        warningCb,
                        cancellationToken);

                    cancellationToken.ThrowIfCancellationRequested();

                    TrackMetadata metadata = new TrackMetadata();
                    metadata.Title = track.Title;
                    metadata.Artist = !string.IsNullOrEmpty(track.Artist) ? track.Artist : request.AlbumArtist;
                    metadata.Album = request.AlbumTitle;
                    metadata.TrackNumber = track.TrackNumber;
                    metadata.TrackTotal = request.Toc.AudioTracks.Count > 0 ? request.Toc.AudioTracks.Count : totalTracks;
                    metadata.Year = request.Year;
                    metadata.CoverImageBytes = request.CoverImageBytes;
                    metadata.CoverMimeType = verifiedCoverMime;

                    if (metadata.HasAnyField())
                    {
                        string tempTaggedPath = writer.CreateTagTempPath();
                        Id3v2Builder.WriteTaggedMp3File(_fileSystem, tempEncodePath, tempTaggedPath, metadata);
                        writer.SwitchActiveTempPath(tempTaggedPath, true);
                    }

                    string committedPath = writer.Commit(initialCandidate);
                    trackResult.Succeeded = true;
                    trackResult.OutputPath = committedPath;
                    trackResult.AppliedBitrateKbps = quality.BitrateKbps;
                    batch.TrackResults.Add(trackResult);

                    ReportEvent(
                        progress,
                        JobProgressKind.ItemCompleted,
                        i,
                        totalTracks,
                        100,
                        CalcOverall(i, 100, totalTracks),
                        string.Format(CultureInfo.InvariantCulture, "トラック {0:D2} が完了しました", track.TrackNumber),
                        committedPath,
                        null,
                        string.Empty);
                }
                catch (OperationCanceledException)
                {
                    batch.Status = JobCompletionStatus.Cancelled;
                    batch.ErrorCode = AppErrorCode.Cancelled;
                    batch.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.Cancelled);
                    ReportEvent(progress, JobProgressKind.Cancelled, i, totalTracks, 0, CalcOverall(i, 0, totalTracks), batch.UserMessage, string.Empty, AppErrorCode.Cancelled, string.Empty);
                    return batch;
                }
                catch (AppException ex)
                {
                    trackResult.Succeeded = false;
                    trackResult.ErrorCode = ex.ErrorCode;
                    trackResult.UserMessage = ex.UserMessage;
                    batch.TrackResults.Add(trackResult);
                    LogError(ex.ErrorCode, ex.TechnicalDetail, ex.HResult);
                    ReportEvent(progress, JobProgressKind.ItemFailed, i, totalTracks, 0, CalcOverall(i, 0, totalTracks), ex.UserMessage, string.Empty, ex.ErrorCode, ex.TechnicalDetail);
                    return FailBatch(batch, ex.ErrorCode, ex.TechnicalDetail);
                }
                catch (UnauthorizedAccessException ex)
                {
                    AppErrorCode code = AppErrorCode.OutputAccessDenied;
                    trackResult.Succeeded = false;
                    trackResult.ErrorCode = code;
                    trackResult.UserMessage = ErrorCatalog.FormatUserMessage(code);
                    batch.TrackResults.Add(trackResult);
                    LogError(code, ex.GetType().Name, ex.HResult);
                    return FailBatch(batch, code, ex.GetType().Name);
                }
                catch (IOException ex)
                {
                    AppErrorCode fallback = AtomicFileWriter.IsCollisionHResult(ex.HResult)
                        ? AppErrorCode.OutputFileCollision
                        : AppErrorCode.CdReadError;
                    AppErrorCode code = AtomicFileWriter.ClassifyIoErrorCode(ex.HResult, fallback);
                    trackResult.Succeeded = false;
                    trackResult.ErrorCode = code;
                    trackResult.UserMessage = ErrorCatalog.FormatUserMessage(code);
                    batch.TrackResults.Add(trackResult);
                    LogError(code, ex.GetType().Name, ex.HResult);
                    return FailBatch(batch, code, ex.GetType().Name);
                }
                catch (Exception ex)
                {
                    trackResult.Succeeded = false;
                    trackResult.ErrorCode = AppErrorCode.Unknown;
                    trackResult.UserMessage = ErrorCatalog.FormatUserMessage(AppErrorCode.Unknown);
                    batch.TrackResults.Add(trackResult);
                    LogError(AppErrorCode.Unknown, ex.GetType().Name, ex.HResult);
                    return FailBatch(batch, AppErrorCode.Unknown, ex.GetType().Name);
                }
                finally
                {
                    if (writer != null)
                    {
                        writer.Dispose();
                    }
                }
            }

            batch.Status = (batch.Warnings.Count > 0)
                ? JobCompletionStatus.CompletedWithWarnings
                : JobCompletionStatus.Completed;
            batch.UserMessage = (batch.Status == JobCompletionStatus.CompletedWithWarnings)
                ? "取り込みが完了しました（一部お知らせがあります）。"
                : "すべての曲の取り込みが完了しました。";
            ReportEvent(progress, JobProgressKind.Finished, totalTracks, totalTracks, 100, 100, batch.UserMessage, batch.OutputDirectory, null, string.Empty);
            return batch;
        }

        private int ReadSectorsWithRetry(
            string driveLetter,
            int startLba,
            int remainingSectors,
            byte[] readBuffer,
            ref int learnedChunkSectors,
            CancellationToken cancellationToken)
        {
            Exception lastError = null;

            for (int attempt = 0; attempt <= RetryDelaysMs.Length; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int toRead = Math.Min(learnedChunkSectors, remainingSectors);
                try
                {
                    int bytesRead = _cdBackend.ReadRawSectors(driveLetter, startLba, toRead, readBuffer, 0);
                    int expectedBytes = toRead * SectorSize;
                    if (bytesRead != expectedBytes)
                    {
                        throw new AppException(
                            AppErrorCode.CdReadError,
                            string.Format(CultureInfo.InvariantCulture, "Short CD sector read: expected={0}, actual={1}", expectedBytes, bytesRead));
                    }
                    return toRead;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    int nextChunk = ShrinkChunkSize(learnedChunkSectors);
                    if (nextChunk < learnedChunkSectors)
                    {
                        learnedChunkSectors = nextChunk;
                        if (_logger != null)
                        {
                            _logger.LogWarning(
                                "RipPipeline",
                                string.Format(
                                    CultureInfo.InvariantCulture,
                                    "CD read retry {0} shrinking chunk size to {1} sectors.",
                                    attempt + 1,
                                    learnedChunkSectors));
                        }
                    }

                    if (attempt < RetryDelaysMs.Length)
                    {
                        _clock.Sleep(RetryDelaysMs[attempt], cancellationToken);
                    }
                }
            }

            if (lastError is AppException)
            {
                throw lastError;
            }

            throw new AppException(
                AppErrorCode.CdReadError,
                "CD sector read failed after all retries: " + (lastError != null ? lastError.GetType().Name : "unknown"),
                lastError);
        }

        private static int ShrinkChunkSize(int current)
        {
            for (int i = 0; i < ChunkSizes.Length; i++)
            {
                if (ChunkSizes[i] < current)
                {
                    return ChunkSizes[i];
                }
            }
            return 1;
        }

        private RipBatchResult FailBatch(RipBatchResult batch, AppErrorCode code, string detail)
        {
            batch.Status = JobCompletionStatus.Failed;
            batch.ErrorCode = code;
            batch.UserMessage = ErrorCatalog.FormatUserMessage(code);
            LogError(code, detail, null);
            return batch;
        }

        private void LogError(AppErrorCode code, string detail, int? hresult)
        {
            if (_logger != null)
            {
                _logger.LogError("RipPipeline", code, detail, null, hresult);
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
    }
}
