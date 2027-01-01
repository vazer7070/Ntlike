# NTLike research report: component-removal, tweaks and services catalogs

Scope: Windows 10 22H2, Windows 11 23H2/24H2/25H2, Windows Server 2022/2025. Compiled 2026-12-21.

Evidence comes from three places:
- Read-only local clones.
- Microsoft docs read from their MicrosoftDocs GitHub sources (raw.githubusercontent.com / git).
- WebSearch result summaries. WebFetch could not resolve learn.microsoft.com or techcommunity.microsoft.com, so no Microsoft page was read in full through the web.

Confidence levels: **H** = high, **M** = medium, **L** = low.

---

## Key facts for implementers

1. **Read the image first, then match it against the catalog.** List what the mounted image actually holds, then join that list with the catalog by prefix.
   - Commands: `DISM /Image:<mnt> /Get-ProvisionedAppxPackages`, `DISM /Image:<mnt> /Get-Capabilities /Format:Table`, `DISM /Image:<mnt> /Get-Features /Format:Table`.
   - Never hardcode version, architecture or publisher suffixes.
   - Gate each entry by OS release the way unattend-generator does. Its `AppliesTo` strings are "Windows 10", "Windows 11", "Windows 11 23H2", "Windows 11 24H2", "Windows 11 25H2" and "Windows 11 27902.1000" ([UG] resource/Bloatware.json). H
2. **Matching rules.**
   - Appx: `DisplayName == id` ([UG] modifier/Bloatware.cs:60) or `PackageName.StartsWith(id + "_", OrdinalIgnoreCase)`. Trim ids first: VDOT ships `"Microsoft.Edge.GameAssist "` with a trailing space ([VDOT] 2009/ConfigurationFiles/AppxPackages.json).
   - Capability: `Name.Split('~')[0] == id`, skipping items whose state is NotPresent or Removed ([UG] Bloatware.cs:85-93). Identity versions differ: IE is `Browser.InternetExplorer~~~~0.0.11.0`, not 0.0.1.0 ([MS-SCFOD]:254). Language FoDs carry a locale field (`Language.Handwriting~~~fr-FR~0.0.1.0` pattern, M), so remove every locale that matches the prefix.
   - Feature: exact `FeatureName`. H
3. **Offline removal command lines** (against a mounted install.wim index). H for the syntax, which has been stable for years; the Microsoft pages were not re-read this session.
   - `DISM /Image:<mnt> /Remove-ProvisionedAppxPackage /PackageName:<full PackageName>`
   - `DISM /Image:<mnt> /Remove-Capability /CapabilityName:<full identity>`
   - `DISM /Image:<mnt> /Disable-Feature /FeatureName:<name> /Remove` (deletes the payload; re-enabling then needs `/Source`)
   - `DISM /Image:<mnt> /Enable-Feature /FeatureName:NetFx3 /All /LimitAccess /Source:<iso>\sources\sxs`
   - Online equivalents used by unattend-generator: `Remove-AppxProvisionedPackage -AllUsers -Online` ([UG] Bloatware.cs:72), `Remove-WindowsCapability -Online` (:105), `Disable-WindowsOptionalFeature -Online -Remove -NoRestart` (:138).
4. **Sysprep failure risk.** Sysprep fails with `0x80073cf2` if a provisioned app was deprovisioned while still installed for a user, or was updated per-user. SetupErr.log then shows "installed for a user, but not provisioned for all users" ([MS-SYSPREP]:68-77, :86).
   - Removing apps offline from the WIM avoids this.
   - In audit mode, remove both copies: `Remove-AppxPackage -AllUsers` and `Remove-AppxProvisionedPackage -Online` ([MS-SYSPREP]:100-120). H
5. **Never remove these.**
   - Framework packages (`IsFramework`) and `NonRemovable` system apps. Filter them the way DISMTools does ([DT] Helpers/extps1/extappx.ps1:14-15).
   - `Microsoft.WindowsStore`, `Microsoft.DesktopAppInstaller` (winget) and `Microsoft.Winget.Platform.Source`, if NTLike's software step uses winget.
   - Edge WebView2: Winhance warns that Widgets and WebView2 apps stop working without it ([WH] WindowsAppDefinitions.cs:561-574 = entry "windows-app-edge-webview").
   - H for the rule, M for the impact.
6. **Offline SYSTEM hive has no `CurrentControlSet`.** Read `SYSTEM\Select\Current` (DWORD N) and write to `ControlSet00N` ([T11] src/Tiny11Builder.Core/OfflineRegistry.cs:31-33). unattend-generator hardcodes `ControlSet001` from WinPE ([UG] Disk.cs:746, :757). That works on a pristine install.wim but is not guaranteed on a captured or serviced image. H
7. **Keys owned by TrustedInstaller.** Enable `SeBackupPrivilege` and `SeRestorePrivilege`, open keys with `RegCreateKeyEx(..., REG_OPTION_BACKUP_RESTORE /*0x4*/, ...)`, write, then read back to verify. tiny11builder does exactly this and also keeps a hive journal for recovery ([T11] OfflineRegistry.cs:71-98, :125-210). H
8. **`HKCU\Software\Classes` is not in NTUSER.DAT.** It lives in `UsrClass.dat`, which is created at first logon. Per-user CLSID tweaks such as the classic context menu or hiding OneDrive in the navigation pane need a first-logon step:
   - unattend-generator: a UserOnce script ([UG] Optimizations.cs:485).
   - Win11Debloat Sysprep variant: `RunOnce` values in `hkey_users\default` that run `reg add HKCU\...`.

   Machine-level `HKCR` writes map offline to `SOFTWARE\Classes`. H
9. **UCPD (User Choice Protection Driver, 24H2+).** It blocks writes to `TaskbarDa` and the UserChoice keys when the writer is a deny-listed process (reg.exe, powershell.exe, cmd.exe, regedit.exe, explorer.exe).
   - The match is a substring match, and NTLite users report the block even for offline-loaded hives on a Windows 11 build host.
   - Prefer `HKLM\SOFTWARE\Policies\Microsoft\Dsh AllowNewsAndInterests=0`, or remove `MicrosoftWindows.Client.WebExperience`.
   - Write offline hives through the native registry API from NTLike's own process, not reg.exe. Whether UCPD also blocks a non-listed process is unverified. M
10. **Edition limits.**
    - `AllowTelemetry=0` is honored only on Enterprise, Education and Server; Pro and Home treat it as 1.
    - Consumer-experience and Store policies apply to Enterprise and Education only ([MS-STORE]:32; CIS).
    - The `Experience/ConfigureChatIcon` CSP requires Enterprise or Education ([MS-CHAT]:110).
    - Support for `HideRecommendedSection` is disputed.
    - Give every tweak an `editions` field. On Pro and Home, fall back to default-user preference values plus deprovisioning.
    - M
11. **Services.**
    - Start values at `HKLM\SYSTEM\ControlSet00N\Services\<name>\Start` (REG_DWORD): 0 Boot, 1 System, 2 Automatic (add `DelayedAutostart`=1 for delayed), 3 Manual, 4 Disabled.
    - Per-user services: disable the template service ([MS-VDI]:466-482).
    - Microsoft's current optimizer (WDOT, 2026-05) ships all 23 service changes as opt-in (`"OptimizationState": "Skip"`) but applies its policy values (`"Apply"`). NTLike defaults should do the same.
    - H
12. **Disabling Defender offline** means `Start=4` for `Sense`, `WdBoot`, `WdFilter`, `WdNisDrv`, `WdNisSvc` and `WinDefend` ([UG] Disk.cs:752-760; [T11] OfflineRegistry.cs:42-53).
    - It works technically, but `DisableAntiSpyware` is ignored on current platforms and tamper protection governs Defender settings.
    - Mark it dangerous and make it explicit opt-in only. M
13. **Deprecations to encode.** Always treat "component not present" as success.
    - PowerShell 2.0 is gone: Windows 11 24H2 (August 2025) and Server 2025 (September 2025) ([MS-SRVDEP]:137; KB5065506).
    - WMIC is a FoD on Server 2025 and is removed in Server 2028 ([MS-SRVDEP]:53, :121; KB5067470).
    - VBScript is a preinstalled FoD on 24H2 and Server 2025 and is removed in Server 2028 ([MS-SRVDEP]:54, :120).
    - WordPad is removed by default in 24H2 ([WH] CapabilityDefinitions.cs:64) and removed from Server 2025 ([MS-SRVDEP]:139).
    - The IE app is removed from Server 2025 ([MS-SRVDEP]:135).
    - SMBv1 has not been installed by default since 1709 ([MS-SMB1-a]:19) and is absent from Server 2028 ([MS-SRVDEP]:119).
    - H
14. **`BypassNRO=1` is unreliable.** The OOBE bypass value `BypassNRO=1` ([UG] Bypass.cs:27) was targeted by late-2025 Insider changes and is reported unreliable on 25H2. For domain, FOG or WDS deployments, use unattend.xml (domain join or local accounts) rather than OOBE bypasses. M

---

## Source legend

**Local clones** (all read-only):

| Tag | Location | Revision |
|---|---|---|
| [UG] | /home/user/cschneegans/unattend-generator | cd033fc, 2026-12-13, MIT |
| [W11D] | /home/user/research-src/win11debloat | 4e19892, 2026-12-20 |
| [WH] | /home/user/research-src/winhance | 5c2b700, 2026-12-20 |
| [T11] | /home/user/research-src/tiny11builder | 38f7ab6, 2026-10-30 |
| [WU] | /home/user/research-src/winutil | 6d226a5, 2026-12-18 |
| [VDOT] | /home/user/research-src/virtual-desktop-optimization-tool | c93dfb2, 2025-11-19 |
| [WDOT] | /home/user/research-src/windows-desktop-optimization-tool | ff2574c, 2026-05-20 |
| [DT] | /home/user/research-src/dismtools | f39986a, 2026-12-02 |

Notes on the local sources:
- [W11D]:
  - `Config/Apps.json` gives the line numbers.
  - English and French names come from `Config/Languages/{en-US,fr-FR}/Apps.json`.
  - `Regfiles/*.reg` are UTF-16LE; line numbers were taken after converting them to UTF-8.
- [WH] files:
  - `src/Winhance.Core/Features/SoftwareApps/Catalogs/{WindowsAppDefinitions,CapabilityDefinitions,OptionalFeatureDefinitions}.cs`, read with `git show HEAD:<path>` (blobless clone).
  - `extras/docs-export/catalog.json`, cited as catalog.json:line of the setting `"id"`.
- [WU]:
  - `config/tweaks.json` at HEAD.
  - The services list comes from commit 786c7c6 (2026-04-07); line numbers refer to that commit's `config/tweaks.json`.
- [VDOT] is superseded by [WDOT].
- [DT] is CodingWonders DISMTools.

**Microsoft docs read from their GitHub sources** (line = line in the .md file):

