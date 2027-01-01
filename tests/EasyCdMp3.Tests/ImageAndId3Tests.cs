using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using EasyCdMp3.Core;

namespace EasyCdMp3.Tests
{
    public static class ImageValidatorTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("ImageValidator: TST-083 0B・5MBちょうど・5MB+1B境界", TestSizeBoundaries));
            tests.Add(new TestCaseEntry("ImageValidator: TST-084 MIME・マジックバイト偽装(GIF/BMP含む)拒否", TestMimeAndMagicMismatch));
            tests.Add(new TestCaseEntry("ImageValidator: TST-085 PNG IHDR / JPEG SOF 解像度1..4096・欠損拒否", TestDimensionBoundaries));
        }

        private static void TestSizeBoundaries()
        {
            TestAssert.False(ImageValidator.Validate(new byte[0], "image/png").IsValid, "0B rejected");
            byte[] exact5mb = TestFixtures.CreateMinimalPng(16, 16, ImageValidator.MaxImageBytes - 33);
            TestAssert.Equal(ImageValidator.MaxImageBytes, exact5mb.Length, "5MB exact");
            TestAssert.True(ImageValidator.Validate(exact5mb, "image/png").IsValid, "5MB exact accepted");

            byte[] over5mb = TestFixtures.CreateMinimalPng(16, 16, ImageValidator.MaxImageBytes - 33 + 1);
            TestAssert.False(ImageValidator.Validate(over5mb, "image/png").IsValid, "5MB+1 rejected");
        }

        private static void TestMimeAndMagicMismatch()
        {
            byte[] png = TestFixtures.CreateMinimalPng(16, 16, 0);
            byte[] jpg = TestFixtures.CreateMinimalJpeg(16, 16, 0xC0, 0);
            TestAssert.True(ImageValidator.Validate(png, "image/png").IsValid, "png valid");
            TestAssert.True(ImageValidator.Validate(jpg, "image/jpeg").IsValid, "jpeg valid");
            TestAssert.True(ImageValidator.Validate(jpg, "image/jpg").IsValid, "jpg alias valid");
            TestAssert.True(ImageValidator.Validate(jpg, "").IsValid, "empty content-type allowed when magic valid");

            TestAssert.False(ImageValidator.Validate(png, "image/jpeg").IsValid, "png disguised as jpeg rejected");
            TestAssert.False(ImageValidator.Validate(jpg, "image/png").IsValid, "jpeg disguised as png rejected");
            TestAssert.False(ImageValidator.Validate(Encoding.UTF8.GetBytes("<svg></svg>"), "image/svg+xml").IsValid, "svg rejected");
            TestAssert.False(ImageValidator.Validate(Encoding.UTF8.GetBytes("<html></html>"), "text/html").IsValid, "html rejected");

            byte[] gif = Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00\x00\x00\x00;");
            byte[] bmp = new byte[] { (byte)'B', (byte)'M', 0x36, 0x00, 0x00, 0x00, 0, 0, 0, 0, 0x36, 0, 0, 0 };
            TestAssert.False(ImageValidator.Validate(gif, "image/jpeg").IsValid, "GIF disguised as JPEG rejected");
            TestAssert.False(ImageValidator.Validate(gif, "image/gif").IsValid, "GIF rejected");
            TestAssert.False(ImageValidator.Validate(bmp, "image/png").IsValid, "BMP disguised as PNG rejected");
            TestAssert.False(ImageValidator.Validate(bmp, "").IsValid, "BMP rejected");
        }

        private static void TestDimensionBoundaries()
        {
            TestAssert.True(ImageValidator.Validate(TestFixtures.CreateMinimalPng(1, 1, 0), "image/png").IsValid, "png 1x1");
            TestAssert.True(ImageValidator.Validate(TestFixtures.CreateMinimalPng(4096, 4096, 0), "image/png").IsValid, "png 4096x4096");
            TestAssert.False(ImageValidator.Validate(TestFixtures.CreateMinimalPng(0, 100, 0), "image/png").IsValid, "png 0x100");
            TestAssert.False(ImageValidator.Validate(TestFixtures.CreateMinimalPng(4097, 1, 0), "image/png").IsValid, "png 4097x1");

            TestAssert.True(ImageValidator.Validate(TestFixtures.CreateMinimalJpeg(1, 1, 0xC0, 0), "image/jpeg").IsValid, "jpg 1x1");
            TestAssert.True(ImageValidator.Validate(TestFixtures.CreateMinimalJpeg(4096, 4096, 0xC2, 0), "image/jpeg").IsValid, "jpg progressive 4096");
            TestAssert.False(ImageValidator.Validate(TestFixtures.CreateMinimalJpeg(4097, 1, 0xC0, 0), "image/jpeg").IsValid, "jpg 4097");
            TestAssert.False(ImageValidator.Validate(TestFixtures.CreateMinimalJpeg(0, 10, 0xC0, 0), "image/jpeg").IsValid, "jpg 0x10");

            byte[] truncPng = new byte[20];
            Buffer.BlockCopy(TestFixtures.CreateMinimalPng(16, 16, 0), 0, truncPng, 0, 20);
            TestAssert.False(ImageValidator.Validate(truncPng, "image/png").IsValid, "truncated png rejected");

            byte[] noSofJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
            TestAssert.False(ImageValidator.Validate(noSofJpeg, "image/jpeg").IsValid, "no SOF jpeg rejected");
        }
    }

    public static class Id3v2Tests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("Id3v2: TST-071/072/073/074 ID3v2.3生成・日本語UTF-16/PNG&JPEG APIC往復", TestRoundTripV23));
            tests.Add(new TestCaseEntry("Id3v2: TST-075/076 v2.4 Syncsafe・TDRC先頭4桁・UTF-16BE(0x01/0x02)/UTF-8/2B境界NUL", TestV24AndEncodings));
            tests.Add(new TestCaseEntry("Id3v2: TST-077/078/079 不正Syncsafe・連続4/5タグ・32MB超・16MB境界・257件目TPE1無視", TestSecurityLimits));
            tests.Add(new TestCaseEntry("Id3v2: TST-080/081 破損APICスキップ継続・タグなし/切断耐性", TestCorruptedApicAndEdgeCases));
            tests.Add(new TestCaseEntry("Id3v2: TST-086 Builder内部ImageValidator再検証拒否", TestBuilderRevalidatesImage));
        }

        private static void TestRoundTripV23()
        {
            byte[] png = TestFixtures.CreateMinimalPng(32, 32, 0);
            TrackMetadata meta = new TrackMetadata();
            meta.Title = "日本の歌♪ 鷗外 \uD83C\uDFB5";
            meta.Artist = "テスト歌手";
            meta.Album = "名盤アルバム";
            meta.TrackNumber = 3;
            meta.TrackTotal = 12;
            meta.Year = 2025;
            meta.CoverImageBytes = png;
            meta.CoverMimeType = "image/png";

            byte[] tag = Id3v2Builder.BuildTagBytes(meta);
            TestAssert.Equal((byte)'I', tag[0], "ID3 magic");
            TestAssert.Equal((byte)'D', tag[1], "ID3 magic");
            TestAssert.Equal((byte)'3', tag[2], "ID3 magic");
            TestAssert.Equal((byte)0x03, tag[3], "v2.3");
            TestAssert.Equal((byte)0x00, tag[4], "rev 0");

            using (MemoryStream ms = new MemoryStream(tag))
            {
                TrackMetadata readBack = Id3v2Reader.ReadFromStream(ms, null);
                TestAssert.Equal(meta.Title, readBack.Title, "title round-trip");
                TestAssert.Equal(meta.Artist, readBack.Artist, "artist round-trip");
                TestAssert.Equal(meta.Album, readBack.Album, "album round-trip");
                TestAssert.Equal(3, readBack.TrackNumber.Value, "track number");
                TestAssert.Equal(12, readBack.TrackTotal.Value, "track total");
                TestAssert.Equal(2025, readBack.Year.Value, "year");
                TestAssert.Equal("image/png", readBack.CoverMimeType, "cover mime");
                TestAssert.BytesEqual(png, readBack.CoverImageBytes, "png cover bytes exact match");
            }

            // JPEG APIC 往復
            byte[] jpg = TestFixtures.CreateMinimalJpeg(32, 32, 0xC0, 0);
            TrackMetadata jpgMeta = new TrackMetadata();
            jpgMeta.Title = "JPEG曲";
            jpgMeta.CoverImageBytes = jpg;
            jpgMeta.CoverMimeType = "image/jpeg";
            byte[] jpgTag = Id3v2Builder.BuildTagBytes(jpgMeta);
            using (MemoryStream ms = new MemoryStream(jpgTag))
            {
                TrackMetadata readBack = Id3v2Reader.ReadFromStream(ms, null);
                TestAssert.Equal("JPEG曲", readBack.Title, "jpeg title");
                TestAssert.Equal("image/jpeg", readBack.CoverMimeType, "jpeg mime");
                TestAssert.BytesEqual(jpg, readBack.CoverImageBytes, "jpeg cover bytes exact match");
            }
        }

        private static void TestV24AndEncodings()
        {
            string longTitle = new string('あ', 80);
            byte[] utf16BeBytes = new UnicodeEncoding(true, false).GetBytes(longTitle);
            byte[] tit2Payload = new byte[1 + 2 + utf16BeBytes.Length + 2];
            tit2Payload[0] = 0x01;
            tit2Payload[1] = 0xFE;
            tit2Payload[2] = 0xFF;
            Buffer.BlockCopy(utf16BeBytes, 0, tit2Payload, 3, utf16BeBytes.Length);

            byte[] tpe1Utf8 = Encoding.UTF8.GetBytes("アーティストUTF8");
            byte[] tpe1Payload = new byte[1 + tpe1Utf8.Length + 1];
            tpe1Payload[0] = 0x03;
            Buffer.BlockCopy(tpe1Utf8, 0, tpe1Payload, 1, tpe1Utf8.Length);

            // Encoding 0x02 (UTF-16BE BOMなし)
            byte[] albBe = new UnicodeEncoding(true, false).GetBytes("BEアルバム");
            byte[] talbPayload = new byte[1 + albBe.Length + 2];
            talbPayload[0] = 0x02;
            Buffer.BlockCopy(albBe, 0, talbPayload, 1, albBe.Length);

            byte[] tdrcAscii = Encoding.ASCII.GetBytes("2024-05-10T12:00:00");
            byte[] tdrcPayload = new byte[1 + tdrcAscii.Length];
            tdrcPayload[0] = 0x00;
            Buffer.BlockCopy(tdrcAscii, 0, tdrcPayload, 1, tdrcAscii.Length);

            byte[] f1 = TestFixtures.CreateId3Frame("TIT2", tit2Payload, true);
            byte[] f2 = TestFixtures.CreateId3Frame("TPE1", tpe1Payload, true);
            byte[] f3 = TestFixtures.CreateId3Frame("TALB", talbPayload, true);
            byte[] f4 = TestFixtures.CreateId3Frame("TDRC", tdrcPayload, true);

            using (MemoryStream ms = new MemoryStream())
            {
                byte[] header = TestFixtures.CreateSyncsafeHeader(4, 0, f1.Length + f2.Length + f3.Length + f4.Length);
                ms.Write(header, 0, header.Length);
                ms.Write(f1, 0, f1.Length);
                ms.Write(f2, 0, f2.Length);
                ms.Write(f3, 0, f3.Length);
                ms.Write(f4, 0, f4.Length);
                ms.Position = 0;

                TrackMetadata meta = Id3v2Reader.ReadFromStream(ms, null);
                TestAssert.Equal(longTitle, meta.Title, "UTF-16BE(0x01) >128B syncsafe");
                TestAssert.Equal("アーティストUTF8", meta.Artist, "UTF-8 artist");
                TestAssert.Equal("BEアルバム", meta.Album, "UTF-16BE(0x02) without BOM");
                TestAssert.Equal(2024, meta.Year.Value, "TDRC first 4 digits");
            }

            // 2B 境界 NUL 誤切断防止
            byte[] ab = Encoding.Unicode.GetBytes("A\u3042B");
            byte[] abPayload = new byte[1 + 2 + ab.Length + 2];
            abPayload[0] = 0x01;
            abPayload[1] = 0xFF;
            abPayload[2] = 0xFE;
            Buffer.BlockCopy(ab, 0, abPayload, 3, ab.Length);
            byte[] frame = TestFixtures.CreateId3Frame("TALB", abPayload, false);
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] header = TestFixtures.CreateSyncsafeHeader(3, 0, frame.Length);
                ms.Write(header, 0, header.Length);
                ms.Write(frame, 0, frame.Length);
                ms.Position = 0;
                TrackMetadata meta = Id3v2Reader.ReadFromStream(ms, null);
                TestAssert.Equal("A\u3042B", meta.Album, "2B aligned NUL does not cut 'A'");
            }
        }

        private static void TestSecurityLimits()
        {
            // 不正ヘッダ Syncsafe (MSB=1)
            byte[] badHeader = new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0x80, 0, 0, 0 };
            TestAssert.ThrowsAppError(
                delegate() { using (MemoryStream ms = new MemoryStream(badHeader)) { Id3v2Reader.ReadFromStream(ms, null); } },
                AppErrorCode.InvalidId3Tag,
                "invalid header syncsafe");

            // 連続 4 タグ許容、5 タグ目拒否
            using (MemoryStream ms4 = new MemoryStream())
            {
                byte[] emptyTag = TestFixtures.CreateSyncsafeHeader(3, 0, 0);
                for (int i = 0; i < 4; i++) ms4.Write(emptyTag, 0, emptyTag.Length);
                ms4.Position = 0;
                TestAssert.NotNull(Id3v2Reader.ReadFromStream(ms4, null), "4 consecutive tags allowed");

                ms4.Position = ms4.Length;
                ms4.Write(emptyTag, 0, emptyTag.Length);
                ms4.Position = 0;
                TestAssert.ThrowsAppError(delegate() { Id3v2Reader.ReadFromStream(ms4, null); }, AppErrorCode.InvalidId3Tag, "5 consecutive tags rejected");
            }

            // 連続 4 タグで累計 32MB 超過拒否（タグ 10MB x 3 + 3MB = 33MB > 32MB）
            using (MemoryStream msOver32 = new MemoryStream())
            {
                int tenMb = 10 * 1024 * 1024;
                byte[] h10 = TestFixtures.CreateSyncsafeHeader(3, 0, tenMb);
                byte[] pad = new byte[tenMb];
                for (int i = 0; i < 3; i++)
                {
                    msOver32.Write(h10, 0, h10.Length);
                    msOver32.Write(pad, 0, pad.Length);
                }
                int threeMb = 3 * 1024 * 1024;
                byte[] h3 = TestFixtures.CreateSyncsafeHeader(3, 0, threeMb);
                msOver32.Write(h3, 0, h3.Length);
                msOver32.Write(pad, 0, threeMb);
                msOver32.Position = 0;
                TestAssert.ThrowsAppError(delegate() { Id3v2Reader.ReadFromStream(msOver32, null); }, AppErrorCode.InvalidId3Tag, "cumulative >32MB rejected");
            }

            // 単一タグ 16MB ちょうど受理・16MB+1B 拒否
            int maxSingle = Id3v2Reader.MaxSingleTagBytes;
            using (MemoryStream ms16 = new MemoryStream())
            {
                byte[] h16 = TestFixtures.CreateSyncsafeHeader(3, 0, maxSingle);
                ms16.Write(h16, 0, h16.Length);
                ms16.Write(new byte[maxSingle], 0, maxSingle);
                ms16.Position = 0;
                TestAssert.NotNull(Id3v2Reader.ReadFromStream(ms16, null), "single tag exact 16MB allowed");
            }
            using (MemoryStream ms16Over = new MemoryStream())
            {
                byte[] h16Over = TestFixtures.CreateSyncsafeHeader(3, 0, maxSingle + 1);
                ms16Over.Write(h16Over, 0, h16Over.Length);
                ms16Over.Position = 0;
                TestAssert.ThrowsAppError(delegate() { Id3v2Reader.ReadFromStream(ms16Over, null); }, AppErrorCode.InvalidId3Tag, "single tag 16MB+1B rejected");
            }

            // v2.4 不正フレーム Syncsafe
            using (MemoryStream msBadFrame = new MemoryStream())
            {
                byte[] f = new byte[] { (byte)'T', (byte)'I', (byte)'T', (byte)'2', 0x00, 0x00, 0x00, 0x81, 0, 0, 0 };
                byte[] hdr = TestFixtures.CreateSyncsafeHeader(4, 0, f.Length);
                msBadFrame.Write(hdr, 0, hdr.Length);
                msBadFrame.Write(f, 0, f.Length);
                msBadFrame.Position = 0;
                TestAssert.ThrowsAppError(delegate() { Id3v2Reader.ReadFromStream(msBadFrame, null); }, AppErrorCode.InvalidId3Tag, "invalid v2.4 frame syncsafe");
            }

            // 偽陽性修正：256 件を TIT2、257 件目を別フレーム TPE1 にし、257 件目が確実に無視されることを検証
            using (MemoryStream msFrames = new MemoryStream())
            {
                byte[] tit2Frame = TestFixtures.CreateId3Frame("TIT2", new byte[] { 0x00, (byte)'x' }, false);
                byte[] tpe1Frame = TestFixtures.CreateId3Frame("TPE1", new byte[] { 0x03, (byte)'I', (byte)'G', (byte)'N' }, false);
                byte[] hdr = TestFixtures.CreateSyncsafeHeader(3, 0, tit2Frame.Length * 256 + tpe1Frame.Length);
                msFrames.Write(hdr, 0, hdr.Length);
                for (int i = 0; i < 256; i++) msFrames.Write(tit2Frame, 0, tit2Frame.Length);
                msFrames.Write(tpe1Frame, 0, tpe1Frame.Length);
                msFrames.Position = 0;
                TrackMetadata m = Id3v2Reader.ReadFromStream(msFrames, null);
                TestAssert.Equal("x", m.Title, "first 256 frames read");
                TestAssert.True(string.IsNullOrEmpty(m.Artist), "257th frame (TPE1) must be ignored");
            }
        }

        private static void TestCorruptedApicAndEdgeCases()
        {
            byte[] f1 = TestFixtures.CreateId3Frame("TIT2", new byte[] { 0x03, (byte)'O', (byte)'K' }, false);
            byte[] badApicPayload = new byte[] { 0x00, (byte)'i', (byte)'m', (byte)'g', 0x00, 0x03, 0x00, 0xDE, 0xAD };
            byte[] f2 = TestFixtures.CreateId3Frame("APIC", badApicPayload, false);
            byte[] f3 = TestFixtures.CreateId3Frame("TPE1", new byte[] { 0x03, (byte)'A', (byte)'R', (byte)'T' }, false);

            using (MemoryStream ms = new MemoryStream())
            {
                byte[] hdr = TestFixtures.CreateSyncsafeHeader(3, 0, f1.Length + f2.Length + f3.Length);
                ms.Write(hdr, 0, hdr.Length);
                ms.Write(f1, 0, f1.Length);
                ms.Write(f2, 0, f2.Length);
                ms.Write(f3, 0, f3.Length);
                ms.Position = 0;

                TrackMetadata meta = Id3v2Reader.ReadFromStream(ms, null);
                TestAssert.Equal("OK", meta.Title, "TIT2 preserved");
                TestAssert.Equal("ART", meta.Artist, "TPE1 preserved after bad APIC");
                TestAssert.Null(meta.CoverImageBytes, "corrupted APIC skipped");
            }

            using (MemoryStream msNoTag = new MemoryStream(new byte[] { 0xFF, 0xFB, 0x90, 0x00 }))
            {
                TestAssert.False(Id3v2Reader.ReadFromStream(msNoTag, null).HasAnyField(), "no tag returns empty");
            }
            using (MemoryStream msShort = new MemoryStream(new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0 }))
            {
                TestAssert.False(Id3v2Reader.ReadFromStream(msShort, null).HasAnyField(), "9B truncated returns empty");
            }
        }

        private static void TestBuilderRevalidatesImage()
        {
            TrackMetadata bad = new TrackMetadata();
            bad.Title = "test";
            bad.CoverImageBytes = TestFixtures.CreateMinimalPng(4097, 1, 0);
            bad.CoverMimeType = "image/png";
            TestAssert.ThrowsAppError(delegate() { Id3v2Builder.BuildTagBytes(bad); }, AppErrorCode.InvalidCoverImage, "4097px rejected inside Id3v2Builder");

            bad.CoverImageBytes = Encoding.UTF8.GetBytes("<html>not image</html>");
            bad.CoverMimeType = "image/jpeg";
            TestAssert.ThrowsAppError(delegate() { Id3v2Builder.BuildTagBytes(bad); }, AppErrorCode.InvalidCoverImage, "html rejected inside Id3v2Builder");
        }
    }
}
