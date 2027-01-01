using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace EasyCdMp3.Core
{
    public interface ICdDriveBackend
    {
        IList<CdDriveInfo> EnumerateDrives();
        CdToc ReadToc(string driveLetter);
        int ReadRawSectors(string driveLetter, int startLba, int sectorCount, byte[] destinationBuffer, int destinationOffset);
        void Eject(string driveLetter);
    }

    public interface IPcmStreamWriter : IDisposable
    {
        void WritePcm(byte[] buffer, int offset, int count);
        void Complete();
    }

    public interface IAudioTranscoder
    {
        MfDiagnosticResult Diagnose();
        void EncodePcmToMp3(
            int inputSampleRate,
            int inputChannels,
            int inputBitsPerSample,
            AudioQuality quality,
            string tempOutputMp3Path,
            Action<IPcmStreamWriter> writeLoop,
            Action<string> warningCallback,
            CancellationToken cancellationToken);
        void TranscodeFileToMp3(
            string sourceFilePath,
            AudioQuality quality,
            string tempOutputMp3Path,
            Action<int> progressPercentCallback,
            Action<string> warningCallback,
            CancellationToken cancellationToken);
    }

    public interface IMetadataLookupClient
    {
        AlbumLookupResult LookupByDiscId(string discId, bool fetchCoverArt, CancellationToken cancellationToken);
        AlbumLookupResult SearchByKeyword(string query, bool fetchCoverArt, CancellationToken cancellationToken);
        Result<byte[]> FetchCoverImage(string url, UrlRequestContext context, out string mimeType, CancellationToken cancellationToken);
    }

    public interface IHttpTransport
    {
        HttpBinaryResponse GetBinary(
            string url,
            UrlRequestContext context,
            IList<string> acceptContentTypes,
            long maxBytes,
            int timeoutMs,
            string userAgent,
            CancellationToken cancellationToken);
    }

    public interface ISettingsStore
    {
        SettingsLoadResult Load();
        void Save(AppSettings settings);
    }

    public interface IProgressSink
    {
        void Report(JobProgressEvent progressEvent);
    }

    public interface IClock
    {
        DateTime UtcNow { get; }
        long GetMonotonicMilliseconds();
        void Sleep(int milliseconds, CancellationToken cancellationToken);
    }

    public interface IFileSystem
    {
        bool FileExists(string path);
        bool DirectoryExists(string path);
        void CreateDirectory(string path);
        Stream OpenRead(string path);
        Stream CreateNewFile(string path);
        Stream OpenWriteTruncate(string path);
        void MoveFileExclusive(string sourcePath, string destinationPath);
        void ReplaceFileAtomic(string tempPath, string destinationPath);
        void DeleteFile(string path);
        long GetFileSize(string path);
        long GetAvailableFreeSpace(string directoryPath);
        FileAttributes GetAttributes(string path);
        string[] GetFiles(string directoryPath);
        string[] GetDirectories(string directoryPath);
        byte[] ReadAllBytes(string path);
        void WriteAllBytes(string path, byte[] bytes);
        bool IsDirectoryWritable(string directoryPath);
    }

    public sealed class SystemClock : IClock
    {
        private static readonly Stopwatch MonotonicTimer = Stopwatch.StartNew();

        public DateTime UtcNow
        {
            get { return DateTime.UtcNow; }
        }

        public long GetMonotonicMilliseconds()
        {
            return MonotonicTimer.ElapsedMilliseconds;
        }

        public void Sleep(int milliseconds, CancellationToken cancellationToken)
        {
            if (milliseconds <= 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            if (cancellationToken.CanBeCanceled)
            {
                bool signalled = cancellationToken.WaitHandle.WaitOne(milliseconds);
                if (signalled)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            else
            {
                Thread.Sleep(milliseconds);
            }
        }
    }

    public sealed class SystemFileSystem : IFileSystem
    {
        public bool FileExists(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            return File.Exists(path);
        }

        public bool DirectoryExists(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            return Directory.Exists(path);
        }

        public void CreateDirectory(string path)
        {
            Directory.CreateDirectory(path);
        }

        public Stream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        public Stream CreateNewFile(string path)
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }

        public Stream OpenWriteTruncate(string path)
        {
            return new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        }

        public void MoveFileExclusive(string sourcePath, string destinationPath)
        {
            // 2 引数版 File.Move は既存ファイルへの上書きを許可しない排他移動
            File.Move(sourcePath, destinationPath);
        }

        public void ReplaceFileAtomic(string tempPath, string destinationPath)
        {
            if (File.Exists(destinationPath))
            {
                try
                {
                    File.Replace(tempPath, destinationPath, null, true);
                    return;
                }
                catch (PlatformNotSupportedException)
                {
                }

                // File.Replace 非対応プラットフォームのみフォールバック
                File.Delete(destinationPath);
                File.Move(tempPath, destinationPath);
            }
            else
            {
                File.Move(tempPath, destinationPath);
            }
        }

        public void DeleteFile(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }

        public long GetFileSize(string path)
        {
            FileInfo info = new FileInfo(path);
            return info.Length;
        }

        public long GetAvailableFreeSpace(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return -1L;
            }

            try
            {
                string fullPath = Path.GetFullPath(directoryPath);
                DriveInfo[] drives = DriveInfo.GetDrives();
                DriveInfo bestMatch = null;
                int bestLength = -1;

                for (int i = 0; i < drives.Length; i++)
                {
                    DriveInfo drive = drives[i];
                    string name = drive.Name;
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    if (fullPath.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    {
                        if (name.Length > bestLength)
                        {
                            bestMatch = drive;
                            bestLength = name.Length;
                        }
                    }
                }

                if (bestMatch == null)
                {
                    string root = Path.GetPathRoot(fullPath);
                    if (string.IsNullOrEmpty(root))
                    {
                        return -1L;
                    }
                    bestMatch = new DriveInfo(root);
                }

                if (!bestMatch.IsReady)
                {
                    return -1L;
                }

                return bestMatch.AvailableFreeSpace;
            }
            catch (Exception)
            {
                return -1L;
            }
        }

        public FileAttributes GetAttributes(string path)
        {
            return File.GetAttributes(path);
        }

        public string[] GetFiles(string directoryPath)
        {
            return Directory.GetFiles(directoryPath);
        }

        public string[] GetDirectories(string directoryPath)
        {
            return Directory.GetDirectories(directoryPath);
        }

        public byte[] ReadAllBytes(string path)
        {
            return File.ReadAllBytes(path);
        }

        public void WriteAllBytes(string path, byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
        }

        public bool IsDirectoryWritable(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return false;
            }

            string probePath = null;
            try
            {
                string fullPath = Path.GetFullPath(directoryPath);
                if (!Directory.Exists(fullPath))
                {
                    return false;
                }

                byte[] randomBytes = new byte[6];
                using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(randomBytes);
                }

                string hex = ToLowerHex(randomBytes);
                probePath = Path.Combine(fullPath, ".ec." + hex + ".w.tmp");
                using (FileStream fs = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.WriteByte(0);
                    fs.Flush();
                }

                File.Delete(probePath);
                probePath = null;
                return true;
            }
            catch (Exception)
            {
                if (!string.IsNullOrEmpty(probePath))
                {
                    try
                    {
                        if (File.Exists(probePath))
                        {
                            File.Delete(probePath);
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                return false;
            }
        }

        internal static string ToLowerHex(byte[] bytes)
        {
            const string hexChars = "0123456789abcdef";
            char[] result = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                int b = bytes[i];
                result[i * 2] = hexChars[(b >> 4) & 0x0F];
                result[i * 2 + 1] = hexChars[b & 0x0F];
            }
            return new string(result);
        }
    }
}
