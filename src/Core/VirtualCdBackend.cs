using System;
using System.Collections.Generic;

namespace EasyCdMp3.Core
{
    public sealed class VirtualCdBackend : ICdDriveBackend
    {
        public const string VirtualDriveLetter = "VIRTUAL:";
        public const int SampleRate = 44100;
        public const int Channels = 2;
        public const int BitsPerSample = 16;
        public const int BytesPerSample = 2;
        public const int FrameBytes = Channels * BytesPerSample; // 4
        public const int SectorSize = CdTocParser.SectorSizeBytes; // 2352
        public const int FramesPerSector = SectorSize / FrameBytes; // 588
        public const int TrackDurationSeconds = 5;
        public const int SectorsPerTrack = TrackDurationSeconds * CdTocParser.SectorsPerSecond; // 375
        public const int TotalTrackCount = 3;
        public const int TotalSectors = TotalTrackCount * SectorsPerTrack; // 1125

        private static readonly double[] TrackFrequenciesHz = new double[] { 440.0, 523.0, 659.0 };
        private static readonly string[] TrackTitles = new string[]
        {
            "テスト音 1（ラ 440Hz）",
            "テスト音 2（ド 523Hz）",
            "テスト音 3（ミ 659Hz）"
        };

        private const double Amplitude = 0.35 * 32767.0;

        public IList<CdDriveInfo> EnumerateDrives()
        {
            CdDriveInfo drive = new CdDriveInfo();
            drive.DriveLetter = VirtualDriveLetter;
            drive.DisplayName = "テスト用仮想 CD（3 曲・各 5 秒）";
            drive.HasMedia = true;
            drive.IsVirtual = true;
            drive.VolumeLabel = "EasyCdMp3 Virtual CD";
            return new List<CdDriveInfo> { drive };
        }

        public CdToc ReadToc(string driveLetter)
        {
            EnsureVirtualDrive(driveLetter);

            CdToc toc = new CdToc();
            toc.FirstTrack = 1;
            toc.LastTrack = TotalTrackCount;
            toc.LeadOutOffset = CdTocParser.LeadInOffsetFrames + TotalSectors;
            toc.IsMultiSession = false;
            toc.UsedFallbackStandardToc = false;

            for (int i = 0; i < TotalTrackCount; i++)
            {
                int startLba = i * SectorsPerTrack;
                int endLba = startLba + SectorsPerTrack;

                CdTrack track = new CdTrack();
                track.TrackNumber = i + 1;
                track.StartLba = startLba;
                track.EndLbaExclusive = endLba;
                track.SectorCount = SectorsPerTrack;
                track.DurationSeconds = TrackDurationSeconds;
                track.Control = 0x00;
                track.IsAudio = true;
                track.IsSelected = true;
                track.Title = TrackTitles[i];
                track.Artist = "EasyCdMp3 テスト";

                toc.Tracks.Add(track);
                toc.AudioTracks.Add(track);
            }

            toc.DiscId = DiscIdCalculator.ComputeDiscId(toc);
            return toc;
        }

        public int ReadRawSectors(
            string driveLetter,
            int startLba,
            int sectorCount,
            byte[] destinationBuffer,
            int destinationOffset)
        {
            EnsureVirtualDrive(driveLetter);

            if (destinationBuffer == null)
            {
                throw new ArgumentNullException("destinationBuffer");
            }
            if (startLba < 0 || sectorCount < 0 || startLba + sectorCount > TotalSectors)
            {
                throw new ArgumentOutOfRangeException("startLba");
            }

            int bytesToWrite = sectorCount * SectorSize;
            if (destinationOffset < 0 || destinationOffset + bytesToWrite > destinationBuffer.Length)
            {
                throw new ArgumentOutOfRangeException("destinationOffset");
            }

            int writePos = destinationOffset;
            for (int s = 0; s < sectorCount; s++)
            {
                int lba = startLba + s;
                int trackIndex = lba / SectorsPerTrack;
                int sectorInTrack = lba % SectorsPerTrack;
                double freq = TrackFrequenciesHz[trackIndex];
                long frameBase = (long)sectorInTrack * FramesPerSector;

                for (int f = 0; f < FramesPerSector; f++)
                {
                    double t = (double)(frameBase + f) / (double)SampleRate;
                    double raw = Math.Sin(2.0 * Math.PI * freq * t) * Amplitude;
                    int quantized = (int)Math.Round(raw);
                    if (quantized > 32767)
                    {
                        quantized = 32767;
                    }
                    else if (quantized < -32768)
                    {
                        quantized = -32768;
                    }

                    short sample = (short)quantized;
                    byte lo = (byte)(sample & 0xFF);
                    byte hi = (byte)((sample >> 8) & 0xFF);

                    // Left
                    destinationBuffer[writePos++] = lo;
                    destinationBuffer[writePos++] = hi;
                    // Right
                    destinationBuffer[writePos++] = lo;
                    destinationBuffer[writePos++] = hi;
                }
            }

            return bytesToWrite;
        }

        public void Eject(string driveLetter)
        {
            EnsureVirtualDrive(driveLetter);
        }

        private static void EnsureVirtualDrive(string driveLetter)
        {
            if (!string.Equals(driveLetter, VirtualDriveLetter, StringComparison.OrdinalIgnoreCase))
            {
                throw new AppException(AppErrorCode.CdDriveNotFound, "Not a virtual CD drive: " + (driveLetter ?? string.Empty));
            }
        }
    }
}
