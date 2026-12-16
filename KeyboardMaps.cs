using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Pasteboard
{
    /// <summary>
    /// Builds "wrong keyboard layout" maps from the layouts installed in Windows, so the fix works
    /// for any Cyrillic language (Ukrainian, Russian, Belarusian, Bulgarian, Serbian, Macedonian, Kazakh…).
    /// Each pair = the same physical key in the Latin layout and in a Cyrillic layout.
    /// </summary>
    static class KeyboardMaps
    {
        [DllImport("user32.dll")] static extern int GetKeyboardLayoutList(int n, IntPtr[] list);
        [DllImport("user32.dll")] static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr hkl);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder buf, int bufSize, uint flags, IntPtr hkl);

        public class Result
        {
            public string Latin = "", Cyrillic = "";       // Latin → target Cyrillic (same length)
            public string BackCyr = "", BackLatin = "";    // every installed Cyrillic layout → Latin
            public string TargetName = "";
        }

        static readonly uint[] Keys = Build();
        static uint[] Build()
        {
            var k = new List<uint>();
            for (uint v = 0x30; v <= 0x39; v++) k.Add(v);  // digits
            for (uint v = 0x41; v <= 0x5A; v++) k.Add(v);  // letters
            foreach (uint v in new uint[] { 0xBA, 0xBB, 0xBC, 0xBD, 0xBE, 0xBF, 0xC0, 0xDB, 0xDC, 0xDD, 0xDE, 0xE2 }) k.Add(v);
            return k.ToArray();
        }

        static char CharFor(uint vk, bool shift, IntPtr hkl)
        {
            var state = new byte[256];
            if (shift) state[0x10] = 0x80;
            var sb = new StringBuilder(8);
            uint scan = MapVirtualKeyEx(vk, 0, hkl);
            int n = ToUnicodeEx(vk, scan, state, sb, sb.Capacity, 4 /* don't change keyboard state */, hkl);
            if (n < 0)
            {
                // dead key: flush it so it doesn't leak into the next call
                ToUnicodeEx(0x20, MapVirtualKeyEx(0x20, 0, hkl), new byte[256], sb, sb.Capacity, 4, hkl);
                return '\0';
            }
            return n == 1 && !char.IsControl(sb[0]) ? sb[0] : '\0';
        }

        static bool IsCyr(char c) => c >= 'Ѐ' && c <= 'ӿ';
        static bool IsLatin(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        public static Result Get()
        {
            var res = new Result();
            try
            {
                var list = new IntPtr[64];
                int count = GetKeyboardLayoutList(list.Length, list);
                IntPtr latin = IntPtr.Zero;
                var cyr = new List<IntPtr>();
                for (int i = 0; i < count; i++)
                {
                    char q = CharFor(0x51, false, list[i]); // the key labelled Q
                    if (IsCyr(q)) cyr.Add(list[i]);
                    else if (latin == IntPtr.Zero && IsLatin(q)) latin = list[i];
                }
                if (latin == IntPtr.Zero || cyr.Count == 0) return res; // the page falls back to its built-in EN↔UA map

                var l = new StringBuilder(); var c = new StringBuilder();
                var seenL = new HashSet<char>();
                foreach (uint vk in Keys)
                    foreach (bool sh in new[] { false, true })
                    {
                        char a = CharFor(vk, sh, latin), b = CharFor(vk, sh, cyr[0]);
                        if (a == '\0' || b == '\0' || a == b || !seenL.Add(a)) continue;
                        l.Append(a); c.Append(b);
                    }
                res.Latin = l.ToString(); res.Cyrillic = c.ToString();

                var bl = new StringBuilder(); var bc = new StringBuilder();
                var seenC = new HashSet<char>();
                foreach (var h in cyr)
                    foreach (uint vk in Keys)
                        foreach (bool sh in new[] { false, true })
                        {
                            char a = CharFor(vk, sh, latin), b = CharFor(vk, sh, h);
                            if (a == '\0' || b == '\0' || a == b || !seenC.Add(b)) continue;
                            bc.Append(b); bl.Append(a);
                        }
                res.BackCyr = bc.ToString(); res.BackLatin = bl.ToString();

                try { res.TargetName = new CultureInfo((int)((long)cyr[0] & 0xFFFF)).NativeName; } catch { }
            }
            catch { }
            return res;
        }

        public static string Js(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s) sb.Append("\\u").Append(((int)ch).ToString("x4"));
            return sb.Append('"').ToString();
        }
    }
}