| Tag | Source file | ms.date | Published page |
|---|---|---|---|
| [MS-SVC] | windowsserverdocs: WindowsServerDocs/security/windows-services/security-guidelines-for-disabling-system-services-in-windows-server.md | 08/22/2024 | https://learn.microsoft.com/windows-server/security/windows-services/security-guidelines-for-disabling-system-services-in-windows-server |
| [MS-VDI] | windowsserverdocs: WindowsServerDocs/remote/remote-desktop-services/remote-desktop-services-vdi-optimize-configuration.md | 8/15/2025 | https://learn.microsoft.com/windows-server/remote/remote-desktop-services/remote-desktop-services-vdi-optimize-configuration |
| [MS-SRVDEP] | windowsserverdocs: WindowsServerDocs/get-started/removed-deprecated-features-windows-server.md | 11/16/2026 | https://learn.microsoft.com/windows-server/get-started/removed-deprecated-features-windows-server |
| [MS-SCFOD] | windowsserverdocs: WindowsServerDocs/get-started/server-core-app-compatibility-feature-on-demand.md | 07/01/2025 | |
| [MS-SMB1-a] | windowsserverdocs: WindowsServerDocs/storage/file-server/Troubleshoot/smbv1-not-installed-by-default-in-windows.md | 11/18/2026 | |
| [MS-SMB1-b] | windowsserverdocs: WindowsServerDocs/storage/file-server/Troubleshoot/detect-enable-and-disable-smbv1-v2-v3.md | 11/18/2026 | |
| [MS-FODSRV] | windowsserverdocs: WindowsServerDocs/administration/server-manager/configure-features-on-demand-in-windows-server.md | 2017 | |
| [MS-CHAT] | SupportArticles-docs: support/windows-client/application-management/managing-teams-chat-icon-windows-11.md | 02/12/2026 | https://learn.microsoft.com/troubleshoot/windows-client/application-management/managing-teams-chat-icon-windows-11 |
| [MS-SYSPREP] | SupportArticles-docs: support/windows-client/setup-upgrade-and-drivers/sysprep-fails-remove-or-update-store-apps.md | 02/12/2026 | |
| [MS-STORE] | SupportArticles-docs: support/windows-client/group-policy/cannot-disable-microsoft-store.md | 02/12/2026 | |

**Web sources (WebSearch summaries only):**

| Tag | URL(s) |
|---|---|
| [FOD] | https://learn.microsoft.com/windows-hardware/manufacture/desktop/features-on-demand-non-language-fod |
| [UCPD] | https://oofhours.com/2025/05/02/what-is-windows-11s-new-ucpd-feature/ ; https://ntlite.com/community/threads/error-5-access-is-denied-when-disabling-set-news-and-interests-taskbar-widget.4852/latest ; https://learn.microsoft.com/en-us/answers/questions/5638954/protected-registry-keys |
| [RECALL] | https://learn.microsoft.com/windows/client-management/mdm/policy-csp-windowsai ; https://learn.microsoft.com/windows/client-management/manage-recall |
| [COPILOT-RM] | https://petri.com/windows-11-admins-remove-copilot-policy/ ; https://www.windowslatest.com/2026/05/24/windows-11-now-lets-you-remove-microsoft-copilot-app-with-group-policy ; https://www.theregister.com/2026/01/12/microsoft_copilot_removal/ |
| [PS2] | https://support.microsoft.com/help/5065506 |
| [WMIC] | https://support.microsoft.com/help/5067470 |
| [VBS] | https://techcommunity.microsoft.com/blog/Windows-ITPro-blog/vbscript-deprecation-timelines-and-next-steps/4148301 |
| [TELEM] | https://learn.microsoft.com/windows/client-management/mdm/policy-csp-system ; https://www.tenable.com/audits/items/CIS_MS_InTune_for_Windows_11_Level_1_Next_Generation_Security_v2.0.0.audit:bf997f944eb311ce2f5c1fa7821a4807 ; https://www.flamingo.run/blog/windows-telemetry |
| [CONSUMER] | https://tenable.com/audits/items/CIS_MS_Windows_10_Enterprise_Level_1_v1.9.1.audit:63080be48b8dfc8cb3934aa191ad1025 ; https://learn.microsoft.com/troubleshoot/windows-client/group-policy/cannot-disable-microsoft-store |
| [DEF] | https://learn.microsoft.com/defender-endpoint/troubleshoot-problems-with-tamper-protection ; https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/security-malware-windows-defender-disableantispyware |
| [EDGEUPD] | https://learn.microsoft.com/deployedge/microsoft-edge-update-policies ; https://learn.microsoft.com/en-us/answers/questions/161345/preventing-new-chromium-edge-from-making-desktop-s |
| [TRV] | https://www.elevenforum.com/t/specify-target-feature-update-version-in-windows-11.3811/page-2 ; https://learn.microsoft.com/windows/client-management/mdm/policy-csp-update |
| [NRO] | https://www.ghacks.net/2025/10/07/microsoft-is-killing-another-workaround-to-set-up-windows-11-without-a-microsoft-account/ ; https://www.thurrott.com/windows/windows-11/328183/tip-install-windows-11-with-a-local-account ; https://techcommunity.microsoft.com/discussions/windows11/why-oobebypassnro-not-working-for-windows-11-25h2/4465864 |
| [RSV] | https://learn.microsoft.com/windows-hardware/manufacture/desktop/dism-storage-reserve ; https://allthings.how/turn-reserved-storage-on-or-off-in-windows-11-to-reclaim-7gb/ |
| [HRS] | https://learn.microsoft.com/windows/client-management/mdm/policy-csp-start ; https://winaero.com/windows-11-now-has-the-option-to-remove-recommended-from-start-but-you-cant-use-it |

---

## Implementation notes for the offline engine

**Hive mapping.** Keys in Table 4 are written as logical paths; the hive column says which file to load.

| Hive code | Logical root | Offline file (relative to mount dir) | Notes | Source / Conf |
|---|---|---|---|---|
| SW | `HKLM\SOFTWARE` | `Windows\System32\config\SOFTWARE` | Strip the `HKLM\SOFTWARE\` prefix. `HKCR\...` machine writes go to `SOFTWARE\Classes\...` | [T11] tiny11maker.ps1:282-286 (zSOFTWARE) H |
| SYS | `HKLM\SYSTEM` | `Windows\System32\config\SYSTEM` | `CurrentControlSet` becomes `ControlSet00{Select\Current}`. `{CS}` in the tables stands for this. | [T11] OfflineRegistry.cs:31-33 H |
| DU | Default user (template for new profiles; becomes HKCU) | `Users\Default\NTUSER.DAT` | `HKCU\Software\Policies\...` written here works as a tattooed preference | [UG] DefaultUser.cs:65-67 (loads it as `HKU\DefaultUser`); [MS-VDI] ~L240-270 (`Load HKLM\Temp C:\Users\Default\NTUSER.DAT`) H |
| DEF | `HKU\.DEFAULT` (LocalSystem profile) | `Windows\System32\config\DEFAULT` | Not the new-user template. Do not put user tweaks here. | [T11] tiny11maker.ps1:282-286 (zDEFAULT) M |
| NS | `HKU\S-1-5-20` (NetworkService) | `Windows\ServiceProfiles\NetworkService\NTUSER.DAT` | Used only by the W11D Delivery Optimization tweak | path from general knowledge, M |
| FL | `HKCU\Software\Classes` | `UsrClass.dat`, created at first logon | Apply through a DU `RunOnce` / UserOnce command | [UG] Optimizations.cs:485 H |
| CMP | `HKLM\COMPONENTS` | `Windows\System32\config\COMPONENTS` | Servicing store. Do not edit by hand. | [T11] tiny11maker.ps1:282-286 M |

Load and unload with `RegLoadKey(HKEY_LOCAL_MACHINE, "NTLIKE_SW", path)` / `RegUnLoadKey`, which need SeBackup and SeRestore privileges. The reg.exe equivalent is `reg load HKLM\NTLIKE_SW "<mnt>\Windows\System32\config\SOFTWARE"` / `reg unload HKLM\NTLIKE_SW`. Close every handle before unloading. H

**Suggested catalog record shapes** (a design suggestion, not sourced facts):

```json
{ "id": "Microsoft.BingWeather", "kind": "appx", "match": "displayNameOrPackagePrefix",
  "names": { "en": "Weather", "fr": "Météo" }, "appliesTo": ["Windows 10", "Windows 11"],
  "safety": "safe", "reason": "consumer app", "sources": ["UG resource/Bloatware.json:307"] }
{ "id": "R50", "hive": "SW", "key": "Policies\\Microsoft\\Dsh", "value": "AllowNewsAndInterests",
  "type": "REG_DWORD", "data": 0, "editions": ["*"], "minBuild": 22000, "firstLogon": false }
