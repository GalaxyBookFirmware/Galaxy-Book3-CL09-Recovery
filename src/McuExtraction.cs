using System;
using System.IO;
using System.Linq;
using System.Text;

internal static class McuExtraction
{
    internal const int Base = 0x4000;
    internal const int Length = 0x7000;
    internal const int Passes = 3;
    private const int Page = PageZeroExperiment.PageLength;
    private const string HeaderHash = "6ba91b10863e70afd65ba95e00ce0406e1ac0d6bf72aea28972581b8ad50d0a3";

    internal static int[] PageOrder()
    {
        return Enumerable.Range(0, Passes * Length / Page).Select(i => Base + (i * Page) % Length).ToArray();
    }

    internal static void Run(IConfigPageTransport aux, string output)
    {
        byte[] first = null;
        for (int pass = 1; pass <= Passes; pass++)
        {
            var capture = new byte[Length];
            OledRead.Log("Starting MCU capture {0} of {1} in flash [0x4000, 0xB000)", pass, Passes);
            using (var file = new FileStream(Path.Combine(output, "mcu-capture-" + pass + ".bin"), FileMode.CreateNew))
            {
                for (int offset = 0; offset < Length; offset += Page)
                {
                    byte[] data = PageZeroExperiment.ReadPage(aux, Base + offset);
                    file.Write(data, 0, data.Length);
                    data.CopyTo(capture, offset);
                    if (offset == 0 && OledRead.Hash(data) != HeaderHash)
                        throw new InvalidDataException("MCU header differs from the independently captured page at 0x4000.");
                    if (first == null) continue;
                    for (int i = offset; i < offset + Page; i++)
                        if (first[i] != capture[i])
                            throw new InvalidDataException(string.Format(
                                "MCU capture {0} disagrees at flash 0x{1:X4}: first {2:X2}, current {3:X2}.",
                                pass, Base + i, first[i], capture[i]));
                }
            }
            OledRead.Log("MCU capture {0} SHA-256 {1}", pass, OledRead.Hash(capture));
            if (first == null)
            {
                Validate(capture);
                first = capture;
            }
        }
        int header = ReadWord(first, 0);
        using (var writer = new StreamWriter(new FileStream(Path.Combine(output, "capture-report.txt"), FileMode.CreateNew), Encoding.ASCII))
        {
            writer.WriteLine("All three {0}-byte captures agree in flash [0x4000, 0xB000).", Length);
            writer.WriteLine("Header 0x{0:X4}, version 0x{1:X4}, stored checksum {2:X2}, computed {3:X2}.",
                header, ReadWord(first, 0x6004), first[header + 5], Checksum(first, header));
            writer.WriteLine("All three capture SHA-256 hashes: {0}", OledRead.Hash(first));
        }
        OledRead.Log("MCU 0x0203 verified from three complete independent captures.");
    }

    private static void Validate(byte[] data)
    {
        if (ReadWord(data, 0) != 0x6075)
            throw new InvalidDataException("Unexpected installed MCU length field.");
        ValidateContainer(data, 0x0203);
    }

    internal static void ValidateContainer(byte[] data, int expectedVersion)
    {
        if (data.Length != Length) throw new InvalidDataException("Expected the seven-sector MCU format.");
        int header = ReadWord(data, 0);
        if (header < 0x6004 || header > data.Length - 8)
            throw new InvalidDataException("Unexpected MCU checksum bounds in the seven-sector format.");
        int version = ContainerVersion(data);
        byte computed = Checksum(data, header);
        OledRead.Log("MCU file-layout validation: H=0x{0:X4}, version=0x{1:X4}, stored={2:X2}, computed={3:X2}",
            header, version, data[header + 5], computed);
        if (version != expectedVersion || computed != data[header + 5])
            throw new InvalidDataException("The captured MCU checksum or reported version does not match the seven-sector format.");
    }

    private static int ReadWord(byte[] data, int offset) { return (data[offset] << 8) | data[offset + 1]; }

    internal static int ContainerVersion(byte[] data) { return ReadWord(data, 0x6004); }

    private static byte Checksum(byte[] data, int header)
    {
        int sum = -4;
        for (int i = 6; i < header + 2; i++) sum -= data[i];
        return (byte)(sum & 255);
    }
}
