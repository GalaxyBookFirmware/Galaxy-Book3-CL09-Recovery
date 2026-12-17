using System;
using System.IO;
using System.Linq;

internal static partial class OfflineTests
{
    private static void TestBook3Readback(string evidence, byte[] mcu)
    {
        string reports = Path.Combine(evidence, "OLED-Recovery", "reports");
        string originalMcu = Path.Combine(reports, "mcu-capture");
        string cl02Path = Path.Combine(reports, "configuration-capture", "capture-1.bin");
        byte[] cl02 = File.ReadAllBytes(cl02Path);
        byte[] cl02Edid = Config.Load(cl02Path).ReadPrimaryEdid();
        var cl02Versions = new PanelVersions(0x0203, 0x010B);

        // Synthetic CL09 fixture derived from CL02. This is not donor firmware.
        byte[] synthetic = (byte[])cl02.Clone();
        synthetic[Config.VersionOffset + 1] = 0x19;
        foreach (int offset in new[] { Config.PrimaryEdidOffset, 0x1C5A })
        {
            synthetic[offset + 10] = 0x87;
            synthetic[offset + 0x7A] = (byte)'9';
            FixEdidBaseChecksum(synthetic, offset);
        }
        synthetic[Config.Ends[0]] = new Config("synthetic CL09 fixture", synthetic, ".bin").Checksum(0);
        byte[] syntheticEdid = new Config("synthetic CL09 fixture", synthetic, ".bin").ReadPrimaryEdid();
        var syntheticVersions = new PanelVersions(0x0203, 0x0119);
        var cl02Target = Book3Target("SDC4184");
        var cl09Target = Book3Target("SDC4187");
        var unknownTarget = Book3Target("SDC4185");
        string fixtures = Path.Combine(Path.GetTempPath(), "OledBook3Readback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtures);
        try
        {
            string syntheticPath = Path.Combine(fixtures, "synthetic-cl09-test-only.bin");
            File.WriteAllBytes(syntheticPath, synthetic);
            Action<Book3Readback.Pass> restored = pass => ReplayBook3(pass, cl09Target, syntheticVersions, synthetic, mcu);
            Action<Book3Readback.Pass> unchanged = pass => ReplayBook3(pass, cl02Target, cl02Versions, cl02, mcu);
            string passDir = ReadbackCase(fixtures, "synthetic-restored", syntheticPath, originalMcu, "SDC4187",
                syntheticVersions, restored, syntheticEdid, "RESULT PASS", true);
            Expect(File.ReadAllBytes(Path.Combine(passDir, "config-pass-3.bin")).SequenceEqual(synthetic) &&
                File.ReadAllBytes(Path.Combine(passDir, "mcu-pass-3.bin")).SequenceEqual(mcu) &&
                File.ReadAllBytes(Path.Combine(passDir, "windows-edid-after-3.bin")).SequenceEqual(syntheticEdid),
                "three matching complete readback sessions with Windows EDID");
            ReadbackCase(fixtures, "existing-cl02", cl02Path, originalMcu, "SDC4184",
                cl02Versions, unchanged, cl02Edid, "RESULT PASS", true, "before-reset");
            ReadbackCase(fixtures, "unchanged-after-restore", syntheticPath, originalMcu, "SDC4187",
                syntheticVersions, unchanged, cl02Edid, "Observed " + cl02Target.MonitorPath);
            string oldActive = ReadbackCase(fixtures, "old-runtime-new-flash", syntheticPath, originalMcu, "SDC4184",
                cl02Versions, pass => ReplayBook3(pass, cl02Target, cl02Versions, synthetic, mcu), cl02Edid,
                "FAIL Windows EDID before against embedded EDID", false, "before-reset");
            Expect(File.ReadAllText(Path.Combine(oldActive, "verification-report.txt")).Contains("PASS configuration sectors"),
                "pre-reset evidence distinguishes exact flash bytes from old Windows EDID");
            ReadbackCase(fixtures, "unchanged-full-flash", syntheticPath, originalMcu, "SDC4184",
                cl02Versions, unchanged, cl02Edid, "FAIL configuration sectors", false, "before-reset");
            ReadbackCase(fixtures, "unexpected-identity", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => ReplayBook3(pass, unknownTarget, syntheticVersions, synthetic, mcu), syntheticEdid,
                "Observed " + unknownTarget.MonitorPath);
            string noVersionRead = ReadbackCase(fixtures, "incorrect-version", syntheticPath, originalMcu, "SDC4187",
                syntheticVersions, pass => ReplayBook3(pass, cl09Target, cl02Versions, synthetic, mcu), syntheticEdid,
                "Panel before read: MCU 0x0203, CFG 0x010B");
            Expect(!File.Exists(Path.Combine(noVersionRead, "config-pass-1.bin")), "version mismatch blocks first flash page");
            ReadbackCase(fixtures, "changed-post-version", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => ReplayBook3(pass, cl09Target, syntheticVersions, synthetic, mcu, 0, cl02Versions), syntheticEdid,
                "Panel after read: MCU 0x0203, CFG 0x010B");

            byte[] otherEdid = (byte[])syntheticEdid.Clone();
            otherEdid[12] ^= 1;
            FixEdidBaseChecksum(otherEdid, 0);
            ReadbackCase(fixtures, "unexpected-windows-edid", syntheticPath, originalMcu, "SDC4187",
                syntheticVersions, restored, otherEdid, "FAIL Windows EDID after against embedded EDID");
            byte[] changedConfig = (byte[])synthetic.Clone();
            otherEdid.CopyTo(changedConfig, Config.PrimaryEdidOffset);
            ReadbackCase(fixtures, "unexpected-embedded-edid", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => ReplayBook3(pass, cl09Target, syntheticVersions, changedConfig, mcu), syntheticEdid,
                "FAIL embedded EDID against approved EDID");
            changedConfig = (byte[])synthetic.Clone();
            changedConfig[Config.Starts[0]] ^= 1;
            ReadbackCase(fixtures, "corrupt-config", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => ReplayBook3(pass, cl09Target, syntheticVersions, changedConfig, mcu), syntheticEdid, "FAIL checksum 1");
            changedConfig = (byte[])synthetic.Clone();
            changedConfig[Config.DumpLength - 1] ^= 1;
            ReadbackCase(fixtures, "tail-mismatch", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => ReplayBook3(pass, cl09Target, syntheticVersions, changedConfig, mcu), syntheticEdid,
                "FAIL configuration tail: 1 differing bytes, first at 0x1FFF");
            byte[] changedMcu = (byte[])mcu.Clone();
            changedMcu[6] ^= 1;
            ReadbackCase(fixtures, "altered-mcu", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => ReplayBook3(pass, cl09Target, syntheticVersions, synthetic, changedMcu), syntheticEdid,
                "FAIL original MCU: 1 differing bytes, first at 0x4006");

            ReadbackCase(fixtures, "ambiguous-windows", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => IgclInventory.RequireBook3Target(new[] { cl09Target, cl02Target }, pass.ExpectedPanel), syntheticEdid,
                "Active internal display selection is ambiguous");
            ReadbackCase(fixtures, "ambiguous-igcl", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => IgclInventory.RequireUniqueOutput(new[] { new IntPtr(1), new IntPtr(2) }), syntheticEdid,
                "IGCL output ID is missing or ambiguous");
            ReadbackCase(fixtures, "not-enumerated", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => IgclInventory.RequireBook3Target(new DisplayTopology.Target[0], pass.ExpectedPanel), syntheticEdid,
                "No active, available internal display is enumerated");
            string noAux = ReadbackCase(fixtures, "aux-unavailable", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass =>
                {
                    pass.ObserveDisplay(IgclInventory.RequireBook3Target(new[] { cl09Target }, pass.ExpectedPanel));
                    throw new IOException("Synthetic failure: panel AUX transport unavailable.");
                }, syntheticEdid, "panel AUX transport unavailable");
            Expect(File.Exists(Path.Combine(noAux, "windows-edid-before-1.bin")), "active EDID survives unavailable AUX");
            string partial = ReadbackCase(fixtures, "short-transport", syntheticPath, originalMcu, "SDC4187", syntheticVersions,
                pass => ReplayBook3(pass, cl09Target, syntheticVersions, synthetic, mcu, 3), syntheticEdid,
                "FAIL config readback incomplete: 512/8192 bytes saved");
            Expect(new FileInfo(Path.Combine(partial, "config-pass-1.bin")).Length == 512 &&
                !File.Exists(Path.Combine(partial, "mcu-pass-1.bin")), "partial transport preserves complete pages and halts");
            Expect(WindowsPanelEdid.MatchesInstance(@"DISPLAY\SDC4187\A&UID1", @"DISPLAY\SDC4187\A&UID1_0") &&
                !WindowsPanelEdid.MatchesInstance(@"DISPLAY\SDC4187\A&UID1", @"DISPLAY\SDC4187\A&UID11_0") &&
                !WindowsPanelEdid.MatchesInstance(@"DISPLAY\SDC4187\A&UID1", @"DISPLAY\SDC4184\A&UID1_0"),
                "Windows EDID instance matching rejects other connectors and product IDs");
        }
        finally
        {
            foreach (string child in Directory.GetDirectories(fixtures))
            {
                ClearFixture(child);
                Directory.Delete(child);
            }
            ClearFixture(fixtures);
            Directory.Delete(fixtures);
        }
        Console.WriteLine("PASS: independent Book3 readback replay using archived CL02/MCU and synthetic CL09 fixtures.");
    }

    private static string ReadbackCase(string fixtures, string name, string image, string originalMcu, string panel, PanelVersions expected,
        Action<Book3Readback.Pass> session, byte[] windowsEdid, string expectedReport, bool pass = false, string phase = "after-reset")
    {
        string output = Path.Combine(fixtures, name);
        int sessions = 0;
        var console = Console.Out;
        using (var captured = new StringWriter())
        {
            Console.SetOut(captured);
            try
            {
                bool matched = Book3Readback.Run(panel, expected, image, originalMcu, phase, output,
                    readback => { sessions++; session(readback); }, target => windowsEdid);
                Expect(matched == pass, name + " pass/fail");
                Expect(captured.ToString().StartsWith(pass ? "PASS Book3 readback" : "FAIL Book3 readback",
                    StringComparison.Ordinal), name + " console result");
            }
            finally { Console.SetOut(console); }
        }
        string report = File.ReadAllText(Path.Combine(output, "verification-report.txt"));
        Expect(report.Contains(expectedReport) && report.Contains(pass ? "RESULT PASS" : "RESULT FAIL"), name + " reason");
        Expect(sessions == (pass ? 3 : 1) && File.Exists(Path.Combine(output, "aux-trace.txt")), name + " sessions and trace");
        return output;
    }

    private static void ReplayBook3(Book3Readback.Pass pass, DisplayTopology.Target target, PanelVersions versions,
        byte[] config, byte[] mcu, int shortPage = 0, PanelVersions after = null)
    {
        var flash = new byte[McuExtraction.Base + McuExtraction.Length];
        config.CopyTo(flash, 0);
        mcu.CopyTo(flash, McuExtraction.Base);
        var bound = IgclInventory.RequireBook3Target(new[] { target }, pass.ExpectedPanel);
        IgclInventory.RequireUniqueOutput(new[] { new IntPtr(1) });
        pass.ObserveDisplay(bound);
        pass.ObserveVersions(versions);
        pass.Read(new ExtractionReplay(flash, 0, PageZeroExperiment.KnownFlashPageOrder(), shortPage: shortPage));
        pass.ObserveDisplay(bound);
        pass.ObserveVersions(after ?? versions);
    }

    private static DisplayTopology.Target Book3Target(string identity)
    {
        return new DisplayTopology.Target {
            Id = 0x00800050, Technology = 0x80000000, Active = true, Available = true,
            MonitorPath = @"\\?\DISPLAY#" + identity + "#A&UID1#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}",
            AdapterPath = @"\\?\PCI#VEN_8086&DEV_A7A0#A"
        };
    }

    private static void FixEdidBaseChecksum(byte[] bytes, int offset)
    {
        bytes[offset + 127] = (byte)(-bytes.Skip(offset).Take(127).Sum(value => (int)value) & 255);
    }
}
