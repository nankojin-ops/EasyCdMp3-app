using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace EasyCdMp3.Core
{
    public sealed class AtomicFileWriter : IDisposable
    {
        // Windows ERROR_ALREADY_EXISTS (183) / ERROR_FILE_EXISTS (80)
        public const int ErrorAlreadyExistsHResult = unchecked((int)0x800700B7);
        public const int ErrorFileExistsHResult = unchecked((int)0x80070050);
        // Windows ERROR_DISK_FULL (112) / ERROR_HANDLE_DISK_FULL (39) / ERROR_ACCESS_DENIED (5)
        public const int ErrorDiskFullHResult = unchecked((int)0x80070070);
        public const int ErrorHandleDiskFullHResult = unchecked((int)0x80070027);
        public const int ErrorAccessDeniedHResult = unchecked((int)0x80070005);

        private static readonly Regex TempFilePattern = new Regex(
            @"\A\.ec\.[0-9a-f]{12}\.[tg]\.mp3\z",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IFileSystem _fileSystem;
        private readonly string _parentDirectory;
        private readonly string _sanitizedBaseName;
        private readonly DiagnosticLogger _logger;
        private readonly List<string> _trackedTempPaths;

        private string _currentTempPath;
        private bool _committed;
        private bool _disposed;

        public AtomicFileWriter(
            IFileSystem fileSystem,
            string parentDirectory,
            string sanitizedBaseName,
            DiagnosticLogger logger)
        {
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }
            if (string.IsNullOrWhiteSpace(parentDirectory))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Parent directory is empty.");
            }
            if (string.IsNullOrWhiteSpace(sanitizedBaseName))
            {
                throw new AppException(AppErrorCode.OutputPathInvalid, "Base name is empty.");
            }

            OutputPathResolver.ValidatePathLengthBudget(parentDirectory, sanitizedBaseName.Length);

            _fileSystem = fileSystem;
            _parentDirectory = parentDirectory;
            _sanitizedBaseName = sanitizedBaseName;
            _logger = logger;
            _trackedTempPaths = new List<string>();
        }

        public string CurrentTempPath
        {
            get { return _currentTempPath; }
        }

        public string CommittedPath { get; private set; }

        public bool IsCommitted
        {
            get { return _committed; }
        }

        public static string CreateTempFileName(char stageSuffix)
        {
            if (stageSuffix != 't' && stageSuffix != 'g')
            {
                throw new ArgumentOutOfRangeException("stageSuffix");
            }

            byte[] randomBytes = new byte[6];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(randomBytes);
            }

            string hex12 = SystemFileSystem.ToLowerHex(randomBytes);
            return ".ec." + hex12 + "." + stageSuffix + ".mp3";
        }

        public static bool IsTempFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return false;
            }
            return TempFilePattern.IsMatch(fileName);
        }

        public static bool IsCollisionHResult(int hresult)
        {
            return hresult == ErrorAlreadyExistsHResult || hresult == ErrorFileExistsHResult;
        }

        public static AppErrorCode ClassifyIoErrorCode(int hresult, AppErrorCode fallback)
        {
            if (hresult == ErrorDiskFullHResult || hresult == ErrorHandleDiskFullHResult)
            {
                return AppErrorCode.DiskFull;
            }
            if (hresult == ErrorAccessDeniedHResult)
            {
                return AppErrorCode.OutputAccessDenied;
            }
            return fallback;
        }

        public string AllocateTempPath(char stageSuffix)
        {
            ThrowIfDisposed();

            for (int attempt = 0; attempt < 32; attempt++)
            {
                string fileName = CreateTempFileName(stageSuffix);
                string candidate = Path.Combine(_parentDirectory, fileName);
                PathSanitizer.EnsureInsideBaseDirectory(_parentDirectory, candidate);

                if (!_fileSystem.FileExists(candidate) && !_trackedTempPaths.Contains(candidate))
                {
                    _trackedTempPaths.Add(candidate);
                    return candidate;
                }
            }

            throw new AppException(AppErrorCode.OutputFileCollision, "Failed to allocate unique temporary filename.");
        }

        public string CreateEncodeTempPath()
        {
            string tempPath = AllocateTempPath('t');
            _currentTempPath = tempPath;
            return tempPath;
        }

        public string CreateTagTempPath()
        {
            return AllocateTempPath('g');
        }

        public void SwitchActiveTempPath(string newTempPath, bool deletePrevious)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(newTempPath))
            {
                throw new ArgumentNullException("newTempPath");
            }

            PathSanitizer.EnsureInsideBaseDirectory(_parentDirectory, newTempPath);
            string previous = _currentTempPath;
            if (!_trackedTempPaths.Contains(newTempPath))
            {
                _trackedTempPaths.Add(newTempPath);
            }

            _currentTempPath = newTempPath;

            if (deletePrevious && !string.IsNullOrEmpty(previous)
                && !string.Equals(previous, newTempPath, StringComparison.OrdinalIgnoreCase))
            {
                if (SafeDeleteTempFile(previous))
                {
                    _trackedTempPaths.Remove(previous);
                }
            }
        }

        public string Commit(string initialCandidatePath)
        {
            ThrowIfDisposed();
            if (_committed)
            {
                throw new InvalidOperationException("Already committed.");
            }
            if (string.IsNullOrEmpty(_currentTempPath))
            {
                throw new InvalidOperationException("No active temporary file path.");
            }

            PathSanitizer.EnsureInsideBaseDirectory(_parentDirectory, _currentTempPath);

            int startIndex = 0;
            if (!string.IsNullOrWhiteSpace(initialCandidatePath))
            {
                PathSanitizer.EnsureInsideBaseDirectory(_parentDirectory, initialCandidatePath);
                try
                {
                    _fileSystem.MoveFileExclusive(_currentTempPath, initialCandidatePath);
                    MarkCommitted(initialCandidatePath);
                    return initialCandidatePath;
                }
                catch (IOException ex)
                {
                    if (!IsCollisionHResult(ex.HResult))
                    {
                        throw;
                    }
                    startIndex = 1;
                }
            }

            for (int index = startIndex; index <= OutputPathResolver.MaxDuplicateIndex; index++)
            {
                string candidate = OutputPathResolver.BuildCandidatePath(_parentDirectory, _sanitizedBaseName, index);
                if (!string.IsNullOrWhiteSpace(initialCandidatePath)
                    && string.Equals(candidate, initialCandidatePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    _fileSystem.MoveFileExclusive(_currentTempPath, candidate);
                    MarkCommitted(candidate);
                    return candidate;
                }
                catch (IOException ex)
                {
                    // リトライ対象は ERROR_ALREADY_EXISTS / ERROR_FILE_EXISTS のみ
                    if (!IsCollisionHResult(ex.HResult))
                    {
                        throw;
                    }
                }
            }

            throw new AppException(
                AppErrorCode.OutputFileCollision,
                "Exhausted duplicate suffix retries during atomic commit.");
        }

        private void MarkCommitted(string committedPath)
        {
            _committed = true;
            CommittedPath = committedPath;
            string active = _currentTempPath;

            for (int i = 0; i < _trackedTempPaths.Count; i++)
            {
                string path = _trackedTempPaths[i];
                if (!string.Equals(path, active, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(path, committedPath, StringComparison.OrdinalIgnoreCase))
                {
                    SafeDeleteTempFile(path);
                }
            }

            _trackedTempPaths.Clear();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            for (int i = 0; i < _trackedTempPaths.Count; i++)
            {
                string path = _trackedTempPaths[i];
                if (!_committed || !string.Equals(path, CommittedPath, StringComparison.OrdinalIgnoreCase))
                {
                    SafeDeleteTempFile(path);
                }
            }

            _trackedTempPaths.Clear();
        }

        private bool SafeDeleteTempFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && _fileSystem.FileExists(path))
                {
                    _fileSystem.DeleteFile(path);
                }
                return true;
            }
            catch (Exception ex)
            {
                if (_logger != null)
                {
                    _logger.LogWarning("AtomicFileWriter", "Failed to delete temp file: " + ex.GetType().Name);
                }
                return false;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("AtomicFileWriter");
            }
        }
    }
}
