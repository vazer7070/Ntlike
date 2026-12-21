# Fact-check of dism.md

- **Reviewed:** `/home/user/research-out/dism.md` (1222 lines, dated 2026-12-21). Review date: 2026-12-21.
- **Method:** I tried to refute the claims NTLike will hard-code:
  - command syntax and option validity;
  - verbatim output used for parsing;
  - error codes;
  - registry and file paths;
  - ordering;
  - version-specific behaviour.
- **Evidence:** read-only local clones under `/home/user/research-src/`, plus WebSearch summaries.
- **Limits:**
  - learn.microsoft.com and support.microsoft.com are blocked by the proxy.
  - `add_repo` was refused ("no access") for MicrosoftDocs/windows-powershell-docs, MicrosoftDocs/commercialization-public and MicrosoftDocs/windows-itpro-docs, and their raw files return 404.
  - So the DISM, oscdimg and Dynamic Update reference pages were seen only as search summaries (WS). WS facts are at most Medium.
- **Memory:** no user memory was read or used.

**Source keys.** Keys match dism.md. Local roots:

| Key | Path |
|---|---|
| SA | `/home/user/research-src/supportarticles-docs/support/` (ca02201) |
| IOT | `/home/user/research-src/windows-iot-public/windows-iot/iot-enterprise/Deployment/Media-Refresh.md` (5328b8f) |
| SB | `/home/user/research-src/secureboot_objects/scripts/windows/Make2023BootableMedia.ps1` |
| SDK | `/home/user/research-src/sdk-api/sdk-api-src/content/` (656e965) |
| W32 | `/home/user/research-src/win32/desktop-src/Debug/` |
| DAPI | `/home/user/research-src/manageddism/dismapi.h` |
| W10UI | `/home/user/research-src/batutil/W10UI/W10UI.cmd` and `README.md` (aeb3d99) |
| T11 | `/home/user/research-src/tiny11builder/` (38f7ab6) |
| DT | `/home/user/research-src/dismtools/` |
| CHEF | `/home/user/research-src/chef/lib/chef/resource/windows_feature_dism.rb` |
| BUW | `/home/user/research-src/build-unattendedwindows11iso/Build-UnattendedWindows11ISO.ps1` |
| WS | WebSearch result summaries (the page itself was not fetched) |

**Confidence:**
- **High:** read in a local Microsoft doc, script or header, or checked by arithmetic.
- **Medium:** a WS summary of an official page, or one maintained third-party implementation.
- **Low:** a forum or third-party claim, or memory.

---

## Corrections (must fix)

### 1. `/Get-PackageInfo /PackagePath:<cab|msu>` (dism.md:275)
- **Why it is wrong:** Microsoft's inventory documentation says: "You can't use this command to obtain package information for .msu files." The Get-WindowsPackage reference has the same restriction. Passing an .msu fails.
- **Correct fact:** `/PackagePath:` takes a `.cab`, or a folder holding an expanded .cab. `/PackageName:` takes an installed package identity. To inspect an .msu, either extract its inner .cab first (see item 2), or install it and read `/Get-Packages`.
- **Source:** WS summaries of "Take Inventory of an Image or Component Using DISM" and Get-WindowsPackage.
- **Confidence:** Medium (official wording seen through search; the page was not read in full).

### 2. Extracting from an MSU with expand.exe (dism.md:281; step B3 at dism.md:1084)
- **Claims:**
  - "The expansion uses `expand.exe -f:*Windows*.cab` and `-f:SSU-*<arch>*.cab` (W10UI.cmd:1112-1141)".
  - "extract only the SSU: `expand.exe -F:SSU-*x64*.cab <target>.msu <tmp>` (W10UI.cmd:1116)".
