# Post-installation automation and domain join for customized Windows deployments

Scope: Windows 10 22H2, Windows 11 (23H2 to 25H2), Windows Server 2022 and 2025. Research date 2026-12-21. Written for NTLike (C# .NET 10, WPF + CLI). NTLike drives dism.exe/reg.exe, generates unattend.xml and post-setup scripts, and integrates with FOG Project and WDS.

**Method and limits**
- The proxy blocked learn.microsoft.com, support.microsoft.com and docs.fogproject.org. Microsoft content therefore comes from two places:
  - The MicrosoftDocs GitHub source repos, cloned locally (Appendix A).
  - Search-engine snippets, where no repo was reachable. Two repos could not be reached:
    - MicrosoftDocs/commercialization-public, which holds the `windows-hardware/manufacture` and `customize/desktop/unattend` pages.
    - MicrosoftDocs/windows-powershell-docs, which holds the Appx, DISM, DnsClient, NetTCPIP and ScheduledTasks cmdlets.
- Facts that rest only on a snippet are tagged **(snippet)** and are rated M at most, unless something else corroborates them.
- Citation format: `[REPO] path:line`. Confidence: **H** high, **M** medium, **L** low.
- Nothing was tested on a live Windows machine.

**Repository abbreviations** (full paths and commits are in Appendix A)
`[FA]` fog-agent (the new FOG Agent) · `[FC]` legacy fog-client · `[FS]` fogproject (the FOG server) · `[FOS]` FOG OS · `[UG]` cschneegans/unattend-generator · `[SUP]` MicrosoftDocs/SupportArticles-docs (paths under `support/`) · `[WSD]` MicrosoftDocs/windowsserverdocs · `[SDK]` MicrosoftDocs/sdk-api (paths under `sdk-api-src/content/`) · `[PSD]` MicrosoftDocs/PowerShell-Docs (paths under `reference/`) · `[WDD]` MicrosoftDocs/windows-dev-docs · `[WG]` microsoft/winget-cli · `[W32]` MicrosoftDocs/win32 (paths under `desktop-src/`) · `[PSADT]` PSAppDeployToolkit · `[CHOCO]` chocolatey/docs · `[IOT]` MicrosoftDocs/windows-iot-public · `[RAW]` files downloaded from raw.githubusercontent.com.

---

## 0. Key facts for implementers

1. **Location and logging (H).** `SetupComplete.cmd` lives at `%WINDIR%\Setup\Scripts\SetupComplete.cmd`. windeploy.exe runs it as LocalSystem after OOBE and logs to `%WINDIR%\Panther\UnattendGC\setupact.log`.
   - Sources: `[SUP] mem/configmgr/os-deployment/osd-task-sequence-fails-error-80070005.md:62`, `os-deployment-task-sequence-not-continue.md:21-33`.
2. **Skipped with an OEM key (H).** SetupComplete.cmd does not run when an OEM product key is used on a client edition that isn't Enterprise. The log line is `[windeploy.exe] OEM license detected, will not run SetupComplete.cmd`.
   - Workaround: put a KMS client setup key (GVLK) in the image or unattend, and apply the OEM key afterwards.
   - Source: `[SUP] mem/configmgr/os-deployment/os-deployment-task-sequence-not-continue.md:23,39-59`.
3. **Exit code and reboots (M, snippet).** Setup does not check the exit code. You cannot reboot inside SetupComplete.cmd and resume it. Domain GPOs are not applied until it finishes.
4. **No UI (H).** On Windows 10 and later, programs started from SetupComplete.cmd are hidden until the first restart after it runs. Everything must therefore be fully silent.
   - Source: `[SUP] mem/configmgr/os-deployment/computer-hangs-task-sequence-debug-mode.md:23-27`.
5. **ImageState location and a likely fog-agent defect.**
   - Microsoft documents ImageState at `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State`, value `ImageState`, with the same state also in `%WINDIR%\Setup\State\State.ini` (snippet of "Windows Setup States", H).
   - The new FOG Agent instead reads `HKLM\SYSTEM\Setup\State` and treats a missing key as "setup finished" (`[FA] cmd/fog-agent/setupstate_windows.go:11-16`, `cmd/fog-agent/setupstate.go:22-24`).
   - This is **likely a defect**: the paths differ (H), but whether the agent misbehaves is not verified on a live machine (M).
   - Until it is verified, NTLike should keep the agent service disabled across Sysprep and start it from SetupComplete.cmd.
6. **winget as SYSTEM (H).** The "WinGet CLI is not supported in the system context". As SYSTEM, use the `Microsoft.WinGet.Client` PowerShell module for machine-wide packages, or move winget into a user-context task.
   - Source: `[WDD] hub/package-manager/winget/troubleshooting.md:101`.
7. **MSI success codes (H).** `0`, `1641` and `3010` mean success. `1618` means another install is running (wait and retry). `1603` is a fatal error. Always pass `/norestart`: without it, msiexec "restarts the computer whenever necessary without displaying any prompt".
   - Sources: `[W32] Msi/error-codes.md:16,27,41,64,78`, `Msi/standard-installer-command-line-options.md:35`.
8. **Invoke-WebRequest prompt (H).** Since the 2025-12-09 update for CVE-2025-54100, Windows PowerShell 5.1 shows an interactive confirmation prompt whenever Invoke-WebRequest runs without `-UseBasicParsing`.
   - In SYSTEM scripts, always pass `-UseBasicParsing` and start PowerShell with `-NonInteractive`, which turns prompts into errors instead of hangs.
   - Sources: `[PSD] 5.1/Microsoft.PowerShell.Utility/Invoke-WebRequest.md:40-58`, `5.1/Microsoft.PowerShell.Core/About/about_PowerShell_exe.md:235-240`.
9. **Rename and join in one step (H).** `Add-Computer -NewName` does both; `JoinWithNewName` is set automatically. Since August 2024, `-Server` must be the FQDN of a domain controller.
   - Source: `[PSD] 5.1/Microsoft.PowerShell.Management/Add-Computer.md:368-372,459-461`.
10. **Re-imaged machines (H).** Since the October 2022 hardening, re-joining a re-imaged machine to its existing computer object fails with `0xaac` (2732, NERR_AccountReuseBlockedByPolicy). The only exceptions are:
    - the joining account created the object;
    - the object was created by a member of Domain Admins, Enterprise Admins or built-in Administrators;
    - the object's owner is listed in the GPO "Domain controller: Allow computer account re-use during domain join".

    Re-imaging a known host from FOG is exactly this case.
    - Source: `[SUP] windows-server/active-directory/failure-when-you-use-an-existing-computer-account-to-join-a-domain.md:91-109`.
11. **Offline domain join blob (H for the warning).** The blob from `djoin /provision` contains the machine account password "essentially in the clear".
    - Embed it in unattend at `Microsoft-Windows-UnattendedJoin/Identification/Provisioning/AccountData` (specialize pass), or apply it to a mounted image with `djoin /requestodj /loadfile <file> /windowspath <mount>\Windows` (M).
    - Sources: `[SDK] lmjoin/nf-lmjoin-netrequestofflinedomainjoin.md:182`, `lmjoin/nf-lmjoin-netprovisioncomputeraccount.md:319`.
12. **Computer names (H).**
    - At most 15 characters, and not made only of digits.
    - Use only `A-Z a-z 0-9 -`. The first character must be alphanumeric, and the last must not be `-`.
    - The DNS label limit is 63 bytes, but Windows forces the NetBIOS name and the DNS host name to be the same, so 15 is the real limit.
    - Source: `[SUP] windows-server/active-directory/naming-conventions-for-computer-domain-site-ou.md:41-127`.
13. **Answer-file copies (M to H).** Cached copies stay on disk after Setup, for example `%WINDIR%\Panther\unattend.xml` and, on 24H2 (reported), `%WINDIR%\Panther\unattend-original.xml`. Setup masks only the sensitive data of passes it has already processed. Delete these files, and NTLike's own payload in `Setup\Scripts`, at the end of SetupComplete.cmd, which runs after oobeSystem.
    - Sources: snippets of "Windows Setup Automation Overview"; `[UG] modifier/Delete.cs:21-24`.
14. **Encoding (H).** Windows PowerShell 5.1 decodes `.ps1` files that have no BOM as ANSI. Save scripts that contain French text as UTF-8 **with BOM**, and keep `.cmd` files pure ASCII.
    - Source: `[PSD] 5.1/Microsoft.PowerShell.Core/About/about_Character_Encoding.md:68-73`.
15. **Legacy FOG client (H).** The legacy FOG client (service `FOGService`) has no Sysprep or ImageState handling, and it reboots straight after a rename or join. Disable the service before Sysprep and re-enable it in SetupComplete.cmd.
    - Sources: `[FC] MSI/Files.wxs:74`, `Modules/HostnameChanger/Windows/WindowsHostName.cs:176,254`.

---

## 1. SetupComplete.cmd

### 1.1 Facts

| Fact | Source | Conf |
|---|---|---|
| Path `%WINDIR%\Setup\Scripts\SetupComplete.cmd`, "in either the offline OS or the OS WIM image" | `[SUP] mem/configmgr/os-deployment/osd-task-sequence-fails-error-80070005.md:62` | H |
| "Commands in the Setupcomplete.cmd file are executed with local system permission" | snippet of learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup | H (consistent in every version of the page) |
| Timing, current page: "starts immediately after the user sees the desktop". Older TechNet (cc766314): "After Windows is installed but before the logon screen appears". | snippets | M (the two pages contradict each other) |
| windeploy.exe writes its decisions to `%windir%\Panther\UnattendGC\setupact.log` | `[SUP] mem/configmgr/os-deployment/os-deployment-task-sequence-not-continue.md:21-33`; `mem/configmgr/client-management/configmgr-client-left-in-provisioning-mode.md:29` | H |
| Setup does not check exit codes; you "cannot reboot the system and resume running SetupComplete.cmd" | snippet (add-a-custom-script page) | M |
| Domain Group Policy is not applied until SetupComplete.cmd finishes | snippet (same page) | M |
| Programs started from it are hidden until the first restart after it runs | `[SUP] mem/configmgr/os-deployment/computer-hangs-task-sequence-debug-mode.md:23,27` | H |
| ConfigMgr OSD writes its own SetupComplete.cmd. A custom one breaks the task sequence with Access Denied (0x80070005): "custom SetupComplete.cmd files aren't allowed with Configuration Manager OSD task sequences" | `[SUP] mem/configmgr/os-deployment/osd-task-sequence-fails-error-80070005.md:52-68` | H |
| For in-place upgrades the equivalents are setup.exe `/PostOOBE <path>\SetupComplete.cmd` and `/PostRollback <path>\ErrorHandler.cmd`, also usable as `PostOOBE=` and `PostRollback=` in SetupConfig.ini | `[SUP] windows-client/setup-upgrade-and-drivers/error-0x800f0818-during-upgrade-to-windows-11.md:49,76-77` | H |
| Installing drivers from SetupComplete.cmd "is advised against", because it delays the first desktop | `[SUP] windows-client/setup-upgrade-and-drivers/limitations-dollar-sign-winpedriver-dollar-sign.md:152` | H |
| ErrorHandler.cmd: "If Windows Setup encounters a fatal error and is prevented from completing the installation, Windows Setup searches for ... %WINDIR%\Setup\Scripts\ErrorHandler.cmd" | snippet (add-a-custom-script page) | M |
| Time limit | No documented limit found | L (unverified) |

### 1.2 When it does not run: OEM product key

Verbatim log lines in `%windir%\panther\unattendGC\Setupact.log` (`[SUP] mem/configmgr/os-deployment/os-deployment-task-sequence-not-continue.md:21-33`, ms.date 03/30/2026, H):

```text
[windeploy.exe] OEM license detected, will not run SetupComplete.cmd
```

In-place upgrade variant:

```text
[windeploy.exe] Client OS detected: 1
[windeploy.exe] OEM Licensing detected: 1
[windeploy.exe] EnterpriseS or Enterprise or EnterpriseSN or EnterpriseN edition detected: 0
[windeploy.exe] Client OS edition and OEM license detected and no enterprise edition detected, will not run SetupComplete.cmd
[windeploy.exe] Not allowed to run the Setupcomplete.cmd, will not run SetupComplete.cmd
```

- **Microsoft's statements.**
  - The article (lines 39 and 43) says: "When an OEM product key is used, **Setupcomplete.cmd** is disabled. This behavior occurs in all currently supported versions of Windows", and quotes: "**Oobe.cmd** and **Setupcomplete.cmd** are disabled if an OEM product key is used. This is to ensure that end-users reach **Start** as quickly as possible." (H)
  - The current add-a-custom-script page says (snippet, M): "This setting is disabled when using OEM product keys, except on Enterprise editions and Windows Server operating systems."
- **Fix.** Specify the KMS client setup key wherever the OEM key would go. Apply the OEM key later with `changepk.exe` or `slmgr.vbs`. Read the firmware key with `Get-CIMInstance SoftwareLicensingService | Select -ExpandProperty OA3xOriginalProductKey` (lines 49-59, H).
- **Firmware-embedded OEM keys.** Setup can also pick the key up from firmware. The setup log then shows `MOUPG ProductKey: Product key found in Digital Marker.` followed by `MOUPG ProductKey: Product InstallChannel = OEM` (lines 74-89, H).
  - That sample comes from the setup.exe/upgrade path (`$WINDOWS.~BT`).
  - **Unverified:** whether an image applied by FOG or DISM on hardware with a firmware OEM key also triggers the `OEM license detected` skip.
- **NTLike rules.**
  - Warn when the preset's product key isn't a GVLK and the edition is a client edition other than Enterprise.
  - After deployment, check setupact.log for `will not run SetupComplete.cmd` rather than assuming the script ran (see 1.6).

### 1.3 Reboots, exit codes and long installs

- **Never reboot from SetupComplete.cmd** (no `shutdown -r`, and no installer allowed to reboot on its own). Pass the no-reboot switch to every installer: MSI `/norestart`, Inno `/NORESTART`, Burn `/norestart`; see section 3. Record 3010 and 1641, and reboot later from a task (see 2.4).
  - Whether a delayed `shutdown /r /t N` started in the last line of SetupComplete.cmd is safe is **unverified**.
- **Exit codes.** Setup ignores the script's exit code (M), so NTLike must write its own result file and log.
- **Duration.** No documented timeout (L). ConfigMgr and MDT run long task sequences from this hook, which suggests none is enforced, but this is not verified. Keep the first stage short anyway: the user sees the logon screen or desktop late (`[SUP] ...limitations-dollar-sign-winpedriver-dollar-sign.md:152`).

### 1.4 Re-deployments (FOG), Sysprep and WDS

- **Sysprep.** `sysprep /generalize /oobe` leaves the image at `IMAGE_STATE_GENERALIZE_RESEAL_TO_OOBE`. Each deployment then runs specialize and oobeSystem again, and SetupComplete.cmd runs again if it is still in `%WINDIR%\Setup\Scripts`.
  - Evidence: inferred from the documented state machine (snippets of "Windows Setup States") and from ConfigMgr and MDT relying on the hook after every image apply. No explicit Microsoft sentence was found (M).
- **Images captured "as is"** (no Sysprep; FOG supports this, `[FA] docs/install-windows.md:163`) go through no OOBE, so SetupComplete.cmd **does not run** on deployment (M, inference).
- **Self-deleting scripts.** If SetupComplete.cmd deletes itself or its payload (recommended for secrets), a machine that was deployed and then re-captured no longer carries the hook. NTLike should re-inject it into the mounted image, not rely on it surviving.
- **WDS.** The WDS client unattend file covers the WinPE phase; the image unattend is processed by Setup as for media. Under that assumption SetupComplete.cmd behaves as with media (L, not researched in depth).

### 1.5 An existing SetupComplete.cmd (OEM, MDT, ConfigMgr)

- Windows runs exactly one file, `%WINDIR%\Setup\Scripts\SetupComplete.cmd` (H).
- **ConfigMgr OSD:** do not inject one at all (see 1.1, H).
- **Other images (OEM, MDT, custom).** Design recommendation, not a Microsoft statement:
  - At injection time, rename the existing file to `SetupComplete.original.cmd`.
  - Have NTLike's script `call` it first, as in the template in 1.7.
  - Record in the image manifest that the file was chained.

### 1.6 Post-deployment checks NTLike can run

```cmd
reg query HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State /v ImageState
```

- This `reg query` form comes from the snippet of "Windows Setup States". Values listed there:
  - `IMAGE_STATE_COMPLETE` ("The image has successfully been installed")
  - `IMAGE_STATE_UNDEPLOYABLE`
  - `IMAGE_STATE_GENERALIZE_RESEAL_TO_OOBE`
  - `IMAGE_STATE_SPECIALIZE_RESEAL_TO_OOBE`
  - `IMAGE_STATE_GENERALIZE_RESEAL_TO_AUDIT`
  - `IMAGE_STATE_SPECIALIZE_RESEAL_TO_AUDIT`
- Rating: M for the full list, H for COMPLETE and SPECIALIZE_RESEAL_TO_OOBE.
- Windows' own join code logs `NetpProvGetWindowsImageState: IMAGE_STATE_COMPLETE.` in netsetup.log (`[SUP] windows-server/active-directory/domain-join-log-analysis.md:206`, H).

```powershell
# Did windeploy run or skip SetupComplete.cmd?
Select-String -LiteralPath "$env:SystemRoot\Panther\UnattendGC\setupact.log" -Pattern 'SetupComplete' |
    Select-Object -Last 20 -ExpandProperty Line
```

### 1.7 Template: SetupComplete.cmd (ASCII only)

```bat
@echo off
rem NTLike SetupComplete.cmd -- keep this file pure ASCII.
rem Runs as LocalSystem after OOBE, without UI. Setup ignores the exit code. Never reboot here.
setlocal EnableExtensions
set "NTL_DIR=%SystemRoot%\Setup\Scripts"
set "NTL_LOGDIR=%ProgramData%\NTLike\Logs"
if not exist "%NTL_LOGDIR%" mkdir "%NTL_LOGDIR%"
set "NTL_LOG=%NTL_LOGDIR%\SetupComplete.log"
echo [%DATE% %TIME%] SetupComplete start>>"%NTL_LOG%"

rem 1. Chain a pre-existing OEM/MDT script that NTLike renamed when it injected this one.
if exist "%NTL_DIR%\SetupComplete.original.cmd" (
  echo [%DATE% %TIME%] call SetupComplete.original.cmd>>"%NTL_LOG%"
  call "%NTL_DIR%\SetupComplete.original.cmd" >>"%NTL_LOG%" 2>&1
)

rem 2. Main work: 64-bit Windows PowerShell 5.1. Sysnative exists only for a 32-bit parent.
set "NTL_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "NTL_PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
"%NTL_PS%" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%NTL_DIR%\PostSetup.ps1"
echo [%DATE% %TIME%] PostSetup.ps1 exit %ERRORLEVEL%>>"%NTL_LOG%"

rem 3. FOG agent / legacy client: started only now (see section 8).
rem sc.exe config fog-agent start= auto & sc.exe start fog-agent
rem sc.exe config FOGService start= auto & sc.exe start FOGService

exit /b 0
```

Notes:
- `-File` must be the last powershell.exe parameter. Everything after it is passed to the script as literal strings, and cmd expands `%VAR%` first (`[PSD] 5.1/Microsoft.PowerShell.Core/About/about_PowerShell_exe.md:57-80`, H).
- With `-File`, the process exit code equals the script's `exit N`; a script-terminating error gives `1` (same file, `:98-110`, H).
- `-ExecutionPolicy Bypass` only sets the process scope through `$Env:PSExecutionPolicyPreference`. It does not override a Group Policy setting. That is harmless here, since domain GPOs are not applied yet, but it matters for later stages (`[PSD] 5.1/Microsoft.PowerShell.Core/About/about_Execution_Policies.md:123-135,270-276`, about_PowerShell_exe.md:211-216, H).
- `Sysnative` works only from 32-bit processes; "64-bit applications cannot use the Sysnative alias" (`[W32] WinProg64/file-system-redirector.md:58`, H). The `if exist` test therefore picks the right binary from either bitness.
- The `sc.exe ... start= auto` syntax (the space after `=` is required) is standard but was not re-verified here (M).

### 1.8 Template: PostSetup.ps1 skeleton (Windows PowerShell 5.1)

```powershell
#Requires -Version 5.1
# Save as UTF-8 WITH BOM if the file contains any non-ASCII (for example French) text.
$ErrorActionPreference = 'Stop'
$ProgressPreference    = 'SilentlyContinue'   # as in Microsoft's own bootstrap snippet ([WDD] hub/package-manager/winget/index.md:37)
$logDir = Join-Path $env:ProgramData 'NTLike\Logs'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
# Always give -Path: the default is $HOME\Documents, which for SYSTEM is the systemprofile folder.
Start-Transcript -Path (Join-Path $logDir ('PostSetup-{0:yyyyMMdd-HHmmss}.log' -f (Get-Date))) -Force | Out-Null
$exitCode = 0
try {
    # TLS 1.2 for Windows PowerShell 5.1 (.NET Framework). PS 7 ignores ServicePointManager; 5.1 honours it.
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    # 1. naming (section 5)  2. software (section 3)  3. domain join (section 4)  4. cleanup (section 6)
}
catch {
    Write-Output ('FATAL: {0}' -f $_.Exception.Message)   # never print secrets: the transcript captures output
    $exitCode = 1
}
finally {
    Stop-Transcript | Out-Null
}
exit $exitCode
```

- Start-Transcript defaults to `$HOME\Documents` (`[PSD] 5.1/Microsoft.PowerShell.Host/Start-Transcript.md:44-48`, H).
- It writes UTF-8 with BOM (`[PSD] 5.1/Microsoft.PowerShell.Core/About/about_Character_Encoding.md:121`, H). With `-Append` to a file that has no BOM, it falls back to ASCII (Start-Transcript.md:56-58, H).
- In 5.1, `Write-Information` output does not reach the transcript when `$InformationPreference` is `Continue` (Start-Transcript.md:302-307, H).
- The SYSTEM `$HOME` path (`C:\Windows\System32\config\systemprofile`) was not verified here (M).
- `System.Net.ServicePointManager settings are no longer honored` in PS 7 (`[PSD] docs-conceptual/whats-new/differences-from-windows-powershell.md`, "Changes to Web Cmdlets", from line 1011, H). 5.1 honours them.

---

## 2. Choosing the hook: SetupComplete, FirstLogonCommands, RunOnce, Active Setup, scheduled tasks

### 2.1 Comparison

| Mechanism | Configured in | Runs as | When | Needs a user logon | Key caveats | Sources / conf |
|---|---|---|---|---|---|---|
| specialize `RunSynchronous` | unattend `Microsoft-Windows-Deployment` (pass specialize) | SYSTEM | During specialize, before OOBE | No | Network often not ready; no reboot | `[UG] Main.cs:58-125` (pass and component mapping) H; account M (not verified here) |
| SetupComplete.cmd | `%WINDIR%\Setup\Scripts` | SYSTEM | After OOBE (see 1.1) | No | Skipped with an OEM key; no UI; no reboot | section 1 |
| FirstLogonCommands / `SynchronousCommand` | unattend `Microsoft-Windows-Shell-Setup` (pass oobeSystem) | The user who logs on first | "the first time a user logs on to the computer. These commands run only once." | **Yes** (unattended flows need AutoLogon) | "not supported in Windows 10 in S mode". With the default `RequiresUserInput`=false, the desktop waits until the command finishes or up to two minutes. | snippets of microsoft-windows-shell-setup-firstlogoncommands* pages, M. Elevation for an administrator user: not verified (L) |
| HKLM `...\RunOnce` | registry | The logging-on user | Next logon | Yes | "only executes when members of the Administrators group log on after the reboot"; value deleted before it runs (prefix `!` defers deletion); prefix `*` also runs it in Safe Mode; command line at most 260 chars; order indeterminate | `[W32] SetupApi/run-and-runonce-registry-keys.md:13-32` H |
| HKCU `RunOnce` (seeded into `HKU\DefaultUser` by loading `C:\Users\Default\NTUSER.DAT`) | Default User hive | Each new user | That user's first logon | Yes | KB2021405 states RunOnce **and** RunOnceEx (HKLM and HKCU) "may not execute" for Standard Users, "This is by design". This conflicts with the win32 page, which restricts only HKLM. | `[UG] modifier/UserOnce.cs:18` (technique) H; `[SUP] windows-client/shell-experience/standard-user-cannot-run-commnad-via-runonce.md:24-39` H; conflict flagged |
| Active Setup | `HKLM\SOFTWARE\Microsoft\Active Setup\Installed Components\<id>` | The user, not elevated | At each logon, **before the desktop**, synchronously (blocks logon, no timeout) | Yes | Runs once per user per Version | `[PSADT] .../Set-ADTActiveSetup.ps1:16-18,43,489-520` H; timing from helgeklein.com/blog/active-setup-explained (snippet) M |
| Scheduled task, AtStartup, SYSTEM | Task Scheduler | SYSTEM | Every boot (task deletes itself or checks a marker) | No | Survives reboots, so it can run stage 2 after a reboot; supports retries | M (cmdlets not verified here; see 2.4) |
| Scheduled task, AtLogOn, as the user | Task Scheduler | The user (Limited or Highest) | At logon, asynchronous | Yes | Right place for user-scope winget and per-user settings | M |

Windows 11 and Server notes:
- FirstLogonCommands, RunOnce and Active Setup never run on a FOG-imaged machine that nobody logs on to. Machine-level work belongs in SetupComplete.cmd or a SYSTEM startup task.
- AutoLogon (Shell-Setup `AutoLogon` with `LogonCount`) puts a password into the cached answer file (section 6). The element names were not re-verified in this session (M).
- winget is not registered for a user until that user's first logon (section 3.4). FirstLogonCommands therefore run before winget is reliably available.

### 2.2 RunOnce (code)

```cmd
reg.exe add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce" /v "!NTLikeStage2" /t REG_SZ /d "C:\ProgramData\NTLike\Stage2.cmd" /f
```

With the `!` prefix the value is deleted only after the command has run. Without it, "if the RunOnce operation fails, the associated program will not be asked to run the next time you start the computer" (`[W32] SetupApi/run-and-runonce-registry-keys.md:26`, H).

### 2.3 Active Setup (registry layout and code)

```text
HKLM\SOFTWARE\Microsoft\Active Setup\Installed Components\<KeyName>
    (Default)    REG_SZ          <description>
    Version      REG_SZ          1,0,0,1        <- commas; no run of more than 8 digits without a separator
    StubPath     REG_EXPAND_SZ   <command line run in the user's context>
    IsInstalled  REG_DWORD       1
    Locale       REG_SZ          (optional)
HKCU\Software\Microsoft\Active Setup\Installed Components\<KeyName>   <- per-user copy; StubPath runs when HKLM Version > HKCU Version
32-bit view: HKLM\SOFTWARE\Wow6432Node\Microsoft\Active Setup\Installed Components\<KeyName>
```

Sources: `[PSADT] modules/PSAppDeployToolkit/Public/Set-ADTActiveSetup.ps1:16` ("gets replicated to the HKCU hive when a user logs in"), `:18` ("If the "Version" value ... in HKLM is higher than the version value in HKCU, the file referenced in "StubPath" is executed"), `:43` (the 8-digit limitation), `:489-500` (the values written), `:514-520` (the Wow6432Node and HKCU paths). H.

```powershell
$k = 'HKLM:\SOFTWARE\Microsoft\Active Setup\Installed Components\NTLike-UserSetup'
New-Item -Path $k -Force | Out-Null
Set-ItemProperty -LiteralPath $k -Name '(Default)' -Value 'NTLike per-user setup'
Set-ItemProperty -LiteralPath $k -Name 'Version'   -Value '1,0,0,1'
New-ItemProperty -LiteralPath $k -Name 'StubPath' -PropertyType ExpandString -Force -Value `
  '"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "%ProgramData%\NTLike\UserSetup.ps1"' | Out-Null
New-ItemProperty -LiteralPath $k -Name 'IsInstalled' -PropertyType DWord -Value 1 -Force | Out-Null
```

Keep StubPath work short, because it blocks logon. To re-run it for every user, raise `Version`.

### 2.4 Scheduled tasks (code; cmdlet parameters not verified in this session, M)

```powershell
$a = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
       -Argument '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "C:\ProgramData\NTLike\Stage2.ps1"'
$t = New-ScheduledTaskTrigger -AtStartup
$p = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 2)
Register-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Stage2' -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null
# Stage2.ps1 ends with: Unregister-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Stage2' -Confirm:$false
```

For a user-context logon task (user-scope winget, HKCU settings), use `New-ScheduledTaskTrigger -AtLogOn` with `New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545' -RunLevel Limited` (BUILTIN\Users). M: not verified here.

