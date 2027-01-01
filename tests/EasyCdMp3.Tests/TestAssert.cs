using System;
using System.IO;
using System.Text;

namespace EasyCdMp3.Tests
{
    public sealed class TestFailureException : Exception
    {
        public TestFailureException(string message)
            : base(message)
        {
        }
    }

    public static class TestAssert
    {
        public static void True(bool condition, string message)
        {
            if (!condition)
            {
                throw new TestFailureException("Expected true: " + (message ?? string.Empty));
            }
        }

        public static void False(bool condition, string message)
        {
            if (condition)
            {
                throw new TestFailureException("Expected false: " + (message ?? string.Empty));
            }
        }

        public static void Equal<T>(T expected, T actual, string message)
        {
            bool eq = object.Equals(expected, actual);
            if (!eq)
            {
                throw new TestFailureException(
                    string.Format(
                        "{0} (expected: <{1}>, actual: <{2}>)",
                        message ?? "Assertion failed",
                        expected == null ? "null" : expected.ToString(),
                        actual == null ? "null" : actual.ToString()));
            }
        }

        public static void NotNull(object value, string message)
        {
            if (value == null)
            {
                throw new TestFailureException("Expected non-null: " + (message ?? string.Empty));
            }
        }

        public static void Null(object value, string message)
        {
            if (value != null)
            {
                throw new TestFailureException("Expected null: " + (message ?? string.Empty));
            }
        }

