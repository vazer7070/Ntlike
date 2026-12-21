# Fact-check of postsetup.md

**Scope.** I reviewed /home/user/research-out/postsetup.md (1083 lines, research date 2026-12-21) by trying to refute its hard-coded items: command syntax, option values, output formats, error codes, registry and file paths, ordering, and version behaviour.

- **Clones.** I re-read the local clones listed in the report's Appendix A, at the same commits unless noted.
- **Sources added for this review:**
  - `[W32] desktop-src/SecAuthZ/sid-strings.md`, added to the sparse checkout (@bc82a65).
  - `[WSC]` = /home/user/research-src/windowsserverdocs/WindowsServerDocs/administration/windows-commands (@2bba87e): `exit.md`, `call.md`, `sc-config.md`.
  - `[SUP] windows-client/setup-upgrade-and-drivers/sysprep-as-system-windows-11.md`.
  - `[WGREL]`: the `Install-WinGetPackage.md` help file at winget-cli tag v1.30.320. A raw download (not kept in the repository).
  - `[MINGW]`: the mingw-w64 `lmjoin.h` header. A raw download (not kept in the repository).
  - fog-agent `origin/HEAD` 069e8f3 (2026-12-21, tags up to v0.1.51).
- **Line references.** `postsetup.md:N` refers to the reviewed report.
- **Limits.** Nothing was run on a live Windows machine.

---

## Corrections (must fix)

### C1. netsetup.log decode of `Options: 0x25` is wrong (postsetup.md:563; flag table :548-558)
- **Claim.** "`Options: 0x25` is JOIN_DOMAIN|ACCT_CREATE|DOMAIN_JOIN_IF_JOINED". The report adds: "Both decodes are arithmetic, H."
- **Why it is wrong.**
  - 0x25 = 0x20 | 0x04 | 0x01. ACCT_CREATE is 0x2, the report's own table value, and that bit is not set.
  - 0x4 is `NETSETUP_ACCT_DELETE`. That flag is missing from the report's table, because the NetJoinDomain page does not list it.
  - The cited log proves this. The 0x25 attempt cracks the name, gets "Account does not exist" and fails with `0x534`. The retry with `Options: 0x27` (0x25 plus ACCT_CREATE) is the attempt that creates the account.
- **Correct fact.**
  - `0x25` = JOIN_DOMAIN | ACCT_DELETE | DOMAIN_JOIN_IF_JOINED.
  - `0x27` = the same plus ACCT_CREATE.
  - Add `NETSETUP_ACCT_DELETE = 0x00000004` and `NETSETUP_INSTALL_INVOCATION = 0x00040000` to any NTLike flag decoder.
  - The `0x403` decode in the report is correct.
- **Sources.**
  - `[SUP] windows-server/active-directory/domain-join-log-analysis.md`: `:63` and `:85` (0x25), `:98-108` (0x534), `:126` and `:148` (0x27).
  - `[PSD] 5.1/Microsoft.PowerShell.Management/Add-Computer.md:379`: "**InstallInvoke**: Sets the create (0x2) and delete (0x4) flags of the **FJoinOptions** parameter".
  - `[SDK] lmjoin/nf-lmjoin-netunjoindomain.md:72`, which names NETSETUP_ACCT_DELETE.
  - `[MINGW] lmjoin.h:22-24,31`.
- **Confidence:** H.

### C2. The computer-name validator accepts names Microsoft forbids (postsetup.md:813; same pattern in `Get-NtlComputerName`; summary :55-57)
- **Claim.** `^(?![0-9]+$)[A-Za-z0-9](?:[A-Za-z0-9-]{0,13}[A-Za-z0-9])?$` "is derived from the rules above".
- **Why it is wrong.**
  - **One-character names.** The pattern accepts them. The report's own table gives a DNS minimum of 2, and the NetBIOS section says the DNS rules also apply.
  - **Two-character SDDL SID strings.** The pattern accepts them, for example `BA`, `DC`, `SY`.
  - **Reserved names.** The pattern accepts RFC 952 names and Windows reserved words, for example `SERVER`, `SYSTEM`, `DOMAIN`, `GATEWAY`.