- **Why it is wrong:**
  - W10UI.cmd:1116 is the legacy (non-UUP) MSU branch.
  - For combined UUP-style MSUs (those that carry a `.psf`), W10UI first detects the container type:
    - CAB container: `expand.exe -d -f:*Windows*.psf <msu>` lists the .psf (msuwim=2).
    - WIM container: on builds ≥ 21382, `dism.exe /English /List-Image /ImageFile:<msu> /Index:1` lists it (msuwim=1).
  - A WIM-container MSU is never read with expand.exe. W10UI uses `dism /List-Image`, or `dism /Apply-Image /ImageFile:<msu> /Index:1 /ApplyDir:<dir>`, or wimlib.
  - It extracts `SSU-*<arch>*.cab`, `RCU-*<arch>*.cab`, `*Windows*.wim`, `*Windows*.psf` and `*.AggregatedMetadata*.cab`.
  - The expand.exe calls the report quotes come from the legacy branch (W10UI.cmd:1112, 1116) and the CAB-container branch (W10UI.cmd:1139-1142). None of them is in the WIM branch.
- **Correct fact:** either pass the whole .msu to `/Add-Package`, which is Microsoft's procedure, or detect the container type first and branch. Do not hard-code `expand.exe -F:SSU-*.cab`.
- **Source:**
  - W10UI.cmd:1089-1095 (detection);
  - W10UI.cmd:1097-1118 (legacy branch);
  - W10UI.cmd:1127-1131 and 1139-1151 (CAB versus WIM extraction).
- **Confidence:** Medium-High. W10UI is a maintained third-party tool; no Microsoft description of WIM-format MSUs could be read.

### 3. IMAPI2FS volume label is only truncated (sketch at dism.md:936; dism.md:879)
- **Claim:** `$fsi.VolumeName = $Label.Substring(0, [Math]::Min(15, $Label.Length))`.
- **Why it is wrong:** the SDK restricts the characters as well as the length:
  - ISO 9660: "A"-"Z", "0"-"9" and "_".
  - Joliet and UDF: "a"-"z", "A"-"Z", "0"-"9", "." and "_".
  - Hyphens and spaces are not allowed. The documented failure is IMAPI_E_INVALID_VOLUME_NAME, 0xC0AAB101.
  - BUW's oscdimg rule `^[A-Za-z0-9_\-]{1,32}$` (BUW:249-252) allows "-" and 32 characters, so a label rule shared by both ISO paths would break the IMAPI2FS path.
- **Correct fact:**
  - Replace every character outside `[A-Za-z0-9._]` with `_`, cut the result to 15 characters, and use a fixed default if it is empty.
  - If no name is set, IMAPI generates one from the date and time.
- **Source:** SDK `imapi2fs/nf-imapi2fs-ifilesystemimage-put_volumename.md`:
  - lines 73-79: the error;
  - lines 87-101: the length and character rules;
  - line 103: the default name.
- **Confidence:** High that this is documented. Whether a hyphen is actually rejected at run time was not tested.

### 4. `/EA` given as the fix for KB3179598 (dism.md:216-217; 0x80070005 row at dism.md:713)
- **Why it is wrong:**
  - KB3179598 covers error 5 from `/Apply-Image` of a Windows 10 1607 image captured after the WSL Ubuntu package was installed.
  - Its only workaround is: do not install the Ubuntu package before `/Capture-Image`; install it after the image is applied.
  - It never mentions `/EA`.
- **Correct fact:** remove "use `/EA` (KB3179598)" from the remediation and state the real workaround. `/EA` exists as an option, but this KB does not document it as the fix.
- **Source:** SA `windows-client/setup-upgrade-and-drivers/dism-apply-image-command-fails-error-code-5.md`:3, 17, 27-28, 36, 38-40.
- **Confidence:** High.

### 5. A folder as `/PackagePath` (dism.md:283)
- **Claim:** "DISM adds every .cab and .msu in it and also searches subfolders."
- **Why it is wrong:** Microsoft makes the recursion conditional: "If /PackagePath points to a folder that contains a .cab or .msu files at its root, any subfolders will also be recursively checked for .cab and .msu files." Two consequences:
  - By that wording, a parent folder that holds only per-package subfolders is not searched.
  - A folder that has packages at its root also picks up every package in its subfolders.