```

---

## Table 1: Provisioned Appx packages

How to read this table:
- `id` = Appx DisplayName / PackageFamilyName prefix.
- "Present" uses UG `AppliesTo` unless another source is noted.
- French names come from [W11D] translations, not Windows resource strings (M).
- Safety: safe / caution / dangerous / not removable.

| # | id (prefix) | EN / FR name | Present | Safety | Reason / notes | Sources | Conf |
|---|---|---|---|---|---|---|---|
| A01 | `Microsoft.BingWeather` | Weather / Météo | W10, W11 | safe | Consumer app | [UG]Bloatware.json:307; [W11D]Apps.json:65 | H |
| A02 | `Microsoft.GetHelp` | Get Help / Obtenir de l'aide | W10, W11 | caution | W11D: unsafe, "Required for some Windows 11 Troubleshooters" | [UG]:511; [W11D]:515 | H |
| A03 | `Microsoft.Getstarted` | Tips / Astuces | W10, W11 | safe | WH: cannot be reinstalled | [UG]:551; [W11D]:89; [WH]WindowsAppDefinitions.cs:398-403 | H |
| A04 | `Microsoft.MicrosoftOfficeHub` | Microsoft 365 (Office) / "Microsoft 365 Copilot" | W10, W11 | safe | Launcher only | [UG]:537; [W11D]:113 | H |
| A05 | `Microsoft.MicrosoftSolitaireCollection` | Solitaire Collection / "Solitaire & Casual Games" | W10, W11 | safe | Contains ads | [UG]:346; [W11D]:125 | H |
| A06 | `Microsoft.MicrosoftStickyNotes` | Sticky Notes / Pense-bêtes | W10, W11 | safe | | [UG]:359; [W11D]:131 | H |
| A07 | `Microsoft.People` | People / Contacts | W10, W11 | safe | Deprecated; WH: cannot be reinstalled | [UG]:320; [W11D]:551; [WH]:259-265 | H |
| A08 | `Microsoft.WindowsAlarms` | Clock / Horloge | W10, W11 | safe | | [UG]:458; [W11D]:197 | H |
| A09 | `Microsoft.WindowsCalculator` | Calculator / Calculatrice | W10, W11 | caution | Users expect it; W11D "optional"; Store 9WZDNCRFHVN5 | [UG]:471; [W11D]:599; [WH]:114-119 | H |
| A10 | `Microsoft.WindowsCamera` | Camera / Caméra | W10, W11 | caution | Webcam app; W11D optional | [UG]:484; [W11D]:605 | H |
| A11 | `Microsoft.WindowsFeedbackHub` | Feedback Hub / Hub de commentaires | W10, W11 | safe | | [UG]:524; [W11D]:203 | H |
| A12 | `Microsoft.WindowsMaps` | Maps / Cartes | W10, W11 | safe | WH: pulled from the Store in July 2025, cannot be reinstalled. Pair with the MapsBroker service. | [UG]:384; [W11D]:209; [WH]:182-188 | H |
| A13 | `Microsoft.WindowsSoundRecorder` | Sound Recorder (W10: Voice Recorder) / Enregistreur vocal | W10, W11 | safe | French name unverified for W11 | [UG]:397; [W11D]:215 | H (id), M (FR) |
| A14 | `Microsoft.Windows.Photos` | Photos / Photos | W10, W11 | caution | Default image viewer. WH also removes `Microsoft.OneDrive.Photos`. | [UG]:282; [W11D]:593; [WH]:239-245 | H |
| A15 | `Microsoft.ScreenSketch` | Snipping Tool (W10: Snip & Sketch) / Outil Capture d'écran | W10, W11 | caution | Handles Win+Shift+S / Print Screen | [UG]:176; [W11D]:569 | H |
| A16 | `Microsoft.YourPhone` | Phone Link / Mobile connecté | W10, W11 | safe | See also R70 | [UG]:498; [W11D]:665 | H |
| A17 | `Microsoft.ZuneMusic` | Media Player (W10: Groove) / Lecteur multimédia | W10, W11 | caution | Default media player on W11 | [UG]:42; [W11D]:671 | H |
| A18 | `Microsoft.ZuneVideo` | Movies & TV / Films et TV | W10, W11 | safe | | [UG]:204; [W11D]:227 | H |
| A19 | `Microsoft.549981C3F5F10` | Cortana / Cortana | W10, W11 | safe | Deprecated; cannot be reinstalled | [UG]:564; [W11D]:17; [WH]:95-101 | H |
| A20 | `microsoft.windowscommunicationsapps` | Mail and Calendar / Courrier et Calendrier | W10, W11 | safe | Replaced by Outlook. Pair with `OneCoreUAP.OneSync` (C20). | [UG]:685; [W11D]:611 | H |
| A21 | `Microsoft.Xbox.TCUI` | Xbox Live in-game UI (TCUI) | W10, W11 | caution | W11D: unsafe (in-game Xbox dialogs) | [UG]:217; [W11D]:635; [WH]:327-332 | H |
| A22 | `Microsoft.XboxGameOverlay` | Xbox Game Bar plugin / Xbox Game Overlay | W10, W11 | caution | WH: cannot be reinstalled separately | [UG]:232; [W11D]:641; [WH]:317-323 | H |
| A23 | `Microsoft.XboxGamingOverlay` | Game Bar / Game Bar | W10, W11 | caution | Screen capture. WH shows a machine warning for AMD X3D CPUs (`X3DGameBarWarning`). | [UG]:240; [W11D]:647; [WH]:336-346 | H (id), M (X3D) |
| A24 | `Microsoft.XboxIdentityProvider` | Xbox Identity Provider | W10, W11 | caution | W11D: unsafe (Xbox sign-in for PC games) | [UG]:248; [W11D]:653 | H |
| A25 | `Microsoft.XboxSpeechToTextOverlay` | Game Speech Window / Xbox Speech To Text | W10, W11 | caution | W11D: unsafe | [UG]:256; [W11D]:659 | H |
| A26 | `Microsoft.GamingApp` | Xbox / XBOX | W11 | safe | W11D optional | [UG]:264; [W11D]:509 | H |
| A27 | `Microsoft.XboxApp` | Xbox Console Companion | W10 | safe | | [UG]:225; [W11D]:221 | H |
| A28 | `Microsoft.MSPaint` | Paint 3D | W10 | safe | Deprecated; cannot be reinstalled | [UG]:152; [W11D]:527; [WH]:221-226 | H |
| A29 | `Microsoft.Microsoft3DViewer` | 3D Viewer / Visionneuse 3D | W10 | safe | | [UG]:372; [W11D]:101 | H |
| A30 | `Microsoft.SkypeApp` | Skype | W10 | safe | Retired May 2025 (WH) | [UG]:164; [W11D]:179; [WH]:153-159 | H |
| A31 | `Microsoft.Office.OneNote` | OneNote for Windows 10 | W10 | safe | | [UG]:446; [W11D]:149 | H |
| A32 | `Microsoft.MixedReality.Portal` | Mixed Reality Portal / Portail de réalité mixte | W10 | safe | WMR deprecated (WH) | [UG]:765; [W11D]:137; [WH]:29-34 | H |
| A33 | `Microsoft.Wallet` | Wallet | W10 | safe | | [UG]:803; [VDOT]AppxPackages.json | H |
| A34 | `Microsoft.OneConnect` | Mobile Plans / Forfaits mobiles | not specified | safe | | [W11D]:161 | M |
| A35 | `Microsoft.Messaging` | Operator messages / Messages opérateur | not specified | safe | | [W11D]:95 | M |
| A36 | `Microsoft.WindowsNotepad` | Notepad / Bloc-notes | W11 | caution | Keep the `Microsoft.Windows.Notepad.System` FoD or users lose any text editor. UG repoints `.txt` ShellNew to the classic notepad.exe (R105). | [UG]:102, Bloatware.cs:188-194; [W11D]:617 | H |
| A37 | `Microsoft.Paint` | Paint / Paint | W11 | caution | On W11, Paint is Appx-only (UG offers the classic FoD for W10 only) | [UG]:140; [W11D]:545 | H |
| A38 | `Microsoft.BingNews` | News / Actualités | W11 | safe | | [UG]:295; [W11D]:41 | H |
| A39 | `Microsoft.Todos` | Microsoft To Do | W11 | safe | | [UG]:333; [W11D]:185 | H |
| A40 | `Clipchamp.Clipchamp` | Microsoft Clipchamp | W11 | safe | | [UG]:410; [W11D]:5 | H |
| A41 | `Microsoft.PowerAutomateDesktop` | Power Automate | W11 | safe | | [UG]:422; [W11D]:173 | H |
| A42 | `Microsoft.WindowsTerminal` | Terminal | W11 | caution | W11D marks it unsafe | [UG]:434; [W11D]:629 | H (id), M (impact) |
| A43 | `MicrosoftCorporationII.QuickAssist` | Quick Assist / Assistance rapide | W11 | safe | Keep if the helpdesk uses it | [UG]:660; [W11D]:239 | H |
| A44 | `MicrosoftCorporationII.MicrosoftFamily` | Family | W11 | safe | | [UG]:672; [W11D]:233 | H |
| A45 | `MicrosoftTeams` | Teams (personal / Chat) / Teams (ancienne version) | W11 23H2 | safe | Also apply R32 | [UG]:634, Bloatware.cs:183; [W11D]:245 | H |
| A46 | `MSTeams` | Teams (new) / Teams (nouvelle version) | W11 24H2+ | safe | | [UG]:641; [W11D]:251 | H |
| A47 | `Microsoft.OutlookForWindows` | Outlook (new) | W11 24H2+ | safe | On 23H2 it is installed later through `UScheduler_Oobe\OutlookUpdate` (R36) | [UG]:705, Bloatware.cs:199; [W11D]:539 | H |
| A48 | `Microsoft.Windows.DevHome` | Dev Home (WH 2026 label: "Windows Advanced Settings") | W11 24H2+ | safe | 23H2: `UScheduler_Oobe\DevHomeUpdate` (R36) | [UG]:723, Bloatware.cs:204; [W11D]:191; [WH]:124-130 | H |
| A49 | `Microsoft.Copilot` | Microsoft Copilot | W11 25H2 (UG) | safe | A Store/WinGet copy (`XP9CXNGPPJ97XX`) may be installed per-user after OOBE ([W11D]:71). UG also removes the per-user package `Microsoft.Windows.Ai.Copilot.Provider` (Bloatware.cs:209). | [UG]:735; [WH]:436-442 | H |
| A50 | `Microsoft.BingSearch` | Microsoft Bing (Bing Search) | W11 24H2+ | safe | W11D optional | [UG]:753; [W11D]:497 | H |
| A51 | `Microsoft.Edge.GameAssist` | Edge Game Assist | UG: "Windows 11 27902.1000" | safe | VDOT entry has a trailing space | [UG]:905; [WH]:464-469 | H |
| A52 | `MicrosoftWindows.Client.WebExperience` | Windows Widgets / Widgets Windows | W11 | caution | Preferred over TaskbarDa because of UCPD. WH stops Widgets, WidgetBoard and WidgetService, then restarts Explorer. | [W11D]:683; [WH]:604-614 (entry "windows-app-widgets") | H |
| A53 | `Microsoft.WidgetsPlatformRuntime` | Widgets Platform Runtime | W11 | caution | WU removes it together with A52 | [W11D]:689 | M |
| A54 | `Microsoft.StartExperiencesApp` | Start Experiences App / Application Start Experiences | W11 | caution | W11D: "powers Widgets My Feed" | [W11D]:575; [T11]tiny11maker.ps1 | M |
| A55 | `MicrosoftWindows.CrossDevice` | Mobile devices / Appareils mobiles | W11 | caution | T11 spells it `Microsoft.Windows.CrossDevice` (CleanupCatalog.cs) | [W11D]:677 | M |
| A56 | `Microsoft.Windows.AIHub` | Copilot+ AI Hub | W11 (Copilot+) | safe | | [W11D]:77 | M |
| A57 | `Microsoft.MicrosoftJournal` | Journal | W11 | safe | | [W11D]:107 | M |
| A58 | `Microsoft.PCManager` / `Microsoft.MicrosoftPCManager` | PC Manager | W11 (some images) | safe | | [W11D]:83 | M |
| A59 | `Microsoft.M365Companions` | Microsoft 365 Companions | W11 | safe | W11D optional | [W11D]:521 | M |
| A60 | `MicrosoftCorporationII.Windows365` | Windows App | W11 | caution | Needed by Windows 365 / AVD users | [W11D]:557 | M |
| A61 | `Microsoft.RemoteDesktop` | Remote Desktop (Store) / Bureau à distance | W11 | caution | | [W11D]:563 | M |
| A62 | `Microsoft.OneDriveSync` | OneDrive (Appx part) | some images | caution | OneDrive is mostly Win32: `OneDriveSetup.exe` plus a Default-user `Run` value (R63) | [VDOT]; [WH]:587-603 (entry "windows-app-onedrive"); [UG]Bloatware.cs:169-179 | M |
| A63 | `Microsoft.WindowsStore` | Microsoft Store | W10, W11 | dangerous | W11D: unsafe. No supported offline re-add. Breaks Store updates of inbox apps and the msstore winget source. | [UG]:918; [W11D]:623; [WH]:351-356 | H (flag), M (impact) |
| A64 | `Microsoft.StorePurchaseApp` | Store purchase helper | W10, W11 | dangerous | Remove only together with the Store | [UG]:926; [VDOT] | H |
| A65 | `Microsoft.DesktopAppInstaller` | App Installer (winget) | W10, W11 | dangerous | WH sets `HasInstabilityWarning`; winget-based software install depends on it | [WH]:576-586 (entry "windows-app-app-installer"); [VDOT] | H |
| A66 | `Microsoft.Winget.Platform.Source` | winget source | W11 | dangerous | Same reason as A65 | [VDOT]AppxPackages.json | M |
| A67 | `Microsoft.MicrosoftEdge.Stable` | Microsoft Edge | W10, W11 | dangerous | Edge is Win32. WH uses a dedicated script with `HasInstabilityWarning`. Never remove WebView2. | [WH]:546-574; [W11D]:503 (unsafe) | M |
| A68 | AI packages (list below) | Windows AI components | W11 24H2+ / Copilot+ | caution | WH: `CanBeReinstalled=false`. Often not ordinary provisioned packages; confirm with `Get-AppxProvisionedPackage` first. | [WH]:446-541 | L |
| A69 | Frameworks: `Microsoft.VCLibs.*`, `Microsoft.UI.Xaml.*`, `Microsoft.NET.Native.Framework.*`, `Microsoft.NET.Native.Runtime.*`, `Microsoft.WindowsAppRuntime.*` | runtime frameworks | all | not removable | Dependencies of other apps (`IsFramework=True`) | [DT]extappx.ps1:14-15 (filter); names from general knowledge | M |
| A70 | System apps: `Microsoft.Windows.ShellExperienceHost`, `Microsoft.Windows.StartMenuExperienceHost`, `Microsoft.Windows.CloudExperienceHost`, `Microsoft.AAD.BrokerPlugin`, `MicrosoftWindows.Client.CBS`, `Microsoft.SecHealthUI` | shell, Start, OOBE, Entra sign-in, Windows Security | all | not removable | `NonRemovable=True` / SystemApps; usually not in the provisioned list; breaks shell, OOBE or Security UI | [DT]extappx.ps1:14 (filter only); names from general knowledge | L-M |

Package names covered by A68:
- `MicrosoftWindows.Client.AIX`, `MicrosoftWindows.Client.CoPilot`, `Microsoft.Office.ActionsServer`, `aimgr`, `Microsoft.WritingAssistant`.
- `WindowsWorkload.*`: `OnnxRuntimeGenAI`, `SemanticTextSimilarity`, `ImageSearch`, `ContentExtraction`, `ScreenRegionDetection`, `TextRecognition`, `ImageContentModeration`, `ScreenSemanticsOCR`, `ImageSuperResolution`, `ObjectErase`, `ImageDescriptor`, `PortraitBlur`, `TextToSpeech`, `SpeechToText`, `ImageSegmentation`, `CreativeFilter`, `StudioEffects`, `SubtitleTranslation`, `Summarization`, `RewriteTextSuggestion`.
- Copilot+ PCs: `MicrosoftWindows.Voiess`, `MicrosoftWindows.Speion`, `MicrosoftWindows.Livtop`, `MicrosoftWindows.InpApp`, `MicrosoftWindows.Filons`.

Notes:
- [VDOT] and [WDOT] list 57 Appx entries but mark them all `"VDIState": "Unchanged"` (opt-in). That confirms the ids exist, but carries no recommendation.
- The VDOT list also contains `Microsoft.USNationalParks` and `Microsoft.WinDbg.Fast`, which are probably not inbox apps (L).

---

## Table 2: Capabilities (Features on Demand)

`id` = identity prefix before the first `~`. Remove with the full identity returned by `/Get-Capabilities`.

| # | id (prefix) | What | Present | Safety | Notes | Sources | Conf |
|---|---|---|---|---|---|---|---|
| C01 | `Browser.InternetExplorer` | Internet Explorer 11 | W10, W11 (UG); Server 2022; app removed from Server 2025 | safe | Full identity `Browser.InternetExplorer~~~~0.0.11.0`. UG adds a custom cleanup step. | [UG]Bloatware.json:7; [MS-SCFOD]:254; [MS-SRVDEP]:135 | H |
| C02 | `Media.WindowsMediaPlayer` | Windows Media Player (legacy) | W10, W11 | safe | Caution for apps that embed WMP | [UG]:28; [WH]CapabilityDefinitions.cs:52-59 | H |
| C03 | `Microsoft.Windows.WordPad` | WordPad | W10, W11 up to 23H2 | safe | Removed by default in 24H2 (WH); removed from Server 2025; cannot be reinstalled | [UG]:68; [WH]:60-68; [MS-SRVDEP]:139 | H |
| C04 | `Microsoft.Windows.Notepad` | classic Notepad | W10 | caution | Only plain-text editor on W10 | [UG]:82; [WH]:69-77 | H |
| C05 | `Microsoft.Windows.Notepad.System` | classic Notepad (fallback) | W11 | caution | FoD page lists `Microsoft.Windows.Notepad.System~~~~0.0.1.0` | [UG]:89; [FOD] | M |
| C06 | `Microsoft.Windows.MSPaint` | classic Paint | W10 | caution | | [UG]:133; [WH]:78-86 | H |
| C07 | `Microsoft.Windows.SnippingTool` | legacy Snipping Tool | W11 | safe | The new Snipping Tool is A15 | [UG]:191 | H |
| C08 | `App.StepsRecorder` | Steps Recorder | W10, W11 | safe | | [UG]:120; [WH]:44-51; [T11]CleanupCatalog.cs:49-51 | H |
| C09 | `App.Support.QuickAssist` | legacy Quick Assist | W10 | safe | Replaced by A43 | [UG]:653; [WH]:35-43 | H |
| C10 | `MathRecognizer` | Math Input Panel | W10, W11 | safe | | [UG]:577; [T11]:49-51 | H |
| C11 | `Microsoft.Windows.PowerShell.ISE` | PowerShell ISE | W10, W11 | safe | Admins may want to keep it | [UG]:590; [WH]:27-34 | H |
| C12 | `OpenSSH.Client` | OpenSSH client | W10, W11 | caution | Used by git, ssh and scp tooling | [UG]:603; [WH]:87-94 | H |
| C13 | `OpenSSH.Server` | OpenSSH server | optional add | n/a | WH offers install and remove | [WH]:95-102 | M |
| C14 | `Hello.Face.18967`, `Hello.Face.Migration.18967` | Windows Hello face | W10 | caution | Breaks face sign-in | [UG]:816, :823 | H |
| C15 | `Hello.Face.20134` | Windows Hello face | W11 | caution | Breaks face sign-in | [UG]:830 | H |
| C16 | `Language.Handwriting` | Handwriting, per language | W10, W11 | caution | Pen input; remove all locales | [UG]:857; [T11]CleanupCatalog.cs:46-48 | H |
| C17 | `Language.Speech` | Speech recognition | W10, W11 | caution | Voice typing / Voice Access | [UG]:871; [T11]:46-48 | H |
| C18 | `Language.TextToSpeech` | TTS voices | W10, W11 | caution | Accessibility risk: Narrator needs voices (general knowledge) | [UG]:879; [T11]:46-48 | H (id), M (impact) |
| C19 | `Language.OCR` | OCR | W10, W11 | caution | Text recognition | [T11]CleanupCatalog.cs:46-48 | M |
| C20 | `OneCoreUAP.OneSync` | Sync engine for Mail / Calendar / People | W10, W11 | safe | Safe once A20 / A07 are removed | [UG]:892 | H |
| C21 | `WMIC` | WMI command-line tool | W11 22H2 and later (FoD), still installed in an untouched 25H2 image (26200.6584, read on a real image; the KB announced its removal); Server 2025 FoD | safe | Breaks scripts that still call wmic. Server 2025 adds it with `DISM /Add-Capability`; removed in Server 2028. | [MS-SRVDEP]:53, :121; [WMIC] | M |
| C22 | `VBSCRIPT` | VBScript | W11 24H2, Server 2025 (preinstalled FoD) | caution | Breaks .vbs logon scripts and legacy MSI custom actions. Server 2028 removes it. | [MS-SRVDEP]:54, :120; [VBS] | M |
| C23 | `Print.Fax.Scan` | Windows Fax and Scan | W10, W11 | safe | FoD page: `Print.Fax.Scan~~~~0.0.1.0` | [FOD] | M |
| C24 | `ServerCore.AppCompatibility` | Server Core App Compatibility | Server Core | add-only | `ServerCore.AppCompatibility~~~~0.0.1.0` | [MS-SCFOD]:78, :124 | H |

---

## Table 3: Optional features

Remove with `/Disable-Feature /FeatureName:<n> /Remove`. Default states vary by edition and build, so read them from `/Get-Features` and do not hardcode them.

| # | FeatureName | Typical default (client, clean install) | Notes / safety | Sources | Conf |
|---|---|---|---|---|---|
| F01 | `MediaPlayback` | Enabled (M) | Parent of the media components. Removing it also removes the WMP feature. caution | [UG]Bloatware.json:55 | M |
| F02 | `WindowsMediaPlayer` | Enabled on W10 (M) | VDOT / WDOT disable it, then `Remove-WindowsPackage` the `*Windows-mediaplayer*` packages. On W11, WMP legacy is also capability C02. | [VDOT]Windows_VDOT.ps1:199; [WDOT]Functions/Remove-WDOTWindowsMediaPlayer.ps1:21-32; [MS-VDI] | H (name) |
| F03 | `Microsoft-SnippingTool` | W10 only | Legacy Snipping Tool | [UG]:184 | M |
| F04 | `Recall` | W11 24H2+; state depends on hardware (verify) | Prefer policy R42 | [UG]:777; [WH]OptionalFeatureDefinitions.cs:71-78 | M |
| F05 | `Microsoft-RemoteDesktopConnection` | W10, W11 (UG) | Removes the mstsc client; caution for admins | [UG]:790 | M |
| F06 | `MicrosoftWindowsPowerShellV2Root` (child `MicrosoftWindowsPowerShellV2`) | Enabled before the Aug 2025 (W11 24H2) / Sep 2025 (Server 2025) updates; absent afterwards, and from 25H2 (26200.6584, real image) | safe (security gain); skip when absent | [UG]:843; [MS-SRVDEP]:137; [PS2] | H (root), M (child) |
| F07 | `SMB1Protocol` (children `SMB1Protocol-Client`, `SMB1Protocol-Server`, `SMB1Protocol-Deprecation`) | Not installed by default since 1709. Exceptions: W10 Home/Pro 1709 kept the client with 15-day auto-removal; Pro 1809+ has no client. | safe | [MS-SMB1-a]:19, :36; [MS-SMB1-b]:59-79; [MS-SRVDEP]:119 | H (`SMB1Protocol`), L (children) |
| F08 | `Internet-Explorer-Optional-amd64` / `-arm64` | W10: Enabled (M); W11: verify; absent from 25H2 (26200.6584, real image), where IE is the capability C01 | caution: Edge IE mode is believed to need the IE engine (unverified) | [T11]CleanupCatalog.cs:52-56 | M |
| F09 | `Printing-XPSServices-Features` | verify | XPS Document Writer | [T11]:52-56 | M |
| F10 | `WorkFolders-Client` | verify (Pro/Ent) | Work Folders client | [T11]:52-56 | M |
| F11 | `NetFx3` | Disabled; payload not in the image | Enable offline with `/All /LimitAccess /Source:<iso>\sources\sxs`. Server doc: .NET 3.5 files are not on the computer by default. | [WH]:53-60; [WU]config/feature.json; [MS-FODSRV]:61 | H |
| F12 | `NetFx4-AdvSrvs` | Enabled (M) | Keep | [WU]feature.json | M |
| F13 | `Microsoft-Hyper-V-All` | Disabled; Pro/Ent/Edu only | | [WH]:36-44; [WU] | H |
| F14 | `Microsoft-Hyper-V-Tools-All` | Disabled | | [WH]:45-52 | H |
| F15 | `Microsoft-Hyper-V-Hypervisor` | Disabled | WH labels this "Windows Hypervisor Platform", which is probably a mislabel (a separate `HypervisorPlatform` feature is believed to exist; unverified) | [WH]:27-35 | M |
| F16 | `VirtualMachinePlatform` | Disabled | Required by WSL2 | [WU]feature.json | H |
| F17 | `Microsoft-Windows-Subsystem-Linux` | Disabled | WSL | [WH]:18-26; [WU] | H |
| F18 | `Containers-DisposableClientVM` | Disabled; Pro/Ent | Windows Sandbox | [WH]:62-70; [WU] | H |
| F19 | `DirectPlay`, `LegacyComponents` | Disabled | Old games | [WU]feature.json; [MS-VDI] | H (names) |
| F20 | `ServicesForNFS-ClientOnly`, `ClientForNFS-Infrastructure`, `NFS-Administration` | Disabled; Pro/Ent | NFS client | [WU]feature.json | M |
| F21 | Server roles and features | — | On Server, also `Uninstall-WindowsFeature <Name> -Remove`, which deletes payload and removes dependents. Works on offline VHDs. | [MS-FODSRV]:182-192 | H |

---

## Table 4: Offline registry tweaks

Conventions:
- Hive codes are defined in the Implementation notes. `{CS}` = `ControlSet00{Select\Current}`.
- All values are REG_DWORD unless stated otherwise.
- "DU" values reach every profile created after deployment, not existing ones.
- Ent/Edu = Enterprise / Education.

**Privacy and telemetry**

| # | Tweak | Hive | Key | Value = data | Applies / edition | Caveats | Sources | Conf |
|---|---|---|---|---|---|---|---|---|
| R01 | Diagnostic data level | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection` | `AllowTelemetry` = 0 (Ent/Edu/Server) or 1 (Pro/Home) | all | 0 is honored only on Ent/Edu/Server; Pro and Home treat it as 1. W11D and WU write it under `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection` instead. | [T11]tiny11maker.ps1:347 (0), PolicyCatalog.cs:33 (1); [W11D]Disable_Telemetry.reg:31-33; [WU]tweaks.json:535-536; [TELEM] | M |
| R02 | Feedback notifications | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection` | `DoNotShowFeedbackNotifications` = 1 | all | | [WDOT]PolicyRegSettings.json:529; [W11D]Disable_Telemetry.reg:49 | H |
| R03 | Feedback frequency | DU | `HKCU\SOFTWARE\Microsoft\Siuf\Rules` | `NumberOfSIUFInPeriod` = 0 | all | | [W11D]Disable_Telemetry.reg:44-45 | M |
| R04 | Advertising ID | DU + SW | `HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo`; `HKLM\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo` | `Enabled` = 0; `DisabledByGroupPolicy` = 1 | all | | [W11D]Disable_Telemetry.reg:4-5; [WDOT]:480 | H |
| R05 | Tailored experiences | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Privacy`; `HKCU\SOFTWARE\Policies\Microsoft\Windows\CloudContent` | `TailoredExperiencesWithDiagnosticDataEnabled` = 0; `DisableTailoredExperiencesWithDiagnosticData` = 1 | all | | [W11D]Disable_Telemetry.reg:8-9; [WDOT]:900 | H |
| R06 | Online speech recognition | DU | `HKCU\Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy` | `HasAccepted` = 0 | all | | [W11D]Disable_Telemetry.reg:12-13 | M |
| R07 | Inking and typing data | DU | `HKCU\Software\Microsoft\Input\TIPC`; `HKCU\Software\Microsoft\InputPersonalization`; `...\InputPersonalization\TrainedDataStore` | `Enabled` = 0; `RestrictImplicitInkCollection` = 1, `RestrictImplicitTextCollection` = 1; `HarvestContacts` = 0 | all | | [W11D]Disable_Telemetry.reg:16-25 | M |
| R08 | Privacy policy flag | DU | `HKCU\Software\Microsoft\Personalization\Settings` | `AcceptedPrivacyPolicy` = 0 | all | | [W11D]:27; [WU]tweaks.json:528-530; [MS-VDI] | M |
| R09 | App launch tracking | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced` | `Start_TrackProgs` = 0 | all | Affects most-used / recent lists | [W11D]Disable_Telemetry.reg:35-36 | M |
| R10 | Activity history | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\System` | `PublishUserActivities` = 0, `UploadUserActivities` = 0 | WH: Win10-only setting | WU sets `EnableActivityFeed=1`; do not copy that | [W11D]Disable_Telemetry.reg:39-42; [WH]catalog.json:63102; [WU]tweaks.json:9-11 | M |
| R11 | Application telemetry | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\AppCompat` | `AITEnable` = 0 | all | | [W11D]Disable_Telemetry.reg:57-58 | M |
| R12 | Language list sent to websites | DU | `HKCU\Control Panel\International\User Profile` | `HttpAcceptLanguageOptOut` = 1 | all | | [W11D]Disable_Telemetry.reg:53; [MS-VDI] | M |
| R13 | Edge diagnostics | SW | `HKLM\SOFTWARE\Policies\Microsoft\Edge` | `PersonalizationReportingEnabled` = 0, `DiagnosticData` = 0 | all | | [W11D]Disable_Telemetry.reg:62-64 | M |
| R14 | Defender sample submission | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows Defender\Spynet` | `SubmitSamplesConsent` = 2 | all | Tamper protection may override | [W11D]Disable_Telemetry.reg:75-76 | M |
| R15 | Location | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors` | `DisableLocation` = 1 | all | Breaks auto time zone, Find My Device and weather location | [WDOT]:718; [W11D]Disable_Location_Services.reg:3-4 | H |
| R16 | Find My Device | SW | `HKLM\SOFTWARE\Policies\Microsoft\FindMyDevice` | `AllowFindMyDevice` = 0 | all | | [WDOT]:865; [W11D]Disable_Find_My_Device.reg:4-5 | H |

**Consumer content, ads and auto-installed apps**

| # | Tweak | Hive | Key | Value = data | Applies / edition | Caveats | Sources | Conf |
|---|---|---|---|---|---|---|---|---|
| R17 | Content Delivery Manager (see value list below) | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager` | each listed value = 0 | all editions | This is the path that works on Pro/Home | [UG]Optimizations.cs:418-440; [W11D]Disable_Windows_Suggestions.reg:3-26, Disable_Lockscreen_Tips.reg:4-6; [MS-VDI] | H |
| R18 | Microsoft consumer experiences | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent` | `DisableWindowsConsumerFeatures` = 1 | Ent/Edu only | On Pro, use R17 plus deprovisioning | [UG]Optimizations.cs:442; [WDOT]:515; [CONSUMER] | M (edition) |
| R19 | Soft landing | SW | same CloudContent key | `DisableSoftLanding` = 1 | | | [WDOT]:508 | H |
| R20 | Cloud-optimized content | SW | same CloudContent key | `DisableCloudOptimizedContent` = 1 | W11 | UG uses it together with its taskbar layout | [UG]Optimizations.cs:188; [T11]PolicyCatalog.cs:15-30 | M |
| R21 | Microsoft 365 ads in Settings | SW | same CloudContent key | `DisableConsumerAccountStateContent` = 1 | W11 | | [W11D]Disable_Settings_365_Ads.reg:4-5; [T11] | M |
| R22 | Copilot pin screen, Get Started | SW | same CloudContent key | `DisableCopilotPinScreen` = 1, `DisableGetStarted` = 1 | ? | Seen only in W11D | [W11D]Disable_Windows_Suggestions.reg:67-69 | L |
| R23 | Windows Spotlight (user policies) | DU | `HKCU\Software\Policies\Microsoft\Windows\CloudContent` | `DisableWindowsSpotlightFeatures` = 1, `DisableThirdPartySuggestions` = 1, `ConfigureWindowsSpotlight` = 2, `DisableSpotlightCollectionOnDesktop` = 1 | edition limits unverified | | [WDOT]:872, :893, :935; [W11D]Disable_Desktop_Spotlight.reg:3-4 | M |
| R24 | Start recommendations | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced` | `Start_IrisRecommendations` = 0 | W11 (default 1) | | [W11D]Disable_Windows_Suggestions.reg:12-14; [WH]catalog.json:28577 | M |
| R25 | Sync-provider ads in Explorer | DU | same Explorer\Advanced key | `ShowSyncProviderNotifications` = 0 | | | [W11D]Disable_Windows_Suggestions.reg:36-37; [T11] | M |
| R26 | "Finish setting up your device" | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement` | `ScoobeSystemSettingEnabled` = 0 | default 1 | | [W11D]:32-34; [WH]catalog.json:36430; [MS-VDI] | H |
| R27 | "Suggested" toast notifications | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\Windows.SystemToast.Suggested` | `Enabled` = 0 | | | [W11D]:46-48 | M |
| R28 | Account notifications in Settings | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\SystemSettings\AccountNotifications` | `EnableAccountNotifications` = 0 | | | [W11D]:28-30 | M |
| R29 | Personalized sites in Start | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\Explorer` | `HideRecommendedPersonalizedSites` = 1 | W11 | | [W11D]:71-73 | M |
| R30 | OOBE privacy page | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\OOBE` | `DisablePrivacyExperience` = 1 | | Alternative: unattend `OOBE/ProtectYourPC` ([UG]ExpressSettings.cs:7) | [T11]PolicyCatalog.cs:67-71 | M |
| R31 | Push to install | SW | `HKLM\SOFTWARE\Policies\Microsoft\PushToInstall` | `DisablePushToInstall` = 1 | | | [T11]PolicyCatalog.cs:15-30 | M |
| R32 | Teams Chat auto-install | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Communications` | `ConfigureChatAutoInstall` = 0 | W11 (Chat era) | Believed to be TrustedInstaller-owned; use backup/restore semantics | [UG]Bloatware.cs:183 | M |
| R33 | Chat icon policy | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Chat` | `ChatIcon` = 3 | W11 21H2-23H2 | 0 Not configured, 1 Show, 2 Hide, 3 Disabled. The CSP form needs Ent/Edu. | [T11]PolicyCatalog.cs:67-71; [MS-CHAT]:110-121 | H (values), M (path) |
| R34 | Chat button | DU | `...\Explorer\Advanced` | `TaskbarMn` = 0 | W11 up to 22621 (W11D HideChat MaxVersion) | | [W11D]Disable_Chat_Taskbar.reg:4-5, Config/Features.json:828 | M |
| R35 | Meet Now | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer` | `HideSCAMeetNow` = 1 | W10 | | [W11D]Disable_Chat_Taskbar.reg:8-9 | M |
| R36 | Outlook / Dev Home auto-install | SW | delete the keys `HKLM\SOFTWARE\Microsoft\WindowsUpdate\Orchestrator\UScheduler_Oobe\OutlookUpdate` and `...\UScheduler_Oobe\DevHomeUpdate` | — | W11 23H2 | T11 also tries `...\CurrentVersion\WindowsUpdate\Orchestrator\...`, which looks wrong | [UG]Bloatware.cs:199, :204; [T11]tiny11maker.ps1 | M |
| R37 | Legacy Copilot (sidebar) | DU + SW | `HKCU\Software\Policies\Microsoft\Windows\WindowsCopilot` (and the same path under HKLM) | `TurnOffWindowsCopilot` = 1 | W11 23H2 era | Effect on the 24H2+/25H2 Copilot app is unverified | [W11D]Disable_Copilot.reg:7-13; [UG]Bloatware.cs:212; [T11]PolicyCatalog.cs:44-48 | M |
| R38 | Copilot button and pins | DU | `...\Explorer\Advanced` | `ShowCopilotButton` = 0, `CopilotPWAPin` = 0, `TaskbarCompanion` = 0, `ShowCopilotNudges` = 0 | ShowCopilotButton: builds 22621-26099 (WH) | | [W11D]Disable_Copilot.reg:3-19; [WH]catalog.json:22382 | M |
| R39 | Copilot availability flag | DU | `HKCU\Software\Microsoft\Windows\Shell\Copilot` | `IsCopilotAvailable` = 0 | W11 | Seen only in WH | [WH]catalog.json:66478 | L |
| R40 | "Ask Copilot" context menu | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked` | `{CB3B0003-8088-4EDE-8769-8B354AB2FF8C}` REG_SZ "" | W11 | | [W11D]Disable_Copilot.reg:21-23 | M |
| R41 | Remove Copilot app (new policy) | ? | GPO "Remove Microsoft Copilot App" (User Configuration > Administrative Templates > Windows AI); CSP `WindowsAI/RemoveMicrosoftCopilotApp` | — | W11 25H2 + 2026 update; Pro/Ent/Edu | One-time uninstall with conditions (e.g. not launched in 28 days). Registry path unverified: do not write it raw; remove A49 offline instead. | [COPILOT-RM] | L |
| R42 | Recall enablement | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsAI` | `AllowRecallEnablement` = 0 | W11 24H2 with KB5055627 (26100.3915)+ | | [W11D]Disable_AI_Recall.reg:9-10; [WH]catalog.json:65298; [RECALL] | H (name), M (effect) |
| R43 | Recall snapshots | DU + SW | `...\Policies\Microsoft\Windows\WindowsAI` (HKCU and HKLM) | `DisableAIDataAnalysis` = 1 (both); `TurnOffSavingSnapshots` = 1 (HKLM) | W11 24H2+ | `TurnOffSavingSnapshots` is not declared by the ADMX files of 26200.6584: not written | [W11D]Disable_AI_Recall.reg:3-13; [WH]catalog.json:65430 | M |
| R44 | Click to Do | DU + SW | `...\WindowsAI` (HKCU and HKLM) | `DisableClickToDo` = 1 | Copilot+ PCs | | [W11D]Disable_AI_Recall.reg:15-19 | M |
| R45 | Recall taskbar pin | DU | `...\Explorer\Advanced` | `RecallPin` = 0 | | | [W11D]Disable_AI_Recall.reg:21-23 | M |
| R46 | Hide Settings pages | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer` | `SettingsPageVisibility` REG_SZ `hide:aicomponents` (WU) or `hide:home` (W11D) | W11 | One string per key: merge the lists (`hide:home;aicomponents`; separator syntax M) | [WU]tweaks.json:1024-1026; [W11D]Disable_Settings_Home.reg:3-4 | M |
| R47 | Notepad AI features | SW | `HKLM\SOFTWARE\Policies\WindowsNotepad` | `DisableAIFeatures` = 1 | W11 | | [W11D]Disable_Notepad_AI_Features.reg:3-4; [WU]tweaks.json:1032 | M |
| R48 | Paint AI features | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint` | `DisableCocreator`, `DisableGenerativeFill`, `DisableImageCreator`, `DisableGenerativeErase`, `DisableRemoveBackground` = 1 | W11 | The ADMX files of 26200.6584 declare the first three | [W11D]Disable_Paint_AI_Features.reg:3-8 | M |
| R49 | AI Fabric service start | SYS | `HKLM\SYSTEM\{CS}\Services\WSAIFabricSvc` | `Start` = 3 | W11 24H2+ | | [W11D]Disable_AI_Service_Auto_Start.reg:3-4 | M |
| R50 | Widgets (policy) | SW | `HKLM\SOFTWARE\Policies\Microsoft\Dsh` | `AllowNewsAndInterests` = 0 | W11 | Use this instead of R51 | [UG]Optimizations.cs:399; [WDOT]:25; [T11] | H |
| R51 | Widgets button | DU | `...\Explorer\Advanced` | `TaskbarDa` = 0 | W11 | UCPD blocks reg.exe and similar tools on 24H2+, reportedly even for offline hives on a W11 host | [UCPD] | M |
| R52 | News and Interests | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Feeds` | `EnableFeeds` = 0 | W10 | | [WDOT]:32; [WH]catalog.json:22910 | H |

Values covered by R17 (all = 0):
- `ContentDeliveryAllowed`, `FeatureManagementEnabled`, `OEMPreInstalledAppsEnabled`, `PreInstalledAppsEnabled`, `PreInstalledAppsEverEnabled`, `SilentInstalledAppsEnabled`, `SoftLandingEnabled`, `SubscribedContentEnabled`, `SystemPaneSuggestionsEnabled`.
- `SubscribedContent-<ID>Enabled` for these IDs, with the labels from W11D comments:

| SubscribedContent ID | Label (W11D comment) |
|---|---|
| 310093 | Welcome experience after updates |
| 338387 | Lock-screen tips |
| 338388 | Start suggestions |
| 338389 | Tips and suggestions |
| 338393, 353694, 353696, 353698 | Settings suggestions |

**Search, shell and Explorer**

| # | Tweak | Hive | Key | Value = data | Applies / edition | Caveats | Sources | Conf |
|---|---|---|---|---|---|---|---|---|
| R53 | Web suggestions in search box | DU | `HKCU\Software\Policies\Microsoft\Windows\Explorer` | `DisableSearchBoxSuggestions` = 1 | W10, W11 | | [UG]Optimizations.cs:695; [WDOT]:949; [W11D]Disable_Bing_Cortana_In_Search.reg:4 | H |
| R54 | Bing in search (user) | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Search` | `BingSearchEnabled` = 0 | | | [WH]catalog.json:28825; [WU]tweaks.json:1912 | M |
| R55 | Search policies | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Search` | `AllowCortana` = 0, `ConnectedSearchUseWeb` = 0, `AllowCloudSearch` = 0, `EnableDynamicContentInWSB` = 0 (search highlights), `AllowCortanaAboveLock` = 0, `AllowSearchToUseLocation` = 0 | | | [W11D]Disable_Bing_Cortana_In_Search.reg:8-10; [WDOT]:4, :11, :39, :809, :816 | H |
| R56 | Search box on taskbar | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Search` | `SearchboxTaskbarMode`: 0 hide, 1 icon, 2 box (default), 3 icon + label (W11) | | | [W11D]Hide_Search_Taskbar.reg:4; [WH]catalog.json:21799 | M |
| R57 | Taskbar alignment | DU | `...\Explorer\Advanced` | `TaskbarAl` = 0 (left; default 1 = center) | W11 | | [UG]Optimizations.cs:491; [W11D]Align_Taskbar_Left.reg; [WH]catalog.json:23056 | H |
| R58 | Task View button | DU | `...\Explorer\Advanced` | `ShowTaskViewButton` = 0 | | | [UG]:268 | H |
| R59 | File extensions and hidden files | DU | `...\Explorer\Advanced` | `HideFileExt` = 0, `Hidden` = 1, `ShowSuperHidden` = 1 | | | [UG]:238, :244-245 | H |
| R60 | "End task" on taskbar | DU | `...\Explorer\Advanced\TaskbarDeveloperSettings` | `TaskbarEndTask` = 1 | W11 22631+ | | [UG]:781; [W11D]Enable_End_Task.reg:3-4, Features.json:894 | H |
| R61 | Classic context menu | FL | `HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32` | (Default) REG_SZ "" | W11 | Lives in UsrClass.dat, so apply at first logon | [UG]:485; [W11D]Disable_Show_More_Options_Context_Menu.reg | H |
| R62 | OneDrive in navigation pane | FL | `HKCU\Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}` | `System.IsPinnedToNameSpaceTree` = 0 | | | [W11D]Hide_Onedrive_Folder.reg | M |
| R63 | OneDrive first-logon setup | DU + files | delete value `OneDriveSetup` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`; delete `Windows\System32\OneDriveSetup.exe`, `Windows\SysWOW64\OneDriveSetup.exe` and the Default user's OneDrive.lnk | — | W10, W11 | | [UG]Bloatware.cs:169-179 | H |
| R64 | OneDrive policies | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\OneDrive`; `HKLM\SOFTWARE\Policies\Microsoft\OneDrive` | `DisableFileSyncNGSC` = 1; `KFMBlockOptIn` = 1 | | | [T11]PolicyCatalog.cs:59; [WH]catalog.json:64895 | M |
| R65 | Lock screen | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization` | `NoLockScreen` = 1 | edition limits unverified | | [W11D]Disable_Lock_Screen.reg:3-4 | M |
| R66 | Lock-screen overlays | SW | same Personalization key | `LockScreenOverlaysDisabled` = 1 | | | [WDOT]:60 | H |
| R67 | Lock-screen tips | DU | ContentDeliveryManager | `RotatingLockScreenOverlayEnabled` = 0, `SubscribedContent-338387Enabled` = 0 | | | [W11D]Disable_Lockscreen_Tips.reg:4-6; [WH]catalog.json:59929 | M |
| R68 | Storage Sense | DU | `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy` | `01` = 0 | | | [W11D]Disable_Storage_Sense.reg:4-5 | M |
| R69 | First logon animation | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System` | `EnableFirstLogonAnimation` = 0 | | | [WDOT]:354 | H |
| R70 | Phone Link panel in Start | DU | `HKCU\Software\Microsoft\Windows\CurrentVersion\Start\Companions\Microsoft.YourPhone_8wekyb3d8bbwe` | `IsEnabled` = 0 | W11 | | [W11D]Disable_Phone_Link_In_Start.reg:4-5 | M |
| R71 | Empty Start pins | SW | `HKLM\SOFTWARE\Microsoft\PolicyManager\current\device\Start` | `ConfigureStartPins` REG_SZ `{"pinnedList": [{}]}` | W11 | PolicyManager is the MDM store; writing it directly is undocumented | [T11]tiny11maker.ps1; [UG] SetStartPins.ps1 | L |
| R72 | Hide Start "Recommended" | DU + SW | `HKCU\SOFTWARE\Policies\Microsoft\Windows\Explorer` (also the HKLM path and `HKLM\SOFTWARE\Microsoft\PolicyManager\current\device\Start`) | `HideRecommendedSection` = 1; WH also sets `PolicyManager\current\device\Education` `IsEducationEnvironment` = 1 | W11 | Edition support disputed; WH says Home only empties the section | [W11D]Disable_Start_Recommended.reg:3-4; [WH]catalog.json:26858; [WU]tweaks.json:1973; [HRS] | L |

