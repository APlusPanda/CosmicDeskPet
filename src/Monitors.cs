// 显示器枚举（物理像素坐标）
// 作者：HenryWu
using System;
using System.Collections.Generic;

namespace CosmicDeskPet
{
    internal sealed class MonitorInfo
    {
        public IntPtr Handle;
        public string Device;
        public Native.RECT Bounds;
        public Native.RECT Work;
        public bool Primary;
        public double Scale;
    }

    internal static class Monitors
    {
        public static List<MonitorInfo> All()
        {
            var list = new List<MonitorInfo>();
            Native.MonitorEnumProc proc = (IntPtr h, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
            {
                var mi = new Native.MONITORINFOEX();
                mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (Native.GetMonitorInfo(h, ref mi))
                {
                    list.Add(new MonitorInfo
                    {
                        Handle = h,
                        Device = mi.szDevice ?? "",
                        Bounds = mi.rcMonitor,
                        Work = mi.rcWork,
                        Primary = (mi.dwFlags & Native.MONITORINFOF_PRIMARY) != 0,
                        Scale = Native.MonitorScale(h)
                    });
                }
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            GC.KeepAlive(proc);
            // 主屏排第一，其余按左上角坐标排序，保证切换顺序稳定
            list.Sort((a, b) =>
            {
                if (a.Primary != b.Primary) return a.Primary ? -1 : 1;
                int c = a.Bounds.Left.CompareTo(b.Bounds.Left);
                return c != 0 ? c : a.Bounds.Top.CompareTo(b.Bounds.Top);
            });
            return list;
        }

        public static MonitorInfo Primary(List<MonitorInfo> list)
        {
            foreach (var m in list) if (m.Primary) return m;
            return list.Count > 0 ? list[0] : null;
        }

        public static MonitorInfo Find(List<MonitorInfo> list, string device)
        {
            if (string.IsNullOrEmpty(device)) return null;
            foreach (var m in list)
                if (string.Equals(m.Device, device, StringComparison.OrdinalIgnoreCase)) return m;
            return null;
        }
    }
}