- **Correct fact.**
  - **Length.** DNS host names: "Minimum name length: Two characters" (`:114`). NetBIOS: "Minimum name length: One character" (`:63`), but "As the NetBIOS computer name is the same as the DNS host name, the DNS host name restrictions also apply" (`:41`).
  - **SDDL strings.** "Two-character security descriptor definition language (SDDL) user strings that are listed in [well-known SIDs list] can't be used" (`:126`). The list has 66 codes ([W32] `SecAuthZ/sid-strings.md:23-88`): AA AC AN AO AP AU BA BG BO BU CA CD CG CN CO CY DA DC DD DG DU EA ED EK ER ES HA HI HO IS IU KA LA LG LS LU LW ME MP MU NO NS NU OW PA PO PS PU RA RC RD RE RM RO RS RU SA SH SI SO SS SU SY UD WD WR.
  - **RFC 952 reserved names:** GATEWAY, GW, TAC (`:129-133`).
  - **Windows reserved words.** Both the NetBIOS section (`:68`) and the DNS section (`:135`) point to the reserved-words table (`:366-403`). The single-word entries the pattern lets through are ANONYMOUS, BATCH, BUILTIN, DIALUP, DOMAIN, ENTERPRISE, INTERACTIVE, INTERNET, LOCAL, NETWORK, NULL, PROXY, RESTRICTED, SELF, SERVER, SERVICE, SYSTEM, USERS and WORLD.
  - **Fix.**
    - Use `^(?![0-9]+$)[A-Za-z0-9][A-Za-z0-9-]{0,13}[A-Za-z0-9]$`, which allows 2 to 15 characters.
    - Then check the name case-insensitively against a blocklist: the 66 SDDL codes, GATEWAY/GW/TAC and the reserved words.
- **Sources.**
  - `[SUP] windows-server/active-directory/naming-conventions-for-computer-domain-site-ou.md:41,63,68,114,126,129-135,366-403`.
  - `[W32] SecAuthZ/sid-strings.md:23-88` (ms.date 09/26/2023).
- **Confidence:** H.

### C3. The SetupComplete.cmd template loses the PostSetup.ps1 exit code (postsetup.md:185)
- **Claim.** `echo [%DATE% %TIME%] PostSetup.ps1 exit %ERRORLEVEL%>>"%NTL_LOG%"` logs the exit code.
- **Why it is wrong.** After expansion, a single digit that directly precedes `>>`, with a space before it, is parsed as a handle number:
  - Exit `0` becomes `0>>`: stdin is redirected and the line goes to the hidden console. **The success line is never logged.**
  - Exit `1` becomes `1>>`: the log gets "`... exit `" without the number.
  - Exits `2` to `9`: the line is not logged.
  - Multi-digit codes (3010, 1641) and negative codes are written correctly.
- **Correct fact.** Put the redirection first, or separate the digit from the operator.
  - Example: `set "NTL_RC=%ERRORLEVEL%"` followed by `>>"%NTL_LOG%" echo [%DATE% %TIME%] PostSetup.ps1 exit %NTL_RC%`.
  - Lines `:173` and `:177` end in a letter, so they are safe today. A generator that interpolates values should use the leading-redirection form everywhere.
- **Sources** (both from search snippets):
  - Raymond Chen, "Beware of digits before the redirection operator", The Old New Thing, 2006-05-17, https://devblogs.microsoft.com/oldnewthing/20060517-00/?p=31173. Its example is `echo %message%>schedule` with message "Meet at 2": "Meet at" appears on screen and the file is empty.
  - The follow-up of 2006-05-18, https://devblogs.microsoft.com/oldnewthing/?p=31153, explains that the redirection can be moved to the front.
- **Confidence:** H. This is a long-standing cmd parsing rule; I did not execute it here.

### C4. Chaining the OEM/MDT script with `call` can abort NTLike's script (postsetup.md:137, :176-179)
- **Claim.** "Have NTLike's script `call` it first".
- **Why it is wrong.**
  - `call` runs the other batch file inside the same cmd.exe.
  - A bare `exit` (without `/b`) in `SetupComplete.original.cmd` "exits Cmd.exe". NTLike's PostSetup.ps1 then never runs, and nothing reports the skip.
  - Variables set without `setlocal`, and `cd` changes, also leak into NTLike's script.
- **Correct fact.** Run the old script in a child interpreter, then log `%ERRORLEVEL%` using the C3 form: `"%SystemRoot%\System32\cmd.exe" /d /c "%NTL_DIR%\SetupComplete.original.cmd" >>"%NTL_LOG%" 2>&1`.
- **Sources.**
  - `[WSC] exit.md`: "/b | Exits the current batch script instead of exiting Cmd.exe".
  - `[WSC] call.md`: "Calls one batch program from another without stopping the parent batch program".
- **Confidence:** H for the semantics. Whether real OEM or MDT scripts end with a bare `exit` was not checked.

### C5. Answer-file cleanup timing has a misattributed source and an unproven "safe" conclusion (postsetup.md:59-60, :893-894, :901)
- **Claim.** Delete the Panther answer files "at the end of SetupComplete.cmd", citing `[UG] modifier/Delete.cs:21-24`. The report adds: "SetupComplete.cmd runs after OOBE, so this is safe."
- **Why it is wrong.**
  - The cited generator does something else. `Delete.cs` appends the `Remove-Item` to **FirstLogonScript**, so it runs at first logon. It throws "To delete sensitive files, you must let Windows log on to an administrator account." when AutoLogon is off (`:12-26`).
  - The generator never uses SetupComplete.cmd: a grep of the repository finds no reference.
  - No source read supports deleting the cache in SetupComplete. Whether doing so is safe while the answer file still drives first-logon work (FirstLogonCommands, LogonCommands, AutoLogon) is unverified.