**Microsoft Edge**

| # | Tweak | Hive | Key | Value = data | Applies / edition | Caveats | Sources | Conf |
|---|---|---|---|---|---|---|---|---|
| R73 | First run and ads | SW | `HKLM\SOFTWARE\Policies\Microsoft\Edge` | `HideFirstRunExperience` = 1, `NewTabPageContentEnabled` = 0, `NewTabPageHideDefaultTopSites` = 1, `EdgeShoppingAssistantEnabled` = 0, `ShowRecommendationsEnabled` = 0, `ShowMicrosoftRewards` = 0, `UserFeedbackAllowed` = 0, `SpotlightExperiencesAndRecommendationsEnabled` = 0, `DefaultBrowserSettingEnabled` = 0, `HubsSidebarEnabled` = 0 | | | [UG]Optimizations.cs:496; [W11D]Disable_Edge_Ads_And_Suggestions.reg; [T11]PolicyCatalog.cs | M |
| R74 | Background running | SW | `HKLM\SOFTWARE\Policies\Microsoft\Edge\Recommended` (user can change it) or `...\Edge` (mandatory) | `StartupBoostEnabled` = 0, `BackgroundModeEnabled` = 0 | | | [UG]:502-503; [W11D]Disable_Edge_Startup.reg:3-5 | H |
| R75 | Desktop shortcut | SW | `HKLM\SOFTWARE\Policies\Microsoft\EdgeUpdate` | `CreateDesktopShortcutDefault` = 0 | | No effect for an Edge already in the image, so also delete `Users\Public\Desktop\Microsoft Edge.lnk` at first logon | [EDGEUPD]; [UG]Optimizations.cs:349 | M |

