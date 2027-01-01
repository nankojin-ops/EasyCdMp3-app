using System;
using System.Collections.Generic;

namespace EasyCdMp3.Tests
{
    public sealed class TestCaseEntry
    {
        public string Name { get; set; }
        public Action Body { get; set; }

        public TestCaseEntry(string name, Action body)
        {
            Name = name;
            Body = body;
        }
    }

    public static class Program
    {
        public static int Main(string[] args)
        {
            List<TestCaseEntry> tests = new List<TestCaseEntry>();

            QualityPresetTests.Register(tests);
            ErrorCatalogTests.Register(tests);
            PathSanitizerTests.Register(tests);
            OutputPathResolverTests.Register(tests);
            AtomicFileWriterTests.Register(tests);
            DiagnosticLoggerTests.Register(tests);
            MiniJsonParserTests.Register(tests);
            SettingsStoreTests.Register(tests);
            CdTocParserTests.Register(tests);
            DiscIdCalculatorTests.Register(tests);
            PcmConverterTests.Register(tests);
            ImageValidatorTests.Register(tests);
            Id3v2Tests.Register(tests);
            UrlSecurityPolicyTests.Register(tests);
            MetadataLookupClientTests.Register(tests);
            VirtualCdBackendTests.Register(tests);
            RipPipelineTests.Register(tests);
            BatchConversionPipelineTests.Register(tests);
            WindowsInteropPureTests.Register(tests);
            StaticAssetsTests.Register(tests);

            int passed = 0;
            int failed = 0;
            List<string> failures = new List<string>();

            Console.WriteLine("EasyCdMp3.Tests: running " + tests.Count + " tests...");
            for (int i = 0; i < tests.Count; i++)
            {
                TestCaseEntry tc = tests[i];
                try
                {
                    tc.Body();
                    passed++;
                    Console.WriteLine("[PASS] " + tc.Name);
                }
                catch (Exception ex)
                {
                    failed++;
                    string msg = tc.Name + " => " + ex.Message;
                    failures.Add(msg);
                    Console.WriteLine("[FAIL] " + msg);
                }
            }

            Console.WriteLine("Summary: total={0}, passed={1}, failed={2}, skipped=0", tests.Count, passed, failed);
            if (failed > 0)
            {
                Console.WriteLine("Failed tests:");
                for (int i = 0; i < failures.Count; i++)
                {
                    Console.WriteLine("  - " + failures[i]);
                }
                return 1;
            }
            return 0;
        }
    }
}
