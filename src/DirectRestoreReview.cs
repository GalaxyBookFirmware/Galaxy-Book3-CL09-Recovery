using System;
using System.IO;
using System.Linq;
using System.Text;

internal static class DirectRestoreReview
{
    internal static byte[] EncodeStockImage(byte[] sectors)
    {
        var expected = new Config("expected sectors", sectors, ".bin");
        if (!expected.Valid || expected.Tail.Length != Config.DumpLength - Config.Length)
            throw new InvalidDataException("Expected two complete sectors with a valid configuration payload.");
        byte[] vector = Config.Encode(expected.Tail.All(b => b == 0xFF) ? expected.Payload : sectors);
        var parsed = new Config("stock vector round trip", vector, ".vec");
        if (!parsed.Valid || !parsed.ToProgrammedSectors().SequenceEqual(sectors))
            throw new InvalidDataException("Anapass vector did not reconstruct the full expected sectors.");
        return vector;
    }

    internal static void Prepare(string donorDirectory, string targetConfigDirectory, string targetMcuDirectory, string output)
    {
        byte[] donorImage = RestoreSimulation.LoadMatching(donorDirectory, "config-pass-", Config.DumpLength);
        byte[] donorMcu = RestoreSimulation.LoadMatching(donorDirectory, "mcu-pass-", McuExtraction.Length);
        byte[] backup = RestoreSimulation.LoadMatching(targetConfigDirectory, "capture-", Config.DumpLength);
        byte[] targetMcu = RestoreSimulation.LoadMatching(targetMcuDirectory, "mcu-capture-", McuExtraction.Length);
        var donor = new Config("donor", donorImage, ".bin");
        var target = new Config("target backup", backup, ".bin");
        if (!donor.Valid || donor.Version == 0 || donor.Version == 0xFFFF)
            throw new InvalidDataException("Expected a valid donor vector with a reported configuration version.");
        byte[] donorEdid = donor.ReadPrimaryEdid();
        if (Config.EdidProduct(donorEdid) != "SDC4187")
            throw new InvalidDataException("The donor configuration must contain a valid SDC4187 EDID.");
        int donorMcuVersion = McuExtraction.ContainerVersion(donorMcu);
        McuExtraction.ValidateContainer(donorMcu, donorMcuVersion);

        var candidate = new byte[Config.DumpLength];
        donor.Payload.CopyTo(candidate, 0);
        target.Tail.CopyTo(candidate, Config.Length);
        // Use the same sector, configuration, and target MCU predicates as the custom offline path.
        new RestoreSimulation(backup, targetMcu, candidate);
        byte[] stockVector = EncodeStockImage(candidate);
        bool mcuMatches = donorMcu.SequenceEqual(targetMcu);
        bool tailMatches = donor.Tail.SequenceEqual(target.Tail);
        bool extended = stockVector.Length == Config.DumpLength * 4 - 2;

        output = Path.GetFullPath(output);
        if (Directory.Exists(output)) throw new IOException("Expected a new review output directory.");
        Directory.CreateDirectory(output);
        using (var report = new StreamWriter(Create(Path.Combine(output, "review.txt")), Encoding.UTF8))
        {
            Save(Path.Combine(output, "cl09-review-8192.bin"), candidate);
            Save(Path.Combine(output, "cl09-anapass-review.vec"), stockVector);
            report.WriteLine("Offline review for the CL09 panel installed in the Book3. Both files are for review.");
            report.WriteLine("Target backup CFG 0x{0:X4} ({1}), donor CFG 0x{2:X4} (SDC4187), {3}.",
                target.Version, Config.EdidProduct(target.ReadPrimaryEdid()), donor.Version,
                donor.Version < target.Version ? "numerical downgrade" :
                (donor.Version == target.Version ? "same numerical version" : "numerical upgrade"));
            report.WriteLine("Target backup config SHA-256 {0}", OledRead.Hash(backup));
            report.WriteLine("Target backup MCU 0203 SHA-256 {0}", OledRead.Hash(targetMcu));
            report.WriteLine("Donor raw config SHA-256 {0}", OledRead.Hash(donorImage));
            report.WriteLine("Donor MCU {0:X4} SHA-256 {1} ({2})",
                donorMcuVersion, OledRead.Hash(donorMcu), mcuMatches ? "matches target" : "differs from target");
            report.WriteLine("Donor primary EDID SHA-256 {0}", OledRead.Hash(donorEdid));
            report.WriteLine("Donor tail SHA-256 {0}", OledRead.Hash(donor.Tail));
            report.WriteLine("Target tail SHA-256 {0} ({1})", OledRead.Hash(target.Tail),
                tailMatches ? "matches donor" : "differs from donor, resolve provenance before selecting an image");
            report.WriteLine("cl09-review-8192.bin SHA-256 {0}", OledRead.Hash(candidate));
            report.WriteLine("Draft sector image combines donor payload and target tail. Keep the raw donor and target inputs.");
            report.WriteLine("cl09-anapass-review.vec SHA-256 {0}", OledRead.Hash(stockVector));
            report.WriteLine(extended
                ? "Explicit 8192 decoded bytes. Two-sector acceptance is inferred from the stock parser and remains untested on hardware."
                : "Canonical 7576 decoded bytes. The stock loader supplies 616 FF padding bytes.");
            report.WriteLine("Predicted stock erase, program and verify range is [0x0000,0x2000).");
            report.WriteLine("Review physical assembly, controller compatibility, unit calibration and recovery gates before choosing a route.");
        }
        Console.WriteLine("Saved a stock vector and matching 8192-byte custom simulation image for offline review.");
    }

    private static FileStream Create(string name)
    {
        return new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }

    private static void Save(string name, byte[] contents)
    {
        using (FileStream stream = Create(name)) stream.Write(contents, 0, contents.Length);
    }
}