**System, security, updates and setup**

| # | Tweak | Hive | Key | Value = data | Applies / edition | Caveats | Sources | Conf |
|---|---|---|---|---|---|---|---|---|
| R76 | BitLocker auto-encryption | SYS | `HKLM\SYSTEM\{CS}\Control\BitLocker` | `PreventDeviceEncryption` = 1 | W11 (W11D MinVersion 22000) | | [UG]Optimizations.cs:480; [T11]PolicyCatalog.cs:84; [W11D]Disable_Bitlocker_Auto_Encryption.reg:3-4 | H |
| R77 | Long paths | SYS | `{CS}\Control\FileSystem` | `LongPathsEnabled` = 1 | | | [UG]:308 | H |
| R78 | 8.3 short names | SYS | `{CS}\Control\FileSystem` | `NtfsDisable8dot3NameCreation` = 1 | | Applies only to files created afterwards; UG sets it from WinPE | [UG]Disk.cs:745-746 | H |
| R79 | Fast startup | SYS | `{CS}\Control\Session Manager\Power` | `HiberbootEnabled` = 0 | | | [UG]:389; [W11D]Disable_Fast_Startup.reg:3-4; [WH]catalog.json:73108 | H |
| R80 | Hibernation | SYS | `{CS}\Control\Power` | `HibernateEnabled` = 0 (plus `powercfg /hibernate off` online) | | WU writes `Control\Session Manager\Power` instead (conflict) | [WH]catalog.json:72442; [WU]tweaks.json:37-43 | M |
| R81 | WPBT | SYS | `{CS}\Control\Session Manager` | `DisableWpbtExecution` = 1 | | Blocks OEM binaries injected by firmware | [UG]:846, Disk.cs:768; [W11D]Disable_Device_Auto_App_Download.reg:12 | H |
| R82 | Device metadata and co-installers | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Device Metadata` (policy variant: `HKLM\SOFTWARE\Policies\Microsoft\Windows\Device Metadata`); `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Device Installer` | `PreventDeviceMetadataFromNetwork` = 1; `DisableCoInstallers` = 1 | | Stops vendor apps arriving with devices | [UG]:854-855; [W11D]Disable_Device_Auto_App_Download.reg:4-8 | H |
| R83 | Driver updates from Windows Update | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate`; `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching` | `ExcludeWUDriversInQualityUpdate` = 1; `SearchOrderConfig` (W11D uses 3; meaning unverified) | | Useful when NTLike injects drivers. Do not write W11D's `UpdatePolicy\PolicyState` value, which is system state. | [W11D]Disable_Driver_Updates.reg:3-9; [WH]catalog.json:35388 | M |
| R84 | Automatic reboot | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU` | `NoAutoRebootWithLoggedOnUsers` = 1, `AUOptions` = 4 | | | [UG]:380-381; [W11D]Prevent_Auto_Reboot.reg:4-6 | H |
| R85 | Pin a feature release | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate` | `TargetReleaseVersion` = 1, `ProductVersion` REG_SZ "Windows 11", `TargetReleaseVersionInfo` REG_SZ "24H2" / "25H2" | Pro/Ent/Edu | | [TRV] | M |
| R86 | "Get the latest updates as soon as available" | SW | `HKLM\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings` | `IsContinuousInnovationOptedIn` = 0 | W11 | | [W11D]Disable_Update_ASAP.reg:4-5 | M |
| R87 | Delivery Optimization | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization` | `DODownloadMode` = 99 (WDOT) or 0 (WU); WH lists 1 = LAN, 3 = LAN + Internet | | Prefer this over disabling DoSvc. The W11D variant writes `DownloadMode` = 0 under `HKU\S-1-5-20\Software\Microsoft\Windows\CurrentVersion\DeliveryOptimization\Settings` (NS hive). | [WDOT]:543; [WH]catalog.json:34085; [W11D]Disable_Delivery_Optimization.reg:4 | H |
| R88 | MRT through Windows Update | SW | `HKLM\SOFTWARE\Policies\Microsoft\MRT` | `DontOfferThroughWUAU` = 1 | | | [T11]tiny11maker.ps1 | M |
| R89 | Reserved storage | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager` | `ShippedWithReserves` = 0 | W10 1903+ / W11 | `DISM /Set-ReservedStorageState` works on online images only | [T11]PolicyCatalog.cs:81; [RSV] | M |
| R90 | System Restore | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore` | `DisableSR` = 1 | | caution | [WDOT]:403 | H |
| R91 | Game DVR | DU + SW | `HKCU\System\GameConfigStore`; `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR`; `HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR` | `GameDVR_Enabled` = 0; `AppCaptureEnabled` = 0; `AllowGameDVR` = 0 | | | [W11D]Disable_DVR.reg:3-10; [UG]Bloatware.cs:217; [WDOT]:844 | H |
| R92 | Connected Devices Platform | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\System` | `EnableCdp` = 0 | | Breaks Nearby sharing and Phone Link | [WDOT]:249 | H (value), M (impact) |
| R93 | Featured software in WU | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU` | `EnableFeaturedSoftware` = 0 | | | [WDOT]:858 | H |
| R94 | PowerShell execution policy | SW | `HKLM\SOFTWARE\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell` | `ExecutionPolicy` REG_SZ "RemoteSigned" | client default Restricted | UG uses `Set-ExecutionPolicy -Scope LocalMachine RemoteSigned` online | [WH]catalog.json:57900; [UG]:369 | M |
| R95 | UAC off | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System` | `EnableLUA` = 0 | | dangerous: security; UWP apps are believed to stop launching | [UG]:303 | M |
| R96 | Automatic restart sign-on | SW | same Policies\System key | `DisableAutomaticRestartSignOn` = 1 | | | [UG]:830 | H |
| R97 | Smart App Control off | SYS | `{CS}\Control\CI\Policy` | `VerifiedAndReputablePolicyState` = 0 | W11 22H2+ | caution (security); turning it back on later is believed to need a reset (unverified) | [UG]:280 | M |
| R98 | SmartScreen off | SW + DU | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer`; `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\WTDS\Components`; `HKLM\SOFTWARE\Policies\Microsoft\Windows Defender Security Center\Systray`; DU: `HKCU\Software\Microsoft\Edge\SmartScreenEnabled` (Default) = 0, `HKCU\Software\Microsoft\Edge\SmartScreenPuaEnabled` (Default) = 0, `HKCU\Software\Microsoft\Windows\CurrentVersion\AppHost` `EnableWebContentEvaluation` = 0, `PreventOverride` = 0 | `SmartScreenEnabled` REG_SZ "Off"; `ServiceEnabled` = 0, `NotifyMalicious` = 0, `NotifyPasswordReuse` = 0, `NotifyUnsafeApp` = 0; `HideSystray` = 1 | | dangerous (security) | [UG]Optimizations.cs:286-297 | H |
| R99 | Defender notifications | SW | `HKLM\SOFTWARE\Policies\Microsoft\Windows Defender Security Center\Notifications` | `DisableNotifications` = 1 | | | [UG]:274 | H |
| R100 | VBS / HVCI off | SYS | `{CS}\Control\DeviceGuard`; `{CS}\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity` | `EnableVirtualizationBasedSecurity` = 0; `Enabled` = 0, `EnabledBootId` = 0, `WasEnabledBy` = 0 | | dangerous (security) | [UG]:819-822 | H |
| R101 | Remote Desktop on | SYS | `{CS}\Control\Terminal Server` | `fDenyTSConnections` = 0, plus online `netsh advfirewall firewall set rule group="@FirewallAPI.dll,-28752" new enable=Yes` | Pro+ / Server | | [UG]:314-315 | H |
| R102 | Paging file | SYS | `{CS}\Control\Session Manager\Memory Management` | `PagingFiles` REG_MULTI_SZ | | | [UG]Disk.cs:779 | H |
| R103 | Setup hardware checks | boot.wim index 2 SYSTEM hive, or a windowsPE-pass command | `HKLM\SYSTEM\Setup\LabConfig`; upgrades: `HKLM\SYSTEM\Setup\MoSetup` | `BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck` = 1 (UG), plus `BypassCPUCheck`, `BypassStorageCheck` = 1 (T11); `AllowUpgradesWithUnsupportedTPMOrCPU` = 1 | W11 setup | Produces an unsupported configuration | [UG]Bypass.cs:11-20; [T11]PolicyCatalog.cs (hardware-bypass group) | M |
| R104 | Skip network requirement in OOBE | SW | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE` | `BypassNRO` = 1 | Unreliable on 25H2+ | | [UG]Bypass.cs:27; [T11]OfflineRegistry.cs:39; [NRO] | M |
| R105 | Classic Notepad file associations (when A36 is removed) | SW (`HKCR` maps to `SOFTWARE\Classes`) + DU | `HKCR\.txt\ShellNew`; `HKCR\txtfilelegacy`; DU: `HKCU\Software\Microsoft\Notepad` | `ItemName` REG_EXPAND_SZ "@C:\Windows\system32\notepad.exe,-470", `NullFile` REG_SZ; `FriendlyTypeName` REG_EXPAND_SZ "@C:\Windows\system32\notepad.exe,-469", (Default) "Text Document"; `ShowStoreBanner` = 0 | W11 | | [UG]Bloatware.cs:188-194 | H |

