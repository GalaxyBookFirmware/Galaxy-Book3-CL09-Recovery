using System;
using System.ComponentModel;
using System.IO;
using System.Linq;

internal static class Book3Readback
{
    private const int PassCount = 3;

    internal static bool Run(string panel, PanelVersions expected, string configurationPath, string mcuDirectory,
        string phase, string output, Action<Pass> openSession, Func<DisplayTopology.Target, byte[]> readWindowsEdid)
    {
        if ((panel != "SDC4184" && panel != "SDC4187") ||
            (phase != "before-reset" && phase != "after-reset"))
            throw new ArgumentException("Specify SDC4184 or SDC4187 and before-reset or after-reset.");

        output = Path.GetFullPath(output);
        if (Directory.Exists(output)) throw new IOException("The readback output directory already exists.");
        Directory.CreateDirectory(output);
        using (var report = new StreamWriter(Create(Path.Combine(output, "verification-report.txt"))))
        using (var trace = new StreamWriter(Create(Path.Combine(output, "aux-trace.txt"))))
        {
            report.AutoFlush = true;
            trace.AutoFlush = true;
            report.WriteLine("Book3 independent readback, {0}", phase);
            report.WriteLine("Expected active {0}, {1}", panel, expected);
            TextWriter originalError = Console.Error;
            Console.SetError(trace);
            int completed = 0;
            string step = "reference validation";
            try
            {
                byte[] wanted = RestoreSimulation.ReadExact(configurationPath, Config.DumpLength);
                var approved = new Config("approved configuration", wanted, ".bin");
                if (!approved.Valid || approved.Version == 0 || approved.Version == 0xFFFF)
                    throw new InvalidDataException("Approved image fails the configuration signature, checksum or version checks.");
                byte[] approvedEdid = approved.ReadPrimaryEdid();
                string approvedPanel = Config.EdidProduct(approvedEdid);
                if (approvedPanel != "SDC4184" && approvedPanel != "SDC4187")
                    throw new InvalidDataException("Approved image describes an unsupported Book3 panel identity.");
                if (phase == "after-reset" && (panel != approvedPanel || expected.Configuration != approved.Version))
                    throw new InvalidDataException("After-reset identity and CFG must agree with the approved image.");

                byte[] originalMcu = RestoreSimulation.LoadMatching(mcuDirectory, "mcu-capture-", McuExtraction.Length);
                McuExtraction.ValidateContainer(originalMcu, expected.Mcu);
                report.WriteLine("Approved CFG 0x{0:X4}, embedded {1}, full SHA-256 {2}",
                    approved.Version, approvedPanel, OledRead.Hash(wanted));
                report.WriteLine("Approved tail SHA-256 {0}, primary EDID SHA-256 {1}",
                    OledRead.Hash(approved.Tail), OledRead.Hash(approvedEdid));
                report.WriteLine("Original target MCU SHA-256 {0} (three agreeing backup files)", OledRead.Hash(originalMcu));

                Pass first = null;
                for (int number = 1; number <= PassCount; number++)
                {
                    step = "session " + number;
                    report.WriteLine("Session {0}/{1} (fresh legacy IGCL session)", number, PassCount);
                    var pass = new Pass(number, output, panel, expected, readWindowsEdid, report, first);
                    openSession(pass);
                    if (!pass.Verify(approved, wanted, approvedEdid, originalMcu))
                        throw new InvalidDataException("Readback discrepancies recorded above.");
                    completed++;
                    if (first == null) first = pass;
                }
                report.WriteLine("RESULT PASS. Three complete sessions matched the approved configuration and original MCU.");
                Console.WriteLine("PASS Book3 readback ({0}), 3/3 verified sessions. Report {1}", phase, output);
                return true;
            }
            catch (Exception error)
            {
                if (!IsVerificationFailure(error)) throw;
                report.WriteLine("RESULT FAIL. {0}/3 verified sessions. {1}: {2}", completed, step, error.Message);
                OledRead.Log("{0}: {1}", step, error.Message);
                Console.WriteLine("FAIL Book3 readback ({0}), {1}/3 verified sessions. {2} Report {3}",
                    phase, completed, error.Message, output);
                return false;
            }
            finally { Console.SetError(originalError); }
        }
    }