- **Correct fact.**
  - Fix the citation.
  - If the unattend has FirstLogonCommands or AutoLogon, delete the files in the last FirstLogonCommand, as the generator does. Otherwise, verify on each target build that first-logon items still run after a SetupComplete deletion.
- **Source.** `[UG] modifier/Delete.cs:7-26` (@cd033fc).
- **Confidence:** H for the misattribution. L for the behavioural risk, which was not tested.

### C6. Missing caveat: running Sysprep as LocalSystem is unsupported on Windows 11 24H2/25H2 and Server 2025 (affects postsetup.md:977, the "Sysprep snapin"; :995, "Snapins run under the service as SYSTEM")
- **Claim.** The report treats a FOG Sysprep snapin, which runs as SYSTEM, as a normal step, with no warning.
- **Why it is wrong.**
  - Microsoft: "Running `sysprep.exe` under the Local System account isn't supported. This process skips AppX registration for certain XAML packages, causing failures in apps that depend on them, such as `explorer.exe` and the Settings app."
  - Microsoft: "Known cases include third-party automation solutions ... that run Sysprep as system."
  - The article's resolution: "If you use a third-party product that runs `sysprep.exe` as System, contact the vendor to adjust their process."
- **Correct fact.** NTLike must not run `sysprep.exe` as SYSTEM on these builds: not from a FOG snapin, a SYSTEM scheduled task or SetupComplete. Run it from an elevated administrator session.
- **Source.** `[SUP] windows-client/setup-upgrade-and-drivers/sysprep-as-system-windows-11.md:20,24,36,38,93` (ms.date 05/28/2026).
- **Confidence:** H.

### C7. The FOG/fog-agent "retry on 2224" does not cover the hardening case (postsetup.md:703-705, :969, :989)
- **Claim.** Both agents retry without ACCT_CREATE on 2224, and "Since the reuse hardening, the retry succeeds only if one of the 0xaac conditions in 0.10 holds."
- **Why it is wrong.**
  - In Microsoft's sample of a policy-blocked reuse, the inner `NetUserAdd` fails with `0x8b0`, but the join returns `0xaac`. The log reads: "NetpProvisionComputerAccount: retry status of creating account: 0xaac", then "NetpJoinDomainOnDs: Function exits with status of: 0xaac", then "NetpDoDomainJoin: status: 0xaac".
  - Both agents key the retry on 2224 only. A reuse blocked by policy returns 2732, so no retry happens.
  - The report's claim that the retry succeeds when a reuse condition holds has no support in the sources.
- **Correct fact.**
  - NTLike should treat 2732 (`0xaac`, NERR_AccountReuseBlockedByPolicy) as terminal, report "account reuse blocked by policy", and show the documented fixes.
  - 2224 still occurs in other cases: the guidance table lists "0xaac or 0x8b0".
- **Sources.**
  - `[SUP] windows-server/active-directory/failure-when-you-use-an-existing-computer-account-to-join-a-domain.md:45,68-84,91-92`.
  - `[SUP] .../active-directory-domain-join-troubleshooting-guidance.md:67`.
  - `[FC] Modules/HostnameChanger/Windows/WindowsHostName.cs:157-167`.
  - `[FA] internal/provider/directoryjoin/reuse.go:5,20-25`, unchanged at origin/HEAD 069e8f3.
- **Confidence:** H for the codes. M for "never fires": this rests on one Microsoft sample and was not tested.

### C8. "Owned by the join account" is not the documented reuse condition (postsetup.md:705, :791)
- **Claim.** "Pre-stage computer objects owned by the join account". Also: "plus ownership of the pre-staged objects, which makes re-imaging pass the reuse check".
- **Why it is wrong.** Reuse is allowed only if one of these conditions holds:
  - the user attempting the operation "is the creator of the existing account";
  - the computer "is created by a member of domain administrators, enterprise administrators, or built-in administrators groups";
  - the object's **owner** is listed in the GPO "Domain controller: Allow computer account reuse during domain join", which needs updates from March 14, 2023 or later on all members and DCs.

  Ownership alone does not meet any of these. For example, ownership changed after another account created the object fails unless that owner is in the GPO list.
- **Correct fact.** Use one of these:
  - pre-stage the objects with the join account itself, which makes it the creator;
  - have a Domain Admins, Enterprise Admins or Administrators member create them;
  - list the owner in the GPO.

  The report's summary list at :47-53 is correct; only these two lines are wrong.
- **Source.** `[SUP] failure-when-you-use-an-existing-computer-account-to-join-a-domain.md:95-99,103-108`.
- **Confidence:** H for the wording. M for the consequence for transferred ownership, which was not tested.

### C9. FOS "Change hostname early" writes nothing for the `other` OS class (postsetup.md:868-869, :999-1000, :1025)
- **Claims.**
  - It runs for `xp|vista|winother|win7|winmodern|other`.
  - It writes under `ControlSet001` and `CurrentControlSet`.
  - `removeFosSecrets` was "not inspected".
