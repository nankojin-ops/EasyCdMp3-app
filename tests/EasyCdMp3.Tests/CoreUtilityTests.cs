using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using EasyCdMp3.Core;

namespace EasyCdMp3.Tests
{
    public static class QualityPresetTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("QualityPreset: TST-062 既定192kbps・許可値と不正値拒否", TestDefaultsAndValidation));
            tests.Add(new TestCaseEntry("QualityPreset: 256kbps・Mono対応・表示名確認", TestPresetConversions));
        }

        private static void TestDefaultsAndValidation()
        {
            AudioQuality def = AudioQuality.CreateDefault();
            TestAssert.Equal(192, def.BitrateKbps, "default bitrate");
            TestAssert.Equal(2, def.Channels, "default channels");
            TestAssert.Equal(44100, def.PreferredSampleRate, "default sample rate");

            TestAssert.True(QualityPresets.IsValidBitrate(128), "128 valid");
            TestAssert.True(QualityPresets.IsValidBitrate(192), "192 valid");
            TestAssert.True(QualityPresets.IsValidBitrate(256), "256 valid");
            TestAssert.True(QualityPresets.IsValidBitrate(320), "320 valid");

            TestAssert.False(QualityPresets.IsValidBitrate(0), "0 invalid");
            TestAssert.False(QualityPresets.IsValidBitrate(-128), "-128 invalid");
            TestAssert.False(QualityPresets.IsValidBitrate(96), "96 invalid");
            TestAssert.False(QualityPresets.IsValidBitrate(193), "193 invalid");
            TestAssert.False(QualityPresets.IsValidBitrate(512), "512 invalid");

            TestAssert.True(QualityPresets.IsValidChannels(1), "1ch valid");
            TestAssert.True(QualityPresets.IsValidChannels(2), "2ch valid");
            TestAssert.False(QualityPresets.IsValidChannels(0), "0ch invalid");
            TestAssert.False(QualityPresets.IsValidChannels(3), "3ch invalid");
        }

        private static void TestPresetConversions()
        {
            AudioQuality q = QualityPresets.ToAudioQuality(QualityPreset.High256Kbps, AudioChannelMode.Mono);
            TestAssert.Equal(256, q.BitrateKbps, "256kbps");
            TestAssert.Equal(1, q.Channels, "mono");
            TestAssert.Contains(QualityPresets.GetDisplayName(QualityPreset.Standard192Kbps), "192", "display name contains 192");

            AudioQuality norm = QualityPresets.NormalizeOrDefault(new AudioQuality(999, 9, 12345));
            TestAssert.Equal(192, norm.BitrateKbps, "fallback bitrate");
            TestAssert.Equal(2, norm.Channels, "fallback channels");
            TestAssert.Equal(44100, norm.PreferredSampleRate, "fallback sample rate");
        }
    }

    public static class ErrorCatalogTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("ErrorCatalog: TST-115/116/117/118 全エラーコード日本語化とスタックトレース非露出", TestAllCodesLocalizedAndClean));
        }

        private static void TestAllCodesLocalizedAndClean()
        {
            Array values = Enum.GetValues(typeof(AppErrorCode));
            for (int i = 0; i < values.Length; i++)
            {
                AppErrorCode code = (AppErrorCode)values.GetValue(i);
                AppErrorInfo info = ErrorCatalog.Get(code);
                TestAssert.True(!string.IsNullOrWhiteSpace(info.Title), "Title empty for " + code);
                TestAssert.True(!string.IsNullOrWhiteSpace(info.Message), "Message empty for " + code);

                string formatted = ErrorCatalog.FormatUserMessage(code);
                TestAssert.DoesNotContain(formatted, "StackTrace", "No StackTrace for " + code);
                TestAssert.DoesNotContain(formatted, ".cs:line", "No source line for " + code);
                TestAssert.DoesNotContain(formatted, "System.IO.", "No raw exception type for " + code);
                TestAssert.DoesNotContain(formatted, "0x8007", "No raw HRESULT for " + code);
                TestAssert.DoesNotContain(formatted, " at ", "No stack frame text for " + code);
            }

            string mfMsg = ErrorCatalog.FormatUserMessage(AppErrorCode.MediaFoundationMp3Unavailable);
            TestAssert.Contains(mfMsg, "Media Feature Pack", "MF guidance");
            string diskMsg = ErrorCatalog.FormatUserMessage(AppErrorCode.DiskFull);
            TestAssert.Contains(diskMsg, "空き容量", "DiskFull guidance");
            string pathMsg = ErrorCatalog.FormatUserMessage(AppErrorCode.OutputPathTooLong);
            TestAssert.Contains(pathMsg, "階層", "OutputPathTooLong guidance");
        }
    }

    public static class PathSanitizerTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("PathSanitizer: TST-106 禁止文字・制御文字・BiDi制御文字除去", TestForbiddenControlAndBiDi));
            tests.Add(new TestCaseEntry("PathSanitizer: TST-107 長さ切詰(64/100)とサロゲートペア非分断", TestLengthAndSurrogatePairs));
            tests.Add(new TestCaseEntry("PathSanitizer: TST-108 末尾ドット・スペース除去と切詰後露出対応", TestTrailingDotsAndSpaces));
            tests.Add(new TestCaseEntry("PathSanitizer: TST-109/110 予約デバイス名(COM0/LPT0/CONIN$含む)と非該当通常名", TestReservedNames));
            tests.Add(new TestCaseEntry("PathSanitizer: TST-111/112 厳密8段階順序攻撃・空/ドット/トラバーサル/ADS", TestOrderAndTraversal));
            tests.Add(new TestCaseEntry("PathSanitizer: TST-113/114 ベース境界検証(兄弟プレフィックス・C:\\ルート)", TestBaseDirectoryBoundary));
        }

        private static void TestForbiddenControlAndBiDi()
        {
            string input = "a<b>c:d\"e/f\\g|h?i*j\x00\x1F\x7F\u202E\u200E\u200F\u202A\u2066\u2069ok";
            string result = PathSanitizer.SanitizeTrackName(input);
            TestAssert.DoesNotContain(result, "<", "no <");
            TestAssert.DoesNotContain(result, ">", "no >");
            TestAssert.DoesNotContain(result, ":", "no :");
            TestAssert.DoesNotContain(result, "\"", "no quote");
            TestAssert.DoesNotContain(result, "/", "no /");
            TestAssert.DoesNotContain(result, "\\", "no \\");
            TestAssert.DoesNotContain(result, "|", "no |");
            TestAssert.DoesNotContain(result, "?", "no ?");
            TestAssert.DoesNotContain(result, "*", "no *");
            TestAssert.DoesNotContain(result, "\u202E", "no RTLO");
            TestAssert.DoesNotContain(result, "\u200E", "no LRM");
            TestAssert.DoesNotContain(result, "\u2066", "no LRI");
            TestAssert.DoesNotContain(result, "\x00", "no NUL");
            TestAssert.Contains(result, "ok", "valid chars preserved");
        }

        private static void TestLengthAndSurrogatePairs()
        {
            string longAlbum = new string('A', 63) + "\uD83D\uDE00" + "Z";
            string alb = PathSanitizer.SanitizeAlbumName(longAlbum);
            TestAssert.Equal(63, alb.Length, "album surrogate pair not split at 64");
            TestAssert.False(char.IsHighSurrogate(alb[alb.Length - 1]), "no dangling high surrogate");

            string longTrack = new string('あ', 99) + "\uD83C\uDFB5" + "尾";
            string tr = PathSanitizer.SanitizeTrackName(longTrack);
            TestAssert.Equal(99, tr.Length, "track surrogate pair not split at 100");
            TestAssert.False(char.IsHighSurrogate(tr[tr.Length - 1]), "no dangling high surrogate");

            TestAssert.Equal(64, PathSanitizer.SanitizeAlbumName(new string('X', 200)).Length, "album max 64");
            TestAssert.Equal(100, PathSanitizer.SanitizeTrackName(new string('Y', 500)).Length, "track max 100");
        }

        private static void TestTrailingDotsAndSpaces()
        {
            TestAssert.Equal("song", PathSanitizer.SanitizeTrackName("song..."), "trailing dots");
            TestAssert.Equal("song", PathSanitizer.SanitizeTrackName("song   "), "trailing spaces");
            TestAssert.Equal("song", PathSanitizer.SanitizeTrackName("  song. . "), "leading/trailing mixed");
            string exposed = new string('a', 99) + "..";
            string sanitized = PathSanitizer.SanitizeTrackName(exposed);
            TestAssert.False(sanitized.EndsWith("."), "no trailing dot after truncate");
            TestAssert.Equal(99, sanitized.Length, "length 99 after dot trim");
        }

        private static void TestReservedNames()
        {
            string[] reserved = new string[]
            {
                "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
                "COM0", "COM1", "COM9", "LPT0", "LPT1", "LPT9",
                "CON.a", "NUL.mp3", "con .txt", "LPT9.a.b"
            };
            for (int i = 0; i < reserved.Length; i++)
            {
                string res = PathSanitizer.SanitizeTrackName(reserved[i]);
                TestAssert.True(res.StartsWith("_"), "Reserved must be prefixed with _: " + reserved[i] + " -> " + res);
            }

            string[] normal = new string[] { "console", "print", "auxiliary", "null_track", "comic", "LPT10", "myCON" };
            for (int i = 0; i < normal.Length; i++)
            {
                TestAssert.Equal(normal[i], PathSanitizer.SanitizeTrackName(normal[i]), "Non-reserved unchanged: " + normal[i]);
            }
        }

        private static void TestOrderAndTraversal()
        {
            TestAssert.Equal("track", PathSanitizer.SanitizeTrackName(""), "empty track fallback");
            TestAssert.Equal("album", PathSanitizer.SanitizeAlbumName("   "), "whitespace album fallback");
            TestAssert.Equal("track", PathSanitizer.SanitizeTrackName("."), "single dot fallback");
            TestAssert.Equal("album", PathSanitizer.SanitizeAlbumName(".."), "double dot fallback");
            TestAssert.Equal("track", PathSanitizer.SanitizeTrackName("..."), "triple dot fallback");
            TestAssert.Equal("C_O_N", PathSanitizer.SanitizeTrackName("C*O*N"), "forbidden replaced with underscore");
            TestAssert.Equal("___", PathSanitizer.SanitizeTrackName("<>:"), "forbidden chars replaced");
            TestAssert.Equal("foo_stream", PathSanitizer.SanitizeTrackName("foo:stream"), "ADS colon sanitized");
            TestAssert.DoesNotContain(PathSanitizer.SanitizeTrackName("..\\..\\Windows\\System32\\cmd"), "\\", "traversal slash removed");
        }

        private static void TestBaseDirectoryBoundary()
        {
            TestAssert.True(PathSanitizer.IsInsideBaseDirectory(@"C:\Music", @"C:\Music\album\song.mp3"), "inside C:\\Music");
            TestAssert.False(PathSanitizer.IsInsideBaseDirectory(@"C:\Music", @"C:\MusicEvil\song.mp3"), "sibling prefix attack blocked");
            TestAssert.False(PathSanitizer.IsInsideBaseDirectory(@"C:\Music", @"C:\Windows\a.mp3"), "outside blocked");
            TestAssert.False(PathSanitizer.IsInsideBaseDirectory(@"C:\Music", @"C:\Music"), "base itself rejected");
            TestAssert.False(PathSanitizer.IsInsideBaseDirectory(@"C:\Music", @"C:\Music\..\MusicEvil\a.mp3"), "parent traversal blocked");

            TestAssert.True(PathSanitizer.IsInsideBaseDirectory(@"C:\", @"C:\album\song.mp3"), "drive root allows child");
            TestAssert.False(PathSanitizer.IsInsideBaseDirectory(@"C:\", @"D:\album\song.mp3"), "different drive blocked");
            TestAssert.False(PathSanitizer.IsInsideBaseDirectory(@"C:\", @"C:\"), "drive root itself rejected");
            TestAssert.False(PathSanitizer.IsInsideBaseDirectory("/tmp/base", "/tmp/base2/a.mp3"), "unix sibling prefix blocked");
            TestAssert.True(PathSanitizer.IsInsideBaseDirectory("/tmp/base", "/tmp/base/a.mp3"), "unix child allowed");
        }
    }

    public static class OutputPathResolverTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("OutputPathResolver: TST-063/064 重複回避連番と9999上限", TestDuplicateNumberingAndLimit));
            tests.Add(new TestCaseEntry("OutputPathResolver: TST-066 パス長事前検証境界(<255)", TestPathLengthBudgetBoundary));
        }

        private static void TestDuplicateNumberingAndLimit()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("resolver_"))
            {
                FakeFileSystem fs = new FakeFileSystem();
                string p0 = OutputPathResolver.ResolveConversionOutputPath(fs, tmp.Path, "曲名.wav", out stringDummyParent, out stringDummyBase);
                TestAssert.Equal(Path.Combine(tmp.Path, "曲名.mp3"), p0, "first candidate");

                File.WriteAllBytes(p0, new byte[] { 1 });
                string p1 = OutputPathResolver.FindFirstAvailableCandidate(fs, tmp.Path, "曲名");
                TestAssert.Equal(Path.Combine(tmp.Path, "曲名 (1).mp3"), p1, "second candidate");

                File.WriteAllBytes(p1, new byte[] { 1 });
                string p2 = OutputPathResolver.FindFirstAvailableCandidate(fs, tmp.Path, "曲名");
                TestAssert.Equal(Path.Combine(tmp.Path, "曲名 (2).mp3"), p2, "third candidate");

                // 0..9998 存在で (9999) 返却
                for (int i = 0; i <= 9998; i++)
                {
                    fs.VirtualExistingFiles.Add(OutputPathResolver.BuildCandidatePath(tmp.Path, "limit", i));
                }
                string p9999 = OutputPathResolver.FindFirstAvailableCandidate(fs, tmp.Path, "limit");
                TestAssert.True(p9999.EndsWith("limit (9999).mp3", StringComparison.Ordinal), "9999 candidate");

                fs.VirtualExistingFiles.Add(p9999);
                TestAssert.ThrowsAppError(
                    delegate() { OutputPathResolver.FindFirstAvailableCandidate(fs, tmp.Path, "limit"); },
                    AppErrorCode.OutputFileCollision,
                    "exhausted 9999");
            }
        }

        private static string stringDummyParent;
        private static string stringDummyBase;

        private static void TestPathLengthBudgetBoundary()
        {
            // trimmedParent.Length + 1 + 22 + 7 < 255 => trimmedParent.Length <= 224
            string okDir = new string('d', 224);
            OutputPathResolver.ValidatePathLengthBudget(okDir, 10);

            string ngDir = new string('d', 225);
            TestAssert.ThrowsAppError(
                delegate() { OutputPathResolver.ValidatePathLengthBudget(ngDir, 10); },
                AppErrorCode.OutputPathTooLong,
                "parent length 225 exceeds temp budget");

            // baseNameLength=100 => 100+4+7 = 111 => parent <= 142
            OutputPathResolver.ValidatePathLengthBudget(new string('d', 142), 100);
            TestAssert.ThrowsAppError(
                delegate() { OutputPathResolver.ValidatePathLengthBudget(new string('d', 143), 100); },
                AppErrorCode.OutputPathTooLong,
                "final budget exceeded at 143 + 1 + 111 = 255");
        }
    }

    public static class AtomicFileWriterTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("AtomicFileWriter: TST-065 22文字短縮一時名100回生成衝突なし", TestTempFileNameFormat));
            tests.Add(new TestCaseEntry("AtomicFileWriter: TST-067 8スレッド同時コミット上書きゼロ", TestConcurrentCommits));
            tests.Add(new TestCaseEntry("AtomicFileWriter: TST-068 HResult 0x800700B7/0x80070050 のみリトライ", TestCollisionHResultRetries));
            tests.Add(new TestCaseEntry("AtomicFileWriter: TST-069 非対象IOException即時再スローと一時削除", TestNonCollisionIoExceptionNoRetry));
            tests.Add(new TestCaseEntry("AtomicFileWriter: CR-001 ClassifyIoErrorCodeによるHResult分類", TestClassifyIoErrorCode));
            tests.Add(new TestCaseEntry("AtomicFileWriter: CR-002 SwitchActiveTempPath削除失敗時の追跡維持と再試行削除", TestSwitchActiveTempPathRetriesDeleteOnDisposeAndCommit));
        }

        private static void TestTempFileNameFormat()
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < 100; i++)
            {
                string t = AtomicFileWriter.CreateTempFileName('t');
                string g = AtomicFileWriter.CreateTempFileName('g');
                TestAssert.Equal(22, t.Length, "temp .t.mp3 length 22");
                TestAssert.Equal(22, g.Length, "temp .g.mp3 length 22");
                TestAssert.True(AtomicFileWriter.IsTempFileName(t), "matches pattern: " + t);
                TestAssert.True(AtomicFileWriter.IsTempFileName(g), "matches pattern: " + g);
                TestAssert.True(seen.Add(t), "unique t");
                TestAssert.True(seen.Add(g), "unique g");
            }
            TestAssert.False(AtomicFileWriter.IsTempFileName(".ec.abc.mp3"), "short not matched");
            TestAssert.False(AtomicFileWriter.IsTempFileName("song.t.mp3"), "normal not matched");
            TestAssert.False(AtomicFileWriter.IsTempFileName(".ec.012345abcdef.x.mp3"), "wrong suffix not matched");
        }

        private static void TestConcurrentCommits()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("atomic_conc_"))
            {
                object moveGate = new object();
                FakeFileSystem fs = new FakeFileSystem();
                fs.OnMoveFileExclusive = delegate(string src, string dst)
                {
                    // 非Windows(Linux)上ではFile.Moveの衝突HResultが0x800700B7ではないため、
                    // 本番WindowsのERROR_ALREADY_EXISTS契約と同一のHResultで排他競合を再現する
                    lock (moveGate)
                    {
                        if (File.Exists(dst))
                        {
                            throw new FakeIoExceptionWithHResult("already exists", AtomicFileWriter.ErrorAlreadyExistsHResult);
                        }
                        File.Move(src, dst);
                        return true;
                    }
                };
                Task<string>[] tasks = new Task<string>[8];
                for (int i = 0; i < 8; i++)
                {
                    int id = i;
                    tasks[i] = Task.Run(delegate()
                    {
                        using (AtomicFileWriter writer = new AtomicFileWriter(fs, tmp.Path, "dup", null))
                        {
                            string tempPath = writer.CreateEncodeTempPath();
                            File.WriteAllBytes(tempPath, Encoding.UTF8.GetBytes("PAYLOAD-" + id));
                            string candidate = OutputPathResolver.BuildCandidatePath(tmp.Path, "dup", 0);
                            return writer.Commit(candidate);
                        }
                    });
                }

                Task.WaitAll(tasks);

                string[] files = Directory.GetFiles(tmp.Path);
                TestAssert.Equal(8, files.Length, "all 8 files persisted without temp leftovers");
                HashSet<string> actualNames = new HashSet<string>(StringComparer.Ordinal);
                HashSet<string> payloads = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < files.Length; i++)
                {
                    string name = Path.GetFileName(files[i]);
                    TestAssert.False(AtomicFileWriter.IsTempFileName(name), "no temp leftover");
                    actualNames.Add(name);
                    payloads.Add(File.ReadAllText(files[i], Encoding.UTF8));
                }
                TestAssert.True(actualNames.Contains("dup.mp3"), "dup.mp3 exists");
                for (int i = 1; i <= 7; i++)
                {
                    TestAssert.True(actualNames.Contains("dup (" + i + ").mp3"), "dup (" + i + ").mp3 exists");
                }
                for (int i = 0; i < 8; i++)
                {
                    TestAssert.True(payloads.Contains("PAYLOAD-" + i), "payload present: " + i);
                }
            }
        }

        private static void TestCollisionHResultRetries()
        {
            int[] targetHResults = new int[]
            {
                AtomicFileWriter.ErrorAlreadyExistsHResult,
                AtomicFileWriter.ErrorFileExistsHResult
            };

            for (int t = 0; t < targetHResults.Length; t++)
            {
                int hr = targetHResults[t];
                using (TempDirectoryScope tmp = new TempDirectoryScope("atomic_hr_"))
                {
                    FakeFileSystem fs = new FakeFileSystem();
                    int call = 0;
                    fs.OnMoveFileExclusive = delegate(string src, string dst)
                    {
                        call++;
                        if (call == 1)
                        {
                            throw new FakeIoExceptionWithHResult("exists", hr);
                        }
                        File.Move(src, dst);
                        return true;
                    };

                    using (AtomicFileWriter writer = new AtomicFileWriter(fs, tmp.Path, "song", null))
                    {
                        string tempPath = writer.CreateEncodeTempPath();
                        File.WriteAllBytes(tempPath, new byte[] { 1, 2, 3 });
                        string committed = writer.Commit(Path.Combine(tmp.Path, "song.mp3"));
                        TestAssert.Equal(2, call, "retried once for hr=0x" + hr.ToString("X8"));
                        TestAssert.True(committed.EndsWith("song (1).mp3", StringComparison.Ordinal), "incremented suffix");
                        TestAssert.False(File.Exists(tempPath), "temp gone after commit");
                    }
                }
            }
        }

        private static void TestNonCollisionIoExceptionNoRetry()
        {
            int[] nonRetryHResults = new int[]
            {
                unchecked((int)0x80070070), // disk full
                unchecked((int)0x80070020), // sharing violation
                unchecked((int)0x80070005)  // access denied
            };

            for (int t = 0; t < nonRetryHResults.Length; t++)
            {
                int hr = nonRetryHResults[t];
                using (TempDirectoryScope tmp = new TempDirectoryScope("atomic_fail_"))
                {
                    FakeFileSystem fs = new FakeFileSystem();
                    fs.OnMoveFileExclusive = delegate(string src, string dst)
                    {
                        throw new FakeIoExceptionWithHResult("fatal io", hr);
                    };

                    string createdTemp;
                    using (AtomicFileWriter writer = new AtomicFileWriter(fs, tmp.Path, "song", null))
                    {
                        createdTemp = writer.CreateEncodeTempPath();
                        File.WriteAllBytes(createdTemp, new byte[] { 9, 9 });
                        TestAssert.Throws<IOException>(
                            delegate() { writer.Commit(Path.Combine(tmp.Path, "song.mp3")); },
                            "non-collision IOException rethrown");
                    }

                    TestAssert.Equal(1, fs.MoveAttempts, "must not retry for hr=0x" + hr.ToString("X8"));
                    TestAssert.False(File.Exists(createdTemp), "temp deleted on dispose");
                }
            }
        }

        private static void TestClassifyIoErrorCode()
        {
            TestAssert.Equal(AppErrorCode.DiskFull, AtomicFileWriter.ClassifyIoErrorCode(AtomicFileWriter.ErrorDiskFullHResult, AppErrorCode.CdReadError), "0x80070070 -> DiskFull");
            TestAssert.Equal(AppErrorCode.DiskFull, AtomicFileWriter.ClassifyIoErrorCode(AtomicFileWriter.ErrorHandleDiskFullHResult, AppErrorCode.UnsupportedInputFormat), "0x80070027 -> DiskFull");
            TestAssert.Equal(AppErrorCode.OutputAccessDenied, AtomicFileWriter.ClassifyIoErrorCode(AtomicFileWriter.ErrorAccessDeniedHResult, AppErrorCode.CdReadError), "0x80070005 -> OutputAccessDenied");
            TestAssert.Equal(AppErrorCode.CdReadError, AtomicFileWriter.ClassifyIoErrorCode(unchecked((int)0x80070020), AppErrorCode.CdReadError), "other -> fallback");
            TestAssert.Equal(AppErrorCode.OutputFileCollision, AtomicFileWriter.ClassifyIoErrorCode(AtomicFileWriter.ErrorAlreadyExistsHResult, AppErrorCode.OutputFileCollision), "collision preserves fallback");
        }

        private static void TestSwitchActiveTempPathRetriesDeleteOnDisposeAndCommit()
        {
            // ケース1: SwitchActiveTempPath で削除失敗 -> Dispose() で再試行削除成功
            using (TempDirectoryScope tmp = new TempDirectoryScope("atomic_sw_disp_"))
            {
                FakeFileSystem fs = new FakeFileSystem();
                int deleteAttempts = 0;
                fs.OnDeleteFile = delegate(string path)
                {
                    deleteAttempts++;
                    if (deleteAttempts == 1)
                    {
                        throw new IOException("temporary lock");
                    }
                };

                string oldTemp;
                string newTemp;
                using (AtomicFileWriter writer = new AtomicFileWriter(fs, tmp.Path, "song", null))
                {
                    oldTemp = writer.CreateEncodeTempPath();
                    File.WriteAllBytes(oldTemp, new byte[] { 1 });
                    newTemp = writer.CreateTagTempPath();
                    File.WriteAllBytes(newTemp, new byte[] { 2 });
                    writer.SwitchActiveTempPath(newTemp, true);
                    TestAssert.True(File.Exists(oldTemp), "old temp kept after first delete failure");
                }

                TestAssert.False(File.Exists(oldTemp), "old temp deleted on Dispose retry");
                TestAssert.False(File.Exists(newTemp), "new temp deleted on Dispose");
                TestAssert.True(deleteAttempts >= 2, "delete retried on Dispose");
            }

            // ケース2: SwitchActiveTempPath で削除失敗 -> Commit() 内 MarkCommitted で再試行削除成功
            using (TempDirectoryScope tmp = new TempDirectoryScope("atomic_sw_commit_"))
            {
                FakeFileSystem fs = new FakeFileSystem();
                int oldDeleteAttempts = 0;
                string oldTempPath = null;
                fs.OnDeleteFile = delegate(string path)
                {
                    if (string.Equals(path, oldTempPath, StringComparison.OrdinalIgnoreCase))
                    {
                        oldDeleteAttempts++;
                        if (oldDeleteAttempts == 1)
                        {
                            throw new IOException("temporary lock");
                        }
                    }
                };

                using (AtomicFileWriter writer = new AtomicFileWriter(fs, tmp.Path, "song", null))
                {
                    oldTempPath = writer.CreateEncodeTempPath();
                    File.WriteAllBytes(oldTempPath, new byte[] { 1 });
                    string newTemp = writer.CreateTagTempPath();
                    File.WriteAllBytes(newTemp, new byte[] { 2 });
                    writer.SwitchActiveTempPath(newTemp, true);
                    TestAssert.True(File.Exists(oldTempPath), "old temp kept until commit retry");

                    string committed = writer.Commit(Path.Combine(tmp.Path, "song.mp3"));
                    TestAssert.True(File.Exists(committed), "committed file created");
                    TestAssert.False(File.Exists(oldTempPath), "old temp deleted during Commit");
                    TestAssert.Equal(2, oldDeleteAttempts, "old temp delete retried exactly once during Commit");
                }
            }
        }
    }

    public static class DiagnosticLoggerTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("DiagnosticLogger: TST-119 基本書込・サニタイズ・1MB×2世代ローテート", TestWriteSanitizeAndRotate));
        }

        private static void TestWriteSanitizeAndRotate()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("logger_"))
            {
                DiagnosticLogger logger = new DiagnosticLogger(tmp.Path, new FakeClock());
                logger.LogInfo("Cat\r\nX", "line1\r\nforged\x01ok");
                TestAssert.True(File.Exists(logger.LogFilePath), "log file created");
                string first = File.ReadAllText(logger.LogFilePath, Encoding.UTF8);
                TestAssert.Contains(first, "[INFO]", "info tag");
                TestAssert.Contains(first, "line1  forgedok", "newlines and control sanitized");
                TestAssert.DoesNotContain(first, "\x01", "control char removed");

                // 1 MB 超過書き込みで 2 世代 (.log と .log.1) へローテート
                string chunk = new string('L', 200000);
                for (int i = 0; i < 12; i++)
                {
                    logger.LogInfo("Rot", "idx=" + i + " " + chunk);
                }

                string[] files = Directory.GetFiles(tmp.Path);
                TestAssert.Equal(2, files.Length, "at most 2 log generations exist");
                TestAssert.True(File.Exists(Path.Combine(tmp.Path, DiagnosticLogger.LogFileName)), "current log exists");
                TestAssert.True(File.Exists(Path.Combine(tmp.Path, DiagnosticLogger.BackupLogFileName)), "backup log.1 exists");
                TestAssert.True(new FileInfo(logger.LogFilePath).Length <= DiagnosticLogger.MaxLogFileBytes, "current log <= 1MB");
            }
        }
    }
}
