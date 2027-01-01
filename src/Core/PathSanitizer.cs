using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace EasyCdMp3.Core
{
    public static class PathSanitizer
    {
        public const int MaxAlbumNameLength = 64;
        public const int MaxTrackNameLength = 100;
        public const string DefaultAlbumFallback = "album";
        public const string DefaultTrackFallback = "track";

        private static readonly HashSet<string> ReservedDeviceNames = CreateReservedDeviceNames();

        private static HashSet<string> CreateReservedDeviceNames()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names.Add("CON");
            names.Add("PRN");
            names.Add("AUX");
            names.Add("NUL");
            names.Add("CONIN$");
            names.Add("CONOUT$");
            for (int i = 0; i <= 9; i++)
            {
                names.Add("COM" + i.ToString());
                names.Add("LPT" + i.ToString());
            }
            return names;
        }

        public static string SanitizeAlbumName(string rawName)
        {
            return SanitizeCore(rawName, MaxAlbumNameLength, DefaultAlbumFallback);
        }

        public static string SanitizeTrackName(string rawName)
        {
            return SanitizeCore(rawName, MaxTrackNameLength, DefaultTrackFallback);
        }

        public static string SanitizeSegment(string rawName, int maxLength, string fallback)
        {
            return SanitizeCore(rawName, maxLength, fallback);
        }

        private static string SanitizeCore(string rawName, int maxLength, string fallback)
        {
            if (maxLength < 1)
            {
                throw new ArgumentOutOfRangeException("maxLength");
            }

            string safeFallback = string.IsNullOrEmpty(fallback) ? DefaultTrackFallback : fallback;

            // ① null / 空白は空文字扱い（後段でフォールバック）
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return ApplyFallbackIfEmptyOrDots(string.Empty, safeFallback, maxLength);
            }

            // ② 禁止文字を '_' へ置換、制御文字・BiDi 制御文字を除去
            StringBuilder sb = new StringBuilder(rawName.Length);
            for (int i = 0; i < rawName.Length; i++)
            {
                char ch = rawName[i];
                if (IsControlOrBiDiChar(ch))
                {
                    continue;
                }

                if (IsForbiddenFileNameChar(ch))
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(ch);
                }
            }

            string value = sb.ToString();

            // ③ 長さ切り詰め（サロゲートペア分断回避）
            value = TruncateRespectingSurrogates(value, maxLength);

            // ④ 末尾ドット・スペース除去、先頭スペース除去
            value = value.TrimEnd('.', ' ').TrimStart(' ');

            // ⑤ 最初の '.' より前かつ TrimEnd(' ') 済で予約名判定
            // ⑥ 一致時は先頭に '_' を付与
            if (IsReservedDeviceName(value))
            {
                value = "_" + value;
            }

            // ⑦ 再長さ確認（超過時はサロゲートペア非分断で再切詰・再トリム・予約名再判定）
            if (value.Length > maxLength)
            {
                value = TruncateRespectingSurrogates(value, maxLength);
                value = value.TrimEnd('.', ' ').TrimStart(' ');
                if (IsReservedDeviceName(value))
                {
                    value = "_" + value;
                    if (value.Length > maxLength)
                    {
                        value = TruncateRespectingSurrogates(value, maxLength);
                        value = value.TrimEnd('.', ' ').TrimStart(' ');
                    }
                }
            }

            // ⑧ 空文字 / '.' / '..' はフォールバック
            return ApplyFallbackIfEmptyOrDots(value, safeFallback, maxLength);
        }

        private static string ApplyFallbackIfEmptyOrDots(string value, string fallback, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value == "." || value == "..")
            {
                string trimmedFallback = TruncateRespectingSurrogates(fallback, maxLength);
                if (string.IsNullOrEmpty(trimmedFallback))
                {
                    return "t";
                }
                return trimmedFallback;
            }
            return value;
        }

        public static bool IsReservedDeviceName(string segment)
        {
            if (string.IsNullOrEmpty(segment))
            {
                return false;
            }

            int dotIndex = segment.IndexOf('.');
            string stem = (dotIndex >= 0) ? segment.Substring(0, dotIndex) : segment;
            stem = stem.TrimEnd(' ');
            if (stem.Length == 0)
            {
                return false;
            }

            return ReservedDeviceNames.Contains(stem);
        }

        public static string TruncateRespectingSurrogates(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || maxLength <= 0)
            {
                return string.Empty;
            }

            if (value.Length <= maxLength)
            {
                return value;
            }

            int cut = maxLength;
            // 切断位置直前が上位サロゲートならペア分断を避けるため 1 文字手前で切る
            if (cut > 0 && char.IsHighSurrogate(value[cut - 1]))
            {
                cut--;
            }

            return value.Substring(0, cut);
        }

        public static bool IsForbiddenFileNameChar(char ch)
        {
            return ch == '\\'
                || ch == '/'
                || ch == ':'
                || ch == '*'
                || ch == '?'
                || ch == '"'
                || ch == '<'
                || ch == '>'
                || ch == '|';
        }

        public static bool IsControlOrBiDiChar(char ch)
        {
            if (ch <= 0x1F || ch == 0x7F)
            {
                return true;
            }

            // BiDi 制御文字（LRM/RLM/LRE/RLE/PDF/LRO/RLO/LRI/RLI/FSI/PDI および ALM）
            if (ch == '\u061C'
                || ch == '\u200E'
                || ch == '\u200F'
                || (ch >= '\u202A' && ch <= '\u202E')
                || (ch >= '\u2066' && ch <= '\u2069'))
            {
                return true;
            }

            return false;
        }

        public static bool ContainsControlOrNullChar(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch <= 0x1F || ch == 0x7F)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsInsideBaseDirectory(string baseDirectory, string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(candidatePath))
            {
                return false;
            }

            if (ContainsControlOrNullChar(baseDirectory) || ContainsControlOrNullChar(candidatePath))
            {
                return false;
            }

            string normalizedBase;
            string normalizedCandidate;
            if (!TryNormalizeForBoundaryComparison(baseDirectory, out normalizedBase)
                || !TryNormalizeForBoundaryComparison(candidatePath, out normalizedCandidate))
            {
                return false;
            }

            string basePrefix = normalizedBase.TrimEnd('\\', '/') + "\\";
            if (normalizedCandidate.Length <= basePrefix.Length)
            {
                return false;
            }

            return normalizedCandidate.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static void EnsureInsideBaseDirectory(string baseDirectory, string candidatePath)
        {
            if (!IsInsideBaseDirectory(baseDirectory, candidatePath))
            {
                throw new AppException(
                    AppErrorCode.OutputPathInvalid,
                    "Base directory boundary check failed.");
            }
        }

        public static bool IsAbsolutePathLike(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || ContainsControlOrNullChar(path))
            {
                return false;
            }

            if (IsWindowsDriveAbsolutePath(path))
            {
                return true;
            }

            // Windows 実行時の UNC や Unix ルート判定
            if (path.StartsWith("\\\\", StringComparison.Ordinal))
            {
                return true;
            }

            if (Path.DirectorySeparatorChar == '/' && path.StartsWith("/", StringComparison.Ordinal))
            {
                return true;
            }

            return false;
        }

        public static bool IsWindowsDriveAbsolutePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 3)
            {
                return false;
            }

            char drive = path[0];
            bool isAsciiLetter = (drive >= 'A' && drive <= 'Z') || (drive >= 'a' && drive <= 'z');
            return isAsciiLetter && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
        }

        private static bool TryNormalizeForBoundaryComparison(string path, out string normalized)
        {
            normalized = null;
            try
            {
                // Linux 上で Windows ドライブ形式パス（例: C:\Music）を検証する場合の正規化対応
                if (Path.DirectorySeparatorChar == '/' && IsWindowsDriveAbsolutePath(path))
                {
                    return TryNormalizeWindowsDrivePath(path, out normalized);
                }

                string full = Path.GetFullPath(path);
                normalized = full.Replace('/', '\\');
                return !string.IsNullOrEmpty(normalized);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryNormalizeWindowsDrivePath(string path, out string normalized)
        {
            normalized = null;
            char drive = char.ToUpperInvariant(path[0]);
            string rest = path.Substring(3).Replace('/', '\\');
            string[] parts = rest.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> stack = new List<string>();

            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part == ".")
                {
                    continue;
                }
                if (part == "..")
                {
                    if (stack.Count > 0)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }
                    continue;
                }
                stack.Add(part);
            }

            if (stack.Count == 0)
            {
                normalized = drive + ":\\";
            }
            else
            {
                normalized = drive + ":\\" + string.Join("\\", stack.ToArray());
            }
            return true;
        }
    }
}
