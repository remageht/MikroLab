using System;
using MikroLab.Presentation;

namespace MikroLab.Tests
{
    /// <summary>
    /// Hex-pattern parsing and byte-sequence search used by the Studio
    /// memory panel in both shells.
    /// </summary>
    public static class MemorySearchTests
    {
        private static int _passed;

        public static void RunAll()
        {
            Console.WriteLine("[TEST SUITE] MemorySearchTests (hex pattern parse, find next with wrap)");
            _passed = 0;

            Test_ParseSeparatedPattern();
            Test_ParseSingleTokenAndSuffixes();
            Test_ParseRejectsInvalidInput();
            Test_FindSequence();
            Test_FindNextWrapsAround();
            Test_FindNotFound();

            Console.WriteLine($"  All MemorySearchTests PASSED ({_passed} tests).\n");
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
        }

        private static void Pass(string name)
        {
            _passed++;
            Console.WriteLine("  [PASS] " + name);
        }

        private static void Test_ParseSeparatedPattern()
        {
            Assert(MemorySearch.TryParseHexPattern("3E 90 D3 FB", out byte[] spaced), "spaced pattern must parse");
            Assert(spaced.Length == 4 && spaced[0] == 0x3E && spaced[1] == 0x90 && spaced[2] == 0xD3 && spaced[3] == 0xFB,
                "spaced pattern bytes must match");

            Assert(MemorySearch.TryParseHexPattern("3e,90;fb", out byte[] separated), "comma/semicolon pattern must parse");
            Assert(separated.Length == 3 && separated[0] == 0x3E && separated[1] == 0x90 && separated[2] == 0xFB,
                "separated pattern bytes must match");

            Pass("separated hex patterns parse to bytes");
        }

        private static void Test_ParseSingleTokenAndSuffixes()
        {
            Assert(MemorySearch.TryParseHexPattern("3E90D3FB", out byte[] compact), "compact pattern must parse");
            Assert(compact.Length == 4 && compact[0] == 0x3E && compact[3] == 0xFB, "compact pattern bytes must match");

            Assert(MemorySearch.TryParseHexPattern(" 0x3E ", out byte[] single), "single byte with 0x prefix must parse");
            Assert(single.Length == 1 && single[0] == 0x3E, "single byte value must match");

            Assert(MemorySearch.TryParseHexPattern("90h", out byte[] suffixed), "byte with h suffix must parse");
            Assert(suffixed.Length == 1 && suffixed[0] == 0x90, "h-suffixed byte value must match");

            Pass("compact/single hex patterns parse to bytes");
        }

        private static void Test_ParseRejectsInvalidInput()
        {
            Assert(!MemorySearch.TryParseHexPattern(null, out _), "null pattern must be rejected");
            Assert(!MemorySearch.TryParseHexPattern("   ", out _), "blank pattern must be rejected");
            Assert(!MemorySearch.TryParseHexPattern("ZZ", out _), "non-hex token must be rejected");
            Assert(!MemorySearch.TryParseHexPattern("ABC", out _), "odd-length compact pattern must be rejected");
            Assert(!MemorySearch.TryParseHexPattern("3E XYZ", out _), "invalid token in sequence must be rejected");

            Pass("invalid hex patterns are rejected");
        }

        private static byte[] MakeMemory()
        {
            var memory = new byte[0x10000];
            memory[0x0000] = 0x3E;
            memory[0x8000] = 0x3E;
            memory[0x8001] = 0x90;
            memory[0x8002] = 0xD3;
            memory[0x8003] = 0xFB;
            return memory;
        }

        private static void Test_FindSequence()
        {
            byte[] memory = MakeMemory();
            Assert(MemorySearch.TryParseHexPattern("3E 90 D3 FB", out byte[] pattern), "pattern must parse");

            Assert(MemorySearch.Find(memory, pattern, 0) == 0x8000, "sequence must be found at 8000h");
            Assert(MemorySearch.Find(memory, pattern, 0x8000) == 0x8000, "search must include the start address itself");
            Assert(MemorySearch.Find(memory, new byte[] { 0x00 }, 0x10) == 0x10, "single zero byte must be found");

            Pass("byte sequence is found at the expected address");
        }

        private static void Test_FindNextWrapsAround()
        {
            byte[] memory = MakeMemory();
            var pattern = new byte[] { 0x3E, 0x90 };

            Assert(MemorySearch.FindNext(memory, pattern, -1) == 0x8000, "first search must start at 0");

            // Only 8000h matches the two-byte pattern, so the next search wraps and finds it again.
            Assert(MemorySearch.FindNext(memory, pattern, 0x8000) == 0x8000, "wrapped search must find the sequence again");
            Assert(MemorySearch.FindNext(memory, pattern, 0x9000) == 0x8000, "search after the match must wrap to it");

            Pass("search wraps around to earlier matches");
        }

        private static void Test_FindNotFound()
        {
            byte[] memory = MakeMemory();
            Assert(MemorySearch.Find(memory, new byte[] { 0x11, 0x22, 0x33 }, 0, wrap: true) == -1,
                "absent sequence must return -1");
            Assert(MemorySearch.Find(memory, Array.Empty<byte>(), 0) == -1, "empty pattern must return -1");
            Assert(MemorySearch.Find(memory, new byte[0x10001], 0) == -1, "oversized pattern must return -1");

            Pass("missing patterns report -1");
        }
    }
}