    private static bool IsVerificationFailure(Exception error)
    {
        return error is IOException || error is InvalidDataException || error is InvalidOperationException ||
            error is UnauthorizedAccessException || error is ArgumentException || error is Win32Exception;
    }

    internal sealed class Pass
    {
        internal readonly string ExpectedPanel;
        private readonly PanelVersions expected;
        private readonly int number;
        private readonly string directory;
        private readonly Func<DisplayTopology.Target, byte[]> readWindowsEdid;
        private readonly TextWriter report;
        private readonly Pass first;
        private DisplayTopology.Target initialTarget;
        private PanelVersions before;
        private PanelVersions after;
        private byte[] windowsBefore;
        private byte[] windowsAfter;
        private byte[] configuration;
        private byte[] mcu;
        // Only the immediate post-program inspection can accept a stale runtime.
        // Normal baseline and after-reset verification remain exact.
        private readonly PanelVersions alternateRuntime;

        internal Pass(int number, string directory, string panel, PanelVersions expected,
            Func<DisplayTopology.Target, byte[]> readWindowsEdid, TextWriter report, Pass first,
            PanelVersions alternateRuntime = null)
        {
            this.alternateRuntime = alternateRuntime;
            this.number = number;
            this.directory = directory;
            ExpectedPanel = panel;
            this.expected = expected;
            this.readWindowsEdid = readWindowsEdid;
            this.report = report;
            this.first = first;
        }

        internal void ObserveDisplay(DisplayTopology.Target target)
        {
            bool pre = initialTarget == null;
            string moment = pre ? "before" : "after";
            if (!pre) IgclInventory.RequireSameTarget(initialTarget, target);
            if (first != null) IgclInventory.RequireSameTarget(first.initialTarget, target);
            report.WriteLine("  Windows {0}: target 0x{1:X8}, {2}", moment, target.Id, target.MonitorPath);
            byte[] edid = readWindowsEdid(target);
            using (FileStream file = Create(Path.Combine(directory, "windows-edid-" + moment + "-" + number + ".bin")))
                file.Write(edid, 0, edid.Length);
            Config.ValidateEdid(edid);
            string product = Config.EdidProduct(edid);
            report.WriteLine("  Windows {0} EDID {1}, SHA-256 {2}", moment, product, OledRead.Hash(edid));
            if (product != ExpectedPanel)
                throw new InvalidDataException("Windows EDID product disagrees with the selected display identity.");
            if (pre)
            {
                initialTarget = target;
                windowsBefore = edid;
            }
            else windowsAfter = edid;
        }

        internal void ObserveVersions(PanelVersions observed)
        {
            report.WriteLine("  Panel {0} read: {1}", before == null ? "before" : "after", observed);
            if (alternateRuntime != null && observed.Configuration == alternateRuntime.Configuration)
                alternateRuntime.RequireMatch(observed);
            else expected.RequireMatch(observed);
            if (first != null) first.before.RequireMatch(observed);
            if (before == null) before = observed;
            else
            {
                before.RequireMatch(observed);
                after = observed;
            }
        }

        internal void Read(IConfigPageTransport aux)
        {
            if (before == null || windowsBefore == null)
                throw new InvalidOperationException("Readback requires an active panel and successful pre-read version checks.");
            configuration = ReadRegion(aux, "config", 0, Config.DumpLength);
            mcu = ReadRegion(aux, "mcu", McuExtraction.Base, McuExtraction.Length);
        }

        private byte[] ReadRegion(IConfigPageTransport aux, string name, int start, int size)
        {
            var bytes = new byte[size];
            using (FileStream file = Create(Path.Combine(directory, name + "-pass-" + number + ".bin")))
            {
                try
                {
                    for (int offset = 0; offset < size; offset += PageZeroExperiment.PageLength)
                    {
                        byte[] page = PageZeroExperiment.ReadPage(aux, start + offset);
                        file.Write(page, 0, page.Length);
                        page.CopyTo(bytes, offset);
                    }
                }
                finally
                {
                    if (file.Position != size)
                        report.WriteLine("  FAIL {0} readback incomplete: {1}/{2} bytes saved, next flash page 0x{3:X4}",
                            name, file.Position, size, start + file.Position);
                }
            }
            report.WriteLine("  {0} {1} bytes, SHA-256 {2}", name, size, OledRead.Hash(bytes));
            return bytes;
        }

