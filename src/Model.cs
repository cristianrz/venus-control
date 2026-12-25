using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace VenusControl
{
    /// <summary>DPI steps and their stored form, taken from the vendor driver's lookup tables.</summary>
    public static class Dpi
    {
        static readonly byte[] T0 = { 0,4,6,9,11,13,15,18,20,22,24,27,29,31,33,36,38,40,43,45,47,49,52,54,56,58,61,63,65,67,70,72,74,77,79,81,83,86,88,90,92,95,97,99,102,104,106,108,111,113,115,117,120,122,124,127,129,131,133,135,138,140 };
        static readonly byte[] T1 = { 72,74,77,79,81,83,86,88,90,92,95,97,99,102,104,106,108,111,113,115,117,120,122,124,127,129,131,133,135,138,140 };
        static readonly byte[] T4 = { 95,97,99,102,104,106,108,111,113,115,117,120,122,124 };
        public const int Min = 1, Max = 106;   // step 0 (100 DPI) is stored as 0, so it is not offered

        public static int Value(int i)
        {
            return i <= 61 ? (i + 1) * 100 : i <= 92 ? (i - 30) * 200 : i == 106 ? 16400 : (i - 51) * 300;
        }
        public static byte[] Encode(int i)
        {
            if (i < Min || i > Max) throw new ArgumentOutOfRangeException("i");
            return i <= 61 ? new[] { T0[i], (byte)0 } : i <= 92 ? new[] { T1[i - 62], (byte)1 } : new[] { T4[i - 93], (byte)4 };
        }
        public static int Decode(byte raw, byte flag)
        {
            int k = Array.IndexOf(flag == 0 ? T0 : flag == 1 ? T1 : flag == 4 ? T4 : new byte[0], raw);
            return k < 0 ? -1 : k + (flag == 0 ? 0 : flag == 1 ? 62 : 93);
        }
    }

    public static class Layout
    {
        public static readonly int[] Base = { 0x040, 0x100, 0x1B0, 0x260, 0x310 };
        public static int Button(int profile, int index) { return Base[profile] + 0x42 + 4 * index; }
        public static int Stage(int profile, int stage) { return Base[profile] + 4 + 6 * stage; }
        public static int Light(int profile) { return 0x448 + 8 * profile; }
        public const int MacroCount = 20, MacroSize = 200, MacroEvents = 66;
        public static int Macro(int i) { return 0x478 + MacroSize * i; }

        // Index in the mouse's button table -> name on the mouse
        public static readonly int[] MainButtons = { 0, 1, 2, 3, 4, 5, 19 };
        public static string ButtonName(int i)
        {
            switch (i)
            {
                case 0: return "Left button";
                case 1: return "Right button";
                case 2: return "Wheel click";
                case 3: return "Fire button";
                case 4: return "DPI + button";
                case 5: return "DPI \u2212 button";
                case 19: return "Profile button";
                default: return "Side " + (i - 5);
            }
        }
    }

    public class Fixed
    {
        public string Name; public byte[] Code;
        public Fixed(string n, params byte[] c) { Name = n; Code = c; }
        public override string ToString() { return Name; }
    }

    public static class Actions
    {
        public static readonly Fixed[] All =
        {
            new Fixed("Disabled", 0, 0, 0, 0),
            new Fixed("Left click", 0x81, 0, 0, 0), new Fixed("Right click", 0x82, 0, 0, 0), new Fixed("Middle click", 0x83, 0, 0, 0),
            new Fixed("Back", 0x84, 0, 0, 0), new Fixed("Forward", 0x85, 0, 0, 0),
            new Fixed("Scroll up", 0x8B, 0, 0, 0), new Fixed("Scroll down", 0x8C, 0, 0, 0),
            new Fixed("DPI: next stage", 0x88, 0, 0, 0), new Fixed("DPI +", 0x8A, 0, 0, 0), new Fixed("DPI \u2212", 0x89, 0, 0, 0),
            new Fixed("Profile: next in cycle", 0x8D, 0, 0, 0), new Fixed("Profile +", 0x94, 0, 0, 0), new Fixed("Profile \u2212", 0x95, 0, 0, 0),
            new Fixed("Polling rate +", 0x97, 0, 0, 0), new Fixed("Polling rate \u2212", 0x98, 0, 0, 0), new Fixed("Lighting: next effect", 0x9B, 4, 0, 0),
            new Fixed("Play / pause", 0x8E, 1, 0xCD, 0), new Fixed("Stop", 0x8E, 1, 0xB7, 0),
            new Fixed("Previous track", 0x8E, 1, 0xB6, 0), new Fixed("Next track", 0x8E, 1, 0xB5, 0),
            new Fixed("Volume up", 0x8E, 1, 0xE9, 0), new Fixed("Volume down", 0x8E, 1, 0xEA, 0), new Fixed("Mute", 0x8E, 1, 0xE2, 0)
        };

        public static Fixed FindFixed(byte[] b) { return All.FirstOrDefault(a => a.Code.SequenceEqual(b)); }
        public static bool IsKey(byte[] b) { return (b[0] == 0x90 && b[1] == 0 || b[0] == 0x8F && (b[1] & 0xF0) == 0) && b[3] == 0; }
        public static bool IsMacro(byte[] b) { return b[0] == 0x91 && (b[1] & 0x3F) < Layout.MacroCount && (b[1] & 0xC0) != 0xC0; }
        public static bool IsFire(byte[] b) { return b[0] == 0x99; }

        public static byte[] Key(int mods, int usage) { return new byte[] { (byte)(mods == 0 ? 0x90 : 0x8F), (byte)mods, (byte)usage, 0 }; }

        /// <summary>mode: 0 = run count times, 1 = repeat while held, 2 = repeat until pressed again.</summary>
        public static byte[] Macro(int slot, int mode, int count)
        {
            if (mode == 1) return new byte[] { 0x91, (byte)(slot | 0x80), 1, 0 };
            if (mode == 2) return new byte[] { 0x91, (byte)(slot | 0x40), 0xFF, 0xFF };
            return new byte[] { 0x91, (byte)slot, (byte)count, (byte)(count >> 8) };
        }

        public static string Describe(byte[] b, Func<int, string> macroName)
        {
            var f = FindFixed(b);
            if (f != null) return f.Name;
            if (IsKey(b))
            {
                var parts = new List<string>();
                if ((b[1] & 1) != 0) parts.Add("Ctrl");
                if ((b[1] & 2) != 0) parts.Add("Shift");
                if ((b[1] & 4) != 0) parts.Add("Alt");
                if ((b[1] & 8) != 0) parts.Add("Win");
                if (b[2] != 0) parts.Add(Keys.Name(b[2]));
                return parts.Count == 0 ? "No key" : string.Join(" + ", parts);
            }
            if (IsMacro(b))
                return "Macro: " + macroName(b[1] & 0x3F) + ((b[1] & 0x80) != 0 ? " (while held)" : (b[1] & 0x40) != 0 ? " (toggle)" : b[2] + 256 * b[3] > 1 ? " \u00D7" + (b[2] + 256 * b[3]) : "");
            if (IsFire(b))
                return "Rapid fire: " + (b[1] == 0x81 ? "left click" : b[1] == 0x82 ? "right click" : b[1] == 0x83 ? "middle click" : Keys.Name(b[1])) + " \u00D7" + b[2];
            return "Other (" + BitConverter.ToString(b) + ")";
        }
    }

    /// <summary>One 3-byte macro step. Unknown steps are carried through untouched.</summary>
    public class Step
    {
        public byte Op, A, B;
        public Step(byte op, byte a, byte b) { Op = op; A = a; B = b; }
        public static Step Down(int usage) { return new Step(0x84, (byte)usage, 0); }
        public static Step Up(int usage) { return new Step(0x04, (byte)usage, 0); }
        public static Step Delay(int ms) { ms = Math.Max(1, Math.Min(65535, ms)); return new Step(0x06, (byte)ms, (byte)(ms >> 8)); }
        public bool IsDelay { get { return Op == 6; } }
        public int Ms { get { return A + 256 * B; } }
        public bool IsKey { get { return (Op == 0x84 || Op == 0x04) && B == 0; } }
        public string Icon { get { return IsDelay ? "\uE823" : "\uE765"; } }
        public string Arrow { get { return !IsKey ? "" : Op == 0x84 ? "\uE896" : "\uE898"; } }
        public string Label { get { return IsDelay ? Seconds(Ms) + "s" : IsKey ? Keys.Name(A) : ToString(); } }
        public static string Seconds(int ms) { return (ms / 1000.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }
        public override string ToString()
        {
            if (Op == 0x84 && B == 0) return "\u2193  Press " + Keys.Name(A);
            if (Op == 0x04 && B == 0) return "\u2191  Release " + Keys.Name(A);
            if (Op == 0x06) return "      wait " + Ms + " ms";
            return string.Format("Other ({0:X2}-{1:X2}-{2:X2})", Op, A, B);
        }
    }

    public static class Macros
    {
        public static List<Step> Read(byte[] img, int slot)
        {
            var list = new List<Step>();
            int o = Layout.Macro(slot);
            for (int i = 0; i < Layout.MacroEvents; i++, o += 3)
            {
                if (img[o] == 0 && img[o + 1] == 0 && img[o + 2] == 0) break;
                list.Add(new Step(img[o], img[o + 1], img[o + 2]));
            }
            return list;
        }

        public static void Write(byte[] img, int slot, IList<Step> steps)
        {
            if (steps.Count > Layout.MacroEvents) throw new ArgumentException("A macro can hold at most " + Layout.MacroEvents + " steps.");
            int o = Layout.Macro(slot);
            Array.Clear(img, o, Layout.MacroSize);
            foreach (var s in steps) { img[o++] = s.Op; img[o++] = s.A; img[o++] = s.B; }
        }

        /// <summary>Keys that are pressed but never released, which would stay stuck down.</summary>
        public static List<int> Stuck(IEnumerable<Step> steps)
        {
            var held = new List<int>();
            foreach (var s in steps)
            {
                if (s.Op == 0x84 && !held.Contains(s.A)) held.Add(s.A);
                if (s.Op == 0x04) held.Remove(s.A);
            }
            return held;
        }
    }

    /// <summary>HID key codes, matched to physical keys by scan code so any keyboard layout works.</summary>
    public static class Keys
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetKeyNameTextW(int lParam, StringBuilder s, int n);

        static readonly Dictionary<int, int> ScanOf = new Dictionary<int, int>();   // usage -> scan (0x100 = extended)
        static readonly Dictionary<int, int> UsageOf = new Dictionary<int, int>();

        static Keys()
        {
            int[] letters = { 0x1E,0x30,0x2E,0x20,0x12,0x21,0x22,0x23,0x17,0x24,0x25,0x26,0x32,0x31,0x18,0x19,0x10,0x13,0x1F,0x14,0x16,0x2F,0x11,0x2D,0x15,0x2C };
            for (int i = 0; i < 26; i++) Add(4 + i, letters[i]);
            for (int i = 0; i < 10; i++) { Add(0x1E + i, 2 + i); Add(0x3A + i, 0x3B + i); }
            int[] rest =
            {
                0x28,0x1C, 0x29,0x01, 0x2A,0x0E, 0x2B,0x0F, 0x2C,0x39, 0x2D,0x0C, 0x2E,0x0D, 0x2F,0x1A, 0x30,0x1B, 0x31,0x2B,
                0x33,0x27, 0x34,0x28, 0x35,0x29, 0x36,0x33, 0x37,0x34, 0x38,0x35, 0x39,0x3A, 0x44,0x57, 0x45,0x58,
                0x46,0x137, 0x47,0x46, 0x48,0x45, 0x49,0x152, 0x4A,0x147, 0x4B,0x149, 0x4C,0x153, 0x4D,0x14F, 0x4E,0x151,
                0x4F,0x14D, 0x50,0x14B, 0x51,0x150, 0x52,0x148, 0x53,0x145, 0x54,0x135, 0x55,0x37, 0x56,0x4A, 0x57,0x4E, 0x58,0x11C,
                0x59,0x4F, 0x5A,0x50, 0x5B,0x51, 0x5C,0x4B, 0x5D,0x4C, 0x5E,0x4D, 0x5F,0x47, 0x60,0x48, 0x61,0x49, 0x62,0x52, 0x63,0x53,
                0x64,0x56, 0x65,0x15D, 0x68,0x64, 0x69,0x65, 0x6A,0x66, 0x6B,0x67, 0x6C,0x68, 0x6D,0x69, 0x6E,0x6A, 0x6F,0x6B, 0x70,0x6C, 0x71,0x6D, 0x72,0x6E, 0x73,0x76,
                0xE0,0x1D, 0xE1,0x2A, 0xE2,0x38, 0xE3,0x15B, 0xE4,0x11D, 0xE5,0x36, 0xE6,0x138, 0xE7,0x15C
            };
            for (int i = 0; i < rest.Length; i += 2) Add(rest[i], rest[i + 1]);
        }

        static void Add(int usage, int scan) { ScanOf[usage] = scan; UsageOf[scan] = usage; }

        public static IEnumerable<int> Usages { get { return ScanOf.Keys.OrderBy(k => k); } }

        /// <summary>Usage for a WM_KEYDOWN/WM_KEYUP lParam, or 0.</summary>
        public static int FromMessage(long lParam)
        {
            int scan = (int)((lParam >> 16) & 0x1FF), u;
            if (UsageOf.TryGetValue(scan, out u)) return u;
            return UsageOf.TryGetValue(scan & 0xFF, out u) ? u : 0;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern short VkKeyScanW(char c);
        [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code, uint type);

        /// <summary>Key presses that type the text on the current keyboard layout, or null with the character that has no key.</summary>
        public static List<Step> Type(string text, out char bad)
        {
            var l = new List<Step>(); bad = (char)0;
            foreach (char ch in text)
            {
                short v = VkKeyScanW(ch); int u;
                if (v < 0 || (v & 0xF800) != 0 || !UsageOf.TryGetValue((int)MapVirtualKeyW((uint)(v & 0xFF), 0), out u)) { bad = ch; return null; }
                var mods = new List<int>();
                if ((v & 0x100) != 0) mods.Add(0xE1);
                if ((v & 0x600) == 0x600) mods.Add(0xE6);   // Ctrl + Alt is the AltGr key
                else if ((v & 0x200) != 0) mods.Add(0xE0);
                else if ((v & 0x400) != 0) mods.Add(0xE2);
                foreach (int m in mods) l.Add(Step.Down(m));
                l.Add(Step.Down(u)); l.Add(Step.Up(u));
                foreach (int m in mods) l.Add(Step.Up(m));
            }
            return l;
        }

        public static string Name(int usage)
        {
            switch (usage)
            {
                case 0x48: return "Pause";
                case 0x53: return "Num Lock";
                case 0x65: return "Menu";
                case 0xE0: return "Left Ctrl";
                case 0xE1: return "Left Shift";
                case 0xE2: return "Left Alt";
                case 0xE3: return "Left Win";
                case 0xE7: return "Right Win";
            }
            if (usage >= 0x68 && usage <= 0x73) return "F" + (13 + usage - 0x68);
            int scan;
            if (!ScanOf.TryGetValue(usage, out scan)) return string.Format("Key 0x{0:X2}", usage);
            var sb = new StringBuilder(64);
            return GetKeyNameTextW(scan << 16, sb, 64) > 0 ? sb.ToString() : string.Format("Key 0x{0:X2}", usage);
        }
    }
}
