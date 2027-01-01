using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyCdMp3.Core
{
    public static class DiscIdCalculator
    {
        public const int ExpectedHexLength = 804;
        private static readonly Regex DiscIdPattern = new Regex(
            @"\A[A-Za-z0-9._-]{28}\z",
            RegexOptions.Compiled);

        public static bool IsValidDiscId(string discId)
        {
            if (string.IsNullOrEmpty(discId))
            {
                return false;
            }
            return DiscIdPattern.IsMatch(discId);
        }

        public static string BuildTocHexString(CdToc toc)
        {
            if (toc == null)
            {
                throw new ArgumentNullException("toc");
            }
            if (toc.Tracks == null || toc.Tracks.Count == 0)
            {
                throw new AppException(AppErrorCode.InvalidDiscId, "TOC tracks are empty.");
            }
            if (toc.FirstTrack < 1 || toc.LastTrack > 99 || toc.FirstTrack > toc.LastTrack)
            {
                throw new AppException(AppErrorCode.InvalidDiscId, "TOC track range invalid.");
            }
            if (toc.LeadOutOffset < CdTocParser.LeadInOffsetFrames)
            {
                throw new AppException(AppErrorCode.InvalidDiscId, "TOC lead-out offset invalid.");
            }

            int[] trackOffsets = new int[100];
            // DiscID は AudioTracks ではなく Session 1 全トラック（Tracks）を対象とする
            for (int i = 0; i < toc.Tracks.Count; i++)
            {
                CdTrack track = toc.Tracks[i];
                if (track == null || track.TrackNumber < 1 || track.TrackNumber > 99)
                {
                    throw new AppException(AppErrorCode.InvalidDiscId, "Invalid track number in TOC.");
                }
                if (track.StartLba < 0)
                {
                    throw new AppException(AppErrorCode.InvalidDiscId, "Negative StartLba in TOC.");
                }
                trackOffsets[track.TrackNumber] = track.StartLba + CdTocParser.LeadInOffsetFrames;
            }

            for (int t = toc.FirstTrack; t <= toc.LastTrack; t++)
            {
                if (trackOffsets[t] < CdTocParser.LeadInOffsetFrames)
                {
                    throw new AppException(AppErrorCode.InvalidDiscId, "Missing track offset for DiscID.");
                }
            }

            StringBuilder sb = new StringBuilder(ExpectedHexLength);
            sb.Append(toc.FirstTrack.ToString("X2", CultureInfo.InvariantCulture));
            sb.Append(toc.LastTrack.ToString("X2", CultureInfo.InvariantCulture));
            sb.Append(toc.LeadOutOffset.ToString("X8", CultureInfo.InvariantCulture));
            for (int t = 1; t <= 99; t++)
            {
                sb.Append(trackOffsets[t].ToString("X8", CultureInfo.InvariantCulture));
            }

            string hex = sb.ToString();
            if (hex.Length != ExpectedHexLength)
            {
                throw new AppException(AppErrorCode.InvalidDiscId, "Unexpected DiscID input hex length.");
            }
            return hex;
        }

        public static string ComputeDiscId(CdToc toc)
        {
            string hex = BuildTocHexString(toc);
            byte[] asciiBytes = Encoding.ASCII.GetBytes(hex);
            byte[] hash;
            using (SHA1 sha1 = SHA1.Create())
            {
                hash = sha1.ComputeHash(asciiBytes);
            }

            string base64 = Convert.ToBase64String(hash);
            string discId = base64
                .Replace('+', '.')
                .Replace('/', '_')
                .Replace('=', '-');

            if (!IsValidDiscId(discId))
            {
                throw new AppException(AppErrorCode.InvalidDiscId, "Computed DiscID failed format validation.");
            }

            return discId;
        }
    }
}
