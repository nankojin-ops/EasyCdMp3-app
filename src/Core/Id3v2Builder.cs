using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace EasyCdMp3.Core
{
    public static class Id3v2Builder
    {
        public const int MaxConsecutiveTags = 4;
        public const long MaxCumulativeTagBytes = 32L * 1024L * 1024L;
        public const int MaxSingleTagBytes = 16 * 1024 * 1024;
        private const int CopyBufferSize = 65536;

        public static byte[] BuildTagBytes(TrackMetadata metadata)
        {
            if (metadata == null)
            {
                return new byte[0];
            }

            using (MemoryStream framesStream = new MemoryStream())
            {
                if (!string.IsNullOrEmpty(metadata.Title))
                {
                    WriteUtf16LeTextFrame(framesStream, "TIT2", metadata.Title);
                }

                if (!string.IsNullOrEmpty(metadata.Artist))
                {
                    WriteUtf16LeTextFrame(framesStream, "TPE1", metadata.Artist);
                }

                if (!string.IsNullOrEmpty(metadata.Album))
                {
                    WriteUtf16LeTextFrame(framesStream, "TALB", metadata.Album);
                }

                if (metadata.TrackNumber.HasValue && metadata.TrackNumber.Value > 0)
                {
                    string trck = (metadata.TrackTotal.HasValue && metadata.TrackTotal.Value > 0)
                        ? string.Format(CultureInfo.InvariantCulture, "{0}/{1}", metadata.TrackNumber.Value, metadata.TrackTotal.Value)
                        : metadata.TrackNumber.Value.ToString(CultureInfo.InvariantCulture);
                    WriteAsciiTextFrame(framesStream, "TRCK", trck);
                }

                if (metadata.Year.HasValue && metadata.Year.Value >= 1000 && metadata.Year.Value <= 9999)
                {
                    WriteAsciiTextFrame(framesStream, "TYER", metadata.Year.Value.ToString("D4", CultureInfo.InvariantCulture));
                }

                if (metadata.CoverImageBytes != null && metadata.CoverImageBytes.Length > 0)
                {
                    // 内部で必ず ImageValidator を再実行し、不正画像の埋め込みを拒否
                    ImageValidationResult validation = ImageValidator.Validate(metadata.CoverImageBytes, metadata.CoverMimeType);
                    if (!validation.IsValid)
                    {
                        throw new AppException(AppErrorCode.InvalidCoverImage, validation.Reason);
                    }

                    WriteApicFrame(framesStream, validation.MimeType, metadata.CoverImageBytes);
                }

                byte[] framesBytes = framesStream.ToArray();
                if (framesBytes.Length == 0)
                {
                    return new byte[0];
                }

                if (framesBytes.Length > MaxSingleTagBytes)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Generated ID3v2.3 tag exceeds 16 MB limit.");
                }

                byte[] tag = new byte[10 + framesBytes.Length];
                tag[0] = (byte)'I';
                tag[1] = (byte)'D';
                tag[2] = (byte)'3';
                tag[3] = 0x03; // v2.3
                tag[4] = 0x00;
                tag[5] = 0x00; // flags
                WriteSyncsafe32(tag, 6, framesBytes.Length);
                Buffer.BlockCopy(framesBytes, 0, tag, 10, framesBytes.Length);
                return tag;
            }
        }

        public static void WriteTaggedMp3File(
            IFileSystem fileSystem,
            string sourceMp3Path,
            string destMp3Path,
            TrackMetadata metadata)
        {
            if (fileSystem == null)
            {
                throw new ArgumentNullException("fileSystem");
            }
            if (string.IsNullOrWhiteSpace(sourceMp3Path))
            {
                throw new ArgumentNullException("sourceMp3Path");
            }
            if (string.IsNullOrWhiteSpace(destMp3Path))
            {
                throw new ArgumentNullException("destMp3Path");
            }

            byte[] tagBytes = BuildTagBytes(metadata);

            using (Stream input = fileSystem.OpenRead(sourceMp3Path))
            {
                SkipLeadingId3v2Tags(input);

                using (Stream output = fileSystem.CreateNewFile(destMp3Path))
                {
                    if (tagBytes.Length > 0)
                    {
                        output.Write(tagBytes, 0, tagBytes.Length);
                    }

                    byte[] buffer = new byte[CopyBufferSize];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                    }
                    output.Flush();
                }
            }
        }

        public static long SkipLeadingId3v2Tags(Stream stream)
        {
            if (stream == null)
            {
                throw new ArgumentNullException("stream");
            }
            if (!stream.CanSeek)
            {
                throw new NotSupportedException("Seekable stream is required to skip ID3v2 tags.");
            }

            long totalSkipped = 0;
            int tagCount = 0;
            byte[] header = new byte[10];

            while (true)
            {
                long posBefore = stream.Position;
                int read = ReadUpTo(stream, header, 0, 10);
                if (read < 10 || header[0] != (byte)'I' || header[1] != (byte)'D' || header[2] != (byte)'3')
                {
                    stream.Position = posBefore;
                    break;
                }

                tagCount++;
                if (tagCount > MaxConsecutiveTags)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Consecutive ID3v2 tag count exceeds limit (4).");
                }

                byte majorVersion = header[3];
                byte revision = header[4];
                byte flags = header[5];
                if (majorVersion < 2 || majorVersion > 4 || revision == 0xFF)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Unsupported ID3v2 header version.");
                }

                int bodySize;
                if (!TryReadSyncsafe32(header, 6, out bodySize))
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Invalid syncsafe size in ID3v2 header.");
                }

                if (bodySize > MaxSingleTagBytes)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Single ID3v2 tag exceeds 16 MB limit.");
                }

                long tagTotal = 10L + bodySize;
                if (majorVersion == 4 && (flags & 0x10) != 0)
                {
                    tagTotal += 10L; // footer
                }

                totalSkipped += tagTotal;
                if (totalSkipped > MaxCumulativeTagBytes)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "Cumulative ID3v2 tags exceed 32 MB limit.");
                }

                long nextPos = posBefore + tagTotal;
                if (nextPos > stream.Length)
                {
                    throw new AppException(AppErrorCode.InvalidId3Tag, "ID3v2 tag size exceeds stream length.");
                }

                stream.Position = nextPos;
            }

            return totalSkipped;
        }

        internal static bool TryReadSyncsafe32(byte[] data, int offset, out int value)
        {
            value = 0;
            byte b0 = data[offset];
            byte b1 = data[offset + 1];
            byte b2 = data[offset + 2];
            byte b3 = data[offset + 3];

            if ((b0 & 0x80) != 0 || (b1 & 0x80) != 0 || (b2 & 0x80) != 0 || (b3 & 0x80) != 0)
            {
                return false;
            }

            value = (b0 << 21) | (b1 << 14) | (b2 << 7) | b3;
            return true;
        }

        internal static void WriteSyncsafe32(byte[] dest, int offset, int value)
        {
            dest[offset] = (byte)((value >> 21) & 0x7F);
            dest[offset + 1] = (byte)((value >> 14) & 0x7F);
            dest[offset + 2] = (byte)((value >> 7) & 0x7F);
            dest[offset + 3] = (byte)(value & 0x7F);
        }

        internal static int ReadUpTo(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n <= 0)
                {
                    break;
                }
                total += n;
            }
            return total;
        }

        private static void WriteUtf16LeTextFrame(Stream stream, string frameId, string value)
        {
            byte[] textBytes = Encoding.Unicode.GetBytes(value);
            byte[] payload = new byte[1 + 2 + textBytes.Length];
            payload[0] = 0x01; // UTF-16 with BOM
            payload[1] = 0xFF;
            payload[2] = 0xFE;
            Buffer.BlockCopy(textBytes, 0, payload, 3, textBytes.Length);
            WriteFrame(stream, frameId, payload);
        }

        private static void WriteAsciiTextFrame(Stream stream, string frameId, string value)
        {
            byte[] asciiBytes = Encoding.ASCII.GetBytes(value);
            byte[] payload = new byte[1 + asciiBytes.Length];
            payload[0] = 0x00; // ISO-8859-1 / ASCII
            Buffer.BlockCopy(asciiBytes, 0, payload, 1, asciiBytes.Length);
            WriteFrame(stream, frameId, payload);
        }

        private static void WriteApicFrame(Stream stream, string mimeType, byte[] imageBytes)
        {
            byte[] mimeBytes = Encoding.ASCII.GetBytes(mimeType);
            // encoding(1) + mime + 0x00 + pictureType(0x03) + description(0x00) + imageBytes
            byte[] payload = new byte[1 + mimeBytes.Length + 1 + 1 + 1 + imageBytes.Length];
            int pos = 0;
            payload[pos++] = 0x00;
            Buffer.BlockCopy(mimeBytes, 0, payload, pos, mimeBytes.Length);
            pos += mimeBytes.Length;
            payload[pos++] = 0x00;
            payload[pos++] = 0x03; // Front Cover
            payload[pos++] = 0x00; // Empty description terminator
            Buffer.BlockCopy(imageBytes, 0, payload, pos, imageBytes.Length);
            WriteFrame(stream, "APIC", payload);
        }

        private static void WriteFrame(Stream stream, string frameId, byte[] payload)
        {
            byte[] header = new byte[10];
            header[0] = (byte)frameId[0];
            header[1] = (byte)frameId[1];
            header[2] = (byte)frameId[2];
            header[3] = (byte)frameId[3];
            int size = payload.Length;
            header[4] = (byte)((size >> 24) & 0xFF);
            header[5] = (byte)((size >> 16) & 0xFF);
            header[6] = (byte)((size >> 8) & 0xFF);
            header[7] = (byte)(size & 0xFF);
            header[8] = 0x00;
            header[9] = 0x00;
            stream.Write(header, 0, 10);
            stream.Write(payload, 0, payload.Length);
        }
    }
}
