using System;
using System.Collections.Generic;
using System.Globalization;

namespace MikroLab.Presentation
{
    /// <summary>
    /// Finds a byte sequence in a 64 KiB memory image. Shared by both Studio
    /// shells so the memory search box behaves identically everywhere.
    /// </summary>
    public static class MemorySearch
    {
        /// <summary>
        /// Parses a hex pattern such as "3E 90 D3 FB", "3E,90" or "3E90D3FB".
        /// A trailing 'h' per byte and a "0x" prefix are accepted.
        /// </summary>
        public static bool TryParseHexPattern(string text, out byte[] pattern)
        {
            pattern = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string trimmed = text.Trim();
            char[] separators = { ' ', '\t', ',', ';' };
            string[] tokens = trimmed.Split(separators, StringSplitOptions.RemoveEmptyEntries);

            var bytes = new List<byte>();
            if (tokens.Length > 1)
            {
                foreach (string raw in tokens)
                {
                    if (!TryParseByteToken(raw, out byte value)) return false;
                    bytes.Add(value);
                }
            }
            else
            {
                string single = trimmed;
                if (single.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    single = single.Substring(2);
                single = single.TrimEnd('h', 'H');
                if (single.Length == 0 || (single.Length & 1) != 0) return false;
                if (single.Length > 2)
                {
                    for (int i = 0; i < single.Length; i += 2)
                    {
                        if (!TryParseByteToken(single.Substring(i, 2), out byte value)) return false;
                        bytes.Add(value);
                    }
                }
                else if (!TryParseByteToken(single, out byte only))
                {
                    return false;
                }
                else
                {
                    bytes.Add(only);
                }
            }

            if (bytes.Count == 0) return false;
            pattern = bytes.ToArray();
            return true;
        }

        /// <summary>
        /// Returns the first address at or after <paramref name="startAddress"/>
        /// where <paramref name="pattern"/> occurs, or -1 when there is no match.
        /// With <paramref name="wrap"/> the search continues from address 0.
        /// </summary>
        public static int Find(byte[] memory, byte[] pattern, int startAddress, bool wrap = false)
        {
            if (memory == null) throw new ArgumentNullException(nameof(memory));
            if (pattern == null) throw new ArgumentNullException(nameof(pattern));
            if (pattern.Length == 0 || pattern.Length > memory.Length) return -1;

            int start = Math.Max(0, Math.Min(memory.Length, startAddress));
            int lastStart = memory.Length - pattern.Length;

            int found = FindInRange(memory, pattern, start, lastStart);
            if (found >= 0) return found;

            return wrap ? FindInRange(memory, pattern, 0, Math.Min(lastStart, start - 1)) : -1;
        }

        /// <summary>
        /// Finds the next occurrence after <paramref name="selectedAddress"/>,
        /// wrapping around to the start of memory. Pass -1 to start at 0.
        /// </summary>
        public static int FindNext(byte[] memory, byte[] pattern, int selectedAddress)
        {
            return Find(memory, pattern, selectedAddress + 1, wrap: true);
        }

        private static int FindInRange(byte[] memory, byte[] pattern, int first, int lastStart)
        {
            for (int address = first; address <= lastStart; address++)
            {
                if (memory[address] != pattern[0]) continue;

                bool match = true;
                for (int i = 1; i < pattern.Length; i++)
                {
                    if (memory[address + i] != pattern[i])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return address;
            }
            return -1;
        }

        private static bool TryParseByteToken(string token, out byte value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(token)) return false;

            string text = token.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(2);
            text = text.TrimEnd('h', 'H');
            if (text.Length == 0 || text.Length > 2) return false;

            return byte.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
    }
}