---

## 3. Silent installs as SYSTEM

### 3.1 Windows Installer (MSI)

```cmd
msiexec.exe /i "C:\ProgramData\NTLike\Packages\app.msi" /qn /norestart /l*v "C:\ProgramData\NTLike\Logs\app.msi.log"
```

- **Logging.** `/L[i|w|e|a|r|u|c|m|o|p|v|x|+|!|*] <logfile>`: "The path to the logfile location must already exist." Default flags are `iwearmo`; `*` means everything except v and x; use `/l*vx` for everything (`[W32] Msi/command-line-options.md:59`, H).
- `/quiet` and `/qn`: "If no reboot option is specified, the installer restarts the computer whenever necessary without displaying any prompt" (`[W32] Msi/standard-installer-command-line-options.md:31-35`, H).
- `/norestart` equals `REBOOT=ReallySuppress` (same file, `:61-65`, H).

| Code | Name | Meaning / action | Source (`[W32] Msi/error-codes.md`) |
|---|---|---|---|
| 0 | ERROR_SUCCESS | success | :20 |
| 1641 | ERROR_SUCCESS_REBOOT_INITIATED | success; the installer started a restart (should not happen with /norestart) | :64 |
| 3010 | ERROR_SUCCESS_REBOOT_REQUIRED | success; schedule a reboot | :78 |
| 1618 | ERROR_INSTALL_ALREADY_RUNNING | `_MSIExecute` mutex held; wait and retry | :41 |
| 1603 | ERROR_INSTALL_FAILURE | "A fatal error occurred during installation."; read the verbose log | :27 |
| 1602 | ERROR_INSTALL_USEREXIT | cancelled | :26 |
| 1605 | ERROR_UNKNOWN_PRODUCT | product not installed (uninstall) | :29 |
| 1619 | ERROR_INSTALL_PACKAGE_OPEN_FAILED | path or file problem (`[FA] README.md:75-76`: a `.\` prefix makes msiexec exit 1619) | :42 |
| 1625 | ERROR_INSTALL_PACKAGE_REJECTED | forbidden by policy | :48 |
| 1633 | ERROR_INSTALL_PLATFORM_UNSUPPORTED | wrong architecture | :56 |
| 1638 | ERROR_PRODUCT_VERSION | another version installed | :61 |

"ERROR_SUCCESS, ERROR_SUCCESS_REBOOT_INITIATED, and ERROR_SUCCESS_REBOOT_REQUIRED indicate success" (`:16`). All rows H.

```powershell
function Invoke-NtlProcess {
    param([string]$FilePath, [string]$Arguments, [int[]]$RetryOn = @(1618), [int]$MaxWaitMinutes = 30)
    $deadline = (Get-Date).AddMinutes($MaxWaitMinutes)
    while ($true) {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $FilePath; $psi.Arguments = $Arguments
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $proc = [System.Diagnostics.Process]::Start($psi)
        $proc.WaitForExit()                      # waits for this process only, not for its descendants
        $code = $proc.ExitCode
        if (($RetryOn -notcontains $code) -or ((Get-Date) -ge $deadline)) { return $code }
        Start-Sleep -Seconds 30
    }
}
$rc = Invoke-NtlProcess "$env:SystemRoot\System32\msiexec.exe" '/i "C:\ProgramData\NTLike\Packages\app.msi" /qn /norestart /l*v "C:\ProgramData\NTLike\Logs\app.msi.log"'
$ok = @(0, 1641, 3010) -contains $rc
$rebootNeeded = @(1641, 3010) -contains $rc
```

### 3.2 EXE installer families

| Family | Silent | Log | No reboot | Exit codes | Notes | Source / conf |
|---|---|---|---|---|---|---|
| **Inno Setup** | `/VERYSILENT /SUPPRESSMSGBOXES /SP-` | `/LOG` (to %TEMP%) or `/LOG="file"` | `/NORESTART`; add `/RESTARTEXITCODE=3010` to surface "restart needed" (otherwise 0 is returned) | 0 success · 1 init failed · 2 cancelled before install · 3 fatal before the next phase · 4 fatal during install · 5 cancelled or Abort · 6 killed by debugger · 7 "Preparing to Install" cannot proceed · 8 as 7, but a restart is needed | "If it's very silent it will reboot without asking" unless `/NORESTART`. Also `/ALLUSERS`, `/CURRENTUSER`, `/DIR="x:\dir"`, `/TASKS=`, `/COMPONENTS=`, `/CLOSEAPPLICATIONS`, `/FORCECLOSEAPPLICATIONS`, `/NOCLOSEAPPLICATIONS`, `/LOADINF=` | `[RAW] inno-isetup.xml:4617-4703,4756-4793` (switches), `:4688-4690` (RESTARTEXITCODE), `:4835-4912` (codes) H |
| **NSIS** | `/S` ("case sensitive") | none standard | none standard | defined by each installer | `/D=C:\Program Files\App` must be the **last** parameter, without quotes even with spaces, and an absolute path. Uninstaller: `uninst.exe /S _?=C:\Program Files\App`, which waits because it doesn't copy itself to %TEMP% | `[RAW] nsis-usage.but:84-113`, `nsis-silent.but:13` H |
| **InstallShield** (Basic MSI / InstallScript MSI) | `setup.exe /s /v"/qn"` (`/v` passes arguments to msiexec) | through `/v`, e.g. `/v"/qn /l*v \"C:\log.txt\""` | through `/v`: `REBOOT=ReallySuppress` or `/norestart` | inner MSI codes (L) | InstallScript projects: `/r` records `setup.iss`, `/s /f1"C:\path\setup.iss"` replays it | docs.revenera.com/installshield/helplibrary/IHelpSetup_EXECmdLine.htm (snippet) M for `/s /v"/qn"`; L for `/r`, `/f1`, nested quoting |
| **WiX Burn** bundle | `/quiet` (also `-q`, `-s`, `-silent`) or `/passive` | `/log file` (also `-l`, `-xlog`) | `/norestart` (WixStdBA) | not documented in the sources read (L) | `/layout <dir>`, `/uninstall`, `/repair`, `/modify`, `-package`/`-update`, `-noaupause`, `-keepaupaused`, `-disablesystemrestore`, `-peruser`, `-permachine` | `[RAW] wix-core.cpp:1386-1497`; `wix-theme.wxl:16` HelpText ("/norestart - suppress any attempts to restart ... /log log.txt - logs to a specific file. By default a log file is created in %TEMP%.") H |
| **Squirrel.Windows** (classic) | `--silent`, or any argument that contains `-s` | not checked | n/a | When UAC-elevated, Setup.exe relaunches itself unelevated through Explorer and returns **0** at once | Installs per user to `%LocalAppData%\<App>`. As SYSTEM this most likely ends as a silent no-op that reports success (M, inferred from code). Use the Releasify MSI instead: it installs the app at each user's next login | `[RAW] squirrel-winmain.cpp:77-121`, `squirrel-install-process.md:18`, `squirrel-machine-wide.md:7` H for the code |

The Squirrel and WiX facts apply to these specific upstream versions. Velopack and Clowd.Squirrel forks were not checked.

### 3.3 MSIX / Appx provisioning (online)

```powershell
Add-AppxProvisionedPackage -Online -PackagePath 'C:\pkg\App.msixbundle' -LicensePath 'C:\pkg\License1.xml' `
    -DependencyPackagePath 'C:\pkg\Microsoft.VCLibs.x64.14.00.Desktop.appx','C:\pkg\Microsoft.UI.Xaml.2.8.appx'
```

- Syntax: `[IOT] windows-iot/iot-enterprise/Deployment/install-winget-windows-iot.md:90-95`; `[WG] doc/troubleshooting/README.md:37` (H).
- `-SkipLicense` and `-Regions` exist (snippet of the DISM cmdlet page; M). `-DependencyPackagePath` takes `String[]` (snippet, M).
- A provisioned package registers for each user at that user's logon: "After the package is provisioned, the users need to log into their Windows account to get the package registered" (`[WG] doc/troubleshooting/README.md:39`, H). SYSTEM never gets a registration.
- The DISM CLI equivalent (`DISM /Online /Add-ProvisionedAppxPackage ...`) was not verified in this session (L).

### 3.4 winget during post-setup (state at December 2026)

Facts:
- **Unsupported as SYSTEM (H).** "As packages can be registered for any user except NT AUTHORITY\SYSTEM ... the WinGet CLI is not supported in the system context. The Microsoft.WinGet.Client PowerShell module can be used in the system context with applications that are installed machine wide." (`[WDD] hub/package-manager/winget/troubleshooting.md:101`)
- **Needs a first user logon (H).** "WinGet will not be available until you have logged into Windows as a user for the first time, triggering Microsoft Store to register the Windows Package Manager as part of an asynchronous process". The manual trigger is `Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe` (`[WDD] hub/package-manager/winget/index.md:17`).
- **Platforms (H).** Supported on "Windows 10, Windows 11, and Windows Server 2025". On Server 2025, App Installer arrives "via Updates" (`index.md:10,14`). Server 2022 is not listed, so treat it as unsupported (M).
- **Dependencies (H).** Microsoft.VCLibs.x64/arm64.14.00.Desktop and Microsoft.UI.Xaml.2.8. "Without the VCLibs and UI Xaml dependencies installed, the WinGet installer fails (without any error/warning messages)" (`[IOT] .../install-winget-windows-iot.md:29-78`).
- **Logs** are per user, at `%LOCALAPPDATA%\Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState\DiagOutputDir` (`[WDD] .../troubleshooting.md:27`, H).
- **How fog-agent runs winget as SYSTEM anyway** (a working field implementation, outside Microsoft support):
  - Root folder: `%ProgramW6432%`, falling back to `%ProgramFiles%` (`[FA] internal/provider/software/winget.go:60-61,152`).
  - Glob: `WindowsApps\Microsoft.DesktopAppInstaller_*__8wekyb3d8bbwe\winget.exe`, then pick the highest folder version (`:68-73,153-154`). The folder moves when winget updates, so it globs again on every call (`:143-145`). Test fixtures cover `..._1.9.25200.0_x64__8wekyb3d8bbwe\winget.exe` and `..._1.2.10691.0_arm64__8wekyb3d8bbwe\winget.exe` (`[FA] internal/provider/software/winget_test.go:24-26`).
  - Working directory is the winget folder: "winget as SYSTEM loads its DLLs from there, so every command runs in it" (`winget.go:133-142`).
  - The msstore source is refused: "winget cannot use the msstore source from the service" (`:51-53`).
  - Arguments (`:231`):

```text
install --id <Id> --exact --source winget --scope machine --silent --accept-package-agreements --accept-source-agreements --disable-interactivity
```

winget exit codes worth handling (`[WG] doc/windows/package-manager/winget/returnCodes.md`, ms.date 05/13/2026, H):

| Hex | Decimal | Symbol | Line |
|---|---|---|---|
| 0x8A150002 | -1978335230 | INVALID_CL_ARGUMENTS | 19 |
| 0x8A150008 | -1978335224 | DOWNLOAD_FAILED | 25 |
| 0x8A150010 | -1978335216 | NO_APPLICABLE_INSTALLER | 33 |
| 0x8A150011 | -1978335215 | INSTALLER_HASH_MISMATCH | 34 |
| 0x8A150014 | -1978335212 | NO_APPLICATIONS_FOUND | 37 |
| 0x8A150016 | -1978335210 | MULTIPLE_APPLICATIONS_FOUND | 39 |
| 0x8A150019 | -1978335207 | COMMAND_REQUIRES_ADMIN | 42 |
| 0x8A15002B | -1978335189 | UPDATE_NOT_APPLICABLE ("No applicable update found") | 60 |
| 0x8A15003A | -1978335174 | BLOCKED_BY_POLICY | 75 |
| 0x8A150041 / 0x8A150046 | -1978335167 / -1978335162 | PACKAGE_ / SOURCE_AGREEMENTS_NOT_ACCEPTED | 82, 87 |
| 0x8A150045 | -1978335163 | SOURCE_OPEN_FAILED | 86 |
| 0x8A150049 | -1978335159 | MSI_INSTALL_FAILED | 90 |
| 0x8A150056 | -1978335146 | INSTALLER_PROHIBITS_ELEVATION | 103 |
| 0x8A150061 | -1978335135 | PACKAGE_ALREADY_INSTALLED | 114 |
| 0x8A15006D | -1978335123 | SERVICE_UNAVAILABLE (retry later) | 126 |
| 0x8A150101 | -1978334975 | INSTALL_PACKAGE_IN_USE | 165 |
| 0x8A150102 | -1978334974 | INSTALL_INSTALL_IN_PROGRESS (retry) | 166 |
| 0x8A150107 | -1978334969 | INSTALL_NO_NETWORK (retry) | 171 |
| 0x8A150109 | -1978334967 | INSTALL_REBOOT_REQUIRED_TO_FINISH (success with reboot) | 173 |
| 0x8A15010A | -1978334966 | INSTALL_REBOOT_REQUIRED_FOR_INSTALL | 174 |
| 0x8A15010B | -1978334965 | INSTALL_REBOOT_INITIATED | 175 |
| 0x8A15010D / 0x8A15010E | -1978334963 / -1978334962 | INSTALL_ALREADY_INSTALLED / INSTALL_DOWNGRADE | 177, 178 |
| 0x8A15010F | -1978334961 | INSTALL_BLOCKED_BY_POLICY | 179 |
| 0x8A150110 | -1978334960 | INSTALL_DEPENDENCIES | 180 |

All symbols carry the `APPINSTALLER_CLI_ERROR_` prefix. In .NET, `Process.ExitCode` returns these as negative `Int32` values; convert with `'0x{0:X8}' -f $code`.

**Robust pattern for NTLike (recommendation):**

1. **Stage 1, SetupComplete.cmd as SYSTEM.** Install everything that has a direct MSI or EXE with silent switches (3.1, 3.2). Do not rely on winget here.
2. **Stage 1b, optional, SYSTEM.** Use the `Microsoft.WinGet.Client` module for machine-scope packages (needs network and PSGallery). Repair or provision App Installer first.

```powershell
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Install-PackageProvider -Name NuGet -Force | Out-Null
Install-Module -Name Microsoft.WinGet.Client -Force -Repository PSGallery -Scope AllUsers
Import-Module Microsoft.WinGet.Client
Repair-WinGetPackageManager -AllUsers -Force -Latest          # -AllUsers "must run ... with administrator permissions"
$r = Install-WinGetPackage -Id 'Mozilla.Firefox' -MatchOption Equals -Source winget -Scope SystemOrUnknown -Mode Silent -Force
if (-not $r.Succeeded()) { Write-Output $r.ErrorMessage() }   # Status 'Ok' = success; RebootRequired, InstallerErrorCode
```

   - Sources:
     - Bootstrap lines: `[WDD] hub/package-manager/winget/index.md:39-46`.
     - Repair-WinGetPackageManager syntax (`[-AllUsers] [-Force] [-Version|-Latest] [-IncludePreRelease]`) and the admin requirement: `[WG] src/PowerShell/Help/Microsoft.WinGet.Client/Repair-WinGetPackageManager.md:20-27,69-72`.
     - Install-WinGetPackage syntax and values (Mode `Default|Silent|Interactive`; Scope `Any|User|System|UserOrUnknown|SystemOrUnknown`; MatchOption `Equals|EqualsCaseInsensitive|StartsWithCaseInsensitive|ContainsCaseInsensitive`; `-Id` is a "case-insensitive full text match"): `[WG] .../Install-WinGetPackage.md:20-35,211,318,338,453`.
     - Result object (`Id, Name, Source, CorrelationData, InstallerErrorCode (uint), ExtendedErrorCode (Exception), RebootRequired, Status`; `Succeeded()` means `Status == Ok`; `ErrorMessage()`): `[WG] src/PowerShell/Microsoft.WinGet.Client.Engine/PSObjects/PSInstallResult.cs:35-136`.
     - All H.
   - That `Repair-WinGetPackageManager -AllUsers` succeeds when run as SYSTEM during SetupComplete is **unverified** (L).
3. **Stage 2, user context.** Register an AtLogOn task for BUILTIN\Users (2.4). It runs `Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe`, then `winget install ... --scope user --silent --accept-package-agreements --accept-source-agreements --disable-interactivity`, retrying with back-off on 0x8A15006D, 0x8A150102, 0x8A150107 and 0x8A150008.
   - First-time registration lag after logon has been reported (github.com/microsoft/winget-cli/issues/1793; M).
4. Treat `0`, `0x8A150061`, `0x8A15010D` and `0x8A15002B` as "present". Treat `0x8A150109` as "present, reboot pending".

Community evidence (not Microsoft, M or L):
- Add-AppxPackage registration under SYSTEM fails with 0x80073cf9 (call4cloud.nl/cloudy-with-a-chance-of-winget/).
- winget.exe exits 0xC0000135 (STATUS_DLL_NOT_FOUND, -1073741515) when VCLibs or UI.Xaml are missing or it is started outside its folder. This matches `[FA] winget.go:133-134`.

### 3.5 Chocolatey bootstrap (as SYSTEM)

From `[CHOCO] src/content/docs/en-us/choco/setup.mdx` (H):

```bat
@"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -InputFormat None -ExecutionPolicy Bypass -Command "[System.Net.ServicePointManager]::SecurityProtocol = 3072; iex ((New-Object System.Net.WebClient).DownloadString('https://community.chocolatey.org/install.ps1'))" && SET "PATH=%PATH%;%ALLUSERSPROFILE%\chocolatey\bin"
```

```powershell
Set-ExecutionPolicy Bypass -Scope Process -Force; [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072; iex ((New-Object System.Net.WebClient).DownloadString('https://community.chocolatey.org/install.ps1'))
```

- Sources: lines 50 and 63; line 123 has the `iwr https://community.chocolatey.org/install.ps1 -UseBasicParsing | iex` variant.
- **Requirements.** Chocolatey CLI v2 needs .NET Framework 4.8, and the script tries to install it (`:18-19`). TLS 1.2 needs .NET 4.5 or later to set explicitly, and .NET 4.7 or later plus an OS SystemDefault for it to be the default (`:25,79-80`).
- **Configuration.** Offline and internal installs use `$env:ChocolateyInstall` and `$env:chocolateyProxyLocation` (`:180,202`).
- **After install,** add `%ALLUSERSPROFILE%\chocolatey\bin` to `$env:Path` in the running session.
- The FOG Agent can bootstrap Chocolatey itself from `FOG_SOFTWARE_CHOCO_BOOTSTRAP_URL` (`[FA] docs/install-windows.md:244-249`, H).

### 3.6 Downloads on Windows PowerShell 5.1

```powershell
function Get-NtlFile([string]$Uri, [string]$OutFile, [int]$Tries = 5) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    for ($i = 1; $i -le $Tries; $i++) {
        try {
            Invoke-WebRequest -Uri $Uri -OutFile $OutFile -UseBasicParsing -TimeoutSec 600 -ErrorAction Stop
            return
        } catch {
            if ($i -eq $Tries) { throw }
            Start-Sleep -Seconds ([Math]::Min(300, 15 * [Math]::Pow(2, $i - 1)))
        }
    }
}
```

- **Use `-UseBasicParsing` (H).** It is "required when Internet Explorer is not installed" (Server Core and others). Since the CVE-2025-54100 update it is also the only way to avoid the interactive "Security Warning: Script Execution Risk" prompt.
  - Sources: `[PSD] 5.1/Microsoft.PowerShell.Utility/Invoke-WebRequest.md:40-58,675-679`. Invoke-RestMethod carries the same warning (`[PSD] 5.1/Microsoft.PowerShell.Utility/Invoke-RestMethod.md:40-43`).
- **Not available in 5.1 (H by absence).** `-MaximumRetryCount`, `-RetryIntervalSec`, `-SkipCertificateCheck`, `-SslProtocol`, `-Resume` and `-Form` do not exist in 5.1. The 797-line 5.1 IWR reference doesn't mention them, and `-Resume` and `-Form` are listed as later additions (`[PSD] docs-conceptual/whats-new/differences-from-windows-powershell.md:1038-1040`). Retries must be written by hand, as above.
- **BITS.** The Microsoft BITS docs say LocalSystem jobs "always run" (snippet, M). Community reports show `0x800704DD` (ERROR_NOT_LOGGED_ON) for Start-BitsTransfer from services and non-interactive contexts (L). Prefer Invoke-WebRequest, or `curl.exe` (inbox on current Windows; not verified here, L).

---

## 4. Domain join

### 4.1 Add-Computer (Windows PowerShell 5.1)

Syntax, verbatim from `[PSD] 5.1/Microsoft.PowerShell.Management/Add-Computer.md:20-23` (ms.date 09/25/2024, H):

```text
Add-Computer [-ComputerName <String[]>] [-LocalCredential <PSCredential>]
 [-UnjoinDomainCredential <PSCredential>] -Credential <PSCredential> [-DomainName] <String>
 [-OUPath <String>] [-Server <String>] [-Unsecure] [-Options <JoinOptions>] [-Restart] [-PassThru]
 [-NewName <String>] [-Force] [-WhatIf] [-Confirm] [<CommonParameters>]
```

All points below are H.

- **`-Options` accepted values:** `AccountCreate, Win9XUpgrade, UnsecuredJoin, PasswordPass, DeferSPNSet, JoinWithNewName, JoinReadOnly, InstallInvoke` (`:392`).
  - `JoinWithNewName`: "When you use the **NewName** parameter, this option is set automatically" (`:368-372`).
  - `PasswordPass` is valid only with `UnsecuredJoin`, and the credential "_must_ have a null username" (`:362-366`).
- **`-OUPath`** takes the full DN; its alias is `OU` (`:401-409`).
- **`-Server`:** "Beginning in August 2024, security hardening for domain join requires that you use the FQDN of the domain controller. For example: `DC1.contoso.com`" (`:459-461`). The alias is `DC`.
- **`-Credential`** has the alias `DomainCredential`. `-DomainName` has the aliases `DN` and `Domain`.
- **`-PassThru`** returns `Microsoft.PowerShell.Commands.ComputerChangeInfo` (`:583-585`).
- **Rename and join, one reboot** (Example 10, `:196-209`):
  - Either `Rename-Computer -NewName X -Force` followed by `Add-Computer ... -Options JoinWithNewName,AccountCreate`,
  - or simply `Add-Computer -NewName X`.

  The example "avoids multiple reboots and multiple writes to Active Directory".
- **Pre-staged object with a one-time machine password** (Example 9, `:164-194`):
  - The administrator side runs `New-ADComputer -Name ... -AccountPassword ...`.
  - The client joins with `-Options UnsecuredJoin,PasswordPass` and a PSCredential whose UserName is `$null`.
  - "The predefined password is only used to support the join operation and is replaced as part of normal computer account procedures".
  - This avoids putting any user credential on the machine.
- **`Rename-Computer`:**
  - "A restart is often required" (`[PSD] 5.1/Microsoft.PowerShell.Management/Rename-Computer.md:213`).
  - "Explicit credentials are required to rename a computer that is joined to a domain" (`:87-90`).
  - Its stated name rules allow up to 63 characters (`:159-160`). Ignore that: enforce 15 (section 5).
- **As SYSTEM, with no prompt:** build the PSCredential object yourself. Example 10's `Credential = 'contoso\administrator'` would prompt for a password.

### 4.2 NetJoinDomain flags and netsetup.log

`NetJoinDomain(lpServer, lpDomain, lpMachineAccountOU, lpAccount, lpPassword, fJoinOptions)` lives in netapi32.dll. Points:
- `lpServer` NULL means the local computer.
- The OU must be a full DN.
- `lpAccount` takes `DOMAIN\user` or a UPN. If it is NULL, "the caller's context is used" (`[SDK] lmjoin/nf-lmjoin-netjoindomain.md:60,73,77,81`, H).
- Flag values from the same file, `:99-300` (H):

| Flag | Value | Flag | Value |
|---|---|---|---|
| NETSETUP_JOIN_DOMAIN | 0x00000001 | NETSETUP_JOIN_WITH_NEW_NAME | 0x00000400 |
| NETSETUP_ACCT_CREATE | 0x00000002 | NETSETUP_JOIN_READONLY | 0x00000800 |
| NETSETUP_WIN9X_UPGRADE | 0x00000010 | NETSETUP_AMBIGUOUS_DC | 0x00001000 |
| NETSETUP_DOMAIN_JOIN_IF_JOINED | 0x00000020 | NETSETUP_NO_NETLOGON_CACHE | 0x00002000 |
| NETSETUP_JOIN_UNSECURE | 0x00000040 | NETSETUP_DONT_CONTROL_SERVICES | 0x00004000 |
| NETSETUP_MACHINE_PWD_PASSED | 0x00000080 | NETSETUP_SET_MACHINE_NAME | 0x00008000 |
| NETSETUP_DEFER_SPN_SET | 0x00000100 | NETSETUP_FORCE_SPN_SET | 0x00010000 |
| NETSETUP_JOIN_DC_ACCOUNT | 0x00000200 | NETSETUP_NO_ACCT_REUSE | 0x00020000 |
| | | NETSETUP_IGNORE_UNSUPPORTED_FLAGS | 0x10000000 |

**netsetup.log**
- Location: `%windir%\debug\netsetup.log`, "enabled by default" (`[SUP] windows-server/active-directory/domain-join-log-analysis.md:19`, H).
- Sample decodes:
  - `dwJoinOptions: 0x403` is JOIN_DOMAIN|ACCT_CREATE|JOIN_WITH_NEW_NAME (`[SUP] .../failure-when-you-use-an-existing-computer-account-to-join-a-domain.md:44`).
  - `Options: 0x25` is JOIN_DOMAIN|ACCT_CREATE|DOMAIN_JOIN_IF_JOINED (`domain-join-log-analysis.md:63`).
  - Both decodes are arithmetic, H.
- The log records `lpPassword: (non-null)`, not the password itself (`failure-...:43`, H).

Join error codes (H):

| Hex | Dec | Meaning (as given by the source) | Source |
|---|---|---|---|
| 0x5 | 5 | Access denied | `[FC] Modules/HostnameChanger/Windows/WindowsHostName.cs:90` |
| 0x52E | 1326 | Logon failure: unknown username or bad password | `[FC] ...:93` |
| 0x54B | 1355 | The specified domain either does not exist or could not be contacted (DC location failed) | `[FC] ...:94`; `[SUP] .../active-directory-domain-join-troubleshooting-guidance.md:72` |
| 0x569 | 1385 | Join account lacks "Access this computer from the network" on the DC | `[SUP] ...troubleshooting-guidance.md:66` |
| 0x6BF / 0xC002001C | 1727 | "The remote procedure call failed and did not execute" (a network device drops packets) | `:68` |
| 0x6D9 | 1753 | "There are no more endpoints available from the endpoint mapper" | `:69` |
| 0x8B0 | 2224 | NERR_UserExists, "The account already exists." | `[SUP] failure-...:91` |
| 0xA83 | 2691 | The machine is already joined to the domain | `[FC] ...:97` |
| 0xA8B | 2699 | "An attempt to resolve the DNS name of a DC in the domain being joined has failed" | `[SUP] ...troubleshooting-guidance.md:70` |
| 0xAAC | 2732 | NERR_AccountReuseBlockedByPolicy | `[SUP] failure-...:92` |
| 0x216D | 8557 | Machine-account quota exceeded (default 10), or the right is restricted by "Add workstations to domain" | `[SUP] .../status-code-0x216d-not-joined-domain.md:23,44-54`; troubleshooting-guidance.md:75 |
| 0x232A | 9002 | "the Domain Name System (DNS) name can't be resolved" | troubleshooting-guidance.md:73 |
| 0x3A | 58 | No reliable TCP 389 connectivity to the DC | `:74` |
| 0x40 | 64 | "The specified network name is no longer available" (Kerberos for SMB) | `:71` |

The decimal values are computed from the hex values.

Verbatim 0x216d netsetup.log lines (`[SUP] .../status-code-0x216d-not-joined-domain.md:28-41`):

```output
NetpMapGetLdapExtendedError: Parsed [0x216d] from server extended error string: 0000216D: SvcErr: DSID-031A124C, problem 5003 (WILL_NOT_PERFORM), data 0
NetpModifyComputerObjectInDs: ldap_add_s failed: 0x35 0x216d
NetpCreateComputerObjectInDs: NetpModifyComputerObjectInDs failed: 0x216d
NetpProvisionComputerAccount: LDAP creation failed: 0x216d
```

Verbatim account-reuse lines (`[SUP] failure-...:68-80`):

```output
NetpCheckIfAccountShouldBeReused: Account re-use attempt was Denied by Active Directory Policy.
NetpModifyComputerObjectInDs: Account exists and re-use is blocked by policy. Error: 0xaac
NetpManageMachineAccountWithSid: NetUserAdd on 'ContosoDC1.contoso.com' for 'HOST1$' failed: 0x8b0
NetpJoinDomainOnDs: Function exits with status of: 0xaac
```

### 4.3 Waiting for network and a domain controller

Required client-to-DC ports (`[SUP] .../active-directory-domain-join-troubleshooting-guidance.md:53-60`, H):
- 53 TCP and UDP (DNS)
- 389 UDP (DC locator) and 389 TCP (LDAP)
- 88 TCP (Kerberos)
- 135 TCP (RPC endpoint mapper)
- 445 TCP (SMB)
- 1024-65535 TCP (RPC for DsCrackNames, SAMR, Netlogon)

DC discovery uses the **DNS** domain name, not the NetBIOS name (`[SUP] .../domain-join-networking-errors.md:27-36`, H). Verbatim success output (`[SUP] .../error-code-0x54b.md:147-159`, H):

```console
nltest /dsgetdc:<domain_name> /force

           DC: \\<dc_address>
      Address: \\<dc_address>
     Dom Guid: <dom_guid>
     Dom Name: <dom_name>
  Forest Name: <foreast_name>
 Dc Site name: Default-First-site-Name
Our Site Name: Default-First-site-Name
        Flags: PDC GC DS LDAP KDC TIMESERV WRITABLE DNS_DC DNS_DOMAIN DNS_FOREST CLOSE_SITE FULL_SECRET WS DS_8 DS_9 DS_10 KEYLIST
The command completed successfully
```

```powershell
Test-NetConnection <IP_address_of_the_DC> -Port 389

ComputerName: <computer_name>
RemoteAddress: <remote_address>
RemotePort: 389
InterfaceAlias: Ethernet 2
SourceAddress: <source_address>
TcpTestSucceeded : True
```

(`[SUP] .../error-code-0x54b.md:78-87`, H.) The DC SRV record is `_ldap._tcp.dc._msdcs.<domain>` (`:165`, H).

```powershell
function Wait-NtlDomainController {
    param([Parameter(Mandatory)][string]$DomainFqdn, [int]$TimeoutMinutes = 20)
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $srv = "_ldap._tcp.dc._msdcs.$DomainFqdn"
    while ((Get-Date) -lt $deadline) {
        try {
            $recs = Resolve-DnsName -Name $srv -Type SRV -DnsOnly -ErrorAction Stop |
                    Where-Object { $_.QueryType -eq 'SRV' } | Sort-Object Priority, Weight
            foreach ($r in $recs) {
                $dc = $r.NameTarget.TrimEnd('.')
                $ldap = Test-NetConnection -ComputerName $dc -Port 389 -InformationLevel Quiet -WarningAction SilentlyContinue
                $smb  = Test-NetConnection -ComputerName $dc -Port 445 -InformationLevel Quiet -WarningAction SilentlyContinue
                if ($ldap -and $smb) {
                    $out = & "$env:SystemRoot\System32\nltest.exe" "/dsgetdc:$DomainFqdn" /force 2>&1
                    if (($out | Out-String) -match 'The command completed successfully') { return $dc }  # an FQDN, as -Server requires
                }
            }
        } catch { }
        Start-Sleep -Seconds 15
    }
    throw "No domain controller for $DomainFqdn reachable within $TimeoutMinutes minutes"
}
```

Confidence:
- `Resolve-DnsName -Type SRV -DnsOnly`, `Test-NetConnection -InformationLevel Quiet` and the `NameTarget`, `Priority` and `Weight` properties: M. The DnsClient and NetTCPIP docs were not reachable.
- nltest's exit code is not documented in the sources read, so the code matches the success line instead (L for the exit code).
- The fog-agent also locates a DC itself with `DsGetDcNameW(..., flags 0x40001011)` (`[FA] internal/provider/directoryjoin/dc_windows.go:35-36`). Windows' own join logs `NetpDsGetDcName: trying to find DC in domain 'contoso.local', flags: 0x40001010` (`[SUP] .../domain-join-log-analysis.md:67`).

### 4.4 Join with retries (SYSTEM, PS 5.1)

```powershell
function Join-NtlDomain {
    param([string]$DomainFqdn, [string]$OuDn, [string]$NewName, [pscredential]$Credential, [int]$Tries = 4)
    $dc = Wait-NtlDomainController -DomainFqdn $DomainFqdn
    for ($i = 1; $i -le $Tries; $i++) {
        try {
            $p = @{ DomainName = $DomainFqdn; Credential = $Credential; Server = $dc; Force = $true; PassThru = $true; ErrorAction = 'Stop' }
            if ($OuDn)    { $p.OUPath  = $OuDn }
            if ($NewName -and $NewName -ne $env:COMPUTERNAME) { $p.NewName = $NewName }   # rename + join, one reboot
            $r = Add-Computer @p          # no -Restart: the caller schedules the reboot after SetupComplete
            return $r
        } catch {
            $msg = $_.Exception.Message
            Write-Output ("Join attempt {0} failed: {1}" -f $i, $msg)
            # Not retryable: existing object blocked (0xaac), bad credentials, quota. Inspect netsetup.log instead of retrying.
            $tail = Get-Content -LiteralPath "$env:SystemRoot\debug\netsetup.log" -Tail 40 -ErrorAction SilentlyContinue | Out-String
            if ($tail -match '0xaac|0x216d|0x52e|0x569') { throw }
            if ($i -eq $Tries) { throw }
            Start-Sleep -Seconds (30 * $i)
        }
    }
}
```

- The exact exception text and FullyQualifiedErrorId of a failed Add-Computer were not verified. The function therefore classifies failures from netsetup.log hex codes (4.2) rather than parsing the message (L for message formats).
- **Re-imaged hosts.**
  - The legacy FOG client and the fog-agent both retry without `NETSETUP_ACCT_CREATE` when the error is 2224 (`[FC] WindowsHostName.cs:157-161,233-238`; `[FA] internal/provider/directoryjoin/reuse.go:5,20-25`, H).
  - The legacy client also retries without the OU on 2, 50 and 1355 (`[FC] WindowsHostName.cs:163-167`).
  - Since the reuse hardening, the retry succeeds only if one of the 0xaac conditions in 0.10 holds. **Pre-stage computer objects owned by the join account**, or apply the "Allow computer account re-use" GPO, which needs updates from March 14, 2023 or later on every member computer and DC (`[SUP] failure-...:96-109`, H).

### 4.5 Unattend online join (Microsoft-Windows-UnattendedJoin, specialize)

```xml
<component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
  <Identification>
    <Credentials>
      <Domain>CONTOSO</Domain>
      <Username>svc-ntlike-join</Username>
      <Password>...</Password>
    </Credentials>
    <JoinDomain>contoso.com</JoinDomain>
    <MachineObjectOU>OU=Workstations,DC=contoso,DC=com</MachineObjectOU>
  </Identification>
</component>
```

- **Element names** (`Credentials/Domain/Username/Password`, `JoinDomain`, `MachineObjectOU`, `JoinWorkgroup`, `MachinePassword`, `UnsecureJoin`, `DebugJoin`, `TimeoutPeriodInMinutes`, `Provisioning/AccountData`) come from snippets of the learn.microsoft.com microsoft-windows-unattendedjoin-identification* pages. M.
- **`MachineObjectOU`:** "do not" leave it empty (snippet).
- **`TimeoutPeriodInMinutes`:** a snippet mentions a 7 to 15 minute default change. L.
- **Component attributes:** `publicKeyToken="31bf3856ad364e35"` is what `[UG] modifier/Components.cs:20` emits. H.
- **Credentials** in this form remain readable in the cached answer file (section 6). Prefer ODJ (4.6) or the pre-staged-object path (4.1, Example 9).

### 4.6 Offline domain join (djoin)

All commands below come from `[WSD] WindowsServerDocs/remote/remote-access/directaccess/DirectAccess-Offline-Domain-Join.md`. They are H unless stated.

```cmd
rem Provisioning side (domain-joined machine; rights described below). Line 107/115 forms:
djoin.exe /provision /domain contoso.com /machine PC-0123 /machineou "OU=Workstations,DC=contoso,DC=com" /savefile C:\odj\PC-0123.txt
rem Re-image of an existing object:
djoin.exe /provision /domain contoso.com /machine PC-0123 /savefile C:\odj\PC-0123.txt /reuse
rem Extras seen in the doc: /policynames <GPO name>, /rootcacerts, /certtemplate <template name>

rem Client side, running OS (line 141), then reboot (line 144):
djoin.exe /requestodj /loadfile C:\odj\PC-0123.txt /windowspath %windir% /localos

rem Client side, offline image mounted by NTLike at C:\mount (M: no /localos for an offline image):
djoin.exe /requestodj /loadfile C:\odj\PC-0123.txt /windowspath C:\mount\Windows
```

- **What the commands do.** `/provision` writes "a .txt file that includes a base-64 encoded blob". `/requestODJ` inserts it "into the Windows directory of the destination computer" (`:26-28`).
- **Rights.**
  - "Create child - Allow" on an OU, used together with `/machineOU` (`:57`).
  - Or the "Add workstations to domain" right (`:74`), which counts against `ms-DS-MachineAccountQuota`, default 10 (`[SDK] lmjoin/nf-lmjoin-netprovisioncomputeraccount.md:327`).
- **API equivalent: `NetProvisionComputerAccount`** (`[SDK] lmjoin/nf-lmjoin-netprovisioncomputeraccount.md`).
  - Flags:
    - `NETSETUP_PROVISION_DOWNLEVEL_PRIV_SUPPORT` 0x1
    - `NETSETUP_PROVISION_REUSE_ACCOUNT` 0x2, which needs "Domain Administrator or the object owner"
    - `NETSETUP_PROVISION_USE_DEFAULT_PASSWORD` 0x4, the lowercase machine name; avoid it
    - `NETSETUP_PROVISION_SKIP_ACCOUNT_SEARCH` 0x8, which needs `lpDcName`

    (`:87-140`). `NETSETUP_PROVISION_ROOT_CA_CERTS` is named in the page keywords, but its value is not shown there.
  - "The data is returned in string form for embedding in an unattended setup answer file" (`:168`).
  - The blob has no lifetime limit (`:322`).
  - It works only against a **writable** DC (`:331`).
- **`NetRequestOfflineDomainJoin`** (`[SDK] lmjoin/nf-lmjoin-netrequestofflinedomainjoin.md`):
  - The image "must be offline and not currently booted unless the dwOptions parameter contains NETSETUP_PROVISION_ONLINE_CALLER" (0x40000000, admin required). A UNC path is allowed (`:83-99`).
  - "Note that the blob contains machine account password material essentially in the clear" (`:182`).
- **Unattend embedding** (snippets of microsoft-windows-unattendedjoin-identification-provisioning-accountdata, M):

```xml
<!-- specialize pass -->
<component name="Microsoft-Windows-UnattendedJoin" ...>
  <Identification>
    <Provisioning>
      <AccountData>BASE64-BLOB-FROM-SAVEFILE</AccountData>
    </Provisioning>
  </Identification>
</component>
<!-- offlineServicing pass alternative: <OfflineIdentification><Provisioning><AccountData>...</AccountData></Provisioning></OfflineIdentification> -->
```

- **Unverified details:**
  - `/printblob` prints the base64 blob for an answer file (snippet, M).
  - The encoding of the `/savefile` file (UTF-16LE is commonly reported; L). NTLike should read it with BOM detection and trim whitespace and trailing NUL characters before embedding.
  - A third-party source says a ComputerName cannot also be set in unattend when a blob is used (L). The blob is bound to `/machine`, so the Shell-Setup ComputerName must be omitted or match.
- **fog-agent ODJ plan.** "v2 is offline domain join ... the agent consumes with `djoin /requestODJ` ... no reusable credential ever leaves the server". This is deferred, not shipped (`[FA] docs/design/0009-directory-membership.md:1-5,323-332`, H).

### 4.7 Credential handling (security)

- **Command lines and scripts leak.** fog-agent calls NetJoinDomain directly because "A command line is visible to every process" and a PowerShell script "is captured verbatim by script block logging" (`[FA] internal/provider/directoryjoin/join_windows.go:13-20`, H as design rationale).
  - Consequence: do not pass a password on any command line (`netdom`, `Add-Computer` inside `-Command`).
  - Do not keep it in a `.ps1` file. Read it at runtime from a file that is ACL'd to SYSTEM and Administrators, then delete the file in the same run.
- **The legacy FOG client exposes the AD password.** It sends ADPass in plaintext on every check-in and logs it at debug level: `Log.Debug(Name, "   ADPW  :" + msg.ADPass);` (`[FC] Modules/HostnameChanger/HostnameChanger.cs:71`; `[FA] docs/design/0009-directory-membership.md:102-109`, H).
- **Use a delegated join account, not a domain admin.** Give it "Create child" on the target OU plus ownership of the pre-staged objects, which makes re-imaging pass the reuse check (`[WSD] ...:57`; `[SUP] failure-...:98-100`). fog-agent proved its join with "a service account delegated on one OU rather than a domain admin" (`[FA] docs/design/0009-directory-membership.md:7-11`).
- **Treat the ODJ blob as a password** (`[SDK] ...netprovisioncomputeraccount.md:319`). Delete it after `/requestodj`.
- **After the join the firewall profile changes.** The network profile moves from Private to DomainAuthenticated, and "inbound firewall rules scoped to the old profile stop applying" (`[FA] docs/design/0009-directory-membership.md:334-349`, H, observed in the lab). NTLike should create its firewall rules for the Domain profile too.

---

## 5. Computer naming

### 5.1 Rules

| Rule | Source | Conf |
|---|---|---|
| NetBIOS name: 1 to 15 characters; "The 16th character ... is reserved" | `[SUP] windows-server/active-directory/naming-conventions-for-computer-domain-site-ou.md:62-66` | H |
| NetBIOS disallowed: `\ / : * ? " < > \|` and `,` | `:45-56` | H |
| "Computers that are members of an Active Directory domain can't have names that contain only numerals" | `:57,127` | H |
| DNS host name allows only `A-Z`, `0-9`, `-` (and `.` as a separator). Disallowed: `, ~ : ! @ # $ % ^ & ' . ( ) { } _` and blank | `:81-104` | H |
| DNS: 2 to 63 characters, 63 bytes per label, 255 per FQDN; first character alphanumeric; last not `-` or `.` | `:112-125` | H |
| "Windows doesn't permit computer names that exceed 15 characters, and you can't specify a DNS host name that differs from the NetBIOS host name" | `:119` | H |
| Use only RFC 1123 characters (A-Z, a-z, 0-9, hyphen) | `:147` | H |
| Shell-Setup `ComputerName`: at most 15 bytes. `*` or empty produces a random 15-character name (up to 7 characters of FullName/Organization, a dash, then random characters). Same forbidden-character set; numeric-only fails | snippets of microsoft-windows-shell-setup-computername | M |
| Reference validator (≤15, no whitespace, not all digits, forbids ``{\|}~[\]^':;<=>?@!"#$%`()+/.,*&``) | `[UG] modifier/ComputerName.cs:22-45` | H (as code) |

NTLike validator: `^(?![0-9]+$)[A-Za-z0-9](?:[A-Za-z0-9-]{0,13}[A-Za-z0-9])?$`. This is derived from the rules above. It also rejects a trailing `-` and any underscore.

### 5.2 Serial-based and MAC-based names

- **Placeholder serials.** FOG's server-side placeholder list (values "seen on real hardware") is a good blocklist (`[FS] packages/web/src/Base/SmbiosIdentity.php:110-139`, H):
  - `00020003-0004-0005-0006-000700080009`, `12345678-1234-5678-90AB-CDDEEFAABBCC`, `123456789`
  - `Not Present`, `Not Settable`, `Not Specified`, `Not Applicable`, `Not Available`, `None`, `N/A`, `Unknown`
  - `Default string`, `To be filled by O.E.M.`, `To Be Set By OEM`, `Enter Serial`
  - `Type2 - Board Serial Number`, `Base Board Serial Number`, `System Serial Number`, `Chassis Serial Number`
  - `Chassis Asset Tag`, `Asset Tag`, `No Asset Tag`, `No Asset Information`
  - `NO DIMM`, `Asset-1234567890`, `.PCIE2`
- **Repeated-character values.** FOG also rejects any value made of one repeated character once `-`, `/` and spaces are removed (`:223-253`, H).
- **VMs.**
  - VMware serials start with `VMware-` (archived Microsoft blog, snippet, M).
  - VirtualBox reports `0` (third-party, L).
  - Hyper-V gives a long per-VM serial with no fixed prefix (archived Microsoft blog, snippet, M).

```powershell
function Get-NtlComputerName {
    param([string]$Prefix = 'PC-', [int]$Max = 15)
    $bad = @('Not Present','Not Settable','Not Specified','Not Applicable','Not Available','None','N/A','Unknown',
             'Default string','To be filled by O.E.M.','To Be Set By OEM','Enter Serial','System Serial Number',
             'Chassis Serial Number','Base Board Serial Number','Type2 - Board Serial Number','123456789')
    $serial = [string](Get-CimInstance -ClassName Win32_BIOS -Property SerialNumber).SerialNumber
    $serial = $serial.Trim() -replace '^VMware-', ''
    $core = $serial -replace '[^A-Za-z0-9]', ''
    if (-not $core -or ($bad -contains $serial) -or ($core -match '^(.)\1*$')) {
        # fallback: MAC of the first IP-enabled adapter (12 hex digits)
        $mac = Get-CimInstance -ClassName Win32_NetworkAdapterConfiguration -Filter 'IPEnabled = TRUE' |
               Select-Object -First 1 -ExpandProperty MACAddress
        $core = [string]$mac -replace '[^A-Fa-f0-9]', ''
    }
    if (-not $core) { throw 'No usable serial or MAC' }
    $room = $Max - $Prefix.Length
    if ($core.Length -gt $room) { $core = $core.Substring($core.Length - $room) }   # keep the tail (design choice)
    $name = ($Prefix + $core).ToUpperInvariant()
    if ($name -notmatch '^(?![0-9]+$)[A-Z0-9](?:[A-Z0-9-]{0,13}[A-Z0-9])?$') { throw "Invalid computed name: $name" }
    return $name
}
```

- `-contains` is case-insensitive in PowerShell (H).
- Keeping the tail of long serials, and the MAC fallback, are design choices.
- At SetupComplete time a NIC might not yet have an IP. If the MAC is mandatory, prefer `Get-NetAdapter -Physical` (M, not verified here).

### 5.3 Setting a computed name before or at first boot (with evidence)

1. **Specialize-time race technique** (cschneegans generator, community, M/L).
   - Shell-Setup `ComputerName` is set to `TEMPNAME` in specialize.
   - A specialize script computes the name and writes it to `C:\Windows\Setup\Scripts\ComputerName.txt`.
   - The script starts a hidden PowerShell that rewrites these three values every 50 ms, then sleeps 10 seconds:
     - `HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName!ComputerName`
     - `HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters!Hostname`
     - `...\Tcpip\Parameters!NV Hostname`
   - Sources: `[UG] modifier/ComputerName.cs:79-91`; `resource/SetComputerName.ps1:4-30`.
   - Risk: no Microsoft documentation of this ordering. It relies on timing.
2. **Offline write by FOG FOS** ("Change hostname early").
   - With `hostearly=1`, sent when `FOG_CHANGE_HOSTNAME_EARLY` is enabled (the schema default is `'1'`), FOS mounts the NTFS partition with ntfs-3g after imaging. It then uses `reged` to write the hostname into `/ntfs/Windows/System32/config/SYSTEM`, under `ControlSet001` and `CurrentControlSet`: `Control\ComputerName\ComputerName\ComputerName`, `Control\ComputerName\ActiveComputerName\ComputerName`, and `Services\Tcpip\Parameters\{Hostname,NV Hostname,HostName,NV HostName}`.
   - Sources: `[FOS] Buildroot/board/FOG/FOS/rootfs_overlay/usr/share/fog/lib/funcs.sh:6,2388-2457,3909-3915`; `[FS] packages/web/commons/schema.php:1049-1052`; `packages/web/src/Boot/BootMenuBase.php:1007`. H.
   - **Unverified:** for a sysprepped image, whether the specialize pass (an unattend `ComputerName`, or the random-name default) overwrites this offline-set name.
3. **Offline unattend edit by NTLike** (deterministic when the name is known before deployment). When NTLike, or a FOG/WDS hook, knows the name before first boot, write it into the image's `unattend.xml` (`Microsoft-Windows-Shell-Setup/ComputerName`, specialize). This is the documented path (M, from the unattend reference snippets).
4. **Post-setup rename.** Compute the name in SetupComplete, then run `Add-Computer -NewName` (join plus rename, one reboot) or `Rename-Computer` followed by a reboot (H, see 4.1). This is the most robust option for serial or MAC names that only the running machine can compute.

---

## 6. Answer-file copies left on disk, and cleanup

Implicit answer-file search locations, in precedence order (snippet of "Windows Setup Automation Overview", M; the exact position of the Sysprep entry is unconfirmed):
1. Registry `HKLM\System\Setup!UnattendFile`, which may point to any file name.
2. `%WINDIR%\Panther\Unattend`, searched on downlevel installs only.
3. `%WINDIR%\Panther`, the cache.
4. Removable read/write media, then read-only media, at the drive root.
5. `\Sources`, for windowsPE and offlineServicing only.
6. `%WINDIR%\System32\Sysprep`.
7. `%SYSTEMDRIVE%`.

Naming rule: in windowsPE and offlineServicing the file must be called `Autounattend.xml`; in the other passes, `Unattend.xml` (snippet, M). An embedded file at `%WINDIR%\Panther\Unattend\Unattend.xml` replaces the cached copy at the start of each pass (snippet, M).

| File | Why it exists | Secrets? | Action in SetupComplete |
|---|---|---|---|
| `%WINDIR%\Panther\unattend.xml` | Setup's cached copy. The generator itself reloads it during specialize (`[UG] Main.cs:1285`) | Setup "removes sensitive data in the cached answer file at the end of each configuration pass", but only for passes processed with that copy. Hidden passwords are base64, not encryption (snippets, M) | Delete |
| `%WINDIR%\Panther\unattend-original.xml` | Reported on Windows 11 24H2 (borncity.com/win/2025/09/01/windows-11-24h2-security-issue-caused-by-unattend-xml/; no Microsoft advisory found) | Reportedly plaintext | Delete (`[UG] modifier/Delete.cs:21-24` deletes both Panther files plus `C:\Windows\Setup\Scripts\Wifi.xml`) |
| `%WINDIR%\Panther\Unattend\unattend.xml`, `%WINDIR%\System32\Sysprep\unattend.xml`, `%SYSTEMDRIVE%\unattend.xml` / `autounattend.xml` | Wherever NTLike or an admin placed one | Yes | Delete if present; also delete the file that `HKLM\SYSTEM\Setup!UnattendFile` points to |
| `%WINDIR%\Setup\Scripts\*` (NTLike payload, ODJ blob, credential file, Wi-Fi profile) | NTLike | Yes | Delete the secrets. Keep SetupComplete.cmd only if the image will be re-captured (1.4) |
| `%WINDIR%\debug\netsetup.log`, `%WINDIR%\Panther\UnattendGC\setupact.log` | Logs | netsetup logs `lpPassword: (non-null)`, not the value (`[SUP] failure-...:43`) | Keep for troubleshooting |

Third-party warning for WDS: "All credentials flow through the network in cleartext and are saved at `C:\Windows\Panther\unattend.xml` with read permissions for every user." (rgl/windows-deployment-services-vagrant `README.md`, 2021; M, the ACL was not verified).

**Timing.** Delete only after oobeSystem has been processed. Older guidance warns against removing the cache while unprocessed oobeSystem settings remain (snippet, M). SetupComplete.cmd runs after OOBE, so this is safe.

```powershell
$targets = @(
    "$env:SystemRoot\Panther\unattend.xml",
    "$env:SystemRoot\Panther\unattend-original.xml",
    "$env:SystemRoot\Panther\Unattend\unattend.xml",
    "$env:SystemRoot\System32\Sysprep\unattend.xml",
    "$env:SystemDrive\unattend.xml",
    "$env:SystemDrive\autounattend.xml",
    "$env:SystemRoot\Setup\Scripts\odj.txt",
    "$env:SystemRoot\Setup\Scripts\join.cred"
)
$ptr = (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup' -Name UnattendFile -ErrorAction SilentlyContinue).UnattendFile
if ($ptr) { $targets += [Environment]::ExpandEnvironmentVariables($ptr) }
foreach ($f in $targets) {
    if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force -ErrorAction Continue; Write-Output "removed $f" }
}
```

---

## 7. Windows PowerShell 5.1 constraints

| Topic | Rule for generated scripts | Source | Conf |
|---|---|---|---|
| Invocation | `powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "<path>" <args>`. `-File` comes last. `-NonInteractive` turns prompts into "statement terminating errors rather than hanging" | `[PSD] 5.1/Microsoft.PowerShell.Core/About/about_PowerShell_exe.md:57-60,235-240` | H |
| Exit code | `exit N` gives process exit code N; a script-terminating error gives 1 (with `-File`). With `-Command`, other codes collapse to 1 unless you `exit $LASTEXITCODE` | same file `:98-110,180-190` | H |
| Execution policy | Defaults: Restricted on clients, RemoteSigned on servers. `-ExecutionPolicy` sets the Process scope only and "doesn't take precedence over the execution policy set by using a Group Policy" (Turn on Script Execution) | `about_Execution_Policies.md:63-65,123-135,270-286` | H |
| Missing syntax (PS 7+ only) | ternary `a ? b : c`; `&&` and `\|\|`; `??` and `??=`; `?.` and `?[]`; `ForEach-Object -Parallel` | `[PSD] 7.4/Microsoft.PowerShell.Core/About/about_Operators.md:748`; `7.4/.../about_Pipeline_Chain_Operators.md:18`; `docs-conceptual/whats-new/differences-from-windows-powershell.md:476,502,529,782` | H |
| Web cmdlets | `-UseBasicParsing` always; no `-MaximumRetryCount`, `-SkipCertificateCheck`, `-Resume` or `-Form`; TLS 1.2 through `[Net.ServicePointManager]::SecurityProtocol` (honoured in 5.1, ignored in PS 7) | 3.6; differences doc, from line 1011 | H |
| Script encoding | "If you need to use non-Ascii characters in your scripts, save them as UTF-8 with BOM. Without the BOM, Windows PowerShell misinterprets your script as being encoded in the legacy "ANSI" codepage." NTLike's C# writer should use `new UTF8Encoding(true)` for `.ps1` files | `[PSD] 5.1/Microsoft.PowerShell.Core/About/about_Character_Encoding.md:68-73` | H |
| Output encoding | `Out-File`, `>` and `>>` write UTF-16LE. `Get-Content` without `-Encoding` reads ANSI when there's no BOM. Start-Transcript writes UTF-8 with BOM | same file `:103,121,147-149` | H |
| Generator practice | `.ps1` and `.xml` written as UTF-8 with BOM; `.reg`, `.vbs` and `.js` as UTF-16LE with BOM. Setup "only supports ASCII characters" in unattend.xml despite `encoding="utf-8"`, so the XML is written ASCII-only | `[UG] resource/ExtractScripts.ps1:9-11`; `Main.cs:1156-1169` | H (generator's practice and claim) |
| `.cmd` files | Keep them pure ASCII and put localized text in `.ps1` files. How `chcp 65001` and a UTF-8 BOM behave inside batch files was not verified in this session | none | L |
| Transcript | Always pass `-Path` (the default is `$HOME\Documents`); see 1.8 for the `-Append` and `Write-Information` caveats; never print secrets | `[PSD] 5.1/Microsoft.PowerShell.Host/Start-Transcript.md:44-58,302-307` | H |
| Paths | Use `$env:SystemRoot` and `$env:ProgramData`, never a literal `C:\Windows` (`%SystemRoot%` is used the same way in `[CHOCO] setup.mdx:50`). From a 32-bit host, reach 64-bit tools through `%windir%\Sysnative\...`; 64-bit hosts cannot. Exempt from redirection: `system32\catroot`, `catroot2`, `driverstore` | `[W32] WinProg64/file-system-redirector.md:28-60` | H |

---

## 8. FOG-specific behaviour

### 8.1 New FOG Agent (`[FA]`, v0.1.x, Go; for FOG 1.6+ with the `/fog/agent/v1` API)

- **Install.**
  - Silent install: `msiexec /i fog-agent-0.1.18-x64.msi /qn SERVER=https://fog.example.org/fog CAFINGERPRINT=50:02:7A:... /l*v C:\fog-agent-install.log` (`[FA] README.md:72`, H).
  - The MSI removes the legacy FOG Service (`README.md:85`; `build/msi/fog-agent.wxs:55-69`).
  - It installs `%ProgramFiles%\FOG\fog-agent.exe` (64-bit, `ProgramFiles64Folder`) as service **`fog-agent`** ("FOG Agent", Start=auto, arguments `run`) (`build/msi/fog-agent.wxs:126-135`; `cmd/fog-agent/service_windows.go:32`).
  - It runs `fog-agent setup` as SYSTEM, which locks `%ProgramData%\FOG\agent` down (`docs/install-windows.md:130-140`).
  - Log: `C:\ProgramData\FOG\fog-agent.log` (`README.md:120`). H.
- **Images with the agent installed** (`docs/install-windows.md:161-192`, H):
  - "Capture the machine as it is. Sysprep is not needed".
  - "From v0.1.23 the agent does nothing until Windows setup has finished: it reads `HKLM\SYSTEM\Setup\State\ImageState` every 30 seconds. It starts when the value is `IMAGE_STATE_COMPLETE` or absent. ... Audit mode counts as unfinished ... An agent older than v0.1.23 needs the service disabled before Sysprep and started from `SetupComplete.cmd`."
  - **Identity.** On every start the agent compares the SMBIOS identity (UUID, system serial, board serial, asset tag) with the one its key was issued for. On a clone it discards the key and re-enrolls.
  - **Auto-approval.** Enrollment is approved without a click if the server deployed to that host within `FOG_AGENT_ENROLL_DEPLOY_WINDOW` hours (default 24).
  - **Placeholder firmware.** For firmware whose UUID and serial are placeholders: "stop the service and delete `key.pem` and `cert.pem` from `%ProgramData%\FOG\agent` immediately before capture."
- **Code check of the wait** (H for what the code does):
  - `readImageState` opens `registry.LOCAL_MACHINE` and the path `SYSTEM\Setup\State`. A missing key or value counts as "absent" (`[FA] cmd/fog-agent/setupstate_windows.go:11-29`).
  - "absent" means finished (`cmd/fog-agent/setupstate.go:18-24`), and a read error is also treated as finished (`:32-41`).
  - Microsoft documents ImageState under `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State` (1.6).
  - **If `HKLM\SYSTEM\Setup\State` does not exist on real systems, the wait is a no-op, and the agent may rename, join and reboot during OOBE.** That is the failure the code comment itself describes ("A reboot there stops setup with "Windows could not complete the installation"", `setupstate.go:26-30`). M: not tested on a live system.
  - Also unverified: the code comment says the value becomes COMPLETE "before SetupComplete.cmd runs and before the first logon" (`setupstate.go:13-15`). L.
- **NTLike recommendation, safe for any agent version:**
  - Before `sysprep /generalize`, run `sc.exe config fog-agent start= disabled`.
  - In SetupComplete.cmd, run `sc.exe config fog-agent start= auto` and then `sc.exe start fog-agent`.
  - On firmware with placeholder identity, also delete `key.pem` and `cert.pem` before capture.
- **Hostname and AD join** (`[FA] internal/provider/directoryjoin/join_windows.go`, H):
  - Uses `NetJoinDomain` with JOIN_DOMAIN|JOIN_WITH_NEW_NAME, plus ACCT_CREATE when creating; `lpServer` is NULL (`:36-53,118-129`).
  - Retries without ACCT_CREATE and without an OU on 2224 (`reuse.go`; `join_windows.go:118-127`).
  - Renames with `NetRenameMachineInDomain`, ACCT_CREATE (`:152-194`), and with `SetComputerNameExW` (`:29`).
  - Always reports `Reboot: true` (`:147,205`).
  - The credential is sent only to unjoined hosts, held in memory, and never logged (`docs/design/0009-directory-membership.md:307-317`).
  - Joins only; it never unjoins (`:302`).
- **Software.**
  - winget as SYSTEM through the WindowsApps glob (3.4).
  - Chocolatey, if present or bootstrapped. Without it, entries report "cannot run" (`docs/install-windows.md:244-249`).
  - Server-side ordering: software runs before snapins, so that a Sysprep snapin does not run before its software (`[FS] packages/web/src/Agent/State.php:58`, "forum 18322").

### 8.2 Legacy FOG client (`[FC]`, fog-client 0.x, service `FOGService`)

- Service name `FOGService` (`[FC] MSI/Files.wxs:71-98`, H).
- **HostnameChanger order** (`Modules/HostnameChanger/HostnameChanger.cs:56-86`, H):
  1. Log the AD settings, **including the password** (`:71`).
  2. `ActivateComputer` (product key) (`:74`).
  3. If `!Enforce` and a user is logged on, postpone (`:76`).
  4. `RenameComputer`, then `RegisterComputer` (domain join) (`:82-85`).
- **Rename and join** (`Windows/WindowsHostName.cs`, H):
  - When not joined: `SetComputerNameEx(ComputerNamePhysicalDnsHostname)`, then NetJoinDomain with JOIN_DOMAIN|JOIN_WITH_NEW_NAME|ACCT_CREATE.
  - On 2224 it retries without ACCT_CREATE; on 2, 50 or 1355 it retries without the OU (`:148-183`).
  - Then `Power.Restart(... Power.ShutdownOptions.Delay)` (`:176,254`).
  - Return-code messages are at `:86-99`.
- **No ImageState, Sysprep or SetupComplete awareness** anywhere in the client (grep over the repository, H). Hence the classic recipe, also stated by the new agent docs for agents older than v0.1.23:
  - Before Sysprep: `sc.exe config FOGService start= disabled`.
  - In SetupComplete.cmd: `sc.exe config FOGService start= auto` and `sc.exe start FOGService`.
- Snapins run under the service as SYSTEM. Treat them as the "Stage 2" mechanism once the client is enabled.

### 8.3 FOS during imaging

- "Change hostname early" offline registry write (5.3.2): `[FOS] .../funcs.sh:2388-2457`. It runs for OS classes `xp|vista|winother|win7|winmodern|other` on every NTFS partition after imaging (`:3909-3915`). H.
- Before `fog.imgcomplete`, FOS calls `removeFosSecrets` (`funcs.sh:3896`). Its behaviour was not inspected (L).

### 8.4 WDS

- Not researched in depth. Assumption (L): with WDS, Windows Setup applies the image from WinPE, and the image's own unattend.xml and SetupComplete.cmd behave as with media. Only the WinPE phase is driven by the WDS client unattend.
- rgl's lab notes the cleartext credential exposure (section 6).

---

## 9. Uncertain / unverified

1. **SetupComplete timing.** The current Microsoft page ("starts immediately after the user sees the desktop") and the older one ("before the logon screen appears") contradict each other. Measure on target builds by comparing windeploy timestamps in setupact.log with the logon timestamps.
2. **SetupComplete limits and reboots.** No documented time limit was found. Whether a *delayed* reboot (`shutdown /r /t N` in the last line) is safe is unverified. ErrorHandler.cmd's account and context are unverified.
3. **Server and firmware keys.** SetupComplete on Windows Server with an OEM key ("except ... Windows Server", snippet only). Whether a FOG or DISM image applied to hardware with a firmware OEM key (MSDM) triggers `OEM license detected` is unverified.
4. **Re-runs.** SetupComplete.cmd is inferred, not documented, to re-run after each `sysprep /generalize /oobe` deployment.
5. **fog-agent ImageState path.** `HKLM\SYSTEM\Setup\State` vs Microsoft's `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State`. Verify on Windows 10 and 11 with `reg query HKLM\SYSTEM\Setup\State` during OOBE, or check the fog-agent issue tracker. Other candidate signals (`HKLM\SYSTEM\Setup!SystemSetupInProgress`, `!OOBEInProgress`) were not verified.
6. **FirstLogonCommands context.** Whether they run elevated for an administrator AutoLogon account, and whether AutoLogon element names have changed in 24H2 and 25H2, was not verified.
7. **Standard users and RunOnce.** KB2021405 says HKCU RunOnce also fails for Standard Users; the win32 page restricts only HKLM RunOnce to administrators.
8. **Active Setup.** Non-elevated user context, and logon blocked with no timeout, come from third-party sources (helgeklein.com snippet, PSADT).
9. **InstallShield.** `/r`, `/f1`, `/f2`, nested `/v` quoting and exit codes were not verified. WiX Burn exit codes and Squirrel logging were not verified. Squirrel "no-op with exit 0 as SYSTEM" is inferred from source, not tested.
10. **winget as SYSTEM in SetupComplete.** It is unsupported by Microsoft. That `Repair-WinGetPackageManager -AllUsers` works as SYSTEM at that stage, and the community error codes 0xC0000135 and 0x80073cf9, are unverified. Server 2022 support is assumed absent.
11. **DISM and BITS.** `DISM /Online /Add-ProvisionedAppxPackage` syntax and `-Regions` semantics are unverified. BITS behaviour as SYSTEM is contradictory (docs vs community reports).
12. **Cmdlet details from memory.** The ScheduledTasks cmdlet parameters, `Resolve-DnsName` and `Test-NetConnection` property names, nltest exit codes, and Add-Computer exception IDs and messages were not checked against docs.
13. **djoin details.** `/printblob` output format and `/savefile` encoding. Whether `/requestodj` against an offline image needs anything beyond `/windowspath <mount>\Windows`. The "no ComputerName with AccountData" rule (third-party). `NETSETUP_PROVISION_ROOT_CA_CERTS` numeric value.
14. **UnattendedJoin details.** `TimeoutPeriodInMinutes` default and the `UnsecureJoin` and `MachinePassword` semantics come from snippets only.
15. **FOS hostearly.** Whether the FOS early-hostname write survives the specialize pass of a sysprepped image. What `removeFosSecrets` removes.
16. **ACL claims.** `unattend-original.xml` (Windows 11 24H2) holding plaintext passwords (third-party report). Read ACL on `C:\Windows\Panther` (third-party claim).
17. **Encoding in batch files.** `chcp 65001` and BOM behaviour in `.cmd` files.
18. **System paths.** SYSTEM's `$HOME`; `curl.exe` being inbox on all targets.
19. **WDS.** WDS-specific post-install behaviour in general (section 8.4).

---

## Appendix A. Sources

Local clones (HEAD commit and date; remote):
- `[FA]` /home/user/research-src/fog-agent @a4075ec 2026-12-17 (github.com/FOGProject/fog-agent)
- `[FC]` /home/user/fogproject/fog-client @610ad5f 2023-03-05 (github.com/FOGProject/fog-client)
- `[FS]` /home/user/fogproject/fogproject @cd60b89 2026-12-18, `FOG_VERSION` 1.8.1 (`packages/web/src/Base/System.php:71`) (github.com/FOGProject/fogproject)
- `[FOS]` /home/user/research-src/fos @6e5c1f2 2026-12-20, sparse (github.com/FOGProject/fos)
- `[UG]` /home/user/cschneegans/unattend-generator @cd033fc 2026-12-13 (github.com/cschneegans/unattend-generator)
- `[SUP]` /home/user/research-src/supportarticles-docs @ca02201 2026-12-19 (github.com/MicrosoftDocs/supportarticles-docs)
- `[WSD]` /home/user/research-src/unattend-windowsserverdocs @2bba87e 2026-12-18 (github.com/MicrosoftDocs/windowsserverdocs)
- `[SDK]` /home/user/research-src/sdk-api @656e965 2026-10-09, sparse lmjoin and dsgetdc (github.com/MicrosoftDocs/sdk-api)
- `[PSD]` /home/user/research-src/powershell-docs @7fc681d 2026-12-17, sparse (github.com/MicrosoftDocs/powershell-docs)
- `[WDD]` /home/user/research-src/windows-dev-docs @b71781e 2026-12-14 (github.com/MicrosoftDocs/windows-dev-docs)
- `[WG]` /home/user/research-src/winget-cli @3cd3092 2026-12-17, sparse (github.com/microsoft/winget-cli)
- `[W32]` /home/user/research-src/win32 @bc82a65 2026-11-11, sparse (github.com/MicrosoftDocs/win32)
- `[PSADT]` /home/user/research-src/psappdeploytoolkit @3061a04 2026-12-08 (github.com/PSAppDeployToolkit/psappdeploytoolkit)
- `[CHOCO]` /home/user/research-src/chocolatey-docs @d898ed7 2026-12-16 (github.com/chocolatey/docs)
- `[IOT]` /home/user/research-src/windows-iot-public @5328b8f 2026-12-17 (github.com/MicrosoftDocs/windows-iot-public)
- rgl /home/user/research-src/windows-deployment-services-vagrant @6d3b162 2021-04-04 (github.com/rgl/windows-deployment-services-vagrant)

`[RAW]` /home/user/research-src/raw-installers/, downloaded from raw.githubusercontent.com:
- `inno-isetup.xml` = jrsoftware/issrc main `ISHelp/isetup.xml`
- `nsis-usage.but` = kichik/nsis master `Docs/src/usage.but`
- `nsis-silent.but` = `Docs/src/silent.but`
- `squirrel-winmain.cpp` = Squirrel/Squirrel.Windows develop `src/Setup/winmain.cpp`
- `squirrel-install-process.md` = `docs/using/install-process.md`
- `squirrel-machine-wide.md` = `docs/using/machine-wide-installs.md`
- `wix-core.cpp` = wixtoolset/wix main `src/burn/engine/core.cpp`
- `wix-theme.wxl` = `src/ext/Bal/stdbas/Resources/HyperlinkTheme.wxl`

Web, as search snippets (pages themselves blocked):
- learn.microsoft.com/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup (and TechNet cc766314)
- .../windows-setup-states (and TechNet hh824815)
- .../windows-setup-automation-overview (and TechNet hh824950)
- learn.microsoft.com/windows-hardware/customize/desktop/unattend/: microsoft-windows-shell-setup-firstlogoncommands, ...-synchronouscommand-requiresuserinput, microsoft-windows-shell-setup-computername, microsoft-windows-unattendedjoin-identification(-machineobjectou, -provisioning-accountdata)
- learn.microsoft.com/powershell/module/dism/add-appxprovisionedpackage
- TechNet ff793312 / dd392267 (djoin)
- learn.microsoft.com/windows/win32/bits/users-and-network-connections
- learn.microsoft.com/archive/blogs (tonyso, jhoward: VM serials)
- docs.revenera.com/installshield/helplibrary/IHelpSetup_EXECmdLine.htm
- helgeklein.com/blog/active-setup-explained
- call4cloud.nl/cloudy-with-a-chance-of-winget/
- github.com/microsoft/winget-cli/issues/1793
- borncity.com/win/2025/09/01/windows-11-24h2-security-issue-caused-by-unattend-xml/

Not reachable: MicrosoftDocs/commercialization-public and MicrosoftDocs/windows-powershell-docs (no access; raw 404); learn.microsoft.com and support.microsoft.com (proxy).

## Appendix B. Notes worth remembering (from this research, not from user memory)

- The fog-agent reads ImageState from `HKLM\SYSTEM\Setup\State`, which is not the documented location (`cmd/fog-agent/setupstate_windows.go:11-14`). Treat its "no need to disable before Sysprep" advice as unverified.
- The research clones listed in Appendix A are under /home/user/research-src. They can be reused for later NTLike research tasks.
