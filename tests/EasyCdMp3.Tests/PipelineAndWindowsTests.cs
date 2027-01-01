using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using EasyCdMp3.Core;
using EasyCdMp3.Windows;

namespace EasyCdMp3.Tests
{
    public static class VirtualCdBackendTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("VirtualCdBackend: TST-018 3曲・各5秒・有効TOC/DiscID・サイン波PCM", TestVirtualCdProperties));
        }

        private static void TestVirtualCdProperties()
        {
            VirtualCdBackend backend = new VirtualCdBackend();
            IList<CdDriveInfo> drives = backend.EnumerateDrives();
            TestAssert.Equal(1, drives.Count, "1 virtual drive");
            TestAssert.True(drives[0].IsVirtual && drives[0].HasMedia, "virtual drive ready");

            CdToc toc = backend.ReadToc(VirtualCdBackend.VirtualDriveLetter);
            TestAssert.Equal(3, toc.AudioTracks.Count, "3 tracks");
            TestAssert.Equal(375, toc.AudioTracks[0].SectorCount, "5s = 375 sectors");
            TestAssert.True(DiscIdCalculator.IsValidDiscId(toc.DiscId), "valid DiscID");

            byte[] buf = new byte[10 * CdTocParser.SectorSizeBytes];
            int read = backend.ReadRawSectors(VirtualCdBackend.VirtualDriveLetter, 0, 10, buf, 0);
            TestAssert.Equal(buf.Length, read, "exact bytes read");

            bool nonZero = false;
            for (int i = 0; i < buf.Length; i++)
            {
                if (buf[i] != 0)
                {
                    nonZero = true;
                    break;
                }
            }
            TestAssert.True(nonZero, "sine wave is non-silent");
        }
    }

    public static class RipPipelineTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("RipPipeline: TST-041 375セクタ端数処理(26x14+11)と正常出力", TestFractionalSectorsRip));
            tests.Add(new TestCaseEntry("RipPipeline: TST-043/044 学習型縮小(26->16->8->1)とリトライ待機(100/250/500ms)", TestRetryAndChunkShrink));
            tests.Add(new TestCaseEntry("RipPipeline: TST-046 空き容量見積式境界(32MB下限/2.2x+16MB)", TestFreeSpaceCheck));
            tests.Add(new TestCaseEntry("RipPipeline: TST-045/047 キャンセル時・失敗時一時ファイル完全削除", TestCancelAndFailureCleanup));
            tests.Add(new TestCaseEntry("RipPipeline: TST-045 リトライ待機中キャンセルで即時中断・残存ゼロ", TestCancelDuringRetryBackoff));
            tests.Add(new TestCaseEntry("RipPipeline: TST-048 3トラック中トラック2失敗時のFailed停止・一時削除", TestMidBatchTrackFailure));
            tests.Add(new TestCaseEntry("RipPipeline: TST-051 選択トラックのみ出力＆実適用ビットレート差異警告", TestSelectiveRipAndWarning));
            tests.Add(new TestCaseEntry("RipPipeline: CR-001 Commit非衝突IOException(DiskFull/AccessDenied)の初心者向け分類", TestCommitIoErrorClassification));
        }

        private static void TestFractionalSectorsRip()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_ok_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                FakeCdDriveBackend spy = new FakeCdDriveBackend(vcd);
                FakeAudioTranscoder transcoder = new FakeAudioTranscoder();
                SystemFileSystem fs = new SystemFileSystem();
                FakeClock clock = new FakeClock();
                RipPipeline pipeline = new RipPipeline(spy, transcoder, fs, clock, null);

                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);
                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[0]);
                req.AlbumTitle = "仮想テスト";
                req.OutputDirectory = tmp.Path;
                req.Year = 2027;
                req.CoverImageBytes = TestFixtures.CreateMinimalPng(16, 16, 0);
                req.CoverMimeType = "image/png";

                RipBatchResult result = pipeline.Execute(req, new RecordingProgressSink(), CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.Completed, result.Status, "rip completed");
                TestAssert.Equal(15, spy.RequestedSectorCounts.Count, "14x26 + 1x11 = 15 calls");
                TestAssert.Equal(26, spy.RequestedSectorCounts[0], "first chunk 26");
                TestAssert.Equal(11, spy.RequestedSectorCounts[14], "last remainder chunk 11");
                TestAssert.Equal(375L * 2352L, transcoder.LastPcmBytesWritten, "exact PCM bytes written");

                string[] outFiles = Directory.GetFiles(result.OutputDirectory);
                TestAssert.Equal(1, outFiles.Length, "exactly 1 mp3 output, no temps");
                TrackMetadata meta = Id3v2Reader.ReadFromFile(fs, outFiles[0], null);
                TestAssert.Equal("仮想テスト", meta.Album, "album tag");
                TestAssert.Equal(2027, meta.Year.Value, "year tag");
                TestAssert.NotNull(meta.CoverImageBytes, "cover embedded");
            }
        }

        private static void TestRetryAndChunkShrink()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_shrink_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                FakeCdDriveBackend spy = new FakeCdDriveBackend(vcd);
                // 8 セクタを超える要求のみ失敗させる -> 26 -> 16 -> 8 の学習縮小で成功！
                spy.ReadInterceptor = delegate(int lba, int count)
                {
                    if (count > 8)
                    {
                        throw new IOException("simulated read error");
                    }
                    return -1; // fallback to real virtual read
                };

                FakeAudioTranscoder transcoder = new FakeAudioTranscoder();
                FakeClock clock = new FakeClock();
                RipPipeline pipeline = new RipPipeline(spy, transcoder, new SystemFileSystem(), clock, null);
                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[0]);
                req.SelectedTracks.Add(toc.AudioTracks[1]);
                req.AlbumTitle = "ShrinkTest";
                req.OutputDirectory = tmp.Path;

                RipBatchResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.Completed, res.Status, "succeeded after shrinking");
                TestAssert.Equal(26, spy.RequestedSectorCounts[0], "started at 26");
                TestAssert.Equal(16, spy.RequestedSectorCounts[1], "shrunk to 16");
                TestAssert.Equal(8, spy.RequestedSectorCounts[2], "shrunk to 8");
                TestAssert.Equal(100, clock.RecordedSleeps[0], "first retry delay 100ms");
                TestAssert.Equal(250, clock.RecordedSleeps[1], "second retry delay 250ms");
                // 2 曲目開始時も 8 が維持されていること
                bool sawAbove8AfterShrink = false;
                for (int i = 2; i < spy.RequestedSectorCounts.Count; i++)
                {
                    if (spy.RequestedSectorCounts[i] > 8) sawAbove8AfterShrink = true;
                }
                TestAssert.False(sawAbove8AfterShrink, "learned chunk size 8 persisted across tracks");
            }

            // 全滅ケース：100/250/500ms 待機後に CdReadError 停止＋一時ファイル残存ゼロ
            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_fail_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                FakeCdDriveBackend spy = new FakeCdDriveBackend(vcd);
                spy.ReadInterceptor = delegate(int lba, int count) { throw new IOException("hard fail"); };
                FakeClock clock = new FakeClock();
                RipPipeline pipeline = new RipPipeline(spy, new FakeAudioTranscoder(), new SystemFileSystem(), clock, null);
                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[0]);
                req.AlbumTitle = "HardFail";
                req.OutputDirectory = tmp.Path;

                RipBatchResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.Failed, res.Status, "hard fail returns Failed");
                TestAssert.Equal(AppErrorCode.CdReadError, res.ErrorCode.Value, "CdReadError code");
                TestAssert.Equal(3, clock.RecordedSleeps.Count, "3 retries");
                TestAssert.Equal(500, clock.RecordedSleeps[2], "third retry delay 500ms");
                TestAssert.Equal(0, Directory.GetFiles(res.OutputDirectory).Length, "no leftover temp or partial mp3");
            }
        }

        private static void TestFreeSpaceCheck()
        {
            long min32 = 32L * 1024L * 1024L;
            TestAssert.Equal(min32, RipPipeline.CalculateRequiredFreeSpaceBytes(new double[] { 1024 * 1024 }), "32MB floor");

            long mb100 = 100L * 1024L * 1024L;
            long expected236 = (long)Math.Ceiling(mb100 * 2.2) + 16L * 1024L * 1024L;
            TestAssert.Equal(expected236, RipPipeline.CalculateRequiredFreeSpaceBytes(new double[] { 80L * 1024 * 1024, 20L * 1024 * 1024 }), "2.2x + 16MB");

            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_disk_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                FakeFileSystem fs = new FakeFileSystem();
                fs.OnGetAvailableFreeSpace = delegate(string dir) { return min32 - 1; };
                RipPipeline pipeline = new RipPipeline(vcd, new FakeAudioTranscoder(), fs, new FakeClock(), null);
                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[0]);
                req.AlbumTitle = "DiskFull";
                req.OutputDirectory = tmp.Path;

                RipBatchResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.Failed, res.Status, "disk full failed");
                TestAssert.Equal(AppErrorCode.DiskFull, res.ErrorCode.Value, "DiskFull code");
            }
        }

        private static void TestCancelAndFailureCleanup()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_cancel_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                CancellationTokenSource cts = new CancellationTokenSource();
                FakeAudioTranscoder transcoder = new FakeAudioTranscoder();
                transcoder.OnAfterPcmWrite = delegate(int count)
                {
                    if (count == 3)
                    {
                        cts.Cancel();
                    }
                };
                RipPipeline pipeline = new RipPipeline(vcd, transcoder, new SystemFileSystem(), new FakeClock(), null);
                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[0]);
                req.AlbumTitle = "CancelAlbum";
                req.OutputDirectory = tmp.Path;

                RipBatchResult res = pipeline.Execute(req, null, cts.Token);
                TestAssert.Equal(JobCompletionStatus.Cancelled, res.Status, "cancelled status");
                TestAssert.Equal(0, Directory.GetFiles(res.OutputDirectory).Length, "0 files remain after cancel");
            }
        }

        private static void TestCancelDuringRetryBackoff()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_retry_cancel_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                FakeCdDriveBackend spy = new FakeCdDriveBackend(vcd);
                spy.ReadInterceptor = delegate(int lba, int count) { throw new IOException("transient fail"); };

                CancellationTokenSource cts = new CancellationTokenSource();
                FakeClock clock = new FakeClock();
                clock.OnSleep = delegate(int ms, CancellationToken ct)
                {
                    // 初回バックオフ(100ms)待機中にキャンセル発火 -> 後続250ms/500msは待たず即中断
                    cts.Cancel();
                };

                RipPipeline pipeline = new RipPipeline(spy, new FakeAudioTranscoder(), new SystemFileSystem(), clock, null);
                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[0]);
                req.AlbumTitle = "RetryCancel";
                req.OutputDirectory = tmp.Path;

                RipBatchResult res = pipeline.Execute(req, null, cts.Token);
                TestAssert.Equal(JobCompletionStatus.Cancelled, res.Status, "cancelled during retry sleep");
                TestAssert.Equal(1, clock.RecordedSleeps.Count, "stopped on first backoff without waiting 250/500ms");
                TestAssert.Equal(0, Directory.GetFiles(res.OutputDirectory).Length, "no leftover mp3 or temp");
            }
        }

        private static void TestMidBatchTrackFailure()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_t2fail_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                FakeCdDriveBackend spy = new FakeCdDriveBackend(vcd);
                spy.ReadInterceptor = delegate(int lba, int count)
                {
                    // Track 2 (LBA 375..749) のみ全滅させる
                    if (lba >= 375 && lba < 750)
                    {
                        throw new IOException("track 2 read error");
                    }
                    return -1;
                };

                RipPipeline pipeline = new RipPipeline(spy, new FakeAudioTranscoder(), new SystemFileSystem(), new FakeClock(), null);
                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[0]);
                req.SelectedTracks.Add(toc.AudioTracks[1]);
                req.SelectedTracks.Add(toc.AudioTracks[2]);
                req.AlbumTitle = "Track2Fail";
                req.OutputDirectory = tmp.Path;

                RipBatchResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.Failed, res.Status, "stops with Failed on track 2 error");
                TestAssert.Equal(AppErrorCode.CdReadError, res.ErrorCode.Value, "CdReadError code");
                TestAssert.Equal(2, res.TrackResults.Count, "track 1 done + track 2 failed");
                TestAssert.True(res.TrackResults[0].Succeeded, "track 1 succeeded");
                TestAssert.False(res.TrackResults[1].Succeeded, "track 2 failed");

                string[] files = Directory.GetFiles(res.OutputDirectory);
                TestAssert.Equal(1, files.Length, "only completed track 1 exists; no partial track 2 or temps");
                TestAssert.Contains(Path.GetFileName(files[0]), "01 - ", "completed file is track 1");
                TestAssert.False(AtomicFileWriter.IsTempFileName(Path.GetFileName(files[0])), "not temp");
            }
        }

        private static void TestSelectiveRipAndWarning()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("rip_sel_"))
            {
                VirtualCdBackend vcd = new VirtualCdBackend();
                FakeAudioTranscoder transcoder = new FakeAudioTranscoder();
                transcoder.EncodeWarningMessage = "bitrate adjusted";
                RipPipeline pipeline = new RipPipeline(vcd, transcoder, new SystemFileSystem(), new FakeClock(), null);
                CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                RipRequest req = new RipRequest();
                req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                req.Toc = toc;
                req.SelectedTracks.Add(toc.AudioTracks[1]); // Track 2 only
                req.AlbumTitle = "Selective";
                req.OutputDirectory = tmp.Path;

                RipBatchResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.CompletedWithWarnings, res.Status, "CompletedWithWarnings when warning emitted");
                string[] files = Directory.GetFiles(res.OutputDirectory);
                TestAssert.Equal(1, files.Length, "only 1 track output");
                TestAssert.Contains(Path.GetFileName(files[0]), "02 - ", "track 02 prefix");
            }
        }

        private static void TestCommitIoErrorClassification()
        {
            int[] hresults = new int[]
            {
                AtomicFileWriter.ErrorDiskFullHResult,
                AtomicFileWriter.ErrorHandleDiskFullHResult,
                AtomicFileWriter.ErrorAccessDeniedHResult
            };
            AppErrorCode[] expected = new AppErrorCode[]
            {
                AppErrorCode.DiskFull,
                AppErrorCode.DiskFull,
                AppErrorCode.OutputAccessDenied
            };

            for (int i = 0; i < hresults.Length; i++)
            {
                int hr = hresults[i];
                using (TempDirectoryScope tmp = new TempDirectoryScope("rip_ioerr_"))
                {
                    FakeFileSystem fs = new FakeFileSystem();
                    fs.OnMoveFileExclusive = delegate(string src, string dst)
                    {
                        throw new FakeIoExceptionWithHResult("simulated commit io error", hr);
                    };
                    VirtualCdBackend vcd = new VirtualCdBackend();
                    RipPipeline pipeline = new RipPipeline(vcd, new FakeAudioTranscoder(), fs, new FakeClock(), null);
                    CdToc toc = vcd.ReadToc(VirtualCdBackend.VirtualDriveLetter);

                    RipRequest req = new RipRequest();
                    req.DriveLetter = VirtualCdBackend.VirtualDriveLetter;
                    req.Toc = toc;
                    req.SelectedTracks.Add(toc.AudioTracks[0]);
                    req.AlbumTitle = "IoErr";
                    req.OutputDirectory = tmp.Path;

                    RipBatchResult res = pipeline.Execute(req, null, CancellationToken.None);
                    TestAssert.Equal(JobCompletionStatus.Failed, res.Status, "rip failed");
                    TestAssert.Equal(expected[i], res.ErrorCode.Value, "rip errorCode for hr=0x" + hr.ToString("X8"));
                    TestAssert.Equal(0, Directory.GetFiles(res.OutputDirectory).Length, "no leftover temp after io error");
                }
            }
        }
    }

    public static class BatchConversionPipelineTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("BatchConversion: TST-052/053/054 7拡張子・非対応除外・破損混入継続", TestExtensionsAndPartialFailure));
            tests.Add(new TestCaseEntry("BatchConversion: CR-001 Commit非衝突IOException(DiskFull/AccessDenied)の初心者向け分類", TestCommitIoErrorClassification));
            tests.Add(new TestCaseEntry("BatchConversion: TST-056 深度8許容・深度9打ち切り", TestDepthLimit));
            tests.Add(new TestCaseEntry("BatchConversion: TST-057 1000件上限打ち切り", TestMax1000FilesLimit));
            tests.Add(new TestCaseEntry("BatchConversion: TST-058 ReparsePoint回避", TestReparsePointSkipped));
            tests.Add(new TestCaseEntry("BatchConversion: TST-059 .ec.*.mp3除外と類似通常名保持", TestTempFileExclusion));
            tests.Add(new TestCaseEntry("BatchConversion: TST-060/082 同フォルダ自己上書き防止とMP3既存ID3v2引継ぎ", TestSameFolderNoOverwriteAndTagCarry));
            tests.Add(new TestCaseEntry("BatchConversion: TST-061 途中キャンセル時一時ファイル残存ゼロ", TestCancelLeavesNoTemps));
        }

        private static void TestExtensionsAndPartialFailure()
        {
            string[] exts = new string[] { ".wav", ".flac", ".m4a", ".aac", ".wma", ".mp3", ".mp4", ".WAV", ".Flac" };
            for (int i = 0; i < exts.Length; i++)
            {
                TestAssert.True(BatchConversionPipeline.IsSupportedExtension(exts[i]), "supported: " + exts[i]);
            }
            TestAssert.False(BatchConversionPipeline.IsSupportedExtension(".ogg"), ".ogg unsupported");
            TestAssert.False(BatchConversionPipeline.IsSupportedExtension(".txt"), ".txt unsupported");

            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_partial_"))
            {
                string inDir = tmp.GetSubPath("in");
                string outDir = tmp.GetSubPath("out");
                Directory.CreateDirectory(inDir);
                Directory.CreateDirectory(outDir);

                string good1 = Path.Combine(inDir, "ok1.wav");
                string bad0 = Path.Combine(inDir, "empty.wav");
                string good2 = Path.Combine(inDir, "ok2.flac");
                string ignoreTxt = Path.Combine(inDir, "memo.txt");
                File.WriteAllBytes(good1, new byte[] { 1, 2, 3 });
                File.WriteAllBytes(bad0, new byte[0]);
                File.WriteAllBytes(good2, new byte[] { 4, 5, 6 });
                File.WriteAllText(ignoreTxt, "ignore");

                BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), new SystemFileSystem(), null);
                BatchConversionRequest req = new BatchConversionRequest();
                req.InputPaths.Add(inDir);
                req.OutputMode = ConvertOutputMode.CustomDirectory;
                req.OutputDirectory = outDir;

                BatchConversionResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.CompletedWithWarnings, res.Status, "partial failure => CompletedWithWarnings");
                TestAssert.Equal(2, res.SucceededCount, "2 succeeded");
                TestAssert.Equal(1, res.FailedCount, "1 failed (0B wav)");
                TestAssert.Equal(2, Directory.GetFiles(outDir).Length, "only 2 outputs, no temp");
            }
        }

        private static void TestCommitIoErrorClassification()
        {
            int[] hresults = new int[]
            {
                AtomicFileWriter.ErrorDiskFullHResult,
                AtomicFileWriter.ErrorHandleDiskFullHResult,
                AtomicFileWriter.ErrorAccessDeniedHResult
            };
            AppErrorCode[] expected = new AppErrorCode[]
            {
                AppErrorCode.DiskFull,
                AppErrorCode.DiskFull,
                AppErrorCode.OutputAccessDenied
            };

            for (int i = 0; i < hresults.Length; i++)
            {
                int hr = hresults[i];
                using (TempDirectoryScope tmp = new TempDirectoryScope("batch_ioerr_"))
                {
                    string inDir = tmp.GetSubPath("in");
                    string outDir = tmp.GetSubPath("out");
                    Directory.CreateDirectory(inDir);
                    Directory.CreateDirectory(outDir);
                    string wav = Path.Combine(inDir, "ok.wav");
                    File.WriteAllBytes(wav, new byte[] { 1, 2, 3, 4 });

                    FakeFileSystem fs = new FakeFileSystem();
                    fs.OnMoveFileExclusive = delegate(string src, string dst)
                    {
                        throw new FakeIoExceptionWithHResult("simulated commit io error", hr);
                    };

                    BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), fs, null);
                    BatchConversionRequest req = new BatchConversionRequest();
                    req.InputPaths.Add(wav);
                    req.OutputMode = ConvertOutputMode.CustomDirectory;
                    req.OutputDirectory = outDir;

                    BatchConversionResult res = pipeline.Execute(req, null, CancellationToken.None);
                    TestAssert.Equal(JobCompletionStatus.Failed, res.Status, "batch failed");
                    TestAssert.Equal(1, res.FailedCount, "1 failed item");
                    TestAssert.Equal(expected[i], res.Results[0].ErrorCode.Value, "batch errorCode for hr=0x" + hr.ToString("X8"));
                    TestAssert.Equal(0, Directory.GetFiles(outDir).Length, "no leftover temp in outDir");
                }
            }
        }

        private static void TestDepthLimit()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_depth_"))
            {
                string cur = tmp.Path;
                for (int d = 1; d <= 9; d++)
                {
                    cur = Path.Combine(cur, "d" + d);
                    Directory.CreateDirectory(cur);
                    if (d == 8 || d == 9)
                    {
                        File.WriteAllBytes(Path.Combine(cur, "f" + d + ".wav"), new byte[] { 1 });
                    }
                }

                BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), new SystemFileSystem(), null);
                List<string> warnings;
                List<ConversionItem> items = pipeline.BuildConversionItems(new List<string> { tmp.Path }, CancellationToken.None, out warnings);
                TestAssert.Equal(1, items.Count, "depth 8 included, depth 9 excluded");
                TestAssert.True(items[0].SourcePath.EndsWith("f8.wav", StringComparison.Ordinal), "f8 included");
            }
        }

        private static void TestMax1000FilesLimit()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_1000_"))
            {
                for (int i = 0; i < 1005; i++)
                {
                    File.WriteAllBytes(Path.Combine(tmp.Path, string.Format("s{0:D4}.wav", i)), new byte[] { 1 });
                }

                BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), new SystemFileSystem(), null);
                List<string> warnings;
                List<ConversionItem> items = pipeline.BuildConversionItems(new List<string> { tmp.Path }, CancellationToken.None, out warnings);
                TestAssert.Equal(1000, items.Count, "capped at 1000 items");
                TestAssert.True(warnings.Count > 0, "limit warning emitted");
            }
        }

        private static void TestReparsePointSkipped()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_reparse_"))
            {
                string sub = tmp.GetSubPath("linked");
                Directory.CreateDirectory(sub);
                File.WriteAllBytes(Path.Combine(sub, "skip.wav"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(tmp.Path, "keep.wav"), new byte[] { 1 });

                FakeFileSystem fs = new FakeFileSystem();
                fs.ReparsePointPaths.Add(sub);

                BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), fs, null);
                List<string> warnings;
                List<ConversionItem> items = pipeline.BuildConversionItems(new List<string> { tmp.Path }, CancellationToken.None, out warnings);
                TestAssert.Equal(1, items.Count, "reparse point dir skipped");
                TestAssert.True(items[0].SourcePath.EndsWith("keep.wav", StringComparison.Ordinal), "normal file kept");
            }
        }

        private static void TestTempFileExclusion()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_tmp_"))
            {
                File.WriteAllBytes(Path.Combine(tmp.Path, ".ec.012345abcdef.t.mp3"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(tmp.Path, ".ec.ABCDEF012345.g.mp3"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(tmp.Path, ".ec.abc.mp3"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(tmp.Path, "song.t.mp3"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(tmp.Path, ".ec.012345abcdef.x.mp3"), new byte[] { 1 });

                BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), new SystemFileSystem(), null);
                List<string> warnings;
                List<ConversionItem> items = pipeline.BuildConversionItems(new List<string> { tmp.Path }, CancellationToken.None, out warnings);
                TestAssert.Equal(3, items.Count, "only exact temp patterns excluded");
            }
        }

        private static void TestSameFolderNoOverwriteAndTagCarry()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_tag_"))
            {
                string srcMp3 = Path.Combine(tmp.Path, "song.mp3");
                TrackMetadata srcMeta = new TrackMetadata();
                srcMeta.Title = "既存曲名";
                srcMeta.Artist = "既存歌手";
                srcMeta.Album = "既存アルバム";
                srcMeta.Year = 2022;
                srcMeta.CoverImageBytes = TestFixtures.CreateMinimalPng(16, 16, 0);
                srcMeta.CoverMimeType = "image/png";
                byte[] tag = Id3v2Builder.BuildTagBytes(srcMeta);
                byte[] audio = new byte[] { 0xFF, 0xFB, 0x90, 0x00, 1, 2, 3, 4 };
                byte[] combined = new byte[tag.Length + audio.Length];
                Buffer.BlockCopy(tag, 0, combined, 0, tag.Length);
                Buffer.BlockCopy(audio, 0, combined, tag.Length, audio.Length);
                File.WriteAllBytes(srcMp3, combined);

                SystemFileSystem fs = new SystemFileSystem();
                BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), fs, null);
                BatchConversionRequest req = new BatchConversionRequest();
                req.InputPaths.Add(srcMp3);
                req.OutputMode = ConvertOutputMode.SameAsSource;
                req.PreserveExistingTags = true;

                BatchConversionResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.Completed, res.Status, "conversion succeeded");
                string outPath = res.Results[0].OutputPath;
                TestAssert.Equal(Path.Combine(tmp.Path, "song (1).mp3"), outPath, "did not overwrite source");
                TestAssert.BytesEqual(combined, File.ReadAllBytes(srcMp3), "original source unchanged");

                TrackMetadata carried = Id3v2Reader.ReadFromFile(fs, outPath, null);
                TestAssert.Equal("既存曲名", carried.Title, "title carried");
                TestAssert.Equal("既存歌手", carried.Artist, "artist carried");
                TestAssert.Equal(2022, carried.Year.Value, "year carried");
                TestAssert.NotNull(carried.CoverImageBytes, "cover carried");
            }
        }

        private static void TestCancelLeavesNoTemps()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_cancel_"))
            {
                string f1 = Path.Combine(tmp.Path, "a.wav");
                string f2 = Path.Combine(tmp.Path, "b.wav");
                File.WriteAllBytes(f1, new byte[] { 1, 2 });
                File.WriteAllBytes(f2, new byte[] { 3, 4 });

                CancellationTokenSource cts = new CancellationTokenSource();
                FakeAudioTranscoder transcoder = new FakeAudioTranscoder();
                int count = 0;
                transcoder.OnTranscode = delegate(string src, AudioQuality q, string dst, Action<int> p, Action<string> w, CancellationToken ct)
                {
                    count++;
                    if (count == 2)
                    {
                        File.WriteAllBytes(dst, new byte[] { 9, 9 });
                        cts.Cancel();
                        ct.ThrowIfCancellationRequested();
                    }
                    return false;
                };

                BatchConversionPipeline pipeline = new BatchConversionPipeline(transcoder, new SystemFileSystem(), null);
                BatchConversionRequest req = new BatchConversionRequest();
                req.InputPaths.Add(f1);
                req.InputPaths.Add(f2);
                req.OutputMode = ConvertOutputMode.SameAsSource;

                BatchConversionResult res = pipeline.Execute(req, null, cts.Token);
                TestAssert.Equal(JobCompletionStatus.Cancelled, res.Status, "cancelled");
                TestAssert.Equal(1, res.SucceededCount, "first item completed before cancel");
                TestAssert.Equal(ConversionItemStatus.Succeeded, res.Items[0].Status, "item 1 succeeded");
                TestAssert.Equal(ConversionItemStatus.Cancelled, res.Items[1].Status, "item 2 cancelled");
                string[] files = Directory.GetFiles(tmp.Path);
                // 元ファイル2件(a.wav, b.wav) + 完了済1件(a.mp3) = 計3件のみ（b.mp3 や一時ファイルなし）
                TestAssert.Equal(3, files.Length, "only a.wav, b.wav, a.mp3 remain");
                TestAssert.True(File.Exists(Path.Combine(tmp.Path, "a.mp3")), "a.mp3 preserved");
                TestAssert.False(File.Exists(Path.Combine(tmp.Path, "b.mp3")), "partial b.mp3 must not exist");
                for (int i = 0; i < files.Length; i++)
                {
                    TestAssert.False(AtomicFileWriter.IsTempFileName(Path.GetFileName(files[i])), "no temp leftover");
                }
            }

            // TST-061: 同一パス重複追加（ファイル2回＋親フォルダ）で非上書き・排他競合なし・出力1件
            using (TempDirectoryScope tmp = new TempDirectoryScope("batch_dup_"))
            {
                string inDir = tmp.GetSubPath("in");
                string outDir = tmp.GetSubPath("out");
                Directory.CreateDirectory(inDir);
                Directory.CreateDirectory(outDir);
                string wav = Path.Combine(inDir, "same.wav");
                File.WriteAllBytes(wav, new byte[] { 1, 2, 3, 4 });

                BatchConversionPipeline pipeline = new BatchConversionPipeline(new FakeAudioTranscoder(), new SystemFileSystem(), null);
                BatchConversionRequest req = new BatchConversionRequest();
                req.InputPaths.Add(wav);
                req.InputPaths.Add(wav);
                req.InputPaths.Add(inDir);
                req.OutputMode = ConvertOutputMode.CustomDirectory;
                req.OutputDirectory = outDir;

                BatchConversionResult res = pipeline.Execute(req, null, CancellationToken.None);
                TestAssert.Equal(JobCompletionStatus.Completed, res.Status, "deduplicated batch completed");
                TestAssert.Equal(1, res.SucceededCount, "only 1 unique item converted");
                TestAssert.Equal(1, Directory.GetFiles(outDir).Length, "only 1 output file");
            }
        }
    }

    public static class WindowsInteropPureTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("WindowsInterop: LocalPathToMfUri %/#・日本語・スペース変換", TestLocalPathToMfUri));
            tests.Add(new TestCaseEntry("WindowsInterop: LocalPathToSinkFilePath 検証・正規化・境界値", TestLocalPathToSinkFilePath));
            tests.Add(new TestCaseEntry("WindowsInterop: LocalPathToSourceFilePath 検証・正規化・境界値", TestLocalPathToSourceFilePath));
            tests.Add(new TestCaseEntry("WindowsInterop: TST-029/030 ドライブパス検証とTOCフォールバック限定条件", TestDrivePathAndFallbackRules));
            tests.Add(new TestCaseEntry("WindowsInterop: JobRunnerBridge 進捗キュー・ロックフリーキャンセル・完了状態", TestJobRunnerBridge));
            tests.Add(new TestCaseEntry("WindowsInterop: Media Foundation 主要 GUID 定数の公式値契約", TestMediaFoundationGuidContracts));
            tests.Add(new TestCaseEntry("WindowsInterop: MFCreateFile 系定数・P/Invoke契約・SafeReleaseComPointer・MapCreateFileError", TestMediaFoundationFileAndErrorContracts));
        }

        private static void TestLocalPathToMfUri()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("mfuri_"))
            {
                string special = tmp.GetSubPath("test_100%#1_日本語 space.wav");
                string uri = MediaFoundationTranscoder.LocalPathToMfUri(special);
                TestAssert.True(uri.StartsWith("file:///", StringComparison.Ordinal), "file:/// prefix");
                TestAssert.Contains(uri, "%25", "% escaped to %25");
                TestAssert.Contains(uri, "%23", "# escaped to %23");
                TestAssert.Contains(uri, "%20", "space escaped to %20");
                TestAssert.DoesNotContain(uri, "#", "no raw # fragment delimiter");
            }

            TestAssert.ThrowsAppError(delegate() { MediaFoundationTranscoder.LocalPathToMfUri("bad\0path"); }, AppErrorCode.OutputPathInvalid, "null char rejected");
        }

        private static void TestLocalPathToSinkFilePath()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("mfsink_"))
            {
                string normal = tmp.GetSubPath("normal.mp3");
                string normalResolved = MediaFoundationTranscoder.LocalPathToSinkFilePath(normal);
                TestAssert.Equal(Path.GetFullPath(normal), normalResolved, "normal path preserved");
                TestAssert.DoesNotContain(normalResolved, "file://", "normal path has no file://");

                string special = tmp.GetSubPath("out_100%#1_%20_日本語 space.mp3");
                string specialResolved = MediaFoundationTranscoder.LocalPathToSinkFilePath(special);
                TestAssert.Equal(Path.GetFullPath(special), specialResolved, "special chars preserved unescaped");
                TestAssert.DoesNotContain(specialResolved, "file://", "no file:// scheme");
                TestAssert.Contains(specialResolved, "100%#1_%20_日本語 space.mp3", "raw %, #, %20, Japanese, internal space retained");
                TestAssert.Equal(specialResolved, MediaFoundationTranscoder.LocalPathToSinkFilePath(specialResolved), "idempotent");

                string relCurrent = MediaFoundationTranscoder.LocalPathToSinkFilePath("./out.mp3");
                TestAssert.Equal(Path.GetFullPath("./out.mp3"), relCurrent, "relative ./out.mp3 resolved");
                string relParent = MediaFoundationTranscoder.LocalPathToSinkFilePath("../out.mp3");
                TestAssert.Equal(Path.GetFullPath("../out.mp3"), relParent, "relative ../out.mp3 resolved");

                string dottedMiddle = tmp.Path + Path.DirectorySeparatorChar + "sub" + Path.DirectorySeparatorChar + "." + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + "resolved.mp3";
                string dottedResolved = MediaFoundationTranscoder.LocalPathToSinkFilePath(dottedMiddle);
                TestAssert.Equal(Path.GetFullPath(Path.Combine(tmp.Path, "resolved.mp3")), dottedResolved, "middle dot segments normalized");

                string[] invalidInputs = new string[]
                {
                    null,
                    "",
                    "   ",
                    "\0",
                    "\n",
                    "\x7F",
                    "\uFEFF" + normal,
                    " " + normal,
                    normal + " ",
                    "file:///C:/out.mp3",
                    "FILE:///tmp/out.mp3",
                    "file:out.mp3",
                    "http://example.com/a.mp3",
                    "https://example.com/a.mp3",
                    "data:audio/mp3;base64,AAAA",
                    "C:relative.mp3",
                    @"\\.\COM1",
                    @"\\?\C:\out.mp3",
                    @"\??\C:\out.mp3",
                    "//./C:/out.mp3",
                    @"\/.\C:\out.mp3",
                    "//?/C:/out.mp3",
                    "/??/C:/out.mp3",
                    tmp.Path + Path.DirectorySeparatorChar,
                    ".",
                    "..",
                    "./",
                    "../",
                    "dir/.",
                    "dir/..",
                    Path.GetPathRoot(tmp.Path)
                };

                for (int i = 0; i < invalidInputs.Length; i++)
                {
                    string candidate = invalidInputs[i];
                    string label = "invalid sink path index " + i.ToString();
                    TestAssert.ThrowsAppError(
                        delegate() { MediaFoundationTranscoder.LocalPathToSinkFilePath(candidate); },
                        AppErrorCode.OutputPathInvalid,
                        label);
                }

                if (Path.DirectorySeparatorChar == '\\')
                {
                    string uncValid = @"\\server\share\dir\out.mp3";
                    TestAssert.Equal(Path.GetFullPath(uncValid), MediaFoundationTranscoder.LocalPathToSinkFilePath(uncValid), "Windows UNC file path allowed");
                    TestAssert.ThrowsAppError(
                        delegate() { MediaFoundationTranscoder.LocalPathToSinkFilePath(@"\\server\share"); },
                        AppErrorCode.OutputPathInvalid,
                        "Windows UNC share root rejected");
                }
            }
        }

        private static void TestDrivePathAndFallbackRules()
        {
            TestAssert.True(Win32CdDriveBackend.IsValidDriveLetter("D:"), "D: valid");
            TestAssert.False(Win32CdDriveBackend.IsValidDriveLetter("d:"), "lowercase rejected");
            TestAssert.False(Win32CdDriveBackend.IsValidDriveLetter(@"D:\"), "trailing backslash rejected");
            TestAssert.False(Win32CdDriveBackend.IsValidDriveLetter("D:bad"), "extra text rejected");
            TestAssert.Equal(@"\\.\E:", Win32CdDriveBackend.BuildDevicePath("E:"), "device path");

            TestAssert.True(Win32CdDriveBackend.ShouldFallbackToStandardToc(1), "ERROR_INVALID_FUNCTION");
            TestAssert.True(Win32CdDriveBackend.ShouldFallbackToStandardToc(50), "ERROR_NOT_SUPPORTED");
            TestAssert.True(Win32CdDriveBackend.ShouldFallbackToStandardToc(87), "ERROR_INVALID_PARAMETER");
            TestAssert.False(Win32CdDriveBackend.ShouldFallbackToStandardToc(5), "ACCESS_DENIED no fallback");
            TestAssert.False(Win32CdDriveBackend.ShouldFallbackToStandardToc(21), "NOT_READY no fallback");
            TestAssert.False(Win32CdDriveBackend.ShouldFallbackToStandardToc(23), "CRC no fallback");
        }

        private static void TestJobRunnerBridge()
        {
            using (JobRunnerBridge bridge = new JobRunnerBridge())
            {
                TestAssert.False(bridge.IsStarted, "not started");
                TestAssert.False(bridge.IsFinished, "not finished");
                bridge.MarkStarted();
                TestAssert.True(bridge.IsStarted, "started");

                JobProgressEvent ev = new JobProgressEvent();
                ev.OverallPercent = 42;
                bridge.Report(ev);

                JobProgressEvent dequeued;
                TestAssert.True(bridge.TryDequeueEvent(out dequeued), "dequeued");
                TestAssert.Equal(42, dequeued.OverallPercent, "percent preserved");
                TestAssert.False(bridge.TryDequeueEvent(out dequeued), "queue empty");

                bridge.RequestCancel();
                TestAssert.True(bridge.IsCancelRequested, "cancel requested");
                TestAssert.True(bridge.Token.IsCancellationRequested, "token cancelled");

                bridge.Complete("DONE");
                TestAssert.True(bridge.IsFinished, "finished");
                TestAssert.Equal("DONE", (string)bridge.Result, "result preserved");
            }
        }

        private static void TestMediaFoundationGuidContracts()
        {
            TestAssert.Equal(new Guid("73647561-0000-0010-8000-00AA00389B71"), MediaFoundationInterop.MFMediaType_Audio, "MFMediaType_Audio");
            TestAssert.Equal(new Guid("00000001-0000-0010-8000-00AA00389B71"), MediaFoundationInterop.MFAudioFormat_PCM, "MFAudioFormat_PCM");
            TestAssert.Equal(new Guid("00000003-0000-0010-8000-00AA00389B71"), MediaFoundationInterop.MFAudioFormat_Float, "MFAudioFormat_Float");
            TestAssert.Equal(new Guid("00000055-0000-0010-8000-00AA00389B71"), MediaFoundationInterop.MFAudioFormat_MP3, "MFAudioFormat_MP3");
            TestAssert.Equal(new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), MediaFoundationInterop.MF_MT_MAJOR_TYPE, "MF_MT_MAJOR_TYPE");
            TestAssert.Equal(new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), MediaFoundationInterop.MF_MT_SUBTYPE, "MF_MT_SUBTYPE");
            TestAssert.Equal(new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a"), MediaFoundationInterop.MF_MT_AUDIO_NUM_CHANNELS, "MF_MT_AUDIO_NUM_CHANNELS");
            TestAssert.Equal(new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), MediaFoundationInterop.MF_MT_AUDIO_SAMPLES_PER_SECOND, "MF_MT_AUDIO_SAMPLES_PER_SECOND");
            TestAssert.Equal(new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731"), MediaFoundationInterop.MF_MT_AUDIO_AVG_BYTES_PER_SECOND, "MF_MT_AUDIO_AVG_BYTES_PER_SECOND");
            TestAssert.Equal(new Guid("322de230-9eeb-43bd-ab7a-ff412251541d"), MediaFoundationInterop.MF_MT_AUDIO_BLOCK_ALIGNMENT, "MF_MT_AUDIO_BLOCK_ALIGNMENT");
            TestAssert.Equal(new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), MediaFoundationInterop.MF_MT_AUDIO_BITS_PER_SAMPLE, "MF_MT_AUDIO_BITS_PER_SAMPLE");
            TestAssert.Equal(new Guid("55fb5765-644a-4caf-8479-938983bb1588"), MediaFoundationInterop.MF_MT_AUDIO_CHANNEL_MASK, "MF_MT_AUDIO_CHANNEL_MASK");
            TestAssert.Equal(new Guid("c9173739-5e56-461c-b713-46fb995cb95f"), MediaFoundationInterop.MF_MT_ALL_SAMPLES_INDEPENDENT, "MF_MT_ALL_SAMPLES_INDEPENDENT");
            TestAssert.Equal(new Guid("b6bc765f-4c3b-40a4-bd51-2535b66fe09d"), MediaFoundationInterop.MF_MT_USER_DATA, "MF_MT_USER_DATA");
            TestAssert.Equal(new Guid("150ff23f-4abc-478b-ac4f-e1916fba1cca"), MediaFoundationInterop.MF_TRANSCODE_CONTAINERTYPE, "MF_TRANSCODE_CONTAINERTYPE");
            TestAssert.Equal(new Guid("e438b912-83f1-4de6-9e3a-9ffbc6dd24d1"), MediaFoundationInterop.MFTranscodeContainerType_MP3, "MFTranscodeContainerType_MP3");
            TestAssert.Equal(new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a"), MediaFoundationInterop.MF_PD_DURATION, "MF_PD_DURATION");
        }

        private static void TestLocalPathToSourceFilePath()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("mfsrc_"))
            {
                string normal = tmp.GetSubPath("normal.wav");
                string normalResolved = MediaFoundationTranscoder.LocalPathToSourceFilePath(normal);
                TestAssert.Equal(Path.GetFullPath(normal), normalResolved, "normal source path preserved");
                TestAssert.DoesNotContain(normalResolved, "file://", "normal source path has no file://");

                string specialDir = tmp.GetSubPath("テスト 100%");
                string special = Path.Combine(specialDir, "test_100%#1_%20_日本語 space.wav");
                string specialResolved = MediaFoundationTranscoder.LocalPathToSourceFilePath(special);
                TestAssert.Equal(Path.GetFullPath(special), specialResolved, "special chars preserved unescaped");
                TestAssert.DoesNotContain(specialResolved, "file://", "no file:// scheme");
                TestAssert.Contains(specialResolved, "テスト 100%", "Japanese directory with % and space retained");
                TestAssert.Contains(specialResolved, "test_100%#1_%20_日本語 space.wav", "raw %, #, %20, Japanese, internal space retained");
                TestAssert.Equal(specialResolved, MediaFoundationTranscoder.LocalPathToSourceFilePath(specialResolved), "idempotent");

                string malformedTokens = tmp.GetSubPath("bad%ZZ%2#frag1#frag2_a&b+c=d!().wav");
                string malformedResolved = MediaFoundationTranscoder.LocalPathToSourceFilePath(malformedTokens);
                TestAssert.Equal(Path.GetFullPath(malformedTokens), malformedResolved, "invalid % and multiple # preserved");
                TestAssert.Contains(malformedResolved, "bad%ZZ%2#frag1#frag2_a&b+c=d!().wav", "raw punctuation order preserved");

                string unicodeEdge = tmp.GetSubPath("か\u3099_\uD83C\uDFB5.wav");
                string unicodeResolved = MediaFoundationTranscoder.LocalPathToSourceFilePath(unicodeEdge);
                TestAssert.Equal(Path.GetFullPath(unicodeEdge), unicodeResolved, "NFD combining char and surrogate pair preserved");

                string relCurrent = MediaFoundationTranscoder.LocalPathToSourceFilePath("./in.wav");
                TestAssert.Equal(Path.GetFullPath("./in.wav"), relCurrent, "relative ./in.wav resolved");
                string relParent = MediaFoundationTranscoder.LocalPathToSourceFilePath("../in.wav");
                TestAssert.Equal(Path.GetFullPath("../in.wav"), relParent, "relative ../in.wav resolved");

                string dottedMiddle = tmp.Path + Path.DirectorySeparatorChar + "sub" + Path.DirectorySeparatorChar + "." + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + "resolved.wav";
                string dottedResolved = MediaFoundationTranscoder.LocalPathToSourceFilePath(dottedMiddle);
                TestAssert.Equal(Path.GetFullPath(Path.Combine(tmp.Path, "resolved.wav")), dottedResolved, "middle dot segments normalized");

                string minPath = (Path.DirectorySeparatorChar == '\\') ? @"C:\a" : "/a";
                TestAssert.Equal(Path.GetFullPath(minPath), MediaFoundationTranscoder.LocalPathToSourceFilePath(minPath), "minimal root file path allowed");

                string[] invalidInputs = new string[]
                {
                    null,
                    "",
                    " ",
                    "   ",
                    "\t",
                    "\u3000",
                    " " + normal,
                    normal + " ",
                    "\u3000" + normal,
                    normal + "\u3000",
                    "\t" + normal,
                    normal + "\t",
                    "\uFEFF" + normal,
                    tmp.GetSubPath("mid\uFEFFname.wav"),
                    normal + "\uFEFF",
                    "\0",
                    tmp.GetSubPath("a\0b.wav"),
                    "\x01",
                    "\x07",
                    "\x08",
                    "\n",
                    "\r",
                    "\x1B",
                    "\x1F",
                    "\x7F",
                    "file:///C:/in.wav",
                    "FILE:///tmp/in.wav",
                    "file:in.wav",
                    "http://example.com/a.wav",
                    "https://example.com/a.wav",
                    "data:audio/wav;base64,AAAA",
                    "ftp://example.com/a.wav",
                    "ms-appx:///a.wav",
                    "C:audio.wav",
                    "c:audio.wav",
                    @"D:sub\audio.wav",
                    @"\\.\COM1",
                    @"\\?\C:\a.wav",
                    @"\??\C:\a.wav",
                    "//./COM1",
                    "//?/C:/a.wav",
                    "/??/C:/a.wav",
                    @"\/.\COM1",
                    @"\?/C:\a.wav",
                    @"/\.\C:\a.wav",
                    @"\\/\COM1",
                    @"C:\",
                    "C:/",
                    @"\",
                    "/",
                    Path.GetPathRoot(tmp.Path),
                    tmp.Path + Path.DirectorySeparatorChar,
                    ".",
                    "..",
                    "./",
                    "../",
                    "dir/.",
                    "dir/..",
                    @"\\server",
                    @"\\server\share",
                    @"\\server\share\"
                };

                for (int i = 0; i < invalidInputs.Length; i++)
                {
                    string candidate = invalidInputs[i];
                    string label = "invalid source path index " + i.ToString();
                    AppException ex = TestAssert.ThrowsAppError(
                        delegate() { MediaFoundationTranscoder.LocalPathToSourceFilePath(candidate); },
                        AppErrorCode.InputFileNotFound,
                        label);
                    TestAssert.False(PathSanitizer.ContainsControlOrNullChar(ex.Message), label + " message has no control char");
                    TestAssert.False(PathSanitizer.ContainsControlOrNullChar(ex.TechnicalDetail), label + " detail has no control char");
                    if (!string.IsNullOrEmpty(candidate) && candidate.Length >= 8)
                    {
                        TestAssert.DoesNotContain(ex.Message, candidate, label + " message leaks raw input");
                        TestAssert.DoesNotContain(ex.TechnicalDetail, candidate, label + " detail leaks raw input");
                    }
                }

                string uncFile = @"\\server\share\dir\file.wav";
                if (Path.DirectorySeparatorChar == '\\')
                {
                    TestAssert.Equal(Path.GetFullPath(uncFile), MediaFoundationTranscoder.LocalPathToSourceFilePath(uncFile), "Windows UNC source file path allowed");
                }
                else
                {
                    TestAssert.ThrowsAppError(
                        delegate() { MediaFoundationTranscoder.LocalPathToSourceFilePath(uncFile); },
                        AppErrorCode.InputFileNotFound,
                        "non-Windows UNC source file path rejected");
                }
            }
        }

        private static void TestMediaFoundationFileAndErrorContracts()
        {
            Type interopType = typeof(MediaFoundationInterop);

            AssertLiteralConstant<uint>(interopType, "MF_ACCESSMODE_READ", 1u);
            AssertLiteralConstant<uint>(interopType, "MF_OPENMODE_FAIL_IF_NOT_EXIST", 0u);
            AssertLiteralConstant<uint>(interopType, "MF_FILEFLAGS_NONE", 0u);
            AssertLiteralConstant<int>(interopType, "ErrorFileNotFoundHResult", unchecked((int)0x80070002));
            AssertLiteralConstant<int>(interopType, "ErrorPathNotFoundHResult", unchecked((int)0x80070003));

            TestAssert.Equal(1u, MediaFoundationInterop.MF_ACCESSMODE_READ, "MF_ACCESSMODE_READ");
            TestAssert.Equal(0u, MediaFoundationInterop.MF_OPENMODE_FAIL_IF_NOT_EXIST, "MF_OPENMODE_FAIL_IF_NOT_EXIST");
            TestAssert.Equal(0u, MediaFoundationInterop.MF_FILEFLAGS_NONE, "MF_FILEFLAGS_NONE");
            TestAssert.Equal(unchecked((int)0x80070002), MediaFoundationInterop.ErrorFileNotFoundHResult, "ErrorFileNotFoundHResult");
            TestAssert.Equal(unchecked((int)0x80070003), MediaFoundationInterop.ErrorPathNotFoundHResult, "ErrorPathNotFoundHResult");

            MethodInfo createFile = interopType.GetMethod("MFCreateFile", BindingFlags.Public | BindingFlags.Static);
            TestAssert.NotNull(createFile, "MFCreateFile method exists");
            TestAssert.Equal(typeof(int), createFile.ReturnType, "MFCreateFile return type");
            object[] createFileAttrs = createFile.GetCustomAttributes(typeof(DllImportAttribute), false);
            TestAssert.Equal(1, createFileAttrs.Length, "MFCreateFile DllImport attribute");
            DllImportAttribute createFileDll = (DllImportAttribute)createFileAttrs[0];
            TestAssert.Equal("mfplat.dll", createFileDll.Value, "MFCreateFile DLL");
            TestAssert.True(createFileDll.ExactSpelling, "MFCreateFile ExactSpelling");
            TestAssert.Equal(CharSet.Unicode, createFileDll.CharSet, "MFCreateFile CharSet.Unicode");
            ParameterInfo[] createFileParams = createFile.GetParameters();
            TestAssert.Equal(5, createFileParams.Length, "MFCreateFile parameter count");
            TestAssert.Equal(typeof(uint), createFileParams[0].ParameterType, "MFCreateFile param 0");
            TestAssert.Equal(typeof(uint), createFileParams[1].ParameterType, "MFCreateFile param 1");
            TestAssert.Equal(typeof(uint), createFileParams[2].ParameterType, "MFCreateFile param 2");
            TestAssert.Equal(typeof(string), createFileParams[3].ParameterType, "MFCreateFile param 3");
            object[] p3Marshal = createFileParams[3].GetCustomAttributes(typeof(MarshalAsAttribute), false);
            TestAssert.Equal(1, p3Marshal.Length, "MFCreateFile param 3 MarshalAs");
            TestAssert.Equal(UnmanagedType.LPWStr, ((MarshalAsAttribute)p3Marshal[0]).Value, "MFCreateFile param 3 LPWStr");
            TestAssert.Equal(typeof(IntPtr).MakeByRefType(), createFileParams[4].ParameterType, "MFCreateFile param 4");
            TestAssert.True(createFileParams[4].IsOut, "MFCreateFile param 4 IsOut");

            MethodInfo createReader = interopType.GetMethod("MFCreateSourceReaderFromByteStream", BindingFlags.Public | BindingFlags.Static);
            TestAssert.NotNull(createReader, "MFCreateSourceReaderFromByteStream method exists");
            TestAssert.Equal(typeof(int), createReader.ReturnType, "MFCreateSourceReaderFromByteStream return type");
            object[] createReaderAttrs = createReader.GetCustomAttributes(typeof(DllImportAttribute), false);
            TestAssert.Equal(1, createReaderAttrs.Length, "MFCreateSourceReaderFromByteStream DllImport attribute");
            DllImportAttribute createReaderDll = (DllImportAttribute)createReaderAttrs[0];
            TestAssert.Equal("mfreadwrite.dll", createReaderDll.Value, "MFCreateSourceReaderFromByteStream DLL");
            TestAssert.True(createReaderDll.ExactSpelling, "MFCreateSourceReaderFromByteStream ExactSpelling");
            // DllImport で CharSet を省略した場合、CLR リフレクションは CharSetNotSpec に対応する CharSet.None を返す（文字列引数なし）
            TestAssert.Equal(CharSet.None, createReaderDll.CharSet, "MFCreateSourceReaderFromByteStream CharSet.None (omitted default)");
            ParameterInfo[] createReaderParams = createReader.GetParameters();
            TestAssert.Equal(3, createReaderParams.Length, "MFCreateSourceReaderFromByteStream parameter count");
            TestAssert.Equal(typeof(IntPtr), createReaderParams[0].ParameterType, "MFCreateSourceReaderFromByteStream param 0");
            TestAssert.Equal(typeof(IMFAttributes), createReaderParams[1].ParameterType, "MFCreateSourceReaderFromByteStream param 1");
            TestAssert.Equal(typeof(IMFSourceReader).MakeByRefType(), createReaderParams[2].ParameterType, "MFCreateSourceReaderFromByteStream param 2");
            TestAssert.True(createReaderParams[2].IsOut, "MFCreateSourceReaderFromByteStream param 2 IsOut");

            MediaFoundationInterop.SafeReleaseComPointer(IntPtr.Zero);
            MediaFoundationInterop.SafeReleaseComPointer(IntPtr.Zero);
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                // 非 Windows 環境専用ガード（Windows 上ではダミーポインタを絶対解放しない）
                MediaFoundationInterop.SafeReleaseComPointer(new IntPtr(1));
            }

            TestAssert.Equal(AppErrorCode.InputFileNotFound, MediaFoundationTranscoder.MapCreateFileError(unchecked((int)0x80070002)), "ERROR_FILE_NOT_FOUND");
            TestAssert.Equal(AppErrorCode.InputFileNotFound, MediaFoundationTranscoder.MapCreateFileError(unchecked((int)0x80070003)), "ERROR_PATH_NOT_FOUND");
            TestAssert.Equal(AppErrorCode.DrmProtectedOrUnreadable, MediaFoundationTranscoder.MapCreateFileError(AtomicFileWriter.ErrorAccessDeniedHResult), "ERROR_ACCESS_DENIED");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(MediaFoundationInterop.MF_E_UNSUPPORTED_BYTESTREAM_TYPE), "MF_E_UNSUPPORTED_BYTESTREAM_TYPE");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(unchecked((int)0x80004005)), "E_FAIL");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(unchecked((int)0x80070057)), "E_INVALIDARG");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(unchecked((int)0xC00D36FA)), "MF_E_CANNOT_CREATE_SINK");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(int.MinValue), "int.MinValue");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(0), "S_OK non-throwing");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(1), "S_FALSE non-throwing");
            TestAssert.Equal(AppErrorCode.UnsupportedInputFormat, MediaFoundationTranscoder.MapCreateFileError(int.MaxValue), "int.MaxValue non-throwing");
        }

        private static void AssertLiteralConstant<T>(Type ownerType, string fieldName, T expectedValue)
        {
            FieldInfo field = ownerType.GetField(fieldName, BindingFlags.Public | BindingFlags.Static);
            TestAssert.NotNull(field, fieldName + " field exists");
            TestAssert.True(field.IsLiteral, fieldName + " is const literal");
            TestAssert.Equal(typeof(T), field.FieldType, fieldName + " field type");
            TestAssert.Equal(expectedValue, (T)field.GetRawConstantValue(), fieldName + " raw value");
        }
    }
}
