using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using EasyCdMp3.Core;

namespace EasyCdMp3.Tests
{
    public static class MiniJsonParserTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("MiniJsonParser: TST-102 日本語・サロゲート・エスケープ・de-DEカルチャ", TestValidAndCultureInvariant));
            tests.Add(new TestCaseEntry("MiniJsonParser: TST-103 2MB・深度32/33・要素10000/10001・末尾ゴミ境界", TestDoSLimits));
            tests.Add(new TestCaseEntry("MiniJsonParser: TST-104 単独サロゲート・制御文字・不正数値・末尾カンマ拒否", TestMalformedJsonRejected));
        }

        private static void TestValidAndCultureInvariant()
        {
            CultureInfo prev = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                string json = "{\"a\":\"日本語\\uD83D\\uDE00\\\"\\\\\\/\\b\\f\\n\\r\\t\",\"n\":-12.34e+5,\"b\":true,\"f\":false,\"z\":null,\"arr\":[1,2]}";
                JsonValue root = MiniJsonParser.Parse(json);
                TestAssert.Equal(JsonValueType.Object, root.Type, "root object");
                TestAssert.Equal("日本語\uD83D\uDE00\"\\/\b\f\n\r\t", root.GetString("a"), "decoded escapes and surrogate");
                TestAssert.True(Math.Abs(root.GetProperty("n").NumberValue - (-1234000.0)) < 0.001, "de-DE invariant number");
                TestAssert.True(root.GetProperty("b").BoolValue, "bool true");
                TestAssert.False(root.GetProperty("f").BoolValue, "bool false");
                TestAssert.Equal(JsonValueType.Null, root.GetProperty("z").Type, "null");
                TestAssert.Equal(2, root.GetArray("arr").Count, "array count");

                string serialized = MiniJsonParser.Serialize(root);
                JsonValue roundTrip = MiniJsonParser.Parse(serialized);
                TestAssert.Equal(root.GetString("a"), roundTrip.GetString("a"), "serialize round trip");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = prev;
            }
        }

        private static void TestDoSLimits()
        {
            // 2MB 境界
            int overhead = 2; // quotes
            string ok2mb = "\"" + new string('a', MiniJsonParser.MaxInputBytes - overhead) + "\"";
            TestAssert.NotNull(MiniJsonParser.Parse(ok2mb), "exact 2MB allowed");
            string ng2mb = "\"" + new string('a', MiniJsonParser.MaxInputBytes - overhead + 1) + "\"";
            TestAssert.ThrowsAppError(delegate() { MiniJsonParser.Parse(ng2mb); }, AppErrorCode.InvalidJson, "2MB+1 rejected");

            // 深度 32 / 33
            string okDepth = new string('[', 32) + new string(']', 32);
            TestAssert.NotNull(MiniJsonParser.Parse(okDepth), "depth 32 allowed");
            string ngDepth = new string('[', 33) + new string(']', 33);
            TestAssert.ThrowsAppError(delegate() { MiniJsonParser.Parse(ngDepth); }, AppErrorCode.InvalidJson, "depth 33 rejected");

            // 要素数 10,000 / 10,001
            StringBuilder sbOk = new StringBuilder();
            sbOk.Append('[');
            for (int i = 0; i < 10000; i++)
            {
                if (i > 0) sbOk.Append(',');
                sbOk.Append('0');
            }
            sbOk.Append(']');
            TestAssert.Equal(10000, MiniJsonParser.Parse(sbOk.ToString()).ArrayValue.Count, "10000 elements allowed");

            StringBuilder sbNg = new StringBuilder();
            sbNg.Append('[');
            for (int i = 0; i < 10001; i++)
            {
                if (i > 0) sbNg.Append(',');
                sbNg.Append('0');
            }
            sbNg.Append(']');
            TestAssert.ThrowsAppError(delegate() { MiniJsonParser.Parse(sbNg.ToString()); }, AppErrorCode.InvalidJson, "10001 elements rejected");

            // 末尾余剰
            TestAssert.ThrowsAppError(delegate() { MiniJsonParser.Parse("{\"a\":1} extra"); }, AppErrorCode.InvalidJson, "trailing token rejected");
            TestAssert.ThrowsAppError(delegate() { MiniJsonParser.Parse("[] 1"); }, AppErrorCode.InvalidJson, "trailing array token rejected");
        }

        private static void TestMalformedJsonRejected()
        {
            string[] bad = new string[]
            {
                "",
                "   ",
                "\"unterminated",
                "\"\\uD800\"",
                "\"\\uDC00\"",
                "\"a\nb\"",
                "[1,]",
                "{\"a\":1,}",
                "01",
                "1.",
                "NaN",
                "Infinity"
            };
            for (int i = 0; i < bad.Length; i++)
            {
                string item = bad[i];
                TestAssert.ThrowsAppError(delegate() { MiniJsonParser.Parse(item); }, AppErrorCode.InvalidJson, "bad json: " + item);
            }
            TestAssert.ThrowsAppError(delegate() { MiniJsonParser.Parse((string)null); }, AppErrorCode.InvalidJson, "null json");
        }
    }

    public static class SettingsStoreTests
    {
        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("SettingsStore: TST-120 保存・再起動復元", TestSaveAndReload));
            tests.Add(new TestCaseEntry("SettingsStore: TST-121 書込不可時の%LOCALAPPDATA%フォールバック", TestFallbackDirectory));
            tests.Add(new TestCaseEntry("SettingsStore: TST-122/123 64KB境界・破損・不正値復旧", TestSizeAndCorruptionRecovery));
            tests.Add(new TestCaseEntry("SettingsStore: TST-124 非存在ドライブ復旧・実在別ドライブ保持", TestDriveValidation));
            tests.Add(new TestCaseEntry("SettingsStore: TST-125/126 復旧後再保存・両所書込不可耐性", TestRecoveryPersistenceAndReadOnly));
        }

        private static void TestSaveAndReload()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("settings_"))
            {
                string appDir = tmp.GetSubPath("app");
                string localDir = tmp.GetSubPath("local");
                string musicDir = tmp.GetSubPath("music");
                string customDir = tmp.GetSubPath("custom");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(localDir);
                Directory.CreateDirectory(musicDir);
                Directory.CreateDirectory(customDir);

                SettingsStore store1 = new SettingsStore(new SystemFileSystem(), appDir, localDir, musicDir, null);
                AppSettings s = new AppSettings();
                s.OutputDirectory = customDir;
                s.ConvertOutputMode = ConvertOutputMode.CustomDirectory;
                s.ConvertOutputDirectory = customDir;
                s.DefaultBitrateKbps = 320;
                s.DefaultChannels = 1;
                store1.Save(s);

                SettingsStore store2 = new SettingsStore(new SystemFileSystem(), appDir, localDir, musicDir, null);
                SettingsLoadResult loaded = store2.Load();
                TestAssert.False(loaded.UsedFallbackDirectory, "app dir used");
                TestAssert.False(loaded.WasRecovered, "no corruption");
                TestAssert.Equal(320, loaded.Settings.DefaultBitrateKbps, "bitrate restored");
                TestAssert.Equal(1, loaded.Settings.DefaultChannels, "channels restored");
                TestAssert.Equal(customDir, loaded.Settings.OutputDirectory, "output dir restored");
                TestAssert.Equal(ConvertOutputMode.CustomDirectory, loaded.Settings.ConvertOutputMode, "convert mode restored");
            }
        }

        private static void TestFallbackDirectory()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("settings_fb_"))
            {
                string appDir = tmp.GetSubPath("app_ro");
                string localDir = tmp.GetSubPath("local");
                string musicDir = tmp.GetSubPath("music");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(localDir);
                Directory.CreateDirectory(musicDir);

                FakeFileSystem fs = new FakeFileSystem();
                fs.NonWritableDirectories.Add(appDir);

                SettingsStore store = new SettingsStore(fs, appDir, localDir, musicDir, null);
                AppSettings s = new AppSettings();
                s.OutputDirectory = musicDir;
                s.DefaultBitrateKbps = 128;
                s.DefaultChannels = 2;
                store.Save(s);

                string expectedFile = Path.Combine(localDir, "EasyCdMp3", SettingsStore.SettingsFileName);
                TestAssert.True(File.Exists(expectedFile), "saved to fallback dir");

                SettingsLoadResult loaded = store.Load();
                TestAssert.True(loaded.UsedFallbackDirectory, "used fallback");
                TestAssert.Equal(128, loaded.Settings.DefaultBitrateKbps, "restored 128 from fallback");
            }
        }

        private static void TestSizeAndCorruptionRecovery()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("settings_corrupt_"))
            {
                string appDir = tmp.GetSubPath("app");
                string localDir = tmp.GetSubPath("local");
                string musicDir = tmp.GetSubPath("music");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(localDir);
                Directory.CreateDirectory(musicDir);
                string filePath = Path.Combine(appDir, SettingsStore.SettingsFileName);
                SettingsStore store = new SettingsStore(new SystemFileSystem(), appDir, localDir, musicDir, null);

                // 64KB ちょうど有効JSON
                string baseJson = "{\"schemaVersion\":1,\"outputDirectory\":\"" + musicDir.Replace("\\", "\\\\") + "\",\"convertOutputMode\":\"SameAsSource\",\"convertOutputDirectory\":\"\",\"defaultBitrateKbps\":256,\"defaultChannels\":2}";
                int pad = SettingsStore.MaxSettingsFileBytes - Encoding.UTF8.GetByteCount(baseJson);
                File.WriteAllBytes(filePath, Encoding.UTF8.GetBytes(baseJson + new string(' ', pad)));
                SettingsLoadResult ok64 = store.Load();
                TestAssert.False(ok64.WasRecovered, "64KB exact allowed");
                TestAssert.Equal(256, ok64.Settings.DefaultBitrateKbps, "256 preserved");

                // 64KB+1B 拒否＆復旧
                File.WriteAllBytes(filePath, Encoding.UTF8.GetBytes(baseJson + new string(' ', pad + 1)));
                SettingsLoadResult over = store.Load();
                TestAssert.True(over.WasRecovered, "64KB+1 recovered");
                TestAssert.Equal(AppErrorCode.SettingsCorrupted, over.WarningCode.Value, "SettingsCorrupted warning");
                TestAssert.Equal(192, over.Settings.DefaultBitrateKbps, "default 192");

                // 不正ビットレート・破損 JSON・空ファイル
                string[] badContents = new string[]
                {
                    "",
                    "{broken",
                    "{\"schemaVersion\":1,\"outputDirectory\":\"relative/path\",\"convertOutputMode\":\"SameAsSource\",\"convertOutputDirectory\":\"\",\"defaultBitrateKbps\":999,\"defaultChannels\":9}"
                };
                for (int i = 0; i < badContents.Length; i++)
                {
                    File.WriteAllText(filePath, badContents[i], Encoding.UTF8);
                    SettingsLoadResult rec = store.Load();
                    TestAssert.True(rec.WasRecovered, "recovered case " + i);
                    TestAssert.Equal(192, rec.Settings.DefaultBitrateKbps, "fallback 192");
                    TestAssert.Equal(2, rec.Settings.DefaultChannels, "fallback 2ch");
                    TestAssert.Equal(musicDir, rec.Settings.OutputDirectory, "fallback musicDir");
                }
            }
        }

        private static void TestDriveValidation()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("settings_drv_"))
            {
                string appDir = tmp.GetSubPath("app");
                string localDir = tmp.GetSubPath("local");
                string musicDir = tmp.GetSubPath("music");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(localDir);
                Directory.CreateDirectory(musicDir);
                string filePath = Path.Combine(appDir, SettingsStore.SettingsFileName);

                FakeFileSystem fs = new FakeFileSystem();
                fs.ExistingVirtualDirectories.Add(@"D:\Music");
                fs.FreeSpaceByDir[@"D:\Music"] = 100000000L;
                fs.MissingDirectories.Add(@"Z:\Music");

                SettingsStore store = new SettingsStore(fs, appDir, localDir, musicDir, null);

                // 実在し書込可能な別ドライブ D:\Music は保持
                File.WriteAllText(filePath, "{\"schemaVersion\":1,\"outputDirectory\":\"D:\\\\Music\",\"convertOutputMode\":\"SameAsSource\",\"convertOutputDirectory\":\"\",\"defaultBitrateKbps\":192,\"defaultChannels\":2}", Encoding.UTF8);
                SettingsLoadResult keepD = store.Load();
                TestAssert.False(keepD.WasRecovered, "valid D:\\Music kept");
                TestAssert.Equal(@"D:\Music", keepD.Settings.OutputDirectory, "D:\\Music preserved");

                // 存在しないドライブ Z:\Music はフォールバック
                File.WriteAllText(filePath, "{\"schemaVersion\":1,\"outputDirectory\":\"Z:\\\\Music\",\"convertOutputMode\":\"SameAsSource\",\"convertOutputDirectory\":\"\",\"defaultBitrateKbps\":192,\"defaultChannels\":2}", Encoding.UTF8);
                SettingsLoadResult fallbackZ = store.Load();
                TestAssert.True(fallbackZ.WasRecovered, "missing Z:\\Music recovered");
                TestAssert.Equal(musicDir, fallbackZ.Settings.OutputDirectory, "fallback to default music dir");
            }
        }

        private static void TestRecoveryPersistenceAndReadOnly()
        {
            using (TempDirectoryScope tmp = new TempDirectoryScope("settings_rec_"))
            {
                string appDir = tmp.GetSubPath("app");
                string localDir = tmp.GetSubPath("local");
                string musicDir = tmp.GetSubPath("music");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(localDir);
                Directory.CreateDirectory(musicDir);
                string filePath = Path.Combine(appDir, SettingsStore.SettingsFileName);
                File.WriteAllText(filePath, "{corrupt", Encoding.UTF8);

                SettingsStore store = new SettingsStore(new SystemFileSystem(), appDir, localDir, musicDir, null);
                SettingsLoadResult rec = store.Load();
                TestAssert.True(rec.WasRecovered, "initial corrupt recovered");

                rec.Settings.DefaultBitrateKbps = 128;
                store.Save(rec.Settings);

                SettingsLoadResult reloaded = store.Load();
                TestAssert.False(reloaded.WasRecovered, "clean after resave");
                TestAssert.Equal(128, reloaded.Settings.DefaultBitrateKbps, "128 persisted");

                // TST-126: アプリフォルダと %LOCALAPPDATA%\EasyCdMp3 の両所が書込不可でもクラッシュせず既定値起動
                string roApp = tmp.GetSubPath("ro_app");
                string roLocal = tmp.GetSubPath("ro_local");
                string roFallback = Path.Combine(roLocal, "EasyCdMp3");
                Directory.CreateDirectory(roApp);
                Directory.CreateDirectory(roFallback);
                FakeFileSystem roFs = new FakeFileSystem();
                roFs.NonWritableDirectories.Add(roApp);
                roFs.NonWritableDirectories.Add(roFallback);

                SettingsStore roStore = new SettingsStore(roFs, roApp, roLocal, musicDir, null);
                SettingsLoadResult roLoaded = roStore.Load();
                TestAssert.Equal(192, roLoaded.Settings.DefaultBitrateKbps, "both read-only fallback bitrate 192");
                TestAssert.Equal(2, roLoaded.Settings.DefaultChannels, "both read-only fallback channels 2");
                TestAssert.Equal(musicDir, roLoaded.Settings.OutputDirectory, "both read-only fallback musicDir");
            }
        }
    }
}
