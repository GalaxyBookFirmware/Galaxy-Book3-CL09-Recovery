using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal static class IgclInventory
{
    private const string PackageDllHash = "8f451b2bcbbeef54c44aa2149f4c83948bc7d162c44b11132f20081dbeedc832";
    private const uint SearchSystem32 = 0x800;
    private const int MaxHandles = 256;
    internal const int LegacyInitSize = 20;
    internal const int PublicInitSize = 36;
    internal const int DisplayPropertiesSize = 0xC8;
    internal const int AuxArgsSize = 0xB0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Init([In, Out] byte[] args, out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Close(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint LegacyDevices(ref uint count, IntPtr handles);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint PublicDevices(IntPtr session, ref uint count, IntPtr handles);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Outputs(IntPtr device, ref uint count, IntPtr handles);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Properties(IntPtr display, [In, Out] byte[] properties);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AuxAccess(IntPtr display, [In, Out] byte[] transaction);
    private delegate uint CountedCall(ref uint count, IntPtr handles);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string symbol);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr module);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern bool IsUserAnAdmin();

    internal static void Run(string file, bool queryVersions, Action<IConfigPageTransport> acquire = null, int[] pageOrder = null)
    {
        var expected = queryVersions ? new PanelVersions(0x0203, 0x010B) : null;
        RunPinned(file, PackageDllHash, false, queryVersions, expected, acquire, pageOrder);
    }

    internal static PanelVersions RunDonor(string file, string hash, bool queryVersions,
        PanelVersions expected = null, Action<IConfigPageTransport> acquire = null, int[] pageOrder = null)
    {
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit) ||
            hash.Equals(PackageDllHash, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use the SHA-256 of the reviewed, driver-matched public IGCL library.");
        return RunPinned(file, hash, true, queryVersions, expected, acquire, pageOrder);
    }

    internal static void RunBook3Readback(string file, Book3Readback.Pass pass, bool requireFirst = false)
    {
        RunPinned(file, PackageDllHash, false, true, null,
            pass.Read, PageZeroExperiment.KnownFlashPageOrder(), pass, requireFirst);
    }

    private static PanelVersions RunPinned(string file, string expectedHash, bool modern, bool queryVersions,
        PanelVersions expected, Action<IConfigPageTransport> acquire, int[] pageOrder, Book3Readback.Pass readback = null,
        bool requireFirst = false)
    {
        if (!Environment.Is64BitProcess) throw new InvalidOperationException("A Windows x64 process is required.");
        string path = Path.GetFullPath(file);
        if (!string.Equals(Path.GetFileName(path), "ControlLib.dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected the x64 ControlLib.dll.");
        using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            string hash = OledRead.Hash(stream);
            OledRead.Log("{0} IGCL library {1}, file version {2}, SHA-256 {3}",
                modern ? "Public v1" : "Legacy", path, FileVersionInfo.GetVersionInfo(path).FileVersion, hash);
            if (!hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("DLL does not match the reviewed SHA-256.");
            IntPtr module = LoadLibraryExW(path, IntPtr.Zero, SearchSystem32);
            if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "LoadLibraryExW failed for reviewed ControlLib.dll.");
            try { return EnumerateModule(module, modern, queryVersions, expected, acquire, pageOrder, readback, requireFirst); }
            finally
            {
                if (!FreeLibrary(module)) OledRead.Log("FreeLibrary failed with Win32 error {0}", Marshal.GetLastWin32Error());
            }
        }
    }

    private static PanelVersions EnumerateModule(IntPtr module, bool modern, bool queryVersions,
        PanelVersions expected, Action<IConfigPageTransport> acquire, int[] pageOrder, Book3Readback.Pass readback,
        bool requireFirst)
    {
        string panelId = readback != null ? readback.ExpectedPanel : (modern ? "SDC4187" : "SDC4184");
        DisplayTopology.Target[] panel = readback == null ? FindPanel(modern, panelId) :
            new[] { RequireBook3Target(DisplayTopology.Read(true), panelId) };
        if (modern || queryVersions) RequireUniquePanel(panel, panelId);
        if (queryVersions && !IsUserAnAdmin())
            throw new InvalidOperationException("The IGCL mailbox requires an elevated administrator token.");
        Init init = Export<Init>(module, "ctlInit");
        Close close = Export<Close>(module, "ctlClose");
        Outputs outputs = Export<Outputs>(module, "ctlEnumerateDisplayOutputs");
        Properties properties = Export<Properties>(module, "ctlGetDisplayProperties");
        var args = SizedBuffer(modern ? PublicInitSize : LegacyInitSize);
        BitConverter.GetBytes(0x00010000).CopyTo(args, 8);
        IntPtr session;
        uint result = init(args, out session);
        uint supported = BitConverter.ToUInt32(args, 16);
        OledRead.Log("ctlInit reported supported version 0x{0:X8}", supported);
        Check("ctlInit", result);
        if (session == IntPtr.Zero) throw new InvalidOperationException("IGCL returned a null session.");
        bool completed = false;
        try
        {
            if (modern && supported >> 16 != 1)
                throw new InvalidOperationException("Expected a public IGCL v1 implementation.");
            CountedCall enumerate;
            if (modern)
            {
                var devices = Export<PublicDevices>(module, "ctlEnumerateDevices");
                enumerate = (ref uint count, IntPtr handles) => devices(session, ref count, handles);
            }
            else enumerate = Export<LegacyDevices>(module, "ctlEnumerateDevices").Invoke;
            IntPtr[] adapters = ReadHandles("ctlEnumerateDevices", enumerate);
            if ((modern || queryVersions) && adapters.Length != 1)
                throw new InvalidOperationException("This target binding requires exactly one IGCL adapter.");
            var matchedOutputs = new List<IntPtr>();
            bool panelSelfRefresh = false;
            for (int i = 0; i < adapters.Length; i++)
            {
                IntPtr adapter = adapters[i];
                IntPtr[] displays = ReadHandles("ctlEnumerateDisplayOutputs",
                    (ref uint count, IntPtr handles) => outputs(adapter, ref count, handles));
                Console.WriteLine("adapter {0}, outputs {1}", i, displays.Length);
                for (int j = 0; j < displays.Length; j++)
                {
                    byte[] data = SizedBuffer(DisplayPropertiesSize);
                    if (modern) BitConverter.GetBytes(64).CopyTo(data, 72); // Nested ctl_display_timing_t.
                    uint status = properties(displays[j], data);
                    uint encoderId = BitConverter.ToUInt32(data, 8);
                    if (modern && status == 0) OledRead.Log("Output type={0} flags=0x{1:X8} features=0x{2:X8}",
                        BitConverter.ToUInt32(data, 24), BitConverter.ToUInt32(data, 48), BitConverter.ToUInt32(data, 52));
                    OledRead.Log("ctlGetDisplayProperties adapter {0} output {1} -> 0x{2:X8}, encoder 0x{3:X8}",
                        i, j, status, encoderId);
                    if ((modern || readback != null) && status != 0)
                        throw new InvalidOperationException("Could not check every IGCL encoder for ambiguity.");
                    bool activePort = !modern || (BitConverter.ToUInt32(data, 24) == 1 &&
                        (BitConverter.ToUInt32(data, 48) & 3) == 3);
                    if ((modern || queryVersions) && status == 0 && activePort && encoderId == panel[0].Id)
                    {
                        if (requireFirst && (i != 0 || j != 0))
                            throw new InvalidOperationException("Internal display is not Intel adapter 0 output 0.");
                        matchedOutputs.Add(displays[j]);
                        if (modern) panelSelfRefresh = (BitConverter.ToUInt32(data, 52) & 4) != 0;
                    }
                }
            }
            if (!modern && !queryVersions) return null;
            IntPtr selected = RequireUniqueOutput(matchedOutputs);
            OledRead.Log("Bound unique IGCL output to active {0} target 0x{1:X8}", panelId, panel[0].Id);
            if (modern) OledRead.Log("IGCL reports panel self refresh {0}", panelSelfRefresh ? "enabled" : "disabled");
            if (!queryVersions) return null;
            if (modern && panelSelfRefresh)
                throw new InvalidOperationException("IGCL requires panel self refresh off for AUX. Capture halted.");
            var aux = new VersionAux(selected, Export<AuxAccess>(module, "ctlAUXAccess"), pageOrder);
            var protocol = new VersionProtocol(aux, modern || readback != null);
            if (readback != null)
                readback.ObserveDisplay(RequireSameBook3Target(panel[0], panelId));
            if (modern || readback != null)
            {
                if (modern) RequireSamePanel(panel[0], modern, panelId);
                else RequireSameBook3Target(panel[0], panelId);
                if (aux.ReadByte(0x4093) != 0) throw new IOException("Panel AUX mailbox is not idle.");
            }
            PanelVersions before = ReadVersions(protocol);
            if (expected != null) expected.RequireMatch(before);
            if (readback != null) readback.ObserveVersions(before);
            if (acquire != null)
            {
                acquire(aux);
                aux.RequireComplete();
                OledRead.Log("Starting post-read identity and version checks");
                if (readback == null) RequireSamePanel(panel[0], modern, panelId);
                else readback.ObserveDisplay(RequireSameBook3Target(panel[0], panelId));
                OledRead.Log("Post-read active {0} target 0x{1:X8} verified", panelId, panel[0].Id);
                PanelVersions after = ReadVersions(protocol);
                if (readback != null) readback.ObserveVersions(after);
                before.RequireMatch(after);
            }
            completed = true;
            return before;
        }
        finally
        {
            uint closed = close(session);
            OledRead.Log("ctlClose -> 0x{0:X8}", closed);
            if (readback != null && completed && closed != 0)
                throw new IOException("The legacy IGCL session did not close successfully.");
        }
    }

    internal static DisplayTopology.Target RequireBook3Target(IEnumerable<DisplayTopology.Target> topology, string panelId)
    {
        var internalTargets = topology.Where(t => t.Active && t.Available &&
            (t.Technology == 11 || t.Technology == 0x80000000)).ToArray();
        if (internalTargets.Length == 0)
            throw new InvalidOperationException("No active, available internal display is enumerated.");
        if (internalTargets.Length != 1)
            throw new InvalidOperationException("Active internal display selection is ambiguous.");
        DisplayTopology.Target panel = internalTargets[0];
        if (!panel.AdapterPath.StartsWith(@"\\?\PCI#VEN_8086&", StringComparison.OrdinalIgnoreCase) ||
            !panel.MonitorPath.StartsWith(@"\\?\DISPLAY#" + panelId + "#", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected Intel internal " + panelId + ". Observed " + panel.MonitorPath +
                " on " + panel.AdapterPath + ".");
        return panel;
    }

    private static DisplayTopology.Target RequireSameBook3Target(DisplayTopology.Target before, string panelId)
    {
        DisplayTopology.Target after = RequireBook3Target(DisplayTopology.Read(true), panelId);
        RequireSameTarget(before, after);
        return after;
    }

    internal static IntPtr RequireUniqueOutput(IList<IntPtr> matchedOutputs)
    {
        if (matchedOutputs.Count != 1) throw new InvalidOperationException("IGCL output ID is missing or ambiguous.");
        return matchedOutputs[0];
    }

    private static DisplayTopology.Target[] FindPanel(bool modern, string panelId)
    {
        var topology = DisplayTopology.Read(modern);
        if (modern) return new[] { RequireDonorTarget(topology, panelId) };
        return topology.Where(t => t.Active && t.Available &&
            (t.Technology == 11 || t.Technology == 0x80000000) &&
            t.MonitorPath.StartsWith(@"\\?\DISPLAY#" + panelId + "#", StringComparison.OrdinalIgnoreCase) &&
            t.AdapterPath.StartsWith(@"\\?\PCI#VEN_8086&", StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    internal static DisplayTopology.Target RequireDonorTarget(IList<DisplayTopology.Target> topology, string panelId)
    {
        // Windows may label eDP as INTERNAL. Independently require an active
        // attached DP encoder with this exact target ID in EnumerateModule.
        if (topology.Count != 1) throw new InvalidOperationException("Use only the internal screen.");
        return RequireBook3Target(topology, panelId);
    }

    private static void RequireUniquePanel(DisplayTopology.Target[] panel, string panelId)
    {
        if (panel.Length != 1)
            throw new InvalidOperationException("Expected exactly one active and available Intel eDP target " + panelId + ".");
    }

    private static void RequireSamePanel(DisplayTopology.Target before, bool modern, string panelId)
    {
        DisplayTopology.Target[] panel = FindPanel(modern, panelId);
        RequireUniquePanel(panel, panelId);
        RequireSameTarget(before, panel[0]);
    }

    internal static void RequireSameTarget(DisplayTopology.Target before, DisplayTopology.Target after)
    {
        if (after.Id != before.Id || after.Technology != before.Technology ||
            !string.Equals(after.MonitorPath, before.MonitorPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(after.AdapterPath, before.AdapterPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The active panel binding changed.");
    }

    private static PanelVersions ReadVersions(VersionProtocol protocol)
    {
        byte[] identity = protocol.ReadIdentity();
        var versions = new PanelVersions(protocol.McuVersion(), protocol.ConfigVersion(), identity);
        if (versions.Mcu != ((identity[4] << 8) | identity[5]))
            throw new InvalidDataException("MCU version changed during the identity query.");
        OledRead.Log("{0}", versions);
        return versions;
    }

    private static byte[] SizedBuffer(int size)
    {
        var buffer = new byte[size];
        BitConverter.GetBytes(size).CopyTo(buffer, 0);
        return buffer;
    }

    // Fixed version mailbox and ordered configuration read allowlist.
    private sealed class VersionAux : IConfigPageTransport
    {
        private readonly IntPtr display;
        private readonly AuxAccess access;
        private readonly int[] pageOrder;
        private int transactionCount;
        private int pageIndex;
        private int pageOffset = PageZeroExperiment.PageLength;

        internal VersionAux(IntPtr display, AuxAccess access, int[] pageOrder)
        {
            this.display = display;
            this.access = access;
            this.pageOrder = pageOrder ?? new int[0];
        }

        public void Request(uint address, byte[] bytes)
        {
            if (pageOffset != PageZeroExperiment.PageLength || !IsVersionRequest(address, bytes))
                throw new InvalidOperationException("AUX request outside the version mailbox.");
            Transfer(address, bytes, true);
        }

        internal void RequireComplete()
        {
            if (pageIndex != pageOrder.Length || pageOffset != PageZeroExperiment.PageLength)
                throw new InvalidOperationException("The allowlisted page sequence did not complete.");
        }

        public byte ReadByte(uint address)
        {
            if (address != 0x4093 && address != 0x4097)
                throw new InvalidOperationException("AUX read outside the version mailbox.");
            return Transfer(address, new byte[1], false)[0];
        }

        public void SubmitConfigPage(int pageAddress)
        {
            if (pageIndex >= pageOrder.Length || pageAddress != pageOrder[pageIndex] ||
                pageAddress < 0 || (pageAddress >= Config.DumpLength &&
                    (pageAddress < McuExtraction.Base || pageAddress >= McuExtraction.Base + McuExtraction.Length)) ||
                (pageAddress & 0xFF) != 0 ||
                pageOffset != PageZeroExperiment.PageLength)
                throw new InvalidOperationException("Page address or command order falls outside the approved capture sequence.");
            pageIndex++;
            pageOffset = 0;
            Transfer(0x408C, new byte[] { 0x00, 0x00, 0xFF, 0x00, (byte)(pageAddress >> 8), 0x00, 0x81 }, true);
        }

        public byte[] ReadNextPageChunk()
        {
            if (pageOffset >= PageZeroExperiment.PageLength)
                throw new InvalidOperationException("AUX data-window read outside the approved page sequence.");
            uint address = 0x4097 + (uint)pageOffset;
            pageOffset += PageZeroExperiment.ChunkLength;
            return Transfer(address, new byte[PageZeroExperiment.ChunkLength], false);
        }

        public void Delay(int milliseconds)
        {
            var timer = Stopwatch.StartNew();
            Thread.Sleep(milliseconds);
            OledRead.Log("delay requested={0}ms elapsed={1:F3}ms", milliseconds, timer.Elapsed.TotalMilliseconds);
        }

        private byte[] Transfer(uint address, byte[] bytes, bool write)
        {
            byte[] data = SizedBuffer(AuxArgsSize);
            BitConverter.GetBytes(write ? 2 : 1).CopyTo(data, 8);
            BitConverter.GetBytes(1).CopyTo(data, 12);
            BitConverter.GetBytes(address).CopyTo(data, 16);
            BitConverter.GetBytes(bytes.Length).CopyTo(data, 0x24);
            if (write) bytes.CopyTo(data, 0x28);
            int number = ++transactionCount;
            string operation = write ? "WRITE" : "READ";
            OledRead.Log("AUX {0} {1} addr=0x{2:X5} len={3} data={4}", number, operation, address,
                bytes.Length, write ? BitConverter.ToString(bytes) : "(request)");
            var timer = Stopwatch.StartNew();
            uint status = access(display, data);
            double elapsed = timer.Elapsed.TotalMilliseconds;
            uint length = BitConverter.ToUInt32(data, 0x24);
            string response = !write && status == 0 && length == bytes.Length ? BitConverter.ToString(data, 0x28, bytes.Length) : "-";
            OledRead.Log("AUX {0} -> 0x{1:X8} elapsed={2:F3}ms len={3} response={4}",
                number, status, elapsed, length, response);
            if (status != 0 || length != bytes.Length)
                throw new IOException("AUX request failed or returned an unexpected length. Transaction was not replayed.");
            if (!write) Array.Copy(data, 0x28, bytes, 0, bytes.Length);
            return bytes;
        }
    }

    internal static bool IsVersionRequest(uint address, byte[] bytes)
    {
        if (address == 0x408C && bytes.Length == 7)
        {
            if (bytes[1] != 0 || bytes[3] != 0 || bytes[6] != 0x81) return false;
            int register = (bytes[4] << 8) | bytes[5];
            if (bytes[0] == 0x10) return bytes[2] == 2 && register == 0;
            return bytes[0] == 0x0E && bytes[2] == 0 &&
                (register == 0x0135 || register == 0x02E1 || register == 0x02E2);
        }
        if (address != 0x4097 || bytes.Length != 3) return false;
        int stagedRegister = (bytes[0] << 8) | bytes[1];
        byte value = bytes[2];
        return (stagedRegister == 0x0133 && value == 1) ||
            (stagedRegister == 0x0134 && (value == 0xF6 || value == 0xF7 || value == 0xF8 || value == 0xF9 || value >= 0xFC));
    }

    private static T Export<T>(IntPtr module, string name) where T : class
    {
        IntPtr address = GetProcAddress(module, name);
        if (address == IntPtr.Zero) throw new InvalidOperationException("Missing export " + name);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
    }

    private static IntPtr[] ReadHandles(string name, CountedCall call)
    {
        uint count = 0;
        Check(name + " count", call(ref count, IntPtr.Zero));
        OledRead.Log("{0} count {1}", name, count);
        if (count == 0) return new IntPtr[0];
        if (count > MaxHandles) throw new InvalidOperationException("IGCL handle count exceeded the inventory limit.");
        uint capacity = count;
        IntPtr buffer = Marshal.AllocHGlobal((int)capacity * IntPtr.Size);
        try
        {
            for (int i = 0; i < capacity; i++) Marshal.WriteIntPtr(buffer, i * IntPtr.Size, IntPtr.Zero);
            Check(name + " list", call(ref count, buffer));
            if (count > capacity) throw new InvalidOperationException("IGCL reported a growing handle list.");
            IntPtr[] handles = new IntPtr[count];
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i] = Marshal.ReadIntPtr(buffer, i * IntPtr.Size);
                if (handles[i] == IntPtr.Zero) throw new InvalidOperationException("IGCL returned a null handle.");
            }
            return handles;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void Check(string operation, uint result)
    {
        OledRead.Log("{0} -> 0x{1:X8}", operation, result);
        if (result != 0) throw new InvalidOperationException(operation + " failed.");
    }
}
