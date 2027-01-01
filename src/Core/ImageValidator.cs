using System;

namespace EasyCdMp3.Core
{
    public static class ImageValidator
    {
        public const int MaxImageBytes = 5 * 1024 * 1024;
        public const int MaxDimensionPx = 4096;

        public const string MimeJpeg = "image/jpeg";
        public const string MimePng = "image/png";

        private static readonly byte[] PngSignature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        public static ImageValidationResult Validate(byte[] data, string contentType)
        {
            if (data == null || data.Length == 0)
            {
                return ImageValidationResult.Fail("Image data is empty.");
            }

            if (data.Length > MaxImageBytes)
            {
                return ImageValidationResult.Fail("Image exceeds 5 MB limit.");
            }

            string detectedMime = DetectMimeByMagic(data);
            if (detectedMime == null)
            {
                return ImageValidationResult.Fail("Image magic bytes are neither JPEG nor PNG.");
            }

            if (!string.IsNullOrWhiteSpace(contentType))
            {
                string normalizedContentType = NormalizeMimeType(contentType);
                if (normalizedContentType == null)
                {
                    return ImageValidationResult.Fail("Unsupported Content-Type.");
                }
                if (!string.Equals(normalizedContentType, detectedMime, StringComparison.Ordinal))
                {
                    return ImageValidationResult.Fail("Content-Type does not match image magic bytes.");
                }
            }

            int width;
            int height;
            string reason;
            bool dimensionsOk;
            if (detectedMime == MimePng)
            {
                dimensionsOk = TryReadPngDimensions(data, out width, out height, out reason);
            }
            else
            {
                dimensionsOk = TryReadJpegDimensions(data, out width, out height, out reason);
            }

            if (!dimensionsOk)
            {
                return ImageValidationResult.Fail(reason);
            }

            if (width <= 0 || height <= 0 || width > MaxDimensionPx || height > MaxDimensionPx)
            {
                return ImageValidationResult.Fail("Image dimensions out of allowed range (1..4096).");
            }

            return ImageValidationResult.Ok(detectedMime, width, height);
        }

        private static string DetectMimeByMagic(byte[] data)
        {
            if (data.Length >= PngSignature.Length)
            {
                bool isPng = true;
                for (int i = 0; i < PngSignature.Length; i++)
                {
                    if (data[i] != PngSignature[i])
                    {
                        isPng = false;
                        break;
                    }
                }
                if (isPng)
                {
                    return MimePng;
                }
            }

            if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            {
                return MimeJpeg;
            }

            return null;
        }

        private static string NormalizeMimeType(string contentType)
        {
            int semi = contentType.IndexOf(';');
            string mainType = (semi >= 0 ? contentType.Substring(0, semi) : contentType).Trim().ToLowerInvariant();
            if (mainType == "image/jpeg" || mainType == "image/jpg")
            {
                return MimeJpeg;
            }
            if (mainType == "image/png")
            {
                return MimePng;
            }
            return null;
        }

        private static bool TryReadPngDimensions(byte[] data, out int width, out int height, out string reason)
        {
            width = 0;
            height = 0;
            reason = null;

            // PNG署名(8) + 長さ(4) + "IHDR"(4) + IHDR本体(13) + CRC(4) = 33 バイト必須
            if (data.Length < 33)
            {
                reason = "PNG IHDR header is truncated.";
                return false;
            }

            uint ihdrLength = ReadUInt32Be(data, 8);
            if (ihdrLength != 13u)
            {
                reason = "Invalid PNG IHDR chunk length.";
                return false;
            }

            if (data[12] != (byte)'I' || data[13] != (byte)'H' || data[14] != (byte)'D' || data[15] != (byte)'R')
            {
                reason = "Missing PNG IHDR chunk.";
                return false;
            }

            uint w = ReadUInt32Be(data, 16);
            uint h = ReadUInt32Be(data, 20);
            if (w == 0 || h == 0 || w > MaxDimensionPx || h > MaxDimensionPx)
            {
                reason = "PNG dimensions out of allowed range (1..4096).";
                return false;
            }

            width = (int)w;
            height = (int)h;
            return true;
        }

        private static bool TryReadJpegDimensions(byte[] data, out int width, out int height, out string reason)
        {
            width = 0;
            height = 0;
            reason = null;

            if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            {
                reason = "JPEG SOI header missing.";
                return false;
            }

            int pos = 2;
            while (pos < data.Length)
            {
                if (data[pos] != 0xFF)
                {
                    reason = "Invalid JPEG marker alignment.";
                    return false;
                }

                // 連続 0xFF フィルバイトをスキップ
                while (pos < data.Length && data[pos] == 0xFF)
                {
                    pos++;
                }

                if (pos >= data.Length)
                {
                    reason = "Truncated JPEG marker.";
                    return false;
                }

                byte marker = data[pos++];

                // スタッフィング(0x00), TEM(0x01), RST0..RST7(0xD0..0xD7), SOI(0xD8) は長さなし
                if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8))
                {
                    continue;
                }

                // EOI / SOS 到達前に SOF が見つからなかった場合
                if (marker == 0xD9 || marker == 0xDA)
                {
                    reason = "JPEG SOF marker missing before image data.";
                    return false;
                }

                if (pos + 2 > data.Length)
                {
                    reason = "Truncated JPEG segment length.";
                    return false;
                }

                int segLength = (data[pos] << 8) | data[pos + 1];
                if (segLength < 2 || pos + segLength > data.Length)
                {
                    reason = "Invalid or truncated JPEG segment.";
                    return false;
                }

                if (IsJpegSofMarker(marker))
                {
                    // length(2) + precision(1) + height(2) + width(2) + components(1) = 8 バイト以上必須
                    if (segLength < 8 || pos + 7 > data.Length)
                    {
                        reason = "Truncated JPEG SOF segment.";
                        return false;
                    }

                    int h = (data[pos + 3] << 8) | data[pos + 4];
                    int w = (data[pos + 5] << 8) | data[pos + 6];
                    if (w <= 0 || h <= 0 || w > MaxDimensionPx || h > MaxDimensionPx)
                    {
                        reason = "JPEG dimensions out of allowed range (1..4096).";
                        return false;
                    }

                    width = w;
                    height = h;
                    return true;
                }

                pos += segLength;
            }

            reason = "JPEG SOF marker not found.";
            return false;
        }

        private static bool IsJpegSofMarker(byte marker)
        {
            return marker == 0xC0
                || marker == 0xC1
                || marker == 0xC2
                || marker == 0xC3
                || marker == 0xC5
                || marker == 0xC6
                || marker == 0xC7
                || marker == 0xC9
                || marker == 0xCA
                || marker == 0xCB
                || marker == 0xCD
                || marker == 0xCE
                || marker == 0xCF;
        }

        private static uint ReadUInt32Be(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24)
                | ((uint)data[offset + 1] << 16)
                | ((uint)data[offset + 2] << 8)
                | (uint)data[offset + 3];
        }
    }
}
