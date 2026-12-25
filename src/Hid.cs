using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VenusControl
{
    public class HidInfo
    {
        public string Path;
        public ushort UsagePage, Usage;
        public int InputLen, OutputLen, FeatureLen;
    }

    /// <summary>Thin wrapper over the Windows HID API. Feature reports only.</summary>
    public sealed class HidDevice : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct Caps
        {
            public ushort Usage, UsagePage, InputLen, OutputLen, FeatureLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 10)] public ushort[] Counts;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid g, int i, ref InterfaceData d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref InterfaceData d, IntPtr detail, int size, out int need, IntPtr dev);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string p, uint access, int share, IntPtr sec, int disp, int flags, IntPtr t);

        readonly SafeFileHandle _h;

        public HidDevice(string path)
        {
            _h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (_h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void SetFeature(byte[] b)
        {
            if (!HidD_SetFeature(_h, b, b.Length)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public byte[] GetFeature(byte id, int len)
        {
            var b = new byte[len];
            b[0] = id;
            if (!HidD_GetFeature(_h, b, len)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return b;
        }

        public void Dispose() { _h.Dispose(); }

        public static List<HidInfo> Find(int vid, int pid)
        {
            var result = new List<HidInfo>();
            string match = string.Format("vid_{0:x4}&pid_{1:x4}", vid, pid);
            Guid g;
            HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
            if (set == new IntPtr(-1)) return result;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new InterfaceData();
                    d.Size = Marshal.SizeOf(typeof(InterfaceData));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                    int need;
                    SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                        if (path.IndexOf(match, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        // Access 0: query capabilities without needing read/write rights.
                        using (var h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                        {
                            IntPtr pp;
                            if (h.IsInvalid || !HidD_GetPreparsedData(h, out pp)) continue;
                            Caps c;
                            HidP_GetCaps(pp, out c);
                            HidD_FreePreparsedData(pp);
                            result.Add(new HidInfo { Path = path, UsagePage = c.UsagePage, Usage = c.Usage, InputLen = c.InputLen, OutputLen = c.OutputLen, FeatureLen = c.FeatureLen });
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return result;
        }
    }
}