- **Why it is wrong.**
  - **The `other` class writes nothing.** The partition loop runs for `other`, but `changeHostname` sets `regfile` only for `xp` and for `vista|winother|win7|winmodern`. With no hive file, `if [[ -e $regfile ]]` skips the write. FOS's own comment says so: "changeHostname() has no 99/other arm, so no registry is written for 99".
  - **Only ControlSet001 takes effect.** An offline SYSTEM hive has no `CurrentControlSet` key, because Windows creates that link at boot. So only the `ControlSet001` edits can apply.
  - **`removeFosSecrets` is resolved.** It only runs `rm -f /tmp/fogsecrets.vars /tmp/fogsecrets.raw`, on the FOS side, not on the Windows disk.
- **Correct fact.**
  - If NTLike relies on hostearly, the image must be registered in FOG with a Windows OS type, not "Other" (osid 99).
  - Treat the offline name as written to ControlSet001 only.
- **Source.** `[FOS] Buildroot/board/FOG/FOS/rootfs_overlay/usr/share/fog/lib/funcs.sh` (@6e5c1f2):
  - `:5-6`: hive paths.
  - `:2427-2434`: the `case` with no `other` arm.
  - `:2446`: `if [[ -e $regfile ]]`.
  - `:3904-3915`: the comment and the loop.
  - `:4697-4700`: `removeFosSecrets`.
- **Confidence:** H for the code. M for the CurrentControlSet point (general Windows knowledge, no primary source read).

### C10. `Install-WinGetPackage`: agreement switches are coming, so feature-detect them (postsetup.md:440, :447)
- **Claim.** The snippet calls `Install-WinGetPackage` with no agreement switches; the syntax was taken from master.
- **Why it is incomplete.**
  - Master (3cd3092, 2026-12-17) adds `-AcceptPackageAgreements` and `-AcceptSourceAgreements`: "In a non-interactive session, the agreements are currently accepted and shown as a warning. A future release will require this parameter instead."
  - The latest release tag, v1.30.320, has neither parameter. Neither does v1.28.240.
  - Hard-coding either form breaks on some module version: a parameter that does not exist fails binding, and a missing switch will be required in the future.
- **Correct fact.** Feature-detect: `$c = Get-Command Install-WinGetPackage; if ($c.Parameters.ContainsKey('AcceptPackageAgreements')) { $p.AcceptPackageAgreements = $true }`, and the same for `AcceptSourceAgreements`.
  - Mode, Scope, MatchOption, Source and `-Force` exist in both versions.
- **Sources.**
  - `[WG] src/PowerShell/Help/Microsoft.WinGet.Client/Install-WinGetPackage.md:25,35,88-93,107-113` (master).
  - `[WGREL] iwp-v1.30.320.md`: no match for "AcceptPackageAgreements".
- **Confidence:** H for the doc contents. M that the release-tag help matches the shipped module, which was not executed.

### C11. Invoke-RestMethod does not "carry the same warning" (postsetup.md:495)
- **Claim.** "Invoke-RestMethod carries the same warning (`Invoke-RestMethod.md:40-43`)."
- **Why it is wrong.**
  - The 5.1 IRM page has only the generic warning: "Script code in the web page might be run when the page is parsed. Use the `-UseBasicParsing` switch to avoid script code execution."
  - No part of the file mentions CVE-2025-54100, December 9 2025, KB5074596 or a confirmation prompt. Only the IWR page does.
- **Correct fact.** The documented prompt applies to Invoke-WebRequest. Prompt behaviour for IRM is undocumented. Still pass `-UseBasicParsing` to both.
- **Sources.** `[PSD] 5.1/Microsoft.PowerShell.Utility/Invoke-RestMethod.md:40-44`; `Invoke-WebRequest.md:40-63`.
- **Confidence:** H.

### C12. The legacy FOGService is delayed-auto, not auto (postsetup.md:189, :994)
- **Claim.** Re-enable it with `sc.exe config FOGService start= auto`.
- **Why it is wrong.** The MSI installs the service with `Start="auto"` and `<ServiceConfig DelayedAutoStart="yes" OnInstall="yes" OnReinstall="yes"/>`, which is Automatic (Delayed Start). `start= auto` changes the vendor's configuration.
- **Correct fact.**
  - Use `sc.exe config FOGService start= delayed-auto`. The sc page documents that value: "a service that starts automatically a short time after other auto services are started".
  - For `fog-agent`, plain `start= auto` is right, since its MSI uses Start=auto.
- **Sources.** `[FC] MSI/Files.wxs:71-77,95`; `[WSC] sc-config.md:18,28,43`.
- **Confidence:** H for the MSI configuration. M for exactly how `start= auto` interacts with the existing delayed flag (not tested).