---

## Table 5: Services

- Offline key: `HKLM\SYSTEM\{CS}\Services\<Name>`, value `Start` (REG_DWORD); delayed start uses `DelayedAutostart` = 1.
- "Client default" is winutil's `OriginalType` from commit 786c7c6, line = that file. It does not distinguish delayed start (M).
- "Server default" is [MS-SVC] for Server 2016 Desktop Experience. The doc says these are already the defaults as of Server 2019.
- Recommended values: 3 = Manual, 4 = Disabled.

| Service | Display name | Client default | Server default / MS guidance | Suggested | Safety / notes | Sources | Conf |
|---|---|---|---|---|---|---|---|
| `DiagTrack` | Connected User Experiences and Telemetry | 2 ([WU]L302) | Automatic, no guidance ([MS-SVC]:323) | 4 | safe | [W11D]Disable_Telemetry.reg:67-69 | H |
| `dmwappushservice` | Device Management WAP Push | 3 ([WU]L922) | Manual; required for Intune/MDM and UWF ([MS-SVC]:532) | keep | caution: T11 sets 4; keep for Intune/Autopilot | [T11]tiny11maker.ps1 | H |
| `WerSvc` | Windows Error Reporting | 3 ([WU]L837) | Manual, "Do not disable" ([MS-SVC]:1885) | 4 opt-in | caution | [W11D]Disable_Telemetry.reg:71-73 | H |
| `DPS`, `WdiServiceHost`, `WdiSystemHost` | Diagnostic Policy / service host / system host | DPS 2 ([WU]L277) | DPS Automatic ([MS-SVC]:477) | keep | caution: troubleshooters and network diagnostics. VDOT disables DPS and WdiSystemHost for VDI. | [VDOT]Services.json | M |
| `DiagSvc` | Diagnostic Execution Service | — | — | VDI only | caution | [VDOT]; [WDOT]Services.json | M |
| `PcaSvc` | Program Compatibility Assistant | 2 ([WU]L487) | Automatic, OK to disable ([MS-SVC]:1170) | 3/4 | caution: compatibility shims and prompts | | M |
| `TrkWks` | Distributed Link Tracking Client | 2 ([WU]L712) | Automatic, no guidance ([MS-SVC]:510) | 3 | safe | | M |
| `MapsBroker` | Downloaded Maps Manager | 2 delayed ([WU]L432) | Automatic, OK to disable ([MS-SVC]:554) | 4 | safe once A12 is removed | | H |
| `lfsvc` | Geolocation | 3 ([WU]L967) | Manual, OK ([MS-SVC]:631) | 4 | caution: location, auto time zone | | H |
| `RetailDemo` | Retail Demo | 3 ([WU]L562) | — | 4 | safe | | M |
| `WalletService` | WalletService | 3 ([WU]L797) | OK ([MS-SVC]:1775) | 4 | safe | | M |
| `PhoneSvc` | Phone Service | 3 ([WU]L502) | OK; used by VoIP apps ([MS-SVC]:1093) | 4 | safe unless Phone Link calling is used | | M |
| `SEMgrSvc` | Payments and NFC/SE Manager | 3 ([WU]L592) | — | 4 | safe without NFC payments | [VDOT] | M |
| `SmsRouter` | SMS Router | 3 ([WU]L657) | — | 4 | safe | [VDOT] | M |
| `MessagingService` | text messaging (per-user template) | — | "template must be disabled" ([MS-VDI]:480) | 4 | safe | | H |
| `icssvc` | Mobile Hotspot | 3 ([WU]L957) | OK ([MS-SVC]:1995) | 4 | safe if no hotspot | | H |
| `SharedAccess` | Internet Connection Sharing | 3 ([WU]L647) | OK, but required for hotspot and both ends of Miracast ([MS-SVC]:785) | keep | caution | | H |
| `RmSvc` | Radio Management | 3 ([WU]L567) | — | keep | caution: airplane-mode toggle on laptops | [VDOT] | M |
| `autotimesvc` | Cellular Time | — | — | 4 | safe on desktops | [VDOT]; [WDOT] | M |
| `DusmSvc` | Data Usage | — | — | keep | caution: metered connections and data limits | [WDOT]Services.json (description) | M |
| `WpnService` | Push Notifications System | 2 ([WU]L862) | Automatic, needed for live tiles and other features ([MS-SVC]:2017) | keep | dangerous: notifications, Store | | H |
| `WpnUserService` | Push Notifications User (template) | — | template ([MS-SVC]:2028) | keep | dangerous | | H |
| `CDPSvc` / `CDPUserSvc` | Connected Devices Platform | CDPSvc 2 delayed ([WU]L252) | CDPUserSvc: Automatic template, OK ([MS-SVC]:235); see [MS-VDI]:469 | keep | caution: Nearby sharing, Phone Link, clipboard sync | | M |
| `OneSyncSvc` | Sync Host (template) | — | Automatic template, OK ([MS-SVC]:1555); Mail and other apps break ([MS-VDI]:481) | 4 | safe once A20 is removed | | H |
| `PimIndexMaintenanceSvc`, `UnistoreSvc`, `UserDataSvc` | Contact data / user data (templates) | — | Manual templates, OK ([MS-SVC]:334, :1709, :1698); [MS-VDI]:482 | 4 opt-in | caution: contacts and calendar data for apps | | M |
| `BcastDVRUserService` | GameDVR and Broadcast (template) | — | "template must be disabled" ([MS-VDI]:466) | 4 | safe once A23 is removed | | H |
| `XblAuthManager`, `XblGameSave` | Xbox Live Auth / Game Save | 3 ([WU]L867, L872) | Manual, "Should be disabled" ([MS-SVC]:2127, :2138) | 4 | safe on non-gaming machines | | H |
| `XboxNetApiSvc` | Xbox Live Networking | 3 ([WU]L882) | — | 4 | safe on non-gaming machines | [VDOT] | M |
| `XboxGipSvc` | Xbox Accessory Management | 3 ([WU]L877) | — | keep | caution: controller accessories | [VDOT] | M |
| `Spooler` | Print Spooler | 2 ([WU]L662) | "OK to disable if not a print server or a DC" ([MS-SVC]:1137) | keep on clients | caution: printing and Print to PDF | | H |
| `stisvc` | Windows Image Acquisition | 3 ([WU]L672) | OK ([MS-SVC]:1940) | keep | caution: scanners and cameras | | M |
| `WbioSrvc` | Windows Biometric | 3 ([WU]L807) | no guidance ([MS-SVC]:1808) | keep | dangerous with Windows Hello | | M |
| `FrameServer` | Camera Frame Server | — | OK on server ([MS-SVC]:1819) | keep | dangerous on clients: webcams | | M |
| `SensorService`, `SensrSvc`, `SensorDataService` | Sensors | 3 ([WU]L627-637) | OK ([MS-SVC]:1357-1379) | keep on tablets | caution: auto-rotate, light sensor | | M |
| `bthserv`, `BTAGService`, `BthAvctpSvc` | Bluetooth | 3 ([WU]L892, L242, L247) | — | keep | dangerous on laptops | | M |
| `TabletInputService` | Touch keyboard and handwriting | — | "Do not disable" with Desktop Experience ([MS-SVC]:1654) | keep | dangerous | | H |
| `SCardSvr` | Smart Card | 3 ([WU]L582) | — | keep | dangerous with smart-card logon | | M |
| `SSDPSRV`, `upnphost` | SSDP Discovery / UPnP Host | 3 ([WU]L612, L1037) | OK ([MS-SVC]:1489, :1676) | 3 | caution: network discovery, DLNA | | M |
| `lltdsvc` | Link-Layer Topology Discovery | 3 ([WU]L972) | OK ([MS-SVC]:840) | 4 | safe | | M |
| `QWAVE` | Quality Windows Audio Video Experience | — | OK ([MS-SVC]:1181) | 3 | safe | | M |
| `NcbService` | Network Connection Broker | — | OK on server ([MS-SVC]:972) | keep | caution on clients | | M |
| `RemoteRegistry` | Remote Registry | 4 ([WU]L557) | Automatic, "Do not disable" ([MS-SVC]:1280) | keep default | caution: some inventory and management tools need it in domains | | H |
| `WinRM` | Windows Remote Management | Manual ([WU]) | Automatic, "Do not disable" ([MS-SVC]:2039) | keep / enable | needed for remote management | | H |
| `TermService`, `SessionEnv`, `UmRdpService` | Remote Desktop | 3 ([WU]L692) | "Do not disable" ([MS-SVC]:1225-1247) | keep | dangerous to disable | | H |
| `SysMain` | SysMain (Superfetch) | 2 ([WU]L682) | Manual ([MS-SVC]:1544) | 3 opt-in | caution (VDOT disables for VDI) | [VDOT] | M |
| `WSearch` | Windows Search | 2 delayed ([WU]L792) | Disabled on server ([MS-SVC]:2050) | keep on clients | caution: Start, Outlook and Explorer search | | H |
| `WMPNetworkSvc` | WMP Network Sharing | 3 ([WU]L772) | — | 4 | safe; absent once C02 is removed | | M |
| `WSAIFabricSvc` | AI Fabric | 2 ([WU]L787) | — | 3 | safe at 3; effect of 4 unknown | [W11D]Disable_AI_Service_Auto_Start.reg:3-4 | M |
| `wisvc` | Windows Insider Service | 3 ([WU]L1107) | OK ([MS-SVC]:1951) | 4 | safe | | H |
| `wuauserv` | Windows Update | 3 ([WU]L1132) | Manual ([MS-SVC]:2072) | keep | dangerous; T11 "core" mode only | [T11]OfflineRegistry.cs:42-53 | H |
| `UsoSvc` | Update Orchestrator | 2 ([WU]L742) | "Do not disable" ([MS-SVC]:1665) | keep | dangerous | | H |
| `WaaSMedicSvc` | WU Medic (protected) | — | — | keep | dangerous; only offline writes succeed (T11 core) | [T11]OfflineRegistry.cs:42-53 | M |
| `BITS` | Background Intelligent Transfer | 2 delayed ([WU]L237) | Manual ([MS-SVC]:191) | keep | dangerous: WU, Defender, Intune downloads | | H |
| `DoSvc` | Delivery Optimization | — | — | keep | dangerous to disable; use R87. Microsoft's lists never disable it. | [WDOT]PolicyRegSettings.json:543 | M |
| `InstallService` | Microsoft Store Install Service | — | WDOT "Skip", VDOT "Unchanged" | keep | dangerous: Store and winget msstore installs | [WDOT]; [VDOT] | M |
| `edgeupdate`, `edgeupdatem` | Edge Update | 2 delayed / 3 ([WU]L932, L937) | — | keep | caution: Edge and WebView2 security updates | | M |
| `MicrosoftEdgeElevationService` | Edge Elevation | 3 ([WU]L442) | — | 3 | safe | | M |
| `VSS`, `defragsvc` | Volume Shadow Copy / Optimize drives | — | WDOT "Skip", VDOT "Unchanged" | keep | dangerous: VSS for restore and backup; defragsvc for TRIM | [VDOT]; [WDOT] | M |
| `tzautoupdate`, `AppVClient`, `UevAgentService`, `NetTcpPortSharing`, `shpamsvc`, `ssh-agent` | (already disabled) | 4 ([WU]L1032, L197, L727, L472, L1007, L1017) | tzautoupdate Disabled ([MS-SVC]:180) | leave | n/a | | M |
| `Sense`, `WinDefend`, `WdNisSvc` (services); `WdFilter`, `WdNisDrv`, `WdBoot` (drivers) | Microsoft Defender | — | — | 4 offline only, opt-in | dangerous: no antivirus; `DisableAntiSpyware` is ignored on current platforms; tamper protection or updates may re-enable (unverified) | [UG]Disk.cs:752-760; [T11]OfflineRegistry.cs:42-57; [DEF] | M |
| `Fax` | Fax | — | — | 4 | safe; exists only with C23 | not in sources | L |

