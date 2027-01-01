using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using EasyCdMp3.Core;
using Microsoft.Win32.SafeHandles;

namespace EasyCdMp3.Windows
{
    public sealed class Win32CdDriveBackend : ICdDriveBackend
    {
        public const int InitialFullTocBufferBytes = 4 + 256 * 11; // 2,820 B
        public const int StandardTocBufferBytes = 804;
        public const int SectorSizeBytes = CdTocParser.SectorSizeBytes;
        public const int RawReadDiskOffsetSectorSize = 2048;

        private static readonly int[] ChunkSizes = new int[] { 26, 16, 8, 1 };
        private static readonly Regex DriveLetterPattern = new Regex(@"\A[A-Z]:\z", RegexOptions.Compiled);

        private readonly DiagnosticLogger _logger;
        private readonly object _chunkLock = new object();
        private readonly Dictionary<string, int> _learnedChunkByDrive = new Dictionary<string, int>(StringComparer.Ordinal);

        public Win32CdDriveBackend(DiagnosticLogger logger)
        {
            _logger = logger;
        }

        public static bool IsValidDriveLetter(string driveLetter)
        {
            if (string.IsNullOrEmpty(driveLetter))
            {
                return false;
            }
            return DriveLetterPattern.IsMatch(driveLetter);
        }

        public static string BuildDevicePath(string driveLetter)
        {
            if (!IsValidDriveLetter(driveLetter))
            {
                throw new AppException(AppErrorCode.CdDriveNotFound, "Invalid CD drive letter format.");
            }
            return @"\\.\" + driveLetter;
        }

        public static bool ShouldFallbackToStandardToc(int win32Error)
        {
            return win32Error == NativeMethods.ERROR_INVALID_FUNCTION
                || win32Error == NativeMethods.ERROR_NOT_SUPPORTED
                || win32Error == NativeMethods.ERROR_INVALID_PARAMETER;
        }

        public IList<CdDriveInfo> EnumerateDrives()
        {
            List<CdDriveInfo> drives = new List<CdDriveInfo>();
            uint mask;
            try
            {
                mask = NativeMethods.GetLogicalDrives();
            }
            catch (DllNotFoundException ex)
            {
                LogWarn("GetLogicalDrives unavailable: " + ex.GetType().Name);
                return drives;
            }

            for (int i = 0; i < 26; i++)
            {
                if ((mask & (1u << i)) == 0)
                {
                    continue;
                }

                char letter = (char)('A' + i);
                string rootPath = letter + @":\";
                uint driveType = NativeMethods.GetDriveTypeW(rootPath);
                if (driveType != NativeMethods.DRIVE_CDROM)
                {
                    continue;
                }

                string driveLetter = letter + ":";
                bool hasMedia = CheckMediaPresent(driveLetter);
                string volumeLabel = hasMedia ? TryGetVolumeLabel(rootPath) : string.Empty;

                CdDriveInfo info = new CdDriveInfo();
                info.DriveLetter = driveLetter;
                info.HasMedia = hasMedia;
                info.IsVirtual = false;
                info.VolumeLabel = volumeLabel;
                info.DisplayName = hasMedia
                    ? (string.IsNullOrEmpty(volumeLabel)
                        ? driveLetter + " ドライブ（ディスクあり）"
                        : driveLetter + " ドライブ - " + volumeLabel)
                    : driveLetter + " ドライブ（空）";
                drives.Add(info);
            }

            return drives;
        }

        public CdToc ReadToc(string driveLetter)
        {
            string devicePath = BuildDevicePath(driveLetter);
            using (SafeFileHandle handle = OpenDriveHandle(devicePath))
            {
                bool fallbackAllowed;
                int fullTocError;
                CdToc fullToc = TryReadFullToc(handle, out fallbackAllowed, out fullTocError);
                if (fullToc != null)
                {
                    return fullToc;
                }

                if (!fallbackAllowed)
                {
                    throw MapDriveWin32Error(fullTocError, "IOCTL_CDROM_READ_TOC_EX");
                }

                LogWarn("Falling back to IOCTL_CDROM_READ_TOC for drive " + driveLetter + " win32=" + fullTocError.ToString(CultureInfo.InvariantCulture));
                return ReadStandardToc(handle);
            }
        }

