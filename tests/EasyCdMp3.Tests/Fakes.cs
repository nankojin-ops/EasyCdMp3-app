using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using EasyCdMp3.Core;

namespace EasyCdMp3.Tests
{
    public sealed class FakeClock : IClock
    {
        public DateTime Now { get; set; }
        public long MonotonicMs { get; set; }
        public List<int> RecordedSleeps { get; private set; }
        public Action<int, CancellationToken> OnSleep { get; set; }

        public FakeClock()
        {
            Now = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MonotonicMs = 0;
            RecordedSleeps = new List<int>();
        }

        public DateTime UtcNow
        {
            get { return Now; }
        }

        public long GetMonotonicMilliseconds()
        {
            return MonotonicMs;
        }

        public void Sleep(int milliseconds, CancellationToken cancellationToken)
        {
            RecordedSleeps.Add(milliseconds);
            MonotonicMs += Math.Max(0, milliseconds);
            if (OnSleep != null)
            {
                OnSleep(milliseconds, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    public sealed class FakeIoExceptionWithHResult : IOException
    {
        public FakeIoExceptionWithHResult(string message, int hresult)
            : base(message)
        {
            HResult = hresult;
        }
    }

    public sealed class FakeFileSystem : IFileSystem
    {
        private readonly SystemFileSystem _inner = new SystemFileSystem();

        public HashSet<string> VirtualExistingFiles { get; private set; }
        public HashSet<string> NonWritableDirectories { get; private set; }
        public HashSet<string> MissingDirectories { get; private set; }
        public HashSet<string> ExistingVirtualDirectories { get; private set; }
        public HashSet<string> ReparsePointPaths { get; private set; }
        public Dictionary<string, long> FreeSpaceByDir { get; private set; }
        public Func<string, string, bool> OnMoveFileExclusive { get; set; }
        public Func<string, bool> OnIsDirectoryWritable { get; set; }
        public Func<string, long> OnGetAvailableFreeSpace { get; set; }
        public Action<string> OnDeleteFile { get; set; }
        public List<string> DeletedFiles { get; private set; }
        public int MoveAttempts { get; set; }

        public FakeFileSystem()
        {
            VirtualExistingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            NonWritableDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            MissingDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ExistingVirtualDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ReparsePointPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            FreeSpaceByDir = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            DeletedFiles = new List<string>();
        }

        public bool FileExists(string path)
        {
            if (VirtualExistingFiles.Contains(path))
            {
                return true;
            }
            return _inner.FileExists(path);
        }

        public bool DirectoryExists(string path)
        {
            if (MissingDirectories.Contains(path))
            {
                return false;
            }
            if (ExistingVirtualDirectories.Contains(path))
            {
                return true;
            }
            return _inner.DirectoryExists(path);
        }

        public void CreateDirectory(string path)
        {
            _inner.CreateDirectory(path);
        }

        public Stream OpenRead(string path)
        {
            return _inner.OpenRead(path);
        }

        public Stream CreateNewFile(string path)
        {
            return _inner.CreateNewFile(path);
        }

        public Stream OpenWriteTruncate(string path)
        {
            return _inner.OpenWriteTruncate(path);
        }

        public void MoveFileExclusive(string sourcePath, string destinationPath)
        {
            MoveAttempts++;
            if (OnMoveFileExclusive != null && OnMoveFileExclusive(sourcePath, destinationPath))
            {
                return;
            }
            _inner.MoveFileExclusive(sourcePath, destinationPath);
        }

        public void ReplaceFileAtomic(string tempPath, string destinationPath)
        {
            _inner.ReplaceFileAtomic(tempPath, destinationPath);
        }

        public void DeleteFile(string path)
        {
            if (OnDeleteFile != null)
            {
                OnDeleteFile(path);
            }
            DeletedFiles.Add(path);
            VirtualExistingFiles.Remove(path);
            _inner.DeleteFile(path);
        }

        public long GetFileSize(string path)
        {
            return _inner.GetFileSize(path);
        }

        public long GetAvailableFreeSpace(string directoryPath)
        {
            if (OnGetAvailableFreeSpace != null)
            {
                return OnGetAvailableFreeSpace(directoryPath);
            }
            long value;
            if (FreeSpaceByDir.TryGetValue(directoryPath, out value))
            {
                return value;
            }
            return _inner.GetAvailableFreeSpace(directoryPath);
        }

        public FileAttributes GetAttributes(string path)
        {
            if (ReparsePointPaths.Contains(path))
            {
                return FileAttributes.Directory | FileAttributes.ReparsePoint;
            }
            return _inner.GetAttributes(path);
        }

        public string[] GetFiles(string directoryPath)
        {
            return _inner.GetFiles(directoryPath);
        }

        public string[] GetDirectories(string directoryPath)
        {
            return _inner.GetDirectories(directoryPath);
        }

        public byte[] ReadAllBytes(string path)
        {
            return _inner.ReadAllBytes(path);
        }

        public void WriteAllBytes(string path, byte[] bytes)
        {
            _inner.WriteAllBytes(path, bytes);
        }

        public bool IsDirectoryWritable(string directoryPath)
        {
            if (OnIsDirectoryWritable != null)
            {
                return OnIsDirectoryWritable(directoryPath);
            }
            if (NonWritableDirectories.Contains(directoryPath))
            {
                return false;
            }
            if (ExistingVirtualDirectories.Contains(directoryPath))
            {
                return true;
            }
            return _inner.IsDirectoryWritable(directoryPath);
        }
    }

    public sealed class FakeHttpTransport : IHttpTransport
    {
        public List<string> RequestedUrls { get; private set; }
        public List<UrlRequestContext> RequestedContexts { get; private set; }
        public List<string> RequestedUserAgents { get; private set; }
        public Func<string, UrlRequestContext, CancellationToken, HttpBinaryResponse> Handler { get; set; }

        public FakeHttpTransport()
        {
            RequestedUrls = new List<string>();
            RequestedContexts = new List<UrlRequestContext>();
            RequestedUserAgents = new List<string>();
        }

        public HttpBinaryResponse GetBinary(
            string url,
            UrlRequestContext context,
            IList<string> acceptContentTypes,
            long maxBytes,
            int timeoutMs,
            string userAgent,
            CancellationToken cancellationToken)
        {
            RequestedUrls.Add(url);
            RequestedContexts.Add(context);
            RequestedUserAgents.Add(userAgent);
            if (Handler != null)
            {
                return Handler(url, context, cancellationToken);
            }
            return new HttpBinaryResponse();
        }
    }

    public sealed class FakeCdDriveBackend : ICdDriveBackend
    {
        private readonly ICdDriveBackend _inner;
        public List<int> RequestedSectorCounts { get; private set; }
        public List<int> RequestedStartLbas { get; private set; }
        public Func<int, int, int> ReadInterceptor { get; set; }

        public FakeCdDriveBackend(ICdDriveBackend inner)
        {
            _inner = inner;
            RequestedSectorCounts = new List<int>();
            RequestedStartLbas = new List<int>();
        }

        public IList<CdDriveInfo> EnumerateDrives()
        {
            return _inner.EnumerateDrives();
        }

        public CdToc ReadToc(string driveLetter)
        {
            return _inner.ReadToc(driveLetter);
        }

        public int ReadRawSectors(string driveLetter, int startLba, int sectorCount, byte[] destinationBuffer, int destinationOffset)
        {
            RequestedStartLbas.Add(startLba);
            RequestedSectorCounts.Add(sectorCount);
            if (ReadInterceptor != null)
            {
                int overrideResult = ReadInterceptor(startLba, sectorCount);
                if (overrideResult >= 0)
                {
                    return overrideResult;
                }
            }
            return _inner.ReadRawSectors(driveLetter, startLba, sectorCount, destinationBuffer, destinationOffset);
        }

        public void Eject(string driveLetter)
        {
            _inner.Eject(driveLetter);
        }
    }

    public sealed class FakeAudioTranscoder : IAudioTranscoder
    {
        public MfDiagnosticResult DiagnosticResult { get; set; }
        public Func<string, AudioQuality, string, Action<int>, Action<string>, CancellationToken, bool> OnTranscode { get; set; }
        public Action<string> EncodeWarningToEmit { get; set; }
        public string EncodeWarningMessage { get; set; }
        public long LastPcmBytesWritten { get; set; }
        public int EncodeCalls { get; set; }
        public int TranscodeCalls { get; set; }
        public Action<int> OnAfterPcmWrite { get; set; }

        public FakeAudioTranscoder()
        {
            DiagnosticResult = new MfDiagnosticResult();
            DiagnosticResult.IsAvailable = true;
            DiagnosticResult.Mp3EncoderCount = 1;
            DiagnosticResult.SupportedSampleRates.Add(44100);
        }

        public MfDiagnosticResult Diagnose()
        {
            return DiagnosticResult;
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
            EncodeCalls++;
            if (!string.IsNullOrEmpty(EncodeWarningMessage) && warningCallback != null)
            {
                warningCallback(EncodeWarningMessage);
            }

            using (MemoryStream ms = new MemoryStream())
            {
                FakePcmWriter writer = new FakePcmWriter(ms, OnAfterPcmWrite, cancellationToken);
                writeLoop(writer);
                writer.Complete();
                LastPcmBytesWritten = ms.Length;
                // 有効ダミー MP3 フレームヘッダ (FF FB 90 00) + PCM 長情報
                byte[] output = new byte[Math.Max(16, (int)Math.Min(4096, ms.Length / 100 + 16))];
                output[0] = 0xFF;
                output[1] = 0xFB;
                output[2] = 0x90;
                output[3] = 0x00;
                File.WriteAllBytes(tempOutputMp3Path, output);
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
            TranscodeCalls++;
            if (OnTranscode != null)
            {
                bool handled = OnTranscode(sourceFilePath, quality, tempOutputMp3Path, progressPercentCallback, warningCallback, cancellationToken);
                if (handled)
                {
                    return;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (progressPercentCallback != null)
            {
                progressPercentCallback(50);
            }

            byte[] src = File.ReadAllBytes(sourceFilePath);
            if (src.Length == 0)
            {
                throw new AppException(AppErrorCode.UnsupportedInputFormat, "Zero-byte source file.");
            }

            byte[] dummyMp3 = new byte[32];
            dummyMp3[0] = 0xFF;
            dummyMp3[1] = 0xFB;
            dummyMp3[2] = 0x90;
            dummyMp3[3] = 0x00;
            File.WriteAllBytes(tempOutputMp3Path, dummyMp3);

            if (progressPercentCallback != null)
            {
                progressPercentCallback(100);
            }
        }

        private sealed class FakePcmWriter : IPcmStreamWriter
        {
            private readonly MemoryStream _stream;
            private readonly Action<int> _onAfterWrite;
            private readonly CancellationToken _ct;
            private int _writeCount;

            public FakePcmWriter(MemoryStream stream, Action<int> onAfterWrite, CancellationToken ct)
            {
                _stream = stream;
                _onAfterWrite = onAfterWrite;
                _ct = ct;
            }

            public void WritePcm(byte[] buffer, int offset, int count)
            {
                _ct.ThrowIfCancellationRequested();
                _stream.Write(buffer, offset, count);
                _writeCount++;
                if (_onAfterWrite != null)
                {
                    _onAfterWrite(_writeCount);
                }
            }

            public void Complete()
            {
            }

            public void Dispose()
            {
            }
        }
    }

    public sealed class RecordingProgressSink : IProgressSink
    {
        public List<JobProgressEvent> Events { get; private set; }

        public RecordingProgressSink()
        {
            Events = new List<JobProgressEvent>();
        }

        public void Report(JobProgressEvent progressEvent)
        {
            if (progressEvent != null)
            {
                Events.Add(progressEvent);
            }
        }
    }
}
