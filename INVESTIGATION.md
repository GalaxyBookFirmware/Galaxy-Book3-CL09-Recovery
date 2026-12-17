# How a Book4 OLED configuration brought the Book3 back

On December 16, 2026, a Galaxy Book3 Pro 360 finished the repair with a normal picture. The key decision came about twenty minutes earlier, when Windows still identified the panel as SDC4184. Three independent reads already showed the right bytes on the panel. A second write would have repeated the riskiest part of the repair without explaining what Windows was showing.

## How the Windows Registry revealed the panel’s earlier identity

After Samsung Update ran, the picture on the Galaxy Book3 Pro 360 (NP960QFG-KA1US) developed a fault. Windows reported SDC4184, the identity expected for the factory CL02 screen. A diagnostic tool reading the active monitor ID would have given us little reason to question that result.

**The breakthrough was an older monitor entry in the Windows Registry.** Windows had preserved the display identification data (EDID) for SDC4187 under the same internal display connector UID. Decoding the saved panel descriptor gave us the exact model to investigate.

| Evidence from the Book3 | Windows ID | Panel descriptor |
| --- | --- | --- |
| Earlier EDID cached in the registry | SDC4187 | ATNA60CL09-0 |
| Active EDID after Samsung Update | SDC4184 | ATNA60CL02-0 |
| Active EDID after recovery and restart | SDC4187 | ATNA60CL09-0 |

Why would the same screen report two different models? The panel stores its EDID inside the writable configuration. Samsung’s CL02 configuration carried its own identification data. Once the panel used that configuration, it described itself to Windows as a CL02. The update had changed the very evidence we would normally use to identify the hardware.

A connector can serve different screens over a laptop’s lifetime, so the shared UID alone could not prove which panel was installed. The repair history supplied the missing context. A previous repair had fitted a Galaxy Book4 Pro 360 screen, and the cached CL09 descriptor matched that replacement. The monitor record was separate from the updater’s WriteVersionRegistryKey() log entry, which concerned software version tracking.

That evidence pointed us toward a working Galaxy Book4 Pro 360 as a donor. Its embedded EDID matched the earlier Book3 registry record byte for byte. Both had the same SHA-256 digest, shown below. The match corroborated the panel identification, but the registry held only the identification data. We still needed the donor to recover the complete configuration.

    3467798781726f6d82bf22251ac992d35dfb70965dce68456ea16f055cb7089f

## Why Samsung's updater accepted the wrong panel configuration

**The root cause was a missing panel-family compatibility check in the update path used here.** Samsung supplied a CL02 configuration for the Book3 platform. The installed CL09 controller answered the version queries, and the updater went ahead with the CL02 write. The fault appeared after that write and cleared when we restored CL09 configuration while keeping the same MCU.

### The package had already selected CL02

Samsung's cached catalog lists ORCA-11765P01 as NT960Q 16 INT OLED FW Update10. Its config_input.txt fixes the configuration filename and version before the live version query. Here is the relevant package entry.

```text
ANA38407
ToolsTgl
FwUpdater_v1p6_407_CAPI.exe /cfg /f A60CL02_ANA38407_EEP_230719_EEPVER_010Bh.vec
FwUpdater_v1p6_407_CAPI.exe /cfg /version
cfg_version.int
0x010B
```

The following excerpts come from the December 10 OledLog.log. Each block preserves consecutive lines. The first records a Samsung manufacturer check and the two packaged versions. It does not establish how Samsung Update selected the package upstream. The catalog supports a platform association. Whether a serial number influenced delivery remains unknown.

```text
Start OLED FW update app @ 2026-12-10 08:44:28
Tool version: 1.0.0.21(U)
CheckSmBios()
  t1.manufacturer: SAMSUNG ELECTRONICS CO., LTD.
Show user message
  user response: IDOK
GetFwFileVersion, 0x106
GetFwFileVersion, 0x10B
```

### A higher version could belong to a different panel

The wrapper compared each available version numerically with the installed version. The MCU query returned 0x203, higher than the offered 0x106, so the updater skipped the MCU.

```text
  GetVerCmd: C:\WINDOWS\SystemTemp\UpdateDownload\ORCA-11765P01\\ToolsTgl\FwUpdater_v1p6_407_CAPI.exe /fw /version
  WaitForSingleObject Status (0x0)
  Tool return code: 0x0
  GetFwVersion: 0
  verSystem: 0x203
CheckFirmware() - 1, error code: 0x0
Already up-to-date
```

The configuration query returned 0x102. The offered 0x10B was higher, but it belonged to CL02. The command immediately after UpdateFirmware() names the incompatible file. Both the worker and wrapper reported success.