### C13. The product-key warning rule is too broad (postsetup.md:113)
- **Claim.** "Warn when the preset's product key isn't a GVLK and the edition is a client edition other than Enterprise."
- **Why it is wrong.** Microsoft's fix is to "only specify volume license or retail product keys". Retail and MAK keys do not disable SetupComplete; only OEM-channel keys do. The rule as worded flags them too.
- **Correct fact.** Word the warning as "an OEM-channel key disables SetupComplete.cmd". A GVLK remains the documented safe choice.
  - This is a false-positive issue, not a failure.
- **Source.** `[SUP] mem/configmgr/client-management/configmgr-client-left-in-provisioning-mode.md:20-25,29`.
- **Confidence:** H.

### C14. Citation offsets and an incomplete list (postsetup.md:562, :565, :897, :937)
- **Line numbers.** `lpPassword: (non-null)` is at `failure-...md:44`, not `:43`. `dwJoinOptions: 0x403` is at `:45`, not `:44`.
- **Redirection exemptions.** The exempt list has six directories: `system32\catroot`, `catroot2`, `driverstore`, `drivers\etc`, `logfiles` and `spool` (`[W32] WinProg64/file-system-redirector.md:40-46`). The report lists three.
- **Confidence:** H.

---

## Doubtful (could not confirm, risky to hard-code)

- **D1. nltest English success string** (postsetup.md:660).
  - `Wait-NtlDomainController` returns only when the output contains "The command completed successfully".
  - NTLike's docs are written in French, so its target images are probably French too. I could not verify whether nltest's output is localized (a web search found no French sample). nltest's exit code is not documented in the sources read.
  - If the text differs, the function times out after 20 minutes and the join never runs.
  - Prefer language-neutral checks: the SRV lookup plus TCP 389/445 with `-InformationLevel Quiet`. Or verify the nltest exit code on an fr-FR image.
  - The English sample is at `[SUP] error-code-0x54b.md:147-159`.
  - **Confidence that this is a real risk:** M.
- **D2. fog-agent ImageState path.**
  - The agent still reads `SYSTEM\Setup\State` at origin/HEAD 069e8f3 (2026-12-21, tag v0.1.51): `cmd/fog-agent/setupstate_windows.go:11-14`, and `docs/install-windows.md:168` is unchanged.
  - No Microsoft primary source in the clones documents either path. The documented path rests on search snippets, plus a third-party script that runs `reg query "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Setup\State" /v ImageState` (massgravel `MAS_AIO.cmd:1611`, raw download).
  - Keep the disable-before-Sysprep recipe. **Confidence:** M.
- **D3. SetupComplete timing.**
  - The search snippets still contradict each other.
  - New evidence: while a task sequence started from SetupComplete.cmd runs, "Only the **Just a moment** screen is visible" (`[SUP] mem/configmgr/os-deployment/computer-hangs-task-sequence-debug-mode.md:25`). That fits "before the logon screen" on Windows 10. Nothing covers Windows 11.
  - The source says "Current versions of Windows 10" (`:23`). The report's "Windows 10 and later" (:28) is an extrapolation.
  - **Confidence:** M.
- **D4. `-NonInteractive` and the CVE-2025-54100 prompt** (postsetup.md:40-41).
  - `about_PowerShell_exe.md:235-240` says that, in general, confirmation prompts "result in statement terminating errors rather than hanging".
  - The IWR page does not say how this particular prompt behaves without interaction. KB5074596 (support.microsoft.com/KB/5074596, snippets only) warns about automation and recommends `-UseBasicParsing`.
  - Rely on `-UseBasicParsing`; keep `-NonInteractive` as a backstop. **Confidence:** M.
- **D5. "except on Enterprise editions and Windows Server operating systems"** (snippet only).
  - The windeploy log checks "Client OS detected" and "EnterpriseS or Enterprise or EnterpriseSN or EnterpriseN edition detected" (`os-deployment-task-sequence-not-continue.md:29-33`). That fits the exemption but does not state it.
  - **Confidence:** M.
- **D6. Firmware (MSDM) OEM key with no key in the unattend.**
  - Whether this triggers the `OEM license detected` skip is unverified.
  - The ConfigMgr fix is to specify a GVLK "in the locations where the OEM product key is specified" (`:49`). That suggests NTLike should always write a GVLK for non-Enterprise client images unless the user supplies a retail or MAK key.
  - **Confidence:** M.
- **D7. Answer-file naming rule** (postsetup.md:889).
  - The "windowsPE/offlineServicing: Autounattend.xml, other passes: Unattend.xml" sentence may belong to one row of the implicit-search table (the `\Sources` row) rather than apply globally.
  - The page could not be read (commercialization-public unreachable). Do not hard-code a per-pass rule without checking. **Confidence:** L.
