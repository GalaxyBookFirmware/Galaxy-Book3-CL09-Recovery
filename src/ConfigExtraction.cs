using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

internal sealed class ConfigExtraction
{
    internal const int ProbeAddress = 0x1300;
    internal const int Size = PageZeroExperiment.PageLength;
    internal const int Passes = 3;
    private readonly string output;
    private readonly Config cl02;
    private readonly Config cl03b;
    private readonly Config cl03c;

    internal ConfigExtraction(string output, string evidence)
    {
        this.output = output;
        cl02 = LoadVerified(Path.Combine(evidence, @"OLED_FW\ToolsTgl\A60CL02_ANA38407_EEP_230719_EEPVER_010Bh.vec"),
            PageZeroExperiment.ReferenceHash);
        string archive = Path.Combine(evidence, @"OLED_Archive_Search\ORCA-11761P01.zip") + "::ToolsTgl/";
        cl03b = LoadVerified(archive + "A60CL03_ANA38407_EEP_230327_EEPVER_010Bh.vec",
            "b3ce4bd13c489fc6a06cc41ce5cffb1f7d43defea845f55b029270f1ebc8327a");
        cl03c = LoadVerified(archive + "A60CL03_ANA38407_EEP_230719_EEPVER_010Ch.vec",
            "d3736cab9d282bc1bcc3dfae7fbacc3e01500facd6f2aaa2e1d00444e78ded06");
    }

    private static Config LoadVerified(string path, string hash)
    {
        Config config = Config.Load(path);
        if (!config.Valid || OledRead.Hash(config.Payload) != hash)
            throw new InvalidDataException("Unexpected reference configuration: " + path);
        return config;
    }

    internal static int[] PageOrder()
    {
        return (new[] { ProbeAddress }).Concat(Enumerable.Range(0, Passes * Config.DumpLength / Size)
            .Select(i => (i * Size) % Config.DumpLength)).ToArray();
    }

    internal void Run(IConfigPageTransport aux)
    {
        byte[] probe = PageZeroExperiment.ReadPage(aux, ProbeAddress);
        Save("page1300.bin", probe);
        CheckProbe(probe);

        byte[] baseline = null;
        for (int pass = 1; pass <= Passes; pass++)
        {
            byte[] capture = new byte[Config.DumpLength];
            OledRead.Log("Starting complete capture {0} of {1}", pass, Passes);
            using (FileStream dump = Create("capture-" + pass + ".bin"))
            {
                for (int address = 0; address < capture.Length; address += Size)
                {
                    byte[] page = PageZeroExperiment.ReadPage(aux, address);
                    dump.Write(page, 0, page.Length);
                    page.CopyTo(capture, address);
                    if (address == ProbeAddress && !page.SequenceEqual(probe))
                        throw new InvalidDataException("The page at 0x1300 changed after validation.");
                    if (baseline == null) continue;
                    for (int offset = address; offset < address + Size; offset++)
                        if (baseline[offset] != capture[offset])
                            throw new InvalidDataException(string.Format(
                                "Capture {0} differs at 0x{1:X4}: first {2:X2}, current {3:X2}.",
                                pass, offset, baseline[offset], capture[offset]));
                }
            }
            if (baseline == null) baseline = capture;
            OledRead.Log("Capture {0} complete, SHA-256 {1}", pass, OledRead.Hash(capture));
        }
        SaveResults(baseline, probe);
    }

