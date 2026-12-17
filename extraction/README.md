# Galaxy Book4 Pro 360 OLED extraction guide

Use this folder only on a working Galaxy Book4 Pro 360 donor with a confirmed ATNA60CL09-0 panel and active SDC4187 identity. The recorded donor was a 960QGK. This reader will reject the affected Book3 reporting SDC4184. Never run the Book3 restore launcher on the donor.

The reader sends Intel display and controller mailbox requests. It has no flash erase or programming step. It captures two regions, not a full flash image. A successful capture does not establish that another panel can use it.

## Prepare the donor

1. Copy only the entire extraction folder to a writable USB drive. Keep Reader.exe, Collect.ps1 and START.cmd together. Use a local x64 Windows session. Plug in AC, open the lid, keep the internal screen awake and disconnect external displays and docks. Close Samsung Update and other display tools.
2. Confirm the panel from its label or repair records. Record the laptop model, panel suffix and any known revision. The Windows monitor ID can change with the programmed configuration.
3. Right-click START.cmd and choose **Run as administrator**. The launcher checks the reader hash and the signature on the installed Intel System32/ControlLib.dll. Never copy in the Book3 DLL. The reader checks the active EDID, display routing and whether Intel reports panel self refresh disabled. If any check fails, preserve the results and stop.

## Two prompts

Press Enter alone at either prompt to stop. The launcher reports an incomplete capture in that case. Keep the results even if you stop.

1. Type **MAILBOX** only after confirming that this driver and panel support the type-3 mailbox. This queries controller identity and versions. A matching monitor ID alone is insufficient.
2. Compare the response with the recorded donor below. Confirm the memory ranges for this controller before typing **CAPTURE**. Stop on any difference or uncertainty. These checks require operator judgment.
3. Leave the display awake and USB drive connected until the launcher pauses. Do not force a retry after a failure.

The successful donor reported MCU 0203, CFG 0102 and TCON bytes 07-E7-06-1D-02-03-E6-07.

## Check the saved files

Open Results-*/status.txt beside the launcher. Look for **SUCCESS - verified three reads and Windows EDID match.** This includes comparison of the active EDID before and after capture with the embedded primary EDID. A capture report by itself is insufficient.

| File under capture/ | Contents |
| --- | --- |
| config-pass-1.bin through config-pass-3.bin | Three 8,192-byte configuration reads, 0x0000 through 0x1FFF |
| mcu-pass-1.bin through mcu-pass-3.bin | Three 28,672-byte MCU reads, 0x4000 through 0xAFFF |
| captured-configuration.vec | Configuration in the vendor vector format |
| capture-verified.txt | Region hashes and controller observations |

Keep the entire Results-* directory including SHA256.txt, logs and partial reads. Keep it private because it includes system and display identifiers. Safely eject the drive. The Book3 launcher uses pinned resources and will not import your capture.

## Offline check

From this folder run the following without elevation to check the bundled reader hash and startup only.

    powershell.exe -NoProfile -File .\Collect.ps1 -CheckOnly

From the full project root, Build-Reader.ps1 compiles a separate review copy using Windows PowerShell 5.1 and the x64 .NET Framework 4.8 compiler. Leave the original Reader.exe in place.