- **D8. FirstLogonCommands behaviour.** Whether they run synchronously or asynchronously, whether they run elevated for an AutoLogon administrator, and whether AutoLogon element names changed in 24H2/25H2 rest on snippets only. This session's search results were worded inconsistently. **Confidence:** L to M.
- **D9. djoin details.** These remain unverified: the `/savefile` encoding, the `/printblob` output, `/requestodj` against a mounted image without `/localos`, and the numeric value of `NETSETUP_PROVISION_ROOT_CA_CERTS`. The windowsserverdocs tree has no djoin or nltest reference page; only `DirectAccess-Offline-Domain-Join.md` exists. **Confidence:** M to L.
- **D10. UnattendedJoin semantics.** These rest on snippets only: `AccountData` in specialize versus offlineServicing, which of Provisioning and Credentials wins, and the `TimeoutPeriodInMinutes` default. **Confidence:** M to L.
- **D11. Cmdlet details.** The ScheduledTasks parameters (`New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545'`, the settings switches) and the DnsClient and NetTCPIP property names could not be checked: the windows-powershell-docs repo was unreachable. **Confidence:** M.
- **D12. winget codes treated as "present"** (postsetup.md:453).
  - `0x8A15010D` means "Another version of this application is already installed." (`[WG] returnCodes.md:177`), not the requested version.
  - `0x8A15002B` means "No applicable update found" (`:60`) and only applies to upgrades.
  - If NTLike pins versions, do not map these to success blindly. **Confidence:** M (design point).
- **D13. Earlier unverified items still open.** These remain unverified, as the report itself says:
  - Squirrel as SYSTEM ending in a silent no-op (inferred from code).
  - Whether the specialize pass overwrites the FOS offline name.
  - Whether `Repair-WinGetPackageManager -AllUsers` works as SYSTEM during SetupComplete.
  - Whether a delayed `shutdown /r /t N` at the end of SetupComplete.cmd is safe.
  - Whether SetupComplete.cmd re-runs after each `sysprep /generalize /oobe` deployment.
  - The plaintext content of `unattend-original.xml` on 24H2, and the ACL on Panther.

---

## Confirmed key facts

**SetupComplete and Setup**
- **Path.** `%WINDIR%\Setup\Scripts\SetupComplete.cmd`, "in either the offline OS or the OS WIM image". ConfigMgr OSD does not allow a custom one. Source: `[SUP] mem/configmgr/os-deployment/osd-task-sequence-fails-error-80070005.md:52,62`.
- **OEM-key skip.** The skip log lines, the upgrade variant and the two quotes; the GVLK fix; `changepk.exe`/`slmgr.vbs`; the `OA3xOriginalProductKey` command; MOUPG lines in `%windir%\panther\Setupact.log`. Source: `os-deployment-task-sequence-not-continue.md:21-33,39,43,49,54,59,74-89`.
- **UnattendGC log.** Check `C:\Windows\Panther\UnattendGC\Setupact.log` to see whether SetupComplete ran. Source: `configmgr-client-left-in-provisioning-mode.md:29`.
- **Hidden programs.** Programs started from SetupComplete are hidden until the first restart. Source: `computer-hangs-task-sequence-debug-mode.md:23-27`.
- **Upgrade equivalents.** `/PostOOBE` and `/PostRollback`, and `PostOOBE=`/`PostRollback=` in SetupConfig.ini. Source: `[SUP] windows-client/setup-upgrade-and-drivers/error-0x800f0818-during-upgrade-to-windows-11.md:49,74-78`.
- **Drivers.** Installing drivers from SetupComplete is advised against. Source: `limitations-dollar-sign-winpedriver-dollar-sign.md:152`.
- **ImageState in netsetup.log.** `NetpProvGetWindowsImageState: IMAGE_STATE_COMPLETE.` Source: `domain-join-log-analysis.md:206,224`.

**Hooks**
- **RunOnce rules.** 260-character limit, indeterminate order, HKLM RunOnce for administrators only, `!` and `*` prefixes. Source: `[W32] SetupApi/run-and-runonce-registry-keys.md:13,23,26,28`.
- **KB2021405.** RunOnce and RunOnceEx may not execute for Standard Users, "by design". Source: `[SUP] windows-client/shell-experience/standard-user-cannot-run-commnad-via-runonce.md:24-39`.
- **Active Setup.** HKLM-to-HKCU copy, Version comparison, 8-digit limitation, values written, Wow6432Node and HKCU paths. Source: `[PSADT] Set-ADTActiveSetup.ps1:16,18,43,489-500,514-520`.

