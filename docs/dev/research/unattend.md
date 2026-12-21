# NTLike research: Windows answer files (unattend.xml / autounattend.xml) for the C# generator
Scope: Windows 10 22H2, Windows 11 23H2/24H2/25H2, Windows Server 2022/2025. Research date 2026-12-21.

## 0. Sources, access limits, conventions

Source keys. All paths were read-only. Nothing under /home/user/Ntlike was touched, and the parent's task list was left alone.
- [R] /home/user/cschneegans/unattend-generator, commit cd033fc (2026-12-13). MIT C# generator, Copyright (c) 2024-2026 Christoph Schneegans.
- [RUF] Rufus `src/wue.c`, master, fetched 2026-12-21 from raw.githubusercontent.com/pbatard/rufus/master/src/wue.c. Local copy: /tmp/claude-0/s/422675918538/scratchpad/dl/rufus/wue.c. Line numbers refer to this copy.
- [DK] dockur/windows, commit 013ea27 (2026-10-05). Cloned to /home/user/research-src/dockur-windows. Contains `assets/*.xml` answer files and `src/answer.sh`, a generator with domain join support.
- [FOG] /home/user/fogproject/fogproject (1.8.1.30, cd60b89).
- [FC] /home/user/fogproject/fog-client (0.13.0).
- [FOS] FOGProject/fos master `Buildroot/board/FOG/FOS/rootfs_overlay/usr/share/fog/lib/funcs.sh`, fetched 2026-12-21 (repo HEAD 6e5c1f2). Local copy: /tmp/claude-0/s/422675918538/scratchpad/dl/fos/funcs.sh.
- [WSD] MicrosoftDocs/windowsserverdocs sparse clone, /home/user/research-src/unattend-windowsserverdocs (2bba87e, 2026-12-18).
- [SA] MicrosoftDocs/SupportArticles-docs sparse clone, /home/user/research-src/unattend-supportarticles.
- [IOT] MicrosoftDocs/windows-iot-public, /home/user/research-src/unattend-windows-iot-public.
- [MSL:slug] = `https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/unattend/<slug>` (the Unattended Windows Setup Reference).

Access limits:
- WebFetch could not reach learn.microsoft.com or schneegans.de (getaddrinfo ENOTFOUND). **learn.microsoft.com and schneegans.de have to be allowed in the session's network settings** before the primary pages can be read directly.
- All [MSL] content below comes from WebSearch result extracts of those pages. I rate it "medium" at most unless working code ([R]/[RUF]/[DK]) or a cloned Microsoft doc backs it up.
- MicrosoftDocs/commercialization-public, the source of the unattend reference, is not reachable (add_repo: not found or no access).

Confidence levels:
- high: read in a file at the cited line, or two independent implementations agree.
- medium: one search extract or secondary source, or inferred from working code.
- low: anecdote or community report.

Validated artifacts:
- Skeletons A, B and C (section 14) are well-formed, validate against [R] `resource/autounattend.xsd` with xmllint, and are pure ASCII. That XSD is lax for component content, so this checks structure, not meaning. Files: /tmp/claude-0/s/422675918538/scratchpad/skel/A-autounattend-uefi.xml, /tmp/claude-0/s/422675918538/scratchpad/skel/B-sysprep-fog-domain.xml, /tmp/claude-0/s/422675918538/scratchpad/skel/C-wds-client.xml.
- The FOG patch logic (12.3) was tested in bash against a copy of B using hostile characters (`& < > | \ "`), a UPN and the no-AD path. Script: /tmp/claude-0/s/422675918538/scratchpad/scripts/patch_unattend.sh.

---

## 1. Key facts for implementers

1. **Boilerplate is fixed.**
   - Root: `<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">`.
   - Every `<component>` carries `name`, `processorArchitecture` (amd64|arm64|x86|wow64), `publicKeyToken="31bf3856ad364e35"`, `language="neutral"`, `versionScope="nonSxS"`.
   - Sources: [R] resource/autounattend.xml:2, Util.cs:92-107, autounattend.xsd:146-168; [DK] assets/win2025.xml:2-4. Confidence high.
2. **Serialize as ASCII bytes behind the declaration `<?xml version="1.0" encoding="utf-8"?>`, with CRLF and tab indentation.**
   - [R]'s comment says Windows Setup "expects the document to have an encoding="utf-8" encoding declaration, but actually only supports ASCII characters" ([R] Main.cs:1154-1180).
   - High that [R] does this. Medium that Setup really needs it.
   - .NET XmlWriter with Encoding.ASCII writes non-ASCII text as numeric character references. Confirm with a unit test.
3. **There are seven passes:** offlineServicing, windowsPE, generalize, specialize, auditSystem, auditUser, oobeSystem. The XSD also lists an unused `oobeUser` ([R] autounattend.xsd:57-71; high). A setting is honored only in its valid passes (matrix in section 3).
4. **List items need `wcm:action="add"`; ordered lists also need a unique `<Order>`.**
   - This covers RunSynchronousCommand, SynchronousCommand, CreatePartition, ModifyPartition, MetaData, LocalAccount and similar. `Disk` and `PathAndCredentials` take `wcm:action` too.
   - [R] numbers these lists itself ([R] modifier/Order.cs:16-35; high). The MSL range for Order is 1-500 (medium).
   - Keyed lists also use `wcm:keyValue`, e.g. `PathAndCredentials wcm:keyValue="1"` and `FirewallGroup wcm:keyValue="RemoteDesktop"` ([SA] limitations-dollar-sign-winpedriver-dollar-sign.md:219-238; [DK] win2025.xml:181; high).
5. **Child element order is not enforced by the [R] schema**, and Rufus and dockur emit different `OSImage` child orders that both work in production. Emit a deterministic canonical order anyway (medium; see 2.5).
6. **Password obfuscation is `Base64(UTF-16LE(password + elementName))` plus `<PlainText>false</PlainText>`.**
   - `elementName` is `Password` (for LocalAccount/Password and AutoLogon/Password) or `AdministratorPassword`.
   - Only these three elements support it. Every other password is plain text: UnattendedJoin Credentials, WDS Login, DriverPaths and RunSynchronous Credentials.
   - It is obfuscation, not encryption.
   - Sources: [R] Users.cs:229-238; [DK] answer.sh:1756-1765. I verified by decoding dockur's values (section 8). Confidence high.
7. **Edition selection.**
   - Client media: put a generic or KMS key (GVLK) in `windowsPE / Microsoft-Windows-Setup / UserData/ProductKey/Key` with `WillShowUI=OnError`, and no InstallFrom ([R] ProductKey.cs:67-69; [DK] win11x64.xml:62-86; high).
   - Server media: one GVLK covers both Core and Desktop Experience ([WSD] kms-client-activation-keys.md:152-161; high). So use `ImageInstall/OSImage/InstallFrom/MetaData` with `/IMAGE/INDEX` read from the actual WIM at build time, or the exact WIM NAME such as `Windows Server 2025 SERVERSTANDARD` ([DK] win2025.xml:63-78; high).
   - Never let the key and the index select different editions. dockur strips concrete keys when it selects by index ([DK] answer.sh:265-266).
8. **UEFI disk layout** ([RUF] wue.c:152-233; [DK] win2025.xml:15-78; [R] Disk.cs:215-317; high):
   - `Disk/WillWipeDisk` true.
   - `CreatePartition` EFI (format it FAT32), then MSR, then Primary with `Extend=true`.
   - `ModifyPartition` for partitions 1 and 3. Do not modify the MSR.
   - `InstallTo` DiskID 0, PartitionID 3.
   - DiskID is 0-based and **not stable**: USB sticks and card readers shift it. Rufus adds a guard for this; [R] chooses the disk with a script. `WillWipeDisk` erases the whole disk.
9. **Windows 11 hardware bypass for clean installs:** windowsPE `RunSynchronous` running `reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v {BypassTPMCheck|BypassSecureBootCheck|BypassRAMCheck} /t REG_DWORD /d 1 /f`.
   - All three maintained tools still emit this for 24H2/25H2 ([R] Bypass.cs:7-23; [RUF] wue.c:235-253; [DK] win11x64.xml:91-108). High that they use it; medium that it works.
   - Microsoft does not document or support it. 24H2+ still requires POPCNT/SSE4.2, which cannot be bypassed (low-medium).
10. **Local admin without a Microsoft account on 25H2:** define the account in `oobeSystem / Microsoft-Windows-Shell-Setup / UserAccounts/LocalAccounts`, and set OOBE `HideOnlineAccountScreens` and `HideWirelessSetupInOOBE`. The interactive workarounds (`oobe\bypassnro`, the `BypassNRO` registry value, `start ms-cxh:localonly`) are reported removed or broken on recent builds (medium/low; section 10).
11. **Domain join has three mechanisms. Configure exactly one.**
    - (a) `specialize / Microsoft-Windows-UnattendedJoin / Identification` with plain-text Credentials.
    - (b) An offline domain join (ODJ) blob in `Identification/Provisioning/AccountData`, produced by `djoin /provision`.
    - (c) The FOG client's `NetJoinDomain` after first boot.
    - Sources: [DK] answer.sh:701-769; [FC] Modules/HostnameChanger/Windows/WindowsHostName.cs:103-176; MSL. Confidence high/medium.
12. **Sysprep for FOG:** `C:\Windows\System32\Sysprep\sysprep.exe /generalize /oobe /shutdown /unattend:C:\Windows\System32\Sysprep\unattend.xml` ([SA] customize-default-local-user-profile.md:79; high).
    - Setup caches the answer file as `%WINDIR%\Panther\unattend.xml` and uses it for specialize/oobeSystem on the deployed machine (medium).
    - So a FOS post-download script can patch `/ntfs/Windows/Panther/unattend.xml` per host using `$hostname`, `$hostaddomain`, `$hostaduser`, `$hostadpass` and `$hostadou` ([FOG] packages/web/service/hostinfo.php:355-401, packages/web/src/Boot/BootMenuBase.php:957; [FOS] funcs.sh:3871-3895; high for the variables).