        public static void BytesEqual(byte[] expected, byte[] actual, string message)
        {
            if (expected == null && actual == null)
            {
                return;
            }
            if (expected == null || actual == null)
            {
                throw new TestFailureException((message ?? "BytesEqual") + " (one array is null)");
            }
            if (expected.Length != actual.Length)
            {
                throw new TestFailureException(
                    string.Format("{0} (length expected={1}, actual={2})", message ?? "BytesEqual", expected.Length, actual.Length));
            }
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    throw new TestFailureException(
                        string.Format("{0} (diff at index {1}: expected=0x{2:X2}, actual=0x{3:X2})", message ?? "BytesEqual", i, expected[i], actual[i]));
                }
            }
        }

        public static void Contains(string haystack, string needle, string message)
        {
            if (haystack == null || haystack.IndexOf(needle, StringComparison.Ordinal) < 0)
            {
                throw new TestFailureException(
                    string.Format("{0} (expected substring <{1}> in <{2}>)", message ?? "Contains", needle, haystack ?? "null"));
            }
        }

        public static void DoesNotContain(string haystack, string needle, string message)
        {
            if (haystack != null && haystack.IndexOf(needle, StringComparison.Ordinal) >= 0)
            {
                throw new TestFailureException(
                    string.Format("{0} (unexpected substring <{1}> in <{2}>)", message ?? "DoesNotContain", needle, haystack));
            }
        }

        public static T Throws<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (T ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new TestFailureException(
                    string.Format("{0} (expected exception {1}, got {2}: {3})", message ?? "Throws", typeof(T).Name, ex.GetType().Name, ex.Message));
            }
            throw new TestFailureException(string.Format("{0} (expected exception {1}, but none was thrown)", message ?? "Throws", typeof(T).Name));
        }

        public static EasyCdMp3.Core.AppException ThrowsAppError(Action action, EasyCdMp3.Core.AppErrorCode expectedCode, string message)
        {
            EasyCdMp3.Core.AppException ex = Throws<EasyCdMp3.Core.AppException>(action, message);
            Equal(expectedCode, ex.ErrorCode, (message ?? "ThrowsAppError") + " errorCode");
            return ex;
        }
    }

    public sealed class TempDirectoryScope : IDisposable
    {
        public string Path { get; private set; }

        public TempDirectoryScope(string prefix)
        {
            string baseTemp = System.IO.Path.GetTempPath();
            string name = (string.IsNullOrEmpty(prefix) ? "easycdmp3_test_" : prefix) + Guid.NewGuid().ToString("N");
            Path = System.IO.Path.Combine(baseTemp, name);
            Directory.CreateDirectory(Path);
        }

        public string GetSubPath(params string[] parts)
        {
            string current = Path;
            for (int i = 0; i < parts.Length; i++)
            {
                current = System.IO.Path.Combine(current, parts[i]);
            }
            return current;
        }

        public void Dispose()
        {
            if (string.IsNullOrEmpty(Path) || !Directory.Exists(Path))
            {
                return;
            }

            try
            {
                ClearReadOnlyRecursive(Path);
                Directory.Delete(Path, true);
            }
            catch (Exception)
            {
            }
        }

        private static void ClearReadOnlyRecursive(string dir)
        {
            try
            {
                FileAttributes dirAttrs = File.GetAttributes(dir);
                if ((dirAttrs & FileAttributes.ReparsePoint) != 0)
                {
                    return;
                }
                if ((dirAttrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(dir, dirAttrs & ~FileAttributes.ReadOnly);
                }

                string[] files = Directory.GetFiles(dir);
                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        FileAttributes fa = File.GetAttributes(files[i]);
                        if ((fa & FileAttributes.ReadOnly) != 0)
                        {
                            File.SetAttributes(files[i], fa & ~FileAttributes.ReadOnly);
                        }
                    }
                    catch (Exception)
                    {
                    }
                }

                string[] subDirs = Directory.GetDirectories(dir);
                for (int i = 0; i < subDirs.Length; i++)
                {
                    ClearReadOnlyRecursive(subDirs[i]);
                }
            }
            catch (Exception)
            {
            }
        }
    }

    public static class TestFixtures
    {
        public static byte[] CreateMinimalPng(int width, int height, int extraTrailingBytes)
        {
            int total = 33 + Math.Max(0, extraTrailingBytes);
            byte[] data = new byte[total];
            // PNG signature
            byte[] sig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            Buffer.BlockCopy(sig, 0, data, 0, 8);
            // IHDR length = 13
            WriteUInt32Be(data, 8, 13u);
            data[12] = (byte)'I';
            data[13] = (byte)'H';
            data[14] = (byte)'D';
            data[15] = (byte)'R';
            WriteUInt32Be(data, 16, (uint)width);
            WriteUInt32Be(data, 20, (uint)height);
            data[24] = 8; // bit depth
            data[25] = 2; // color type RGB
            return data;
        }

        public static byte[] CreateMinimalJpeg(int width, int height, byte sofMarker, int extraTrailingBytes)
        {
            // SOI(2) + SOF(2 + 2 + 1 + 2 + 2 + 1 = 10) + EOI(2) = 14
            int total = 14 + Math.Max(0, extraTrailingBytes);
            byte[] data = new byte[total];
            data[0] = 0xFF;
            data[1] = 0xD8;
            data[2] = 0xFF;
            data[3] = sofMarker;
            data[4] = 0x00;
            data[5] = 0x08; // segment length 8
            data[6] = 8;    // precision
            data[7] = (byte)((height >> 8) & 0xFF);
            data[8] = (byte)(height & 0xFF);
            data[9] = (byte)((width >> 8) & 0xFF);
            data[10] = (byte)(width & 0xFF);
            data[11] = 1;   // components
            data[total - 2] = 0xFF;
            data[total - 1] = 0xD9;
            return data;
        }

        public static void WriteUInt32Be(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)((value >> 24) & 0xFF);
            data[offset + 1] = (byte)((value >> 16) & 0xFF);
            data[offset + 2] = (byte)((value >> 8) & 0xFF);
            data[offset + 3] = (byte)(value & 0xFF);
        }

        public static string FindRepositoryRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 10 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "start.bat"))
                    && Directory.Exists(Path.Combine(dir, "src")))
                {
                    return dir;
                }
                DirectoryInfo parent = Directory.GetParent(dir);
                dir = (parent != null) ? parent.FullName : null;
            }
            throw new TestFailureException("Could not locate repository root from " + AppDomain.CurrentDomain.BaseDirectory);
        }

        public static byte[] CreateSyncsafeHeader(byte majorVersion, byte flags, int bodySize)
        {
            byte[] header = new byte[10];
            header[0] = (byte)'I';
            header[1] = (byte)'D';
            header[2] = (byte)'3';
            header[3] = majorVersion;
            header[4] = 0;
            header[5] = flags;
            header[6] = (byte)((bodySize >> 21) & 0x7F);
            header[7] = (byte)((bodySize >> 14) & 0x7F);
            header[8] = (byte)((bodySize >> 7) & 0x7F);
            header[9] = (byte)(bodySize & 0x7F);
            return header;
        }

        public static byte[] CreateId3Frame(string frameId, byte[] payload, bool syncsafeSize)
        {
            byte[] result = new byte[10 + payload.Length];
            byte[] idBytes = Encoding.ASCII.GetBytes(frameId);
            Buffer.BlockCopy(idBytes, 0, result, 0, 4);
            if (syncsafeSize)
            {
                result[4] = (byte)((payload.Length >> 21) & 0x7F);
                result[5] = (byte)((payload.Length >> 14) & 0x7F);
                result[6] = (byte)((payload.Length >> 7) & 0x7F);
                result[7] = (byte)(payload.Length & 0x7F);
            }
            else
            {
                WriteUInt32Be(result, 4, (uint)payload.Length);
            }
            Buffer.BlockCopy(payload, 0, result, 10, payload.Length);
            return result;
        }
    }
}