**Installers**
- **MSI return codes.** 0, 1602, 1603, 1605, 1618, 1619, 1625, 1633, 1638, 1641 and 3010, plus the "indicate success" sentence. Source: `[W32] Msi/error-codes.md:16,20,26,27,29,41,42,48,56,61,64,78`.
- **Restarts.** `/quiet` restarts "without displaying any prompt"; `/norestart` equals `REBOOT=ReallySuppress`. Source: `Msi/standard-installer-command-line-options.md:31-37,61-65`.
- **MSI logging.** `/L` flags, default `iwearmo`, the path must exist, `*` excludes v and x, `/l*vx`. Source: `Msi/command-line-options.md:59`.
- **Inno Setup.** The switches; `/NORESTART`; `/RESTARTEXITCODE`, where "By default, 0 is returned" and which is "Typically used along with /NORESTART"; exit codes 0-8. Source: `[RAW] inno-isetup.xml:4624-4691` plus the exit-code section.
- **NSIS.** `/S` (case sensitive), `/D` last and unquoted, `_?=`. Source: `[RAW] nsis-usage.but:92-113`, `nsis-silent.but`.
- **WiX Burn.** Engine switches in `[RAW] wix-core.cpp:1384-1497`. `/norestart` and `/log` come only from the bootstrapper application's HelpText (`wix-theme.wxl:16`).
- **Squirrel.** `-s` detection and the unelevated relaunch through Explorer that returns 0. Source: `[RAW] squirrel-winmain.cpp:77,114-122`.
- **Chocolatey.** Bootstrap commands and requirements. Source: `[CHOCO] setup.mdx:18-19,25,50,63,79-80,123,180,202`.

**winget**
- **SYSTEM context.** The CLI is unsupported as SYSTEM, and the module is the supported route. Source: `[WDD] hub/package-manager/winget/troubleshooting.md:101`; log path at `:27`.
- **Registration and platforms.** Registration at first logon; `Add-AppxPackage -RegisterByFamilyName ...`; platforms Windows 10, Windows 11 and Server 2025; bootstrap lines including `-Scope AllUsers`. Source: `index.md:10,14,17,37-46`.
- **Return codes.** All 26 table rows checked for hex, decimal, symbol and line. Source: `[WG] doc/windows/package-manager/winget/returnCodes.md` (ms.date 05/13/2026).
- **Module.** `Repair-WinGetPackageManager` syntax and admin requirement: `Repair-WinGetPackageManager.md:20-27,69-72`. Install-WinGetPackage values: see C10. `Succeeded()` means `Status == Ok`: `PSInstallResult.cs:35-133`.
- **Dependencies and provisioning.** VCLibs and UI.Xaml dependencies, the silent-failure caution, and the `Add-AppxProvisionedPackage` example: `[IOT] install-winget-windows-iot.md:29-78,90-95`. Per-user registration at logon: `[WG] doc/troubleshooting/README.md:37,39`.

**Windows PowerShell 5.1**
- **powershell.exe.** `-File` must be last; exit codes; `-Command` collapses codes to 1; `-ExecutionPolicy` sets the process scope only and does not override GPO; the `-NonInteractive` text. Sources: `[PSD] 5.1/.../about_PowerShell_exe.md:57-61,72-81,102-110,180-191,211-217,235-240`; `about_Execution_Policies.md:61-69,118-135,268-282`.
- **Encoding.** Non-ASCII `.ps1` needs UTF-8 with BOM; `Out-File`, `>` and `>>` write UTF-16LE; `Get-Content` reads ANSI by default; the transcript is UTF-8 with BOM. Source: `about_Character_Encoding.md:68-73,103,121,140-152`.
- **Start-Transcript.** Default path, ASCII fallback with `-Append`, the `Write-Information` caveat. Source: `Start-Transcript.md:44-48,56-58,302-307`.
- **Invoke-WebRequest.** The 5.1 syntax has no retry, SkipCertificateCheck, SslProtocol, Resume or Form parameters. The CVE-2025-54100 prompt text, the 2025-12-09 date, "no way to bypass this prompt without using the UseBasicParsing parameter", and KB5074596 are all on the page. Source: `Invoke-WebRequest.md:23-29,40-63,675-679`.
- **PS 7-only syntax and ServicePointManager.** Sources: `7.4 about_Operators.md:748`; `about_Pipeline_Chain_Operators.md:17-18`; `differences-from-windows-powershell.md:476,502,529,782,1011,1027,1038-1040`.
- **Sysnative.** Not usable by 64-bit applications. Source: `[W32] WinProg64/file-system-redirector.md:58`.

