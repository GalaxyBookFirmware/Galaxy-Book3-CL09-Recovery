using System;
using System.IO;
using System.Linq;

internal interface IConfigPageTransport : IVersionTransport
{
    void SubmitConfigPage(int pageAddress);
    byte[] ReadNextPageChunk();
}

internal static class PageZeroExperiment
{
    internal const int PageLength = 256;
    internal const int ChunkLength = 16;
    internal const string ReferenceHash = "d9c20886ffe5ad4c89107607d6532a7f18978b01209a573ae8e3f198e97463e9";

    internal static int[] KnownFlashPageOrder()
    {
        return Enumerable.Range(0, Config.DumpLength / PageLength).Select(i => i * PageLength)
            .Concat(Enumerable.Range(0, McuExtraction.Length / PageLength)
                .Select(i => McuExtraction.Base + i * PageLength)).ToArray();
    }

    internal static void Run(IConfigPageTransport aux, Stream output, byte[] referencePage)
    {
        if (referencePage.Length != PageLength)
            throw new ArgumentException("A complete reference page is required.");
        var page = ReadPage(aux, 0);
        output.Write(page, 0, page.Length);
        output.Flush();
        OledRead.Log("Saved page 0 bytes={0}, SHA-256 {1}", page.Length, OledRead.Hash(page));
        OledRead.Log("Capture prefix {0}", BitConverter.ToString(page, 0, ChunkLength));
        OledRead.Log("Reference page SHA-256 {0}", OledRead.Hash(referencePage));
        int differences = Enumerable.Range(0, page.Length).Count(i => page[i] != referencePage[i]);
        OledRead.Log("CL02 010B page 0 comparison: {0}/{1} bytes differ", differences, page.Length);
        if (differences != 0)
        {
            for (int i = 0; i < page.Length; i++)
                if (page[i] != referencePage[i])
                    OledRead.Log("Page offset 0x{0:X2}: captured={1:X2} reference={2:X2}", i, page[i], referencePage[i]);
            throw new InvalidDataException("Capture differs from the reference. The returned bytes were saved.");
        }
    }

    internal static byte[] ReadPage(IConfigPageTransport aux, int address)
    {
        byte status = aux.ReadByte(0x4093);
        if (status != 0)
            throw new IOException("Unexpected preflight mailbox status 0x" + status.ToString("X2") + ". The page command was not sent.");

        aux.SubmitConfigPage(address);
        VersionProtocol.WaitForIdle(aux, true);
        var page = new byte[PageLength];
        for (int offset = 0; offset < page.Length; offset += ChunkLength)
        {
            byte[] chunk = aux.ReadNextPageChunk();
            if (chunk.Length != ChunkLength) throw new IOException("Unexpected page chunk length.");
            chunk.CopyTo(page, offset);
            aux.Delay(0);
        }
        return page;
    }
}