- **Correct fact:**
  - Point `/PackagePath` at a file, or at a folder whose root holds the packages.
  - Keep no other packages in its subfolders.
  - For the checkpoint folder `<work>\cu\` (dism.md:291-295, 1102), allow only the target MSU and its checkpoint MSUs, and no subfolders.
- **Source:** WS summary quoting "DISM Operating System Package (.cab or .msu) Servicing Command-Line Options".
- **Confidence:** Medium.

### 6. Decoding dism.exe output (dism.md:46 and the Encoding row at dism.md:391)
- **Claim:** decode with `GetOEMCP()`, citing T11 and "DT `UserControls/ConsoleControl.vb`".
- **Why it is wrong:**
  - (a) DT does not call GetOEMCP. It uses `Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)`, which is the OEM code page of the user's culture and can differ from the system OEM code page.
  - (b) On .NET 10, `Encoding.GetEncoding(437/850/866...)` fails unless the code-pages provider is used. T11 calls `CodePagesEncodingProvider.Instance.GetEncoding(codePage)`.
- **Correct fact:** follow T11 only: `GetOEMCP()`, then `CodePagesEncodingProvider.Instance.GetEncoding(cp)` (or register the provider at startup). Remove the DT citation.
- **Source:**
  - DT `UserControls/ConsoleControl.vb`:32-33.
  - T11 `src/Tiny11Builder.Core/ProcessRunner.cs`:160-187. Its comment says DISM and oscdimg write the system OEM code page when redirected.
- **Confidence:** High.

### 7. `/Set-SysUILang` marked "(WinPE only)" (dism.md:343)
- **Why it is wrong:**
  - Microsoft's reference shows it run against an offline Windows image: `Dism /image:C:\test\offline /Set-SysUILang:fr-FR`.
  - Its description: "Sets the System Preferred UI Language ... If the language is not installed in the Windows image, the command will fail."
  - No WinPE-only restriction was found.
- **Correct fact:** allow it on offline images. The language must already be installed in the image.
- **Source:** WS summary of "DISM Languages and International Servicing Command-Line Options".
- **Confidence:** Medium.

### 8. Error 87 tied to `/Compact` (dism.md:214-215; row 87 at dism.md:719)
- **Why it is wrong:**
  - KB3082581 is not about the `/Compact` switch.
  - Error 87 occurs when a DISM from Windows 8.1 or earlier applies a Windows 10 image in which some files are Compact OS–compressed.
  - The fix is Windows 10 DISM with the Wofadk.sys filter driver from the ADK.
- **Correct fact:** attach the note to "an old DISM applying a Compact OS–compressed image", whether or not `/Compact` is used.
- **Source:** SA `windows-client/setup-upgrade-and-drivers/dism-error-87-apply-windows-10-image.md`:17, 27-28, 37-46.
- **Confidence:** High.

### 9. CHEF return codes (dism.md:60)
- **Why it is wrong:**
  - CHEF accepts `[0, 42, 127, 3010]` for install as well as for disable and remove.
  - 42 and 127 are Chef's own choices, not documented DISM success codes.
- **Correct fact:** success is 0 or 3010, and 1641 for online operations. Do not copy 42 or 127.
- **Source:**
  - CHEF:79, 99, 115;
  - W32 `system-error-codes--1700-3999-.md` (3010);
  - W32 `system-error-codes--1300-1699-.md` (1641).
- **Confidence:** High.

### 10. 0x80070BC9 message text (dism.md:730)
- **Why it is wrong:** the quoted text is SA's paraphrase. The Win32 message for ERROR_FAIL_REBOOT_REQUIRED (3017, 0xBC9) is "The requested operation failed. A system reboot is required to roll back changes made."
- **Correct fact:** use the W32 text, and match on the code, never on the text.
- **Source:**
  - W32 `system-error-codes--1700-3999-.md`:2826-2833;
  - SA `windows-client/installing-updates-features-roles/common-windows-update-errors.md`:39-43.
- **Confidence:** High.

### 11. Source of key fact 17 (dism.md:98)
- **Why it is wrong:**
  - IOT:162-176 copies only `setup.exe` and `setuphost.exe` from the mounted boot.wim index 2. It does not copy boot managers.
  - The boot-manager copy (`Windows\Boot\EFI\bootmgfw.efi` and `bootmgr.efi`, dism.md:1124-1125) comes from Microsoft's Dynamic Update sample, which the report has only from memory.
- **Correct fact:** cite IOT for setup.exe and setuphost.exe only, and mark the boot-manager step [MEM, Medium].
- **Source:** IOT:162-176.
- **Confidence:** High.

---

## Doubtful (could not confirm, risky to hard-code)

1. **`/Export-Image /All`** (dism.md:189)
   - Not documented in any source read.
   - W10UI uses it only with a DISM older than 10.0.25115: `set _all=1` / `if %dsmver% geq 25115 set _all=0` (W10UI.cmd:3622-3623). The rebuild routine at W10UI.cmd:2809-2810 switches on the same flag.
   - W10UI README:437: "Export wim indexes one at a time if detected Dism.exe version 10.0.25115.1000 or later".
   - **Advice:** never emit `/All`; export one index at a time.
   - **Confidence:** Medium.
2. **`/Bootable` when rebuilding boot.wim** (dism.md:1020, 1131)
   - Microsoft's DU sample (from memory) and W10UI (W10UI.cmd:2799-2810; `/Bootable` appears nowhere in W10UI.cmd) both rebuild boot.wim with `/Export-Image` and no `/Bootable`.
   - T11 exports a one-image boot.wim with `/Bootable`, then requires boot index 1 at WIM header offset 120 (T11 `src/Tiny11Builder.Core/SetupInstaller.cs`:19-30).
   - Unverified: whether export keeps the boot flag, and whether Setup media needs it.
   - **Advice:** read `WIM Bootable`, or the boot index at offset 120, on both the source and the rebuilt WIM. Add `/Bootable` to the index 2 export only if the source had it.
   - **Confidence:** Low-Medium.
3. **NetFx3 versus LCU order** (dism.md:102, 1107-1110)
   - The report follows Microsoft's table: LCU (12), cleanup (13), optional components (14), .NET (15).
   - W10UI re-installs the cumulative update after enabling NetFx3, on every build:
     - README:23: "reinstall Cumulative updates afterwards";
     - README:731: "to keep WU happy";
     - README:833.
   - On 26052+ it re-installs only the highest LCU (README:405), and installs LCUs one by one per version (README:371).
   - My inference: without the re-install, the NetFx3 components may stay at RTM level and Windows Update may offer the LCU again.
   - **Advice:** test both orders, or add the LCU again after NetFx3 and before the .NET CU.
   - **Confidence:** Medium (third-party).
4. **WinPE-Rejuv-Package**
   - W10UI removes it from boot.wim when an LCU is added on 26052+ (README:404). The reason is not given, and no Microsoft source was found.
   - **Confidence:** Low.
5. **WinRE and the checkpoint folder** (dism.md:1082-1085)
   - If `<cu>\<target>.msu` is passed to WinRE with checkpoint MSUs beside it, DISM may try to apply checkpoints, and checkpoints do not apply to WinRE. Unverified.
   - **Advice:** give WinRE its own folder holding only the target MSU, or the SSU extracted after container detection (correction 2).
   - W10UI skips the LCU for winre.wim on 26052+ (README:403).
   - **Confidence:** Low.
6. **Hotpatch MSUs**
   - W10UI finds `HotpatchCompDB*` inside the AggregatedMetadata cab. For offline targets (26058+) it skips the package with "Not Supported: ... [HotPatchUpdate]" (W10UI.cmd:1127-1136; README:402).
   - **Advice:** do not feed hotpatch MSUs to offline servicing.
   - **Confidence:** Medium (third-party).
7. **Architecture casing** (dism.md:524)
   - Not confirmed whether dism.exe prints `ARM64` or `arm64`.
   - T11 has fixtures with both (`tests/Tiny11Builder.Core.Tests/CompatibilityTests.cs`:41 and :64) and lower-cases the value before comparing (`src/Tiny11Builder.Core/DismClient.cs`:148-149).
   - **Advice:** compare case-insensitively.
   - **Confidence:** Low.
8. **"No mounted images found." and `Status : Ok`** (dism.md:557-561)
   - Neither text was found in any source or search.
   - **Advice:** treat "no mounts" as the absence of any `Mount Dir :` block, and compare status values case-insensitively.
   - **Confidence:** Low.
9. **`/COPY:DT` and the read-only attribute** (dism.md:120)
   - IOT copies with `/Copy:DT` (IOT:62), but still clears IsReadOnly on boot.wim, install.wim, setup.exe and setuphost.exe (IOT:117, 168-169, 222).
   - **Advice:** always clear the attribute explicitly.
   - **Confidence:** Medium.
10. **The name of 0x800F0806** (dism.md:700, marked High)
    - "CBS_E_PENDING" was not found in SA, W32 or DAPI, and no search result pairs the name with the code.
    - The message text and exit code -2146498554 come from a T11 fixture (`tests/Tiny11Builder.Core.Tests/PendingOperationsTests.cs`:11-22).
    - **Advice:** hard-code the number, not the name.
    - **Confidence:** Medium for the name (memory of the DU sample).
11. **0x800F0838** (dism.md:699)
    - The name is unverified.
    - A third-party KB (OPSWAT) and Microsoft Q&A describe "Operation is not supported" when a CU that follows a checkpoint is installed without that checkpoint.
    - Search results also report it for FOD and language-pack installs from a local source.
    - **Confidence:** Medium for the checkpoint meaning; Low otherwise.
12. **Elevation text** "Elevated permissions are required to run DISM."
    - Seen only on third-party pages.
    - **Advice:** key on exit code 740.
    - **Confidence:** Low.
13. **Error 11 context** (dism.md:727)
    - "32-bit DISM against a 64-bit OS" is from memory.
    - wintips.org reports Error 11 when exporting an ESD with `/Compress:max`, and suggests fast, none or recovery instead.
    - **Confidence:** Low.
14. **WIMGAPI/DISM mount codes**
    - The 0xC1510111 text and 0xC1420115 appear only on a third-party page (winhelponline).
    - The meanings of 0xC1420127 and 0xC142011C are unconfirmed.
    - **Advice:** map all of these to "read dism.log".
    - **Confidence:** Low.
15. **"ADK 10.1.28000.1: bootex is the default"** (dism.md:819)
    - Not confirmed. What search returned of "What's new in the ADK" still tells users to pass `/bootex`.
    - `/bootex` in MakeWinPEMedia from ADK 10.1.26100.2454 is confirmed (WS).
    - **Advice:** pass `/bootex` explicitly whenever 2023 media is wanted.
    - **Confidence:** Low.
16. **The oscdimg `-t` value and the host culture** (dism.md:840)
    - SB builds it with `Get-Date -Format "MM/dd/yyyy,HH:mm:ss"` (SB:957-960).
    - In .NET custom format strings, `/` and `:` are replaced by the culture's separators, so a de-DE host produces `12.21.2026,...`. Whether oscdimg accepts that is unverified.
    - **Advice:** in C#, format with `CultureInfo.InvariantCulture`.
    - **Confidence:** High for the .NET behaviour; Low for oscdimg's tolerance.
17. **oscdimg label length and characters for UDF-only (`-u2`) images**
    - BUW allows 32 characters including "-". No Microsoft source read gives oscdimg's limit.
    - **Advice:** a label of at most 15 characters from `[A-Z0-9_]` satisfies both oscdimg and IMAPI2FS (correction 3).
    - **Confidence:** Low.
18. **`-yo` and `-h`** (dism.md:842-843)
    - Both meanings come from memory. WS adds that `-yo` names a layout file that takes precedence over `-y5`.
    - **Advice:** do not use them unless needed.
    - **Confidence:** Low.
19. **Passing the IMAPI2FS stream** (dism.md:901, 940, 944)
    - The sketch passes `$result.ImageStream` to an `object` parameter.
    - W10UI's working code passes `[ref]$obj.ImageStream` to a `ref object` parameter (W10UI.cmd:3986, 4001).
    - PowerShell can hand a PSObject wrapper to an `object` parameter, which would make the `(IStream)` cast throw. Untested.
    - **Advice:** start from W10UI's form.
    - **Confidence:** Low-Medium.
20. **Offline CBS log location** (dism.md:694)
    - The report's `<mount>\Windows\Logs\CBS` is from memory.
    - My own memory is that offline CBS output goes into the DISM log set by `/LogPath`.
    - **Advice:** read dism.log first.
    - **Confidence:** Low.
21. **Win32 errors printed as decimal** (dism.md:63, 687)
    - This rule is inferred, not documented.
    - **Advice:** parse both `Error: <decimal>` and `Error: 0x...`. Map a decimal value below 0x10000 to HRESULT_FROM_WIN32 before lookup.
    - **Confidence:** Medium (as a defensive rule).
22. **Dynamic Update table rows other than steps 1, 6, 9, 17, 26 and 28**
    - These remain memory only.
    - **Confidence:** Medium-Low.
23. **ResetBase on a sysprepped offline image**
    - An archived Microsoft blog reports the WIM growing after `/StartComponentCleanup /ResetBase`.
    - **Advice:** always export after cleanup, as the report already does.
    - **Confidence:** Low.
24. **W10UI media extras not in the report**
    - It also copies `boot.pnd.stl` and `memtest.efi` from boot.wim (W10UI.cmd:2950-2968).
    - On 26100+ it adds ServicingCommon.dll and unbcl.dll to the Setup DU files (W10UI.cmd:887-888).
    - When it uses the WinPE copies, it deletes `setup.exe`, and on 26052+ `setuphost.exe`, from the expanded Setup DU (W10UI.cmd:889-892).
    - Whether Microsoft media needs any of this is unverified.
    - **Confidence:** Low.

---

## Confirmed key facts

**Output and parsing**
- **Verbatim run:** the banner, `Version: 10.0.16299.15`, `Image Version: 10.0.16299.309` and the success line are as quoted. The final progress bar is 26 `=`, then `100.0%`, then 26 `=`, and the message follows on the same line. Source: SA `windows-client/setup-upgrade-and-drivers/windows-10-upgrade-quick-fixes.md`:131-139. High.
- **Version labels:** image metadata uses `Version :` (space before the colon) and the banner uses `Version:`. Source: W10UI.cmd:483-494 (`find /i "Version : 10."`, `": WindowsPE"`); T11 `DismClient.cs`:135. High.
- **`/Get-ImageInfo` summary:** Index, Name, Description and Size blocks, with "," thousands separators, shown back to back. The legacy `/get-wiminfo /wimfile:` form also works. Source: SA `windows-server/installing-updates-features-roles/you-cant-install-features.md`:53, 62-77. High.
- **Error output:**
  - `Error: 0x800f081f` with its source-missing text (same file :31-34). High.
  - A T11 fixture with exit code -2146498554 and `Error: 0x800f0806` (`PendingOperationsTests.cs`:11-22). Medium.
- **`/get-packages` block:** `Install Time :` with an empty value, and `/Remove-Package /PackageName:` examples. Source: SA `azure/virtual-machines/windows/troubleshoot-stuck-updating-boot-error.md`:59-80. High.
- **`/Get-Features`:** the table split rule, the five states, and detection of `Error: 50` plus "required parent feature". Source: CHEF:191-221. High.
- **Default log path:** `C:\Windows\Logs\DISM\dism.log`. Source: SA `windows-client/application-management/dotnet-framework-35-installation-error.md`:229-232. High.

**Error codes**
- **Exit-code conversions:** all 29 HRESULT-to-Int32 values in the error table were recomputed in two's complement; every one matches. High.
- **CBS and PSFX names** (all in SA). High.
  - 0x800F081F, 0x800F0906 and 0x800F0907: `dotnet-framework-35-installation-error.md`:229-232.
  - 0x800F0823 CBS_E_NEW_SERVICING_STACK_REQUIRED: `troubleshoot-windows-update-error-0x800f0823.md`:24-27.
  - 0x800F0954, and 0x800F0950 shown only as "(COMException)": `cant-install-openssh-features.md`:33-34.
  - 0x800F0922, 0x800F0821, 0x800F0825, 0x800F0920 and 0x800F0831: `common-windows-update-errors.md`.
  - 0x800F0805, 0x800F0830, 0x800F0911, PSFX_E_* 0x800F0982–0991 and ERROR_SXS_* 0x80073712, 0x8007371B and 0x80073701.
- **0xC1420121** occurs when mounting `SafeOS\winre.wim`. Source: SA `windows-server/installing-updates-features-roles/troubleshoot-windows-update-error-0x80070002.md`:158. High for the occurrence.
- **Win32 names and messages** for 2, 3, 5, 11, 13, 50, 87, 112, 126, 183, 740, 1392, 1450, 1641, 1726, 3010, 4350 and 15602. Source: W32 `system-error-codes--*.md`. High.
- **DISM API values.** Source: DAPI. High.
  - Mount flags: lines 49-52.
  - Commit flags: lines 55-60.
  - DismMountStatus Ok=0, NeedsRemount=1, Invalid=2: lines 109-114.
  - StubPackageOption: lines 186-191.
  - 0xC004000D: line 803. DISMAPI_E_NEEDS_REMOUNT 0xC1510114: line 832. DISMAPI_E_UNKNOWN_FEATURE 0x800F080C: line 841. DISMAPI_E_BUSY 0x800F0902: line 851.

**Commands**
- **Several `/CapabilityName` in one `/Add-Capability`:** documented in Microsoft's "Add languages to Windows images" example, and multiple `/Source` arguments are allowed. Source: WS. Medium.
- **OpenSSH example:** `dism /online /add-capability /capabilityname:OpenSSH.Client~~~~0.0.1.0 /source:<Drive>`. Source: SA `windows-server/system-management-components/cant-install-openssh-features.md`:188-189. High.
- **Reverting pending actions:** `dism /Image:C:\ /Cleanup-Image /RevertPendingActions`. Source: SA `windows-client/performance/stop-error-7b-or-inaccessible-boot-device-troubleshooting.md`:172. High.
- **Offline cleanup:** `/StartComponentCleanup /ResetBase` is supported offline (WS). Medium.
- **`/AnalyzeComponentStore` offline** (raised from the report's Low at dism.md:330, 1211): documented as `Dism /Image:C:\test\offline /Cleanup-Image /AnalyzeComponentStore` in "Reduce the Size of the Component Store in an Offline Windows Image". Source: WS. Medium.
- **Reserved storage** (settles dism.md:360, 1211): `/Set-ReservedStorageState` is documented as supported only for online images. Keep it `/Online`; offline, use the registry route. Source: WS. Medium.
- **`.msu` with `/Add-Package`:** accepted for offline images, and online on Windows 11 21H2+. Source: WS. Medium.
- **Editions and keys:** `/Set-Edition` and `/Set-ProductKey` work on offline images. Source: WS. Medium.
- **`/Compress:recovery`** needs an `.esd` destination. Source: WS (community posts, and the pattern in Microsoft's push-button reset guidance). Medium.
- **Checkpoint CUs.** Source: WS for the procedure; SA `windows-client/installing-updates-features-roles/frequently-asked-questions-windows-update-issues.md`:42 for 0x800F0838. Medium.
  - DISM discovers checkpoints from the `-PackagePath` folder, which should hold only the target CU and its prerequisite checkpoints.
  - KB5048667 needs checkpoint KB5043080.
  - 0x800F0838 is linked to the checkpoint article.
- **WinRE servicing:** the SSU from the CU plus the Safe OS DU; the LCU is not applied. Source: WS; W10UI README:403 agrees for 26052+. Medium.
- **Dynamic Update table anchors:** steps 1 (SSU into WinRE), 6 (Safe OS DU), 9, 17, 26 (Setup DU) and 28 (boot manager from WinPE). Source: WS. Medium.
- **0x800F0823:** "needs a newer servicing stack", with IOT's tip to run Add-WindowsPackage again. Source: SA `troubleshoot-windows-update-error-0x800f0823.md`:24-27; IOT:153-160. High.

**Media and ISO**
- **KB947024:** the oscdimg command and flag definitions. Source: SA `windows-server/setup-upgrade-and-drivers/create-iso-image-for-uefi-platforms.md`:46-48, 58-90 (ms.date 02/12/2026). The same flag set is in BUW:329 and T11 `tiny11maker.ps1`:469. High.
- **SB:** the arguments have no `-m` and use `-l` and `-t`. SB also covers the `_EX` preconditions and copies, the ReFS message, the FAT32 rules and the unsigned symbol-server oscdimg check. Source: SB:75, 87, 94-96, 223, 367-377, 638-640, 847, 852-918, 957-960, 1011-1026. High.
- **W10UI boot files and ISO:** boot-file copies at W10UI.cmd:2950-2968; oscdimg calls at 3851-3861, including the UEFI-only `1#pEF` form for arm64. High.
- **IOT steps:** IOT:52, 62, 70, 76, 117, 123, 144-150, 163-176, 184, 222, 228, 298-304. High.
- **IMAPI2FS constants** (SDK `imapi2fs/`). W10UI DIR2ISO uses the same values (W10UI.cmd:3979-4002). High.
  - FsiFileSystemUDF=4, PlatformId 0 and 0xEF, emulation 0, UDFRevision 0x102.
  - FreeMediaBlocks default 332,800; 0 = no limit; IMAPI_E_IMAGE_TOO_BIG 0xC0AAB121.
  - VolumeName limited to 15 characters.
  - BootImageOptionsArray needs IFileSystemImage2 (Vista SP1).
  - `AddTree(dir, false)` adds the folder's contents only.
