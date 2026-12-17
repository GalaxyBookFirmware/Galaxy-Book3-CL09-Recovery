using System;
using System.Globalization;
using System.IO;
using System.Linq;

internal sealed class PanelVersions
{
    internal readonly int Mcu;
    internal readonly int Configuration;
    private readonly byte[] identity;

    internal PanelVersions(int mcu, int configuration, byte[] identity = null)
    {
        Mcu = mcu;
        Configuration = configuration;
        this.identity = identity;
    }

    internal static int Parse(string value)
    {
        int version;
        if (value.Length != 4 || !int.TryParse(value, NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture, out version) || version == 0 || version == 0xFFFF)
            throw new ArgumentException("Expected a four-digit observed hex version, for example 0203.");
        return version;
    }

    internal static PanelVersions FromObservation(string mcu, string configuration, string bytes)
    {
        var identity = bytes.Split('-');
        if (identity.Length != 8 || identity.Any(value => value.Length != 2 || !value.All(Uri.IsHexDigit)))
            throw new ArgumentException("Use the eight-byte dashed TCON identity printed by donor-versions.");
        return new PanelVersions(Parse(mcu), Parse(configuration),
            identity.Select(value => Convert.ToByte(value, 16)).ToArray());
    }

    internal void RequireMatch(PanelVersions other)
    {
        if (Mcu != other.Mcu || Configuration != other.Configuration ||
            (identity != null && !identity.SequenceEqual(other.identity ?? new byte[0])))
            throw new InvalidDataException("TCON identity or versions changed or differ from the reviewed observation.");
    }

    public override string ToString()
    {
        return string.Format("MCU 0x{0:X4}, CFG 0x{1:X4}, TCON bytes {2}", Mcu, Configuration,
            identity == null ? "(unspecified)" : BitConverter.ToString(identity));
    }
}

internal static class DonorCapture
{
    internal const string ReviewFlag = "--reviewed-type3-layout";
    private const int Passes = 3;
    private const int Page = PageZeroExperiment.PageLength;

    internal delegate PanelVersions Session(PanelVersions expected, Action<IConfigPageTransport> read, int[] order);

    internal static void Run(string output, PanelVersions expected, Session session)
    {
        output = Path.GetFullPath(output);
        if (Directory.Exists(output)) throw new IOException("The donor capture directory already exists.");
        Directory.CreateDirectory(output);
        using (Create(Path.Combine(output, "attempt.marker")))
        {
            // A competing run may create the directory first. Claim it before issuing any AUX.
        }
        byte[] baselineConfig = null;
        byte[] baselineMcu = null;
        for (int pass = 1; pass <= Passes; pass++)
        {
            OledRead.Log("Donor pass {0}/{1}, new IGCL session", pass, Passes);
            byte[] configuration = null;
            byte[] mcu = null;
            PanelVersions observed = session(expected, aux =>
            {
                configuration = ReadRegion(aux, output, "config", pass, 0, Config.DumpLength, baselineConfig);
                var parsed = new Config("donor configuration", configuration, ".bin");
                if (!parsed.Valid || parsed.Version != expected.Configuration)
                    throw new InvalidDataException("Raw config saved. The historical format or reported CFG version did not match.");
                mcu = ReadRegion(aux, output, "mcu", pass, McuExtraction.Base, McuExtraction.Length, baselineMcu);
                McuExtraction.ValidateContainer(mcu, expected.Mcu);
            }, PageZeroExperiment.KnownFlashPageOrder());
            expected.RequireMatch(observed);
            baselineConfig = configuration;
            baselineMcu = mcu;
        }
        var verified = new Config("donor configuration", baselineConfig, ".bin");
        byte[] edid = verified.ReadPrimaryEdid();
        if (Config.EdidProduct(edid) != "SDC4187")
            throw new InvalidDataException("Three raw reads saved. Embedded primary EDID differs from the active SDC4187 target.");
        byte[] vector = Config.Encode(verified.Payload);
        Save(Path.Combine(output, "captured-configuration.vec"), vector);
        string[] summary = {
            "SDC4187. Three fresh IGCL sessions and pre/post identity and version checks.",
            expected.ToString(),
            "config-pass-{1,2,3}.bin [0x0000,0x2000) SHA-256 " + OledRead.Hash(baselineConfig),
            "mcu-pass-{1,2,3}.bin [0x4000,0xB000) SHA-256 " + OledRead.Hash(baselineMcu),
            "Primary EDID SDC4187 SHA-256 " + OledRead.Hash(edid),
            "captured-configuration.vec SHA-256 " + OledRead.Hash(vector),
            "Config tail SHA-256 " + OledRead.Hash(verified.Tail),
            "Historical layout validated. Physical assembly, transplant compatibility and coverage beyond these regions are unresolved."
        };
        using (var report = new StreamWriter(Create(Path.Combine(output, "capture-verified.txt"))))
            foreach (string line in summary) report.WriteLine(line);
        foreach (string line in summary) Console.WriteLine(line);
    }

    private static byte[] ReadRegion(IConfigPageTransport aux, string output, string name, int pass,
        int start, int length, byte[] baseline)
    {
        var capture = new byte[length];
        string filename = Path.Combine(output, name + "-pass-" + pass + ".bin");
        using (FileStream file = Create(filename))
        {
            for (int offset = 0; offset < length; offset += Page)
            {
                byte[] page = PageZeroExperiment.ReadPage(aux, start + offset);
                file.Write(page, 0, page.Length);
                page.CopyTo(capture, offset);
                if (baseline == null) continue;
                for (int i = offset; i < offset + Page; i++)
                    if (capture[i] != baseline[i])
                        throw new InvalidDataException(string.Format("Donor pass {0} differs at flash 0x{1:X4}.", pass, start + i));
            }
        }
        OledRead.Log("{0} pass {1}, {2} bytes, SHA-256 {3}", name, pass, capture.Length, OledRead.Hash(capture));
        return capture;
    }

    private static FileStream Create(string path)
    {
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
    }

    private static void Save(string path, byte[] bytes)
    {
        using (FileStream file = Create(path)) file.Write(bytes, 0, bytes.Length);
    }
}
