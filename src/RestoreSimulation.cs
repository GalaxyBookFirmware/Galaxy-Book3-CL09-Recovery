using System;
using System.IO;
using System.Linq;
using System.Text;

// In-memory model. No IGCL, native calls, subprocesses, or flash output.
internal sealed class RestoreSimulation
{
    internal const int Sector = 4096;
    internal const int Page = 256;
    private readonly byte[] backup;
    private readonly byte[] mcu;
    private readonly byte[] image;
    private readonly string approval;
    private readonly int version;

    internal static RestoreSimulation Load(string configDirectory, string mcuDirectory, string candidate)
    {
        return new RestoreSimulation(
            LoadMatching(configDirectory, "capture-", Config.DumpLength),
            LoadMatching(mcuDirectory, "mcu-capture-", McuExtraction.Length),
            ReadExact(candidate, Config.DumpLength));
    }

    internal static byte[] LoadMatching(string directory, string prefix, int size)
    {
        byte[] first = ReadExact(Path.Combine(directory, prefix + "1.bin"), size);
        for (int i = 2; i <= 3; i++)
            if (!first.SequenceEqual(ReadExact(Path.Combine(directory, prefix + i + ".bin"), size)))
                throw new InvalidDataException("Backup reads do not agree in " + directory + ".");
        return first;
    }

