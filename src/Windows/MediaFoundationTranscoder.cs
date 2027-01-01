using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using EasyCdMp3.Core;

namespace EasyCdMp3.Windows
{
    public sealed class MediaFoundationTranscoder : IAudioTranscoder
    {
        private const int HnsPerSecond = 10000000;
        private const int VariantSize64 = 24;
        private const ushort VT_I8 = 20;
        private const ushort VT_UI8 = 21;

        private readonly DiagnosticLogger _logger;

        public MediaFoundationTranscoder(DiagnosticLogger logger)
        {
            _logger = logger;
        }

        public static string LocalPathToMfUri(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Path for Media Foundation URI is empty.");
            }
            if (PathSanitizer.ContainsControlOrNullChar(path))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Path contains control characters.");
            }

            string fullPath = Path.GetFullPath(path);
            Uri uri = new Uri(fullPath);
            if (!uri.IsFile)
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Only local file URI is allowed for Media Foundation.");
            }

            return uri.AbsoluteUri;
        }

        public static string LocalPathToSinkFilePath(string path)
        {
            return ValidateAndNormalizeLocalFilePath(path, true);
        }

        public static string LocalPathToSourceFilePath(string path)
        {
            return ValidateAndNormalizeLocalFilePath(path, false);
        }

        private static string ValidateAndNormalizeLocalFilePath(string path, bool isSink)
        {
            AppErrorCode invalidCode = isSink ? AppErrorCode.OutputPathInvalid : AppErrorCode.InputFileNotFound;
            AppErrorCode tooLongCode = isSink ? AppErrorCode.OutputPathTooLong : AppErrorCode.InputFileNotFound;
            AppErrorCode accessDeniedCode = isSink ? AppErrorCode.OutputAccessDenied : AppErrorCode.DrmProtectedOrUnreadable;
            string role = isSink ? "sink" : "source";
            string kindTitle = isSink ? "Output" : "Input";

            if (string.IsNullOrWhiteSpace(path))
            {
                throw new AppException(invalidCode, "Path for Media Foundation " + role + " is empty.");
            }
            if (PathSanitizer.ContainsControlOrNullChar(path) || path.IndexOf('\uFEFF') >= 0)
            {
                throw new AppException(invalidCode, "Path contains control characters.");
            }
            if (path.Length != path.Trim().Length)
            {
                throw new AppException(invalidCode, "Path must not have leading or trailing whitespace.");
            }

            if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                throw new AppException(invalidCode, "URI scheme is not allowed for Media Foundation " + role + " path.");
            }

            string slashNormalized = path.Replace('/', '\\');
            if (slashNormalized.StartsWith(@"\\.\", StringComparison.Ordinal)
                || slashNormalized.StartsWith(@"\\?\", StringComparison.Ordinal)
                || slashNormalized.StartsWith(@"\??\", StringComparison.Ordinal)
                || slashNormalized.StartsWith(@"\?\", StringComparison.Ordinal)
                || slashNormalized.StartsWith(@"\\\", StringComparison.Ordinal))
            {
                throw new AppException(invalidCode, "Device namespace path is not allowed for Media Foundation " + role + ".");
            }

            if (slashNormalized.StartsWith(@"\\", StringComparison.Ordinal))
            {
                if (Path.DirectorySeparatorChar != '\\')
                {
                    throw new AppException(invalidCode, "Only local file path is allowed for Media Foundation " + role + ".");
                }
                string uncBody = slashNormalized.Substring(2);
                string[] uncParts = uncBody.Split('\\');
                if (uncParts.Length < 3
                    || uncParts[0].Length == 0
                    || uncParts[1].Length == 0
                    || uncParts[2].Length == 0)
                {
                    throw new AppException(invalidCode, kindTitle + " " + role + " path must specify a file name.");
                }
            }

            bool isDriveLetterPrefix = path.Length >= 2
                && ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z'))
                && path[1] == ':';
            if (isDriveLetterPrefix && !PathSanitizer.IsWindowsDriveAbsolutePath(path))
            {
                throw new AppException(invalidCode, "Drive-relative path is not allowed for Media Foundation " + role + ".");
            }

            Uri rawUri;
            if (!PathSanitizer.IsWindowsDriveAbsolutePath(path)
                && Uri.TryCreate(path, UriKind.Absolute, out rawUri)
                && !rawUri.IsFile)
            {
                throw new AppException(invalidCode, "Only local file path is allowed for Media Foundation " + role + ".");
            }

            if (slashNormalized.EndsWith("\\", StringComparison.Ordinal))
            {
                throw new AppException(invalidCode, kindTitle + " " + role + " path must specify a file name.");
            }

            int lastSep = slashNormalized.LastIndexOf('\\');
            string lastSegment = (lastSep >= 0) ? slashNormalized.Substring(lastSep + 1) : slashNormalized;
            if (string.Equals(lastSegment, ".", StringComparison.Ordinal)
                || string.Equals(lastSegment, "..", StringComparison.Ordinal))
            {
                throw new AppException(invalidCode, kindTitle + " " + role + " path must specify a file name.");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (PathTooLongException ex)
            {
                throw new AppException(tooLongCode, kindTitle + " path is too long.", ex);
            }
            catch (ArgumentException ex)
            {
                throw new AppException(invalidCode, kindTitle + " path format is invalid.", ex);
            }
            catch (NotSupportedException ex)
            {
                throw new AppException(invalidCode, kindTitle + " path format is not supported.", ex);
            }
            catch (System.Security.SecurityException ex)
            {
                throw new AppException(accessDeniedCode, kindTitle + " path access is denied.", ex);
            }

            string fullSlashNormalized = fullPath.Replace('/', '\\');
            if (fullSlashNormalized.StartsWith(@"\\.\", StringComparison.Ordinal)
                || fullSlashNormalized.StartsWith(@"\\?\", StringComparison.Ordinal)
                || fullSlashNormalized.StartsWith(@"\??\", StringComparison.Ordinal)
                || fullSlashNormalized.StartsWith(@"\?\", StringComparison.Ordinal)
                || fullSlashNormalized.StartsWith(@"\\\", StringComparison.Ordinal))
            {
                throw new AppException(invalidCode, "Device namespace path is not allowed for Media Foundation " + role + ".");
            }

            if (fullSlashNormalized.EndsWith("\\", StringComparison.Ordinal)
                || string.IsNullOrEmpty(Path.GetFileName(fullPath)))
            {
                throw new AppException(invalidCode, kindTitle + " " + role + " path must specify a file name.");
            }

            string root = Path.GetPathRoot(fullPath) ?? string.Empty;
            if (root.Length > 0
                && string.Equals(fullSlashNormalized.TrimEnd('\\'), root.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                throw new AppException(invalidCode, kindTitle + " " + role + " path must specify a file name.");
            }

            Uri uri;
            if (!Uri.TryCreate(fullPath, UriKind.Absolute, out uri) || !uri.IsFile)
            {
                throw new AppException(invalidCode, "Only local file path is allowed for Media Foundation " + role + ".");
            }

            return fullPath;
        }

        public MfDiagnosticResult Diagnose()
        {
            return MediaFoundationDiagnostics.CheckAvailability(_logger);
        }

        public void EncodePcmToMp3(
            int inputSampleRate,
            int inputChannels,
            int inputBitsPerSample,
            AudioQuality quality,
            string tempOutputMp3Path,
            Action<IPcmStreamWriter> writeLoop,
            Action<string> warningCallback,
            CancellationToken cancellationToken)
        {
            if (writeLoop == null)
            {
                throw new ArgumentNullException("writeLoop");
            }
            if (string.IsNullOrWhiteSpace(tempOutputMp3Path))
            {
                throw new ArgumentNullException("tempOutputMp3Path");
            }

            PcmSampleEncoding inputEncoding = MapPcmEncodingFromBits(inputBitsPerSample);
            PcmFormat inputFormat = PcmConverter.CreateValidatedFormat(inputEncoding, inputBitsPerSample, inputSampleRate, inputChannels, 0u);
            AudioQuality normalizedQuality = QualityPresets.NormalizeOrDefault(quality);
            string outputFilePath = LocalPathToSinkFilePath(tempOutputMp3Path);

            bool comInitialized = false;
            bool mfStarted = false;
            IMFMediaType outputType = null;
            IMFMediaType inputType = null;
            IMFAttributes writerAttrs = null;
            IMFSinkWriter sinkWriter = null;

            try
            {
                InitializeComAndMf(out comInitialized, out mfStarted);

                int outSampleRate;
                int outChannels;
                int outBitrateKbps;
                outputType = SelectBestMp3OutputType(normalizedQuality, warningCallback, out outSampleRate, out outChannels, out outBitrateKbps);

                uint streamIndex;
                sinkWriter = CreateMp3SinkWriter(outputFilePath, outputType, outSampleRate, outChannels, out inputType, out writerAttrs, out streamIndex);
                int hr = sinkWriter.BeginWriting();
                ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "IMFSinkWriter.BeginWriting failed");

                PcmConverter converter = new PcmConverter(inputFormat, outSampleRate, outChannels);
                using (MfPcmStreamWriter writer = new MfPcmStreamWriter(sinkWriter, streamIndex, converter, outSampleRate, outChannels, cancellationToken))
                {
                    writeLoop(writer);
                    writer.Complete();
                    if (writer.TotalOutputFrames <= 0)
                    {
                        throw new AppException(AppErrorCode.UnsupportedInputFormat, "No PCM frames were supplied for encoding.");
                    }
                }

                hr = sinkWriter.FinalizeWriter();
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFSinkWriter.Finalize failed");
            }
            catch (DllNotFoundException ex)
            {
                throw new AppException(AppErrorCode.MediaFoundationMp3Unavailable, "Media Foundation DLL missing.", ex);
            }
            catch (EntryPointNotFoundException ex)
            {
                throw new AppException(AppErrorCode.MediaFoundationMp3Unavailable, "Media Foundation entry point missing.", ex);
            }
            finally
            {
                // 単一所有の逆順解放
                MediaFoundationInterop.SafeFinalReleaseComObject(sinkWriter);
                MediaFoundationInterop.SafeFinalReleaseComObject(writerAttrs);
                MediaFoundationInterop.SafeFinalReleaseComObject(inputType);
                MediaFoundationInterop.SafeFinalReleaseComObject(outputType);
                ShutdownComAndMf(mfStarted, comInitialized);
            }
        }

        public void TranscodeFileToMp3(
            string sourceFilePath,
            AudioQuality quality,
            string tempOutputMp3Path,
            Action<int> progressPercentCallback,
            Action<string> warningCallback,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath))
            {
                throw new ArgumentNullException("sourceFilePath");
            }
            if (string.IsNullOrWhiteSpace(tempOutputMp3Path))
            {
                throw new ArgumentNullException("tempOutputMp3Path");
            }

            AudioQuality normalizedQuality = QualityPresets.NormalizeOrDefault(quality);
            string sourceLocalPath = LocalPathToSourceFilePath(sourceFilePath);
            string outputFilePath = LocalPathToSinkFilePath(tempOutputMp3Path);

            bool comInitialized = false;
            bool mfStarted = false;
            IntPtr sourceByteStream = IntPtr.Zero;
            IMFSourceReader sourceReader = null;
            IMFMediaType outputType = null;
            IMFMediaType inputType = null;
            IMFAttributes writerAttrs = null;
            IMFSinkWriter sinkWriter = null;

            try
            {
                InitializeComAndMf(out comInitialized, out mfStarted);

                IntPtr tmpByteStream = IntPtr.Zero;
                int hr = MediaFoundationInterop.MFCreateFile(
                    MediaFoundationInterop.MF_ACCESSMODE_READ,
                    MediaFoundationInterop.MF_OPENMODE_FAIL_IF_NOT_EXIST,
                    MediaFoundationInterop.MF_FILEFLAGS_NONE,
                    sourceLocalPath,
                    out tmpByteStream);
                if (hr >= 0 && tmpByteStream != IntPtr.Zero)
                {
                    sourceByteStream = tmpByteStream;
                }
                if (hr < 0)
                {
                    ThrowIfFailed(hr, MapCreateFileError(hr), "MFCreateFile failed");
                }
                if (sourceByteStream == IntPtr.Zero)
                {
                    throw new AppException(
                        AppErrorCode.UnsupportedInputFormat,
                        "MFCreateFile succeeded but returned null byte stream.");
                }

                IMFSourceReader tmpSourceReader = null;
                hr = MediaFoundationInterop.MFCreateSourceReaderFromByteStream(
                    sourceByteStream,
                    null,
                    out tmpSourceReader);
                if (hr >= 0 && tmpSourceReader != null)
                {
                    sourceReader = tmpSourceReader;
                }
                if (hr < 0)
                {
                    ThrowIfFailed(hr, MapSourceReaderError(hr), "MFCreateSourceReaderFromByteStream failed");
                }
                if (sourceReader == null)
                {
                    throw new AppException(
                        AppErrorCode.UnsupportedInputFormat,
                        "MFCreateSourceReaderFromByteStream succeeded but returned null reader.");
                }

                hr = sourceReader.SetStreamSelection(MediaFoundationInterop.MF_SOURCE_READER_ALL_STREAMS, false);
                ThrowIfFailed(hr, AppErrorCode.UnsupportedInputFormat, "SetStreamSelection(ALL_STREAMS, false) failed");

                hr = sourceReader.SetStreamSelection(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, true);
                ThrowIfFailed(hr, AppErrorCode.UnsupportedInputFormat, "SetStreamSelection(FIRST_AUDIO_STREAM, true) failed");

                long totalDurationHns = TryGetDurationHns(sourceReader);
                ConfigureSourceReaderNativePcmOrFloat(sourceReader);

                PcmFormat activeInputFormat = ReadCurrentSourceFormat(sourceReader);

                int outSampleRate;
                int outChannels;
                int outBitrateKbps;
                outputType = SelectBestMp3OutputType(normalizedQuality, warningCallback, out outSampleRate, out outChannels, out outBitrateKbps);

                uint sinkStreamIndex;
                sinkWriter = CreateMp3SinkWriter(outputFilePath, outputType, outSampleRate, outChannels, out inputType, out writerAttrs, out sinkStreamIndex);
                hr = sinkWriter.BeginWriting();
                ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "IMFSinkWriter.BeginWriting failed");

                PcmConverter converter = new PcmConverter(activeInputFormat, outSampleRate, outChannels);
                long totalOutputFrames = 0;
                bool hasLockedStream = false;
                uint lockedStreamIndex = 0;
                int lastReportedPercent = -1;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    uint actualStreamIndex;
                    uint streamFlags;
                    long sampleTimestamp;
                    IMFSample sample = null;

                    try
                    {
                        hr = sourceReader.ReadSample(
                            MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM,
                            0u,
                            out actualStreamIndex,
                            out streamFlags,
                            out sampleTimestamp,
                            out sample);

                        ThrowIfFailed(hr, AppErrorCode.UnsupportedInputFormat, "IMFSourceReader.ReadSample failed");

                        if (!hasLockedStream)
                        {
                            lockedStreamIndex = actualStreamIndex;
                            hasLockedStream = true;
                        }
                        else if (actualStreamIndex != lockedStreamIndex)
                        {
                            // 初回確定ストリーム以外のサンプルは無視（sample は finally で解放）
                            continue;
                        }

                        if ((streamFlags & MediaFoundationInterop.MF_SOURCE_READERF_ERROR) != 0)
                        {
                            throw new AppException(AppErrorCode.UnsupportedInputFormat, "MF_SOURCE_READERF_ERROR signaled.");
                        }

                        if ((streamFlags & (MediaFoundationInterop.MF_SOURCE_READERF_NATIVEMEDIATYPECHANGED
                            | MediaFoundationInterop.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED
                            | MediaFoundationInterop.MF_SOURCE_READERF_NEWSTREAM)) != 0)
                        {
                            PcmFormat updatedFormat = ReadCurrentSourceFormat(sourceReader);
                            if (!AreFormatsEqual(activeInputFormat, updatedFormat))
                            {
                                byte[] flushed = converter.Flush();
                                WritePcmBytesToSink(sinkWriter, sinkStreamIndex, flushed, outSampleRate, outChannels, ref totalOutputFrames);
                                activeInputFormat = updatedFormat;
                                converter = new PcmConverter(activeInputFormat, outSampleRate, outChannels);
                            }
                        }

                        if ((streamFlags & MediaFoundationInterop.MF_SOURCE_READERF_STREAMTICK) != 0 && sample == null)
                        {
                            continue;
                        }

                        // sample != null 処理を ENDOFSTREAM 判定より先行実施
                        if (sample != null)
                        {
                            byte[] rawChunk = ReadContiguousSampleBytes(sample);
                            if (rawChunk != null && rawChunk.Length > 0)
                            {
                                byte[] converted = converter.Convert(rawChunk, 0, rawChunk.Length);
                                WritePcmBytesToSink(sinkWriter, sinkStreamIndex, converted, outSampleRate, outChannels, ref totalOutputFrames);
                            }

                            if (progressPercentCallback != null && totalDurationHns > 0 && sampleTimestamp >= 0)
                            {
                                int pct = (int)Math.Min(99L, Math.Max(0L, (sampleTimestamp * 100L) / totalDurationHns));
                                if (pct != lastReportedPercent)
                                {
                                    lastReportedPercent = pct;
                                    progressPercentCallback(pct);
                                }
                            }
                        }

                        if ((streamFlags & MediaFoundationInterop.MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                        {
                            break;
                        }
                    }
                    finally
                    {
                        MediaFoundationInterop.SafeFinalReleaseComObject(sample);
                    }
                }

                byte[] remaining = converter.Flush();
                WritePcmBytesToSink(sinkWriter, sinkStreamIndex, remaining, outSampleRate, outChannels, ref totalOutputFrames);

                // 0 サンプル検知：成功扱いにせず明示エラー
                if (totalOutputFrames == 0)
                {
                    throw new AppException(AppErrorCode.UnsupportedInputFormat, "Decoded zero audio samples from source file.");
                }

                hr = sinkWriter.FinalizeWriter();
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFSinkWriter.Finalize failed");

                if (progressPercentCallback != null)
                {
                    progressPercentCallback(100);
                }
            }
            catch (DllNotFoundException ex)
            {
                throw new AppException(AppErrorCode.MediaFoundationMp3Unavailable, "Media Foundation DLL missing.", ex);
            }
            catch (EntryPointNotFoundException ex)
            {
                throw new AppException(AppErrorCode.MediaFoundationMp3Unavailable, "Media Foundation entry point missing.", ex);
            }
            finally
            {
                // 単一所有の逆順解放
                // 読み取り専用 MFCreateFile バイトストリームは IMFByteStream::Close() 不要で、
                // sourceReader 解放後の最終 Release()（参照カウント 0）でハンドル解放される前提。
                try
                {
                    try
                    {
                        MediaFoundationInterop.SafeFinalReleaseComObject(sinkWriter);
                        MediaFoundationInterop.SafeFinalReleaseComObject(writerAttrs);
                        MediaFoundationInterop.SafeFinalReleaseComObject(inputType);
                        MediaFoundationInterop.SafeFinalReleaseComObject(outputType);
                        MediaFoundationInterop.SafeFinalReleaseComObject(sourceReader);
                    }
                    finally
                    {
                        MediaFoundationInterop.SafeReleaseComPointer(sourceByteStream);
                        sourceByteStream = IntPtr.Zero;
                    }
                }
                finally
                {
                    ShutdownComAndMf(mfStarted, comInitialized);
                }
            }
        }

        private void InitializeComAndMf(out bool comInitialized, out bool mfStarted)
        {
            comInitialized = false;
            mfStarted = false;

            int comHr = MediaFoundationInterop.CoInitializeEx(IntPtr.Zero, MediaFoundationInterop.COINIT_MULTITHREADED);
            if (comHr == MediaFoundationInterop.S_OK || comHr == MediaFoundationInterop.S_FALSE)
            {
                comInitialized = true;
            }
            else if (comHr == MediaFoundationInterop.RPC_E_CHANGED_MODE)
            {
                comInitialized = false;
            }
            else if (comHr < 0)
            {
                ThrowIfFailed(comHr, AppErrorCode.MediaFoundationMp3Unavailable, "CoInitializeEx failed");
            }

            int mfHr = MediaFoundationInterop.MFStartup(
                MediaFoundationInterop.MF_VERSION,
                MediaFoundationInterop.MFSTARTUP_NOSOCKET);
            if (mfHr < 0)
            {
                if (comInitialized)
                {
                    MediaFoundationInterop.CoUninitialize();
                    comInitialized = false;
                }
                ThrowIfFailed(mfHr, AppErrorCode.MediaFoundationMp3Unavailable, "MFStartup failed");
            }

            // MFStartup 成功時のみ finally で MFShutdown を呼ぶ
            mfStarted = true;
        }

        private static void ShutdownComAndMf(bool mfStarted, bool comInitialized)
        {
            if (mfStarted)
            {
                MediaFoundationInterop.MFShutdown();
            }
            if (comInitialized)
            {
                MediaFoundationInterop.CoUninitialize();
            }
        }

        private IMFMediaType SelectBestMp3OutputType(
            AudioQuality quality,
            Action<string> warningCallback,
            out int outSampleRate,
            out int outChannels,
            out int outBitrateKbps)
        {
            uint usedFlags;
            int enumHr;
            IMFCollection collection = MediaFoundationDiagnostics.EnumerateMp3OutputTypes(out usedFlags, out enumHr);
            if (collection == null)
            {
                throw new AppException(
                    AppErrorCode.MediaFoundationMp3Unavailable,
                    "No MP3 output types available hr=0x" + enumHr.ToString("X8", CultureInfo.InvariantCulture));
            }

            IMFMediaType bestType = null;
            int bestScore = int.MinValue;
            int bestSampleRate = 0;
            int bestChannels = 0;
            int bestAvgBps = 0;
            int targetAvgBps = (quality.BitrateKbps * 1000) / 8;

            Guid srKey = MediaFoundationInterop.MF_MT_AUDIO_SAMPLES_PER_SECOND;
            Guid chKey = MediaFoundationInterop.MF_MT_AUDIO_NUM_CHANNELS;
            Guid bpsKey = MediaFoundationInterop.MF_MT_AUDIO_AVG_BYTES_PER_SECOND;

            try
            {
                uint count;
                int hr = collection.GetElementCount(out count);
                ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "IMFCollection.GetElementCount failed");

                for (uint i = 0; i < count; i++)
                {
                    object elemObj = null;
                    bool ownershipTransferred = false;
                    try
                    {
                        if (collection.GetElement(i, out elemObj) < 0 || elemObj == null)
                        {
                            continue;
                        }

                        IMFMediaType candidate = elemObj as IMFMediaType;
                        if (candidate == null)
                        {
                            continue;
                        }

                        uint sr;
                        uint ch;
                        uint avgBps;
                        if (candidate.GetUINT32(ref srKey, out sr) < 0
                            || candidate.GetUINT32(ref chKey, out ch) < 0
                            || candidate.GetUINT32(ref bpsKey, out avgBps) < 0)
                        {
                            continue;
                        }

                        int score = 0;
                        if ((int)sr == quality.PreferredSampleRate)
                        {
                            score += 1000000;
                        }
                        else if (sr == 44100u)
                        {
                            score += 900000;
                        }
                        else if (sr == 48000u)
                        {
                            score += 800000;
                        }
                        else
                        {
                            score += 100000;
                        }

                        if ((int)ch == quality.Channels)
                        {
                            score += 100000;
                        }

                        int diffBps = Math.Abs((int)avgBps - targetAvgBps);
                        score -= Math.Min(diffBps, 99999);

                        if (score > bestScore)
                        {
                            if (bestType != null)
                            {
                                MediaFoundationInterop.SafeFinalReleaseComObject(bestType);
                            }
                            bestType = candidate;
                            bestScore = score;
                            bestSampleRate = (int)sr;
                            bestChannels = (int)ch;
                            bestAvgBps = (int)avgBps;
                            ownershipTransferred = true;
                        }
                    }
                    finally
                    {
                        if (!ownershipTransferred)
                        {
                            MediaFoundationInterop.SafeFinalReleaseComObject(elemObj);
                        }
                    }
                }
            }
            catch (Exception)
            {
                MediaFoundationInterop.SafeFinalReleaseComObject(bestType);
                bestType = null;
                throw;
            }
            finally
            {
                MediaFoundationInterop.SafeFinalReleaseComObject(collection);
            }

            if (bestType == null || bestSampleRate <= 0 || bestChannels <= 0)
            {
                MediaFoundationInterop.SafeFinalReleaseComObject(bestType);
                throw new AppException(AppErrorCode.MediaFoundationMp3Unavailable, "Failed to select a valid MP3 output media type.");
            }

            outSampleRate = bestSampleRate;
            outChannels = bestChannels;
            outBitrateKbps = (int)Math.Round((bestAvgBps * 8.0) / 1000.0);

            if (warningCallback != null)
            {
                if (outBitrateKbps != quality.BitrateKbps
                    || outSampleRate != quality.PreferredSampleRate
                    || outChannels != quality.Channels)
                {
                    warningCallback(string.Format(
                        CultureInfo.InvariantCulture,
                        "パソコンの MP3 機能に合わせて出力設定を自動調整しました（{0}kbps / {1}Hz / {2}ch）。",
                        outBitrateKbps,
                        outSampleRate,
                        outChannels));
                }
            }

            return bestType;
        }

        private static IMFSinkWriter CreateMp3SinkWriter(
            string outputFilePath,
            IMFMediaType outputType,
            int outSampleRate,
            int outChannels,
            out IMFMediaType inputType,
            out IMFAttributes writerAttrs,
            out uint streamIndex)
        {
            inputType = null;
            writerAttrs = null;
            IMFSinkWriter sinkWriter = null;
            streamIndex = 0;

            int hr = MediaFoundationInterop.MFCreateAttributes(out writerAttrs, 2u);
            ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "MFCreateAttributes failed");

            Guid containerKey = MediaFoundationInterop.MF_TRANSCODE_CONTAINERTYPE;
            Guid mp3Container = MediaFoundationInterop.MFTranscodeContainerType_MP3;
            hr = writerAttrs.SetGUID(ref containerKey, ref mp3Container);
            ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "SetGUID(MF_TRANSCODE_CONTAINERTYPE) failed");

            Guid throttlingKey = MediaFoundationInterop.MF_SINK_WRITER_DISABLE_THROTTLING;
            hr = writerAttrs.SetUINT32(ref throttlingKey, 1u);
            ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "SetUINT32(DISABLE_THROTTLING) failed");

            hr = MediaFoundationInterop.MFCreateSinkWriterFromURL(outputFilePath, IntPtr.Zero, writerAttrs, out sinkWriter);
            ThrowIfFailed(hr, AppErrorCode.OutputAccessDenied, "MFCreateSinkWriterFromURL failed");

            try
            {
                // MF_MT_USER_DATA を一切改変せずそのまま AddStream に渡す
                hr = sinkWriter.AddStream(outputType, out streamIndex);
                ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "IMFSinkWriter.AddStream failed");

                hr = MediaFoundationInterop.MFCreateMediaType(out inputType);
                ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "MFCreateMediaType(input) failed");

                Guid majorKey = MediaFoundationInterop.MF_MT_MAJOR_TYPE;
                Guid audioMajor = MediaFoundationInterop.MFMediaType_Audio;
                Guid subKey = MediaFoundationInterop.MF_MT_SUBTYPE;
                Guid pcmSub = MediaFoundationInterop.MFAudioFormat_PCM;
                Guid chKey = MediaFoundationInterop.MF_MT_AUDIO_NUM_CHANNELS;
                Guid srKey = MediaFoundationInterop.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                Guid bitsKey = MediaFoundationInterop.MF_MT_AUDIO_BITS_PER_SAMPLE;
                Guid alignKey = MediaFoundationInterop.MF_MT_AUDIO_BLOCK_ALIGNMENT;
                Guid avgKey = MediaFoundationInterop.MF_MT_AUDIO_AVG_BYTES_PER_SECOND;
                Guid indepKey = MediaFoundationInterop.MF_MT_ALL_SAMPLES_INDEPENDENT;

                uint blockAlign = (uint)(outChannels * 2);
                uint avgBytesPerSec = (uint)outSampleRate * blockAlign;

                ThrowIfFailed(inputType.SetGUID(ref majorKey, ref audioMajor), AppErrorCode.MediaFoundationMp3Unavailable, "Set major type failed");
                ThrowIfFailed(inputType.SetGUID(ref subKey, ref pcmSub), AppErrorCode.MediaFoundationMp3Unavailable, "Set PCM subtype failed");
                ThrowIfFailed(inputType.SetUINT32(ref chKey, (uint)outChannels), AppErrorCode.MediaFoundationMp3Unavailable, "Set channels failed");
                ThrowIfFailed(inputType.SetUINT32(ref srKey, (uint)outSampleRate), AppErrorCode.MediaFoundationMp3Unavailable, "Set sample rate failed");
                ThrowIfFailed(inputType.SetUINT32(ref bitsKey, 16u), AppErrorCode.MediaFoundationMp3Unavailable, "Set bits per sample failed");
                ThrowIfFailed(inputType.SetUINT32(ref alignKey, blockAlign), AppErrorCode.MediaFoundationMp3Unavailable, "Set block alignment failed");
                ThrowIfFailed(inputType.SetUINT32(ref avgKey, avgBytesPerSec), AppErrorCode.MediaFoundationMp3Unavailable, "Set avg bytes failed");
                ThrowIfFailed(inputType.SetUINT32(ref indepKey, 1u), AppErrorCode.MediaFoundationMp3Unavailable, "Set independent samples failed");

                hr = sinkWriter.SetInputMediaType(streamIndex, inputType, null);
                ThrowIfFailed(hr, AppErrorCode.MediaFoundationMp3Unavailable, "IMFSinkWriter.SetInputMediaType failed");

                return sinkWriter;
            }
            catch (Exception)
            {
                MediaFoundationInterop.SafeFinalReleaseComObject(sinkWriter);
                MediaFoundationInterop.SafeFinalReleaseComObject(inputType);
                inputType = null;
                MediaFoundationInterop.SafeFinalReleaseComObject(writerAttrs);
                writerAttrs = null;
                throw;
            }
        }

        private static void ConfigureSourceReaderNativePcmOrFloat(IMFSourceReader reader)
        {
            uint nativeSr = 0;
            uint nativeCh = 0;
            IMFMediaType nativeType = null;
            try
            {
                if (reader.GetNativeMediaType(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0u, out nativeType) >= 0
                    && nativeType != null)
                {
                    Guid srKey = MediaFoundationInterop.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                    Guid chKey = MediaFoundationInterop.MF_MT_AUDIO_NUM_CHANNELS;
                    uint srVal;
                    uint chVal;
                    if (nativeType.GetUINT32(ref srKey, out srVal) >= 0)
                    {
                        nativeSr = srVal;
                    }
                    if (nativeType.GetUINT32(ref chKey, out chVal) >= 0)
                    {
                        nativeCh = chVal;
                    }
                }
            }
            finally
            {
                MediaFoundationInterop.SafeFinalReleaseComObject(nativeType);
            }

            if (nativeSr > 0 && nativeCh > 0)
            {
                if (TrySetReaderMediaType(reader, MediaFoundationInterop.MFAudioFormat_PCM, 16u, nativeSr, nativeCh))
                {
                    return;
                }
                if (TrySetReaderMediaType(reader, MediaFoundationInterop.MFAudioFormat_Float, 32u, nativeSr, nativeCh))
                {
                    return;
                }
            }

            // フォールバック：サブタイプのみ要求し、確定フォーマットは GetCurrentMediaType から取得
            if (TrySetReaderMediaType(reader, MediaFoundationInterop.MFAudioFormat_PCM, 0u, 0u, 0u))
            {
                return;
            }
            if (TrySetReaderMediaType(reader, MediaFoundationInterop.MFAudioFormat_Float, 0u, 0u, 0u))
            {
                return;
            }

            throw new AppException(AppErrorCode.UnsupportedInputFormat, "Could not negotiate PCM or Float output from IMFSourceReader.");
        }

        private static bool TrySetReaderMediaType(
            IMFSourceReader reader,
            Guid subType,
            uint bitsPerSample,
            uint sampleRate,
            uint channels)
        {
            IMFMediaType req = null;
            try
            {
                if (MediaFoundationInterop.MFCreateMediaType(out req) < 0 || req == null)
                {
                    return false;
                }

                Guid majorKey = MediaFoundationInterop.MF_MT_MAJOR_TYPE;
                Guid audioMajor = MediaFoundationInterop.MFMediaType_Audio;
                Guid subKey = MediaFoundationInterop.MF_MT_SUBTYPE;
                Guid subCopy = subType;

                if (req.SetGUID(ref majorKey, ref audioMajor) < 0 || req.SetGUID(ref subKey, ref subCopy) < 0)
                {
                    return false;
                }

                if (bitsPerSample > 0)
                {
                    Guid bitsKey = MediaFoundationInterop.MF_MT_AUDIO_BITS_PER_SAMPLE;
                    if (req.SetUINT32(ref bitsKey, bitsPerSample) < 0)
                    {
                        return false;
                    }
                }
                if (sampleRate > 0)
                {
                    Guid srKey = MediaFoundationInterop.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                    if (req.SetUINT32(ref srKey, sampleRate) < 0)
                    {
                        return false;
                    }
                }
                if (channels > 0)
                {
                    Guid chKey = MediaFoundationInterop.MF_MT_AUDIO_NUM_CHANNELS;
                    if (req.SetUINT32(ref chKey, channels) < 0)
                    {
                        return false;
                    }
                }

                return reader.SetCurrentMediaType(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, IntPtr.Zero, req) >= 0;
            }
            finally
            {
                MediaFoundationInterop.SafeFinalReleaseComObject(req);
            }
        }

        private static PcmFormat ReadCurrentSourceFormat(IMFSourceReader reader)
        {
            IMFMediaType current = null;
            try
            {
                int hr = reader.GetCurrentMediaType(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, out current);
                ThrowIfFailed(hr, AppErrorCode.UnsupportedInputFormat, "GetCurrentMediaType failed");

                Guid subKey = MediaFoundationInterop.MF_MT_SUBTYPE;
                Guid srKey = MediaFoundationInterop.MF_MT_AUDIO_SAMPLES_PER_SECOND;
                Guid chKey = MediaFoundationInterop.MF_MT_AUDIO_NUM_CHANNELS;
                Guid bitsKey = MediaFoundationInterop.MF_MT_AUDIO_BITS_PER_SAMPLE;
                Guid maskKey = MediaFoundationInterop.MF_MT_AUDIO_CHANNEL_MASK;

                Guid subType;
                uint sr;
                uint ch;
                ThrowIfFailed(current.GetGUID(ref subKey, out subType), AppErrorCode.UnsupportedInputFormat, "GetGUID(SUBTYPE) failed");
                ThrowIfFailed(current.GetUINT32(ref srKey, out sr), AppErrorCode.UnsupportedInputFormat, "GetUINT32(SAMPLES_PER_SECOND) failed");
                ThrowIfFailed(current.GetUINT32(ref chKey, out ch), AppErrorCode.UnsupportedInputFormat, "GetUINT32(NUM_CHANNELS) failed");

                uint bits = 0;
                current.GetUINT32(ref bitsKey, out bits);

                uint mask = 0;
                current.GetUINT32(ref maskKey, out mask);

                PcmSampleEncoding encoding;
                int resolvedBits;
                if (subType == MediaFoundationInterop.MFAudioFormat_PCM)
                {
                    resolvedBits = (bits == 0) ? 16 : (int)bits;
                    encoding = MapPcmEncodingFromBits(resolvedBits);
                }
                else if (subType == MediaFoundationInterop.MFAudioFormat_Float)
                {
                    resolvedBits = (bits == 0) ? 32 : (int)bits;
                    if (resolvedBits != 32)
                    {
                        throw new AppException(AppErrorCode.UnsupportedInputFormat, "Unsupported Float bitsPerSample: " + resolvedBits.ToString(CultureInfo.InvariantCulture));
                    }
                    encoding = PcmSampleEncoding.Float32;
                }
                else
                {
                    throw new AppException(AppErrorCode.UnsupportedInputFormat, "Unsupported decoded audio subtype.");
                }

                return PcmConverter.CreateValidatedFormat(encoding, resolvedBits, (int)sr, (int)ch, mask);
            }
            catch (ArgumentException ex)
            {
                throw new AppException(AppErrorCode.UnsupportedInputFormat, "Invalid source audio format.", ex);
            }
            catch (NotSupportedException ex)
            {
                throw new AppException(AppErrorCode.UnsupportedInputFormat, "Unsupported source audio format.", ex);
            }
            finally
            {
                MediaFoundationInterop.SafeFinalReleaseComObject(current);
            }
        }

        private static PcmSampleEncoding MapPcmEncodingFromBits(int bitsPerSample)
        {
            if (bitsPerSample == 16)
            {
                return PcmSampleEncoding.Int16;
            }
            if (bitsPerSample == 24)
            {
                return PcmSampleEncoding.Int24;
            }
            if (bitsPerSample == 32)
            {
                return PcmSampleEncoding.Int32;
            }
            throw new AppException(AppErrorCode.UnsupportedInputFormat, "Unsupported PCM bitsPerSample: " + bitsPerSample.ToString(CultureInfo.InvariantCulture));
        }

        private static long TryGetDurationHns(IMFSourceReader reader)
        {
            IntPtr pvar = Marshal.AllocCoTaskMem(VariantSize64);
            try
            {
                // 64-bit PROPVARIANT (24 bytes) をゼロ初期化
                Marshal.WriteInt64(pvar, 0, 0L);
                Marshal.WriteInt64(pvar, 8, 0L);
                Marshal.WriteInt64(pvar, 16, 0L);

                Guid durationKey = MediaFoundationInterop.MF_PD_DURATION;
                int hr = reader.GetPresentationAttribute(MediaFoundationInterop.MF_SOURCE_READER_MEDIASOURCE, ref durationKey, pvar);
                if (hr < 0)
                {
                    return 0L;
                }

                ushort vt = (ushort)Marshal.ReadInt16(pvar, 0);
                if (vt == VT_UI8)
                {
                    return (long)Marshal.ReadInt64(pvar, 8);
                }
                if (vt == VT_I8)
                {
                    long val = Marshal.ReadInt64(pvar, 8);
                    return val > 0 ? val : 0L;
                }
                return 0L;
            }
            catch (Exception)
            {
                return 0L;
            }
            finally
            {
                try
                {
                    MediaFoundationInterop.PropVariantClear(pvar);
                }
                catch (Exception)
                {
                }
                Marshal.FreeCoTaskMem(pvar);
            }
        }

        private static byte[] ReadContiguousSampleBytes(IMFSample sample)
        {
            IMFMediaBuffer buffer = null;
            bool locked = false;
            try
            {
                int hr = sample.ConvertToContiguousBuffer(out buffer);
                ThrowIfFailed(hr, AppErrorCode.UnsupportedInputFormat, "ConvertToContiguousBuffer failed");

                IntPtr dataPtr;
                uint maxLen;
                uint curLen;
                hr = buffer.Lock(out dataPtr, out maxLen, out curLen);
                ThrowIfFailed(hr, AppErrorCode.UnsupportedInputFormat, "IMFMediaBuffer.Lock failed");
                locked = true;

                if (curLen == 0)
                {
                    return new byte[0];
                }

                byte[] bytes = new byte[curLen];
                Marshal.Copy(dataPtr, bytes, 0, (int)curLen);
                return bytes;
            }
            finally
            {
                if (locked && buffer != null)
                {
                    buffer.Unlock();
                }
                MediaFoundationInterop.SafeFinalReleaseComObject(buffer);
            }
        }

        private static void WritePcmBytesToSink(
            IMFSinkWriter sinkWriter,
            uint streamIndex,
            byte[] pcmBytes,
            int sampleRate,
            int channels,
            ref long totalOutputFrames)
        {
            if (pcmBytes == null || pcmBytes.Length == 0)
            {
                return;
            }

            int frameBytes = channels * 2;
            int chunkFrames = pcmBytes.Length / frameBytes;
            if (chunkFrames <= 0)
            {
                return;
            }

            int bytesToWrite = chunkFrames * frameBytes;
            IMFMediaBuffer buffer = null;
            IMFSample sample = null;
            bool locked = false;

            try
            {
                int hr = MediaFoundationInterop.MFCreateMemoryBuffer((uint)bytesToWrite, out buffer);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "MFCreateMemoryBuffer failed");

                IntPtr destPtr;
                uint maxLen;
                uint curLen;
                hr = buffer.Lock(out destPtr, out maxLen, out curLen);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFMediaBuffer.Lock(write) failed");
                locked = true;

                Marshal.Copy(pcmBytes, 0, destPtr, bytesToWrite);
                buffer.Unlock();
                locked = false;

                hr = buffer.SetCurrentLength((uint)bytesToWrite);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFMediaBuffer.SetCurrentLength failed");

                hr = MediaFoundationInterop.MFCreateSample(out sample);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "MFCreateSample failed");

                hr = sample.AddBuffer(buffer);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFSample.AddBuffer failed");

                // 累積フレーム数ベースの連続タイムスタンプ計算（丸めドリフト・逆行ゼロ）
                long sampleTime = (totalOutputFrames * HnsPerSecond) / sampleRate;
                long nextSampleTime = ((totalOutputFrames + chunkFrames) * HnsPerSecond) / sampleRate;
                long duration = nextSampleTime - sampleTime;

                hr = sample.SetSampleTime(sampleTime);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFSample.SetSampleTime failed");

                hr = sample.SetSampleDuration(duration);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFSample.SetSampleDuration failed");

                hr = sinkWriter.WriteSample(streamIndex, sample);
                ThrowIfFailed(hr, AppErrorCode.Unknown, "IMFSinkWriter.WriteSample failed");

                totalOutputFrames += chunkFrames;
            }
            finally
            {
                if (locked && buffer != null)
                {
                    buffer.Unlock();
                }
                MediaFoundationInterop.SafeFinalReleaseComObject(sample);
                MediaFoundationInterop.SafeFinalReleaseComObject(buffer);
            }
        }

        private static bool AreFormatsEqual(PcmFormat a, PcmFormat b)
        {
            if (a == null || b == null)
            {
                return false;
            }
            return a.SampleEncoding == b.SampleEncoding
                && a.SampleRate == b.SampleRate
                && a.Channels == b.Channels
                && a.ChannelMask == b.ChannelMask;
        }

        public static AppErrorCode MapCreateFileError(int hr)
        {
            if (hr == MediaFoundationInterop.ErrorFileNotFoundHResult
                || hr == MediaFoundationInterop.ErrorPathNotFoundHResult)
            {
                return AppErrorCode.InputFileNotFound;
            }
            if (hr == AtomicFileWriter.ErrorAccessDeniedHResult)
            {
                return AppErrorCode.DrmProtectedOrUnreadable;
            }
            return MapSourceReaderError(hr);
        }

        private static AppErrorCode MapSourceReaderError(int hr)
        {
            if (hr == MediaFoundationInterop.MF_E_UNSUPPORTED_BYTESTREAM_TYPE
                || hr == MediaFoundationInterop.MF_E_TOPO_CODEC_NOT_FOUND
                || hr == MediaFoundationInterop.MF_E_INVALIDMEDIATYPE)
            {
                return AppErrorCode.UnsupportedInputFormat;
            }
            return AppErrorCode.UnsupportedInputFormat;
        }

        private static void ThrowIfFailed(int hr, AppErrorCode code, string message)
        {
            if (hr < 0)
            {
                throw new AppException(code, message + " hr=0x" + hr.ToString("X8", CultureInfo.InvariantCulture));
            }
        }

        private sealed class MfPcmStreamWriter : IPcmStreamWriter
        {
            private readonly IMFSinkWriter _sinkWriter;
            private readonly uint _streamIndex;
            private readonly PcmConverter _converter;
            private readonly int _sampleRate;
            private readonly int _channels;
            private readonly CancellationToken _cancellationToken;

            private long _totalOutputFrames;
            private bool _completed;
            private bool _disposed;

            public MfPcmStreamWriter(
                IMFSinkWriter sinkWriter,
                uint streamIndex,
                PcmConverter converter,
                int sampleRate,
                int channels,
                CancellationToken cancellationToken)
            {
                _sinkWriter = sinkWriter;
                _streamIndex = streamIndex;
                _converter = converter;
                _sampleRate = sampleRate;
                _channels = channels;
                _cancellationToken = cancellationToken;
            }

            public long TotalOutputFrames
            {
                get { return _totalOutputFrames; }
            }

            public void WritePcm(byte[] buffer, int offset, int count)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException("MfPcmStreamWriter");
                }
                if (_completed)
                {
                    throw new InvalidOperationException("Stream already completed.");
                }
                _cancellationToken.ThrowIfCancellationRequested();

                byte[] converted = _converter.Convert(buffer, offset, count);
                WritePcmBytesToSink(_sinkWriter, _streamIndex, converted, _sampleRate, _channels, ref _totalOutputFrames);
            }

            public void Complete()
            {
                if (_disposed || _completed)
                {
                    return;
                }
                _completed = true;
                byte[] remaining = _converter.Flush();
                WritePcmBytesToSink(_sinkWriter, _streamIndex, remaining, _sampleRate, _channels, ref _totalOutputFrames);
            }

            public void Dispose()
            {
                _disposed = true;
            }
        }
    }
}