**Domain join**
- **Add-Computer.** Syntax, `-Options` values, JoinWithNewName set automatically, PasswordPass with a null user name, `-Server` FQDN since August 2024 (alias `DC`), aliases DomainCredential, DN, Domain and OU, PassThru type, Examples 9 and 10. Source: `[PSD] Add-Computer.md:20-23,164-209,255,272,346-409,454-466,583-585`.
- **Rename-Computer.** Credentials required on a domain member, the 63-character rule, "A restart is often required". Source: `Rename-Computer.md:87-90,158-160,213`.
- **NetJoinDomain.** Parameters and the flag values 0x1 to 0x10000000 in the report's table. Source: `[SDK] lmjoin/nf-lmjoin-netjoindomain.md:60,73,77,99-300`.
- **netsetup.log.** `%windir%\debug`, enabled by default; DC-locator flags `0x40001010`. Source: `domain-join-log-analysis.md:19,67`.
- **Account reuse.** The 0xaac/0x8b0 log lines, the lmerr table, the three conditions and the March 14, 2023 GPO. Source: `failure-...md:44-84,91-92,95-108`.
- **Error codes and ports.** The error-code table (0x569, 0xaac/0x8b0, 0x6BF, 0x6D9, 0xa8b, 0x40, 0x54b, 0x232A, 0x3a, 0x216d) and the ports: `troubleshooting-guidance.md:53-60,66-75`. The 0x216d log lines and causes: `status-code-0x216d-not-joined-domain.md:28-41,44-54`.
- **DC checks.** The Test-NetConnection and nltest samples and the SRV name: `error-code-0x54b.md:78-87,147-159,165`. DC discovery uses the DNS domain name, not the NetBIOS name: `domain-join-networking-errors.md:27-36`.
- **NetProvisionComputerAccount.** Flags, rights, the lowercase default password, the string form for an answer file, "treat as password", no lifetime limit, quota of 10, writable DC. Source: `nf-lmjoin-netprovisioncomputeraccount.md:88-140,168,319,322,327,331`.
- **NetRequestOfflineDomainJoin.** The image must be offline unless `NETSETUP_PROVISION_ONLINE_CALLER` (0x40000000) is set; UNC paths are allowed; the blob is "essentially in the clear". Source: `nf-lmjoin-netrequestofflinedomainjoin.md:82-99,182`.
- **djoin.** `/provision`, `/reuse`, `/requestodj ... /localos`, "Create child", "Add workstations to domain". Source: `[WSD] DirectAccess-Offline-Domain-Join.md:26-28,57,74,107,115,141,144`.
- **sc.exe.** The `start=` values, including `delayed-auto`, and the mandatory space after `=`. Source: `[WSC] sc-config.md:18,28,43`.

**Naming**
- NetBIOS 1 to 15 characters; disallowed characters; names of numerals only are banned; allowed DNS characters; 63 bytes per label; the "Windows doesn't permit computer names that exceed 15 characters" note; RFC 1123. Source: `naming-conventions-for-computer-domain-site-ou.md:45-66,81-105,115-127,147`.

**FOG and the unattend generator**
- **fog-agent.**
  - The MSI service `fog-agent` (Start=auto, argument `run`).
  - The ImageState read, where absent or a read error counts as finished.
  - winget handling: the glob, the working directory, the msstore refusal and the arguments.
  - The 2224 retry. NetJoinDomain is called with `lpServer` 0, the OU is dropped on retry, and `Reboot: true` is always reported.
  - `DsGetDcNameW` flags `0x40001011`.
  - Source: the `[FA]` files as cited in the report. Among those files, only `cmd/fog-agent/service_windows.go` changed at origin/HEAD 069e8f3: it adds a `serviceRunning` helper, and the service name is unchanged.
- **Legacy client.** `FOGService`; ADPass logged at `HostnameChanger.cs:71`; the 2224 and 2/50/1355 retries; `Power.Restart(... Delay)`. Source: `[FC] HostnameChanger.cs:56-86`; `WindowsHostName.cs:157-183,254`.
- **FOG server.**
  - Placeholder serial list and repeated-character rule: `[FS] SmbiosIdentity.php:110-139,234-253`.
  - `FOG_CHANGE_HOSTNAME_EARLY` default `'1'`: `schema.php:1049-1052`.
  - `hostearly=1`: `BootMenuBase.php:1007`.
  - Software runs before snapins: `Agent/State.php:56-58`.
  - `FOG_VERSION` 1.8.1: `System.php:71`.
- **Generator.**
  - Name validator and the TEMPNAME race: `[UG] modifier/ComputerName.cs:22-45,79-91`.
  - The 50 ms loop: `resource/SetComputerName.ps1:4-30`.
  - ASCII-only serialization: `Main.cs:1153-1169`.
  - Cached-file reload during specialize: `Main.cs:1285`.
  - `publicKeyToken`: `Components.cs:20-22`.
  - `HKU\DefaultUser` RunOnce: `UserOnce.cs:18`.
  - File encodings: `ExtractScripts.ps1:9-11`.
- **WDS lab (rgl).** "All credentials flow through the network in cleartext and are saved at `C:\Windows\Panther\unattend.xml` with read permissions for every user." Source: `windows-deployment-services-vagrant/README.md:64-65` (2021).

---

Notes worth remembering (from this review, not from user memory):
- The windowsserverdocs clone at /home/user/research-src/windowsserverdocs now also holds the windows-commands pages `exit.md`, `call.md`, `sc-config.md`, `echo.md`, `cmd.md`, `reg-query.md` and `reg-add.md`. The win32 clone now holds `SecAuthZ/sid-strings.md`.
- fog-agent origin/HEAD was 069e8f3 (2026-12-21, v0.1.51). The fetch did not touch the working tree, which is still at a4075ec.