---

## Uncertain / unverified

- **Capability name conflict.** T11 uses `Microsoft.Windows.Wallpaper.Extended` (CleanupCatalog.cs:49-51); the task brief used `Microsoft.Wallpapers.Extended`. Neither was confirmed; search found nothing. Detect it at runtime with `Get-WindowsCapability | ? Name -like '*Wallpaper*'`.
- **Copilot removal policy.** The registry location of `RemoveMicrosoftCopilotApp` and the KB that introduced it are unverified. One search result named KB5083769; treat that as unverified.
- **Legacy Copilot policy.** Whether `TurnOffWindowsCopilot` affects the 24H2+/25H2 Copilot app is unverified.
- **Start "Recommended" section.** Edition support for `HideRecommendedSection` is contradictory (SE/Education only vs Pro+). The `IsEducationEnvironment` workaround comes only from WH and WU.
- **Hibernation path conflict.** WH uses `Control\Power HibernateEnabled`; WU uses `Control\Session Manager\Power` (tweaks.json:39-40). The `Control\Power` path is believed correct.
- **Edition limits not confirmed.** `NoLockScreen`, the Spotlight policies (R23) and `DisableWindowsConsumerFeatures` on current Windows 11 builds; the CIS and Microsoft statements found are Windows 10-era.
- **Default optional-feature states** (Table 3 "verify" cells) were not confirmed per build or edition. Not verified this session at all: `TelnetClient`, `TFTP`, `Printing-PrintToPDFServices-Features`, `SearchEngine-Client-Package`, `MSRDC-Infrastructure`, `Windows-Defender-Default-Definitions`, `Client-ProjFS`, `HypervisorPlatform`. Query `/Get-Features` instead of hardcoding.
- **French names** come from Win11Debloat translations, not Windows resource strings. The real Windows 11 French display names may differ (for example Sound Recorder).
- **AI package names.** The Copilot+ PC names (`MicrosoftWindows.Voiess`, `.Speion`, `.Livtop`, `.InpApp`, `.Filons`) and the `WindowsWorkload.*` list come from Winhance only. Whether they are provisioned (removable with DISM) is unknown.
- **Framework and system-app names** in A69/A70 are general knowledge with no source read this session.
- **Server inventory.** The provisioned Appx inventory of Server 2022/2025 Desktop Experience was not verified. Do not apply client catalogs blindly; enumerate the image.
- **UCPD details.** Not verified: whether UCPD blocks a non-deny-listed process (NTLike.exe) writing offline hives, and whether offline writes are blocked at all when the host is not Windows 11 24H2+.
- **Defender offline disable.** Persistence on 24H2/25H2 is unverified: platform updates, tamper protection or SFC could re-enable it. `DisableAntiSpyware` being ignored is confirmed by Microsoft text only through search snippets (platform 4.18.2007.8 for clients; 4.18.2108.4 for MDE-onboarded devices).
- **BypassNRO.** Status as of December 2026 is unknown; the reports are from late 2025.
- **Search-snippet-only facts.** The following rest on WebSearch summaries of Microsoft pages that were not read in full: EdgeUpdate `CreateDesktopShortcutDefault`; TargetReleaseVersion semantics; `AllowRecallEnablement` build (KB5055627, 26100.3915); the WMIC/VBScript client timelines (KB5067470, VBScript blog); `Microsoft.Windows.Notepad.System~~~~0.0.1.0` and `Print.Fax.Scan~~~~0.0.1.0` (FoD page); reserved storage being online-only.
  - Not found at all: the per-channel EdgeUpdate value name with GUID `{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}`.