```text
  GetVerCmd: C:\WINDOWS\SystemTemp\UpdateDownload\ORCA-11765P01\\ToolsTgl\FwUpdater_v1p6_407_CAPI.exe /cfg /version
  WaitForSingleObject Status (0x0)
  Tool return code: 0x0
  GetFwVersion: 0
  verSystem: 0x102
CheckFirmware() - 0, error code: 0x0
UpdateFirmware()
  UpdateCmd: C:\WINDOWS\SystemTemp\UpdateDownload\ORCA-11765P01\\ToolsTgl\FwUpdater_v1p6_407_CAPI.exe /cfg /f A60CL02_ANA38407_EEP_230719_EEPVER_010Bh.vec
  WaitForSingleObject Status (0x0)
  Tool return code: 0x0
  updateResult: 0, with error code: 0x0
WriteVersionRegistryKey()
goUpdate(1): res: 1 fwStatus: 0, updateResult: 0, errorCode: 0x00000000
```

### What the checks missed

The log establishes which file ran and what the updater reported. The separate code review explains why the mismatch passed. In this wrapper version, the unsigned comparison at relative address 0x95DB sets the update flag when the packaged value is greater. The native Anapass worker uses the first output on the first adapter. Its controller check at 0x4AA0 validates communication and a response checksum. It does not compare the Windows EDID product ID against the vector or distinguish CL02, CL03 and CL09. A compatible controller could therefore accept data for the wrong display.

A safer updater would verify the installed panel family against the proposed configuration before comparing versions and stop if it could not establish a match. An independent hardware identifier matters because the configuration itself can overwrite the EDID. The post-update SDC4184 identity illustrates why a later EDID check alone could reinforce the original mistake.

### Confirming the write independently

We checked the log against the hardware. A 256-byte sample at offset 0x1300 matched CL02 at every position and differed from both CL03 references at six positions. Three full 8,192-byte reads agreed. All 7,576 payload bytes matched the packaged CL02 file, all four checksums passed and the remaining 616 bytes were FF. The fault was consistent with an intact configuration intended for another panel. [ConfigExtraction.cs](src/ConfigExtraction.cs) contains the comparison logic.

## Finding a credible replacement

The old version number and cached EDID told us what had been there, but we had no full backup from before the update. We searched Samsung packages and compared six historical CL03 revisions with CL02. Even after excluding version and checksum fields, 86 positions varied within CL03. Twelve others were stable across the available CL03 data and differed on CL02. One historical sample was missing its first 128 bytes.

That comparison showed why editing a version or transplanting just the EDID would leave too much unknown. We could make Windows display a familiar name without knowing whether the remaining settings suited the glass.

A working Galaxy Book4 Pro 360 (960QGK) supplied the missing reference. The [Book4 extraction tool](extraction/README.md) read each region three times and checked the embedded EDID against the active display before and after capture. We kept the [full CL09 capture](donor/CL09_0102.bin) and the [0102 vector](donor/CL09_0102.vec) used by the vendor tool. The full capture gave us an independent expectation for both sectors after programming. The Book3 retained its own MCU 0203. We cannot tell whether the lost original configuration contained different unit-specific calibration.

## One write and two different answers

Before writing, the launcher checked the Book3 baseline three times. It also checked Intel display routing because the vendor worker uses its first output. The launcher recorded the attempt and ran the configuration worker once. The worker exited successfully at 21:09:57, but we still needed to check what it had stored and what the panel was using.

| Local time | Stored configuration | MCU region | Runtime CFG | Windows |
| --- | --- | --- | --- | --- |
| Before the write | 3/3 matched CL02 | 3/3 original | 010B | SDC4184 |
| 21:10:19 | 3/3 matched CL09 | 3/3 original | 010B | SDC4184 |
| 21:33:11, after restart | 3/3 matched CL09 | 3/3 original | 0102 | SDC4187 |

Each configuration comparison covered 8,192 bytes. Each MCU comparison covered 28,672 bytes. The reference hashes are in [Book3Restore.cs](src/Book3Restore.cs). The raw logs and machine-specific captures remain outside this package.

At 21:10 the stored contents had already changed. We preserved the results and stopped writing. After the planned restart, a read-only check found the same stored data, the expected runtime version and six matching Windows EDID captures. The owner confirmed the picture looked normal. That visual check answered the original question in a way a version number alone never could.

This case establishes a working result on one transplant. It leaves the precise setting responsible for the fault and the long-term calibration match unresolved. See the [release notes and safety limits](README.md) before considering any hardware work.