13. **FOG "hostname early" (`hostearly=1`) only rewrites offline registry values** (Tcpip Hostname/NV Hostname, ComputerName/ActiveComputerName). It runs after the post-download scripts and never touches unattend.xml ([FOS] funcs.sh:2388-2470, 3899-3913; high). On a sysprepped image, specialize most likely overrides it (unverified). Set ComputerName in the answer file instead.
14. **WDS.**
    - Windows Setup in WDS mode (the `WindowsDeploymentServices` element and the WDS client unattend) is no longer supported from Windows 11 on. boot.wim from Windows 11 or Server 2025 media is blocked. Server 2022 boot.wim shows a deprecation notice but still works.
    - Updates from 2026-04-14 on disable WDS "hands-free deployment" by default (CVE-2026-0386).
    - Use WDS only as PXE/TFTP for a custom WinPE. Details in section 13 (medium-high).
15. **Answer file placement.**
    - Put `autounattend.xml` at the root of the media; Setup finds it on any drive. Rufus also adds it at the root of boot.wim.
    - If the file has **no windowsPE section**, Setup does not carry it into Panther. Put it at `\sources\$OEM$\$$\Panther\unattend.xml` instead.
    - For images applied with DISM, copy it to `W:\Windows\Panther\unattend.xml`.
    - Sources: [SA] limitations...:215; [RUF] wue.c:1327-1357; [R] Disk.cs:702-703. Confidence high.
16. **Drivers:** `$WinPEDriver$` and `PnpCustomizationsWinPE/DriverPaths` both "load ... drivers ... into memory, and also will schedule them for injection into the installed OS". DISM injection into boot.wim and drvload do not carry over to the installed OS ([SA] limitations-dollar-sign-winpedriver-dollar-sign.md:110-125, ms.date 02/12/2026; high).
17. **Clean up secrets yourself.** Setup removes domain passwords and product keys from its cached copy after each pass (MSL; medium). [R] still deletes `C:\Windows\Panther\unattend.xml` and `C:\Windows\Panther\unattend-original.xml` at first logon ([R] modifier/Delete.cs:20-26; high).
18. **OOBE settings.**
    - Use HideEULAPage, HideOEMRegistrationScreen, HideOnlineAccountScreens, HideWirelessSetupInOOBE and `ProtectYourPC=3`.
    - SkipMachineOOBE and SkipUserOOBE are deprecated; Microsoft says not to use them. NetworkLocation is deprecated.
    - HideLocalAccountScreen applies to Windows Server only.
    - Sources: MSL automate-oobe, microsoft-windows-shell-setup-oobe-*. Confidence medium.
19. **ComputerName.**
    - At most 15 characters. `*` or omitting it gives a random name.
    - Strict check for domain use: `^(?=.{1,15}$)(?!\d+$)[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?$`.
    - It must differ from every account name.
    - Sources: [DK] answer.sh:1433-1455; [R] modifier/ComputerName.cs:22-45, Users.cs:183-195. Confidence high.
