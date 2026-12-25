using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace VenusControl
{
    /// <summary>
    /// UtechSmart Venus (wired, 04D9:FC55) configuration protocol.
    /// Command framing follows the MIT-licensed Es00bac Linux utility; the DPI encoding, macro
    /// layout and commit order were checked against the vendor's Windows driver 1.3.4.
    /// </summary>
    public static class Mouse
    {
        public const int Vid = 0x04D9, Pid = 0xFC55;
        public const int ImageSize = 0x1418;   // everything up to the end of macro slot 20
        const int MaxChunk = 56;

        // The only regions this app will ever write.
        static readonly int[][] Writable =
        {
            new[] { 0x0032, 0x003C },          // polling rate, two bytes per profile
            new[] { 0x0040, 0x03C0 },          // five profiles: DPI stages and buttons
            new[] { 0x0448, 0x0470 },          // five profiles: lighting
            new[] { 0x0478, ImageSize }        // macros
        };

        static readonly object Gate = new object();

        public static string FindPath()
        {
            var d = HidDevice.Find(Vid, Pid).FirstOrDefault(x => x.UsagePage == 0xFFA0 && x.FeatureLen >= 64);
            return d == null ? null : d.Path;
        }

        static HidDevice Open()
        {
            string p = FindPath();
            if (p == null) throw new IOException("The mouse is not connected.");
            return new HidDevice(p);
        }

        static byte[] ReadBlock(HidDevice d, int addr, int len)
        {
            // Another program can talk to the mouse between our request and reply, so the
            // echoed address and length are checked and the read retried if they differ.
            Exception last = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    var q = new byte[16];
                    q[0] = 2; q[1] = 0xF2; q[2] = (byte)addr; q[3] = (byte)(addr >> 8); q[4] = (byte)len;
                    d.SetFeature(q);
                    Thread.Sleep(5);
                    var r = len > 8 ? d.GetFeature(3, 64) : d.GetFeature(2, 16);
                    if (r[2] == (byte)addr && r[4] == len && (r[3] & 0x1F) == (addr >> 8))
                        return r.Skip(8).Take(len).ToArray();
                    last = new IOException("The mouse sent an unexpected reply.");
                }
                catch (System.ComponentModel.Win32Exception ex) { last = ex; }
                Thread.Sleep(20);
            }
            throw new IOException(string.Format("Could not read the mouse at 0x{0:X4}: {1}", addr, last.Message), last);
        }

        static byte[] ReadRange(HidDevice d, int from, int to)
        {
            var img = new byte[to - from];
            for (int a = from; a < to; a += MaxChunk)
            {
                int n = Math.Min(MaxChunk, to - a);
                Array.Copy(ReadBlock(d, a, n), 0, img, a - from, n);
            }
            return img;
        }

        public static byte[] ReadImage()
        {
            lock (Gate) using (var d = Open()) return ReadRange(d, 0, ImageSize);
        }

        public static int ReadActiveProfile()
        {
            lock (Gate) using (var d = Open()) return ReadBlock(d, 0x2C, 2)[0];
        }

        /// <summary>Switches the mouse to a profile (0 to 4), with the same write and commit the vendor driver uses.</summary>
        public static void SetActiveProfile(int profile)
        {
            if (profile < 0 || profile > 4) throw new ArgumentOutOfRangeException("profile");
            lock (Gate)
                using (var d = Open())
                {
                    WriteBlock(d, 0x2C, new byte[] { (byte)profile, 0 });
                    // 01 alone only changes the stored number; the others make the mouse use the
                    // new profile's settings, including its light. Same order as the vendor driver.
                    foreach (byte mask in new byte[] { 0x01, 0x04, 0x02, 0x08 }) Control(d, mask);
                    if (ReadBlock(d, 0x2C, 2)[0] != profile) throw new IOException("The mouse did not switch profile.");
                }
        }

        static void WriteBlock(HidDevice d, int addr, byte[] data)
        {
            var p = new byte[data.Length > 8 ? 64 : 16];
            p[0] = (byte)(data.Length > 8 ? 3 : 2);
            p[1] = 0xF3; p[2] = (byte)addr; p[3] = (byte)(addr >> 8); p[4] = (byte)data.Length;
            Array.Copy(data, 0, p, 8, data.Length);
            d.SetFeature(p);
            Thread.Sleep(10);
        }

        static void Control(HidDevice d, byte mask)
        {
            var p = new byte[16];
            p[0] = 2; p[1] = 0xF1; p[2] = 2; p[3] = mask;
            d.SetFeature(p);
            Thread.Sleep(60);
        }

        /// <summary>Ranges that differ, on even boundaries, limited to one packet each.</summary>
        public static List<int[]> Diff(byte[] now, byte[] want)
        {
            var list = new List<int[]>();
            foreach (var r in Writable)
                for (int a = r[0]; a < r[1]; a += 2)
                {
                    if (now[a] == want[a] && now[a + 1] == want[a + 1]) continue;
                    var last = list.Count > 0 ? list[list.Count - 1] : null;
                    // Join nearby changes, but never across a region boundary.
                    if (last != null && last[0] >= r[0] && a - last[1] <= 8 && a + 2 - last[0] <= MaxChunk) last[1] = a + 2;
                    else list.Add(new[] { a, a + 2 });
                }
            return list;
        }

        /// <summary>
        /// Writes only what changed, saves it on the mouse, then reads everything back.
        /// Returns the image the mouse actually holds. Throws if it does not match.
        /// </summary>
        public static byte[] Apply(byte[] want, bool forceCommit)
        {
            if (want.Length != ImageSize) throw new ArgumentException("Wrong image size.");
            lock (Gate)
                using (var d = Open())
                {
                    var now = ReadRange(d, 0, ImageSize);
                    var diff = Diff(now, want);
                    if (diff.Count == 0 && !forceCommit) return now;
                    foreach (var r in diff)
                        WriteBlock(d, r[0], want.Skip(r[0]).Take(r[1] - r[0]).ToArray());
                    foreach (byte mask in new byte[] { 0x10, 0x04, 0x01, 0x02, 0x08 }) Control(d, mask);
                    Thread.Sleep(150);
                    var after = ReadRange(d, 0, ImageSize);
                    var left = Diff(after, want);
                    if (left.Count > 0)
                        throw new IOException(string.Format("The mouse did not keep {0} change(s), first at 0x{1:X4}.", left.Count, left[0][0]));
                    return after;
                }
        }

        // Never send command F5 to set a polling rate, as the Linux utility does. In the vendor
        // driver F5 00 pauses the mouse and F5 01 resumes it; any other value leaves it frozen.
        // The rate is stored per profile, as the interval in milliseconds.
        public static int PollingAddress(int profile) { return 0x32 + 2 * profile; }
        public static readonly int[] PollingRates = { 125, 250, 500, 1000 };
        public static byte PollingCode(int hz)
        {
            if (Array.IndexOf(PollingRates, hz) < 0) throw new ArgumentOutOfRangeException("hz");
            return (byte)(1000 / hz);
        }
    }
}