- **Values whose meaning is unknown or which come from one source:**
  - Undocumented meaning: `SearchOrderConfig=3`, `ConfigureWindowsSpotlight=2`.
  - W11D-only names: `DisableCopilotPinScreen`, `DisableGetStarted`.
  - Undocumented approach: writing `PolicyManager\current\...` directly (R71, R72).
- **Per-user services.** Setting a template's `UserServiceFlags` (believed to be 0) to stop per-user instances is unverified. Only "disable the template" is sourced ([MS-VDI]).
- **ACLs.** Whether `Communications\ConfigureChatAutoInstall` is TrustedInstaller-protected is not confirmed. Use backup/restore semantics anyway.
- **Environment limits that affected verification** (for the coordinator):
  - WebFetch failed with DNS errors for learn.microsoft.com and techcommunity.microsoft.com. Allow those hosts in the session network to verify the items above.
  - raw.githubusercontent.com works for MicrosoftDocs/windowsserverdocs and MicrosoftDocs/SupportArticles-docs.
  - MicrosoftDocs/windows-itpro-docs (add_repo: not found / no access) and the windows-powershell-docs DISM cmdlet pages returned 404 under the paths tried.
  - The Winhance clone is blobless; source files can be read with `git show HEAD:<path>`.
  - No user memory was used in this research.