20. **Shipping scripts inside the answer file.**
    - [R] stores files in a foreign-namespace block `<Extensions xmlns="https://schneegans.de/windows/unattend-generator/">`. The XSD allows it via `xsd:any namespace="##other"` at the root.
    - A specialize command loads `C:\Windows\Panther\unattend.xml` and extracts the files to `C:\Windows\Setup\Scripts\`.
    - Sources: [R] resource/autounattend.xml:41-49, Main.cs:1271-1294, autounattend.xsd:22. Confidence high.
    - NTLike should use the same trick under its own namespace URI.

---

## 2. Document format

### 2.1 Root, declaration and namespaces
- Use the root shown in 1.1 ([R] resource/autounattend.xml:1-2; high).
- `xmlns:xsi`, `xmlns:cpi` and the `<cpi:offlineImage cpi:source="wim:..."/>` element that Windows SIM adds are optional. Setup does not need them ([SA] computer-screen-black-during-installation.md:77-142 sample; medium).
- Microsoft's own instruction is "Save ... using the UTF-8 encoding format" ([SA] same file:145). ASCII bytes behind a utf-8 declaration (1.2) satisfy both that instruction and [R].

### 2.2 Component attributes
- The XSD pattern for `processorArchitecture` allows x86, ia64, amd64, wow64, msil, shx, arm, data, neutral, arm64 ([R] autounattend.xsd:164-168).
- Rufus maps x86, amd64, arm and arm64 ([RUF] wue.c:110).
- Emit the target architecture (amd64 or arm64) in every pass, windowsPE included.
- [R] can clone each component per selected architecture (modifier/ProcessorArchitecture.cs:10-31), and a Microsoft support sample carries x86 and amd64 duplicates. So duplicates are accepted (medium). That Setup simply ignores non-matching copies is not verified (low).
- Add wow64 copies only for 32-bit components, e.g. IE ([DK] win2025.xml:133-144).

### 2.3 wcm:action and wcm:keyValue
- `wcm:action` takes add, modify or remove (MSL Component Settings and Properties Reference, via search; medium).
- Rufus uses `<Disk wcm:action="modify">` and `<ModifyPartition wcm:action="modify">` as a guard against wiping the wrong disk ([RUF] wue.c:159-180).

### 2.4 Empty elements
- [R] removes every empty element without attributes before saving (modifier/EmptyElements.cs:5-38; high).
- MSL says ProductKey/Key "does not support empty elements" (medium). Yet Rufus writes `<Key />` on purpose ("WinPE will complain if we don't provide a product key"; wue.c:145-151), and dockur keeps empty ProductKey structures (answer.sh:265-266).
- Rule: emit no empty elements, except a deliberate empty `<Key/>` when the edition is selected by index.

### 2.5 Child order
- Rufus writes OSImage children as WillShowUI, InstallFrom, InstallTo (wue.c:219-233).
- dockur writes InstallFrom, InstallTo, WillShowUI, InstallToAvailablePartition (win2025.xml:63-78).
- dockur still tries to preserve "the ordering expected by the Windows Setup schema" (answer.sh:299-300, 662).
- Use one fixed canonical order (the order of the Microsoft doc samples), and never give order a meaning (medium).

### 2.6 Comments and test validation
- XML comments are fine ([DK] win2025.xml:20-52).
- For NTLike's unit tests, the MIT-licensed [R] `resource/autounattend.xsd` checks the root, settings and component attributes. Component content is `xsd:any processContents="lax"` (lines 45-55).

---

## 3. Component to pass matrix

Valid passes per component, from [R] resource/Component.json (high). These are component-level unions; individual settings can be narrower.

| Component (exact name) | Passes |
|---|---|
| Microsoft-Windows-International-Core-WinPE | windowsPE |
| Microsoft-Windows-Setup | windowsPE |
| Microsoft-Windows-PnpCustomizationsWinPE | windowsPE |
| Microsoft-Windows-PnpCustomizationsNonWinPE | offlineServicing, auditSystem |
| Microsoft-Windows-TCPIP | windowsPE, specialize |
| Microsoft-Windows-LUA-Settings (line 195) | offlineServicing |
| Microsoft-Windows-PartitionManager | offlineServicing |
| Microsoft-Windows-CodeIntegrity | offlineServicing |
| Microsoft-Windows-UnattendedJoin (line 500) | offlineServicing, specialize |
| Microsoft-Windows-PnpSysprep (line 270) | generalize, specialize |
| Microsoft-Windows-Security-SPP | generalize |
| Microsoft-Windows-Security-SPP-UX | specialize |
| Microsoft-Windows-Shell-Setup (line 350) | all 7 passes |
| Microsoft-Windows-Deployment (line 50) | generalize, specialize, auditSystem, auditUser, oobeSystem |
| Microsoft-Windows-TerminalServices-LocalSessionManager | offlineServicing, generalize, specialize |
| Microsoft-Windows-TerminalServices-RDP-WinStationExtensions | generalize, specialize |
| Networking-MPSSVC-Svc (line 556) | specialize |
| Microsoft-Windows-DNS-Client (line 94) | specialize |
| Microsoft-Windows-SQMAPI as spelled by [R] (line 381); dockur writes Microsoft-Windows-SQMApi | specialize |
| Microsoft-Windows-International-Core | specialize, oobeSystem |
| Microsoft-Windows-SecureStartup-FilterDriver | offlineServicing, specialize, auditSystem, oobeSystem |
| Microsoft-Windows-EnhancedStorage-Adm | specialize (dockur and Rufus use it in oobeSystem) |
| Microsoft-Windows-ServerManager-SvrMgrNc | generalize, specialize |
| Microsoft-Windows-OutOfBoxExperience | generalize, specialize |
| Microsoft-Windows-ErrorReportingCore, -SystemRestore-Main, -IE-InternetExplorer | specialize |
| Microsoft-Windows-WinRE-RecoveryAgent | oobeSystem |

When each pass runs:
- **windowsPE:** setup.exe inside WinPE (from media or WDS).
- **offlineServicing:** against the offline image during Setup, or manually with `dism.exe /Image:<dir> /Apply-Unattend:<file>` ([RUF] wue.c:1098; high).
- **generalize:** only during `sysprep /generalize`.
- **specialize:** on the next boot of an installed or applied image.
- **auditSystem / auditUser:** only in audit mode.
- **oobeSystem:** before the Welcome/OOBE screens.

Sysprep needs /generalize for specialize-time features such as CopyProfile ([SA] customize-default-local-user-profile.md:79, 99; high).

### Where NTLike features go

| Feature | Path | Pass |
|---|---|---|
| WinPE language | International-Core-WinPE/{SetupUILanguage/UILanguage, InputLocale, SystemLocale, UILanguage, UILanguageFallback, UserLocale} | windowsPE |
| Disks | Setup/DiskConfiguration | windowsPE |
| Target and edition | Setup/ImageInstall/OSImage/{InstallTo, InstallFrom/MetaData, InstallToAvailablePartition, WillShowUI, Compact} | windowsPE |
| EULA, key, owner | Setup/UserData/{AcceptEula, FullName, Organization, ProductKey/{Key, WillShowUI}} | windowsPE |
| WinPE commands | Setup/RunSynchronous/RunSynchronousCommand | windowsPE |
| Drivers for WinPE and target | PnpCustomizationsWinPE/DriverPaths/PathAndCredentials | windowsPE |
| Drivers for offline image | PnpCustomizationsNonWinPE/DriverPaths/PathAndCredentials | offlineServicing, auditSystem |
| UAC | LUA-Settings/EnableLUA | offlineServicing |
| Keep devices across generalize | PnpSysprep/{PersistAllDeviceInstalls, DoNotCleanUpNonPresentDevices} | generalize |
| Rearm | Security-SPP/SkipRearm | generalize |
| Computer identity | Shell-Setup/{ComputerName, TimeZone, RegisteredOwner, RegisteredOrganization, CopyProfile, ProductKey, OEMInformation} | specialize |
| Domain or workgroup | UnattendedJoin/Identification/... | specialize |
| Offline domain join | UnattendedJoin/OfflineIdentification/Provisioning/AccountData | offlineServicing |
| Commands as SYSTEM | Deployment/RunSynchronous/RunSynchronousCommand | specialize |
| Remote Desktop | LocalSessionManager/fDenyTSConnections; RDP-WinStationExtensions/UserAuthentication; Networking-MPSSVC-Svc/FirewallGroups | specialize |
| Locale | International-Core/{InputLocale, SystemLocale, UILanguage, UILanguageFallback, UserLocale} | oobeSystem (or specialize) |
| Accounts | Shell-Setup/UserAccounts/{AdministratorPassword, LocalAccounts, DomainAccounts} | oobeSystem (also auditSystem) |
| Auto-logon | Shell-Setup/AutoLogon | oobeSystem (also specialize, auditSystem; medium) |
| OOBE pages | Shell-Setup/OOBE/* | oobeSystem |
| First-logon commands | Shell-Setup/FirstLogonCommands/SynchronousCommand | oobeSystem |
| Audit mode | Deployment/Reseal/{Mode, ForceShutdownNow} | auditSystem, auditUser, oobeSystem |
| Device encryption | SecureStartup-FilterDriver/PreventDeviceEncryption | oobeSystem (also others) |

---

## 4. windowsPE pass

### 4.1 Microsoft-Windows-International-Core-WinPE
- Children: `SetupUILanguage/UILanguage`, `InputLocale`, `SystemLocale`, `UILanguage`, `UILanguageFallback`, `UserLocale` ([DK] win2025.xml:4-13; high). [R] writes only `UILanguage` (resource/autounattend.xml:5-7). Rufus writes `UILanguage` (wue.c:256-261).
- `InputLocale` is `LCID:KLID`; separate several with `;` ([R] modifier/Locales.cs:35-85).
- fr-FR: LCID `040c`, keyboard `0000040c`, GeoLocation `84`, so `InputLocale` is `040c:0000040c` ([R] resource/UserLocale.json:2068-2072; high).
- Reusable MIT data in [R]:
  - `UserLocale.json`: 686 entries, fields Id, DisplayName, LCID, KeyboardLayout, GeoLocation.
  - `KeyboardIdentifier.json`, `GeoId.json`, `ImageLanguage.json`.
  - `TimeOffset.json`: fields Id, DisplayName.
  - `WindowsEdition.json`: fields Id, DisplayName, ProductKey, Visible.
  - `Component.json`: fields Id, Passes.

### 4.2 Microsoft-Windows-Setup / DiskConfiguration

| Path | Values and rules | Source; confidence |
|---|---|---|
| DiskConfiguration/WillShowUI | Always / OnError / Never. With Never, a disk error ends Setup. Use OnError. | MSL microsoft-windows-setup-diskconfiguration; [RUF] wue.c:155; medium |
| DiskConfiguration/DisableEncryptedDiskProvisioning | true = Rufus's "disable BitLocker" option | [RUF] wue.c:157-158; medium |
| Disk (add) / DiskID | 0-based, as numbered by diskpart | MSL ...-diskconfiguration-disk-diskid; medium |
| Disk/WillWipeDisk | true = delete all partitions on that disk first | [RUF]; [DK] win2025.xml:18; high |
| CreatePartitions/CreatePartition (add) | Children: Order, Type, Size (MB), Extend. Type is Primary, EFI, MSR, Extended or Logical. Extend=true takes the remaining space; do not combine it with Size. EFI on an MBR disk makes Setup fail. | MSL ...-disk-createpartitions-createpartition(-type); [RUF] wue.c:184-201; medium-high |
| ModifyPartitions/ModifyPartition (add) | Children: Order, PartitionID (1-based), Format (NTFS/FAT32), Label, Letter, TypeID, Active (MBR). MSR and Extended cannot be modified. | MSL ...-modifypartition(-typeid); [RUF] wue.c:202-214; medium |
| Recovery partition TypeID | GPT `DE94BBA4-06D1-4D40-A16A-BFD50179D6AC`, MBR `0x27`. [R]'s diskpart also sets `GPT ATTRIBUTES=0x8000000000000001`. | MSL ...-typeid; [R] Disk.cs:350, 368-369; high |

Partition sizes used in practice:
- [R]: ESP 300 / MSR 16 / Recovery 1000 MB ([R] Main.cs:850-852, Disk.cs:352-370).
- Rufus: ESP 260 / MSR 16 / no recovery partition, commenting "Windows setup will do it for us" ([RUF] wue.c:184-201).
- dockur: ESP 128 / MSR 128 ([DK] win2025.xml:21-31).

### 4.3 ImageInstall/OSImage

| Path | Notes | Source; confidence |
|---|---|---|
| InstallTo/{DiskID, PartitionID} | Target partition | [RUF] wue.c:228-231; [DK] 71-74; high |
| InstallToAvailablePartition | true = first partition with enough space. Do not combine with InstallTo; the install fails. | MSL ...-osimage-installto; medium |
| InstallFrom/MetaData (add)/{Key, Value} | Key is `/IMAGE/INDEX`, `/IMAGE/NAME` or `/IMAGE/DESCRIPTION`, upper case. Value must not be empty. | MSL ...-installfrom-metadata-key; [RUF] wue.c:222-227; [DK] win2025.xml:65-70; high |
| InstallFrom/Path (+Credentials) | Path to a different WIM/ESD | MSL, not re-verified; low-medium |
| WillShowUI | OnError | [RUF] 221; [DK] 75; high |
| Compact | true = Compact OS | [IOT] Commercialization/CompactOS.md:46; high |

Server image names: dockur uses `Windows Server 2022 SERVERSTANDARD` and `Windows Server 2025 SERVERSTANDARD` ([DK] win2022.xml:67-68, win2025.xml:66-69) and rewrites the `SERVER<EDITION>` suffix ([DK] answer.sh:1008-1050). Core variants are probably `...SERVERSTANDARDCORE` (unverified). The WIM `<NAME>` may differ from the "Name" that DISM displays (unverified). **Recommendation:** read the WIM at build time and emit `/IMAGE/INDEX`. dockur's fallback answer files do exactly that ([DK] answer.sh:299-322).

### 4.4 UserData and ProductKey
- `UserData/AcceptEula` true, `FullName`, `Organization` ([R] resource/autounattend.xml:8-17; [DK] win2025.xml:87-94; high).
- `ProductKey/Key` format check: `^([A-Z0-9]{5}-){4}[A-Z0-9]{5}$` ([R] ProductKey.cs:21).
- `ProductKey/WillShowUI` is Always, OnError (default) or Never (MSL ...-userdata-productkey-willshowui; medium).

[R]'s four modes ([R] modifier/ProductKey.cs:67-78; high):

| Mode | Key | WillShowUI |
|---|---|---|
| Unattended edition | generic key | OnError |
| Custom | user's key | OnError |
| Interactive | `00000-00000-00000-00000-00000` | Always |
| Firmware (key in BIOS/OA3) | no Key element | Never |

An activation key can also go into `specialize / Shell-Setup / ProductKey` ([R] ProductKey.cs:85-101).

Generic install keys used for edition selection ([R] resource/WindowsEdition.json; high as data):

| Edition | Key |
|---|---|
| Home | YTMG3-N6DKC-DKB77-7M9GH-8HVX7 |
| Home N | 4CPRK-NM3K3-X6XXQ-RXX86-WXCHW |
| Home Single Language | BT79Q-G7N6G-PGBYW-4YWX6-6F4BT |
| Education | YNMGQ-8RYV3-4PGQ3-C8XTP-7CFBY |
| Education N | 84NGF-MHBT6-FXBX8-QWJK7-DRR8H |
| Pro | VK7JG-NPHTM-C97JM-9MPGT-3V66T |
| Pro N | 2B87N-8KFHP-DKV6R-Y2C8J-PKCKT |
| Pro Education | 8PTT6-RNW4C-6V7J2-C2D3X-MHBPB |
| Pro Education N | GJTYN-HDMQY-FRR76-HVGC7-QPF8P |
| Pro for Workstations | DXG7C-N36C4-C4HTG-X4T3X-2YV77 |
| Pro N for Workstations | WYPNQ-8C467-V2W6J-TX4WX-WT2RQ |
| Enterprise | XGVPP-NMH47-7TTHJ-W3FW7-8HV2C |
| Enterprise N | WGGHN-J84D6-QYCPR-T7PJ7-X766F |

KMS client keys (GVLK) from [WSD] WindowsServerDocs/get-started/kms-client-activation-keys.md (ms.date 06/25/2025; high):

| Edition | Key | Line |
|---|---|---|
| Windows 11/10 Pro | W269N-WFGWX-YVC9B-4J6C9-T83GX | 54 |
| Pro N | MH37W-N47XK-V7XM9-C7227-GCQG9 | 55 |
| Pro for Workstations | NRG8B-VKK3Q-CXVCJ-9G2XF-6Q84J | 56 |
| Pro Education | 6TP4R-GNPTD-KYYHQ-7B7DP-J447Y | 58 |
| Education | NW6C2-QMPVW-D7KKK-3GKT6-VCFB2 | 60 |
| Enterprise | NPPR9-FWDCX-D2C8J-H872K-2YT43 | 62 |
| Enterprise N | DPH2V-TTNVB-4X9Q3-TJR4H-KHJW4 | 63 |
| Enterprise LTSC 2024 / LTSC 2021 / LTSC 2019 | M7XTQ-FN8P6-TTKYV-9D4CC-J462D | 73 |
| Server 2025 Standard | TVRH6-WHNXV-R9WG3-9XRFY-MY832 | 152 |
| Server 2025 Datacenter | D764K-2NDRG-47T6Q-P8T8W-YP6DF | 153 |
| Server 2025 Datacenter: Azure Edition | XGN3F-F394H-FD2MY-PP6FD-8MCRC | 154 |
| Server 2022 Standard | VDYBN-27WPP-V4HQT-9VMD4-VMK7H | 160 |
| Server 2022 Datacenter | WX4NM-KYWYW-QJJR4-XV3QB-6VM33 | 161 |
| Server 2022 Datacenter: Azure Edition | NTBV8-9K7Q8-V27C6-M2BTV-KHMXV | 162 |

dockur uses the generic Pro key on consumer ISOs and GVLKs on Enterprise, IoT, LTSC and Server ISOs ([DK] grep of `<Key>` in assets/*.xml). Whether a GVLK selects the edition on consumer (retail) media is not verified (low).

### 4.5 RunSynchronous (windowsPE)
- Structure: `RunSynchronous/RunSynchronousCommand wcm:action="add"` with `Order`, `Path`, `Description`, optional `Credentials{Domain, Username, Password}` (plain text) and `WillReboot` (Always / OnRequest / Never, default Never).
- Commands run as SYSTEM inside WinPE.
- `Path` is at most 259 characters; Order is 1-500.
- Sources: MSL microsoft-windows-setup-runsynchronous(-runsynchronouscommand-path), medium; [R] Main.cs:76-84.
- [R] keeps each generated WinPE command at or under 255 characters (Main.cs:190-225; high) and runs larger logic from files, e.g. `X:\pe.cmd` (Disk.cs:206-213).

### 4.6 Other Setup children
- `DynamicUpdate/{Enable, WillShowUI}`: windowsPE only. Values true/false; the search extract says false is the default (medium-low). dockur sets `false` and `Never` (win2025.xml:79-82).
- `UpgradeData/{Upgrade false, WillShowUI Never}` ([DK] 83-86).
- `UseConfigurationSet` true tells Setup to use the configuration set: `$OEM$` and drivers next to the answer file, with `%configsetroot%` usable in paths ([SA] computer-screen-black-during-installation.md:77-142 sample; [DK] answer.sh:1155-1240 enables it so `$OEM$` is processed; [R] default false, Main.cs:379; medium-high).
- `EnableFirewall` and `Diagnostics/OptIn` ([DK] 95-98; low importance).

### 4.7 Drivers
- `Microsoft-Windows-PnpCustomizationsWinPE/DriverPaths/PathAndCredentials wcm:action="add" wcm:keyValue="1"` takes a local or UNC `Path` and optional `Credentials{Domain, Username, Password}`. The password is plain text; there is no PlainText element ([SA] limitations-dollar-sign-winpedriver-dollar-sign.md:219-238; high).
- `$WinPEDriver$` is a setup.exe feature. Setup searches all drives for it; setupact.log shows "PnPIBS: Checking for pre-configured driver directory C:\$WinPEDriver$" ([SA] same file:32, 194-211; high).
- [R] in pe.cmd mode loads `$WinPEDriver$` with drvload and later runs `dism /Add-Driver /Recurse` on the applied image (Disk.cs:451-454, 707-713).

### 4.8 Windows 11 checks and 24H2+ Setup
- **LabConfig values:** `HKLM\SYSTEM\Setup\LabConfig`, DWORDs `BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck` = 1 (sources in 1.9).
  - Rufus prefers to write them into the offline SYSTEM hive of boot.wim index 2, and only falls back to unattend ([RUF] wue.c:1253-1324).
  - `HKLM\SYSTEM\Setup\MoSetup /v AllowUpgradesWithUnsupportedTPMOrCPU` = 1 applies to upgrades only ([DK] win11x64.xml:106; medium).
  - Do not emit other "Bypass*" names; none of the three tools use them.
- **24H2+ "new Setup":** autounattend is still processed; all three tools target 24H2/25H2 (high). Community reports (low-medium; elevenforum threads 29057, 29237, 25706, 33329; NTLite forum):
  - DiskConfiguration/InstallTo failing on 24H2 where the same file worked on 23H2.
  - Stray answer files under `Windows\Panther` inside install.wim causing conflicts.
  - A workaround that forces the legacy Setup by setting boot.wim `HKLM\SYSTEM\Setup` `CmdLine` = `X:\sources\setup.exe` (mixed results).
- **Way around Setup's UI:** [R]'s `ICmdPESettings` mode drops all windowsPE components ([R] Disk.cs:171-174) and runs its own `X:\pe.cmd`:
  - diskpart (GPT: `CLEAN`, `CONVERT GPT`, EFI 300 FAT32, MSR 16, primary NTFS, recovery partition with the TypeID above).
  - `dism.exe /Apply-Image ... /ApplyDir:W:\ [/Compact] /CheckIntegrity /Verify`.
  - `bcdboot.exe W:\Windows /s S:`.
  - `copy` of the answer file to `W:\Windows\Panther\unattend.xml`.
  - `wpeutil reboot`.
  - Sources: [R] Disk.cs:352-370, 643-649, 702-703, 834; high.
  - This is the most deterministic path for NTLike's own WinPE (USB, FOG-less PXE, WDS-as-PXE).

---

## 5. generalize pass (sysprep)

- **`Microsoft-Windows-PnpSysprep/PersistAllDeviceInstalls`**: true keeps the installed PnP devices and drivers through generalize (default false). Use true only for identical hardware.
- **`DoNotCleanUpNonPresentDevices`**: true keeps devices that are not present; use it together with Persist=true.
- Both: MSL microsoft-windows-pnpsysprep-*, medium. dockur sets Persist=true for VMs ([DK] win2025.xml:107-109). Note dockur spells the component `PnPSysprep`; [R] and MSL spell it `PnpSysprep`.
- **`Microsoft-Windows-Security-SPP/SkipRearm`**: 1 skips the licensing rearm and is meant for lab iterations. Remove it for production, otherwise KMS counts do not increase ([SA] error-occurs-when-running-sysprep-generalize.md:49-62; high).
- **CopyProfile**: `specialize / Shell-Setup / CopyProfile` = true copies the built-in Administrator profile to the default profile.
  - Requires `/generalize`.
  - Success shows in `%systemroot%\panther\unattendgc\setupact.log` as `[shell unattend] CopyProfile succeeded.`.
  - The built-in admin profile is deleted afterwards.
  - Source: [SA] customize-default-local-user-profile.md:52, 79, 85-89, 99-100 (ms.date 02/12/2026); high.
- **Audit-mode reference builds:** `Microsoft-Windows-Deployment/Reseal/{Mode Audit|OOBE, ForceShutdownNow}` is valid in auditSystem, auditUser and oobeSystem.
  - Do not use Mode=Audit with ForceShutdownNow=true in oobeSystem; it causes a reboot loop.
  - Do not combine Reseal with Deployment/Generalize.
  - Source: MSL microsoft-windows-deployment-reseal(-forceshutdownnow); medium.

---

## 6. specialize pass

### 6.1 Microsoft-Windows-Shell-Setup
- **ComputerName** (MSL microsoft-windows-shell-setup-computername; high together with [R]/[DK]):
  - 15 characters maximum.
  - `*` or empty means a random name, built from up to 7 characters of FullName/Organization, a hyphen and random characters (medium). Omitting the element also gives a random name, and [R] uses this for its Random mode (ComputerName.cs:93-94).
  - [R] rejects: whitespace, all digits, and any of `{ | } ~ [ \ ] ^ ' : ; < = > ? @ ! " # $ % ` ( ) + / . , * &` ([R] ComputerName.cs:22-45).
  - dockur's stricter check (1.19) is better for domain use.
