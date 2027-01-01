using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using EasyCdMp3.Core;

namespace EasyCdMp3.Tests
{
    public static class CdTocParserTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("CdTocParser: TST-021 Full TOC 正常3曲パース", TestFullTocNormal));
            tests.Add(new TestCaseEntry("CdTocParser: TST-022 バッファ境界(beLength 0/1/2/65536/65537/短小)", TestFullTocBufferBoundaries));
            tests.Add(new TestCaseEntry("CdTocParser: TST-023/024 MSF境界と0xA0/0xA1管理記述子M∈1..99", TestMsfAndControlDescriptors));
            tests.Add(new TestCaseEntry("CdTocParser: TST-025 Enhanced CD (Session 1 0xA2 真のLead-out)", TestEnhancedCdSession1LeadOut));
            tests.Add(new TestCaseEntry("CdTocParser: TST-026 ミックスドモードCD (TracksとAudioTracks分離)", TestMixedModeCdSeparation));
            tests.Add(new TestCaseEntry("CdTocParser: TST-027/028 全データCD・逆転・重複・リードアウト<=最終トラック・番号0/100拒否", TestInvalidAndDataOnlyToc));
            tests.Add(new TestCaseEntry("CdTocParser: 標準CDROM_TOC(804B)フォールバックと推測減算なし", TestStandardTocFallback));
        }

        private static byte[] BuildFullToc(byte firstSession, byte lastSession, List<byte[]> descriptors)
        {
            int bodyLen = 2 + descriptors.Count * 11;
            byte[] buf = new byte[2 + bodyLen];
            buf[0] = (byte)((bodyLen >> 8) & 0xFF);
            buf[1] = (byte)(bodyLen & 0xFF);
            buf[2] = firstSession;
            buf[3] = lastSession;
            for (int i = 0; i < descriptors.Count; i++)
            {
                Buffer.BlockCopy(descriptors[i], 0, buf, 4 + i * 11, 11);
            }
            return buf;
        }

        private static byte[] Desc(byte session, byte adr, byte control, byte point, byte m, byte s, byte f)
        {
            byte[] d = new byte[11];
            d[0] = session;
            d[1] = (byte)(((adr & 0x0F) << 4) | (control & 0x0F));
            d[3] = point;
            d[8] = m;
            d[9] = s;
            d[10] = f;
            return d;
        }

        private static void TestFullTocNormal()
        {
            List<byte[]> descs = new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 3, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 17, 0),
                Desc(1, 1, 0, 1, 0, 2, 0),
                Desc(1, 1, 0, 2, 0, 7, 0),
                Desc(1, 1, 0, 3, 0, 12, 0)
            };
            byte[] buf = BuildFullToc(1, 1, descs);
            CdToc toc = CdTocParser.ParseFullToc(buf, buf.Length);

            TestAssert.Equal(1, toc.FirstTrack, "first track");
            TestAssert.Equal(3, toc.LastTrack, "last track");
            TestAssert.Equal(3, toc.AudioTracks.Count, "3 audio tracks");
            TestAssert.Equal(0, toc.AudioTracks[0].StartLba, "t1 lba 0");
            TestAssert.Equal(375, toc.AudioTracks[0].SectorCount, "t1 5s = 375 sectors");
            TestAssert.Equal(1275, toc.LeadOutOffset, "leadout 17*75 = 1275");
            TestAssert.False(toc.IsMultiSession, "single session");
            TestAssert.True(DiscIdCalculator.IsValidDiscId(toc.DiscId), "valid DiscID");
        }

        private static void TestFullTocBufferBoundaries()
        {
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(new byte[3], 3); }, AppErrorCode.CdTocInvalid, "3 bytes rejected");
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(new byte[] { 0, 0, 1, 1 }, 4); }, AppErrorCode.CdTocInvalid, "beLength=0 rejected");
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(new byte[] { 0, 1, 1, 1 }, 4); }, AppErrorCode.CdTocInvalid, "beLength=1 rejected");
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(new byte[] { 0, 2, 1, 1 }, 4); }, AppErrorCode.CdTocInvalid, "beLength=2 (0 descriptors) rejected");

            // 2 + beLength == 65536 (上限ちょうど：beLength = 65534) が受理されること
            byte[] maxExact = new byte[65536];
            int beExact = 65534;
            maxExact[0] = (byte)((beExact >> 8) & 0xFF);
            maxExact[1] = (byte)(beExact & 0xFF);
            maxExact[2] = 1;
            maxExact[3] = 1;
            Buffer.BlockCopy(Desc(1, 1, 0, 0xA0, 1, 0, 0), 0, maxExact, 4 + 0 * 11, 11);
            Buffer.BlockCopy(Desc(1, 1, 0, 0xA1, 1, 0, 0), 0, maxExact, 4 + 1 * 11, 11);
            Buffer.BlockCopy(Desc(1, 1, 0, 0xA2, 0, 10, 0), 0, maxExact, 4 + 2 * 11, 11);
            Buffer.BlockCopy(Desc(1, 1, 0, 1, 0, 2, 0), 0, maxExact, 4 + 3 * 11, 11);
            CdToc exactToc = CdTocParser.ParseFullToc(maxExact, maxExact.Length);
            TestAssert.Equal(1, exactToc.AudioTracks.Count, "2+beLength==65536 accepted");

            // 2 + beLength = 65537 => beLength = 65535
            byte[] over = new byte[15];
            over[0] = 0xFF;
            over[1] = 0xFF;
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(over, over.Length); }, AppErrorCode.CdTocInvalid, "2+beLength=65537 rejected");

            // 15B (端数のみで記述子 1 件は可だが 0xA0/A1/A2 欠落で拒否)
            byte[] trunc = new byte[15];
            trunc[0] = 0x00;
            trunc[1] = 0x0D;
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(trunc, 15); }, AppErrorCode.CdTocInvalid, "incomplete descriptors rejected");
        }

        private static void TestMsfAndControlDescriptors()
        {
            int off;
            TestAssert.True(CdTocParser.TryMsfToOffset(0, 2, 0, out off) && off == 150, "offset 150 allowed");
            TestAssert.False(CdTocParser.TryMsfToOffset(0, 1, 74, out off), "offset 149 rejected");
            TestAssert.True(CdTocParser.TryMsfToOffset(1, 59, 74, out off), "S=59 F=74 allowed");
            TestAssert.False(CdTocParser.TryMsfToOffset(1, 60, 0, out off), "S=60 rejected");
            TestAssert.False(CdTocParser.TryMsfToOffset(1, 0, 75, out off), "F=75 rejected");

            // 0xA0/0xA1 は MSF 検証せず M ∈ 1..99 のみ（S=99, F=99 でも受理！）
            List<byte[]> validControl = new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 99, 99),
                Desc(1, 1, 0, 0xA1, 1, 99, 99),
                Desc(1, 1, 0, 0xA2, 0, 10, 0),
                Desc(1, 1, 0, 1, 0, 2, 0),
                Desc(1, 5, 0, 0xB0, 255, 99, 99), // Adr != 1 はスキップ
                Desc(2, 1, 4, 2, 255, 99, 99)     // Session 2 はスキップ
            };
            byte[] buf = BuildFullToc(1, 2, validControl);
            CdToc toc = CdTocParser.ParseFullToc(buf, buf.Length);
            TestAssert.True(toc.IsMultiSession, "multi-session flagged");
            TestAssert.Equal(1, toc.AudioTracks.Count, "1 audio track");

            // 0xA0 M=0 / M=100、0xA1 M=0 / M=100 拒否
            byte[][] badControlCases = new byte[][]
            {
                BuildFullToc(1, 1, new List<byte[]> { Desc(1, 1, 0, 0xA0, 0, 0, 0), Desc(1, 1, 0, 0xA1, 1, 0, 0), Desc(1, 1, 0, 0xA2, 0, 10, 0), Desc(1, 1, 0, 1, 0, 2, 0) }),
                BuildFullToc(1, 1, new List<byte[]> { Desc(1, 1, 0, 0xA0, 100, 0, 0), Desc(1, 1, 0, 0xA1, 1, 0, 0), Desc(1, 1, 0, 0xA2, 0, 10, 0), Desc(1, 1, 0, 1, 0, 2, 0) }),
                BuildFullToc(1, 1, new List<byte[]> { Desc(1, 1, 0, 0xA0, 1, 0, 0), Desc(1, 1, 0, 0xA1, 0, 0, 0), Desc(1, 1, 0, 0xA2, 0, 10, 0), Desc(1, 1, 0, 1, 0, 2, 0) }),
                BuildFullToc(1, 1, new List<byte[]> { Desc(1, 1, 0, 0xA0, 1, 0, 0), Desc(1, 1, 0, 0xA1, 100, 0, 0), Desc(1, 1, 0, 0xA2, 0, 10, 0), Desc(1, 1, 0, 1, 0, 2, 0) })
            };
            for (int i = 0; i < badControlCases.Length; i++)
            {
                byte[] bad = badControlCases[i];
                TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(bad, bad.Length); }, AppErrorCode.CdTocInvalid, "bad 0xA0/0xA1 case " + i);
            }
        }

        private static void TestEnhancedCdSession1LeadOut()
        {
            List<byte[]> descs = new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 2, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 12, 0), // Session 1 真の Lead-out (900)
                Desc(1, 1, 0, 1, 0, 2, 0),
                Desc(1, 1, 0, 2, 0, 7, 0),
                Desc(2, 1, 4, 0xA0, 3, 0, 0),
                Desc(2, 1, 4, 0xA1, 3, 0, 0),
                Desc(2, 1, 4, 0xA2, 10, 0, 0),
                Desc(2, 1, 4, 3, 5, 0, 0)
            };
            byte[] buf = BuildFullToc(1, 2, descs);
            CdToc toc = CdTocParser.ParseFullToc(buf, buf.Length);
            TestAssert.True(toc.IsMultiSession, "Enhanced CD marked multisession");
            TestAssert.Equal(900, toc.LeadOutOffset, "uses Session 1 0xA2 exact lead-out");
            TestAssert.Equal(2, toc.Tracks.Count, "only Session 1 tracks");
            TestAssert.Equal(2, toc.AudioTracks.Count, "2 audio tracks");
            TestAssert.Equal(375, toc.AudioTracks[1].SectorCount, "no -11400 subtraction");
        }

        private static void TestMixedModeCdSeparation()
        {
            List<byte[]> descs = new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 3, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 17, 0),
                Desc(1, 1, 4, 1, 0, 2, 0), // Track 1 = Data (Control 0x04)
                Desc(1, 1, 0, 2, 0, 7, 0), // Track 2 = Audio
                Desc(1, 1, 0, 3, 0, 12, 0) // Track 3 = Audio
            };
            byte[] buf = BuildFullToc(1, 1, descs);
            CdToc toc = CdTocParser.ParseFullToc(buf, buf.Length);
            TestAssert.Equal(3, toc.Tracks.Count, "Tracks keeps Track 1 data for DiscID");
            TestAssert.Equal(2, toc.AudioTracks.Count, "AudioTracks excludes Track 1 data");
            TestAssert.Equal(2, toc.AudioTracks[0].TrackNumber, "first audio track is #2");
        }

        private static void TestInvalidAndDataOnlyToc()
        {
            List<byte[]> dataOnly = new List<byte[]>
            {
                Desc(1, 1, 4, 0xA0, 1, 0, 0),
                Desc(1, 1, 4, 0xA1, 1, 0, 0),
                Desc(1, 1, 4, 0xA2, 0, 10, 0),
                Desc(1, 1, 4, 1, 0, 2, 0)
            };
            byte[] b1 = BuildFullToc(1, 1, dataOnly);
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(b1, b1.Length); }, AppErrorCode.CdDataOnly, "data-only CD");

            // 逆転 LBA
            byte[] b2 = BuildFullToc(1, 1, new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 2, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 20, 0),
                Desc(1, 1, 0, 1, 0, 10, 0),
                Desc(1, 1, 0, 2, 0, 5, 0)
            });
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(b2, b2.Length); }, AppErrorCode.CdTocInvalid, "reversed LBA");

            // 重複トラック番号
            byte[] b3 = BuildFullToc(1, 1, new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 1, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 10, 0),
                Desc(1, 1, 0, 1, 0, 2, 0),
                Desc(1, 1, 0, 1, 0, 4, 0)
            });
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(b3, b3.Length); }, AppErrorCode.CdTocInvalid, "duplicate track");

            // リードアウト == 最終トラック開始 LBA / < 最終トラック開始 LBA
            byte[] loEq = BuildFullToc(1, 1, new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 1, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 5, 0),
                Desc(1, 1, 0, 1, 0, 5, 0)
            });
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(loEq, loEq.Length); }, AppErrorCode.CdTocInvalid, "lead-out == last track");

            byte[] loLess = BuildFullToc(1, 1, new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 1, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 4, 0),
                Desc(1, 1, 0, 1, 0, 5, 0)
            });
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(loLess, loLess.Length); }, AppErrorCode.CdTocInvalid, "lead-out < last track");

            // 標準 TOC のトラック番号 0 / 100 拒否
            byte[] std0 = new byte[804];
            std0[0] = 0; std0[1] = 18; std0[2] = 0; std0[3] = 1;
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseStandardToc(std0, 20); }, AppErrorCode.CdTocInvalid, "standard TOC track 0 rejected");

            byte[] std100 = new byte[804];
            std100[0] = 0; std100[1] = 18; std100[2] = 1; std100[3] = 100;
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseStandardToc(std100, 20); }, AppErrorCode.CdTocInvalid, "standard TOC track 100 rejected");

            // Full TOC でトラック番号 100 混入（point=100 は範囲外無視されるため 0xA1=99 時に 100 が記述子欠落扱いか、point=2 で 0xA1=1 時に範囲外拒否）
            byte[] extraTrack = BuildFullToc(1, 1, new List<byte[]>
            {
                Desc(1, 1, 0, 0xA0, 1, 0, 0),
                Desc(1, 1, 0, 0xA1, 1, 0, 0),
                Desc(1, 1, 0, 0xA2, 0, 10, 0),
                Desc(1, 1, 0, 1, 0, 2, 0),
                Desc(1, 1, 0, 2, 0, 5, 0)
            });
            TestAssert.ThrowsAppError(delegate() { CdTocParser.ParseFullToc(extraTrack, extraTrack.Length); }, AppErrorCode.CdTocInvalid, "track outside First..Last rejected");
        }

        private static void TestStandardTocFallback()
        {
            byte[] std = new byte[804];
            int bodyLen = 2 + 3 * 8;
            std[0] = (byte)((bodyLen >> 8) & 0xFF);
            std[1] = (byte)(bodyLen & 0xFF);
            std[2] = 1;
            std[3] = 2;
            // Track 1 Audio at 00:02:00 (150)
            std[4 + 1] = 0x10;
            std[4 + 2] = 1;
            std[4 + 5] = 0; std[4 + 6] = 2; std[4 + 7] = 0;
            // Track 2 Data at 00:07:00 (525)
            std[12 + 1] = 0x14;
            std[12 + 2] = 2;
            std[12 + 5] = 0; std[12 + 6] = 7; std[12 + 7] = 0;
            // Lead-out 0xAA at 00:12:00 (900)
            std[20 + 1] = 0x14;
            std[20 + 2] = 0xAA;
            std[20 + 5] = 0; std[20 + 6] = 12; std[20 + 7] = 0;

            CdToc toc = CdTocParser.ParseStandardToc(std, 4 + 3 * 8);
            TestAssert.True(toc.UsedFallbackStandardToc, "fallback flag true");
            TestAssert.True(toc.HasAmbiguousSessionBoundary, "audio-to-data boundary flagged");
            TestAssert.Equal(1, toc.AudioTracks.Count, "1 audio track");
            TestAssert.Equal(375, toc.AudioTracks[0].SectorCount, "ended at next data track without -11400");
        }
    }

    public static class DiscIdCalculatorTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("DiscIdCalculator: TST-031/033 既知基準ベクトル完全一致・+/_/=-置換検証", TestComputeAndFormat));
            tests.Add(new TestCaseEntry("DiscIdCalculator: TST-032 不正DiscID形式拒否", TestInvalidDiscIdStrings));
        }

        private static void TestComputeAndFormat()
        {
            // 独立算出ベクトル: leadout=909, t1=150 (Data), t2=525 (Audio)
            // Base64原値 = "gv/vKZRmsYLMz+hdAyf3Q1IaMmo=" ('/', '+', '=' をすべて含む)
            CdToc toc = new CdToc();
            toc.FirstTrack = 1;
            toc.LastTrack = 2;
            toc.LeadOutOffset = 909;
            CdTrack t1 = new CdTrack(); t1.TrackNumber = 1; t1.StartLba = 0; t1.IsAudio = false;
            CdTrack t2 = new CdTrack(); t2.TrackNumber = 2; t2.StartLba = 375; t2.IsAudio = true;
            toc.Tracks.Add(t1);
            toc.Tracks.Add(t2);
            toc.AudioTracks.Add(t2);

            string hex = DiscIdCalculator.BuildTocHexString(toc);
            TestAssert.Equal(804, hex.Length, "804 hex chars");
            TestAssert.True(hex.StartsWith("01020000038D000000960000020D", StringComparison.Ordinal), "uppercase hex prefix matches mixed-mode offsets");

            string discId = DiscIdCalculator.ComputeDiscId(toc);
            TestAssert.Equal("gv_vKZRmsYLMz.hdAyf3Q1IaMmo-", discId, "exact known MusicBrainz vector with _ . - replacements");

            // テスト内別計算 SHA-1 との完全一致確認
            byte[] sha;
            using (SHA1 sha1 = SHA1.Create())
            {
                sha = sha1.ComputeHash(Encoding.ASCII.GetBytes(hex));
            }
            string rawB64 = Convert.ToBase64String(sha);
            TestAssert.Contains(rawB64, "+", "raw base64 contains +");
            TestAssert.Contains(rawB64, "/", "raw base64 contains /");
            TestAssert.Contains(rawB64, "=", "raw base64 contains =");
            TestAssert.Equal(rawB64.Replace('+', '.').Replace('/', '_').Replace('=', '-'), discId, "independent SHA-1 match");
        }

        private static void TestInvalidDiscIdStrings()
        {
            TestAssert.False(DiscIdCalculator.IsValidDiscId(null), "null");
            TestAssert.False(DiscIdCalculator.IsValidDiscId(""), "empty");
            TestAssert.False(DiscIdCalculator.IsValidDiscId(new string('A', 27)), "27 chars");
            TestAssert.False(DiscIdCalculator.IsValidDiscId(new string('A', 29)), "29 chars");
            TestAssert.False(DiscIdCalculator.IsValidDiscId(new string('A', 27) + "+"), "plus rejected");
            TestAssert.False(DiscIdCalculator.IsValidDiscId(new string('A', 27) + "/"), "slash rejected");
            TestAssert.False(DiscIdCalculator.IsValidDiscId(new string('A', 27) + "="), "equals rejected");
        }
    }

    public static class PcmConverterTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("PcmConverter: TST-034 Int16/Int24最小最大符号拡張/Int32→Int16 LE", TestIntegerEncodings));
            tests.Add(new TestCaseEntry("PcmConverter: TST-035 Float32 NaN/±Inf/クランプ", TestFloat32SpecialValues));
            tests.Add(new TestCaseEntry("PcmConverter: TST-036/037 Int24端数キャリーオーバー・inFrames==0早期リターン", TestCarryOverAndZeroFrames));
            tests.Add(new TestCaseEntry("PcmConverter: TST-038 1->2/2->1/3ch/6ch係数/8ch係数/10ch/32chダウンミックス", TestChannelMixing));
            tests.Add(new TestCaseEntry("PcmConverter: TST-039 44.1k<->48k / 22.05k->44.1k / 長尺・互いに素・端数inFrames=0継続", TestResamplingContinuity));
            tests.Add(new TestCaseEntry("PcmConverter: TST-040 範囲外SR/ch・未知bitsPerSample・未定義encoding拒否", TestFormatValidation));
        }

        private static short ReadInt16Le(byte[] data, int offset)
        {
            return (short)(data[offset] | (data[offset + 1] << 8));
        }

        private static void WriteInt16(byte[] data, int index, short value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, data, index * 2, 2);
        }

        private static void TestIntegerEncodings()
        {
            // Int16 min / 0 / max
            PcmConverter c16 = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 44100, 1), 44100, 1);
            byte[] in16 = new byte[6];
            WriteInt16(in16, 0, short.MinValue);
            WriteInt16(in16, 1, 0);
            WriteInt16(in16, 2, short.MaxValue);
            byte[] out16 = c16.Convert(in16, 0, in16.Length);
            TestAssert.Equal(-32768, (int)ReadInt16Le(out16, 0), "Int16 min");
            TestAssert.Equal(0, (int)ReadInt16Le(out16, 2), "Int16 zero");
            TestAssert.Equal(32767, (int)ReadInt16Le(out16, 4), "Int16 max");

            // Int24 min (-8388608), -0.5 (-4194304), 0, +0.5 (+4194304), max (+8388607)
            PcmConverter c24 = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int24, 44100, 1), 44100, 1);
            byte[] in24 = new byte[]
            {
                0x00, 0x00, 0x80,
                0x00, 0x00, 0xC0,
                0x00, 0x00, 0x00,
                0x00, 0x00, 0x40,
                0xFF, 0xFF, 0x7F
            };
            byte[] out24 = c24.Convert(in24, 0, in24.Length);
            TestAssert.Equal(-32768, (int)ReadInt16Le(out24, 0), "Int24 min");
            TestAssert.Equal(-16384, (int)ReadInt16Le(out24, 2), "Int24 -0.5 sign-extended");
            TestAssert.Equal(0, (int)ReadInt16Le(out24, 4), "Int24 zero");
            TestAssert.Equal(16384, (int)ReadInt16Le(out24, 6), "Int24 +0.5");
            TestAssert.Equal(32767, (int)ReadInt16Le(out24, 8), "Int24 max");

            // Int32 min / 0 / max
            PcmConverter c32 = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int32, 44100, 1), 44100, 1);
            byte[] in32 = new byte[12];
            Buffer.BlockCopy(BitConverter.GetBytes(int.MinValue), 0, in32, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(0), 0, in32, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(int.MaxValue), 0, in32, 8, 4);
            byte[] out32 = c32.Convert(in32, 0, in32.Length);
            TestAssert.Equal(-32768, (int)ReadInt16Le(out32, 0), "Int32 min");
            TestAssert.Equal(0, (int)ReadInt16Le(out32, 2), "Int32 zero");
            TestAssert.Equal(32767, (int)ReadInt16Le(out32, 4), "Int32 max");
        }

        private static void TestFloat32SpecialValues()
        {
            float[] vals = new float[] { 0.0f, 0.5f, -0.5f, 1.0f, -1.0f, 1.5f, -1.5f, float.NaN, float.PositiveInfinity, float.NegativeInfinity };
            byte[] input = new byte[vals.Length * 4];
            for (int i = 0; i < vals.Length; i++)
            {
                Buffer.BlockCopy(BitConverter.GetBytes(vals[i]), 0, input, i * 4, 4);
            }

            PcmConverter conv = new PcmConverter(new PcmFormat(PcmSampleEncoding.Float32, 44100, 1), 44100, 1);
            byte[] output = conv.Convert(input, 0, input.Length);
            TestAssert.Equal(0, (int)ReadInt16Le(output, 0), "0.0");
            TestAssert.Equal(16384, (int)ReadInt16Le(output, 2), "0.5");
            TestAssert.Equal(-16384, (int)ReadInt16Le(output, 4), "-0.5");
            TestAssert.Equal(32767, (int)ReadInt16Le(output, 6), "1.0");
            TestAssert.Equal(-32768, (int)ReadInt16Le(output, 8), "-1.0");
            TestAssert.Equal(32767, (int)ReadInt16Le(output, 10), "1.5 clamped");
            TestAssert.Equal(-32768, (int)ReadInt16Le(output, 12), "-1.5 clamped");
            TestAssert.Equal(0, (int)ReadInt16Le(output, 14), "NaN -> 0");
            TestAssert.Equal(32767, (int)ReadInt16Le(output, 16), "+Inf -> 32767");
            TestAssert.Equal(-32768, (int)ReadInt16Le(output, 18), "-Inf -> -32768");
        }

        private static void TestCarryOverAndZeroFrames()
        {
            byte[] full = new byte[60];
            for (int i = 0; i < 10; i++)
            {
                full[i * 6 + 2] = (byte)(i * 8);
                full[i * 6 + 5] = (byte)(i * 6);
            }

            PcmConverter bulk = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int24, 44100, 2), 44100, 2);
            byte[] expected = bulk.Convert(full, 0, full.Length);

            PcmConverter split = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int24, 44100, 2), 44100, 2);
            TestAssert.Equal(0, split.Convert(new byte[0], 0, 0).Length, "empty input");
            TestAssert.Equal(0, split.Convert(full, 0, 4).Length, "partial <1 frame returns empty");

            int[] sizes = new int[] { 2, 1, 5, 7, 11, 30 };
            int pos = 4;
            using (MemoryStream ms = new MemoryStream())
            {
                for (int i = 0; i < sizes.Length; i++)
                {
                    int len = Math.Min(sizes[i], full.Length - pos);
                    if (len > 0)
                    {
                        byte[] part = split.Convert(full, pos, len);
                        ms.Write(part, 0, part.Length);
                        pos += len;
                    }
                }
                TestAssert.BytesEqual(expected, ms.ToArray(), "carry-over split matches bulk");
            }
        }

        private static void TestChannelMixing()
        {
            // 1 -> 2
            PcmConverter m2s = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 44100, 1), 44100, 2);
            byte[] out12 = m2s.Convert(BitConverter.GetBytes((short)10000), 0, 2);
            TestAssert.Equal(10000, (int)ReadInt16Le(out12, 0), "1->2 L");
            TestAssert.Equal(10000, (int)ReadInt16Le(out12, 2), "1->2 R");

            // 2 -> 1 (Stereo -> Mono)
            byte[] st = new byte[4];
            WriteInt16(st, 0, 10000);
            WriteInt16(st, 1, 20000);
            PcmConverter s2m = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 44100, 2), 44100, 1);
            byte[] out21 = s2m.Convert(st, 0, st.Length);
            TestAssert.Equal(15000, (int)ReadInt16Le(out21, 0), "2->1 average");

            // 6ch (5.1ch 通常信号係数検証 + LFE 除外)
            double fl = 0.8, fr = 0.6, fc = 0.5, lfe = 0.9, bl = 0.4, br = 0.2;
            byte[] in6 = EncodeFloatFrame(new float[] { (float)fl, (float)fr, (float)fc, (float)lfe, (float)bl, (float)br });
            PcmConverter c6 = new PcmConverter(new PcmFormat(PcmSampleEncoding.Float32, 44100, 6), 44100, 2);
            byte[] out6 = c6.Convert(in6, 0, in6.Length);
            int exp6L = (int)Math.Round(((fl + 0.7071 * fc + 0.7071 * bl) * 0.4142) * 32767.0);
            int exp6R = (int)Math.Round(((fr + 0.7071 * fc + 0.7071 * br) * 0.4142) * 32767.0);
            TestAssert.True(Math.Abs(ReadInt16Le(out6, 0) - exp6L) <= 1, "5.1 L coefficient");
            TestAssert.True(Math.Abs(ReadInt16Le(out6, 2) - exp6R) <= 1, "5.1 R coefficient");

            // 8ch (7.1ch 通常信号係数検証 + LFE 除外)
            double sl = 0.3, sr = 0.5;
            byte[] in8 = EncodeFloatFrame(new float[] { (float)fl, (float)fr, (float)fc, (float)lfe, (float)bl, (float)br, (float)sl, (float)sr });
            PcmConverter c8 = new PcmConverter(new PcmFormat(PcmSampleEncoding.Float32, 44100, 8), 44100, 2);
            byte[] out8 = c8.Convert(in8, 0, in8.Length);
            int exp8L = (int)Math.Round(((fl + 0.7071 * fc + 0.7071 * bl + 0.7071 * sl) * 0.3204) * 32767.0);
            int exp8R = (int)Math.Round(((fr + 0.7071 * fc + 0.7071 * br + 0.7071 * sr) * 0.3204) * 32767.0);
            TestAssert.True(Math.Abs(ReadInt16Le(out8, 0) - exp8L) <= 1, "7.1 L coefficient");
            TestAssert.True(Math.Abs(ReadInt16Le(out8, 2) - exp8R) <= 1, "7.1 R coefficient");

            // 3ch / 10ch / 32ch -> Stereo
            int[] multiChs = new int[] { 3, 10, 32 };
            for (int m = 0; m < multiChs.Length; m++)
            {
                int chCount = multiChs[m];
                byte[] frame = new byte[chCount * 2];
                for (int c = 0; c < chCount; c++)
                {
                    WriteInt16(frame, c, 10000);
                }
                PcmConverter cm = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 44100, chCount), 44100, 2);
                byte[] om = cm.Convert(frame, 0, frame.Length);
                TestAssert.Equal(4, om.Length, chCount + "ch->2ch frame bytes");
                TestAssert.True(ReadInt16Le(om, 0) > 0 && ReadInt16Le(om, 2) > 0, chCount + "ch non-silent");
            }
        }

        private static byte[] EncodeFloatFrame(float[] samples)
        {
            byte[] buf = new byte[samples.Length * 4];
            for (int i = 0; i < samples.Length; i++)
            {
                Buffer.BlockCopy(BitConverter.GetBytes(samples[i]), 0, buf, i * 4, 4);
            }
            return buf;
        }

        private static void TestResamplingContinuity()
        {
            // 44.1kHz -> 48kHz (長尺 2 秒分 + 端数分割 + リサンプリング中の inFrames==0 投入)
            AssertResampleMatchesBulk(44100, 48000, 44100 * 2, 137, true);
            // 48kHz -> 44.1kHz (1 フレーム分割含む)
            AssertResampleMatchesBulk(48000, 44100, 4800, 2, false);
            // 互いに素に近いレート (44100 -> 32003)
            AssertResampleMatchesBulk(44100, 32003, 4410, 199, true);

            // 22.05kHz -> 44.1kHz 分割 vs 一括・線形補間値・Flush 残余値検証
            byte[] seq = new byte[8]; // 4 frames: 0, 1000, 2000, 3000
            WriteInt16(seq, 0, 0);
            WriteInt16(seq, 1, 1000);
            WriteInt16(seq, 2, 2000);
            WriteInt16(seq, 3, 3000);

            PcmConverter bulk22 = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 22050, 1), 44100, 1);
            byte[] exp22 = Concat(bulk22.Convert(seq, 0, seq.Length), bulk22.Flush());
            TestAssert.Equal(16, exp22.Length, "4 frames at 2x -> 8 frames (16B)");
            TestAssert.Equal(0, (int)ReadInt16Le(exp22, 0), "interp[0]=0");
            TestAssert.Equal(500, (int)ReadInt16Le(exp22, 2), "interp[1]=500");
            TestAssert.Equal(1000, (int)ReadInt16Le(exp22, 4), "interp[2]=1000");
            TestAssert.Equal(1500, (int)ReadInt16Le(exp22, 6), "interp[3]=1500");
            TestAssert.Equal(3000, (int)ReadInt16Le(exp22, 12), "flush[6]=3000");
            TestAssert.Equal(3000, (int)ReadInt16Le(exp22, 14), "flush[7]=3000");

            PcmConverter split22 = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 22050, 1), 44100, 1);
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] a = split22.Convert(seq, 0, 3); // 1 frame + 1B carry
                byte[] b = split22.Convert(seq, 3, 0); // empty while _hasPrevFrame==true
                byte[] c = split22.Convert(seq, 3, 1); // 1B carry completed -> 1 frame
                byte[] d = split22.Convert(seq, 4, 1); // <1 frame carry -> inFrames==0
                byte[] e = split22.Convert(seq, 5, 3); // remaining
                byte[] fl = split22.Flush();
                TestAssert.Equal(0, b.Length, "empty chunk returns 0B");
                TestAssert.Equal(0, d.Length, "partial chunk returns 0B without state corruption");
                ms.Write(a, 0, a.Length);
                ms.Write(c, 0, c.Length);
                ms.Write(e, 0, e.Length);
                ms.Write(fl, 0, fl.Length);
                TestAssert.BytesEqual(exp22, ms.ToArray(), "22.05k->44.1k split matches bulk");
                TestAssert.Equal(0, split22.Flush().Length, "second Flush empty");
            }
        }

        private static void AssertResampleMatchesBulk(int inRate, int outRate, int inFrames, int chunkBytes, bool injectZeroFrames)
        {
            byte[] sine = new byte[inFrames * 2];
            for (int i = 0; i < inFrames; i++)
            {
                short s = (short)Math.Round(Math.Sin(2.0 * Math.PI * 440.0 * i / inRate) * 16000.0);
                WriteInt16(sine, i, s);
            }

            PcmConverter bulk = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, inRate, 1), outRate, 1);
            byte[] bulkOut = Concat(bulk.Convert(sine, 0, sine.Length), bulk.Flush());

            PcmConverter chunked = new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, inRate, 1), outRate, 1);
            using (MemoryStream ms = new MemoryStream())
            {
                int pos = 0;
                int iter = 0;
                while (pos < sine.Length)
                {
                    if (injectZeroFrames && iter == 5)
                    {
                        TestAssert.Equal(0, chunked.Convert(new byte[0], 0, 0).Length, "mid-stream empty");
                    }
                    int len = Math.Min(chunkBytes, sine.Length - pos);
                    byte[] p = chunked.Convert(sine, pos, len);
                    ms.Write(p, 0, p.Length);
                    pos += len;
                    iter++;
                }
                byte[] fl = chunked.Flush();
                ms.Write(fl, 0, fl.Length);
                TestAssert.BytesEqual(bulkOut, ms.ToArray(), string.Format("resample {0}->{1} chunk={2} matches bulk", inRate, outRate, chunkBytes));
            }
        }

        private static void TestFormatValidation()
        {
            TestAssert.Throws<ArgumentOutOfRangeException>(delegate() { new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 999, 1), 44100, 1); }, "sr 999");
            TestAssert.Throws<ArgumentOutOfRangeException>(delegate() { new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 384001, 1), 44100, 1); }, "sr 384001");
            TestAssert.Throws<ArgumentOutOfRangeException>(delegate() { new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 44100, 0), 44100, 1); }, "ch 0");
            TestAssert.Throws<ArgumentOutOfRangeException>(delegate() { new PcmConverter(new PcmFormat(PcmSampleEncoding.Int16, 44100, 33), 44100, 1); }, "ch 33");
            TestAssert.Throws<ArgumentOutOfRangeException>(delegate() { new PcmConverter(new PcmFormat((PcmSampleEncoding)99, 44100, 1), 44100, 1); }, "unknown encoding");
            TestAssert.Throws<NotSupportedException>(delegate() { PcmConverter.ValidateEncodingAndBits(PcmSampleEncoding.Float32, 16); }, "Float32 with 16 bits");
            TestAssert.Throws<NotSupportedException>(delegate() { PcmConverter.ValidateEncodingAndBits(PcmSampleEncoding.Int16, 8); }, "Int16 with 8 bits");
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }
    }
}
