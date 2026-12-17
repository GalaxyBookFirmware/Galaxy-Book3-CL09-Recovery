using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

internal static class OledRead
{
    internal static void Log(string format, params object[] values)
    {
        Console.Error.WriteLine("{0:O} {1}", DateTime.UtcNow, string.Format(CultureInfo.InvariantCulture, format, values));
    }

    internal static string Hash(Stream input)
    {
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
    }

    internal static string Hash(byte[] data)
    {
        using (var input = new MemoryStream(data)) return Hash(input);
    }

    private static void Usage()
    {
        Console.WriteLine("OledRead inspect <config.vec | config.bin | archive.zip::member>");
        Console.WriteLine("OledRead compare <reference> <candidate>     CSV of changed payload bytes");
        Console.WriteLine("OledRead displays <path-to-package-ControlLib.dll>     enumeration only");
        Console.WriteLine("OledRead versions <path-to-package-ControlLib.dll>     identify SDC4184 and query versions");
        Console.WriteLine("OledRead page-zero-once <ControlLib.dll> <reference.vec> <new-capture.bin>");
        Console.WriteLine("OledRead capture-config <ControlLib.dll> <evidence-root> <new-output-directory>");
        Console.WriteLine("OledRead mcu-header <ControlLib.dll> <new-capture.bin>     one page at 0x4000");
        Console.WriteLine("OledRead capture-mcu <ControlLib.dll> <new-output-directory>     bounded installed MCU capture");
        Console.WriteLine("OledRead self-test <workspace-evidence-directory>");
        Console.WriteLine("OledRead self-test-mcu <verified-header.bin>");
        Console.WriteLine("OledRead trace-versions     offline AUX replay with synthetic responses");
        Console.WriteLine("OledRead donor-inventory <ControlLib.dll> <sha256>     SDC4187 enumeration, no AUX");
        Console.WriteLine("OledRead donor-versions <ControlLib.dll> <sha256> --reviewed-type3-mailbox");
        Console.WriteLine("OledRead donor-capture <ControlLib.dll> <sha256> <MCU hex> <CFG hex> <TCON bytes> <new-output> --reviewed-type3-layout");
        Console.WriteLine("OledRead restoration-plan <target-config-dir> <target-mcu-dir> <candidate-8192.bin>");
        Console.WriteLine("OledRead simulate-restore <target-config-dir> <target-mcu-dir> <candidate-8192.bin> <simulation-approval>");
        Console.WriteLine("OledRead prepare-cl09-review <donor-capture-dir> <target-config-dir> <target-mcu-dir> <new-output-dir>");
        Console.WriteLine("OledRead verify-book3 <legacy-ControlLib.dll> <SDC4184|SDC4187> <MCU hex> <active CFG hex> <approved-8192.bin>");
        Console.WriteLine("                     <original-mcu-dir> <before-reset|after-reset> <new-output-dir> --approved-readback");
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || (args.Length == 1 && args[0] == "--help")) { Usage(); return 0; }
            if (args.Length == 2 && args[0] == "inspect")
            {
                Config config = Config.Load(args[1]);
                config.Describe(Console.Out);
                return config.Valid ? 0 : 2;
            }
            if (args.Length == 3 && args[0] == "compare")
            {
                Config left = Config.Load(args[1]);
                Config right = Config.Load(args[2]);
                left.Describe(Console.Error);
                right.Describe(Console.Error);
                Console.WriteLine("offset,reference,candidate");
                int changed = 0;
                for (int i = 0; i < Config.Length; i++)
                {
                    if (left.Payload[i] == right.Payload[i]) continue;
                    Console.WriteLine("0x{0:X4},{1:X2},{2:X2}", i, left.Payload[i], right.Payload[i]);
                    changed++;
                }
                Log("{0} of {1} configuration bytes differ", changed, Config.Length);
                return left.Valid && right.Valid ? 0 : 2;
            }
            if (args.Length == 2 && (args[0] == "displays" || args[0] == "versions"))
            {
                IgclInventory.Run(args[1], args[0] == "versions");
                return 0;
            }
            if (args.Length == 3 && args[0] == "donor-inventory")
            {
                IgclInventory.RunDonor(args[1], args[2], false);
                return 0;
            }
            if (args.Length == 4 && args[0] == "donor-versions" && args[3] == "--reviewed-type3-mailbox")
            {
                Console.WriteLine(IgclInventory.RunDonor(args[1], args[2], true));
                return 0;
            }
            if (args.Length == 8 && args[0] == "donor-capture" && args[7] == DonorCapture.ReviewFlag)
            {
                PanelVersions expected = PanelVersions.FromObservation(args[3], args[4], args[5]);
                DonorCapture.Run(args[6], expected,
                    (versions, read, order) => IgclInventory.RunDonor(args[1], args[2], true, versions, read, order));
                return 0;
            }
            if (args.Length == 4 && args[0] == "restoration-plan")
            {
                RestoreSimulation.Load(args[1], args[2], args[3]).Describe(Console.Out);
                return 0;
            }
            if (args.Length == 5 && args[0] == "simulate-restore")
            {
                RestoreSimulation.Load(args[1], args[2], args[3]).Run(args[4], Console.Out);
                return 0;
            }
            if (args.Length == 5 && args[0] == "prepare-cl09-review")
            {
                DirectRestoreReview.Prepare(args[1], args[2], args[3], args[4]);
                return 0;
            }
            if (args.Length == 10 && args[0] == "verify-book3" && args[9] == "--approved-readback")
            {
                var expected = new PanelVersions(PanelVersions.Parse(args[3]), PanelVersions.Parse(args[4]));
                bool passed = Book3Readback.Run(args[2], expected, args[5], args[6], args[7], args[8],
                    pass => IgclInventory.RunBook3Readback(args[1], pass), WindowsPanelEdid.Read);
                return passed ? 0 : 2;
            }
            if (args.Length == 4 && args[0] == "page-zero-once")
            {
                Config reference = Config.Load(args[2]);
                if (!reference.Valid || Hash(reference.Payload) != PageZeroExperiment.ReferenceHash)
                    throw new InvalidDataException("Expected the genuine packaged CL02 010B configuration.");
                using (var output = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                    IgclInventory.Run(args[1], true, aux => PageZeroExperiment.Run(aux, output,
                        reference.Payload.Take(PageZeroExperiment.PageLength).ToArray()), new[] { 0 });
                return 0;
            }
            if (args.Length == 4 && args[0] == "capture-config")
            {
                string output = Path.GetFullPath(args[3]);
                if (Directory.Exists(output)) throw new IOException("The capture output directory already exists.");
                var extraction = new ConfigExtraction(output, args[2]);
                Directory.CreateDirectory(output);
                using (new FileStream(Path.Combine(output, "attempt.marker"), FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                    IgclInventory.Run(args[1], true, extraction.Run, ConfigExtraction.PageOrder());
                return 0;
            }
            if (args.Length == 3 && args[0] == "mcu-header")
            {
                using (var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                    IgclInventory.Run(args[1], true, aux =>
                    {
                        OledRead.Log("Starting the single MCU header read at flash 0x4000");
                        byte[] page = PageZeroExperiment.ReadPage(aux, 0x4000);
                        output.Write(page, 0, page.Length);
                        output.Flush();
                        OledRead.Log("Saved MCU header page, SHA-256 {0}, prefix {1}",
                            Hash(page), BitConverter.ToString(page, 0, 16));
                    }, new[] { 0x4000 });
                return 0;
            }
            if (args.Length == 3 && args[0] == "capture-mcu")
            {
                string output = Path.GetFullPath(args[2]);
                if (Directory.Exists(output)) throw new IOException("The MCU output directory already exists.");
                Directory.CreateDirectory(output);
                using (new FileStream(Path.Combine(output, "attempt.marker"), FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                    IgclInventory.Run(args[1], true, aux => McuExtraction.Run(aux, output), McuExtraction.PageOrder());
                return 0;
            }
            if (args.Length == 2 && args[0] == "self-test")
            {
                OfflineTests.Run(args[1]);
                return 0;
            }
            if (args.Length == 2 && args[0] == "self-test-mcu")
            {
                OfflineTests.TestMcuCapture(args[1]);
                return 0;
            }
            if (args.Length == 1 && args[0] == "trace-versions")
            {
                OfflineTests.TestReplay(Console.Out);
                return 0;
            }
            Usage();
            return 64;
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is InvalidOperationException || error is System.ComponentModel.Win32Exception))
                throw;
            Log("{0}", error.Message);
            return 1;
        }
    }
}

internal sealed class Config
{
    internal const int Length = 7576;
    internal const int DumpLength = 8192;
    internal const int VersionOffset = 0x2DA;
    internal const int PrimaryEdidOffset = 0x1B5A;
    internal static readonly int[] Starts = { 0x103, 0x6A8, 0x1206, 0x1CDB };
    internal static readonly int[] Ends = { 0x6A7, 0x1205, 0x1B59, 0x1D97 };
    private const int MaximumInput = DumpLength * 4;
    private readonly string source;
    private readonly byte[] raw;
    internal readonly byte[] Payload;
    internal readonly byte[] Tail;
    internal int Version { get { return Payload[VersionOffset] * 256 + Payload[VersionOffset + 1]; } }
    internal bool Signature { get { return Payload[0] == 0xA5 && Payload[1] == 0xF0; } }
    internal bool Valid { get { return Signature && Enumerable.Range(0, Ends.Length).All(i => Checksum(i) == Payload[Ends[i]]); } }

    internal static Config Load(string input)
    {
        int separator = input.IndexOf("::", StringComparison.Ordinal);
        if (separator < 0)
        {
            using (var stream = File.OpenRead(input))
                return new Config(input, ReadBounded(stream, stream.Length), Path.GetExtension(input));
        }
        using (var archive = ZipFile.OpenRead(input.Substring(0, separator)))
        {
            string member = input.Substring(separator + 2);
            ZipArchiveEntry entry = archive.Entries.SingleOrDefault(item => item.FullName == member);
            if (entry == null) throw new InvalidDataException("ZIP member not found: " + member);
            using (Stream stream = entry.Open())
                return new Config(input, ReadBounded(stream, entry.Length), Path.GetExtension(member));
        }
    }

    private static byte[] ReadBounded(Stream stream, long length)
    {
        if (length < 0 || length > MaximumInput) throw new InvalidDataException("Configuration input exceeds size limit.");
        byte[] data = new byte[length];
        int offset = 0;
        while (offset < data.Length)
        {
            int count = stream.Read(data, offset, data.Length - offset);
            if (count == 0) throw new InvalidDataException("Input is truncated.");
            offset += count;
        }
        if (stream.ReadByte() != -1) throw new InvalidDataException("Input exceeds its reported size.");
        return data;
    }

    internal Config(string source, byte[] raw, string extension)
    {
        this.source = source;
        this.raw = raw;
        if (extension.Equals(".vec", StringComparison.OrdinalIgnoreCase))
        {
            byte[] decoded = Decode(raw);
            Payload = decoded.Take(Length).ToArray();
            Tail = decoded.Skip(Length).ToArray();
        }
        else if (extension.Equals(".bin", StringComparison.OrdinalIgnoreCase) && (raw.Length == Length || raw.Length == DumpLength))
        {
            Payload = raw.Take(Length).ToArray();
            Tail = raw.Skip(Length).ToArray();
        }
        else throw new InvalidDataException("Expected a 7576-byte or 8192-byte configuration BIN or VEC.");
    }

    internal byte Checksum(int index)
    {
        int checksum = -4;
        for (int i = Starts[index]; i < Ends[index]; i++) checksum -= Payload[i];
        return (byte)(checksum & 255);
    }

    internal byte[] ReadPrimaryEdid()
    {
        int extensions = Payload[PrimaryEdidOffset + 126];
        if (extensions > 1) throw new InvalidDataException("Primary EDID exceeds the historical slot.");
        var edid = Payload.Skip(PrimaryEdidOffset).Take(128 * (1 + extensions)).ToArray();
        ValidateEdid(edid);
        return edid;
    }

    internal static void ValidateEdid(byte[] edid)
    {
        byte[] header = { 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0 };
        if ((edid.Length != 128 && edid.Length != 256) || edid.Length != 128 * (1 + edid[126]) ||
            !edid.Take(header.Length).SequenceEqual(header))
            throw new InvalidDataException("Invalid EDID header or block count.");
        for (int offset = 0; offset < edid.Length; offset += 128)
        {
            if ((offset != 0 && edid[offset] == 0) ||
                (edid.Skip(offset).Take(128).Sum(b => (int)b) & 255) != 0)
                throw new InvalidDataException("EDID block checksum or extension type is invalid.");
        }
    }

    internal static string EdidProduct(byte[] edid)
    {
        int manufacturer = (edid[8] << 8) | edid[9];
        var vendor = new string(new[] { 10, 5, 0 }.Select(shift => (char)('A' - 1 + ((manufacturer >> shift) & 31))).ToArray());
        return vendor + ((edid[11] << 8) | edid[10]).ToString("X4", CultureInfo.InvariantCulture);
    }

    internal byte[] ToProgrammedSectors()
    {
        byte[] sectors = Enumerable.Repeat((byte)0xFF, DumpLength).ToArray();
        Payload.CopyTo(sectors, 0);
        Tail.CopyTo(sectors, Length);
        return sectors;
    }

    internal static byte[] Encode(byte[] image)
    {
        if (image.Length != Length && image.Length != DumpLength)
            throw new ArgumentException("Expected 7576 or 8192 decoded configuration bytes.");
        return Encoding.ASCII.GetBytes(string.Join("\r\n", image.Select(b => b.ToString("X2", CultureInfo.InvariantCulture))));
    }

    private static byte[] Decode(byte[] data)
    {
        var decoded = new byte[DumpLength];
        int offset = 0;
        int count = 0;
        while (offset < data.Length)
        {
            if (count == DumpLength || offset + 2 > data.Length)
                throw new InvalidDataException("Unexpected configuration vector length.");
            decoded[count++] = (byte)(Hex(data[offset]) * 16 + Hex(data[offset + 1]));
            offset += 2;
            if (offset == data.Length) break;
            if (offset < data.Length && data[offset] == 13) offset++;
            if (offset == data.Length || data[offset++] != 10)
                throw new InvalidDataException("Expected one hexadecimal byte per line at payload offset 0x" + (count - 1).ToString("X4"));
        }
        if (count != Length && count != DumpLength)
            throw new InvalidDataException("Expected 7576 or 8192 decoded configuration bytes.");
        return decoded.Take(count).ToArray();
    }

    private static int Hex(byte value)
    {
        if (value >= '0' && value <= '9') return value - '0';
        if (value >= 'a' && value <= 'f') return value - 'a' + 10;
        if (value >= 'A' && value <= 'F') return value - 'A' + 10;
        throw new InvalidDataException("Invalid ASCII hex digit in vector.");
    }

    internal void Describe(TextWriter writer)
    {
        writer.WriteLine("Source {0}", source);
        writer.WriteLine("Input {0} bytes, SHA-256 {1}", raw.Length, OledRead.Hash(raw));
        writer.WriteLine("Payload {0} bytes, SHA-256 {1}", Payload.Length, OledRead.Hash(Payload));
        writer.WriteLine("Signature {0:X2} {1:X2}, version 0x{2:X4}, {3}",
            Payload[0], Payload[1], Version, Valid ? "VALID" : "INVALID");
        for (int i = 0; i < Ends.Length; i++)
            writer.WriteLine("Checksum [0x{0:X4}, 0x{1:X4}) stored {2:X2}, computed {3:X2}",
                Starts[i], Ends[i], Payload[Ends[i]], Checksum(i));
        if (Tail.Length == 0) return;
        writer.WriteLine("Tail [0x1D98, 0x2000) {0} bytes, SHA-256 {1}", Tail.Length, OledRead.Hash(Tail));
        writer.WriteLine("Tail byte counts {0}", string.Join(" ", Tail.GroupBy(b => b).OrderBy(g => g.Key)
            .Select(g => string.Format("{0:X2}={1}", g.Key, g.Count()))));
    }
}