- **RegisteredOwner, RegisteredOrganization**: specialize or oobeSystem (medium). dockur sets them in oobeSystem (win2025.xml:238-239).
- **TimeZone**: a Windows time-zone ID.
  - Examples: `Romance Standard Time` = "(UTC+01:00) Brussels, Copenhagen, Madrid, Paris" ([R] resource/TimeOffset.json:227-228); `W. Europe Standard Time` (219); `UTC` (199).
  - [R] puts it in specialize (modifier/TimeZone.cs:17-21); Rufus puts it in oobeSystem (wue.c:336-343). Both work (medium-high).
- **OEMInformation**: children Manufacturer, Model, SupportHours, SupportPhone, SupportProvider, SupportURL, Logo ([DK] win2025.xml:120-127; high). MSL marks some as deprecated or legacy (medium).
- **ProductKey** (activation): see 4.4.

### 6.2 Microsoft-Windows-UnattendedJoin / Identification
Structure (as dockur builds it, [DK] answer.sh:701-769):

```xml
<component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
  <Identification>
    <Credentials>
      <Domain>CONTOSO</Domain>              <!-- omit when Username is a UPN user@domain (dockur answer.sh:728) -->
      <Username>svc-join</Username>
      <Password>plain text</Password>       <!-- no PlainText/obfuscation for domain passwords -->
    </Credentials>
    <JoinDomain>contoso.local</JoinDomain>
    <MachineObjectOU>OU=Postes,DC=contoso,DC=local</MachineObjectOU>
  </Identification>
</component>
```

- **Children** (MSL microsoft-windows-unattendedjoin-identification-*; medium): Credentials{Domain, Username, Password}, JoinDomain, JoinWorkgroup, MachineObjectOU (LDAP DN), UnsecureJoin, MachinePassword, DebugJoin, DebugJoinOnlyOnThisError, TimeoutPeriodInMinutes, Provisioning/AccountData.
- **JoinDomain vs JoinWorkgroup:** JoinDomain overrides JoinWorkgroup; dockur forbids using both, and forbids an OU without a domain ([DK] answer.sh:1489-1504).
- **UnsecureJoin=true** joins a pre-staged account with `MachinePassword` and no Credentials (medium).
- **dockur's input rules:**
  - It rejects `DOMAIN\user` because "unattended setup stores the domain separately from the credential username"; accept `user` or `user@domain` (answer.sh:1651).
  - Domain name regex: answer.sh:1605-1630.
  - Workgroup: at most 15 characters, none of `" / \ [ ] : ; | = , + * ? < >` (answer.sh:1457-1487).
- **Network:** "Windows must be able to resolve and reach the domain controller through the domain's DNS server" during specialize ([DK] readme.md:241). The NIC driver must already be in the image.
- **Logs:** `%WINDIR%\Panther\UnattendGC\setupact.log` and `%WINDIR%\debug\NetSetup.LOG` (medium).
- **Domain group as local admin** ([DK] answer.sh:640-682; medium-high): in oobeSystem, `UserAccounts/DomainAccounts/DomainAccountList wcm:action="add"` containing `<Domain>` and `DomainAccount wcm:action="add"` with `Name` and `Group` (e.g. Administrators).

