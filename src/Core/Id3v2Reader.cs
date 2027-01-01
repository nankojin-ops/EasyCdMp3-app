using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace EasyCdMp3.Core
{
    public static class Id3v2Reader
    {
        public const int MaxSingleTagBytes = 16 * 1024 * 1024;
        public const int MaxFrameCount = 256;
        public const int MaxApicBytes = 5 * 1024 * 1024;
        public const int MaxConsecutiveTags = 4;
        public const long MaxCumulativeTagBytes = 32L * 1024L * 1024L;

        private static readonly Encoding Latin1 = Encoding.GetEncoding("ISO-8859-1");
        private static readonly Encoding Utf16Le = new UnicodeEncoding(false, false);
        private static readonly Encoding Utf16Be = new UnicodeEncoding(true, false);
        private static readonly Encoding Cp932OrNull = TryGetCp932();

        private static Encoding TryGetCp932()
        {
            try
            {
                return Encoding.GetEncoding(932);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static TrackMetadata ReadFromFile(IFileSystem fileSystem, string mp3Path, DiagnosticLogger logger)
        {
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }
            if (string.IsNullOrWhiteSpace(mp3Path))
            {
                return new TrackMetadata();
            }

            using (Stream stream = fileSystem.OpenRead(mp3Path))
            {
                return ReadFromStream(stream, logger);
            }
        }

        public static TrackMetadata ReadFromStream(Stream stream, DiagnosticLogger logger)
        {
            if (stream == null)
            {
                throw new ArgumentNullException("stream");
            }
            if (!stream.CanSeek)
            {
                throw new NotSupportedException("Seekable stream is required to read ID3v2 tags.");
            }

            TrackMetadata metadata = new TrackMetadata();
            int? tyerYear = null;
            int? tdrcYear = null;
            bool hasFrontCover = false;

            long totalTagBytes = 0;
            int tagCount = 0;
            byte[] header = new byte[10];

            while (true)
            {
                long tagStart = stream.Position;
                int read = Id3v2Builder.ReadUpTo(stream, header, 0, 10);
                if (read < 10 || header[0] != (byte)'I' || header[1] != (byte)'D' || header[2] != (byte)'3')
                {
                    stream.Position = tagStart;
                    break;
                }

                tagCount++;
                if (tagCount > MaxConsecutiveTags)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Consecutive ID3v2 tag count exceeds limit (4).");
                }

                byte majorVersion = header[3];
                byte revision = header[4];
                byte tagFlags = header[5];
                if ((majorVersion != 3 && majorVersion != 4) || revision == 0xFF)
                {
                    // 未対応バージョン（v2.2 等）でもヘッダサイズ検証と連続スキップは維持
                    int unsupportedSize;
                    if (!Id3v2Builder.TryReadSyncsafe32(header, 6, out unsupportedSize))
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "Invalid syncsafe size in ID3v2 header.");
                    }
                    if (unsupportedSize > MaxSingleTagBytes)
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "Single ID3v2 tag exceeds 16 MB limit.");
                    }
                    totalTagBytes += 10L + unsupportedSize;
                    if (totalTagBytes > MaxCumulativeTagBytes)
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "Cumulative ID3v2 tags exceed 32 MB limit.");
                    }
                    long skipTo = tagStart + 10L + unsupportedSize;
                    if (skipTo > stream.Length)
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "ID3v2 tag size exceeds stream length.");
                    }
                    stream.Position = skipTo;
                    continue;
                }

                int bodySize;
                if (!Id3v2Builder.TryReadSyncsafe32(header, 6, out bodySize))
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Invalid syncsafe size in ID3v2 header.");
                }

                if (bodySize > MaxSingleTagBytes)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Single ID3v2 tag exceeds 16 MB limit.");
                }

                long footerBytes = (majorVersion == 4 && (tagFlags & 0x10) != 0) ? 10L : 0L;
                long tagTotal = 10L + bodySize + footerBytes;
                totalTagBytes += tagTotal;
                if (totalTagBytes > MaxCumulativeTagBytes)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Cumulative ID3v2 tags exceed 32 MB limit.");
                }

                if (tagStart + tagTotal > stream.Length)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "ID3v2 tag size exceeds stream length.");
                }

                byte[] tagBody = new byte[bodySize];
                int bodyRead = Id3v2Builder.ReadUpTo(stream, tagBody, 0, bodySize);
                if (bodyRead != bodySize)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Unexpected EOF reading ID3v2 tag body.");
                }

                if (footerBytes > 0)
                {
                    stream.Position = tagStart + tagTotal;
                }

                bool tagUnsync = (tagFlags & 0x80) != 0;
                if (majorVersion == 3 && tagUnsync)
                {
                    tagBody = DeUnsynchronize(tagBody, 0, tagBody.Length);
                }

                ParseTagBody(
                    majorVersion,
                    tagFlags,
                    tagUnsync,
                    tagBody,
                    metadata,
                    ref tyerYear,
                    ref tdrcYear,
                    ref hasFrontCover,
                    logger);
            }

            metadata.Year = tyerYear.HasValue ? tyerYear : tdrcYear;
            return metadata;
        }

        private static void ParseTagBody(
            byte majorVersion,
            byte tagFlags,
            bool tagUnsync,
            byte[] body,
            TrackMetadata metadata,
            ref int? tyerYear,
            ref int? tdrcYear,
            ref bool hasFrontCover,
            DiagnosticLogger logger)
        {
            int pos = 0;

            // 拡張ヘッダ（flag 0x40）スキップ
            if ((tagFlags & 0x40) != 0)
            {
                if (pos + 4 > body.Length)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Truncated ID3v2 extended header.");
                }

                if (majorVersion == 3)
                {
                    uint extLen = ReadUInt32Be(body, pos);
                    long next = pos + 4L + extLen;
                    if (next > body.Length)
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "Invalid ID3v2.3 extended header length.");
                    }
                    pos = (int)next;
                }
                else
                {
                    int extSize;
                    if (!Id3v2Builder.TryReadSyncsafe32(body, pos, out extSize) || extSize < 6 || pos + extSize > body.Length)
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "Invalid ID3v2.4 extended header.");
                    }
                    pos += extSize;
                }
            }

            int frameCount = 0;
            while (pos + 10 <= body.Length)
            {
                // パディング到達
                if (body[pos] == 0 && body[pos + 1] == 0 && body[pos + 2] == 0 && body[pos + 3] == 0)
                {
                    break;
                }

                if (frameCount >= MaxFrameCount)
                {
                    if (logger != null)
                    {
                        logger.LogWarning("Id3v2Reader", "ID3v2 frame count limit (256) reached; stopping frame scan.");
                    }
                    break;
                }

                if (!IsValidFrameId(body, pos))
                {
                    break;
                }

                string frameId = Encoding.ASCII.GetString(body, pos, 4);
                int frameSize;
                if (majorVersion == 4)
                {
                    if (!Id3v2Builder.TryReadSyncsafe32(body, pos + 4, out frameSize))
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "Invalid syncsafe size in ID3v2.4 frame.");
                    }
                }
                else
                {
                    uint rawSize = ReadUInt32Be(body, pos + 4);
                    if (rawSize > MaxSingleTagBytes)
                    {
                        throw new AppException(AppErrorCode.InvalidId3Tag, "ID3v2.3 frame size exceeds limit.");
                    }
                    frameSize = (int)rawSize;
                }

                byte flag2 = body[pos + 9];
                pos += 10;

                if (frameSize < 0 || pos + frameSize > body.Length)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "ID3v2 frame exceeds tag boundary.");
                }

                int dataOffset = pos;
                int dataLength = frameSize;
                pos += frameSize;
                frameCount++;

                // APIC フレームは破損・超過時でも他フレーム解析を継続する
                if (frameId == "APIC")
                {
                    TryParseApicFrame(majorVersion, tagUnsync, flag2, body, dataOffset, dataLength, metadata, ref hasFrontCover, logger);
                    continue;
                }

                // 圧縮・暗号化フレームは未対応のためスキップ
                if ((majorVersion == 3 && ((flag2 & 0x80) != 0 || (flag2 & 0x40) != 0))
                    || (majorVersion == 4 && ((flag2 & 0x08) != 0 || (flag2 & 0x04) != 0)))
                {
                    continue;
                }

                if (dataLength < 1)
                {
                    continue;
                }

                byte[] payload;
                if (majorVersion == 4 && (tagUnsync || (flag2 & 0x02) != 0))
                {
                    payload = DeUnsynchronize(body, dataOffset, dataLength);
                }
                else
                {
                    payload = new byte[dataLength];
                    Buffer.BlockCopy(body, dataOffset, payload, 0, dataLength);
                }

                if (majorVersion == 4 && (flag2 & 0x01) != 0)
                {
                    // data length indicator (4 bytes syncsafe)
                    if (payload.Length < 4)
                    {
                        continue;
                    }
                    byte[] stripped = new byte[payload.Length - 4];
                    Buffer.BlockCopy(payload, 4, stripped, 0, stripped.Length);
                    payload = stripped;
                }

                if (payload.Length < 1)
                {
                    continue;
                }

                if (frameId == "TIT2")
                {
                    if (string.IsNullOrEmpty(metadata.Title))
                    {
                        metadata.Title = DecodeTextPayload(payload, 0, payload.Length);
                    }
                }
                else if (frameId == "TPE1")
                {
                    if (string.IsNullOrEmpty(metadata.Artist))
                    {
                        metadata.Artist = DecodeTextPayload(payload, 0, payload.Length);
                    }
                }
                else if (frameId == "TALB")
                {
                    if (string.IsNullOrEmpty(metadata.Album))
                    {
                        metadata.Album = DecodeTextPayload(payload, 0, payload.Length);
                    }
                }
                else if (frameId == "TRCK")
                {
                    if (!metadata.TrackNumber.HasValue)
                    {
                        int num;
                        int? total;
                        if (TryParseTrackNumber(DecodeTextPayload(payload, 0, payload.Length), out num, out total))
                        {
                            metadata.TrackNumber = num;
                            metadata.TrackTotal = total;
                        }
                    }
                }
                else if (frameId == "TYER")
                {
                    if (!tyerYear.HasValue)
                    {
                        int year;
                        if (TryParseFourDigitYear(DecodeTextPayload(payload, 0, payload.Length), out year))
                        {
                            tyerYear = year;
                        }
                    }
                }
                else if (frameId == "TDRC")
                {
                    if (!tdrcYear.HasValue)
                    {
                        int year;
                        if (TryParseFourDigitYear(DecodeTextPayload(payload, 0, payload.Length), out year))
                        {
                            tdrcYear = year;
                        }
                    }
                }
            }
        }

        private static void TryParseApicFrame(
            byte majorVersion,
            bool tagUnsync,
            byte flag2,
            byte[] body,
            int dataOffset,
            int dataLength,
            TrackMetadata metadata,
            ref bool hasFrontCover,
            DiagnosticLogger logger)
        {
            try
            {
                if ((majorVersion == 3 && ((flag2 & 0x80) != 0 || (flag2 & 0x40) != 0))
                    || (majorVersion == 4 && ((flag2 & 0x08) != 0 || (flag2 & 0x04) != 0)))
                {
                    LogWarn(logger, "Skipping compressed or encrypted APIC frame.");
                    return;
                }

                // 大きな APIC は展開前に拒否
                if (dataLength > MaxApicBytes + 2048)
                {
                    LogWarn(logger, "Skipping oversized APIC frame.");
                    return;
                }

                byte[] payload;
                if (majorVersion == 4 && (tagUnsync || (flag2 & 0x02) != 0))
                {
                    payload = DeUnsynchronize(body, dataOffset, dataLength);
                }
                else
                {
                    payload = new byte[dataLength];
                    Buffer.BlockCopy(body, dataOffset, payload, 0, dataLength);
                }

                if (majorVersion == 4 && (flag2 & 0x01) != 0)
                {
                    if (payload.Length < 4)
                    {
                        LogWarn(logger, "Skipping malformed APIC frame (data length indicator).");
                        return;
                    }
                    byte[] stripped = new byte[payload.Length - 4];
                    Buffer.BlockCopy(payload, 4, stripped, 0, stripped.Length);
                    payload = stripped;
                }

                if (payload.Length < 4)
                {
                    LogWarn(logger, "Skipping truncated APIC frame.");
                    return;
                }

                int p = 0;
                byte textEncoding = payload[p++];
                int mimeEnd = FindNullTerminator1Byte(payload, p, payload.Length);
                if (mimeEnd < 0)
                {
                    LogWarn(logger, "Skipping APIC frame with missing MIME terminator.");
                    return;
                }

                string mime = Latin1.GetString(payload, p, mimeEnd - p);
                p = mimeEnd + 1;

                if (p >= payload.Length)
                {
                    LogWarn(logger, "Skipping APIC frame missing picture type.");
                    return;
                }

                byte pictureType = payload[p++];

                int imgOffset;
                if (textEncoding == 0x01 || textEncoding == 0x02)
                {
                    int descEnd = FindNullTerminator2ByteAligned(payload, p, payload.Length);
                    if (descEnd < 0)
                    {
                        LogWarn(logger, "Skipping APIC frame missing UTF-16 description terminator.");
                        return;
                    }
                    imgOffset = descEnd + 2;
                }
                else
                {
                    int descEnd = FindNullTerminator1Byte(payload, p, payload.Length);
                    if (descEnd < 0)
                    {
                        LogWarn(logger, "Skipping APIC frame missing description terminator.");
                        return;
                    }
                    imgOffset = descEnd + 1;
                }

                int imgLength = payload.Length - imgOffset;
                if (imgLength <= 0 || imgLength > MaxApicBytes)
                {
                    LogWarn(logger, "Skipping APIC frame with invalid image byte length.");
                    return;
                }

                byte[] imageBytes = new byte[imgLength];
                Buffer.BlockCopy(payload, imgOffset, imageBytes, 0, imgLength);

                ImageValidationResult validation = ImageValidator.Validate(imageBytes, mime);
                if (!validation.IsValid)
                {
                    LogWarn(logger, "Skipping invalid APIC image: " + validation.Reason);
                    return;
                }

                bool isFront = (pictureType == 0x03);
                if (metadata.CoverImageBytes == null || (isFront && !hasFrontCover))
                {
                    metadata.CoverImageBytes = imageBytes;
                    metadata.CoverMimeType = validation.MimeType;
                    hasFrontCover = isFront;
                }
            }
            catch (Exception ex)
            {
                LogWarn(logger, "Skipping corrupted APIC frame: " + ex.GetType().Name);
            }
        }

        private static string DecodeTextPayload(byte[] payload, int offset, int length)
        {
            if (length <= 1)
            {
                return string.Empty;
            }

            byte encoding = payload[offset];
            int contentOffset = offset + 1;
            int contentLength = length - 1;

            switch (encoding)
            {
                case 0x00:
                    {
                        int end = FindNullTerminator1Byte(payload, contentOffset, contentOffset + contentLength);
                        int actualLen = (end >= 0) ? (end - contentOffset) : contentLength;
                        if (actualLen <= 0)
                        {
                            return string.Empty;
                        }

                        if (ContainsNonAscii(payload, contentOffset, actualLen) && Cp932OrNull != null)
                        {
                            return Cp932OrNull.GetString(payload, contentOffset, actualLen).Trim();
                        }
                        return Latin1.GetString(payload, contentOffset, actualLen).Trim();
                    }
                case 0x01:
                    {
                        if (contentLength < 2)
                        {
                            return string.Empty;
                        }
                        byte b0 = payload[contentOffset];
                        byte b1 = payload[contentOffset + 1];
                        Encoding utf16;
                        if (b0 == 0xFF && b1 == 0xFE)
                        {
                            utf16 = Utf16Le;
                        }
                        else if (b0 == 0xFE && b1 == 0xFF)
                        {
                            utf16 = Utf16Be;
                        }
                        else
                        {
                            return string.Empty;
                        }

                        int strStart = contentOffset + 2;
                        int strMaxLen = contentLength - 2;
                        // 2 バイト境界（偶数長）に揃えて 0x00 0x00 終端を検出
                        int alignedLen = strMaxLen & ~1;
                        int end = FindNullTerminator2ByteAligned(payload, strStart, strStart + alignedLen);
                        int actualLen = (end >= 0) ? (end - strStart) : alignedLen;
                        if (actualLen <= 0)
                        {
                            return string.Empty;
                        }
                        return utf16.GetString(payload, strStart, actualLen).Trim();
                    }
                case 0x02:
                    {
                        int alignedLen = contentLength & ~1;
                        int end = FindNullTerminator2ByteAligned(payload, contentOffset, contentOffset + alignedLen);
                        int actualLen = (end >= 0) ? (end - contentOffset) : alignedLen;
                        if (actualLen <= 0)
                        {
                            return string.Empty;
                        }
                        return Utf16Be.GetString(payload, contentOffset, actualLen).Trim();
                    }
                case 0x03:
                    {
                        int end = FindNullTerminator1Byte(payload, contentOffset, contentOffset + contentLength);
                        int actualLen = (end >= 0) ? (end - contentOffset) : contentLength;
                        if (actualLen <= 0)
                        {
                            return string.Empty;
                        }
                        return Encoding.UTF8.GetString(payload, contentOffset, actualLen).Trim();
                    }
                default:
                    return string.Empty;
            }
        }

        private static bool ContainsNonAscii(byte[] data, int offset, int length)
        {
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                if (data[i] >= 0x80)
                {
                    return true;
                }
            }
            return false;
        }

        private static int FindNullTerminator1Byte(byte[] data, int start, int endExclusive)
        {
            for (int i = start; i < endExclusive; i++)
            {
                if (data[i] == 0x00)
                {
                    return i;
                }
            }
            return -1;
        }

        private static int FindNullTerminator2ByteAligned(byte[] data, int start, int endExclusive)
        {
            for (int i = start; i + 1 < endExclusive; i += 2)
            {
                if (data[i] == 0x00 && data[i + 1] == 0x00)
                {
                    return i;
                }
            }
            return -1;
        }

        private static byte[] DeUnsynchronize(byte[] data, int offset, int length)
        {
            using (MemoryStream ms = new MemoryStream(length))
            {
                int end = offset + length;
                for (int i = offset; i < end; i++)
                {
                    byte b = data[i];
                    ms.WriteByte(b);
                    if (b == 0xFF && i + 1 < end && data[i + 1] == 0x00)
                    {
                        i++;
                    }
                }
                return ms.ToArray();
            }
        }

        private static bool IsValidFrameId(byte[] data, int offset)
        {
            for (int i = 0; i < 4; i++)
            {
                byte b = data[offset + i];
                bool ok = (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'0' && b <= (byte)'9');
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool TryParseTrackNumber(string text, out int number, out int? total)
        {
            number = 0;
            total = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string[] parts = text.Split('/');
            int parsedNum;
            if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedNum)
                || parsedNum <= 0)
            {
                return false;
            }

            number = parsedNum;
            if (parts.Length >= 2)
            {
                int parsedTotal;
                if (int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedTotal)
                    && parsedTotal > 0)
                {
                    total = parsedTotal;
                }
            }
            return true;
        }

        internal static bool TryParseFourDigitYear(string text, out int year)
        {
            year = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string trimmed = text.Trim();
            if (trimmed.Length < 4)
            {
                return false;
            }

            for (int i = 0; i < 4; i++)
            {
                if (trimmed[i] < '0' || trimmed[i] > '9')
                {
                    return false;
                }
            }

            int parsed;
            if (int.TryParse(trimmed.Substring(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out parsed)
                && parsed >= 1000 && parsed <= 9999)
            {
                year = parsed;
                return true;
            }

            return false;
        }

        private static uint ReadUInt32Be(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24)
                | ((uint)data[offset + 1] << 16)
                | ((uint)data[offset + 2] << 8)
                | (uint)data[offset + 3];
        }

        private static void LogWarn(DiagnosticLogger logger, string message)
        {
            if (logger != null)
            {
                logger.LogWarning("Id3v2Reader", message);
            }
        }
    }
}