        internal int ConfirmContents(byte[] wanted, byte[] originalMcu)
        {
            if (before == null || after == null || configuration == null || mcu == null ||
                windowsBefore == null || windowsAfter == null)
                throw new InvalidDataException("Incomplete readback.");
            bool ok = Compare("all configuration bytes", wanted, configuration, 0);
            ok &= Compare("entire archived MCU span", originalMcu, mcu, McuExtraction.Base);
            ok &= Compare("Windows EDID stability", windowsBefore, windowsAfter, 0);
            if (!ok) throw new InvalidDataException("Readback mismatch. Preserve the logs.");
            return after.Configuration;
        }

        internal bool Verify(Config approved, byte[] wanted, byte[] approvedEdid, byte[] originalMcu)
        {
            if (after == null || windowsAfter == null || configuration == null || mcu == null)
                throw new InvalidOperationException("Session needs full captures and post-read identity and version checks.");
            var actual = new Config("readback", configuration, ".bin");
            bool ok = Compare("configuration sectors", wanted, configuration, 0);
            ok &= Compare("configuration tail", approved.Tail, actual.Tail, Config.Length);
            ok &= Compare("original MCU", originalMcu, mcu, McuExtraction.Base);
            report.WriteLine("  MCU version in captured container 0x{0:X4}", McuExtraction.ContainerVersion(mcu));
            ok &= Check("configuration signature", actual.Signature);
            ok &= Check(string.Format("embedded CFG 0x{0:X4} against approved 0x{1:X4}", actual.Version, approved.Version),
                actual.Version == approved.Version);
            ok &= Check(string.Format("active CFG 0x{0:X4} against embedded 0x{1:X4}", after.Configuration, actual.Version),
                after.Configuration == actual.Version);
            for (int i = 0; i < Config.Ends.Length; i++)
            {
                int address = Config.Ends[i];
                byte wantedSum = actual.Checksum(i);
                byte stored = actual.Payload[address];
                ok &= Check(string.Format("checksum {0}, at 0x{1:X4}, stored {2:X2}, computed {3:X2}",
                    i + 1, address, stored, wantedSum), stored == wantedSum);
            }
            ok &= Compare("Windows EDID stability", windowsBefore, windowsAfter, 0);
            byte[] embedded;
            try { embedded = actual.ReadPrimaryEdid(); }
            catch (InvalidDataException error)
            {
                report.WriteLine("  FAIL primary embedded EDID: {0}", error.Message);
                return false;
            }
            report.WriteLine("  Embedded primary EDID {0}, SHA-256 {1}", Config.EdidProduct(embedded), OledRead.Hash(embedded));
            ok &= Compare("embedded EDID against approved EDID", approvedEdid, embedded, 0);
            ok &= Compare("Windows EDID before against embedded EDID", embedded, windowsBefore, 0);
            ok &= Compare("Windows EDID after against embedded EDID", embedded, windowsAfter, 0);
            return ok;
        }

        private bool Compare(string label, byte[] expectedBytes, byte[] observed, int start)
        {
            if (expectedBytes.Length != observed.Length)
            {
                report.WriteLine("  FAIL {0}: expected {1} bytes, observed {2}", label, expectedBytes.Length, observed.Length);
                return false;
            }
            int differences = 0;
            int firstOffset = 0;
            for (int i = 0; i < observed.Length; i++)
            {
                if (expectedBytes[i] == observed[i]) continue;
                if (differences++ == 0) firstOffset = i;
            }
            if (differences == 0) return Check(label, true);
            report.WriteLine("  FAIL {0}: {1} differing bytes, first at 0x{2:X4}, expected {3:X2}, observed {4:X2}",
                label, differences, start + firstOffset, expectedBytes[firstOffset], observed[firstOffset]);
            return false;
        }

        private bool Check(string label, bool ok)
        {
            report.WriteLine("  {0} {1}", ok ? "PASS" : "FAIL", label);
            return ok;
        }
    }

    private static FileStream Create(string path)
    {
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }
}
