using System;
using System.IO;

// Fixed type-3 updater identity and version path.
internal interface IVersionTransport
{
    void Request(uint address, byte[] bytes);
    byte ReadByte(uint address);
    void Delay(int milliseconds);
}

internal sealed class VersionProtocol
{
    private const uint Status = 0x4093;
    private const uint Data = 0x4097;
    private const uint Command = 0x408C;
    private readonly IVersionTransport aux;
    private readonly bool strictStatus;
    private bool identified;

    internal VersionProtocol(IVersionTransport aux, bool strictStatus = false)
    {
        this.aux = aux;
        this.strictStatus = strictStatus;
    }

    internal void Identify() { ReadIdentity(); }

    internal byte[] ReadIdentity()
    {
        identified = false;
        byte[] selectors = { 0xF6, 0xF7, 0xF8, 0xF9, 0xFC, 0xFD, 0xFE, 0xFF };
        byte[] identity = new byte[selectors.Length];
        int sum = 0;
        for (int i = 0; i < selectors.Length; i++)
        {
            identity[i] = ReadBuildByte(0x0134, selectors[i], 0x0133, 0x0135);
            if (i < 6) sum += identity[i];
        }
        if (identity[7] != 7 || identity[6] != 0x1FC - sum)
            throw new InvalidDataException("TCON identity check failed.");
        identified = true;
        return identity;
    }

    internal int ConfigVersion()
    {
        RequireIdentity();
        byte minor = ReadRegister(0x02E2);
        return (ReadRegister(0x02E1) << 8) | minor;
    }

    internal int McuVersion()
    {
        RequireIdentity();
        byte major = ReadBuildByte(0x0134, 0xFC, 0x0133, 0x0135);
        byte minor = ReadBuildByte(0x0134, 0xFD, 0x0133, 0x0135);
        return (major << 8) | minor;
    }

    private void RequireIdentity()
    {
        if (!identified) throw new InvalidOperationException("TCON identity is required before a version query.");
    }

    private byte ReadBuildByte(ushort selectorRegister, byte selector, ushort triggerRegister, ushort dataRegister)
    {
        SubmitMailboxByte(selectorRegister, selector);
        SubmitMailboxByte(triggerRegister, 1);
        aux.Delay(10);
        return ReadRegister(dataRegister);
    }

    private byte ReadRegister(ushort register)
    {
        CommandAndWait(new byte[] { 0x0E, 0, 0, 0, (byte)(register >> 8), (byte)register, 0x81 });
        return aux.ReadByte(Data);
    }

    private void SubmitMailboxByte(ushort register, byte value)
    {
        aux.Request(Data, new byte[] { (byte)(register >> 8), (byte)register, value });
        CommandAndWait(new byte[] { 0x10, 0, 2, 0, 0, 0, 0x81 });
    }

    private void CommandAndWait(byte[] packet)
    {
        aux.Request(Command, packet);
        WaitForIdle(aux, strictStatus);
    }

    internal static void WaitForIdle(IVersionTransport aux, bool strictStatus = false)
    {
        aux.Delay(5);
        for (int attempt = 1; attempt <= 400; attempt++)
        {
            byte status = aux.ReadByte(Status);
            if (strictStatus && status > 1)
                throw new IOException("Unexpected mailbox poll status 0x" + status.ToString("X2") + ".");
            aux.Delay(5);
            if ((status & 1) == 0 && attempt < 400) return;
        }
        throw new IOException("TCON mailbox did not report idle in the updater's polling window.");
    }
}