- **`SHCreateStreamOnFileEx`:** signature confirmed. `0x1001` = STGM_CREATE | STGM_WRITE, and `0x80` = FILE_ATTRIBUTE_NORMAL. Source: SDK `shlwapi/nf-shlwapi-shcreatestreamonfileex.md`; W10UI.cmd:3985-3987. High.
- **ADK root:** `KitsRoot10` under WOW6432Node, with the non-WOW64 fallback. Source: W10UI.cmd:3590-3612; BUW:289-292. High.
- **robocopy:** 0-7 means success; any value of 8 or more means at least one failure. Source: SA `windows-server/backup-and-storage/return-codes-used-robocopy-utility.md`:23-37. That table does not list 16. High.
- **W10UI cleanup registry values:** `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SideBySide\Configuration` with DisableResetbase, SupersededActions and DisableComponentBackups. Source: W10UI.cmd:170-172, 1905-1913, 3150-3171; README:380. High for the names.
- **Secure Boot DB check:** the KB5025885 string `'Windows UEFI CA 2023'`. Source: WS (Dell KB, Microsoft Q&A). Medium.
- **Certificate expiry:** the 2011 Secure Boot certificates expire from June 2026. Source: WS. Medium.
- **Host and build notes:** a Windows 10 1607+ host is needed for 22567+ images (W10UI README:58). .NET 3.5 is not a feature on 27965+ (W10UI README:26). Medium.
