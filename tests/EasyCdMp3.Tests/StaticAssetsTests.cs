using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EasyCdMp3.Tests
{
    public static class StaticAssetsTests
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static void Register(List<TestCaseEntry> tests)
        {
            tests.Add(new TestCaseEntry("StaticAssets: TST-003 全ファイルエンコーディング・厳密UTF-8デコード・改行検査", TestEncodingsAndLineEndings));
            tests.Add(new TestCaseEntry("StaticAssets: TST-004/128 csproj契約・C#5.0・NuGet/WPFゼロ", TestCsprojAndCoreIsolation));
            tests.Add(new TestCaseEntry("StaticAssets: TST-005/014-017/096/097 PS1/DCH-015順序・XAML/BAT/TLS厳密契約検査", TestUiLauncherAndSecurityContracts));
            tests.Add(new TestCaseEntry("StaticAssets: TST-129/130 README.md・CIワークフロー必須項目確認", TestReadmeAndCiWorkflow));
        }

        private static void TestEncodingsAndLineEndings()
        {
            string root = TestFixtures.FindRepositoryRoot();
            List<string> csFiles = new List<string>();
            csFiles.AddRange(Directory.GetFiles(Path.Combine(root, "src", "Core"), "*.cs"));
            csFiles.AddRange(Directory.GetFiles(Path.Combine(root, "src", "Windows"), "*.cs"));
            csFiles.AddRange(Directory.GetFiles(Path.Combine(root, "tests", "EasyCdMp3.Tests"), "*.cs"));
            TestAssert.True(csFiles.Count >= 30, "expected >=30 .cs files");

            for (int i = 0; i < csFiles.Count; i++)
            {
                byte[] data = File.ReadAllBytes(csFiles[i]);
                TestAssert.True(HasUtf8Bom(data), "missing UTF-8 BOM: " + csFiles[i]);
                TestAssert.False(ContainsByte(data, (byte)'\r'), "unexpected CR in .cs: " + csFiles[i]);
                StrictUtf8.GetString(data, 3, data.Length - 3);
            }

            string ps1 = Path.Combine(root, "src", "UI", "EasyCdMp3.ps1");
            byte[] ps1Bytes = File.ReadAllBytes(ps1);
            TestAssert.True(HasUtf8Bom(ps1Bytes), "ps1 must have UTF-8 BOM");
            AssertStrictCrlf(ps1Bytes, 3, "EasyCdMp3.ps1");
            StrictUtf8.GetString(ps1Bytes, 3, ps1Bytes.Length - 3);

            string xaml = Path.Combine(root, "src", "UI", "MainWindow.xaml");
            byte[] xamlBytes = File.ReadAllBytes(xaml);
            TestAssert.False(HasUtf8Bom(xamlBytes), "xaml must NOT have BOM");
            AssertStrictCrlf(xamlBytes, 0, "MainWindow.xaml");
            StrictUtf8.GetString(xamlBytes, 0, xamlBytes.Length);

            string bat = Path.Combine(root, "start.bat");
            byte[] batBytes = File.ReadAllBytes(bat);
            TestAssert.False(HasUtf8Bom(batBytes), "start.bat must NOT have BOM");
            for (int i = 0; i < batBytes.Length; i++)
            {
                TestAssert.True(batBytes[i] < 0x80, "start.bat must be pure ASCII");
            }
            AssertStrictCrlf(batBytes, 0, "start.bat");

            string ciPath = Path.Combine(root, ".github", "workflows", "ci.yml");
            byte[] ciBytes = File.ReadAllBytes(ciPath);
            TestAssert.True(ciBytes.Length > 0, "ci.yml must not be empty");
            TestAssert.False(HasUtf8Bom(ciBytes), "ci.yml must NOT have BOM");
            for (int i = 0; i < ciBytes.Length; i++)
            {
                TestAssert.True(ciBytes[i] < 0x80, "ci.yml must be pure ASCII (offset " + i + ", byte 0x" + ciBytes[i].ToString("X2") + ")");
            }
        }

        private static void TestCsprojAndCoreIsolation()
        {
            string root = TestFixtures.FindRepositoryRoot();
            string[] csprojs = new string[]
            {
                Path.Combine(root, "src", "Core", "EasyCdMp3.Core.csproj"),
                Path.Combine(root, "src", "Windows", "EasyCdMp3.Windows.csproj"),
                Path.Combine(root, "tests", "EasyCdMp3.Tests", "EasyCdMp3.Tests.csproj")
            };

            for (int i = 0; i < csprojs.Length; i++)
            {
                string xml = File.ReadAllText(csprojs[i], Encoding.UTF8);
                TestAssert.Contains(xml, "<TargetFramework>net8.0</TargetFramework>", csprojs[i]);
                TestAssert.Contains(xml, "<LangVersion>5</LangVersion>", csprojs[i]);
                TestAssert.Contains(xml, "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", csprojs[i]);
                TestAssert.Contains(xml, "<ImplicitUsings>disable</ImplicitUsings>", csprojs[i]);
                TestAssert.Contains(xml, "<Nullable>disable</Nullable>", csprojs[i]);
                TestAssert.DoesNotContain(xml, "<PackageReference", "no NuGet in " + csprojs[i]);
            }

            string coreProj = File.ReadAllText(csprojs[0], Encoding.UTF8);
            TestAssert.DoesNotContain(coreProj, "EasyCdMp3.Windows", "Core must not reference Windows");

            List<string> prodCs = new List<string>();
            prodCs.AddRange(Directory.GetFiles(Path.Combine(root, "src", "Core"), "*.cs"));
            prodCs.AddRange(Directory.GetFiles(Path.Combine(root, "src", "Windows"), "*.cs"));
            for (int i = 0; i < prodCs.Count; i++)
            {
                string text = File.ReadAllText(prodCs[i], Encoding.UTF8);
                TestAssert.DoesNotContain(text, "PresentationFramework", "no WPF in " + prodCs[i]);
                TestAssert.DoesNotContain(text, "System.Windows.", "no WPF in " + prodCs[i]);
                TestAssert.DoesNotContain(text, "#pragma", "no #pragma in " + prodCs[i]);
            }
        }

        private static void TestUiLauncherAndSecurityContracts()
        {
            string root = TestFixtures.FindRepositoryRoot();
            string bat = File.ReadAllText(Path.Combine(root, "start.bat"), Encoding.ASCII);
            TestAssert.Contains(bat, "DisableDelayedExpansion", "start.bat DisableDelayedExpansion");
            TestAssert.Contains(bat, "-ExecutionPolicy Bypass", "start.bat bypass");
            TestAssert.Contains(bat, "-STA", "start.bat STA");
            TestAssert.Contains(bat, "pause", "start.bat pause on error");

            string xaml = File.ReadAllText(Path.Combine(root, "src", "UI", "MainWindow.xaml"), Encoding.UTF8);
            TestAssert.DoesNotContain(xaml, "x:Class", "no x:Class");
            TestAssert.Contains(xaml, "CDを取り込む", "tab 1");
            TestAssert.Contains(xaml, "音源をMP3に変換", "tab 2");
            TestAssert.Contains(xaml, "保存フォルダを開く", "open folder button");
            TestAssert.Contains(xaml, "技術情報", "technical details expander");

            string ps1 = File.ReadAllText(Path.Combine(root, "src", "UI", "EasyCdMp3.ps1"), Encoding.UTF8);
            // TST-005: 直下 *.cs 限定収集、-Recurse 不在、CompilerParameters 受け渡し
            TestAssert.Contains(ps1, "/codepage:65001", "Add-Type codepage");
            TestAssert.Contains(ps1, "Get-ChildItem -LiteralPath $script:coreDir -File -Filter '*.cs'", "direct core files only");
            TestAssert.Contains(ps1, "Get-ChildItem -LiteralPath $script:winDir -File -Filter '*.cs'", "direct win files only");
            TestAssert.DoesNotContain(ps1, "-Recurse", "Get-ChildItem must not use -Recurse");
            TestAssert.Contains(ps1, "Add-Type -Path $csFiles -CompilerParameters $compilerParams", "Add-Type uses CompilerParameters");
            TestAssert.DoesNotContain(ps1, "-ReferencedAssemblies", "no -ReferencedAssemblies with CompilerParameters");

            TestAssert.Contains(ps1, "ApartmentState]::MTA", "MTA runspace");
            TestAssert.Contains(ps1, "PSThreadOptions]::ReuseThread", "ReuseThread");
            TestAssert.Contains(ps1, "DecodePixelWidth = 300", "cover decode width");
            TestAssert.Contains(ps1, "BitmapCacheOption]::OnLoad", "cover cache OnLoad");
            TestAssert.Contains(ps1, "Freeze()", "cover Freeze()");
            TestAssert.Contains(ps1, "SpecialFolder]::Windows", "explorer from SpecialFolder.Windows");
            TestAssert.Contains(ps1, "UseShellExecute = $false", "no shell execute");
            TestAssert.Contains(ps1, "$script:btnEjectDrive.IsEnabled = $idle", "eject disabled during job");
            TestAssert.Contains(ps1, "$script:btnReloadDrive.IsEnabled = $idle", "reload disabled during job");

            // CR-003: タブ1/タブ2音質プリセット相互同期（再入ガード付き）とSave-AppSettingsSafeの保存対象選択
            TestAssert.Contains(ps1, "$script:isSyncingQualityCombo", "CR-003 sync re-entry guard");
            TestAssert.Contains(ps1, "$script:cmbRipQuality.Add_SelectionChanged(", "CR-003 rip->convert sync");
            TestAssert.Contains(ps1, "$script:cmbConvertQuality.Add_SelectionChanged(", "CR-003 convert->rip sync");
            TestAssert.Contains(ps1, "$qualityCombo = if ($script:mainTabControl.SelectedIndex -eq 1) { $script:cmbConvertQuality } else { $script:cmbRipQuality }", "CR-003 Save-AppSettingsSafe active tab combo");

            // TST-014〜017: DCH-015 非同期 Closing / Tick 再入ガード・順序・タイマー停止の厳密検証
            Match closingGuard = Regex.Match(
                ps1,
                @"Add_Closing\(\{\s*param\(\$sender,\s*\$e\)\s*if\s*\(\$script:isClosingPending\)\s*\{\s*if\s*\(-not\s*\$script:forceClosing\)\s*\{\s*\$e\.Cancel\s*=\s*\$true\s*\}\s*return\s*\}",
                RegexOptions.Singleline);
            TestAssert.True(closingGuard.Success, "DCH-015 Closing head re-entry guard");

            int dialogFlagPos = ps1.IndexOf("$script:isConfirmDialogOpen = $true", StringComparison.Ordinal);
            int timerStopBeforeDlgPos = ps1.IndexOf("$script:timer.Stop()", dialogFlagPos, StringComparison.Ordinal);
            int msgBoxDlgPos = ps1.IndexOf("MessageBox]::Show(\r\n                \"処理の中止", dialogFlagPos, StringComparison.Ordinal);
            int dialogFinallyFalsePos = ps1.IndexOf("$script:isConfirmDialogOpen = $false", dialogFlagPos, StringComparison.Ordinal);
            int recheckIsFinishedPos = ps1.IndexOf("$script:activeBridge.IsFinished", dialogFinallyFalsePos, StringComparison.Ordinal);
            int restartStopwatchPos = ps1.IndexOf("$script:closingStopwatch.Restart()", recheckIsFinishedPos, StringComparison.Ordinal);
            int timerRestartPos = ps1.IndexOf("$script:timer.Start()", restartStopwatchPos, StringComparison.Ordinal);

            TestAssert.True(dialogFlagPos > 0, "isConfirmDialogOpen = $true exists");
            TestAssert.True(timerStopBeforeDlgPos > dialogFlagPos && timerStopBeforeDlgPos < msgBoxDlgPos, "timer.Stop() before confirm MessageBox");
            TestAssert.True(dialogFinallyFalsePos > msgBoxDlgPos, "isConfirmDialogOpen reset in finally after MessageBox");
            TestAssert.True(recheckIsFinishedPos > dialogFinallyFalsePos, "IsFinished rechecked right after finally");
            TestAssert.True(restartStopwatchPos > recheckIsFinishedPos && timerRestartPos > restartStopwatchPos, "Stopwatch.Restart() before timer.Start()");

            // すべての $script:window.Close() 呼出前（近傍直前ブロック）に $script:timer.Stop() が存在すること
            MatchCollection closeCalls = Regex.Matches(ps1, @"\$script:window\.Close\(\)");
            TestAssert.True(closeCalls.Count >= 3, "expected >=3 window.Close() exit paths");
            for (int i = 0; i < closeCalls.Count; i++)
            {
                int pos = closeCalls[i].Index;
                int lookbackStart = Math.Max(0, pos - 600);
                string preceding = ps1.Substring(lookbackStart, pos - lookbackStart);
                TestAssert.Contains(preceding, "$script:timer.Stop()", "timer.Stop() must precede window.Close() #" + i);
            }

            string https = File.ReadAllText(Path.Combine(root, "src", "Windows", "HttpsWebRequestTransport.cs"), Encoding.UTF8);
            TestAssert.Contains(https, "ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;", "TLS 1.2 explicit assignment");
            TestAssert.DoesNotContain(https, "SecurityProtocol |=", "no bitwise OR");
            TestAssert.DoesNotContain(https, "ServerCertificateValidationCallback", "cert callback untouched");
            TestAssert.Contains(https, "AutomaticDecompression = DecompressionMethods.None", "gzip bomb protection");
        }

        private static void TestReadmeAndCiWorkflow()
        {
            string root = TestFixtures.FindRepositoryRoot();
            string readme = File.ReadAllText(Path.Combine(root, "README.md"), Encoding.UTF8);
            TestAssert.Contains(readme, "Unblock-File", "Zone.Identifier unblock guidance");
            TestAssert.Contains(readme, "Media Feature Pack", "Windows N guidance");
            TestAssert.Contains(readme, "start.bat", "launch steps");
            TestAssert.Contains(readme, "テスト用仮想CD", "virtual CD guidance");
            TestAssert.Contains(readme, "logs\\easycdmp3.log", "log location");

            string ci = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"), Encoding.UTF8);
            TestAssert.Contains(ci, "ubuntu-latest", "linux job");
            TestAssert.Contains(ci, "windows-latest", "windows job");
            TestAssert.Contains(ci, "csc.exe", "net48 csc verify");
            TestAssert.Contains(ci, "test_100%#1_", "special char wav test prefix");
            TestAssert.Contains(ci, "out_100%#1_", "special char mp3 output prefix");
            TestAssert.Contains(ci, " 100%", "special char dir suffix");
            TestAssert.Contains(ci, "0x30C6, 0x30B9, 0x30C8", "Japanese test word code points");
            TestAssert.Contains(ci, "0x65E5, 0x672C, 0x8A9E", "Japanese language word code points");
            TestAssert.Contains(ci, "0x66F2", "Japanese song word code point");
            TestAssert.Contains(ci, "0x30A2, 0x30FC, 0x30C6, 0x30A3, 0x30B9, 0x30C8", "Japanese artist code points");
            TestAssert.Contains(ci, "0x691C, 0x8A3C, 0x30A2, 0x30EB, 0x30D0, 0x30E0", "Japanese album code points");
            TestAssert.Contains(ci, "$jpWavName", "runtime wav variable");
            TestAssert.Contains(ci, "$jpMp3Name", "runtime mp3 variable");
            TestAssert.Contains(ci, "Check ci.yml is BOM-free pure ASCII", "CI non-ASCII regression check");
            TestAssert.Contains(ci, "EncodePcmToMp3", "direct PCM encode smoke test");
        }

        private static bool HasUtf8Bom(byte[] data)
        {
            return data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
        }

        private static bool ContainsByte(byte[] data, byte target)
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == target)
                {
                    return true;
                }
            }
            return false;
        }

        private static void AssertStrictCrlf(byte[] data, int startOffset, string label)
        {
            for (int i = startOffset; i < data.Length; i++)
            {
                if (data[i] == (byte)'\n')
                {
                    TestAssert.True(i > startOffset && data[i - 1] == (byte)'\r', "bare LF found in " + label);
                }
                else if (data[i] == (byte)'\r')
                {
                    TestAssert.True(i + 1 < data.Length && data[i + 1] == (byte)'\n', "bare CR found in " + label);
                }
            }
        }
    }
}
