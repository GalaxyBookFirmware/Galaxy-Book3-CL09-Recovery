using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

internal static partial class OfflineTests
{
    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Test failed: " + message);
    }

    private static void Reject<T>(Action run, string message) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new InvalidOperationException("Test failed: expected " + typeof(T).Name + " for " + message);
    }

    internal static void Run(string evidence)
    {
        var fields = new Dictionary<string, object> { { "BlockContent", new byte[128] } };
        Expect(WindowsPanelEdid.ParseBlock(fields, 0).Length == 128, "EDID without ReturnValue");
        fields["ReturnValue"] = 0U;
        Expect(WindowsPanelEdid.ParseBlock(fields, 1).Length == 128, "EDID with success status");
        fields["ReturnValue"] = 1U;
        Reject<IOException>(() => WindowsPanelEdid.ParseBlock(fields, 0), "EDID failure status");
        fields.Clear();
        Reject<IOException>(() => WindowsPanelEdid.ParseBlock(fields, 0), "absent EDID data");
        fields["BlockContent"] = new byte[127];
        Reject<IOException>(() => WindowsPanelEdid.ParseBlock(fields, 0), "short EDID data");
        Console.WriteLine("PASS: EDID provider response tests.");
        var donorPath = new DisplayTopology.Target { Active=true, Available=true, Id=0x00800050,
            Technology=0x80000000, MonitorPath=@"\\?\DISPLAY#SDC4187#4&63beb47&0&UID8388688",
            AdapterPath=@"\\?\PCI#VEN_8086&DEV_7D55&SUBSYS_C892144D&REV_08" };
        var paths = new[] { donorPath };
        Expect(IgclInventory.RequireDonorTarget(paths,"SDC4187")==donorPath, "Book4 INTERNAL");
        Reject<InvalidOperationException>(()=>IgclInventory.RequireDonorTarget(paths,"SDC4184"),"wrong monitor");
        Reject<InvalidOperationException>(()=>IgclInventory.RequireDonorTarget(new[]{donorPath,donorPath},"SDC4187"),"ambiguous topology");
        donorPath.Technology=10;
        Reject<InvalidOperationException>(()=>IgclInventory.RequireDonorTarget(paths,"SDC4187"),"external DP");
        donorPath.Technology=11;
        Expect(IgclInventory.RequireDonorTarget(paths,"SDC4187")==donorPath, "Book4 eDP");
        Console.WriteLine("PASS: Book4 INTERNAL and eDP, external and ambiguous rejection.");
        const string cl02Member = "A60CL02_ANA38407_EEP_230719_EEPVER_010Bh.vec";
        string cl02 = Path.Combine(evidence, "OLED_Archive_Search", "ORCA-11765P01.zip") + "::ToolsTgl/" + cl02Member;
        string cl03 = Path.Combine(evidence, "OLED_Archive_Search", "ORCA-11761P01.zip") + "::ToolsTgl/A60CL03_ANA38407_EEP_";
        Config reference = Config.Load(cl02);
        Expect(reference.Valid && reference.Version == 0x010B, "CL02 reference");
        byte[] encoded = Config.Encode(reference.Payload);
        Expect(encoded.Length == 30302, "canonical encoded size");
        Expect(encoded.SequenceEqual(File.ReadAllBytes(Path.Combine(evidence, "OLED_FW", "ToolsTgl", cl02Member))),
            "exact line endings and round trip against loose CL02 vector");
        Expect(new Config("round trip", encoded, ".vec").Payload.SequenceEqual(reference.Payload), "decoded round trip");
        TestStockRoundTrip(cl02, reference);
        string[] versions = { "230302_EEPVER_0108h", "230310_EEPVER_0109h", "230323_EEPVER_010Ah",
            "230327_EEPVER_010Bh", "230719_EEPVER_010Ch" };
        for (int i = 0; i < versions.Length; i++)
        {
            Config candidate = Config.Load(cl03 + versions[i] + ".vec");
            Expect(candidate.Valid && candidate.Version == 0x0108 + i, versions[i]);
            TestStockRoundTrip(cl03 + versions[i] + ".vec", candidate);
        }
        Reject<InvalidDataException>(() => Config.Load(cl03 + "221220_EEPVER_0107h.vec"), "overwritten historical vector");
        Reject<InvalidDataException>(() => new Config("extra", encoded.Concat(new byte[] { 13, 10, 10 }).ToArray(), ".vec"), "extra line");
        Reject<InvalidDataException>(() => new Config("short", encoded.Take(30300).ToArray(), ".vec"), "truncation");
        var sectorPair = new byte[Config.DumpLength];
        reference.Payload.CopyTo(sectorPair, 0);
        sectorPair[sectorPair.Length - 1] = 0xFF;
        Config dump = new Config("synthetic dump", sectorPair, ".bin");
        Expect(dump.Valid && dump.Tail.Length == 616 && dump.Tail[615] == 0xFF, "split two-sector BIN");
        byte[] extended = DirectRestoreReview.EncodeStockImage(sectorPair);
        var extendedRoundTrip = new Config("extended sector round trip", extended, ".vec");
        Expect(extended.Length == 32766 && extendedRoundTrip.Valid &&
            extendedRoundTrip.ToProgrammedSectors().SequenceEqual(sectorPair), "explicit non-FF tail preserved");
        Expect(!new Config("canonical vector", encoded, ".vec").ToProgrammedSectors().SequenceEqual(sectorPair),
            "stock FF padding would replace non-FF bytes outside the standard vector");
        Reject<InvalidDataException>(() => new Config("extra sector data", extended.Concat(new byte[] { 13, 10, 70, 70 }).ToArray(), ".vec"),
            "extended vector cannot silently expand past two sectors");
        Console.WriteLine("PASS: explicit 8192-byte vector preserves non-FF tail; 7576-byte vector pads with FF.");
        foreach (int start in Config.Starts)
        {
            var changed = (byte[])reference.Payload.Clone();
            changed[start] ^= 1;
            Expect(!new Config("synthetic edit", changed, ".bin").Valid, "checksum detected mutation at " + start);
        }
        TestReplay(null);
        TestPageZero(reference.Payload.Take(PageZeroExperiment.PageLength).ToArray());
        TestConfigExtraction(evidence, reference.Payload);
        Expect(!IgclInventory.IsVersionRequest(0x408C, new byte[] { 0, 0, 0xFF, 0, 0, 0, 0x81 }), "flash read excluded");
        Expect(!IgclInventory.IsVersionRequest(0x4097, new byte[] { 1, 0x34, 0xF5 }), "rework check excluded");
        Expect(!IgclInventory.IsVersionRequest(0x4097, new byte[] { 1, 0x34, 0xFB }), "rework entry excluded");
        Expect(!IgclInventory.IsVersionRequest(0x4097, new byte[] { 1, 0x33, 2 }), "rework trigger excluded");
        byte[] installedMcu = File.ReadAllBytes(Path.Combine(evidence, "OLED-Recovery", "reports",
            "mcu-capture", "mcu-capture-1.bin"));
        TestDonorCapture(evidence, sectorPair, installedMcu);
        TestRestoreSimulation(sectorPair, installedMcu);
        TestBook3Readback(evidence, installedMcu);
        Console.WriteLine("PASS: reference vectors, malformed input, checksums, version and page replay, staged extraction and abort gates.");
    }

    private static void TestStockRoundTrip(string archiveSource, Config template)
    {
        string[] source = archiveSource.Split(new[] { "::" }, StringSplitOptions.None);
        byte[] original;
        using (var archive = ZipFile.OpenRead(source[0]))
        using (Stream input = archive.GetEntry(source[1]).Open())
        using (var copy = new MemoryStream())
        {
            input.CopyTo(copy);
            original = copy.ToArray();
        }
        byte[] expected = template.Payload.Concat(Enumerable.Repeat((byte)0xFF, Config.DumpLength - Config.Length)).ToArray();
        byte[] encoded = DirectRestoreReview.EncodeStockImage(expected);
        var decoded = new Config("re-encoded stock vector", encoded, ".vec");
        Expect(original.SequenceEqual(encoded), "reproduces original encoded bytes for " + source[1]);
        Expect(decoded.Valid && decoded.Version == template.Version && decoded.Payload.SequenceEqual(template.Payload) &&
            decoded.ToProgrammedSectors().SequenceEqual(expected), "stock vector and complete sector round trip " + source[1]);
        Console.WriteLine("PASS: {0}, {1} encoded bytes, {2} decoded payload bytes, SHA-256 {3}",
            Path.GetFileName(source[1]), encoded.Length, decoded.Payload.Length, OledRead.Hash(encoded));
    }

    private static void TestDirectRestoreReview(string evidence, string donor, byte[] donorConfig)
    {
        string reports = Path.Combine(evidence, "OLED-Recovery", "reports");
        string target = Path.Combine(reports, "configuration-capture");
        string targetMcu = Path.Combine(reports, "mcu-capture");
        string output = donor + "-review";
        try
        {
            DirectRestoreReview.Prepare(donor, target, targetMcu, output);
            string candidatePath = Path.Combine(output, "cl09-review-8192.bin");
            byte[] candidate = File.ReadAllBytes(candidatePath);
            Expect(candidate.Take(Config.Length).SequenceEqual(donorConfig.Take(Config.Length)) &&
                candidate.Skip(Config.Length).All(b => b == 0xFF), "review image keeps donor payload and the target tail");
            var stock = Config.Load(Path.Combine(output, "cl09-anapass-review.vec"));
            Expect(stock.Tail.Length == 0 && stock.ToProgrammedSectors().SequenceEqual(candidate),
                "stock review vector and custom simulation receive identical sectors");
            string report = File.ReadAllText(Path.Combine(output, "review.txt"));
            Expect(report.Contains("matches target") && report.Contains("differs from donor") &&
                report.Contains("Canonical 7576 decoded bytes"), "report compares MCU and flags a tail discrepancy");
            var plan = RestoreSimulation.Load(target, targetMcu, candidatePath);
            plan.Run(plan.Approval, TextWriter.Null);
            Reject<IOException>(() => DirectRestoreReview.Prepare(donor, target, targetMcu, output), "existing review directory");
        }
        finally
        {
            if (Directory.Exists(output))
            {
                ClearFixture(output);
                Directory.Delete(output);
            }
        }
        Console.WriteLine("PASS: both CL09 review representations agree and the simulation verifies the prepared image.");
    }

    private static void TestDonorCapture(string evidence, byte[] config, byte[] mcu)
    {
        string output = Path.Combine(Path.GetTempPath(), "OledDonorTest-" + Guid.NewGuid().ToString("N"));
        var flash = new byte[McuExtraction.Base + McuExtraction.Length];
        byte[] donorConfig = (byte[])config.Clone();
        donorConfig[Config.PrimaryEdidOffset + 10] += 3;
        donorConfig[Config.PrimaryEdidOffset + 127] -= 3;
        donorConfig.CopyTo(flash, 0);
        mcu.CopyTo(flash, McuExtraction.Base);
        var versions = new PanelVersions(0x0203, 0x010B, new byte[] { 1, 2, 3, 4, 2, 3, 0xEF, 7 });
        int sessions = 0;
        try
        {
            DonorCapture.Run(output, versions, (expected, capture, order) =>
            {
                sessions++;
                var replay = new ExtractionReplay(flash, 0, order);
                Expect(order.Length == 144 && order[31] == 0x1F00 && order[32] == 0x4000 &&
                    order[143] == 0xAF00, "donor schedule stays within both documented ranges");
                expected.RequireMatch(versions);
                capture(replay);
                Expect(replay.Pages == 144, "each independent capture drains all pages");
                return versions;
            });
            Expect(sessions == 3 && File.Exists(Path.Combine(output, "capture-verified.txt")) &&
                File.ReadAllBytes(Path.Combine(output, "config-pass-3.bin")).SequenceEqual(donorConfig) &&
                File.ReadAllBytes(Path.Combine(output, "mcu-pass-3.bin")).SequenceEqual(mcu), "verified donor receipt");
            TestDirectRestoreReview(evidence, output, donorConfig);
            ClearFixture(output);
            Directory.Delete(output);

            sessions = 0;
            Reject<InvalidDataException>(() => DonorCapture.Run(output, versions, (expected, capture, order) =>
            {
                sessions++;
                capture(new ExtractionReplay(flash, sessions == 2 ? 1 : 0, order));
                return versions;
            }), "mismatch between donor sessions");
            Expect(sessions == 2 && !File.Exists(Path.Combine(output, "captured-configuration.vec")) &&
                !File.Exists(Path.Combine(output, "capture-verified.txt")), "failed pass preserves incomplete raw evidence only");
            ClearFixture(output);
            Directory.Delete(output);

            Reject<InvalidDataException>(() => DonorCapture.Run(output, versions, (expected, capture, order) =>
            {
                capture(new ExtractionReplay(flash, 0, order));
                expected.RequireMatch(new PanelVersions(0x0203, 0x010C));
                return versions;
            }), "post-extraction version changed");
            Expect(!File.Exists(Path.Combine(output, "capture-verified.txt")), "version change blocks verification");
            ClearFixture(output);
            Directory.Delete(output);

            config.CopyTo(flash, 0);
            Reject<InvalidDataException>(() => DonorCapture.Run(output, versions, (expected, capture, order) =>
            {
                capture(new ExtractionReplay(flash, 0, order));
                return versions;
            }), "embedded EDID differs from active donor identity");
            Expect(File.Exists(Path.Combine(output, "mcu-pass-3.bin")) &&
                !File.Exists(Path.Combine(output, "captured-configuration.vec")), "all raw reads saved for an EDID mismatch");
        }
        finally
        {
            if (Directory.Exists(output))
            {
                ClearFixture(output);
                Directory.Delete(output);
            }
        }
        Console.WriteLine("PASS: donor capture bounds, three sessions, byte disagreement and post-read gate.");
    }

    private static void TestRestoreSimulation(byte[] config, byte[] mcu)
    {
        byte[] candidate = (byte[])config.Clone();
        candidate[Config.Starts[0]]++;
        candidate[Config.Ends[0]]--;
        var plan = new RestoreSimulation(config, mcu, candidate);
        Reject<InvalidOperationException>(() => plan.Run("", TextWriter.Null), "missing operator token");
        byte[] other = (byte[])candidate.Clone();
        other[0x100] ^= 1; // Outside the additive checksum ranges, but approval binds every byte.
        var otherPlan = new RestoreSimulation(config, mcu, other);
        Reject<InvalidOperationException>(() => otherPlan.Run(plan.Approval, TextWriter.Null), "stale approval");
        using (var trace = new StringWriter())
        {
            plan.Run(plan.Approval, trace);
            Expect(trace.ToString().Contains("PASS. Full configuration matched"), "complete simulated verification");
        }
        foreach (RestoreSimulation.Failure fault in Enum.GetValues(typeof(RestoreSimulation.Failure)))
        {
            if (fault == RestoreSimulation.Failure.None) continue;
            using (var trace = new StringWriter())
            {
                if (fault == RestoreSimulation.Failure.Verification || fault == RestoreSimulation.Failure.PostResetVerification)
                    Reject<InvalidDataException>(() => plan.Run(plan.Approval, trace, fault), "whole sector mismatch");
                else Reject<IOException>(() => plan.Run(plan.Approval, trace, fault), "fault at " + fault);
                string log = trace.ToString();
                Expect(!log.Contains("PASS."), "failed transaction does not report success");
                if (fault == RestoreSimulation.Failure.Erase || fault == RestoreSimulation.Failure.Program ||
                    fault == RestoreSimulation.Failure.Readback || fault == RestoreSimulation.Failure.Verification)
                    Expect(log.Contains("Restored simulated") && !log.Contains("Simulated reset"),
                        "transaction failure attempts protection cleanup and stops before reset");
            }
        }
        candidate[candidate.Length - 1] ^= 1;
        Reject<InvalidDataException>(() => new RestoreSimulation(config, mcu, candidate), "changed config tail");
        candidate[candidate.Length - 1] ^= 1;
        candidate[Config.Starts[0]]++;
        Reject<InvalidDataException>(() => new RestoreSimulation(config, mcu, candidate), "invalid vector checksum");
        candidate[Config.Starts[0]]--;
        candidate[Config.PrimaryEdidOffset + 127] ^= 1;
        Reject<InvalidDataException>(() => new RestoreSimulation(config, mcu, candidate), "invalid EDID checksum");
        Reject<InvalidDataException>(() => new RestoreSimulation(config, new byte[0], config), "missing MCU backup");
        var flash = new RestoreSimulation.ConfigurationFlash(config, mcu);
        Reject<InvalidOperationException>(() => flash.SetProtection(false), "rework required");
        flash.EnterRework();
        Reject<InvalidOperationException>(() => flash.Erase(0), "protection enabled");
        flash.SetProtection(false);
        Reject<InvalidOperationException>(() => flash.Erase(McuExtraction.Base), "MCU erase");
        Reject<InvalidOperationException>(() => flash.Program(McuExtraction.Base, new byte[256]), "MCU program");
        Reject<InvalidOperationException>(() => flash.Erase(0x2000), "erase adjacent sector");
        Reject<InvalidOperationException>(() => flash.Program(0x1F01, new byte[256]), "cross-end and unaligned page");
        Reject<InvalidOperationException>(() => flash.Program(0, Enumerable.Repeat((byte)0xFF, 256).ToArray()), "0-to-1 transition");
        Expect(flash.Readback().SequenceEqual(config) && flash.McuMatches(mcu), "failed transactions preserved input bytes");
        Reject<InvalidOperationException>(() => flash.Reset(), "restore protection before reset");
        flash.SetProtection(true);
        flash.Reset();
        Expect(flash.BootVersion == 0x010B, "modeled reset loads the retained version");
        Reject<InvalidOperationException>(() => flash.SetProtection(false), "reset left simulated rework mode");
        Console.WriteLine("PASS: simulated restoration, approval, whole-sector verification, MCU bounds and injected failures.");
    }

    private static void TestConfigExtraction(string evidence, byte[] payload)
    {
        var flash = new byte[Config.DumpLength];
        payload.CopyTo(flash, 0);
        string fixtures = Path.Combine(Path.GetTempPath(), "OledReadTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtures);
        try
        {
            var complete = new ExtractionReplay(flash, 0);
            new ConfigExtraction(fixtures, evidence).Run(complete);
            Expect(complete.Pages == 97, "one probe plus three separate full captures");
            Expect(File.ReadAllBytes(Path.Combine(fixtures, "capture-3.bin")).SequenceEqual(flash), "captured image");
            Expect(File.ReadAllBytes(Path.Combine(fixtures, "configuration.vec")).SequenceEqual(Config.Encode(payload)), "compatible vector");
            ClearFixture(fixtures);

            var badProbe = new ExtractionReplay(flash, 1);
            Reject<InvalidDataException>(() => new ConfigExtraction(fixtures, evidence).Run(badProbe), "CL02 probe mismatch");
            Expect(badProbe.Pages == 1 && !File.Exists(Path.Combine(fixtures, "capture-1.bin")), "probe gate");
            ClearFixture(fixtures);

            var disagreement = new ExtractionReplay(flash, 34);
            Reject<InvalidDataException>(() => new ConfigExtraction(fixtures, evidence).Run(disagreement), "second pass differs");
            Expect(disagreement.Pages == 34 && !File.Exists(Path.Combine(fixtures, "capture-3.bin")), "mismatch stops further reads");
        }
        finally
        {
            ClearFixture(fixtures);
            Directory.Delete(fixtures);
        }
    }

    private static void ClearFixture(string fixtures)
    {
        foreach (string file in Directory.EnumerateFiles(fixtures)) File.Delete(file);
    }

    private sealed class ExtractionReplay : IConfigPageTransport
    {
        private readonly byte[] flash;
        private readonly int changedPage;
        private readonly int[] expectedPages;
        private readonly int baseAddress;
        private readonly int shortPage;
        private int address;
        private int offset = ConfigExtraction.Size;
        internal int Pages { get; private set; }

        internal ExtractionReplay(byte[] flash, int changedPage, int[] expectedPages = null, int baseAddress = 0, int shortPage = 0)
        {
            this.flash = flash;
            this.changedPage = changedPage;
            this.expectedPages = expectedPages;
            this.baseAddress = baseAddress;
            this.shortPage = shortPage;
        }

        public void SubmitConfigPage(int pageAddress)
        {
            int expected = expectedPages == null ? (Pages == 0 ? 0x1300 : ((Pages - 1) % 32) * 256) : expectedPages[Pages];
            Expect(pageAddress == expected && offset == 256, "exact sequence and full window drain");
            address = pageAddress;
            offset = 0;
            Pages++;
        }

        public byte[] ReadNextPageChunk()
        {
            byte[] chunk = flash.Skip(address - baseAddress + offset).Take(Pages == shortPage ? 8 : 16).ToArray();
            if (Pages == changedPage && offset == 0) chunk[0] ^= 1;
            offset += 16;
            return chunk;
        }

        public void Request(uint address, byte[] bytes) { throw new InvalidOperationException("Unexpected version request"); }
        public byte ReadByte(uint address) { Expect(address == 0x4093, "unexpected mailbox read"); return 0; }
        public void Delay(int milliseconds) { Expect(milliseconds == 0 || milliseconds == 5, "unexpected capture delay"); }
    }

    internal static void TestMcuCapture(string headerFile)
    {
        var image = new byte[McuExtraction.Length];
        byte[] header = File.ReadAllBytes(headerFile);
        Expect(header.Length == 256, "verified header page length");
        header.CopyTo(image, 0);
        image[0x6004] = 2;
        image[0x6005] = 3;
        int sum = -4;
        for (int i = 6; i < 0x6077; i++) sum -= image[i];
        image[0x607A] = (byte)(sum & 255);
        int[] pageOrder = McuExtraction.PageOrder();
        Expect(pageOrder.Length == 336 && pageOrder.All(a => a >= 0x4000 && a <= 0xAF00), "bounded MCU schedule");
        string fixtures = Path.Combine(Path.GetTempPath(), "OledReadMcuTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtures);
        try
        {
            var good = new ExtractionReplay(image, 0, pageOrder, McuExtraction.Base);
            McuExtraction.Run(good, fixtures);
            Expect(good.Pages == 336 && File.ReadAllBytes(Path.Combine(fixtures, "mcu-capture-3.bin")).SequenceEqual(image),
                "three complete MCU captures");
            ClearFixture(fixtures);
            var bad = new ExtractionReplay(image, 114, pageOrder, McuExtraction.Base);
            Reject<InvalidDataException>(() => McuExtraction.Run(bad, fixtures), "MCU capture disagreement");
            Expect(bad.Pages == 114 && !File.Exists(Path.Combine(fixtures, "mcu-capture-3.bin")), "stop at first MCU disagreement");
        }
        finally
        {
            ClearFixture(fixtures);
            Directory.Delete(fixtures);
        }
        Console.WriteLine("PASS: bounded MCU capture, checksum and version predicate, and no retry on disagreement.");
    }

    private static void TestPageZero(byte[] expected)
    {
        using (var saved = new MemoryStream())
        {
            var replay = new PageReplay(new byte[] { 0, 1, 0 }, expected);
            PageZeroExperiment.Run(replay, saved, expected);
            Expect(replay.Submissions == 1 && replay.Chunks == 16 && saved.ToArray().SequenceEqual(expected),
                "one page submitted and fully drained");
        }
        using (var saved = new MemoryStream())
        {
            var busy = new PageReplay(new byte[] { 1 }, expected);
            Reject<IOException>(() => PageZeroExperiment.Run(busy, saved, expected), "busy before submission");
            Expect(busy.Submissions == 0 && saved.Length == 0, "busy mailbox prevented the flash request");

            var failed = new PageReplay(new byte[] { 0, 0 }, new byte[0]);
            Reject<IOException>(() => PageZeroExperiment.Run(failed, saved, expected), "first chunk transport failure");
            Expect(failed.Submissions == 1 && failed.Chunks == 1 && saved.Length == 0, "no request or fetch retry");
        }
    }

    private sealed class PageReplay : IConfigPageTransport
    {
        private readonly Queue<byte> status;
        private readonly byte[] data;
        internal int Submissions { get; private set; }
        internal int Chunks { get; private set; }

        internal PageReplay(byte[] status, byte[] data)
        {
            this.status = new Queue<byte>(status);
            this.data = data;
        }

        public void SubmitConfigPage(int address) { Expect(address == 0 && ++Submissions == 1, "repeated or unexpected flash request"); }
        public byte[] ReadNextPageChunk()
        {
            Expect(Submissions == 1 && status.Count == 0, "page window read before completion");
            int offset = Chunks++ * PageZeroExperiment.ChunkLength;
            if (offset >= data.Length) throw new IOException("Synthetic transport failure");
            return data.Skip(offset).Take(PageZeroExperiment.ChunkLength).ToArray();
        }
        public void Request(uint address, byte[] bytes) { throw new InvalidOperationException("Unexpected version request"); }
        public byte ReadByte(uint address)
        {
            Expect(address == 0x4093, "unexpected page poll address");
            return status.Dequeue();
        }
        public void Delay(int milliseconds) { Expect(milliseconds == 0 || milliseconds == 5, "unexpected page delay"); }
    }

    internal static void TestReplay(TextWriter trace)
    {
        if (trace != null) trace.WriteLine("Offline replay with synthetic responses. No hardware transport.");
        var replay = new Replay(trace);
        var protocol = new VersionProtocol(replay);
        Reject<InvalidOperationException>(() => protocol.ConfigVersion(), "query without identity");
        ScriptIdentity(replay, 0xE6, 7);
        replay.Register("02E2", 0x0B, true);
        replay.Register("02E1", 1);
        replay.Build("0134", "0133", "0135", 0xFC, 2);
        replay.Build("0134", "0133", "0135", 0xFD, 3);
        protocol.Identify();
        int config = protocol.ConfigVersion();
        int mcu = protocol.McuVersion();
        Expect(config == 0x010B && mcu == 0x0203, "type-3 version byte order");
        Expect(replay.Remaining == 0, "full AUX trace consumed");
        if (trace != null) trace.WriteLine("Replay result: configuration 0x{0:X4}, MCU 0x{1:X4}", config, mcu);
        foreach (byte[] response in new[] { new byte[] { 0xE6, 6 }, new byte[] { 0xE7, 7 } })
        {
            var invalid = new Replay();
            ScriptIdentity(invalid, response[0], response[1]);
            var rejected = new VersionProtocol(invalid);
            Reject<InvalidDataException>(rejected.Identify, "incorrect TCON identity");
            Reject<InvalidOperationException>(() => rejected.McuVersion(), "query after incorrect identification");
            Expect(invalid.Remaining == 0, "identity check performed no additional writes");
        }

        var timeout = new Replay();
        timeout.Add("W40970134F6");
        timeout.Add("W408C10000200000081");
        timeout.Add("D5");
        for (int i = 0; i < 400; i++)
        {
            timeout.Add("R4093", 1);
            timeout.Add("D5");
        }
        var stalled = new VersionProtocol(timeout);
        Reject<IOException>(stalled.Identify, "busy mailbox timeout");
        Reject<InvalidOperationException>(() => stalled.McuVersion(), "query following failed identification");
        Expect(timeout.Remaining == 0, "timeout performed no additional writes");
    }

    private static void ScriptIdentity(Replay replay, byte checksum, byte id)
    {
        replay.Build("0134", "0133", "0135", 0xF6, 0x07);
        replay.Build("0134", "0133", "0135", 0xF7, 0xE7);
        replay.Build("0134", "0133", "0135", 0xF8, 0x06);
        replay.Build("0134", "0133", "0135", 0xF9, 0x1D);
        replay.Build("0134", "0133", "0135", 0xFC, 0x02);
        replay.Build("0134", "0133", "0135", 0xFD, 0x03);
        replay.Build("0134", "0133", "0135", 0xFE, checksum);
        replay.Build("0134", "0133", "0135", 0xFF, id);
    }

    private sealed class Replay : IVersionTransport
    {
        private readonly Queue<Tuple<string, byte>> expected = new Queue<Tuple<string, byte>>();
        private readonly TextWriter trace;
        internal Replay(TextWriter trace = null) { this.trace = trace; }
        internal int Remaining { get { return expected.Count; } }
        internal void Add(string operation, byte value = 0) { expected.Enqueue(Tuple.Create(operation, value)); }

        private byte Check(string operation)
        {
            if (expected.Count == 0) throw new InvalidOperationException("Unexpected AUX operation " + operation);
            Tuple<string, byte> next = expected.Dequeue();
            Expect(next.Item1 == operation, "expected " + next.Item1 + " received " + operation);
            return next.Item2;
        }

        public void Request(uint address, byte[] bytes)
        {
            Expect(IgclInventory.IsVersionRequest(address, bytes), "replay matches native AUX allowlist");
            if (trace != null) trace.WriteLine("AUX request 0x{0:X5}  {1}", address, BitConverter.ToString(bytes));
            Check("W" + address.ToString("X4") + BitConverter.ToString(bytes).Replace("-", ""));
        }
        public byte ReadByte(uint address)
        {
            byte value = Check("R" + address.ToString("X4"));
            if (trace != null) trace.WriteLine("AUX read    0x{0:X5}  {1:X2}", address, value);
            return value;
        }
        public void Delay(int milliseconds)
        {
            Check("D" + milliseconds);
            if (trace != null) trace.WriteLine("Delay       {0} ms", milliseconds);
        }

        private void Mailbox(string bytes, bool busy = false)
        {
            Add("W408C" + bytes);
            Add("D5");
            if (busy) { Add("R4093", 1); Add("D5"); }
            Add("R4093");
            Add("D5");
        }
        internal void Register(string address, byte result, bool busy = false)
        {
            Mailbox("0E000000" + address + "81", busy);
            Add("R4097", result);
        }
        internal void Build(string select, string trigger, string output, byte selector, byte result)
        {
            Add("W4097" + select + selector.ToString("X2"));
            Mailbox("10000200000081");
            Add("W4097" + trigger + "01");
            Mailbox("10000200000081");
            Add("D10");
            Register(output, result);
        }
    }
}
