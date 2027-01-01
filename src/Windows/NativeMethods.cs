using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EasyCdMp3.Windows
{
    public static class NativeMethods
    {
        public const uint GENERIC_READ = 0x80000000u;
        public const uint FILE_SHARE_READ = 0x00000001u;
        public const uint FILE_SHARE_WRITE = 0x00000002u;
        public const uint OPEN_EXISTING = 3u;
        public const uint FILE_ATTRIBUTE_NORMAL = 0x00000080u;
        public const uint DRIVE_CDROM = 5u;

        // CTL_CODE(DeviceType, Function, Method, Access)
        public const uint IOCTL_CDROM_READ_TOC_EX = 0x00024054u;
        public const uint IOCTL_CDROM_READ_TOC = 0x00024000u;
        public const uint IOCTL_CDROM_RAW_READ = 0x0002403Eu;
        public const uint IOCTL_STORAGE_CHECK_VERIFY = 0x002D4800u;
        public const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808u;

        // TRACK_MODE_TYPE.CDDA
        public const int TRACK_MODE_CDDA = 2;

        // CDROM_READ_TOC_EX Format=0x02 (FULL_TOC), Msf=1 (bit7) => 0x82
        public const byte CDROM_READ_TOC_EX_FORMAT_FULL_TOC_MSF = 0x82;

        public const int ERROR_INVALID_FUNCTION = 1;
        public const int ERROR_ACCESS_DENIED = 5;
        public const int ERROR_NOT_READY = 21;
        public const int ERROR_NOT_SUPPORTED = 50;
        public const int ERROR_INVALID_PARAMETER = 87;
        public const int ERROR_INSUFFICIENT_BUFFER = 122;
        public const int ERROR_MORE_DATA = 234;
        public const int ERROR_MEDIA_CHANGED = 1110;
        public const int ERROR_NO_MEDIA_IN_DRIVE = 1112;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct CDROM_READ_TOC_EX
        {
            public byte FormatAndMsf;
            public byte SessionTrack;
            public byte Reserved2;
            public byte Reserved3;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAW_READ_INFO
        {
            public long DiskOffset;
            public uint SectorCount;
            public int TrackMode;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControlReadTocEx(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            ref CDROM_READ_TOC_EX lpInBuffer,
            uint nInBufferSize,
            [Out] byte[] lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControlOutBuffer(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            [Out] byte[] lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControlRawRead(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            ref RAW_READ_INFO lpInBuffer,
            uint nInBufferSize,
            [Out] byte[] lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", EntryPoint = "GetLogicalDrives", SetLastError = true)]
        public static extern uint GetLogicalDrives();

        [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)]
        public static extern uint GetDriveTypeW(string lpRootPathName);

        [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetVolumeInformationW(
            string lpRootPathName,
            StringBuilder lpVolumeNameBuffer,
            int nVolumeNameSize,
            out uint lpVolumeSerialNumber,
            out uint lpMaximumComponentLength,
            out uint lpFileSystemFlags,
            StringBuilder lpFileSystemNameBuffer,
            int nFileSystemNameSize);
    }
}