    private void CheckProbe(byte[] probe)
    {
        int diff02 = 0;
        int diff03b = 0;
        int diff03c = 0;
        int distinguishing = 0;
        using (var writer = new StreamWriter(Create("page1300-comparison.csv"), Encoding.ASCII))
        {
            writer.WriteLine("offset,captured,CL02_010B,CL03_010B,CL03_010C,distinguishing");
            for (int i = 0; i < Size; i++)
            {
                int offset = ProbeAddress + i;
                byte expected = cl02.Payload[offset];
                byte b = cl03b.Payload[offset];
                byte c = cl03c.Payload[offset];
                if (probe[i] != expected) diff02++;
                if (probe[i] != b) diff03b++;
                if (probe[i] != c) diff03c++;
                bool distinguishes = expected != b && expected != c;
                if (distinguishes) distinguishing++;
                writer.WriteLine("0x{0:X4},{1:X2},{2:X2},{3:X2},{4:X2},{5}", offset, probe[i], expected, b, c, distinguishes);
            }
        }
        OledRead.Log("Page 0x1300 SHA-256 {0}; differences vs CL02 010B={1}, CL03 010B={2}, CL03 010C={3}",
            OledRead.Hash(probe), diff02, diff03b, diff03c);
        if (diff02 != 0 || diff03b != 6 || diff03c != 6 || distinguishing != 6)
            throw new InvalidDataException("Page 0x1300 failed CL02 discrimination. Full capture was not started.");
    }

    private void SaveResults(byte[] capture, byte[] probe)
    {
        var actual = new Config("capture-1.bin", capture, ".bin");
        int changes = 0;
        using (var writer = new StreamWriter(Create("configuration-comparison.csv"), Encoding.ASCII))
        {
            writer.WriteLine("offset,CL02_010B,captured");
            for (int i = 0; i < Config.Length; i++)
            {
                if (cl02.Payload[i] == actual.Payload[i]) continue;
                changes++;
                writer.WriteLine("0x{0:X4},{1:X2},{2:X2}", i, cl02.Payload[i], actual.Payload[i]);
            }
        }
        Save("configuration.bin", actual.Payload);
        Save("tail.bin", actual.Tail);
        bool valid = actual.Valid && actual.Version == 0x010B;
        byte[] vector = Config.Encode(actual.Payload);
        if (valid) Save("configuration.vec", vector);
        using (var writer = new StreamWriter(Create("configuration-report.txt"), Encoding.ASCII))
        {
            writer.WriteLine("Three independent 8192-byte responses agree byte-for-byte.");
            writer.WriteLine("Page 0x1300 matches CL02 010B at all 256 offsets and differs from each CL03 reference at the same six offsets.");
            writer.WriteLine("CL02 010B payload comparison: {0} of {1} bytes differ.", changes, Config.Length);
            writer.WriteLine("Expected CL02 010B payload SHA-256 {0}", OledRead.Hash(cl02.Payload));
            actual.Describe(writer);
            writer.WriteLine("Tail first 32 bytes {0}", BitConverter.ToString(actual.Tail, 0, 32));
            writer.WriteLine("Tail last 32 bytes {0}", BitConverter.ToString(actual.Tail, actual.Tail.Length - 32, 32));
            if (actual.Tail.All(b => b == actual.Tail[0]))
                writer.WriteLine("The entire 616-byte tail repeats 0x{0:X2}. This is consistent with padding; its origin is unverified.", actual.Tail[0]);
            else
                writer.WriteLine("The tail contains multiple byte values. It is preserved for structural analysis.");
        }
        using (var writer = new StreamWriter(Create("SHA256SUMS.txt"), Encoding.ASCII))
        {
            for (int i = 1; i <= Passes; i++) writer.WriteLine("{0}  capture-{1}.bin", OledRead.Hash(capture), i);
            writer.WriteLine("{0}  page1300.bin", OledRead.Hash(probe));
            writer.WriteLine("{0}  configuration.bin", OledRead.Hash(actual.Payload));
            writer.WriteLine("{0}  tail.bin", OledRead.Hash(actual.Tail));
            if (valid) writer.WriteLine("{0}  configuration.vec", OledRead.Hash(vector));
        }
        if (!valid) throw new InvalidDataException("Captures agree, but signature, checksums or configuration version are invalid.");
        OledRead.Log("Three complete captures agree. All four configuration checksums pass; payload differences={0}.", changes);
    }

    private FileStream Create(string name)
    {
        return new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }

    private void Save(string name, byte[] bytes)
    {
        using (FileStream stream = Create(name)) stream.Write(bytes, 0, bytes.Length);
    }
}
