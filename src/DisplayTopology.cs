using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

internal static class DisplayTopology
{
    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] byte[] pathInfo,
        ref uint modes, [Out] byte[] modeInfo, IntPtr topology);
    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] info);

    internal sealed class Target
    {
        internal uint Id;
        internal uint Technology;
        internal bool Active;
        internal bool Available;
        internal string MonitorPath;
        internal string AdapterPath;
        internal string Name;
    }

    internal static List<Target> Read(bool activeOnly = false)
    {
        uint flags = activeOnly ? 2U : 1U;
        uint paths, modes;
        Check("GetDisplayConfigBufferSizes", GetDisplayConfigBufferSizes(flags, out paths, out modes));
        if (paths > 8192 || modes > 8192) throw new InvalidOperationException("Unexpected display topology size.");
        if (paths == 0) return new List<Target>();
        byte[] pathData = new byte[paths * 72];
        byte[] modeData = new byte[modes * 64];
        Check("QueryDisplayConfig", QueryDisplayConfig(flags, ref paths, pathData, ref modes, modeData, IntPtr.Zero));
        var result = new List<Target>();
        var seen = new HashSet<string>();
        for (int i = 0; i < paths; i++)
        {
            int offset = 72 * i + 20;
            uint id = BitConverter.ToUInt32(pathData, offset + 8);
            uint technology = BitConverter.ToUInt32(pathData, offset + 16);
            bool active = (BitConverter.ToUInt32(pathData, offset + 48) & 1) != 0;
            bool available = BitConverter.ToInt32(pathData, offset + 40) != 0;
            string key = BitConverter.ToString(pathData, offset, 12);
            if (!seen.Add(key)) continue;
            OledRead.Log("Windows path target=0x{0:X8} tech={1} active={2} available={3}", id, technology, active, available);
            if (!available && !active) continue;
            byte[] monitor = DeviceInfo(2, 420, pathData, offset, id);
            byte[] adapter = DeviceInfo(4, 276, pathData, offset, 0);
            var target = new Target {
                Id = id, Technology = technology, Active = active, Available = available,
                MonitorPath = ReadString(monitor, 164, 256), AdapterPath = ReadString(adapter, 20, 256),
                Name = ReadString(monitor, 36, 128)
            };
            OledRead.Log("Windows target id=0x{0:X8} tech={1} monitor={2} adapter={3} name={4}",
                target.Id, target.Technology, target.MonitorPath, target.AdapterPath, target.Name);
            result.Add(target);
        }
        return result;
    }

    private static byte[] DeviceInfo(uint type, int size, byte[] pathData, int offset, uint id)
    {
        byte[] data = new byte[size];
        BitConverter.GetBytes(type).CopyTo(data, 0);
        BitConverter.GetBytes(size).CopyTo(data, 4);
        Array.Copy(pathData, offset, data, 8, 8);
        BitConverter.GetBytes(id).CopyTo(data, 16);
        Check("DisplayConfigGetDeviceInfo(type " + type + ")", DisplayConfigGetDeviceInfo(data));
        return data;
    }

    private static string ReadString(byte[] data, int start, int length)
    {
        return Encoding.Unicode.GetString(data, start, length).Split('\0')[0];
    }

    private static void Check(string operation, int result)
    {
        OledRead.Log("{0} -> {1}", operation, result);
        if (result != 0) throw new Win32Exception(result, operation + " failed.");
    }
}
