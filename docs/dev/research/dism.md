# NTLike research: DISM, media servicing and bootable ISO (KEY: dism)

Date: 2026-12-21. Scope:
- dism.exe command syntax and output parsing
- servicing error codes
- oscdimg / IMAPI2FS ISO creation
- PowerShell 5.1 media handling
- Dynamic Update integration order
- offline WinRE servicing

Confidence legend:
- **High**: read in a local copy of a Microsoft document or Microsoft script, or consistent across two or more independent implementations read locally.
- **Medium**: one secondary source read locally, a search-engine summary of an official page, or memory of the official reference that matches tool code.
- **Low**: memory or a single forum report only.

Source keys. All are local clones under `/home/user/research-src/`, used read-only.

| Key | Source | Revision |
|---|---|---|
| SA | MicrosoftDocs/SupportArticles-docs, `supportarticles-docs/support/...` | ca02201 (2026-12-19) |
| IOT | MicrosoftDocs/windows-iot-public, `windows-iot/iot-enterprise/Deployment/Media-Refresh.md` (ms.date 06/24/2026) | 5328b8f |
| SB | microsoft/secureboot_objects, `scripts/windows/Make2023BootableMedia.ps1` (v1.6, 2026-10-27) | 81b51ff |
| SDK | MicrosoftDocs/sdk-api, `sdk-api-src/content/imapi2fs/` | 656e965 |
| W32 | MicrosoftDocs/win32, `desktop-src/Debug/system-error-codes--*.md` and `appxpkg/troubleshooting.md` | bc82a65 |
| DAPI | ManagedDism `dismapi.h` (copy of the Windows SDK header) | abbbeff |
| W10UI | abbodi1406/BatUtil, `W10UI/W10UI.cmd` and `README.md` | aeb3d99 |
| DT | DISMTools (VB.NET GUI over dism.exe) | f39986a |
| T11 | tiny11builder (C# rewrite in `src/Tiny11Builder.Core`, plus tests) | 38f7ab6 |
| SALT | saltstack/salt, `salt/modules/win_dism.py` | e25996f |
| CHEF | chef, `lib/chef/resource/windows_feature_dism.rb` | a118c4d |
| BUW | claytona-nait/Build-UnattendedWindows11ISO, `Build-UnattendedWindows11ISO.ps1` | 3fac639 |
| WS | WebSearch result summaries. The pages themselves were not fetched because learn.microsoft.com is blocked. | n/a |
| MEM | Memory of the learn.microsoft.com DISM, oscdimg and Dynamic Update references. Not re-verifiable in this session. | n/a |

---

## Key facts for implementers

1. **Which dism.exe.**
   - Use a 64-bit dism.exe that is at least as new as the image.
   - Pick the newer of `%SystemRoot%\System32\dism.exe` and the ADK copy `<KitsRoot10>Assessment and Deployment Kit\Deployment Tools\<amd64|arm64>\DISM\dism.exe` (T11 `ToolLocator.cs`).
   - Read `KitsRoot10` from `HKLM\Software\Wow6432Node\Microsoft\Windows Kits\Installed Roots` (W10UI.cmd:3592-3604).
   - Offline servicing of Windows 11 builds 22567 and later needs at least a Windows 10 1607 host (W10UI README:58).
   - [High for the paths; Medium for the version rule]
2. **Always pass `/English`, and decode with the OEM code page.**
   - Decode stdout and stderr with `GetOEMCP()`, and read both pipes concurrently (T11 `ProcessRunner.cs:166,187`; DT `UserControls/ConsoleControl.vb`).
   - Do not assume `,` thousands separators. Parse sizes as digits only, as T11 does (`DismClient.cs:147`; fixture `Size : 22.283.108.197 bytes` in `CompatibilityTests.cs:69`).
   - [Medium]
3. **Progress is redrawn with a bare `\r`.**
   - Split lines on `\r`, `\n` and `\r\n` (T11 `ProcessRunner.cs:96`).
   - Verbatim final bar: `[==========================100.0%==========================] The restore operation completed successfully.`
   - That is 26 `=`, then `100.0%`, then 26 `=`. The next message continues on the same physical line (SA `windows-client/setup-upgrade-and-drivers/windows-10-upgrade-quick-fixes.md:138`).
   - [High]
4. **Two different "Version" labels.**
   - Banner: `Version: 10.0.x.y`, with no space before the colon.
   - Image metadata: `Version : 10.0.26100`, with a space.
   - Match image metadata with `^Version\s+:` (T11 `DismClient.cs:135`; W10UI.cmd:483-486).
   - [High]
5. **Success** means exit code 0 and the line `The operation completed successfully.`
   - Treat 3010 (`ERROR_SUCCESS_REBOOT_REQUIRED`) as success. T11 `DismClient.cs:26` accepts 0 or 3010; CHEF accepts `[0, 42, 127, 3010]` for disable.
   - [High]
6. **Failure text layout:** `Error: <code>`, blank line, message, blank line, `The DISM log file can be found at <path>`.
   - Win32 codes print in decimal (`Error: 50`). HRESULTs print in hex (`Error: 0x800f0806`).
   - The exit code carries the same value. HRESULTs arrive as negative Int32: `-2146498554` = `0x800F0806` (T11 `PendingOperationsTests.cs:18-22`, `AppFlowTests.cs:101-103`; SA `you-cant-install-features.md:31-34`).
   - Normalize with `unchecked((uint)exitCode)`.
   - [High]
7. **Per-job logs:** pass `/LogPath:<job>\dism.log /LogLevel:3`. The default log is `C:\Windows\Logs\DISM\dism.log` (SA `windows-client/application-management/dotnet-framework-35-installation-error.md:229-232`). [High]
8. **Mount directory:** empty, local, NTFS. Mounting on ReFS fails: "ReFS is not supported for WIM mounting" (SB:847). [High]
9. **Read-only attribute.** Files copied from an ISO stay read-only. Clear the attribute before a read-write mount. Microsoft does `Set-ItemProperty -Name IsReadOnly -Value $false` on `boot.wim`, `install.wim`, `setup.exe` and `setuphost.exe` (IOT:117, 168-169, 222). [High]
10. **`/Optimize` mounting must be opt-in.**
    - On hosts without support, the first access fails with 4350 (`ERROR_FILE_OFFLINE`) or 87.
    - One measured cost was about 12 minutes (T11 `BuildExecutionPlan.cs:4-6`, `BuildEngine.cs:246-249`, `MountOptimizationCache.cs:23`).
    - [Medium]
11. **Never kill DISM during mount, commit or unmount.** Recovery:
    - `/Get-MountedImageInfo` reports `Needs Remount`: run `/Remount-Image`.
    - It reports `Invalid`, or the mount is orphaned: run `/Unmount-Image /Discard`, then `/Cleanup-Mountpoints`.
    - Status enum: Ok=0, NeedsRemount=1, Invalid=2 (DAPI:109-114).
    - [High for the enum; Medium for the procedure]
12. **A WIM never shrinks in place.** Rebuild it with `/Export-Image` into a new file, then replace the original (W10UI.cmd:2999-3005; Microsoft Dynamic Update sample). [Medium]
13. **install.esd to install.wim:** run one `/Export-Image /SourceIndex:i /Compress:max` per index, in ascending order. Exported images are appended in order.
    - `/Compress:recovery` is for `.esd` destinations. W10UI.cmd:921-922 uses it that way; that it is valid only for .esd is from memory.
    - [Medium]
14. **FAT32 USB.**
    - `DISM /Split-Image /ImageFile:install.wim /SWMFile:install.swm /FileSize:4000` produces `install.swm`, `install2.swm`, and so on.
    - Setup uses them "as if they were the original install.wim" (IOT:298-304; SB:1011-1026).
    - [High]
15. **Windows 11 24H2+ checkpoint CUs.**
    - Put the target LCU `.msu` and its prerequisite checkpoint `.msu` files, and nothing else, in one folder.
    - Run `/Add-Package /PackagePath:<folder>\<target>.msu`.
    - A missing checkpoint shows up as `0x800F0838` (SA `windows-client/installing-updates-features-roles/frequently-asked-questions-windows-update-issues.md:42`).
    - [Medium]
16. **WinRE on 24H2+.**
    - The LCU does not apply to WinRE. Use the SSU part of the combined CU plus the Safe OS DU.
    - Service WinRE once, then copy it into every edition.
    - [Medium]
17. **boot.wim on 24H2+.**
    - Index 1 is WinPE. Index 2 is Setup and is the bootable one. Service both.
    - Take `sources\setup.exe`, `sources\setuphost.exe` (26100+) and the boot managers from index 2 (IOT:162-176).
    - [Medium]
18. **Pending operations break cleanup.**
    - `/StartComponentCleanup` on an image with pending actions returns `0x800F0806` (CBS_E_PENDING).
    - Safe order: LCU, then cleanup/ResetBase, then NetFx3, then the .NET CU, then export.
    - [Medium]
19. **BIOS+UEFI ISO.**
    - Command: `oscdimg -m -o -u2 -udfver102 -l<LABEL> -bootdata:2#p0,e,b<root>\boot\etfsboot.com#pEF,e,b<root>\efi\microsoft\boot\efisys.bin <root> <out.iso>`.
    - Sources: SA KB947024; BUW:329; T11 `tiny11maker.ps1`.
    - Use `efisys_noprompt.bin` for unattended media (BUW:18-21).
    - [High]
20. **2023 CA media.**
    - Copy the `_EX` binaries out of boot.wim: `Windows\Boot\EFI_EX`, `DVD_EX`, `FONTS_EX`. They exist only when the media has the 2024-4B or later updates (SB:75, 852-918).
    - 2023-signed media does not boot on devices whose Secure Boot DB lacks "Windows UEFI CA 2023".
    - [High for the procedure; Medium for the policy]
21. **No ADK: use IMAPI2FS.**
    - `FileSystemsToCreate=4` (UDF), `UDFRevision=0x102`, `FreeMediaBlocks=0`.
    - Two `BootOptions` (PlatformId 0 and 0xEF, Emulation 0) in `BootImageOptionsArray`.
    - Copy `ImageStream` to a file through `SHCreateStreamOnFileEx` (W10UI.cmd:3979-4002; SDK).
    - [High]
22. **robocopy.**
    - Exit codes 0-7 mean success; 8 and above mean failure.
    - Use `/COPY:DT` (IOT:62) or `/A-:R` so the read-only attribute is not carried over.
    - [Medium]

---

## 1. Command syntax

### 1.1 Conventions

Syntax here is from MEM, corroborated by usage in W10UI, DT, T11, SALT and CHEF. Medium unless marked otherwise.

- **Option form:** `/Name:value`.
  - Quote values that contain spaces: `/MountDir:"C:\NT Like\mnt"`.
  - Options are case-insensitive. W10UI uses `/get-wiminfo`; T11 uses Pascal case.
- **`=` separator:** DT builds commands with `=` instead of `:` (`/logpath=`, `/imagefile=`; DT `Panels/DoWork/ProgressPanel.vb:722, 1891`), so dism.exe also accepts `=`. NTLike should emit `:`. [Medium]
- **Position of global options:** they can go before or after the command. T11 and W10UI put them first. CHEF puts `/English` last: `dism.exe /Get-Features /Online /Format:Table /English` (`windows_feature_dism.rb:191`). [High]
- **One servicing command per call.** Some options can be repeated:
  - `/PackagePath`, `/FeatureName` and `/CapabilityName`. T11 passes several `/FeatureName` and `/CapabilityName` in one call.
  - `/Driver` with `/Remove-Driver`.
  - [Medium]
- **Elevation is required.** Error 740 is `ERROR_ELEVATION_REQUIRED`, "The requested operation requires elevation." (W32 500-999:2566). The exact DISM banner text for this case was not verified. [Medium]

### 1.2 Image-file commands (WIM / ESD / SWM / VHD)

```text
DISM /Get-ImageInfo /ImageFile:<path.wim|.esd|.swm|.vhd|.vhdx> [{/Index:<n> | /Name:<name>}]
DISM /Get-WimInfo   /WimFile:<path> [/Index:<n>]                               (legacy alias)
```
- Without `/Index`, the command prints one summary block per image: Index, Name, Description, Size.
- With `/Index` or `/Name`, it prints the full detail block (section 2.4).
- Evidence: SA `windows-server/installing-updates-features-roles/you-cant-install-features.md:53,62-77`; W10UI.cmd:483-507. [High]
- `.esd` and `.swm` inputs are accepted (W10UI.cmd:504-507 for wim; WS elevenforum summary for esd/swm). [Medium]

```text
DISM /Mount-Image /ImageFile:<path.wim|.vhd|.vhdx> {/Index:<n> | /Name:<name>} /MountDir:<empty NTFS dir> [/ReadOnly] [/Optimize] [/CheckIntegrity]
DISM /Mount-Wim   /WimFile:<path.wim> /Index:<n> /MountDir:<dir> [/ReadOnly]   (legacy alias; W10UI.cmd:2987)
```
- API flags: DISM_MOUNT_READWRITE 0, READONLY 1, OPTIMIZE 2, CHECK_INTEGRITY 4 (DAPI:49-52). [High]
- An `.esd` (LZMS solid) cannot be mounted. Export it to `.wim` first. [Medium, MEM]
- `/CheckIntegrity` behaviour:
  - On mount and apply, it stops the operation if the WIM integrity table shows corruption.
  - On commit, capture and export, it writes or updates that table.
  - T11 passes it on mount, unmount and export.
  - [Medium, MEM]

```text
DISM /Unmount-Image /MountDir:<dir> {/Commit | /Discard} [/CheckIntegrity] [/Append]
DISM /Commit-Image  /MountDir:<dir> [/CheckIntegrity] [/Append]
DISM /Remount-Image /MountDir:<dir>
DISM /Cleanup-Mountpoints                 (alias /Cleanup-Wim)
DISM /Get-MountedImageInfo                (alias /Get-MountedWimInfo)
```
- Unmount requires either `/Commit` or `/Discard`.
- `/Append` saves the changes as a new image appended to the WIM, instead of overwriting the mounted index.
- API flags: DISM_COMMIT_IMAGE 0, DISM_DISCARD_IMAGE 1, DISM_COMMIT_GENERATE_INTEGRITY 0x10000, DISM_COMMIT_APPEND 0x20000 (DAPI:54-60). [High for the flags; Medium for the CLI]
- `/Cleanup-Mountpoints` deletes the resources of corrupted or orphaned mounts.
  - It does not unmount healthy mounts.
  - It does not touch mounts that `/Remount-Image` can recover.
  - [Medium, MEM]

```text
DISM /Export-Image /SourceImageFile:<src.wim|.esd|.swm> [/SWMFile:<pattern, e.g. D:\sources\install*.swm>]
     {/SourceIndex:<n> | /SourceName:<name>}
     /DestinationImageFile:<dst.wim|.esd> [/DestinationName:<name>]
     [/Compress:{none|fast|max|recovery}] [/Bootable] [/WIMBoot] [/CheckIntegrity]
```
- Seen in use [High]:
  - T11 `BuildEngine*.cs`: `/SourceImageFile /SourceIndex /DestinationImageFile /Compress:fast|max|recovery /CheckIntegrity`.
  - T11 `SetupInstaller.cs:19-20`: `/Compress:max /Bootable /CheckIntegrity`, for a one-image boot.wim.
  - W10UI.cmd:921-922: `/Compress:Recovery` to `install.esd`, and `/All` in place of `/SourceIndex`.
  - DT `ProgressPanel.vb:1613-1634`: `/compress:none|fast|max|recovery /bootable /wimboot /checkintegrity`.
- Option rules [Medium, MEM]:
  - `recovery` (LZMS) is for `.esd` destinations only.
  - If the destination WIM already exists, the image is appended at the next index.
  - `/Bootable` is for WinPE images, and only one image per WIM can be bootable.
  - `/WIMBoot` is a Windows 8.1 legacy option.
- The default compression when `/Compress` is omitted was not verified. Always pass `/Compress`. [Low]

```text
DISM /Split-Image  /ImageFile:<path.wim> /SWMFile:<dir\install.swm> /FileSize:<MB> [/CheckIntegrity]
DISM /Delete-Image /ImageFile:<path.wim> {/Index:<n> | /Name:<name>} [/CheckIntegrity]
```
- Split evidence: DT `ProgressPanel.vb:1891` (`/split-image /imagefile= /swmfile= /filesize= [/checkintegrity]`); the PowerShell equivalent `Split-WindowsImage -FileSize 4000` (IOT:301; SB:1024).
- Output names are `install.swm`, `install2.swm`, `install3.swm`, and so on (IOT:304). [High]
- If a single file in the image is larger than `/FileSize`, one part ends up larger than `/FileSize`. [Medium, MEM]
- `/Delete-Image` removes only the metadata and XML entries. The file does not shrink; export to shrink it. [Medium, MEM]

```text
DISM /Apply-Image /ImageFile:<path.wim|.esd|.swm> [/SWMFile:<pattern>] {/Index:<n> | /Name:<name>}
     /ApplyDir:<target root> [/CheckIntegrity] [/Verify] [/NoRpFix] [/ConfirmTrustedFile] [/Compact] [/EA]
DISM /Capture-Image /ImageFile:<path.wim> /CaptureDir:<source> /Name:<name> [/Description:<text>]
     [/ConfigFile:<wimscript.ini>] [/Compress:{max|fast|none}] [/Bootable] [/CheckIntegrity] [/Verify] [/NoRpFix] [/EA]
DISM /Append-Image  /ImageFile:<path.wim> /CaptureDir:<source> /Name:<name> [same options, without /Compress]
```
- `/Compact` applies Compact OS (WOF-compressed) files.
  - An older DISM without the Wofadk.sys filter fails with error 87 (SA `windows-client/setup-upgrade-and-drivers/dism-error-87-apply-windows-10-image.md`).
- `/EA` applies extended attributes.
  - Error 5 when applying an image captured with WSL installed is covered by KB3179598 (SA `windows-client/setup-upgrade-and-drivers/dism-apply-image-command-fails-error-code-5.md`).
- [Medium]

### 1.3 Offline servicing commands (`/Image:<mount dir>`)

Base form:

`DISM /English /Image:<mount> [/WinDir:<relative>] [/ScratchDir:<dir>] [/LogPath:<log>] [/LogLevel:<1-4>] <command>`

**Provisioned apps (Appx/MSIX).** Syntax is MEM. Parsed fields are confirmed by DT MainForm.vb:3126-3150. [Medium]
```text
DISM /Image:<m> /Get-ProvisionedAppxPackages
DISM /Image:<m> /Remove-ProvisionedAppxPackage /PackageName:<full PackageName, e.g. Microsoft.BingWeather_4.53.33420.0_neutral_~_8wekyb3d8bbwe>
DISM /Image:<m> /Add-ProvisionedAppxPackage
     { /FolderPath:<unpacked app folder> [/SkipLicense] [/CustomDataPath:<file>]
     | /PackagePath:<app.appx|.appxbundle|.msix|.msixbundle> [/DependencyPackagePath:<dep>]...
       {/LicensePath:<license.xml> | /SkipLicense} [/CustomDataPath:<file>] }
     [/Region:<"all" | "US;GB">] [/StubPackageOption:{installfull | installstub}]
DISM /Image:<m> /Optimize-ProvisionedAppxPackages
```
- `/Remove-ProvisionedAppxPackage` takes the full `PackageName` value, not `DisplayName`. It removes provisioning for new user profiles only. [Medium]
- Stub option enum: None=0, InstallFull=1, InstallStub=2 (DAPI:186-191). [High]

**Capabilities (Features on Demand)**
```text
DISM /Image:<m> /Get-Capabilities [/Format:{Table|List}]
DISM /Image:<m> /Get-CapabilityInfo /CapabilityName:<id>
DISM /Image:<m> /Add-Capability /CapabilityName:<id> [/CapabilityName:<id2> ...] [/Source:<FOD repository>] [/LimitAccess]
DISM /Image:<m> /Remove-Capability /CapabilityName:<id>
```
- Verified example, in its online form: `dism /online /add-capability /capabilityname:OpenSSH.Client~~~~0.0.1.0 /source:<Drive>` (SA `windows-server/system-management-components/cant-install-openssh-features.md:188-189`). [High]
- Offline images need `/Source`.
  - Point it at the build-matched FOD repository: the `LanguagesAndOptionalFeatures` folder of the "Languages and Optional Features" ISO.
  - Add `/LimitAccess` so Windows Update/WSUS is never contacted.
  - A missing payload gives 0x800F081F.
  - [Medium]
- Identity formats: `Name~~~~0.0.1.0`, and `Language.Basic~~~fr-FR~0.0.1.0` for language FODs. SALT matches them with `Capability Identity : (.*)\r\n`. [High for the format]

**Optional features**
```text
DISM /Image:<m> /Get-Features [/PackageName:<pkg> | /PackagePath:<cab>] [/Format:{Table|List}]
DISM /Image:<m> /Get-FeatureInfo /FeatureName:<name>
DISM /Image:<m> /Enable-Feature  /FeatureName:<name> [/FeatureName:<name2> ...] [/PackageName:<pkg>] [/Source:<dir>] [/LimitAccess] [/All]
DISM /Image:<m> /Disable-Feature /FeatureName:<name> [/PackageName:<pkg>] [/Remove]
```
- **.NET 3.5 offline:** `/Enable-Feature /FeatureName:NetFx3 /All /LimitAccess /Source:<media>\sources\sxs`.
  - W10UI uses `/Source:.` after expanding the cab.
  - Since Windows 11 build 27965, .NET 3.5 is no longer a feature (W10UI README:26).
  - [High for the command; Medium for the build note]
- **`/All`** also enables required parent features.
  - Without it, the parent check fails with `Error: 50` plus "required parent feature" text (CHEF `windows_feature_dism.rb:219-221`).
  - Matching API error: DISMAPI_E_PARENT_FEATURE_DISABLED 0xC004000D (DAPI:803).
- **Unknown feature name:** 0x800F080C DISMAPI_E_UNKNOWN_FEATURE, "The feature is not present in the package." (DAPI:841). [High]
- **`/Remove`** also deletes the payload. The state becomes `Disabled with Payload Removed`, and re-enabling the feature needs `/Source`. [Medium]

**Packages (.cab / .msu)**
```text
DISM /Image:<m> /Get-Packages [/Format:{Table|List}]
DISM /Image:<m> /Get-PackageInfo {/PackageName:<identity> | /PackagePath:<cab|msu>}
DISM /Image:<m> /Add-Package /PackagePath:<file.cab|file.msu|folder> [/PackagePath:<...> ...] [/IgnoreCheck] [/PreventPending]
DISM /Image:<m> /Remove-Package {/PackageName:<identity> | /PackagePath:<cab>}
```
- **Adding an .msu offline:** pass the combined SSU+LCU `.msu` as is. DISM handles the SSU portion and the PSF payload. [Medium]
  - W10UI also has an "expand" mode, `LCUmsuExpand`, which installs from loose files through update.mum. It is enabled automatically for builds 26052 and later (W10UI README:142-150).
  - The expansion uses `expand.exe -f:*Windows*.cab` and `-f:SSU-*<arch>*.cab` (W10UI.cmd:1112-1141).
  - Microsoft's own procedure adds the .msu directly.
- **A folder as `/PackagePath`:** DISM adds every .cab and .msu in it and also searches subfolders. T11 puts each package in its own folder so the result is deterministic. [Medium]
- **`/IgnoreCheck`** skips the applicability check. **`/PreventPending`** skips the package when the image has pending online actions. [Medium, MEM]
- **Removing a stuck update:** `dism /Image:<disk>:\ /Remove-Package /PackageName:<identity>` (SA `azure/virtual-machines/windows/troubleshoot-stuck-updating-boot-error.md:74,80`). [High]
- **Reverting pending actions:** `dism /Image:C:\ /Cleanup-Image /RevertPendingActions` (SA `windows-client/performance/stop-error-7b-or-inaccessible-boot-device-troubleshooting.md:172`). [High]
- **Checkpoint CUs (Windows 11 24H2 / Server 2025 and later).** [Medium. Source: WS summaries of the Microsoft pages "DISM operating system package servicing" and "Checkpoint cumulative updates and Microsoft Update Catalog usage".]
  - Microsoft's text, as returned by search: "The folder from -PackagePath will be used to discover and install one or more checkpoints as needed. Only the target cumulative update and any prerequisite checkpoint cumulative updates should be in the -PackagePath folder. Cumulative update packages with a revision less than or equal to the target cumulative update will be processed."
  - Each image must take every prior checkpoint before the target. Example: 2024-12 KB5048667 needs checkpoint KB5043080 (26100.1742).
  - Images customized with FODs or language packs need all prior checkpoints plus the target. Mount install.wim and run `/Add-Package` with the latest .msu as the target.
  - Checkpoints apply to install.wim and boot.wim. They do not apply to WinRE.
  - NTLike procedure:
    1. Download every MSU that the Catalog lists for the target KB.
    2. Put them, and nothing else, in `<work>\cu\`.
    3. Run `DISM /Image:<m> /Add-Package /PackagePath:<work>\cu\<target>.msu`.
    4. Fallback for old hosts: add each MSU separately, the checkpoint first.

**Drivers**
```text
DISM /Image:<m> /Get-Drivers [/All] [/Format:{Table|List}]
DISM /Image:<m> /Get-DriverInfo /Driver:<oemN.inf | path.inf>
DISM /Image:<m> /Add-Driver /Driver:<folder | file.inf> [/Recurse] [/ForceUnsigned]
DISM /Image:<m> /Remove-Driver /Driver:<oemN.inf> [/Driver:<oemM.inf> ...]
DISM /Image:<m> /Export-Driver /Destination:<folder>
```
- Without `/All`, only third-party (out-of-box) drivers are listed.
- `/Remove-Driver` takes the published name (`oemN.inf`).
- `/ForceUnsigned` overrides the signature requirement. Use it for testing only (IOT:132, 241).
- [Medium]

**Component store cleanup**
```text
DISM /Image:<m> /Cleanup-Image /StartComponentCleanup [/ResetBase [/Defer]]
DISM /Image:<m> /Cleanup-Image /AnalyzeComponentStore
DISM /Image:<m> /Cleanup-Image /RevertPendingActions
DISM /Image:<m> /Cleanup-Image {/ScanHealth | /CheckHealth | /RestoreHealth [/Source:wim:<file.wim>:<index>] [/LimitAccess]}
```
- **Offline `/StartComponentCleanup /ResetBase`** is supported (WS: `Dism /Image:C:\test\offline /Cleanup-Image /StartComponentCleanup /ResetBase`).
  - After `/ResetBase`, installed updates can no longer be uninstalled.
  - W10UI warns that ResetBase "might break 'Reset this PC'" (README:94).
  - [Medium]
- **Pending operations.** The command fails with `Error: 0x800f0806` / "The operation could not be completed due to pending operations." when the image has pending operations, for example right after NetFx3 was enabled offline (T11 `PendingOperationsTests.cs:11-22`). [High]
  - Detect this before running cleanup. The image is pending if `Windows\WinSxS\pending.xml` or `Windows\WinSxS\reboot.xml` exists (T11 `PendingOperations.cs:10`).
  - It is also pending if a package, feature or capability state ends in "Pending".
- **Registry values W10UI sets for cleanup** (W10UI.cmd:170-171, 1909-1913, 3162-3171).
  - Key: `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SideBySide\Configuration`. For an offline image, use the loaded SOFTWARE hive.
  - REG_DWORD values: `DisableResetbase`, `SupersededActions`, `DisableComponentBackups`.
  - W10UI sets `DisableResetbase=1` before a plain cleanup and 0 before `/ResetBase`. On builds 25380 and later it always sets 1 (README:380).
  - The exact semantics are not documented in any source read. [Medium for the names; Low for the semantics]
- `/AnalyzeComponentStore` with `/Image` is unverified. Only online examples were seen. [Low]

**International settings** [Medium, MEM]
```text
DISM /Image:<m> /Get-Intl
DISM /Image:<m> /Set-AllIntl:<lang>               e.g. fr-FR (UI language, system locale, user locale, input locale)
DISM /Image:<m> /Set-UILang:<lang>
DISM /Image:<m> /Set-UILangFallback:<lang>        (for partially localized LIP languages)
DISM /Image:<m> /Set-SysLocale:<locale>
DISM /Image:<m> /Set-UserLocale:<locale>
DISM /Image:<m> /Set-InputLocale:<langid:layout | lang>[;...]   e.g. 040c:0000040c or fr-FR
DISM /Image:<m> /Set-TimeZone:"<Windows time zone id>"          e.g. "Romance Standard Time" (names as listed by tzutil /l)
DISM /Image:<m> /Set-SKUIntlDefaults:<lang>
DISM /Image:<m> /Set-SysUILang:<lang>             (WinPE only)
DISM /Image:<m> /Gen-LangINI /Distribution:<path> (for WinPE: /Distribution:<WinPE mount>)
DISM /Image:<m> /Set-SetupUILang:<lang> /Distribution:<path>
```
- Microsoft's Dynamic Update sample runs `/Gen-LangINI /distribution:<WinPE mount>` when `<mount>\sources\lang.ini` exists (section 6). [Medium, MEM]

**Other commands**
```text
DISM /Image:<m> /Import-DefaultAppAssociations:<file.xml>      (export is /Online only: /Export-DefaultAppAssociations:<file>)
DISM /Image:<m> /Get-DefaultAppAssociations | /Remove-DefaultAppAssociations
DISM /Image:<m> /Get-CurrentEdition
DISM /Image:<m> /Get-TargetEditions
DISM /Image:<m> /Set-Edition:<EditionID>                        (e.g. Professional, Enterprise; no key needed offline)
DISM /Image:<m> /Set-ProductKey:<XXXXX-XXXXX-XXXXX-XXXXX-XXXXX> (offline images only)
DISM /Image:<m> /Apply-Unattend:<unattend.xml>                  (applies offlineServicing-pass settings)
DISM /Online    /Get-ReservedStorageState | /Set-ReservedStorageState /State:{Enabled|Disabled}
```
- **Reserved storage offline:** whether these commands work with `/Image` is unverified.
  - Offline alternative used by tiny11 (T11 `tiny11maker.ps1:327`, `PolicyCatalog.cs:81`): set REG_DWORD `ShippedWithReserves` = 0 under `HKLM\<offline SOFTWARE>\Microsoft\Windows\CurrentVersion\ReserveManager`.
  - [Medium for the value; Low for its effect on 24H2+]
- **`/Set-Edition`** can only upgrade, to editions listed by `/Get-TargetEditions`. It does not work on WinPE. [Medium, MEM]

### 1.4 Global options and where they apply

"Image-file commands" are Get-ImageInfo, Mount, Unmount, Commit, Export, Split, Apply and Capture. "Servicing commands" are those run with `/Image` or `/Online`.

| Option | Image-file commands | Servicing commands | Evidence / confidence |
|---|---|---|---|
| `/English` | yes | yes | W10UI.cmd:361,483; T11 DismClient.cs:15. High |
| `/LogPath:<file>`, `/LogLevel:<1-4>` | yes | yes | DT ProgressPanel.vb:722; T11 DismClient.cs:20 uses `/LogLevel:2`. High. Levels from MEM (Medium): 1 = errors, 2 = plus warnings, 3 = plus information (default), 4 = plus debug |
| `/ScratchDir:<local dir>` | Accepted with Mount/Unmount (W10UI.cmd:2987-2997), Export (W10UI.cmd:921-922; T11) and Split (DT prepends its base arguments, ProgressPanel.vb:722 and 1891) | yes; used when packages are expanded | Medium. Whether WIM-only operations actually use it is undocumented |
| `/Quiet` | yes | yes | MEM. Medium |
| `/NoRestart` | accepted, no effect | relevant to `/Online` | W10UI.cmd:361. Medium |
| `/Format:{Table\|List}` | not applicable | `/Get-Packages`, `/Get-Features`, `/Get-Capabilities`, `/Get-Drivers`, `/Get-*Info` | CHEF:191. Medium |
| `/WinDir:<relative>`, `/SysDriveDir:<path>` | no | `/Image` only. WinDir is relative to the image root; SysDriveDir is where the BootMgr files are | MEM. Medium |

Scratch directory rules [Medium, MEM]:
- Use a local disk only, never a network share.
- In WinPE the default scratch space is small (32 MB), so always pass `/ScratchDir` there.

---

## 2. Output formats

### 2.1 Process-level conventions

| Item | Rule | Source / confidence |
|---|---|---|
| Encoding | OEM code page when output is redirected; a BOM, if present, wins | T11 ProcessRunner.cs:166; DT ConsoleControl.vb. Medium |
| Line ends | `\r\n`; progress redraws use a bare `\r` | T11 ProcessRunner.cs:96. High |
| Banner | Line 1: `Deployment Image Servicing and Management tool`. Line 2: `Version: <dism file version>` | SA windows-10-upgrade-quick-fixes.md:133-134. High |
| Image version | `Image Version: <ver>` follows the banner for `/Image` and `/Online` commands | SA windows-10-upgrade-quick-fixes.md:136; T11 tests. High |
| Success | `The operation completed successfully.` | SA windows-10-upgrade-quick-fixes.md:139. High |
| Error | `Error: <decimal Win32 \| 0x%08x HRESULT>`, blank line, message, blank line, `The DISM log file can be found at <path>` | SA you-cant-install-features.md:31-34; T11 PendingOperationsTests.cs:19-22. High |
| Exit code | 0 = OK; 3010 = OK, restart needed; anything else is the error value, with HRESULTs as negative Int32 | T11 DismClient.cs:26 and PendingOperationsTests.cs:18. High |
| Labels | `Label : value` (space, colon, space); an empty value ends with ` :` | SA troubleshoot-stuck-updating-boot-error.md:68 (`Install Time :`). High |

### 2.2 Verbatim header, progress and success

Source: SA `windows-client/setup-upgrade-and-drivers/windows-10-upgrade-quick-fixes.md:131-139`. [High]
```text
C:\>DISM.exe /Online /Cleanup-image /Restorehealth

Deployment Image Servicing and Management tool
Version: 10.0.16299.15

Image Version: 10.0.16299.309

[==========================100.0%==========================] The restore operation completed successfully.
The operation completed successfully.
```
Byte stream when redirected [Medium, inferred from T11 ProcessRunner.cs:96]:
- A run of `\r[==   4.0%   ]\r[====  8.0% ...` redraws, ending with `\r[====100.0%====]`.
- Then ` The restore operation completed successfully.\r\n` on the same physical line.

### 2.3 Verbatim error outputs

SA `windows-server/installing-updates-features-roles/you-cant-install-features.md:31-34` [High]:
```text
Error: 0x800f081f
The source files could not be found.
Use the "Source" option to specify the location of the files that are required to restore the feature. For more information
on specifying a source location, see Configure a Windows Repair Source.
```
T11 `tests/Tiny11Builder.Core.Tests/PendingOperationsTests.cs:19-22`. The test describes this as copied from a public report, with exit code -2146498554. [Medium]
```text
Deployment Image Servicing and Management tool
Version: 10.0.26100.8972

Image Version: 10.0.26300.9457


Error: 0x800f0806

The operation could not be completed due to pending operations.

The DISM log file can be found at C:\tiny11\tiny11-c147b000c50344c1b65e8656fc5c38b9\dism.log
```
T11 `AppFlowTests.cs:101-103` (a synthetic fixture) [Medium]:
```text
Error: 50

The request is not supported.

For more information, refer to the log file.
The DISM log file can be found at C:\Windows\Logs\DISM\dism.log
```

### 2.4 /Get-ImageInfo

**Summary, verbatim excerpt** (SA `you-cant-install-features.md:62-77`). The article prints the blocks back to back. [High]
```text
Index : 1
Name : Windows Server 2012 R2 SERVERSTANDARDCORE
Description : Windows Server 2012 R2 SERVERSTANDARDCORE
Size : 6,653,342,051 bytes
Index : 2
Name : Windows Server 2012 R2 SERVERSTANDARD
Description : Windows Server 2012 R2 SERVERSTANDARD
Size : 11,807,528,410 bytes
```
**Full layout as printed by dism.exe** [Medium; RECONSTRUCTED, values are illustrative]. The `Details for image :` line and the blank lines between blocks are from memory, so the parser must not depend on them.
```text
Deployment Image Servicing and Management tool
Version: 10.0.26100.1150

Details for image : D:\sources\install.wim

Index : 1
Name : Windows 11 Home
Description : Windows 11 Home
Size : 18,780,546,229 bytes

Index : 6
Name : Windows 11 Pro
Description : Windows 11 Pro
Size : 18,885,410,238 bytes

The operation completed successfully.
```
**Detail output with `/Index:6`** [Medium; RECONSTRUCTED].

Field names are corroborated by:
- W10UI.cmd:483-494 (`Version : 10.` and `: WindowsPE`).
- T11 DismClient.cs:135-147 (`Version`, `ServicePack Build`, `Size`).
- WS summary of a WinHelpOnline example (`WIM Bootable : No`, `ServicePack Build`).
- Microsoft Q&A (`ProductSuite : Terminal Server` on client media).
- A TenForums thread (`Hal : <undefined>`). Some web pages show this field blank because the angle brackets are swallowed as HTML.

The Created/Modified date format follows the host locale. The ` - ` separator between date and time is from memory and unverified.
```text
Deployment Image Servicing and Management tool
Version: 10.0.26100.1150

Details for image : D:\sources\install.wim

Index : 6
Name : Windows 11 Pro
Description : Windows 11 Pro
Size : 18,885,410,238 bytes
WIM Bootable : No
Architecture : x64
Hal : <undefined>
Version : 10.0.26100
ServicePack Build : 1742
ServicePack Level : 0
Edition : Professional
Installation : Client
ProductType : WinNT
ProductSuite : Terminal Server
System Root : WINDOWS
Directories : 26503
Files : 111943
Created : 9/6/2024 - 3:44:05 AM
Modified : 9/6/2024 - 4:12:13 AM
Languages :
        en-US (Default)

The operation completed successfully.
```
- **boot.wim index 2** differs in these fields: `Name : Microsoft Windows Setup (amd64)`, `WIM Bootable : Yes`, `Edition : WindowsPE` and `Installation : WindowsPE`. W10UI.cmd:494 detects WinPE with `find /i ": WindowsPE"`. [Medium]
- **Architecture** values seen: `x86`, `x64`, `ARM64`. T11 CompatibilityTests.cs:41 uses `ARM64`, and T11 maps `amd64` to `x64`. [Medium]
- **Full build number** = `Version` + `.` + `ServicePack Build`, for example 10.0.26100.1742 (T11 DismClient.cs:144).
  - These values are written when the WIM is created and can be stale (WS, elevenforum).
  - When the exact build matters, verify it from `Windows\System32\ntoskrnl.exe` or from `/Get-Packages`.
  - [Medium]
- **Multi-language images** list one language per indented line under `Languages :`. The default language carries ` (Default)`. [Medium]

### 2.5 /Get-MountedImageInfo

RECONSTRUCTED. [Medium] Corroborated by:
- A Microsoft Q&A snippet showing `Mounted images:`, `Mount Dir : C:\Mount`, `Mounted Read/Write : Yes` and `Status : Needs Remount`.
- The field list (Mount Dir, Image File, Image Index, Mounted Read/Write, Status) from the WS summary of "Take Inventory of an Image or Component Using DISM".
- The status values in DAPI:109-114.
```text
Deployment Image Servicing and Management tool
Version: 10.0.26100.1150

Mounted images:

Mount Dir : C:\NTLike\mnt\os
Image File : C:\NTLike\work\install.wim
Image Index : 6
Mounted Read/Write : Yes
Status : Ok

Mount Dir : C:\NTLike\mnt\re
Image File : C:\NTLike\work\winre.wim
Image Index : 1
Mounted Read/Write : No
Status : Needs Remount

The operation completed successfully.
```
- Status values:
  - `Ok`. The documentation table writes "OK", so compare case-insensitively.
  - `Needs Remount`, for example after a host reboot.
  - `Invalid`.
- With nothing mounted, dism prints a "No mounted images found." line. That text is from memory. [Low]

### 2.6 /Get-ProvisionedAppxPackages

RECONSTRUCTED. [Medium] The `Regions` line is unverified. Corroborated by:
- The labels parsed in DT MainForm.vb:3141-3150.
- A Windows 8 blog sample quoted by WS: `DisplayName : microsoft.alarms`, `Version : 1.0.0.40`, `Architecture : neutral`, `ResourceId : neutral`, `PackageName : microsoft.alarms_1.0.0.40_neutral_neutral_8wekyb3d8bbwe`.
```text
DisplayName : Microsoft.WindowsCalculator
Version : 2021.2405.2.0
Architecture : neutral
ResourceId : ~
PackageName : Microsoft.WindowsCalculator_2021.2405.2.0_neutral_~_8wekyb3d8bbwe
Regions : all

DisplayName : Microsoft.WindowsTerminal
Version : 3001.20.10971.0
Architecture : neutral
ResourceId : ~
PackageName : Microsoft.WindowsTerminal_3001.20.10971.0_neutral_~_8wekyb3d8bbwe
Regions : all
```

### 2.7 /Get-Capabilities

RECONSTRUCTED. [Medium] The labels come from SALT win_dism.py (`Capability Identity : (.*)\r\n` and `State : ...`) and DT MainForm.vb:3294-3299. The `Capability listing:` header is from memory.
```text
Capability listing:

Capability Identity : App.StepsRecorder~~~~0.0.1.0
State : Installed

Capability Identity : Browser.InternetExplorer~~~~0.0.11.0
State : Not Present

The operation completed successfully.
```
- **States:** `Installed`, `Not Present`, `Install Pending`, `Uninstall Pending`, `Staged`, `Superseded`, `Partially Installed`, `Removed` (DT `Utilities/DT_Utils.vb:125-145`). [High]
- **Only `Not Present` proves absence.** `Uninstall Pending` means the removal is deferred (T11 DismClient.cs:106-112).

### 2.8 /Get-Features (list and /Format:Table)

RECONSTRUCTED. [Medium] The labels come from DT MainForm.vb:3014-3019. The table split rule `\s+[|]\s+` and the states come from CHEF:191-216.
```text
Features listing for package : Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1

Feature Name : Printing-PrintToPDFServices-Features
State : Enabled

Feature Name : NetFx3
State : Disabled with Payload Removed

The operation completed successfully.
```
```text
Features listing for package : Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1

------------------------------------------- | -----------------------------
Feature Name                                | State
------------------------------------------- | -----------------------------
Printing-PrintToPDFServices-Features        | Enabled
NetFx3                                      | Disabled with Payload Removed
```
- **States:** `Enabled`, `Enable Pending`, `Disabled`, `Disable Pending`, `Disabled with Payload Removed` (CHEF). [High]
- **Parsing the table:**
  - Drop blank lines.
  - Drop rows made only of `-`, `|` and spaces.
  - Drop the `Feature Name | State` header row.
  - Split every remaining row on `\s+\|\s+`.

### 2.9 /Get-Packages

Verbatim block from SA `azure/virtual-machines/windows/troubleshoot-stuck-updating-boot-error.md:65-68` [High]. The command there is `dism /image:F:\ /get-packages > c:\temp\Patch_level.txt` (line 59). The `Packages listing:` header and the Install Time format are unverified.
```text
Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~17134.345.1.5
State : Install Pending
Release Type : Security Update
Install Time :
```
- **Release Type values** (DT DT_Utils.vb:339+): Critical Update, Driver, Feature Pack, Hotfix, Security Update, Software Update, Update, Update Rollup, Language Pack, Foundation, Service Pack, Product, Local Pack, Other, OnDemand Pack. [High that a parser expects them; Medium that the list is complete]

### 2.10 /Get-Drivers

RECONSTRUCTED. [Medium] The header lines are quoted by WS from a 2011 ITPro Today answer: "Obtaining list of 3rd party drivers from the driver store" and "Driver packages listing". The labels come from DT MainForm.vb:3357-3385.
```text
Obtaining list of 3rd party drivers from the driver store...

Driver packages listing:

Published Name : oem0.inf
Original File Name : iastorvd.inf
Inbox : No
Class Name : SCSIAdapter
Provider Name : Intel Corporation
Date : 10/7/2021
Version : 18.6.1.1016

The operation completed successfully.
```

### 2.11 Parser rules for NTLike (C#)

These rules are derived from the samples above. [Medium]
```csharp
// Line splitting: treat \r, \n and \r\n as terminators (progress redraws use a bare \r).
static readonly Regex Progress  = new(@"^\[(?<bar>[=\s]*?)(?<pct>\d{1,3}(?:[.,]\d+)?)%[=\s]*\](?<tail>.*)$");
static readonly Regex ErrorLine = new(@"^Error:\s*(?<code>0x[0-9A-Fa-f]{1,8}|\d+)\s*$");
static readonly Regex LogLine   = new(@"^The DISM log file can be found at (?<path>.+?)\s*$");
static readonly Regex ImageVer  = new(@"^Image Version:\s*(?<v>\S+)\s*$");
static readonly Regex KeyValue  = new(@"^(?<k>[A-Za-z][A-Za-z0-9 /()._-]*?)\s+:(?:\s(?<v>.*))?$"); // space before ':' required
const string Success = "The operation completed successfully.";
// "Version: x" (banner) and "Image Version: x" do NOT match KeyValue (no space before ':').
// The lazy key stops at the FIRST " :", so values containing ':' (paths) stay intact.
// Lines starting with whitespace after "Languages :" are continuation values.
// Blocks are separated by blank lines; also tolerate missing blank lines (the SA sample prints blocks
// back-to-back): a repeated first key ("Index", "Package Identity", ...) starts a new block.
// Size: keep digits only -> long (separators vary). Exit code: uint u = unchecked((uint)exitCode).
```

---

## 3. Error codes

How to read the table:
- The "Exit (Int32)" column is the process exit code.
- dism.exe prints Win32 errors in decimal and other HRESULTs in hex.
- 0x8007xxxx (`HRESULT_FROM_WIN32`) values usually appear as the decimal Win32 code: "Error: 5", "Error: 87", or KB titles such as "error 87" and "error code 5". This rule is inferred from the samples above and the SA KB titles. [Medium]

| Code | Exit (Int32) | Name | Meaning | Typical DISM cause and remediation | Source / conf. |
|---|---|---|---|---|---|
| 0x800F081F | -2146498529 | CBS_E_SOURCE_MISSING | "The source files could not be found." | Feature or FOD payload missing. Pass `/Source:<matching sxs or FOD repo> /LimitAccess`; online, repair the component store | SA you-cant-install-features.md:31-34; SA dotnet-framework-35-installation-error.md:231. High |
| 0x800F0906 | -2146498298 | CBS_E_DOWNLOAD_FAILURE | "The source files could not be downloaded." | No Windows Update access. Use a local `/Source` | SA dotnet-framework-35-installation-error.md:230; SA fix-windows-update-errors.md:56. High |
| 0x800F0907 | -2146498297 | CBS_E_GROUPPOLICY_DISALLOWED | Network policy blocks the download | Configure the GPO for optional component installation, or use `/Source` | SA dotnet-framework-35-installation-error.md:232. High |
| 0x800F0922 | -2146498270 | CBS_E_INSTALLERS_FAILED | An advanced installer or servicing step failed | Online: SA cites SPP folder permissions and a corrupted scheduled task. Offline: read the CBS.log under `<mount>\Windows\Logs\CBS` (path from MEM) | SA common-windows-update-errors.md:225-229; SA error-0x800f0922-installing-windows-updates.md:17. High; offline advice Low |
| 0x800F0954 | -2146498220 | CBS_E_NO_OPTIONAL_CONTENT_FOUND_ON_UPDATE_SERVERS | FOD content not found on the update server (WSUS) | `/Source` plus `/LimitAccess` | SA cant-install-openssh-features.md:33. High |
| 0x800F0950 | -2146498224 | Only "(COMException)" in SA | Failure in Add-Capability or Enable-Feature | Same as 0x800F0954: use a matching local source | SA cant-install-openssh-features.md:34. Medium; name unverified |
| 0x800F0838 | -2146498504 | Name unverified | Post-checkpoint CU applied without its checkpoint | Install the checkpoint CU first, or put it next to the target MSU | SA frequently-asked-questions-windows-update-issues.md:42 (ms.date 12/18/2026); WS. Medium |
| 0x800F0823 | -2146498525 | CBS_E_NEW_SERVICING_STACK_REQUIRED | The package needs a newer servicing stack | Add the SSU or combined CU first, then retry. IOT's tip is to run Add-WindowsPackage a second time | SA troubleshoot-windows-update-error-0x800f0823.md:24-27; IOT:154-159. High |
| 0x800F0985 | -2146498171 | PSFX_E_APPLY_REVERSE_DELTA_FAILED | A PSF delta could not be applied | Use clean or newer base media. SA lists it among errors that need an in-place upgrade on running systems | SA windows-update-errors-requiring-in-place-upgrade.md:59. High |
| 0x800F0806 | -2146498554 | CBS_E_PENDING | Pending operations | Order the steps so cleanup runs before NetFx3; or `/RevertPendingActions` | T11 PendingOperationsTests.cs; MEM (Microsoft sample script). High |
| 0x800F082F | -2146498513 | Not verified | Reported alongside pending or interrupted servicing | Treat like CBS_E_PENDING; read dism.log | Low |
| 0x800F0820 | -2146498528 | Not verified (believed to be CBS_E_CANCEL) | Operation cancelled | Retry without interruption | Low |
| 0x800F0805 | -2146498555 | CBS_E_INVALID_PACKAGE | "The specific package is not valid Windows package." | Wrong architecture or build, or a damaged cab. Online case in SA: a missing PackageIndex registry value | SA error-0x800f0805-server-manager-dism-fail-list-available-features.md:30-43. High |
| 0x800F080C | -2146498548 | DISMAPI_E_UNKNOWN_FEATURE | "The feature is not present in the package." | Check names with `/Get-Features` | DAPI:841. High |
| 0x800F0831 | -2146498511 | CBS_E_STORE_CORRUPTION | Component store corrupted | `/Cleanup-Image /RestoreHealth /Source:wim:<file>:<index> /LimitAccess` | SA common-windows-update-errors.md:141-145. High |
| 0x8007007E | -2147024770 | ERROR_MOD_NOT_FOUND (126) | "The specified module could not be found." | Known harmless failure when the combined CU is added to WinRE/WinPE (Microsoft sample script) | W32 0-499:1240 for the name (High); MEM for the context (Medium) |
| 0xC1420117 | -1052638953 | WIMGAPI, name not available | "The directory could not be completely unmounted ... applications that still have files opened within the mount directory." | Close Explorer and AV handles and retry. If that fails, `/Discard` then `/Cleanup-Mountpoints` | WS. Medium |
| 0xC1420127 | -1052638937 | WIMGAPI | Image already mounted read/write | Check `/Get-MountedImageInfo`; unmount the other mount first | WS (third-party page). Low |
| 0xC142011C | -1052638948 | WIMGAPI | Mount-related; meaning not verified | Read dism.log | Low |
| 0xC1420121 | -1052638943 | WIMGAPI | Seen as "Failed to mount WIM file ...\SafeOS\winre.wim" | n/a | SA troubleshoot-windows-update-error-0x80070002.md:158. High for the occurrence; Low for the meaning |
| 0xC1510111 | -1051655919 | DISM | Commonly reported text: "You do not have permissions to mount and modify this image." (read-only WIM) | Clear the read-only attribute, or mount with `/ReadOnly` | MEM. Low |
| 0xC1510114 | -1051655916 | DISMAPI_E_NEEDS_REMOUNT | "The image needs to be remounted before any servicing operation." | `/Remount-Image` | DAPI:832. High |
| 0x80070005 / 5 | -2147024891 / 5 | E_ACCESSDENIED / ERROR_ACCESS_DENIED | "Access is denied." | Not elevated, AV interference, or ACLs. For Apply-Image of a WSL capture, use `/EA` (KB3179598) | SA common-windows-update-errors.md:147-151; W32 0-499:83. High |
| 0x8007000D / 13 | -2147024883 | ERROR_INVALID_DATA | "The data is invalid." | Corrupt package or WIM; download again | SA windows-update-errors-requiring-in-place-upgrade.md:46; W32 0-499:187. High |
| 0x80070002 / 2 | -2147024894 | ERROR_FILE_NOT_FOUND | "The system cannot find the file specified." | Bad path (quote paths) or missing package file | SA fix-windows-update-errors.md:35; W32 0-499:44. High |
| 0x80070003 / 3 | -2147024893 | ERROR_PATH_NOT_FOUND | "The system cannot find the path specified." | Mount or scratch directory missing; search CBS.log for `, error` | SA common-windows-update-errors.md:159-163; W32 0-499:57. High |
| 0x800700B7 / 183 | -2147024713 | ERROR_ALREADY_EXISTS | "Cannot create a file when that file already exists." | Destination already exists, for example a reused mount directory or an existing export target | W32 0-499:1825. High for the name; Low for the DISM context |
| 0x80073CF2 | -2147009294 | ERROR_INSTALL_INVALID_PACKAGE (15602) | "Package data is invalid." | Corrupt or unsigned appx, or an incomplete dependency set | W32 12000-15999:4802; W32 appxpkg/troubleshooting.md:62-70. High |
| 87 | 87 | ERROR_INVALID_PARAMETER | "The parameter is incorrect." | Unknown or misspelled option; option not valid for the target; Compact OS apply with an old DISM; `/Optimize` probe failure (T11) | W32 0-499:889; SA dism-error-87-apply-windows-10-image.md. High |
| 50 | 50 | ERROR_NOT_SUPPORTED | "The request is not supported." | Parent feature disabled (add `/All`), or the option is not supported for this image type | W32 0-499:512; CHEF:221; T11 fixture. High |
| 11 | 11 | ERROR_BAD_FORMAT | "An attempt was made to load a program with an incorrect format." | 32-bit DISM against a 64-bit OS, or a package for the wrong architecture (MEM) | W32 0-499:161. High for the name; Low for the context |
| 112 | 112 | ERROR_DISK_FULL | "There is not enough space on the disk." | The scratch, mount or export volume is full. Put `/ScratchDir` on a large local volume | W32 0-499:1084. High |
| 740 | 740 | ERROR_ELEVATION_REQUIRED | "The requested operation requires elevation." | Run elevated | W32 500-999:2566. High |
| 1392 | 1392 | ERROR_FILE_CORRUPT (0x80070570) | "The file or directory is corrupted and unreadable." | Corrupt WIM, ESD or media. Use `/CheckIntegrity` and copy the source again | W32 1300-1699:1201; SA common-windows-update-errors.md:153-157. High |
| 1450 | 1450 | ERROR_NO_SYSTEM_RESOURCES | "Insufficient system resources exist to complete the requested service." | Low memory or paged pool during large mounts. Run fewer parallel jobs | W32 1300-1699:1955. High for the name |
| 1726 | 1726 | RPC_S_CALL_FAILED | "The remote procedure call failed." | DismHost.exe died (AV or crash). Retry and check dism.log | W32 1700-3999:356. High for the name; Low for the context |
| 3010 | 3010 | ERROR_SUCCESS_REBOOT_REQUIRED | Success; a restart is needed | Treat as success | W32 1700-3999:2735. High |
| 1641 | 1641 | ERROR_SUCCESS_REBOOT_INITIATED | Success; a restart was started | Treat as success (online only) | W32 1300-1699:2852. High |
| 4350 | 4350 | ERROR_FILE_OFFLINE | "This file is currently not available for use on this computer." | `/Optimize` mount on a host without support. Mount again without `/Optimize` | W32 4000-5999:1136; T11. High |
| 0x80070BC9 | -2147021879 | ERROR_FAIL_REBOOT_REQUIRED | "The requested operation failed. Restart the system to roll back changes made." | Online: restart. Offline: `/RevertPendingActions` | SA common-windows-update-errors.md:39-43, 231-235. High |

Other verified names that are useful when reading logs:
- From SA `windows-update-errors-requiring-in-place-upgrade.md:46-70`, `fix-windows-update-errors.md:35-56` and `common-windows-update-errors.md:117-175`:
  - 0x800F0830 CBS_E_IMAGE_UNSERVICEABLE
  - 0x80073712 ERROR_SXS_COMPONENT_STORE_CORRUPT
  - 0x800F0911 CBS_E_SOURCE_MODIFIED
  - 0x8007371B ERROR_SXS_TRANSACTION_CLOSURE_INCOMPLETE
  - 0x80073701 ERROR_SXS_ASSEMBLY_MISSING
  - 0x800F0821 CBS_E_ABORT (CBS transaction timeout)
  - 0x800F0825 CBS_E_CANNOT_UNINSTALL
  - 0x800F0920 CBS_E_HANG_DETECTED
- PSFX_E_* codes from the same sources:
  - 0x800F0982 MATCHING_COMPONENT_NOT_FOUND
  - 0x800F0984 MATCHING_BINARY_MISSING
  - 0x800F0986 APPLY_FORWARD_DELTA_FAILED
  - 0x800F0987 NULL_DELTA_HYDRATION_FAILED
  - 0x800F0988 INVALID_DELTA_COMBINATION
  - 0x800F0989 REVERSE_DELTA_MISSING
  - 0x800F0991 MISSING_PAYLOAD_FILE
- DISM API codes (DAPI:701-851):
  - 0xC0040001 DISMAPI_E_DISMAPI_NOT_INITIALIZED
  - 0xC0040007 DISMAPI_E_UNABLE_TO_UNMOUNT_IMAGE_PATH
  - 0xC004000A to 0xC004000C (OPEN_HANDLES_UNABLE_TO_UNMOUNT/MOUNT/REMOUNT_IMAGE_PATH)
  - 0x800F0902 DISMAPI_E_BUSY: "The current package and feature servicing infrastructure is busy. Wait a bit and try the operation again."

---

## 4. Bootable ISO creation

### 4.1 Boot files on Windows media

| Media path | Role | Source |
|---|---|---|
| `boot\etfsboot.com` | BIOS El Torito boot sector (PlatformId 0) | SA KB947024; BUW:8-9. High |
| `efi\microsoft\boot\efisys.bin` | UEFI El Torito image: a FAT image containing the boot loader. Shows "Press any key to boot from CD or DVD" | BUW:18-21, 198. High |
| `efi\microsoft\boot\efisys_noprompt.bin` | Same, without the prompt (unattended or VM use) | BUW:18-21, 201. High |
| `efi\boot\bootx64.efi` or `bootaa64.efi`, and `bootmgr.efi` | Loose UEFI loaders, used when booting from a USB copy | SB:869-886. High |
| boot.wim `Windows\Boot\DVD\EFI\en-US\efisys.bin` and `efisys_noprompt.bin` | Serviced copies, updated by CUs | W10UI.cmd:2953-2954. High |
| boot.wim `Windows\Boot\DVD_EX\EFI\en-US\efisys_EX.bin` and `efisys_noprompt_EX.bin` | 2023 CA versions | W10UI.cmd:2966-2967; SB:889-891. High |
| boot.wim `Windows\Boot\EFI_EX\bootmgfw_EX.efi` and `bootmgr_EX.efi` | 2023 CA loaders | SB:875-886; W10UI.cmd:2962-2965. High |
| boot.wim `Windows\Boot\FONTS_EX\*_EX.ttf` | 2023 CA boot fonts | SB:893-908. High |
| ADK `...\Oscdimg\etfsboot.com`, `efisys.bin`, `efisys_noprompt.bin`, `efisys_EX.bin`, and probably `efisys_noprompt_EX.bin` | ADK copies | KB947024 path pattern; WS (copype error "Unable to copy boot sector file ...\Oscdimg\efisys_EX.bin"). Medium |

### 4.2 Windows UEFI CA 2023 ("_EX") media: when and how

**Background**
- BlackLotus is CVE-2023-24932.
- KB5025885 covers revoking boot managers signed by "Microsoft Windows Production PCA 2011".
- KB5053484 covers updating media (W10UI README, option `UpdtBootFiles`).
- The 2011 Microsoft Secure Boot certificates expire during 2026. [Medium, MEM]

**Situation in December 2026** [Medium]
- A device whose DBX revokes PCA 2011 boots only media whose UEFI loader is signed with "Windows UEFI CA 2023".
- A device whose DB lacks Windows UEFI CA 2023 (never updated, or firmware reset to factory keys) boots only PCA 2011 media.
- One ISO carries one UEFI loader, so NTLike needs a choice per build.

**Recommended default:** build 2023 media when the source boot.wim contains `Windows\Boot\EFI_EX` (media with 2024-4B or later updates). Keep a "legacy PCA 2011" option for older fleets.

**Detection**
- **Does a device trust the 2023 CA?** Use the KB5025885 check (MEM): `[System.Text.Encoding]::ASCII.GetString((Get-SecureBootUEFI db).bytes) -match 'Windows UEFI CA 2023'`. [Medium]
- **Which CA signed a media loader?** Read the Authenticode chain of `efi\boot\bootx64.efi`.
  - 2023 media chains to "Windows UEFI CA 2023". Legacy media chains to "Microsoft Windows Production PCA 2011".
  - `Get-AuthenticodeSignature` reads PE/EFI signatures.
  - [Medium]
- **Which CA signed the ISO's El Torito image?** `efisys*.bin` is a FAT image. Either record which file NTLike copied, or extract `EFI\BOOT\BOOTX64.EFI` from the FAT image and check its signature. [Medium]
- **Can this source produce 2023 media?** `Test-Path <boot.wim mount>\Windows\Boot\EFI_EX\bootmgfw_EX.efi`, and check that `DVD_EX` and `FONTS_EX` exist too. This is the precondition the Microsoft script checks (SB:852-863). [High]

**Procedure** (Microsoft SB `Make2023BootableMedia.ps1`; it mounts boot.wim index 1 read-only, on NTFS):
1. Copy `EFI_EX\bootmgfw_EX.efi` to `<media>\efi\boot\bootx64.efi`, or to `bootaa64.efi` on ARM64 (SB:869-877).
2. Copy `EFI_EX\bootmgr_EX.efi` to `<media>\bootmgr.efi`, if it exists (SB:879-886).
   - Microsoft's comment: "this file technically is not signed with the 'Windows UEFI CA 2023' certificate, but if present in the update, it should be copied."
3. Copy `DVD_EX\EFI\en-US\efisys_EX.bin` to `<media>\efi\microsoft\boot\efisys_ex.bin` (SB:889-891).
   - W10UI instead overwrites `efisys.bin` and `efisys_noprompt.bin` with the `_EX` files (W10UI.cmd:2966-2967).
4. Fonts (SB:893-908):
   1. Copy `FONTS_EX\*` to `efi\microsoft\boot\fonts_ex`.
   2. Rename `*_EX.ttf` to `*.ttf`.
   3. Copy the files over `efi\microsoft\boot\fonts`.
   4. Delete `fonts_ex`.
5. Copy `Windows\Boot\EFI\boot.stl` to `<media>\EFI\Microsoft\Boot\boot.stl`, if present (SB:910-918).
6. Build the ISO. Verbatim argument string from SB:957-960 (it has **no `-m`**):
```text
-l$global:ISO_Label -t$timestamp -bootdata:2#p0,e,b$global:Temp_Media_To_Update_Path\boot\etfsboot.com#pEF,e,b$global:Temp_Media_To_Update_Path\efi\microsoft\boot\efisys_ex.bin -u2 -udfver102 -o $global:Temp_Media_To_Update_Path "$($ISOPath)"
```
   - `$timestamp = Get-Date -Format "MM/dd/yyyy,HH:mm:ss"`.
   - The default label is "WIN2023PCAISO".

**Other notes**
- ADK 10.1.26100.2454 (Dec 2024): `copype` stages the 2023 CA binaries, and `MakeWinPEMedia` gained `/bootex`.
- ADK 10.1.28000.1 (Nov 2025): bootex is the default.
- Both points are from WS. [Medium]
- `cdboot_EX.efi` was not found in any source read. Do not depend on it.
- BIOS boot (`etfsboot.com` then `bootmgr`) is not affected by Secure Boot.

### 4.3 oscdimg flags

Verbatim KB947024 command (SA `windows-server/setup-upgrade-and-drivers/create-iso-image-for-uefi-platforms.md:46-48`, ms.date 02/12/2026). The article wraps the line inside `-bootdata`; joined, it reads:
```text
oscdimg -m -o -u2 -udfver102 -bootdata:2#p0,e,bc:\winpe_x64\etfsboot.com#pEF,e,bc:\winpe_x64\efisys.bin c:\winpe_x64\ISO c:\winpe_x64\winpeuefi.iso
```

| Flag | Meaning | Source / conf. |
|---|---|---|
| `-m` | "Ignores the maximum size limit of the image." Needed for media over 4.7 GB | SA KB947024:59. High |
| `-o` | "Optimizes storage by encoding duplicate files only one time." | SA KB947024:61. High |
| `-u2` | "Produces an ISO image that has only the Universal Disk Format (UDF) file system on it." | SA KB947024:62-63. High |
| `-udfver102` | "Specifies the UDF version 1.02 format." | SA KB947024:64-65. High |
| `-bootdata:<n>#<entry>#<entry>` | Multi-boot catalog. `p0` = BIOS, `pEF` = UEFI, `b<file>` = boot image. KB947024:82 describes `e` as "Specifies the floppy disk emulation in the El Torito catalog"; in practice it means no emulation | SA KB947024:73-90; W10UI.cmd:3855-3861. High |
| `-bootdata:1#pEF,e,b<efisys>` | UEFI only: ARM64, or media without `etfsboot.com` | W10UI.cmd:3851-3858. High |
| `-l<label>` | Volume label, with no space after `-l`. BUW enforces `^[A-Za-z0-9_\-]{1,32}$`. Without it oscdimg writes `DVD_ROM` | BUW:55-58, 249-252. Medium |
| `-t<MM/dd/yyyy,HH:mm:ss>` | Timestamp applied to every file | SB:957-960. High |
| `-h` | Include hidden files and directories | MEM. Medium |
| `-yo<bootorder.txt>` | File that sets the layout order, putting the listed boot files first | MEM. Low |
| `-b<file>` with `-p<id>` and `-e` | Single boot entry (legacy form) | MEM. Medium |
| Exit code | 0 means success. Also check that the ISO exists afterwards | BUW:333-343. High |

Commands for NTLike:
```text
REM BIOS + UEFI, prompt-less
"%OSCDIMG%" -m -o -u2 -udfver102 -lNTLIKE_X64 -bootdata:2#p0,e,b"C:\w\media\boot\etfsboot.com"#pEF,e,b"C:\w\media\efi\microsoft\boot\efisys_noprompt.bin" "C:\w\media" "C:\w\out\ntlike.iso"
REM UEFI only (ARM64)
"%OSCDIMG%" -m -o -u2 -udfver102 -lNTLIKE_A64 -bootdata:1#pEF,e,b"C:\w\media\efi\microsoft\boot\efisys.bin" "C:\w\media" "C:\w\out\ntlike-arm64.iso"
```
- Quoting inside `-bootdata` follows W10UI (`b".\boot\etfsboot.com"`).
- A short work path without spaces is safer still. [Medium]

### 4.4 ADK locations [High]

- **Kit root:**
  - Read `KitsRoot10` from `HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots`.
  - Fall back to `HKLM\SOFTWARE\Microsoft\Windows Kits\Installed Roots` (W10UI.cmd:3592-3604; BUW:289-290).
  - The usual value is `C:\Program Files (x86)\Windows Kits\10\`.
- **oscdimg:** `<KitsRoot10>Assessment and Deployment Kit\Deployment Tools\{amd64|arm64|x86}\Oscdimg\oscdimg.exe` (BUW:291-292; SB:223; T11 `tiny11maker.ps1:442-447`).
- **DISM:** `<KitsRoot10>Assessment and Deployment Kit\Deployment Tools\{amd64|arm64}\DISM\dism.exe` (T11 ToolLocator.cs).
- **Choosing the folder:** go by host architecture. `PROCESSOR_ARCHITECTURE` ARM64 maps to arm64, x86 to x86, anything else to amd64 (BUW:291).
- **Validating the binary:** the signed ADK oscdimg 2.56 has OriginalFilename "TARGETNAMEWITHEXTENSION" and ProductName "OSCDIMG" (T11 ToolLocator.cs:131). Do not validate it by OriginalFilename.
- **Sources outside the ADK** (avoid by default):
  - The winget package `Microsoft.OSCDIMG` (BUW:264-324).
  - The Microsoft symbol-server URLs pinned with SHA256 in SB:94-96. SB:87 notes these binaries are not signed.

### 4.5 No-ADK fallback: IMAPI2FS from Windows PowerShell 5.1

API facts (SDK):
- `FsiFileSystemUDF` = 4 (`ne-imapi2fs-fsifilesystems.md`).
- `PlatformId`: 0 = x86/BIOS, 0xEF = EFI (`ne-imapi2fs-platformid.md`).
- `EmulationType` 0 = no emulation (`ne-imapi2fs-emulationtype.md`).
- `UDFRevision` 0x102 = UDF 1.02 (`nf-imapi2fs-ifilesystemimage-put_udfrevision.md`).
- `FreeMediaBlocks` 0 = unlimited. The default is 332,800 blocks (a CD); larger content fails with IMAPI_E_IMAGE_TOO_BIG 0xC0AAB121 (`nf-imapi2fs-ifilesystemimage-put_freemediablocks.md:61-83`).
- `BootImageOptionsArray` needs IFileSystemImage2 (Vista SP1 or later).
- `VolumeName` "is limited to 15 characters" (`nf-imapi2fs-ifilesystemimage-put_volumename.md:87`).

Prior art: W10UI.cmd:3979-4002 (AveYo's DIR2ISO).

The script below is a new sketch, not a copy. Add-Type in PowerShell 5.1 compiles C# 5, so the code avoids `$""` strings and `=>` members.
```powershell
#requires -Version 5.1
param([Parameter(Mandatory)][string]$MediaDir, [Parameter(Mandatory)][string]$IsoPath,
      [string]$Label = 'NTLIKE', [string]$EfiImage = 'efi\microsoft\boot\efisys_noprompt.bin')
$ErrorActionPreference = 'Stop'
$MediaDir = (Resolve-Path -LiteralPath $MediaDir).ProviderPath
if (-not ('NtLike.IsoStream' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
namespace NtLike {
  public static class IsoStream {
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateStreamOnFileEx(string pszFile, uint grfMode, uint dwAttributes,
        bool fCreate, IStream pstmTemplate, out IStream ppstm);
    // grfMode 0x1001 = STGM_CREATE | STGM_WRITE ; dwAttributes 0x80 = FILE_ATTRIBUTE_NORMAL
    public static void Save(object imageStream, string path, int blockSize, int totalBlocks) {
      IStream src = (IStream)imageStream; IStream dst;
      SHCreateStreamOnFileEx(path, 0x1001, 0x80, true, null, out dst);
      try {
        long remaining = (long)blockSize * totalBlocks;
        long chunk = (long)blockSize * 1024;          // 2 MiB with 2048-byte blocks
        while (remaining > 0) {
          long n = remaining < chunk ? remaining : chunk;
          src.CopyTo(dst, n, IntPtr.Zero, IntPtr.Zero);
          remaining -= n;
        }
        dst.Commit(0);                                 // STGC_DEFAULT
      } finally { Marshal.ReleaseComObject(dst); }
    }
  }
}
'@
}
$boot = @()
$entries = @(@{ File = 'boot\etfsboot.com'; Platform = 0 }, @{ File = $EfiImage; Platform = 0xEF })
foreach ($e in $entries) {
  $file = Join-Path $MediaDir $e.File
  if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
    if ($e.Platform -eq 0xEF) { throw "Missing $file" } else { continue }   # BIOS entry is optional (ARM64)
  }
  $bin = New-Object -ComObject ADODB.Stream; $bin.Open(); $bin.Type = 1; $bin.LoadFromFile($file)  # 1 = adTypeBinary
  $opt = New-Object -ComObject IMAPI2FS.BootOptions
  $opt.AssignBootImage($bin.psobject.BaseObject)
  $opt.Manufacturer = 'Microsoft'; $opt.PlatformId = $e.Platform; $opt.Emulation = 0
  $boot += $opt.psobject.BaseObject
}
$fsi = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
$fsi.FileSystemsToCreate = 4          # UDF only (like oscdimg -u2)
$fsi.UDFRevision = 0x102              # like -udfver102
$fsi.FreeMediaBlocks = 0              # no media size limit (like -m)
$fsi.VolumeName = $Label.Substring(0, [Math]::Min(15, $Label.Length))
$fsi.BootImageOptionsArray = $boot
$fsi.Root.AddTree($MediaDir, $false)  # $false = add the folder's contents, not the folder itself
$result = $fsi.CreateResultImage()
[NtLike.IsoStream]::Save($result.ImageStream, $IsoPath, $result.BlockSize, $result.TotalBlocks)
[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($fsi); [GC]::Collect(); [GC]::WaitForPendingFinalizers()
```
Notes:
- **Passing the stream:** W10UI passes `[ref]$obj.ImageStream` to a `ref object` parameter. If passing the property value directly fails on some host, switch to that form. [Medium]
- **Boot images:** `ADODB.Stream` provides the IStream for `AssignBootImage`, exactly as W10UI does. [High]
- **Size:** IMAPI2FS has no duplicate-file encoding (no equivalent of `-o`), so the ISO can be larger than oscdimg's. [Medium]
- **From .NET 10:** the same COM objects can be used directly on an STA thread through `Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage")`. Late binding with `dynamic` on .NET 10 is unverified; prefer typed interop interfaces. [Low]

---

## 5. Media handling in PowerShell 5.1

### 5.1 Mount an ISO
```powershell
$iso = (Resolve-Path -LiteralPath $IsoPath).ProviderPath            # ImagePath must be absolute
$img = Get-DiskImage -ImagePath $iso
if (-not $img.Attached) { $img = Mount-DiskImage -ImagePath $iso -PassThru }
$letter = $null
for ($i = 0; $i -lt 20 -and -not $letter; $i++) {                    # the letter can appear late
  $letter = ($img | Get-Volume).DriveLetter
  if (-not $letter) { Start-Sleep -Milliseconds 500 }
}
if (-not $letter) { throw "ISO mounted without a drive letter (automount disabled?)" }
$src   = "$($letter):\"
$label = (Get-Volume -DriveLetter $letter).FileSystemLabel           # e.g. reuse as the ISO label
# ... work ...
Dismount-DiskImage -ImagePath $iso | Out-Null
```
Evidence:
- SB:367-377: `Mount-DiskImage -ImagePath $localIsoPath -PassThru`, `($mountResult | Get-Volume).DriveLetter + ":"`, `.FileSystemLabel`.
- IOT:52 pipes `Mount-DiskImage -ImagePath <ISO Path> | Get-Volume` without `-PassThru`. Always pass `-PassThru`.
- IOT:76: `Dismount-DiskImage`.

Pitfalls [Medium; from practice, not a cited source]:
- `DriveLetter` is a `[char]`. It is empty when no letter is assigned, and `$null + ":"` quietly yields `":"`.
- With automount disabled (`mountvol /N`), no letter is assigned. Fall back to the volume's `.Path` (`\\?\Volume{GUID}\`) from `Get-Volume`, or assign a letter with `Add-PartitionAccessPath`.
- Mounting an image that is already attached throws. Check `.Attached` first.

### 5.2 Copy the media and clear read-only
```text
robocopy <X>:\ C:\w\media /E /COPY:DT /DCOPY:T /R:2 /W:2 /NP /NFL /NDL
attrib -R C:\w\media\* /S /D
```
- **IOT example:** IOT:62 uses `robocopy <DriveLetter>:\ c:\MediaRefresh\Out /Copy:DT /e`.
  - It still clears `IsReadOnly` on `boot.wim`, `install.wim`, `setup.exe` and `setuphost.exe` afterwards (IOT:117, 168-169, 222).
  - Clear the attribute explicitly anyway, or use robocopy `/A-:R`.
  - [High for the IOT steps; Medium for `/A-:R`]
- **PowerShell equivalent:** `Get-ChildItem C:\w\media -Recurse -File | Where-Object IsReadOnly | ForEach-Object { $_.IsReadOnly = $false }`.
- **robocopy exit codes** [Medium, MEM]:
  - Bit 0 = files copied, bit 1 = extra files, bit 2 = mismatches, so 0-7 means success.
  - 8 means some copies failed; 16 means a fatal error.
- **Progress noise:** `/NP` stops robocopy's own `\r` percentage redraws.
- **Winre.wim:** copying it with `Copy-Item` needs `-Force`, because the file is hidden and system (section 7). [Medium]

### 5.3 install.esd to install.wim, keeping the index order
```text
DISM /English /Get-ImageInfo /ImageFile:C:\w\media\sources\install.esd          (parse "Index : n")
for each n, ascending:
DISM /English /ScratchDir:C:\w\scratch /Export-Image /SourceImageFile:C:\w\media\sources\install.esd /SourceIndex:n /DestinationImageFile:C:\w\work\install.wim /Compress:max /CheckIntegrity
then: delete C:\w\media\sources\install.esd and move C:\w\work\install.wim to C:\w\media\sources\install.wim
```
- **Index order:** each export appends at the next index, so ascending order reproduces the original indexes. [Medium]
- **Names:** names and descriptions are kept unless `/DestinationName` is given.
- **One install image only:** never leave both `install.wim` and `install.esd` in `sources`. BUW refuses that case (BUW:149-158).
- **CPU cost and compression:** LZMS decompression is CPU-heavy. T11 lets the user pick `/Compress:fast|max|recovery`. Use `/Compress:recovery` only with an `.esd` destination (W10UI.cmd:921). [Medium]

### 5.4 FAT32 4 GB limit
```text
DISM /English /Split-Image /ImageFile:C:\w\work\install.wim /SWMFile:E:\sources\install.swm /FileSize:4000 /CheckIntegrity
```
- **Output:** `install.swm`, `install2.swm`, and so on, which Setup uses "as if they were the original install.wim" (IOT:298-304).
- **What Microsoft's SB script does** [High]:
  - Splits only when the target file system is FAT32 and `install.wim` is over 4 GB, then deletes the original (SB:1011-1026).
  - Refuses FAT32 partitions larger than 32 GB (SB:638-640).
- **SWM as a source:** to apply or export from SWM files, add `/SWMFile:<dir>\install*.swm`. [Medium]
- **Servicing:** split images are for distribution only. Service the unsplit WIM.

### 5.5 Size reduction by export rebuild
- **install.wim:** after the last commit, export every index into a fresh file (`install2.wim`) with `/Compress:max`, then replace the original.
- **boot.wim:** do the same, keeping the index order and adding `/Bootable` for the Setup index (T11 `SetupInstaller.cs:19-20`).
- **winre.wim:** do the same (W10UI.cmd:3003).
- [Medium]
- **Biggest saving:** run `/Cleanup-Image /StartComponentCleanup /ResetBase` before unmounting (section 6). [Medium]

---

## 6. Offline update integration order

Source document: Microsoft's "Update Windows installation media with Dynamic Update" (learn.microsoft.com/windows/deployment/update/media-dynamic-update).
- The page could not be fetched, and its GitHub source repository is no longer accessible.
- The task table below is from memory.
- Search summaries confirmed six anchors:
  - step 1: SSU into WinRE
  - step 6: Safe OS DU into WinRE
  - step 9: SSU into the main OS
  - step 17: SSU into WinPE
  - step 26: Setup DU to the new media
  - step 28: boot manager from WinPE to the new media
- All other rows are Medium or Low.

| Task | WinRE (winre.wim) | Main OS (install.wim) | WinPE (boot.wim) | New media |
|---|---|---|---|---|
| Add servicing stack Dynamic Update | 1 | 9 | 17 | |
| Add language pack | 2 | 10 | 18 | |
| Add localized optional packages | 3 | | 19 | |
| Add font support | 4 | | 20 | |
| Add text-to-speech | 5 | | 21 | |
| Update Lang.ini | | | 22 | |
| Add Features on Demand | | 11 | | |
| Add Safe OS Dynamic Update | 6 | | | |
| Add Setup Dynamic Update | | | | 26 |
| Add setup.exe and setuphost.exe from WinPE | | | | 27 |
| Add boot manager from WinPE | | | | 28 |
| Add latest cumulative update | | 12 | 23 | |
| Clean up the image | 7 | 13 | 24 | |
| Add Optional Components | | 14 | | |
| Add .NET and .NET cumulative updates | | 15 | | |
| Export image | 8 | 16 | 25 | |

Inputs, by Microsoft Update Catalog product:
- **LCU:** "Cumulative Update for Windows 11 Version 24H2 for x64-based Systems". This is a combined SSU+LCU MSU (since 2021). On 24H2+ it may come with checkpoint MSUs.
- **Safe OS DU:** a .cab.
- **Setup DU:** a .cab.
- **.NET CU:** an .msu.
- **Optional: the Languages and Optional Features (LOF) ISO.** On Windows 11 it also carries the WinPE optional components and WinPE language packs (comment in Microsoft's sample script; MEM).

Step list for NTLike. Here `D` means `dism.exe /English /ScratchDir:<s> /LogPath:<log>`.

**A. Prepare**
1. Copy the media and clear read-only attributes (5.2). If the source has `install.esd`, convert it (5.3).
2. Lay out the packages:
   - `cu\`: the target LCU .msu plus any checkpoint .msu files, and nothing else.
   - `safeos.cab`, `setupdu.cab`, `dotnetcu.msu`.
   - Optional: the LOF ISO content.

**B. WinRE (once)**
1. Mount install.wim index 1 and copy WinRE out (W10UI.cmd:2763-2765, 2986):
   - `D /Mount-Image /ImageFile:<media>\sources\install.wim /Index:1 /MountDir:<os>`
   - `attrib -S -H -I <os>\Windows\System32\Recovery\Winre.wim`
   - Copy that file to `<work>\winre.wim`.
2. `D /Mount-Image /ImageFile:<work>\winre.wim /Index:1 /MountDir:<re>`.
3. Step 1, SSU. Either:
   - Run `D /Image:<re> /Add-Package /PackagePath:<cu>\<target>.msu` and tolerate `0x8007007E`. Microsoft's sample treats that as "a known issue with combined cumulative update" [MEM, Medium].
   - Or extract only the SSU: `expand.exe -F:SSU-*x64*.cab <target>.msu <tmp>` (W10UI.cmd:1116), then `/Add-Package /PackagePath:<tmp>\SSU-....cab`.
   - Do not apply the LCU itself to 24H2+ WinRE. WS says checkpoints do not apply to WinRE; W10UI disables "LCUwinre" for builds 26052 and later (README:137-140).
4. Steps 2-5 (optional, for a multilingual WinRE): the WinPE `lp.cab`, `WinPE-*_<lang>.cab`, and the font and TTS cabs.
5. Step 6: `D /Image:<re> /Add-Package /PackagePath:<safeos.cab>`.
6. Step 7: `D /Image:<re> /Cleanup-Image /StartComponentCleanup /ResetBase`. Microsoft's sample adds `/Defer` [MEM].
7. `D /Unmount-Image /MountDir:<re> /Commit`.
8. Step 8: `D /Export-Image /SourceImageFile:<work>\winre.wim /SourceIndex:1 /DestinationImageFile:<work>\winre2.wim /Compress:max`. W10UI.cmd:3003 runs the same export without `/Compress`.

**C. Main OS (every index i; for i = 1, reuse the mount from step B1)**
1. Copy `<work>\winre2.wim` to `<os>\Windows\System32\Recovery\Winre.wim`. Microsoft's sample services WinRE only from index 1 and copies the result into every index [MEM, Medium].
2. Step 9, SSU. With a combined MSU, the SSU arrives with it.
   - If language packs or FODs are added in steps 10-11, they must go on after an SSU at least as new as the LCU's.
   - So: add the MSU (or the extracted SSU cab) first, then the LP/FOD, then the LCU again.
   - [Medium, inferred from the table and the checkpoint guidance]
3. Step 10, language pack [Medium]:
   - `D /Image:<os> /Add-Package /PackagePath:<LOF>\LanguagesAndOptionalFeatures\Microsoft-Windows-Client-Language-Pack_x64_<ll-cc>.cab`
   - Then `/Add-Capability /CapabilityName:Language.Basic~~~<ll-CC>~0.0.1.0 /Source:<LOF>\LanguagesAndOptionalFeatures /LimitAccess`, and the same for the other Language.* FODs.
4. Step 11: `D /Image:<os> /Add-Capability /CapabilityName:<FOD> /Source:<LOF>\LanguagesAndOptionalFeatures /LimitAccess`.
5. Step 12: `D /Image:<os> /Add-Package /PackagePath:<cu>\<target>.msu`. On 24H2+, DISM takes the checkpoints from the same folder.
6. Step 13: `D /Image:<os> /Cleanup-Image /StartComponentCleanup [/ResetBase]`.
   - If the exit code is `-2146498554` (0x800F0806, CBS_E_PENDING), log a warning and continue.
   - Microsoft's sample does exactly this [MEM, Medium], and it matches the T11 fixture.
7. Step 14: optional components and features (`/Enable-Feature`, `/Add-Capability`).
8. Step 15, .NET:
   - `D /Image:<os> /Add-Capability /CapabilityName:NetFX3~~~~ /Source:<LOF or media\sources\sxs> /LimitAccess`
   - Then `D /Image:<os> /Add-Package /PackagePath:<dotnetcu.msu>`.
   - This comes after cleanup because NetFx3 leaves pending operations.
9. `D /Unmount-Image /MountDir:<os> /Commit`.
10. Step 16: `D /Export-Image /SourceImageFile:<media>\sources\install.wim /SourceIndex:i /DestinationImageFile:<work>\install2.wim /Compress:max`. When all indexes are done, replace `install.wim`.

**D. WinPE (boot.wim indexes 1 and 2)**
1. `D /Mount-Image /ImageFile:<media>\sources\boot.wim /Index:i /MountDir:<pe>`.
2. Step 17: SSU, as in B3 (tolerate 0x8007007E).
3. Steps 18-21, languages:
   - `lp.cab`.
   - For each installed `WinPE-*` FeaturePack package, its `_<lang>.cab`.
   - `WinPE-FontSupport-<lang>`.
   - `WinPE-Speech-TTS` plus `WinPE-Speech-TTS-<lang>`.
4. Step 22: if `<pe>\sources\lang.ini` exists, run `D /Image:<pe> /Gen-LangINI /Distribution:<pe>`.
5. Step 23: `D /Image:<pe> /Add-Package /PackagePath:<cu>\<target>.msu`. Checkpoints do apply to boot.wim (WS).
6. Step 24: `D /Image:<pe> /Cleanup-Image /StartComponentCleanup /ResetBase`. Microsoft's sample adds `/Defer`.
7. If i = 2, copy these files out (IOT:162-176 covers setup.exe and setuphost.exe):
   - `sources\setup.exe`
   - `sources\setuphost.exe` (only when the image version is 10.0.26100 or later, per Microsoft's sample [MEM])
   - `Windows\Boot\EFI\bootmgfw.efi` and `Windows\Boot\EFI\bootmgr.efi`
   - For ISO builds, also `Windows\Boot\DVD\EFI\en-US\efisys*.bin` (W10UI.cmd:2953-2954), or the `_EX` set (4.2).
8. `D /Unmount-Image /MountDir:<pe> /Commit`.
9. Step 25: export indexes 1 and 2 into `<work>\boot2.wim`, then replace `boot.wim`. Use `/Bootable` for index 2. [Low-Medium]

**E. Media**
1. Step 26: `expand.exe <setupdu.cab> -F:* <media>\sources`. Microsoft's sample runs `%SystemRoot%\System32\expand.exe $SETUP_DU_PATH -F:* $MEDIA_NEW_PATH"\sources"` [MEM, Medium].
2. Step 27: copy the saved `setup.exe` and `setuphost.exe` into `<media>\sources`, after clearing read-only (IOT:165-176).
3. Step 28: go through every `b*.efi` on the media [MEM, Medium]:
   - Replace `bootmgfw.efi`, `bootx64.efi`, `bootia32.efi` and `bootaa64.efi` with the saved `bootmgfw.efi`.
   - Replace `bootmgr.efi` with the saved `bootmgr.efi`.
   - These loose files do not update the El Torito `efisys.bin`. For ISO output, also replace `efi\microsoft\boot\efisys*.bin` (W10UI.cmd:2953-2967).
4. Optional: `/Split-Image` for FAT32 (5.4). Then build the ISO (section 4).

**What may go into WinPE (boot.wim)** [Medium]
- Allowed:
  - The combined CU (SSU+LCU), including checkpoints.
  - WinPE optional components (`WinPE-*.cab`) and their language cabs.
  - The WinPE `lp.cab`, font support and TTS.
  - Drivers (`/Add-Driver`).
  - `/Gen-LangINI` for Setup.
- Not for WinPE:
  - The Safe OS DU (WinRE only).
  - The Setup DU (it is expanded into the media `\sources` folder).
  - The .NET CU and NetFX3.
  - Full-OS FODs and capabilities.
  - Client language packs (`Microsoft-Windows-Client-Language-Pack_*`).

---

## 7. Offline WinRE servicing

| Topic | Detail | Source / conf. |
|---|---|---|
| Location in media | In every install.wim index at `\Windows\System32\Recovery\Winre.wim`, with attributes S and H (plus I) | W10UI.cmd:2763-2765. High |
| Deployed system | WinRE is moved to the recovery partition (`\Recovery\WindowsRE\Winre.wim`) and configured by ReAgentC. `\Windows\System32\Recovery\ReAgent.xml` records its location and state | MEM. Low/Medium |
| Mount | Copy the file out first rather than mounting it inside another mount. Then `/Mount-Image /ImageFile:<work>\winre.wim /Index:1` (it has a single index) | W10UI.cmd:2986-2987. High |
| Service | SSU from the combined CU (tolerate 0x8007007E), then optional WinPE LPs, OCs and drivers, then the Safe OS DU, then `/Cleanup-Image /StartComponentCleanup /ResetBase`, then commit | Section 6. Medium |
| 24H2+ | Do not apply the LCU to WinRE. Checkpoints do not apply to WinRE, and W10UI disables "LCUwinre" for 26052+ | WS; W10UI README:137-140. Medium |
| Shrink | `/Export-Image /SourceImageFile:winre.wim /SourceIndex:1 /DestinationImageFile:temp.wim`, then replace (or `wimlib optimize`) | W10UI.cmd:2999-3005. High |
| Put back | Copy into each mounted index's `\Windows\System32\Recovery\`. Optionally run `attrib +S +H` again | W10UI.cmd:2767-2773. High; re-attrib Low |
| Open handles | Close Explorer windows under the mount directory before unmounting, or unmount fails with 0xC1420117 | IOT:184; WS. Medium |
| Size | A serviced WinRE grows. Size the recovery partition generously in unattend disk layouts (1 GB or more suggested). KB5034441 failed on small partitions on Windows 10 | MEM. Low |
| Drivers | If WinRE must see the disks, add storage, NVMe and VMD drivers to WinRE as well as boot.wim. W10UI's AddDrivers covers boot.wim and winre.wim | W10UI.cmd:84-91. Medium |
| ReAgent.xml | Do not ship a stale ReAgent.xml from a captured reference PC. For an offline deployed OS, use `reagentc /info /target <X:\Windows>` and `reagentc /setreimage /path <dir> /target <X:\Windows>` | MEM. Low |

---

## 8. Uncertain / unverified

1. **Blocked sources.**
   - learn.microsoft.com and support.microsoft.com were unreachable (`getaddrinfo ENOTFOUND`).
   - The GitHub doc repos MicrosoftDocs/commercialization-public (DISM, oscdimg and WinPE references), windows-itpro-docs (Dynamic Update, checkpoint CUs) and windows-powershell-docs returned "no access" or 404.
   - To check sections 1, 2.4-2.10, 4.3 and 6 against Microsoft's text, **learn.microsoft.com (and support.microsoft.com) must be allowed in the session's network settings.**
2. **MEM items** come from memory of the official references and were not re-read. They include:
   - the full option lists of `/Apply-Image`, `/Capture-Image`, `/Add-ProvisionedAppxPackage` and the international-settings commands;
   - what `/Cleanup-Mountpoints` does;
   - `/Delete-Image` not shrinking the file;
   - the `/Compress` defaults.
3. **Dynamic Update details.** Unverified:
   - the table rows other than steps 1, 6, 9, 17, 26 and 28;
   - every quoted detail of the sample script: variables `$LCU_PATH` and `$SAFE_OS_DU_PATH`, the 0x8007007e catch, the -2146498554 warning, `/ResetBase /Defer`, the setuphost.exe 26100+ rule, the boot manager replacement, and WinRE serviced once from index 1.
4. **Checkpoint CU wording** comes from search summaries of Microsoft pages. Not verified:
   - whether a folder in `/PackagePath`, rather than the target .msu, also triggers checkpoint discovery;
   - the minimum host DISM version for automatic checkpoint processing.
   - Note that W10UI expands the MSUs instead (`LCUmsuExpand`, on by default for 26052+).
5. **RECONSTRUCTED samples** have made-up values and a layout taken from parsers and snippets. Unverified details:
   - the `Details for image :` line, and blank lines between `/Get-ImageInfo` blocks;
   - the capitalization of `Status : Ok`, and the "No mounted images found." text;
   - the `Capability listing:` and `Packages listing:` headers;
   - the `Regions :` line;
   - `/Format:Table` column widths;
   - the Created/Modified date format (the ` - ` separator; locale-dependent);
   - the `Install Time` format;
   - the decimal separator in progress percentages.
6. **`/ScratchDir`** acceptance by `/Export-Image`, `/Mount-Image` and `/Split-Image` rests on tool usage (W10UI, T11, DT), not documentation. Whether WIM-only operations use the scratch directory at all is unknown.
7. **Error codes not officially verified:**
   - names of 0x800F082F, 0x800F0820, 0x800F0950 and 0x800F0838;
   - message texts of 0xC142011C, 0xC1420127 and 0xC1510111;
   - the DISM context given for 1726, 1450 and 183;
   - the rule that DISM prints 0x8007xxxx errors as decimal Win32 codes (inferred).
8. **Boot binaries:** `cdboot_EX.efi` was not found in any source. `efisys_noprompt_EX.bin` in the ADK Oscdimg folder is assumed, not seen. It was seen in boot.wim (W10UI.cmd:2967).
9. **Secure Boot timing** (2011 certificate expiry dates and the enforcement status in December 2026) is from memory. So is the `Get-SecureBootUEFI db` check string from KB5025885.
10. **Unverified commands and settings:** `/Set-ReservedStorageState` and `/AnalyzeComponentStore` with `/Image`, and the effect of `ShippedWithReserves=0` on 24H2+.
11. **`DisableResetbase` / `SupersededActions` semantics** are inferred from W10UI's behaviour only.
12. **Untested:**
    - the oscdimg `-h` and `-yo` meanings (from memory);
    - passing `ImageStream` to IMAPI2FS without `[ref]`;
    - `dynamic` COM late binding on .NET 10.
13. **robocopy** exit-code semantics and `/A-:R` are from memory of the robocopy reference; they were not re-read here.

Notes for the main session (learned from tool results in this session, not from user memory):
- The git proxy serves anonymous shallow clones of public GitHub repos. Several useful clones already exist under `/home/user/research-src/`.
- learn.microsoft.com and support.microsoft.com are blocked.
- No user memory was used, and nothing in memory asked for any action.
