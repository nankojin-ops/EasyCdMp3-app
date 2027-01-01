using System;
using System.Collections.Generic;

namespace EasyCdMp3.Core
{
    public static class CdTocParser
    {
        public const int SectorsPerSecond = 75;
        public const int LeadInOffsetFrames = 150;
        public const int SectorSizeBytes = 2352;
        public const int MaxFullTocBufferBytes = 65536;
        public const int StandardTocMaxDescriptorCount = 100;
        public const int FullTocHeaderBytes = 4;
        public const int FullTocDescriptorBytes = 11;
        public const int StandardTocHeaderBytes = 4;
        public const int StandardTocDescriptorBytes = 8;

        public static CdToc ParseFullToc(byte[] buffer, int bytesReturned)
        {
            if (buffer == null)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Full TOC buffer is null.");
            }
            if (bytesReturned < FullTocHeaderBytes || bytesReturned > buffer.Length)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Full TOC bytesReturned out of bounds.");
            }

            int beLength = (buffer[0] << 8) | buffer[1];
            if (beLength < 2 || 2 + beLength > MaxFullTocBufferBytes)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Full TOC declared length invalid.");
            }

            int effectiveBytes = Math.Min(bytesReturned, 2 + beLength);
            if (effectiveBytes < FullTocHeaderBytes)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Full TOC effective length too short.");
            }

            int descriptorCount = (effectiveBytes - FullTocHeaderBytes) / FullTocDescriptorBytes;
            if (descriptorCount < 1)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Full TOC has no descriptors.");
            }

            byte lastCompleteSession = buffer[3];
            bool isMultiSession = (lastCompleteSession >= 2);

            bool hasA0 = false;
            bool hasA1 = false;
            bool hasA2 = false;
            int firstTrack = 0;
            int lastTrack = 0;
            int leadOutOffset = 0;

            Dictionary<int, int> trackOffsets = new Dictionary<int, int>();
            Dictionary<int, byte> trackControls = new Dictionary<int, byte>();

            for (int i = 0; i < descriptorCount; i++)
            {
                int off = FullTocHeaderBytes + i * FullTocDescriptorBytes;
                byte sessionNumber = buffer[off];
                byte controlAdr = buffer[off + 1];
                byte control = (byte)(controlAdr & 0x0F);
                int adr = (controlAdr >> 4) & 0x0F;
                byte point = buffer[off + 3];
                byte m = buffer[off + 8];
                byte s = buffer[off + 9];
                byte f = buffer[off + 10];

                if (sessionNumber >= 2)
                {
                    isMultiSession = true;
                }

                // 位置・管理解析は Session 1 かつ Adr == 1 のみ対象
                if (adr != 1 || sessionNumber != 1)
                {
                    continue;
                }

                if (point == 0xA0)
                {
                    // 管理記述子：MSF 検証は行わず M ∈ 1..99 のみ検証
                    if (hasA0 || m < 1 || m > 99)
                    {
                        throw new AppException(AppErrorCode.CdTocInvalid, "Invalid or duplicate 0xA0 descriptor.");
                    }
                    hasA0 = true;
                    firstTrack = m;
                }
                else if (point == 0xA1)
                {
                    // 管理記述子：MSF 検証は行わず M ∈ 1..99 のみ検証
                    if (hasA1 || m < 1 || m > 99)
                    {
                        throw new AppException(AppErrorCode.CdTocInvalid, "Invalid or duplicate 0xA1 descriptor.");
                    }
                    hasA1 = true;
                    lastTrack = m;
                }
                else if (point == 0xA2)
                {
                    // 位置記述子：MSF 検証必須（Session 1 真の Lead-out、推測減算なし）
                    int offset;
                    if (hasA2 || !TryMsfToOffset(m, s, f, out offset))
                    {
                        throw new AppException(AppErrorCode.CdTocInvalid, "Invalid or duplicate 0xA2 lead-out descriptor.");
                    }
                    hasA2 = true;
                    leadOutOffset = offset;
                }
                else if (point >= 1 && point <= 99)
                {
                    // 位置記述子：MSF 検証必須
                    int offset;
                    if (trackOffsets.ContainsKey(point) || !TryMsfToOffset(m, s, f, out offset))
                    {
                        throw new AppException(AppErrorCode.CdTocInvalid, "Invalid or duplicate track descriptor.");
                    }
                    trackOffsets[point] = offset;
                    trackControls[point] = control;
                }
            }

            if (!hasA0 || !hasA1 || !hasA2)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Missing required 0xA0/0xA1/0xA2 descriptor in Session 1.");
            }

            if (firstTrack < 1 || lastTrack > 99 || firstTrack > lastTrack)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "FirstTrack/LastTrack range invalid.");
            }

            // 範囲外の余計なトラック記述子を拒否
            foreach (int key in trackOffsets.Keys)
            {
                if (key < firstTrack || key > lastTrack)
                {
                    throw new AppException(AppErrorCode.CdTocInvalid, "Track descriptor outside FirstTrack..LastTrack range.");
                }
            }

            return BuildValidatedToc(
                firstTrack,
                lastTrack,
                leadOutOffset,
                trackOffsets,
                trackControls,
                isMultiSession,
                false);
        }

        public static CdToc ParseStandardToc(byte[] buffer, int bytesReturned)
        {
            if (buffer == null)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Standard TOC buffer is null.");
            }
            if (bytesReturned < StandardTocHeaderBytes || bytesReturned > buffer.Length)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Standard TOC bytesReturned out of bounds.");
            }

            int beLength = (buffer[0] << 8) | buffer[1];
            if (beLength < 2 || 2 + beLength > MaxFullTocBufferBytes)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Standard TOC declared length invalid.");
            }

            int effectiveBytes = Math.Min(bytesReturned, 2 + beLength);
            if (effectiveBytes < StandardTocHeaderBytes)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Standard TOC effective length too short.");
            }

            int descriptorCount = (effectiveBytes - StandardTocHeaderBytes) / StandardTocDescriptorBytes;
            if (descriptorCount < 1 || descriptorCount > StandardTocMaxDescriptorCount)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Standard TOC descriptor count invalid.");
            }

            int firstTrack = buffer[2];
            int lastTrack = buffer[3];
            if (firstTrack < 1 || lastTrack > 99 || firstTrack > lastTrack)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Standard TOC FirstTrack/LastTrack invalid.");
            }

            bool hasLeadOut = false;
            int leadOutOffset = 0;
            Dictionary<int, int> trackOffsets = new Dictionary<int, int>();
            Dictionary<int, byte> trackControls = new Dictionary<int, byte>();

            for (int i = 0; i < descriptorCount; i++)
            {
                int off = StandardTocHeaderBytes + i * StandardTocDescriptorBytes;
                byte controlAdr = buffer[off + 1];
                byte control = (byte)(controlAdr & 0x0F);
                byte trackNumber = buffer[off + 2];
                byte m = buffer[off + 5];
                byte s = buffer[off + 6];
                byte f = buffer[off + 7];

                if (trackNumber == 0xAA)
                {
                    int offset;
                    if (hasLeadOut || !TryMsfToOffset(m, s, f, out offset))
                    {
                        throw new AppException(AppErrorCode.CdTocInvalid, "Invalid or duplicate 0xAA lead-out descriptor.");
                    }
                    hasLeadOut = true;
                    leadOutOffset = offset;
                }
                else if (trackNumber >= 1 && trackNumber <= 99)
                {
                    int offset;
                    if (trackOffsets.ContainsKey(trackNumber) || !TryMsfToOffset(m, s, f, out offset))
                    {
                        throw new AppException(AppErrorCode.CdTocInvalid, "Invalid or duplicate track descriptor.");
                    }
                    trackOffsets[trackNumber] = offset;
                    trackControls[trackNumber] = control;
                }
            }

            if (!hasLeadOut)
            {
                throw new AppException(AppErrorCode.CdTocInvalid, "Missing 0xAA lead-out descriptor in standard TOC.");
            }

            foreach (int key in trackOffsets.Keys)
            {
                if (key < firstTrack || key > lastTrack)
                {
                    throw new AppException(AppErrorCode.CdTocInvalid, "Standard TOC track outside FirstTrack..LastTrack range.");
                }
            }

            return BuildValidatedToc(
                firstTrack,
                lastTrack,
                leadOutOffset,
                trackOffsets,
                trackControls,
                false,
                true);
        }

        public static bool TryMsfToOffset(byte m, byte s, byte f, out int offset)
        {
            offset = 0;
            if (s >= 60 || f >= 75)
            {
                return false;
            }

            int computed = (m * 60 + s) * SectorsPerSecond + f;
            if (computed < LeadInOffsetFrames)
            {
                return false;
            }

            offset = computed;
            return true;
        }

        private static CdToc BuildValidatedToc(
            int firstTrack,
            int lastTrack,
            int leadOutOffset,
            Dictionary<int, int> trackOffsets,
            Dictionary<int, byte> trackControls,
            bool isMultiSession,
            bool usedFallbackStandardToc)
        {
            for (int t = firstTrack; t <= lastTrack; t++)
            {
                if (!trackOffsets.ContainsKey(t))
                {
                    throw new AppException(AppErrorCode.CdTocInvalid, "Missing track descriptor in TOC.");
                }
            }

            CdToc toc = new CdToc();
            toc.FirstTrack = firstTrack;
            toc.LastTrack = lastTrack;
            toc.LeadOutOffset = leadOutOffset;
            toc.IsMultiSession = isMultiSession;
            toc.UsedFallbackStandardToc = usedFallbackStandardToc;

            bool hasAmbiguousBoundary = false;

            for (int t = firstTrack; t <= lastTrack; t++)
            {
                int startOffset = trackOffsets[t];
                int endOffset = (t < lastTrack) ? trackOffsets[t + 1] : leadOutOffset;
                int startLba = startOffset - LeadInOffsetFrames;
                int endLbaExclusive = endOffset - LeadInOffsetFrames;

                if (startLba < 0 || endLbaExclusive <= startLba)
                {
                    throw new AppException(AppErrorCode.CdTocInvalid, "Track offsets are not strictly increasing.");
                }

                byte control = trackControls[t];
                bool isAudio = (control & 0x04) == 0;
                int sectorCount = endLbaExclusive - startLba;

                if (usedFallbackStandardToc && isAudio && t < lastTrack)
                {
                    byte nextControl = trackControls[t + 1];
                    if ((nextControl & 0x04) != 0)
                    {
                        // 推測減算 (-11400) は行わず、直後データトラック開始 LBA を安全上限とする
                        hasAmbiguousBoundary = true;
                    }
                }

                CdTrack track = new CdTrack();
                track.TrackNumber = t;
                track.StartLba = startLba;
                track.EndLbaExclusive = endLbaExclusive;
                track.SectorCount = sectorCount;
                track.DurationSeconds = (double)sectorCount / (double)SectorsPerSecond;
                track.Control = control;
                track.IsAudio = isAudio;
                track.IsSelected = isAudio;
                track.Title = string.Format(System.Globalization.CultureInfo.InvariantCulture, "トラック {0:D2}", t);
                track.Artist = string.Empty;

                // Tracks にはデータトラック含む Session 1 全トラックを保持（DiscID 算出用）
                toc.Tracks.Add(track);
                if (isAudio)
                {
                    // AudioTracks にはオーディオトラックのみを抽出（リッピング対象）
                    toc.AudioTracks.Add(track);
                }
            }

            toc.HasAmbiguousSessionBoundary = hasAmbiguousBoundary;

            if (toc.AudioTracks.Count == 0)
            {
                throw new AppException(AppErrorCode.CdDataOnly, "TOC contains no audio tracks.");
            }

            toc.DiscId = DiscIdCalculator.ComputeDiscId(toc);
            return toc;
        }
    }
}