### 6.3 Other specialize components
- **Microsoft-Windows-Deployment/RunSynchronous/RunSynchronousCommand** (add) with Order, Path, Description, WillReboot. Runs as SYSTEM (MSL; medium-high; [R] Main.cs:96-104; [DK] win2025.xml:158-166). Keep long logic in script files.
- **RDP** ([DK] win2025.xml:173-187; [R] modifier/Optimizations.cs:311-317; high):
  - `Microsoft-Windows-TerminalServices-LocalSessionManager/fDenyTSConnections` = false.
  - `Microsoft-Windows-TerminalServices-RDP-WinStationExtensions/UserAuthentication`: 0 means NLA is not required. Keep 1 for domain PCs.
  - `Networking-MPSSVC-Svc/FirewallGroups/FirewallGroup wcm:action="add" wcm:keyValue="RemoteDesktop"` with `<Active>true</Active><Profile>all</Profile><Group>@FirewallAPI.dll,-28752</Group>`. Profile can be all, domain, private or public.
  - [R] does the same with `netsh.exe advfirewall firewall set rule group="@FirewallAPI.dll,-28752" new enable=Yes` and `reg.exe add "HKLM\SYSTEM\CurrentControlSet\Control\Terminal Server" /v fDenyTSConnections /t REG_DWORD /d 0 /f`.
- **Microsoft-Windows-DNS-Client** (medium, not re-verified): DNSDomain; `DNSSuffixSearchOrder/DomainName wcm:action="add" wcm:keyValue="1"`; UseDomainNameDevolution; `Interfaces/Interface wcm:action="add"` with Identifier, `DNSServerSearchOrder/IpAddress wcm:action="add" wcm:keyValue="1"`, DNSDomain, EnableAdapterDomainNameRegistration, DisableDynamicUpdate.
- **`Microsoft-Windows-SQMApi/CEIPEnabled`**: 0 opts out ([DK] 145-147).
- **`Microsoft-Windows-Security-SPP-UX/SkipAutoActivation`**: true ([DK] 115-117). Do not set it in KMS environments.
- **`Microsoft-Windows-LUA-Settings/EnableLUA`**: false disables UAC. The pass is **offlineServicing** ([DK] 101-105; [R] Component.json:195). [R]'s alternative is a registry write `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System /v EnableLUA /d 0` in specialize (Optimizations.cs:301-304).
- **Server only:** `Microsoft-Windows-ServerManager-SvrMgrNc/DoNotOpenServerManagerAtLogon` = true ([DK] 167-169).
- **Device encryption:** `PreventDeviceEncryption` via component or registry `HKLM\SYSTEM\CurrentControlSet\Control\BitLocker /v PreventDeviceEncryption /d 1` ([R] Optimizations.cs:478-481; [DK]/[RUF] component in oobeSystem). Use it on FOG reference machines; sysprep reportedly refuses BitLocker-encrypted OS volumes (low-medium).

---

## 7. oobeSystem pass (Microsoft-Windows-Shell-Setup)

### 7.1 OOBE settings

| Element | Use | Source; confidence |
|---|---|---|
| HideEULAPage | true | [R] resource/autounattend.xml:30-39; [RUF] 322-333; high |
| HideOEMRegistrationScreen | true | [DK] 230; high |
| HideOnlineAccountScreens | true hides Microsoft account sign-in ("primarily for enterprises"). [R] sets true only for its interactive-local-account mode; with accounts defined in the file it leaves false. | MSL; [R] Users.cs:170-176, autounattend.xml:37; medium/high |
| HideWirelessSetupInOOBE | true; Rufus says it avoids "Let's connect you to a network" | [RUF] 322-333; medium |
| HideLocalAccountScreen | Server only: hides the Administrator password page; default false | MSL ...-oobe-hidelocalaccountscreen; medium |
| ProtectYourPC | 3 = express settings off. [R]: DisableAll→3, EnableAll→1, Interactive→element removed. | [R] modifier/ExpressSettings.cs:7-20; high. MSL says 1 and 2 both enable; the difference is unverified |
| NetworkLocation | deprecated | MSL; medium |
| SkipMachineOOBE, SkipUserOOBE | deprecated; Microsoft says do not use. dockur still sets both for VMs. | MSL automate-oobe; [DK] 235-236; medium-high |

Known 24H2 issue: after sysprep, the "Who's going to use this device?" page may appear despite the Hide* settings (Microsoft Q&A 2105735, https://learn.microsoft.com/en-us/answers/questions/2105735/win11-24h2-sysprep-oobe-cant-suppress-whos-going-t; low). Defining a LocalAccount or joining a domain in the answer file is the usual remedy (unverified).

### 7.2 UserAccounts

```xml
<UserAccounts>
  <AdministratorPassword><Value>B64</Value><PlainText>false</PlainText></AdministratorPassword>
  <LocalAccounts>
    <LocalAccount wcm:action="add">
      <Name>itadmin</Name><DisplayName>IT Admin</DisplayName><Description>...</Description>
      <Group>Administrators</Group>
      <Password><Value>B64</Value><PlainText>false</PlainText></Password>
    </LocalAccount>
  </LocalAccounts>
</UserAccounts>
```

- **Valid passes:** LocalAccounts are valid in auditSystem and oobeSystem (MSL ...-useraccounts-localaccounts-localaccount-name; medium).
- **Group:** English (language-neutral) group names; several are separated by `;`, e.g. `Administrators;Power Users` ([RUF] wue.c:365; MSL; high).
- **DisplayName:** at most 256 characters (MSL; medium).
- **Name rules** (combined; [R] Users.cs:124-156, 183-195; [DK] answer.sh:1527-1600; MSL; high):
  - At most 20 characters, not empty.
  - None of `/ \ [ ] : ; | = , + * ? < > " % @`.
  - Must not end with `.`, and must not be only spaces or dots.
  - Reserved names: administrator, guest, defaultaccount, system, network service, local service, none, wdagutilityaccount, wsiaccount. Rufus also blocks localized Administrator names, HelpAssistant and KRBTGT ([RUF] wue.c:111-115).
  - Must differ from the ComputerName.
- **Required admin:** [R] requires at least one account in Administrators ([R] Users.cs:52-67).
- **AdministratorPassword** sets the built-in Administrator's password. On Server it is needed to skip the password page ([DK] win2025.xml:208-211; medium).
- **dockur's password limit:** at most 127 characters, no control characters ([DK] answer.sh:1506-1525; that limit is dockur's own).

### 7.3 AutoLogon
- Children: `Enabled` true, `LogonCount`, `Username`, optional `Domain`, `Password{Value, PlainText}`.
- [R] uses LogonCount 1, then resets `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon` `AutoLogonCount` to 0 at first logon ([R] Users.cs:197-227; high).
- dockur's LogonCount 65432 is a VM convenience only ([DK] answer.sh:682).
- A domain AutoLogon needs `Domain` and `PlainText` true ([DK] answer.sh:671-690; medium).

### 7.4 FirstLogonCommands
- Structure: `FirstLogonCommands/SynchronousCommand wcm:action="add"` with Order, CommandLine, Description, RequiresUserInput. oobeSystem only.
- Write only one FirstLogonCommands section ([RUF] wue.c:379-380 comment).
- They run when the first user logs on. Combine them with AutoLogon to an admin when they must run unattended and elevated; [R]'s cleanup requires that ([R] Main.cs:116-124, Delete.cs).
- For SYSTEM-context cleanup on domain machines without AutoLogon, use `%WINDIR%\Setup\Scripts\SetupComplete.cmd` instead. It is reported not to run on some OEM-key machines (unverified, low).

### 7.5 International-Core (oobeSystem)
`InputLocale`, `SystemLocale`, `UILanguage`, `UILanguageFallback`, `UserLocale` ([R] resource/autounattend.xml:24-29; [RUF] 472-489; high). The UI language pack must be present in the image.

---

## 8. Passwords and sensitive data

Algorithm (high): `Value = Base64(UTF-16LE(password + suffix))`, `PlainText = false`.
- Suffix `Password` for `LocalAccounts/LocalAccount/Password` and `AutoLogon/Password`.
- Suffix `AdministratorPassword` for `UserAccounts/AdministratorPassword`.
- Sources: [R] Users.cs:229-238; [DK] answer.sh:1756-1765.

Test vectors (python-verified; the dockur values decode to `admin`):

| password | suffix | Value |
|---|---|---|
| `P@ss` | Password | `UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA` |
| `P@ss` | AdministratorPassword | `UABAAHMAcwBBAGQAbQBpAG4AaQBzAHQAcgBhAHQAbwByAFAAYQBzAHMAdwBvAHIAZAA=` |
| empty | Password | `UABhAHMAcwB3AG8AcgBkAA==` (used by Rufus, wue.c:371-374) |
| `admin` | Password | `YQBkAG0AaQBuAFAAYQBzAHMAdwBvAHIAZAA=` ([DK] win2025.xml:203) |
| `admin` | AdministratorPassword | `YQBkAG0AaQBuAEEAZABtAGkAbgBpAHMAdAByAGEAdABvAHIAUABhAHMAcwB3AG8AcgBkAA==` ([DK] 209) |

Rules:
- Only those three elements can be hidden. "Domain account passwords are not hidden." Product keys and domain or share passwords stay in clear text (MSL wsim/hide-sensitive-data-in-an-answer-file; medium-high).
- Setup removes sensitive data (domain passwords, product keys) from the cached answer file at the end of each pass (learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/windows-setup-automation-overview; medium). Community reports show the placeholder `*SENSITIVE*DATA*DELETED*` in Panther copies (low-medium).
- A 2025-09 borncity report claims `unattend-original.xml` on 24H2 kept a plain-text admin password; commenters dispute it (low). [R] deletes both files anyway ([R] Delete.cs:20-26).
- NTLike cleanup list: `%WINDIR%\Panther\unattend.xml`, `%WINDIR%\Panther\unattend-original.xml`, `%WINDIR%\System32\Sysprep\unattend.xml` (if used), and any NTLike script that contains secrets.

---

## 9. Where Setup finds the answer file