        public int ReadRawSectors(
            string driveLetter,
            int startLba,
            int sectorCount,
            byte[] destinationBuffer,
            int destinationOffset)
        {
            string devicePath = BuildDevicePath(driveLetter);
            if (destinationBuffer == null)
            {
                throw new ArgumentNullException("destinationBuffer");
            }
            if (startLba < 0 || sectorCount < 0)
            {
                throw new ArgumentOutOfRangeException("startLba");
            }

            int totalExpectedBytes = sectorCount * SectorSizeBytes;
            if (destinationOffset < 0 || destinationOffset + totalExpectedBytes > destinationBuffer.Length)
            {
                throw new ArgumentOutOfRangeException("destinationOffset");
            }
            if (sectorCount == 0)
            {
                return 0;
            }

            // 途中失敗時に呼び出し元バッファを汚染しないようステージングバッファへ受信
            byte[] stagingBuffer = new byte[totalExpectedBytes];
            int currentChunk = GetLearnedChunkSize(driveLetter);
            int sectorsDone = 0;
            SafeFileHandle handle = OpenDriveHandle(devicePath);

            try
            {
                while (sectorsDone < sectorCount)
                {
                    int remaining = sectorCount - sectorsDone;
                    int toRead = Math.Min(currentChunk, remaining);
                    byte[] tempChunkBuffer = new byte[toRead * SectorSizeBytes];

                    NativeMethods.RAW_READ_INFO rawInfo = new NativeMethods.RAW_READ_INFO();
                    rawInfo.DiskOffset = (long)(startLba + sectorsDone) * RawReadDiskOffsetSectorSize;
                    rawInfo.SectorCount = (uint)toRead;
                    rawInfo.TrackMode = NativeMethods.TRACK_MODE_CDDA;

                    uint bytesReturned;
                    bool ok = NativeMethods.DeviceIoControlRawRead(
                        handle,
                        NativeMethods.IOCTL_CDROM_RAW_READ,
                        ref rawInfo,
                        (uint)Marshal.SizeOf(typeof(NativeMethods.RAW_READ_INFO)),
                        tempChunkBuffer,
                        (uint)tempChunkBuffer.Length,
                        out bytesReturned,
                        IntPtr.Zero);

                    if (ok && bytesReturned == (uint)tempChunkBuffer.Length)
                    {
                        Buffer.BlockCopy(tempChunkBuffer, 0, stagingBuffer, sectorsDone * SectorSizeBytes, tempChunkBuffer.Length);
                        sectorsDone += toRead;
                        continue;
                    }

                    int win32Err = ok ? 0 : Marshal.GetLastWin32Error();
                    LogError(
                        AppErrorCode.CdReadError,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "RAW_READ failed lba={0} req={1} ret={2} ok={3}",
                            startLba + sectorsDone,
                            toRead,
                            bytesReturned,
                            ok),
                        win32Err);

                    if (currentChunk <= 1)
                    {
                        throw new AppException(
                            AppErrorCode.CdReadError,
                            "IOCTL_CDROM_RAW_READ failed at 1-sector chunk. win32=" + win32Err.ToString(CultureInfo.InvariantCulture));
                    }

                    // チャンクサイズ縮小を学習・維持し、ハンドルを再オープンして再試行
                    currentChunk = ShrinkChunkSize(currentChunk);
                    SetLearnedChunkSize(driveLetter, currentChunk);

                    handle.Dispose();
                    handle = null;
                    handle = OpenDriveHandle(devicePath);
                }
            }
            finally
            {
                if (handle != null)
                {
                    handle.Dispose();
                }
            }

            Buffer.BlockCopy(stagingBuffer, 0, destinationBuffer, destinationOffset, totalExpectedBytes);
            return totalExpectedBytes;
        }

