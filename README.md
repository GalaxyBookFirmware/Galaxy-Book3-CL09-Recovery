# Galaxy Book3 Pro 360 screen fault after Samsung Update

Did your Galaxy Book3 Pro 360 develop a display fault after a Samsung OLED update? **If the screen was previously replaced with a Galaxy Book4 Pro 360 display, the update may have written the wrong settings to it.**

The Book3 Pro 360 model tested here normally uses a **CL02** screen. Samsung's updater wrote CL02 settings to a **CL09** replacement. Restoring the CL09 settings brought the picture back to normal.

**The fix is already in the package.** If your laptop matches the case below, use `restore\RESTORE-0102.cmd` on the affected Book3. You don’t need a Book4. There’s no firmware to extract or download and no code to compile. Skip the `extraction` and `donor` folders.

## Is this the right fix for my screen?

Check these three things **before running anything**.

| Check | What matched in the successful repair |
| --- | --- |
| Laptop | Samsung Galaxy Book3 Pro 360, model **NP960QFG-KA1US** |
| Replacement screen | Galaxy Book4 Pro 360 OLED **ATNA60CL09-0 (CL09)**, confirmed by the panel label or repair records |
| Timing | The replacement worked until Samsung Update installed the OLED update. In this case the update log named package `ORCA-11765P01` and a file starting with `A60CL02_`. |

**Stop if you have the original ATNA60CL02-0 (CL02), a different model, or an uncertain repair history.** Never run the restore on a Book4. If you don't know which screen the repair shop installed, ask for the part number.

**Windows can show the wrong screen model after this update.** The update also overwrote the screen's identification data. Our CL09 began reporting `SDC4184` (CL02). An older Windows Registry entry still showed `SDC4187` (CL09) on the same connector. That was a clue, but neither ID alone proves which screen is installed. [See the registry evidence and Samsung update log](INVESTIGATION.md).

> **One successful repair.** A failed write can leave the screen inaccessible. There is no tested rollback. The launcher checks the existing panel data, Intel graphics adapter and Windows display connection against the repaired machine. It can reject another laptop of the same model. It cannot check the physical label. If a check fails, stop and leave the safeguards in place.

## How to restore the CL09 settings

### 1. Prepare the affected Book3

- Unzip the whole package **once** to a short folder on the internal drive, such as `C:\Book3`. Use one copy. Read the [operator notes](restore/READ-ME.txt).
- Save your work. Close Samsung Update and other display utilities. Wait until no restart is pending.
- Plug in AC power and have at least 30% battery. Keep the lid open, the internal screen active and an HDMI monitor connected. Use the laptop directly. Close Remote Desktop.
- Open PowerShell in the folder containing this README. Run the command below. **Stop if it fails or the result differs from the SHA-256 value shown.**

```powershell
(Get-FileHash -Algorithm SHA256 .\restore\PanelRestore.exe).Hash
```

```text
5D7DC6762DB6F2FAA5606EEDF8B747C8589D34F17DD5B10046BB8E852497F6B8
```

### 2. Run the restore once

**This starts a real write as soon as the checks pass. There is no second prompt.** Never use it to test compatibility.

1. In File Explorer, open the `restore` folder.
2. Right-click **`RESTORE-0102.cmd`** and choose **Run as administrator**.
3. Wait for the command window to pause. The launcher reads the current data three times, checks for an exact match, writes the included CL09 configuration and checks the result. Do not close the tools, lock the laptop, let it sleep, disconnect anything, change displays or restart during this process.

### 3. Check the result before restarting

Keep AC connected. Save the entire `restore\Result-*` folder and read its `STATUS.txt`. Keep it private because it can contain local paths and device details.

| What you see | What to do |
| --- | --- |
| An error, warning, stall, black screen, missing results or incomplete checks | **Stop.** Keep power connected. Do not force a reset or retry. Seek qualified repair help with the saved results. |
| `CL09 contents confirmed, runtime or Windows identity still old` | **Do not flash again.** The new settings are stored, but the panel or Windows still reports the old identity. Save and review the results before deciding on a restart. |
| `Verified CL09 0102 contents and active identity` | Check the picture. If it looks normal and there are no warnings, the repair is complete. If the fault remains, seek help. |

On the repaired Book3, all three reads matched the new settings, but Windows still showed the old identity. After reviewing those results, we performed a planned restart. The picture returned to normal.

**After a planned restart following successful verification**, right-click `restore\VERIFY-AFTER.cmd` and choose **Run as administrator**. This read-only check should report Windows `SDC4187` and configuration `0102`. Save the new results. Never use this check as a retry after a failed write.

Never delete `Book3-0102.attempt`, switch to another copy to repeat a write, or launch the vendor tool directly.

## Optional technical references

<details>
<summary>What the restore checks and changes</summary>

The launcher embeds the [CL09 configuration](donor/CL09_0102.bin) and [vendor vector](donor/CL09_0102.vec) captured from a working Galaxy Book4 Pro 360 (960QGK). These may include calibration specific to that screen. The launcher accepts no replacement files.

| Tested state | Controller firmware (MCU) | Panel configuration (CFG) | Windows display ID |
| --- | --- | --- | --- |
| Before the Samsung update | 0203 | CL09 0102 | SDC4187 |
| After the faulty update | 0203 | CL02 010B | SDC4184 |
| After recovery and restart | 0203 | CL09 0102 | SDC4187 |

Controller bytes were `07-E7-06-1D-02-03-E6-07`. The [launcher](src/Book3Restore.cs) checks Intel output 0 and records the attempt. The Anapass worker selects its own first output and rewrites both configuration sectors. After a zero exit, the launcher compares all 8,192 configuration bytes and 28,672 MCU bytes three times. The MCU stayed unchanged. Matching bytes cannot verify hardware protection state.

</details>

<details>
<summary>Optional Book4 Pro 360 extraction tool</summary>

The [extraction guide](extraction/README.md) is for capturing data from a working Book4 Pro 360 donor. This is independent of the Book3 fix. The reader captures two regions, not a full flash backup. The [reader source](extraction/UsbReader.cs) builds separately with `Build-Reader.ps1`.

</details>

<details>
<summary>Build and test the code offline</summary>

Use x64 Windows with Windows PowerShell 5.1 and .NET Framework 4.8 including the Framework64 C# compiler. PowerShell 7 lacks the reflection-only loading API used here. From the extracted project directory run

    powershell.exe -NoProfile -File .\Build.ps1 -Test

The build verifies the bundled release executable, extracts six embedded resources and checks both donor files. Keep the original executable in place. The release executable supplies the reference images, vendor updater and ControlLib DLL. The compiler selects Book3Restore as the entry point. Historical analysis routines in OledRead and related sources reference external Samsung archives and lab reports that are outside the release. Compilation and the offline tests need none of those files.

Omit -Test to compile only. With -Test the script runs the review executable in test mode with synthetic output records, checks resource integrity and replays simulated reads. Expect a PASS message. No administrator rights or Samsung hardware are needed for this test.

**Review.exe contains live write code.** Keep it separate from the release launcher. The hardware checks in Book3Restore.Binding include the original Intel adapter and Windows monitor instance path. Another installation can compile and pass offline tests yet fail those checks even on the same laptop model. Treat a mismatch as a stop condition. Never substitute another instance path to force a match.

</details>

[SHA-256 file hashes](SHA256SUMS.txt) · Unofficial community repair. No redistribution license is supplied for third-party components.