    internal static byte[] ReadExact(string file, int length)
    {
        using (var reader = new BinaryReader(File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)))
        {
            byte[] result = reader.ReadBytes(length);
            if (result.Length != length || reader.BaseStream.ReadByte() != -1)
                throw new InvalidDataException("Unexpected image length in " + file + ".");
            return result;
        }
    }

    internal RestoreSimulation(byte[] backup, byte[] mcu, byte[] image)
    {
        if (backup.Length != Config.DumpLength || image.Length != Config.DumpLength)
            throw new InvalidDataException("Backup and candidate must each cover exactly the two configuration sectors.");
        var previous = new Config("target backup", backup, ".bin");
        var candidate = new Config("candidate", image, ".bin");
        if (!previous.Valid || !candidate.Valid || candidate.Version == 0 || candidate.Version == 0xFFFF)
            throw new InvalidDataException("Expected valid target and candidate configuration images.");
        previous.ReadPrimaryEdid();
        candidate.ReadPrimaryEdid();
        McuExtraction.ValidateContainer(mcu, 0x0203);
        if (!previous.Tail.SequenceEqual(candidate.Tail))
            throw new InvalidDataException("Candidate must preserve the backed-up tail bytes.");
        this.backup = (byte[])backup.Clone();
        this.mcu = (byte[])mcu.Clone();
        this.image = (byte[])image.Clone();
        version = candidate.Version;
        approval = "SIMULATE-SDC4184-" + OledRead.Hash(Encoding.ASCII.GetBytes(
            OledRead.Hash(this.backup) + OledRead.Hash(this.mcu) + OledRead.Hash(this.image)));
    }

    internal void Describe(TextWriter output)
    {
        output.WriteLine("Offline SDC4184 simulation plan. Candidate configuration version 0x{0:X4}.", version);
        output.WriteLine("Backup config SHA-256 {0}", OledRead.Hash(backup));
        output.WriteLine("Backup MCU SHA-256 {0}", OledRead.Hash(mcu));
        output.WriteLine("Candidate whole-sector SHA-256 {0}", OledRead.Hash(image));
        output.WriteLine("Review the inputs, then pass this token to approve only the simulation:");
        output.WriteLine(approval);
    }

    internal enum Failure
    {
        None, EnterMode, Unlock, Erase, Program, Readback, Verification, RestoreProtection, Reset,
        PostResetReadback, PostResetVerification
    }

    internal string Approval { get { return approval; } }

    internal void Run(string suppliedApproval, TextWriter log, Failure fault = Failure.None)
    {
        if (!string.Equals(suppliedApproval, approval, StringComparison.Ordinal))
            throw new InvalidOperationException("Explicit approval for these exact simulation inputs is required.");
        var flash = new ConfigurationFlash(backup, mcu);
        bool unlocked = false;
        try
        {
            FailAt(fault, Failure.EnterMode);
            flash.EnterRework();
            log.WriteLine("Simulated rework entry.");
            FailAt(fault, Failure.Unlock);
            flash.SetProtection(false);
            unlocked = true;
            log.WriteLine("Simulated configuration protection removed.");
            for (int address = 0; address < Config.DumpLength; address += Sector)
            {
                if (address == Sector) FailAt(fault, Failure.Erase);
                flash.Erase(address);
                log.WriteLine("Erased simulated sector 0x{0:X4}.", address);
            }
            for (int address = 0; address < Config.DumpLength; address += Page)
            {
                if (address == Sector) FailAt(fault, Failure.Program);
                flash.Program(address, image.Skip(address).Take(Page).ToArray());
                log.WriteLine("Programmed simulated page 0x{0:X4}.", address);
            }
            FailAt(fault, Failure.Readback);
            byte[] immediate = flash.Readback();
            if (fault == Failure.Verification) immediate[immediate.Length - 1] ^= 1;
            Verify(immediate, flash);
        }
        finally
        {
            if (unlocked)
            {
                FailAt(fault, Failure.RestoreProtection);
                flash.SetProtection(true);
                log.WriteLine("Restored simulated configuration protection.");
            }
        }
        FailAt(fault, Failure.Reset);
        flash.Reset();
        log.WriteLine("Simulated reset.");
        FailAt(fault, Failure.PostResetReadback);
        byte[] afterReset = flash.Readback();
        if (fault == Failure.PostResetVerification) afterReset[0] ^= 1;
        Verify(afterReset, flash);
        if (flash.BootVersion != version) throw new InvalidDataException("Simulated boot configuration version disagrees.");
        log.WriteLine("PASS. Full configuration matched before and after simulated reset. The MCU baseline matched.");
    }

    private void Verify(byte[] readback, ConfigurationFlash flash)
    {
        if (!image.SequenceEqual(readback) || !flash.McuMatches(mcu))
            throw new InvalidDataException("Full readback disagrees with the approved image or MCU backup.");
    }

    private static void FailAt(Failure fault, Failure here)
    {
        if (fault == here) throw new IOException("Simulated failure at " + here + ".");
    }

    internal sealed class ConfigurationFlash
    {
        private readonly byte[] storage;
        private readonly byte[] immutableMcu;
        private bool protectedState = true;
        private bool inRework;
        internal int BootVersion { get; private set; }

        internal ConfigurationFlash(byte[] backup, byte[] mcu)
        {
            storage = (byte[])backup.Clone();
            immutableMcu = (byte[])mcu.Clone();
        }

        internal void EnterRework() { inRework = true; }

        internal void SetProtection(bool enabled)
        {
            if (!inRework) throw new InvalidOperationException("Simulated protection changes require rework mode.");
            protectedState = enabled;
        }

        internal void Reset()
        {
            if (!protectedState) throw new InvalidOperationException("Simulated reset requires restored protection.");
            inRework = false;
            BootVersion = (storage[Config.VersionOffset] << 8) | storage[Config.VersionOffset + 1];
        }

        private void RequireWritable(int address, int size)
        {
            if (!inRework || protectedState || address < 0 || (address % size) != 0 || address > Config.DumpLength - size)
                throw new InvalidOperationException("Simulated write outside the unlocked configuration region.");
        }

        internal void Erase(int address)
        {
            RequireWritable(address, Sector);
            for (int i = address; i < address + Sector; i++) storage[i] = 0xFF;
        }

        internal void Program(int address, byte[] bytes)
        {
            RequireWritable(address, Page);
            if (bytes.Length != Page) throw new ArgumentException("Expected one full simulated page.");
            for (int i = 0; i < Page; i++)
                if ((storage[address + i] & bytes[i]) != bytes[i])
                    throw new InvalidOperationException("Simulated program attempted a 0-to-1 bit transition.");
            bytes.CopyTo(storage, address);
        }

        internal byte[] Readback() { return (byte[])storage.Clone(); }
        internal bool McuMatches(byte[] expected) { return immutableMcu.SequenceEqual(expected); }
    }
}