        public void Eject(string driveLetter)
        {
            string devicePath = BuildDevicePath(driveLetter);
            using (SafeFileHandle handle = OpenDriveHandle(devicePath))
            {
                uint bytesReturned;
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    NativeMethods.IOCTL_STORAGE_EJECT_MEDIA,
                    IntPtr.Zero,
                    0,
                    IntPtr.Zero,
                    0,
                    out bytesReturned,
                    IntPtr.Zero);

                if (!ok)
                {
                    int win32Err = Marshal.GetLastWin32Error();
                    LogError(AppErrorCode.CdReadError, "IOCTL_STORAGE_EJECT_MEDIA failed", win32Err);
                    throw MapDriveWin32Error(win32Err, "IOCTL_STORAGE_EJECT_MEDIA");
                }
            }
        }

        private CdToc TryReadFullToc(SafeFileHandle handle, out bool fallbackAllowed, out int lastWin32Error)
        {
            fallbackAllowed = false;
            lastWin32Error = 0;

            NativeMethods.CDROM_READ_TOC_EX input = new NativeMethods.CDROM_READ_TOC_EX();
            input.FormatAndMsf = NativeMethods.CDROM_READ_TOC_EX_FORMAT_FULL_TOC_MSF;
            input.SessionTrack = 0;
            input.Reserved2 = 0;
            input.Reserved3 = 0;

            byte[] buffer = new byte[InitialFullTocBufferBytes];
            uint inSize = (uint)Marshal.SizeOf(typeof(NativeMethods.CDROM_READ_TOC_EX));
            uint bytesReturned;
            bool ok = NativeMethods.DeviceIoControlReadTocEx(
                handle,
                NativeMethods.IOCTL_CDROM_READ_TOC_EX,
                ref input,
                inSize,
                buffer,
                (uint)buffer.Length,
                out bytesReturned,
                IntPtr.Zero);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                lastWin32Error = err;
                LogError(AppErrorCode.CdTocInvalid, "IOCTL_CDROM_READ_TOC_EX failed", err);

                if (ShouldFallbackToStandardToc(err))
                {
                    fallbackAllowed = true;
                    return null;
                }

                // バッファ不足時にヘッダから必要サイズを読み取れた場合のみ 1 回再確保
                if ((err == NativeMethods.ERROR_MORE_DATA || err == NativeMethods.ERROR_INSUFFICIENT_BUFFER) && bytesReturned >= 2)
                {
                    int needed = ValidateAndComputeFullTocTotalBytes(buffer);
                    if (needed > buffer.Length)
                    {
                        byte[] retryBuf = new byte[needed];
                        ok = NativeMethods.DeviceIoControlReadTocEx(
                            handle,
                            NativeMethods.IOCTL_CDROM_READ_TOC_EX,
                            ref input,
                            inSize,
                            retryBuf,
                            (uint)retryBuf.Length,
                            out bytesReturned,
                            IntPtr.Zero);
                        if (!ok)
                        {
                            lastWin32Error = Marshal.GetLastWin32Error();
                            LogError(AppErrorCode.CdTocInvalid, "IOCTL_CDROM_READ_TOC_EX retry failed", lastWin32Error);
                            return null;
                        }
                        return CdTocParser.ParseFullToc(retryBuf, (int)bytesReturned);
                    }
                }

                return null;
            }

            if (bytesReturned < 4)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Full TOC response too short.");
            }

            int totalNeeded = ValidateAndComputeFullTocTotalBytes(buffer);
            if (buffer.Length < totalNeeded)
            {
                byte[] retryBuf = new byte[totalNeeded];
                ok = NativeMethods.DeviceIoControlReadTocEx(
                    handle,
                    NativeMethods.IOCTL_CDROM_READ_TOC_EX,
                    ref input,
                    inSize,
                    retryBuf,
                    (uint)retryBuf.Length,
                    out bytesReturned,
                    IntPtr.Zero);
                if (!ok)
                {
                    lastWin32Error = Marshal.GetLastWin32Error();
                    LogError(AppErrorCode.CdTocInvalid, "IOCTL_CDROM_READ_TOC_EX resize retry failed", lastWin32Error);
                    throw MapDriveWin32Error(lastWin32Error, "IOCTL_CDROM_READ_TOC_EX");
                }
                buffer = retryBuf;
            }

            return CdTocParser.ParseFullToc(buffer, (int)bytesReturned);
        }

        private static int ValidateAndComputeFullTocTotalBytes(byte[] buffer)
        {
            int beLength = (buffer[0] << 8) | buffer[1];
            if (beLength < 2 || 2 + beLength > CdTocParser.MaxFullTocBufferBytes)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Full TOC header length out of bounds.");
            }
            return 2 + beLength;
        }

        private CdToc ReadStandardToc(SafeFileHandle handle)
        {
            byte[] buffer = new byte[StandardTocBufferBytes];
            uint bytesReturned;
            bool ok = NativeMethods.DeviceIoControlOutBuffer(
                handle,
                NativeMethods.IOCTL_CDROM_READ_TOC,
                IntPtr.Zero,
                0,
                buffer,
                (uint)buffer.Length,
                out bytesReturned,
                IntPtr.Zero);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                LogError(AppErrorCode.CdTocInvalid, "IOCTL_CDROM_READ_TOC failed", err);
                throw MapDriveWin32Error(err, "IOCTL_CDROM_READ_TOC");
            }

            return CdTocParser.ParseStandardToc(buffer, (int)bytesReturned);
        }

        private bool CheckMediaPresent(string driveLetter)
        {
            try
            {
                string devicePath = BuildDevicePath(driveLetter);
                using (SafeFileHandle handle = NativeMethods.CreateFileW(
                    devicePath,
                    NativeMethods.GENERIC_READ,
                    NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeMethods.OPEN_EXISTING,
                    NativeMethods.FILE_ATTRIBUTE_NORMAL,
                    IntPtr.Zero))
                {
                    if (handle == null || handle.IsInvalid)
                    {
                        return false;
                    }

                    uint bytesReturned;
                    bool ok = NativeMethods.DeviceIoControl(
                        handle,
                        NativeMethods.IOCTL_STORAGE_CHECK_VERIFY,
                        IntPtr.Zero,
                        0,
                        IntPtr.Zero,
                        0,
                        out bytesReturned,
                        IntPtr.Zero);
                    return ok;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string TryGetVolumeLabel(string rootPath)
        {
            try
            {
                StringBuilder volumeName = new StringBuilder(261);
                StringBuilder fsName = new StringBuilder(261);
                uint serial;
                uint maxComp;
                uint flags;
                bool ok = NativeMethods.GetVolumeInformationW(
                    rootPath,
                    volumeName,
                    volumeName.Capacity,
                    out serial,
                    out maxComp,
                    out flags,
                    fsName,
                    fsName.Capacity);
                return ok ? volumeName.ToString() : string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private SafeFileHandle OpenDriveHandle(string devicePath)
        {
            SafeFileHandle handle;
            try
            {
                handle = NativeMethods.CreateFileW(
                    devicePath,
                    NativeMethods.GENERIC_READ,
                    NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeMethods.OPEN_EXISTING,
                    NativeMethods.FILE_ATTRIBUTE_NORMAL,
                    IntPtr.Zero);
            }
            catch (DllNotFoundException ex)
            {
                throw new AppException(AppErrorCode.CdDriveNotFound, "Win32 kernel32 unavailable.", ex);
            }

            if (handle == null || handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (handle != null)
                {
                    handle.Dispose();
                }
                LogError(AppErrorCode.CdDriveNotFound, "CreateFileW failed for optical drive", err);
                throw MapDriveWin32Error(err, "CreateFileW");
            }

            return handle;
        }

        private static AppException MapDriveWin32Error(int win32Error, string operation)
        {
            string detail = operation + " failed win32=" + win32Error.ToString(CultureInfo.InvariantCulture);
            if (win32Error == NativeMethods.ERROR_NOT_READY || win32Error == NativeMethods.ERROR_NO_MEDIA_IN_DRIVE)
            {
                return new AppException(AppErrorCode.CdNoMedia, detail);
            }
            if (win32Error == NativeMethods.ERROR_ACCESS_DENIED)
            {
                return new AppException(AppErrorCode.OutputAccessDenied, detail);
            }
            if (operation.IndexOf("TOC", StringComparison.Ordinal) >= 0)
            {
                return new AppException(AppErrorCode.CdTocInvalid, detail);
            }
            return new AppException(AppErrorCode.CdReadError, detail);
        }

        private int GetLearnedChunkSize(string driveLetter)
        {
            lock (_chunkLock)
            {
                int value;
                if (_learnedChunkByDrive.TryGetValue(driveLetter, out value))
                {
                    return value;
                }
                return ChunkSizes[0];
            }
        }

        private void SetLearnedChunkSize(string driveLetter, int chunkSize)
        {
            lock (_chunkLock)
            {
                _learnedChunkByDrive[driveLetter] = chunkSize;
            }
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

        private void LogWarn(string message)
        {
            if (_logger != null)
            {
                _logger.LogWarning("Win32CdDriveBackend", message);
            }
        }

        private void LogError(AppErrorCode code, string detail, int win32Error)
        {
            if (_logger != null)
            {
                _logger.LogError("Win32CdDriveBackend", code, detail, win32Error, null);
            }
        }
    }
}