Implicit search order (windows-setup-automation-overview; medium):
1. Registry value `HKLM\System\Setup` `UnattendFile`, which may name any file. [R]'s pe.cmd reads it (Disk.cs:436).
2. `%WINDIR%\Panther\Unattend\` (Unattend.xml or Autounattend.xml). The doc qualifies this for installs started from WinPE; details unverified.
3. `%WINDIR%\Panther\`, the cache. An explicit `/unattend:` replaces it, and Microsoft says not to reuse it. Stale copies here can hijack later boots, so NTLike should delete them before sysprep.
4. Root of removable read/write media, in drive-letter order.
5. Root of removable read-only media.
6. `\Sources` of the distribution (Autounattend.xml, for windowsPE/offlineServicing), or `%WINDIR%\System32\Sysprep` (Unattend.xml, for the other passes).
7. `%SYSTEMDRIVE%` root.

Placement facts (high):
- In WinPE, Setup picks up `autounattend.xml` from the root of mounted drives ([SA] limitations...:215).
- With a windowsPE section, a copy at boot.wim root as `Autounattend.xml` is used, and Setup carries it to `%WINDIR%\Panther\unattend.xml` ([RUF] wue.c:1327-1337).
- Without a windowsPE section it is not carried over (rufus issue 1981). Use `\sources\$OEM$\$$\Panther\unattend.xml`; `$OEM$\$$` is copied into `%WINDIR%` ([RUF] wue.c:1338-1357).
- Windows To Go and DISM apply: copy to `<W>:\Windows\Panther\unattend.xml` ([RUF] 1156-1167; [R] Disk.cs:702-703).
- Sysprep: `sysprep.exe ... /unattend:<file>` ([SA] customize-default-local-user-profile.md:79).
- offlineServicing on an image: `dism /Image:<dir> /Apply-Unattend:<file>` ([RUF] 1098).

---

## 10. Local accounts and avoiding a Microsoft account (25H2, late 2026)

- `bypassnro.cmd` was removed in Insider build 26200.5516 (March 2025). `start ms-cxh:localonly` was removed in builds 26220.6772 / 26120.6772 (October 2025), with Microsoft stating it is "removing known mechanisms for creating a local account in the Windows Setup experience (OOBE)". Source: Windows Insider Blog release notes seen via search; URL not re-verified; medium.
- The `BypassNRO` registry value is reported not working on 25H2 (https://techcommunity.microsoft.com/discussions/windows11/why-oobebypassnro-not-working-for-windows-11-25h2/4465864; low-medium). [R] and Rufus still emit it: `reg.exe add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE" /v BypassNRO /t REG_DWORD /d 1 /f` in specialize ([R] Bypass.cs:25-28; [RUF] 273-276). Treat it as best effort.
- Creating `LocalAccounts` in the answer file is the mechanism all three maintained tools rely on. Rufus: "If we create a local account in unattend.xml, then we can get Windows 11 22H2 to skip MSA even if the network is connected" (wue.c:358-359).
- 25H2 community guides report it works (https://www.starwindsoftware.com/blog/install-windows-11-25h2-with-local-account/; https://dev.to/alanwest/how-to-set-up-windows-11-without-a-microsoft-account-2026-edition-4c7a; medium-low). There is no Microsoft statement either way. Test every new build.
- Domain-joined machines (UnattendedJoin or FOG) avoid the issue.

---

## 11. Domain join options

| Option | How | Secrets on the client | Notes |
|---|---|---|---|
| UnattendedJoin | Section 6.2, specialize | Plain-text join account in the answer file until Setup scrubs it; delete files | Needs a DC reachable during specialize |
| Offline domain join (ODJ) | `djoin.exe /provision /domain contoso.local /machine PC-0001 [/machineou "OU=..."] [/dcname DC01] [/reuse] /savefile PC-0001.txt`, or `/printblob` for base64 output. Paste it into `Identification/Provisioning/AccountData` (specialize) or `OfflineIdentification/Provisioning/AccountData` (offlineServicing). Windows-side alternative: `djoin /requestodj /loadfile PC-0001.txt /windowspath W:\Windows`. | Machine secret for one account only, no user credentials | MSL djoin / unattendedjoin; medium. FOS is Linux and cannot run djoin, so from FOG only the AccountData route works. Precedence of Provisioning over Credentials is unverified. |
| FOG client 0.13.0 | Sets the hostname (`NetRenameMachineInDomain` or `SetComputerNameEx`), then `NetJoinDomain` with `NETSETUP_JOIN_DOMAIN \| NETSETUP_JOIN_WITH_NEW_NAME \| NETSETUP_ACCT_CREATE` (0x1 \| 0x400 \| 0x2). Retries without ACCT_CREATE on 2224 and without the OU on 2/50/1355, then reboots. | Join credentials come from the FOG server | [FC] WindowsHostName.cs:33-34, 78-99, 103-176; high. Omit UnattendedJoin and use `ComputerName *`. |

---

## 12. FOG integration (FOG 1.8.1.30, FOS master)

### 12.1 What FOS gives a post-download script
- **Kernel-line variables** `osid`, `hostname`, `hostearly`, `img`, and others ([FOG] BootMenuBase.php:63-70 TASK_KEYS; `hostname=` at 957; `hostearly=1` at 1007).
- **FOS osid values:** 9 = Windows 10, 10 = Windows 11, 11 = Windows Server ([FOS] funcs.sh:2697-2711).
- **hostinfo.php exports**, one line each as `[[ -z $X ]] && export X='...'` (hostinfo.php:537-543):
  - `hostusead`, `hostaddomain`, `hostaduser`, `hostadou` (semicolons stripped), `hostadpass`, `hostproductkey` (hostinfo.php:396-401).
  - `imagename`, `imageosid`, and inventory fields.
- **Password and product key gating:** they are sent only when `FOG_HOSTKEY_ALLOWED_SOURCES` is set and the caller is inside it. The code comment says "FOS itself reads neither value; a post download script can" (hostinfo.php:355-380; high).
- **FOS secrets:** scripts served from the FOG server's script store, over HTTPS, get `$FOGSECRET_<NAME>` variables. Scripts under `/images/postdownloadscripts/` get none ([FOS] funcs.sh:3871-3895, 4616-4695; [FOG] packages/web/src/Pages/FosSecretManagement.php:24-29, packages/web/src/Net/FosSecretsEndpoint.php:20-43; high).
- **Order:** the post-download script runs before FOS's own `changeHostname` ([FOS] funcs.sh:3884-3913).
- **Hostname early:** `changeHostname` mounts the partition with `ntfs-3g -o remove_hiberfile,rw <part> /ntfs` and edits registry keys only ([FOS] 2388-2470; high).

### 12.2 Recommended flow for a sysprepped image
1. **Reference machine.** Install with A plus `Deployment/Reseal/Mode=Audit`, or use Ctrl+Shift+F3. Customize. Keep BitLocker off. Delete any old `%WINDIR%\Panther\unattend*.xml`.
2. **Sysprep** with answer file B: `sysprep.exe /generalize /oobe /shutdown /unattend:C:\Windows\System32\Sysprep\unattend.xml`.
   - B leaves `ComputerName *` and placeholder join values.
   - Inject drivers offline into the image (`dism /Add-Driver`) before capture. offlineServicing never runs after a FOG deploy.
3. **Capture** with FOG.
4. **Deploy.** The post-download script (12.3) patches `/ntfs/Windows/Panther/unattend.xml`. On first boot, specialize joins the domain and oobeSystem creates the break-glass admin.
5. **Alternative:** keep `ComputerName *`, omit UnattendedJoin, and let the FOG client rename and join after first boot (one extra reboot).

### 12.3 Post-download patch step (tested core)
Sketch for `fog.postdownload`, which FOS sources as root. It relies on FOS helpers `getPartitions`/`fsTypeSetting` and the globals `$disks`, `$parts`, `$fstype` ([FOS] funcs.sh:550, 2822). Verify them on your FOS build.

```bash
case "$osid" in 9|10|11) ;; *) return 0 ;; esac
xmlesc() { printf '%s' "$1" | sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' -e 's/"/\&quot;/g'; }
sedesc() { printf '%s' "$1" | sed -e 's/[\\&|]/\\&/g'; }
put()    { sed -i "s|$1|$(sedesc "$(xmlesc "$2")")|g" "$3"; }
patch_ua() {   # $1 = .../Windows/Panther/unattend.xml (skeleton B placeholders)
  local ua="$1" creddomain user
  [[ -n $hostname ]] && sed -i "s|<ComputerName>\*</ComputerName>|<ComputerName>$(sedesc "$(xmlesc "$hostname")")</ComputerName>|" "$ua"
  if [[ $hostusead == 1 && -n $hostaddomain && -n $hostaduser && -n $hostadpass ]]; then
    creddomain="$hostaddomain"; user="$hostaduser"
    case "$user" in *\\*) creddomain="${user%%\\*}"; user="${user#*\\}" ;; *@*) creddomain="" ;; esac
    if [[ -z $creddomain ]]; then sed -i '/<Domain>NTLIKE-JOIN-CREDDOMAIN<\/Domain>/d' "$ua"; else put NTLIKE-JOIN-CREDDOMAIN "$creddomain" "$ua"; fi
    put NTLIKE-JOIN-USER "$user" "$ua"; put NTLIKE-JOIN-PASSWORD "$hostadpass" "$ua"; put NTLIKE-JOIN-DOMAIN "$hostaddomain" "$ua"
    if [[ -n $hostadou ]]; then put NTLIKE-JOIN-OU "$hostadou" "$ua"; else sed -i '/<MachineObjectOU>NTLIKE-JOIN-OU<\/MachineObjectOU>/d' "$ua"; fi
  else
    sed -i '/<component name="Microsoft-Windows-UnattendedJoin"/,/<\/component>/d' "$ua"
  fi
}
mkdir -p /ntfs
for disk in $disks; do
  getPartitions "$disk"
  for part in $parts; do
    fsTypeSetting "$part"; [[ $fstype == ntfs ]] || continue
    umount /ntfs >/dev/null 2>&1; ntfs-3g -o rw "$part" /ntfs >/dev/null 2>&1 || continue
    [[ -f /ntfs/Windows/Panther/unattend.xml ]] && patch_ua /ntfs/Windows/Panther/unattend.xml
    umount /ntfs
  done
done
```

---

## 13. WDS integration

### 13.1 Status as of 2026
- **Windows Setup in WDS mode** "is no longer supported starting with Windows 11". Workflows using boot.wim from Windows 11 or post-2022 Server media are **blocked**. Server 2022 boot.wim shows a non-blocking deprecation notice. "Windows Setup can still run from a network share", and custom boot.wim workflows (MDT, ConfigMgr) are unaffected. Source: https://learn.microsoft.com/en-us/windows/deployment/wds-boot-support; medium-high.
- **MSL marks the `WindowsDeploymentServices` settings as not applying to Windows 11** (medium).
- **CVE-2026-0386 hardening** (https://support.microsoft.com/en-US/servicing/os/windows/2025/12/windows-deployment-services-wds-hands-free-deployment-hardening-guidance-related-to-cve-2026-0386; medium-high):
  - Phase 1 began 2026-01-13.
  - After the 2026-04-14 updates, "hands-free deployment" is disabled by default and unsupported. That is the unattend.xml served to the WDS client over unauthenticated RPC from RemoteInstall.
  - Override: `HKLM\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend`, DWORD `AllowHandsFreeFunctionality`. 0 = secure (blocked), 1 = insecure (allowed). One localized copy names it `AllowHandsFreeDeployment`, so confirm against the English KB (medium).
  - Configuration Manager is not affected.

### 13.2 Two-file model (Windows 10 / Server 2022 legacy only)
- **WDS client unattend** (windowsPE only; skeleton C), set per server or per architecture:
  - Command: `wdsutil /Set-Server /WdsUnattend /Policy:Enabled /File:WdsClientUnattend\unattend.xml /Architecture:x64`.
  - Optional `/CommandlinePrecedence:{Yes|No}`.
  - The doc lists `/Architecture:{x86 | ia64 | x64}`; its example has a stray space in the path.
  - Source: [WSD] administration/windows-commands/wdsutil-set-server.md:51-55, 135, 159; doc ms.date 2017; high as documented.
- **Per prestaged device:** `wdsutil /Add-Device /Device:<name> /ID:<GUID|MAC> /WdsClientUnattend:<relative path> [/JoinDomain:{Yes|No}] [/OU:<DN>]`, or `/Set-Device ... /WdsClientUnattend:` ([WSD] wdsutil-add-device.md:19, 30; wdsutil-set-device.md:18, 28, 44).
- **Image unattend** (specialize/oobeSystem, i.e. skeleton B without generalize), bound to the install image: `wdsutil /Set-Image ... /UnattendFile:<full path> /OverwriteUnattend:Yes` ([WSD] wdsutil-set-image.md:30-31, 47-48, 61).

### 13.3 Recommendation for Windows 11 and Server 2025
Use WDS only for PXE/TFTP of an ADK WinPE boot image, then do one of the following:
- Run NTLike's apply script in the [R] pe.cmd style (4.8).
- Run `setup.exe /unattend:` from a network share.
- Use FOG.

Keep credentials out of anything served without authentication.

---

## 14. XML skeletons
All three are validated as described in section 0. Placeholders are in CAPS.

### (A) ISO/USB autounattend.xml: UEFI clean install, Windows 11 24H2/25H2 Pro, fr-FR, local admin, OOBE skipped
Password `P@ss` obfuscated (section 8). Remove the LabConfig commands for Windows 10 and for supported hardware.

```xml
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="windowsPE">
    <component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <SetupUILanguage>
        <UILanguage>fr-FR</UILanguage>
      </SetupUILanguage>
      <InputLocale>040c:0000040c</InputLocale>
      <SystemLocale>fr-FR</SystemLocale>
      <UILanguage>fr-FR</UILanguage>
      <UserLocale>fr-FR</UserLocale>
    </component>
    <component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <RunSynchronous>
        <RunSynchronousCommand wcm:action="add">
          <Order>1</Order>
          <Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassTPMCheck /t REG_DWORD /d 1 /f</Path>
        </RunSynchronousCommand>
        <RunSynchronousCommand wcm:action="add">
          <Order>2</Order>
          <Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassSecureBootCheck /t REG_DWORD /d 1 /f</Path>
        </RunSynchronousCommand>
        <RunSynchronousCommand wcm:action="add">
          <Order>3</Order>
          <Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassRAMCheck /t REG_DWORD /d 1 /f</Path>
        </RunSynchronousCommand>
      </RunSynchronous>
      <DiskConfiguration>
        <WillShowUI>OnError</WillShowUI>
        <Disk wcm:action="add">
          <DiskID>0</DiskID>
          <WillWipeDisk>true</WillWipeDisk>
          <CreatePartitions>
            <CreatePartition wcm:action="add">
              <Order>1</Order>
              <Type>EFI</Type>
              <Size>300</Size>
            </CreatePartition>
            <CreatePartition wcm:action="add">
              <Order>2</Order>
              <Type>MSR</Type>
              <Size>16</Size>
            </CreatePartition>
            <CreatePartition wcm:action="add">
              <Order>3</Order>
              <Type>Primary</Type>
              <Extend>true</Extend>
            </CreatePartition>
          </CreatePartitions>
          <ModifyPartitions>
            <ModifyPartition wcm:action="add">
              <Order>1</Order>
              <PartitionID>1</PartitionID>
              <Format>FAT32</Format>
              <Label>System</Label>
            </ModifyPartition>
            <ModifyPartition wcm:action="add">
              <Order>2</Order>
              <PartitionID>3</PartitionID>
              <Format>NTFS</Format>
              <Label>Windows</Label>
              <Letter>C</Letter>
            </ModifyPartition>
          </ModifyPartitions>
        </Disk>
      </DiskConfiguration>
      <ImageInstall>
        <OSImage>
          <InstallTo>
            <DiskID>0</DiskID>
            <PartitionID>3</PartitionID>
          </InstallTo>
          <WillShowUI>OnError</WillShowUI>
        </OSImage>
      </ImageInstall>
      <UserData>
        <AcceptEula>true</AcceptEula>
        <FullName>IT</FullName>
        <Organization>Contoso</Organization>
        <ProductKey>
          <Key>VK7JG-NPHTM-C97JM-9MPGT-3V66T</Key>
          <WillShowUI>OnError</WillShowUI>
        </ProductKey>
      </UserData>
    </component>
  </settings>
  <settings pass="specialize">
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <ComputerName>PC-0001</ComputerName>
      <TimeZone>Romance Standard Time</TimeZone>
    </component>
  </settings>
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-International-Core" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <InputLocale>040c:0000040c</InputLocale>
      <SystemLocale>fr-FR</SystemLocale>
      <UILanguage>fr-FR</UILanguage>
      <UserLocale>fr-FR</UserLocale>
    </component>
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <UserAccounts>
        <LocalAccounts>
          <LocalAccount wcm:action="add">
            <Name>itadmin</Name>
            <DisplayName>IT Admin</DisplayName>
            <Group>Administrators</Group>
            <Password>
              <Value>UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA</Value>
              <PlainText>false</PlainText>
            </Password>
          </LocalAccount>
        </LocalAccounts>
      </UserAccounts>
      <AutoLogon>
        <Username>itadmin</Username>
        <Enabled>true</Enabled>
        <LogonCount>1</LogonCount>
        <Password>
          <Value>UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA</Value>
          <PlainText>false</PlainText>
        </Password>
      </AutoLogon>
      <OOBE>
        <HideEULAPage>true</HideEULAPage>
        <HideOEMRegistrationScreen>true</HideOEMRegistrationScreen>
        <HideOnlineAccountScreens>true</HideOnlineAccountScreens>
        <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>
        <ProtectYourPC>3</ProtectYourPC>
      </OOBE>
      <FirstLogonCommands>
        <SynchronousCommand wcm:action="add">
          <Order>1</Order>
          <CommandLine>reg.exe add "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v AutoLogonCount /t REG_DWORD /d 0 /f</CommandLine>
          <Description>Stop further auto-logons</Description>
        </SynchronousCommand>
        <SynchronousCommand wcm:action="add">
          <Order>2</Order>
          <CommandLine>cmd.exe /c del /f /q "%WINDIR%\Panther\unattend.xml" "%WINDIR%\Panther\unattend-original.xml"</CommandLine>
          <Description>Remove cached answer files</Description>
        </SynchronousCommand>
      </FirstLogonCommands>
    </component>
  </settings>
</unattend>
```

Notes on A:
- DiskID 0 is an assumption. Offer "interactive disk" mode, which omits DiskConfiguration and InstallTo so Setup shows its disk page, or use the [R] pe.cmd disk picker.
- Server variants:
  - Add `InstallFrom/MetaData` with `/IMAGE/INDEX` plus a GVLK.
  - Add `UserAccounts/AdministratorPassword` (suffix `AdministratorPassword`) and OOBE `HideLocalAccountScreen=true`.
  - Optionally add `ServerManager-SvrMgrNc/DoNotOpenServerManagerAtLogon` in specialize.
  - No LabConfig needed.
- Windows 10 22H2: same file without LabConfig.

### (B) Sysprep answer file for a captured reference image (FOG), domain join via UnattendedJoin
Placeholders are patched per host by 12.3. If unpatched, `*` still gives a random name. For a static answer file, put real values in place of the placeholders.

```xml
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="generalize">
    <component name="Microsoft-Windows-PnpSysprep" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <PersistAllDeviceInstalls>false</PersistAllDeviceInstalls>
    </component>
  </settings>
  <settings pass="specialize">
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <ComputerName>*</ComputerName>
      <CopyProfile>true</CopyProfile>
      <RegisteredOrganization>Contoso</RegisteredOrganization>
      <RegisteredOwner>IT</RegisteredOwner>
      <TimeZone>Romance Standard Time</TimeZone>
    </component>
    <component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <Identification>
        <Credentials>
          <Domain>NTLIKE-JOIN-CREDDOMAIN</Domain>
          <Username>NTLIKE-JOIN-USER</Username>
          <Password>NTLIKE-JOIN-PASSWORD</Password>
        </Credentials>
        <JoinDomain>NTLIKE-JOIN-DOMAIN</JoinDomain>
        <MachineObjectOU>NTLIKE-JOIN-OU</MachineObjectOU>
      </Identification>
    </component>
  </settings>
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-International-Core" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <InputLocale>040c:0000040c</InputLocale>
      <SystemLocale>fr-FR</SystemLocale>
      <UILanguage>fr-FR</UILanguage>
      <UserLocale>fr-FR</UserLocale>
    </component>
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <UserAccounts>
        <LocalAccounts>
          <LocalAccount wcm:action="add">
            <Name>itadmin</Name>
            <Group>Administrators</Group>
            <Password>
              <Value>UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA</Value>
              <PlainText>false</PlainText>
            </Password>
          </LocalAccount>
        </LocalAccounts>
      </UserAccounts>
      <OOBE>
        <HideEULAPage>true</HideEULAPage>
        <HideOEMRegistrationScreen>true</HideOEMRegistrationScreen>
        <HideOnlineAccountScreens>true</HideOnlineAccountScreens>
        <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>
        <ProtectYourPC>3</ProtectYourPC>
      </OOBE>
    </component>
  </settings>
</unattend>
```

Notes on B:
- Run: `C:\Windows\System32\Sysprep\sysprep.exe /generalize /oobe /shutdown /unattend:C:\Windows\System32\Sysprep\unattend.xml`.
- SkipRearm: omit it in production; add `Microsoft-Windows-Security-SPP/SkipRearm=1` in generalize only for lab cycles.
- Set `PersistAllDeviceInstalls=true` only for identical hardware.
- For an ODJ blob, replace `Credentials`/`JoinDomain`/`MachineObjectOU` with `<Provisioning><AccountData>BASE64</AccountData></Provisioning>` (medium).
- With the FOG client, delete the UnattendedJoin component.
- Do the cleanup from 8 in `%WINDIR%\Setup\Scripts\SetupComplete.cmd`, which runs as SYSTEM (FirstLogonCommands would run as whatever user logs on first).

### (C) WDS client unattend (windowsPE only)
Legacy: Windows 10 or Server 2022 boot.wim. Since 2026-04-14 hands-free is blocked unless the registry override is set (13.1).

```xml
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="windowsPE">
    <component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <SetupUILanguage>
        <UILanguage>fr-FR</UILanguage>
      </SetupUILanguage>
      <InputLocale>040c:0000040c</InputLocale>
      <SystemLocale>fr-FR</SystemLocale>
      <UILanguage>fr-FR</UILanguage>
      <UserLocale>fr-FR</UserLocale>
    </component>
    <component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <DiskConfiguration>
        <WillShowUI>OnError</WillShowUI>
        <Disk wcm:action="add">
          <DiskID>0</DiskID>
          <WillWipeDisk>true</WillWipeDisk>
          <CreatePartitions>
            <CreatePartition wcm:action="add">
              <Order>1</Order>
              <Type>EFI</Type>
              <Size>300</Size>
            </CreatePartition>
            <CreatePartition wcm:action="add">
              <Order>2</Order>
              <Type>MSR</Type>
              <Size>16</Size>
            </CreatePartition>
            <CreatePartition wcm:action="add">
              <Order>3</Order>
              <Type>Primary</Type>
              <Extend>true</Extend>
            </CreatePartition>
          </CreatePartitions>
          <ModifyPartitions>
            <ModifyPartition wcm:action="add">
              <Order>1</Order>
              <PartitionID>1</PartitionID>
              <Format>FAT32</Format>
              <Label>System</Label>
            </ModifyPartition>
            <ModifyPartition wcm:action="add">
              <Order>2</Order>
              <PartitionID>3</PartitionID>
              <Format>NTFS</Format>
              <Label>Windows</Label>
              <Letter>C</Letter>
            </ModifyPartition>
          </ModifyPartitions>
        </Disk>
      </DiskConfiguration>
      <WindowsDeploymentServices>
        <Login>
          <WillShowUI>OnError</WillShowUI>
          <Credentials>
            <Username>svc-wds</Username>
            <Domain>CONTOSO</Domain>
            <Password>NTLIKE-WDS-PASSWORD</Password>
          </Credentials>
        </Login>
        <ImageSelection>
          <WillShowUI>OnError</WillShowUI>
          <InstallImage>
            <ImageName>NTLIKE-WDS-IMAGE-NAME</ImageName>
            <ImageGroup>NTLIKE-WDS-IMAGE-GROUP</ImageGroup>
            <Filename>install.wim</Filename>
          </InstallImage>
          <InstallTo>
            <DiskID>0</DiskID>
            <PartitionID>3</PartitionID>
          </InstallTo>
        </ImageSelection>
      </WindowsDeploymentServices>
      <UserData>
        <AcceptEula>true</AcceptEula>
      </UserData>
    </component>
  </settings>
</unattend>
```

Notes on C:
- Structure per MSL microsoft-windows-setup-windowsdeploymentservices, -login, -login-willshowui, -imageselection, -imageselection-installimage, -imageselection-willshowui, and the archived "Sample Unattend Files" (https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-server-2008-r2-and-2008/cc732280(v=ws.10)), which shows Filename and ImageGroup. Medium.
- `WillShowUI` is Always / OnError / Never.
- Take ImageName, ImageGroup and Filename from the WDS server's image list, e.g. `Get-WdsInstallImage`; its property names are not verified here.
- `UserData/AcceptEula` in the WDS client file is commonly included but unverified.
- Login credentials are plain text and travel to the client. That is the CVE-2026-0386 exposure.

---

## 15. C# building blocks (from [R] patterns)

```csharp
using System.Text; using System.Xml; using System.Xml.Linq;

static class Unattend
{
    public static readonly XNamespace U   = "urn:schemas-microsoft-com:unattend";
    public static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    public static XDocument NewDocument() => new(new XElement(U + "unattend",
        new XAttribute(XNamespace.Xmlns + "wcm", Wcm)));

    public static XElement Component(string name, string arch = "amd64") => new(U + "component",
        new XAttribute("name", name), new XAttribute("processorArchitecture", arch),
        new XAttribute("publicKeyToken", "31bf3856ad364e35"),
        new XAttribute("language", "neutral"), new XAttribute("versionScope", "nonSxS"));

    public static XElement AddItem(string element, params object[] content) =>
        new(U + element, new XAttribute(Wcm + "action", "add"), content);

    // elementName: "Password" (LocalAccount/AutoLogon) or "AdministratorPassword" ([R] Users.cs:229-238)
    public static XElement Password(string elementName, string clear, bool obscure = true) =>
        new(U + elementName,
            new XElement(U + "Value", obscure ? Convert.ToBase64String(Encoding.Unicode.GetBytes(clear + elementName)) : clear),
            new XElement(U + "PlainText", obscure ? "false" : "true"));

    // ASCII bytes, literal utf-8 declaration, tabs, CRLF ([R] Main.cs:1158-1180)
    public static byte[] Serialize(XDocument doc)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n"));
        using (var w = XmlWriter.Create(ms, new XmlWriterSettings {
            Encoding = Encoding.ASCII, OmitXmlDeclaration = true, Indent = true,
            IndentChars = "\t", NewLineChars = "\r\n", CloseOutput = false }))
            doc.Save(w);
        return ms.ToArray();
    }
}
```

Validators to unit-test against the vectors in section 8:
- ComputerName: `^(?=.{1,15}$)(?!\d+$)[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?$`.
- Product key: `^([A-Z0-9]{5}-){4}[A-Z0-9]{5}$`.
- Username rules: 7.2.
- Workgroup: 6.2.
- Paths: RunSynchronous Path at most 259 characters; [R] stays at or under 255.
- Order: 1-500 and unique per list.

Further tests:
- Emit no empty elements (except a deliberate `<Key/>`).
- Allow at most one component per (pass, name, architecture). This is a design rule; Setup's behavior with duplicates is unverified.
- NTLike can embed the MIT [R] JSON data files listed in 4.1, with attribution.

---

## 16. Uncertain / unverified
- I could not read learn.microsoft.com or schneegans.de; both must be allowed in the session's network settings. Every MSL item here comes from search extracts.
- ProtectYourPC: the difference between values 1 and 2 on current builds.
- LabConfig on 24H2+ new Setup: undocumented by Microsoft; only working code supports it.
- The boot.wim `CmdLine` trick to force the legacy Setup.
- Setup's "ASCII only" behavior ([R] claim) versus Microsoft's "save as UTF-8".
- Whether component names are case-sensitive (`SQMApi` vs `SQMAPI`, `PnpSysprep` vs `PnPSysprep`). Emit the MSL spelling.
- Whether Setup ignores components of a non-matching processorArchitecture.
- Whether element order matters in any component.
- The 24H2 claim that `unattend-original.xml` keeps a plain-text password.
- Precedence of Provisioning/AccountData over Credentials, and the exact `djoin /printblob` semantics.
- That Setup creates WinRE/recovery on its own when no recovery partition is defined (Rufus comment).
- Exact passes for DoNotCleanUpNonPresentDevices, AutoLogon and TimeZone.
- The default of DynamicUpdate/Enable.
- Server WIM NAME suffixes for Core editions (`...CORE`), and DISM's displayed Name versus the WIM `<NAME>`.
- Whether a GVLK selects the edition on consumer media.
- The state of local-account creation and BypassNRO on 25H2 and later builds in 2026.
- The CVE-2026-0386 registry value name (`AllowHandsFreeFunctionality` vs `AllowHandsFreeDeployment`).
- Whether a WDS client unattend needs UserData/AcceptEula.
- Whether FOS `hostearly` survives specialize on sysprepped images.
- SetupComplete.cmd not running on OEM-key machines.
- Sysprep being blocked by BitLocker or by per-user Appx packages: well known, but not re-verified here.
- The exact URLs of the Windows Insider Blog posts for builds 26200.5516 and 26220.6772.

## 17. Notes for the main session
- No memory note was relevant or used.
- I created only scratchpad files and a new clone, /home/user/research-src/dockur-windows (013ea27). dockur's `src/answer.sh` is a useful second reference: domain join, DomainAccounts, validators, index-based edition selection, UseConfigurationSet.
- New facts worth keeping (sources above):
  - FOG 1.8.1.30 passes AD join data and the product key to post-download scripts only when `FOG_HOSTKEY_ALLOWED_SOURCES` is set (hostinfo.php:355-401).
  - `$FOGSECRET_<NAME>` variables reach only scripts served from the FOG server's script store over HTTPS (FOS funcs.sh:3871-3895, 4616-4695).
  - FOS osid values: 9 = Windows 10, 10 = Windows 11, 11 = Windows Server.
  - `hostearly` edits the registry only.
  - WDS hands-free deployment has been off by default since 2026-04-14, and Setup in WDS mode is unsupported for Windows 11.
  - [R]'s ASCII serializer and its Extensions script-embedding trick.
  - Verified GVLK table from [WSD] kms-client-activation-keys.md.
