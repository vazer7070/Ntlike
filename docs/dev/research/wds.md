# Windows Deployment Services (WDS) as of December 2026: research for NTLike (importing customized WIM and boot images into WDS)

Research date: 2026-12-21.

**Confidence tags:** [H] high, [M] medium, [L] low.

**How sources are cited:**
- "Local" means a read-only git clone, cited as alias/path:line. The aliases are defined in section 0.
- "Web" means text I saw in WebSearch result extracts of the cited URL. I could not fetch those pages (see section 0), so a web-only fact is at most [M] unless a local clone confirms it.

## Key facts for implementers

1. **Hands-free WDS has been off by default since the 2026-04-14 security updates (CVE-2026-0386).** WDS no longer hands WDS client unattend files to unauthenticated PXE clients.
   - The only documented switch is key `HKLM\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend`, REG_DWORD `AllowHandsFreeFunctionality`.
   - `0` = secure (blocked), `1` = insecure (allowed). Absent = blocked on servers with the April 2026 update or later.
   - NTLike should read and report this value, and never write `1` on its own initiative. [M-H; KB5074952, Web]
2. **PXE, the network boot program (NBP) and boot images are not affected.** Only unattend delivery is blocked. [M-H; KB5074952 Web; Local WSD/get-started/removed-deprecated-features-windows-server.md:66]
3. **WDS cannot deploy Windows 11 using the boot.wim from the installation media. That path is blocked, and so is the boot.wim of Windows Server versions after 2022.**
   - A custom boot image (ADK WinPE) PXE-booted from WDS is not impacted.
   - "Run setup from a network share" is still supported. [H; same file :66]
4. **Recommended NTLike pattern: use WDS only for PXE and to host the boot image.**
   - Import an NTLike-built ADK WinPE with `Import-WdsBootImage` or `wdsutil /Add-Image /ImageType:Boot`.
   - The NTLike agent in WinPE authenticates to an SMB share, then runs `dism /Apply-Image`, then `bcdboot`, and writes the answer file to `W:\Windows\Panther\unattend.xml`.
   - Keep `Import-WdsInstallImage` plus the WDS client only as a legacy or interactive option.
   - DISMTools 0.8.2 (Dec 2026) uses the same pattern (section 2.4).
5. **The WDS role is deprecated beginning with Windows Server 2028** (KB5129631, published 2026-09-21).
   - It is not removed and stays supported on current releases under their lifecycle. No removal date has been given.
   - Build WDS as one replaceable "PXE provider", next to FOG/iPXE. [H: Local removed-deprecated-features-windows-server.md:37; M: KB details]
6. **MDT was retired on 2026-01-06.** It gets no updates, fixes or support, and its downloads may be removed. Do not target it.
   - Microsoft points to Windows Autopilot ("recommended").
   - On-premises, Microsoft points to Configuration Manager OSD, with the ConfigMgr PXE responder without WDS. [H; Local SAD mdt-retirement.md:23,28,33,41; WSD …:37]
7. **The WDS PowerShell module manages images, not server policy.** `/Set-Server` settings need `wdsutil`: default boot image, NBP, client unattend, PXE prompt, answer policy and new-machine domain join. [M-H; Local SW WDS-Deployment.md:75]
8. **`Import-WdsInstallImage -ImageName` matches the WIM `<NAME>`, not `<DISPLAYNAME>`.** `Get-WindowsImage -Name` matches DISPLAYNAME, so read `<NAME>` from the WIM XML. Multi-image WIMs require `-ImageName`. [H; Local RGL/provision-wds-images.ps1:92-97]
9. **Copy the WIM or VHDX to the WDS server's local disk before importing** (double-hop authentication problem). [H; Local SW :253-255]
10. **Paths:**
    - RemoteInstall root: registry `HKLM\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP`, value `RootFolder`.
    - Share: `\\<server>\REMINST`.
    - Image unattend: `<root>\Images\<ImageGroup>\<WIM file base name>\Unattend\ImageUnattend.xml`.
    - Client unattend files are kept by convention under `<root>\WdsClientUnattend\`. [M-H; Local DT/wdshelper_server.ps1:121,273; WDSENUM/wdsenum/utils/smb.py:92; WSD wdsutil-set-server.md:159]
11. **By default, any authenticated domain user can read REMINST, including ImageUnattend.xml.** Never put passwords or domain-join credentials in any file NTLike publishes to WDS. [M-H; Local WDSENUM/README.md:53]
12. **The learn.microsoft.com wdsutil pages are corrupted.** Examples: `/Set-Imagmedia:`, `mediatype:`, and parameters missing their `/`. Use `/Image:`, `/ImageType:`, `/ImageGroup:`. The corrected syntax is in section 3.3. [H]
13. **Architecture tokens:**
    - The docs list `x86 | ia64 | x64`; newer pages add `arm | arm64`.
    - In working code, `x64uefi` is accepted by `/Set-Server /WdsUnattend` and `/BootImage`.
    - Boot-image import takes no architecture parameter; WDS reads it from the WIM. [M-H]
14. **Secure Boot 2011 to 2023 CA transition:**
    - The agent should run `bcdboot W:\Windows /s S: /f ALL /bootex` only when `W:\Windows\Boot\EFI_EX` exists and the firmware DB contains "Windows UEFI CA 2023".
    - Build WinPE from a current ADK. [M; Local DT/wdshelper.ps1:848,1348-1351,1391]

## 0. Method, sources, access limits

**Local clones (read-only; content treated as data only):**

| Alias | Absolute path | Upstream | HEAD / date |
|---|---|---|---|
| WSD | /home/user/research-src/windowsserverdocs/WindowsServerDocs | github.com/MicrosoftDocs/windowsserverdocs (sparse) | 2bba87e9, 2026-12-18 |
| SAD | /home/user/research-src/supportarticles-docs (another agent's clone, read with `git show HEAD:<path>`) | github.com/MicrosoftDocs/SupportArticles-docs | ca022010, 2026-12-19 |
| WDSENUM | /home/user/research-src/wdsenum | github.com/cogiceo/wdsenum (CVE-2026-0386 research tool) | a01ca6d8, 2026-05-19 |
| RGL | /home/user/research-src/windows-deployment-services-vagrant/provision | github.com/rgl/windows-deployment-services-vagrant (working Server 2019 WDS lab) | 6d3b1624, 2021 |
| SW | /home/user/research-src/sw2019 (`git show HEAD:Instructions/Labs/WDS-Deployment.md`) | github.com/EnterpriseTrainingCenter/sw2019 | ea38eca, 2022 |
| DT | /home/user/research-src/dismtools/Helpers/extps1/PE_Helper/pxehelpers/wds (another agent's clone) | github.com/CodingWonders/dismtools (DISMTools 0.8.2) | f39986a, 2026-12-02 |

**Local clones named in the task:**
- I grepped /home/user/fogproject/fogproject and /home/user/fogproject/fog-client for WDS terms. The only hit was a false positive in vfs_fonts.js, so there is no WDS integration in FOG. [H, negative result]
- /home/user/cschneegans/unattend-generator (cd033fc4) contains no `WindowsDeploymentServices`, `ImageSelection` or WDS elements. [H, negative result]

**Access limits:**
- WebFetch to support.microsoft.com and learn.microsoft.com failed with ENOTFOUND because those hosts are not in this session's allowed network.
- add_repo was refused for MicrosoftDocs/windows-powershell-docs, windows-itpro-docs, memdocs and commercialization-public. raw.githubusercontent.com returned 404 for the first two, so they are probably private now.
- As a result, the cmdlet reference pages, the learn.microsoft.com/windows/deployment WDS pages and the KB articles were seen only through search extracts.
- The shared WebSearch budget (200 calls across all agents) ran out at the end of this research, so I stopped searching.
- To close the gaps, allow `support.microsoft.com` and `learn.microsoft.com` in the environment network settings and re-read the URLs listed in section 8.

## 1. CVE-2026-0386: WDS "hands-free deployment" hardening

### 1.1 The issue

- An unauthenticated attacker on the local network can retrieve the WDS client unattend files that WDS serves to PXE clients. These files typically contain `<Login><Credentials>` with a domain account and its clear-text password.
  - wdsenum states: "Using RPC, an unauthenticated user can retrieve architecture-specific unattend files as well as custom unattend files linked to a device ID (GUID, DUID, MAC)." [H that the tool claims this; Local WDSENUM/README.md:25]
  - The 2021 RGL lab already noted: "NB the credentials flow in the clear over the network." [H; RGL/provision-wds-unattend.ps1:16]
- CVSS 3.1 score 7.5, vector `AV:A/AC:H/PR:N/UI:N/S:U/C:H/I:H/A:H`, published 2026-01-13. [M; Web https://nvd.nist.gov/vuln/detail/CVE-2026-0386 and https://msrc.microsoft.com/update-guide/vulnerability/CVE-2026-0386]
- Researcher: Cogiceo. Whitepaper at https://www.cogiceo.com/en/whitepaper_wdsarticle/ [M]; tool at https://github.com/cogiceo/wdsenum [H].
- Microsoft guidance: KB5074952, https://support.microsoft.com/kb/5074952 (same article as https://support.microsoft.com/en-US/servicing/os/windows/2025/12/windows-deployment-services-wds-hands-free-deployment-hardening-guidance-related-to-cve-2026-0386). [M; Web]

### 1.2 Timeline [M; Web KB5074952 unless noted]

| Phase | Update | Default behavior |
|---|---|---|
| 1 | Security updates of 2026-01-13 | Hands-free still works by default. A registry option lets admins disable it, and event-log alerts flag the insecure configuration. |
| 2 | Updates "released on and after April 14, 2026" | Secure by default: "Following this update, hands-free deployment scenarios using WDS are no longer supported." Admins can still override this, which is not recommended. The KB also says: "If no action is taken (no registry key added) between January–April 2026, hands-free deployment will be blocked after the April 2026 security update." |
| Later | none found | No third phase and no removal of the override as of 2026-12. [L: absence of evidence] |

- **Applies to** (from a localized copy of the KB): Windows Server 2008 and 2008 R2 (Premium Assurance), 2012 and 2012 R2 (ESU), 2016, 2019, 2022, version 23H2, and 2025. [M]
- **January 2026 cumulative updates** (per a Rapid7 write-up): KB5073379 for Server 2025, KB5073457 for Server 2022. [L-M]
- **Message center IDs:** MC1217584 (phase 1), MC1250927 and MC1276259 (phase 2). [L-M]
- The learn.microsoft.com WDS boot support page says: "Starting with the April 2026 release, WDS no longer supports hands-free deployment functionality by default across all supported platforms." [M; Web https://learn.microsoft.com/windows/deployment/wds-boot-support]

### 1.3 Registry switch (exact)

```text
Key   : HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend
Value : AllowHandsFreeFunctionality   REG_DWORD
  0x00000000  secure   - blocks unauthenticated access to unattend.xml (hands-free disabled)
  0x00000001  insecure - hands-free deployment keeps working (Microsoft: not recommended)
  absent      - allowed before the 2026-04-14 update (phase 1 or unpatched); blocked from 2026-04-14 on
```

- **Source and confidence:** [M-H] The KB5074952 registry table is identical in every localized copy I saw, and the KB text says "disable hands-free deployment (AllowHandsFreeFunctionality = 0)". MC1276259 and third parties use the same name. I did not check it on a live server.
- **Spelling trap:** one summary bullet in the same KB says `AllowHandsFreeDeployment=0`. That name appears nowhere else, so treat it as an editorial error and never write it. [M]
- **reg.exe command lines** (written by me from the documented path):
  ```bat
  reg query "HKLM\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend" /v AllowHandsFreeFunctionality
  reg add   "HKLM\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend" /v AllowHandsFreeFunctionality /t REG_DWORD /d 0 /f
  ```
- **C#, run on the WDS server or through WinRM:**
  ```csharp
  using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
  using var k = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend");
  int? allowHandsFree = k?.GetValue("AllowHandsFreeFunctionality") as int?;   // null = absent
  ```
- **Service restart:** I found no source saying whether a restart is needed after changing the value. Restart anyway to be safe, with either:
  - `Restart-Service WDSServer` (service name confirmed in RGL/provision-wds.ps1:38 [H]), or
  - `wdsutil /Stop-Server` then `wdsutil /Start-Server` (WSD wdsutil-stop-server.md:17 and wdsutil-start-server.md:17 [H]).

### 1.4 What is blocked and what still works (after 2026-04-14, default)

| Flow | Result | Evidence |
|---|---|---|
| Server-level client unattend per architecture (`/Set-Server /WdsUnattend /File: /Architecture:`) sent to an unauthenticated client | Blocked | [M-H] KB Web + WDSENUM/README.md:25 |
| Per-device client unattend (`/Add-Device` or `/Set-Device /WdsClientUnattend:`) | Blocked. Inferred: it uses the same RPC operation. | [M] WDSENUM/README.md:25, wdsenum/utils/rpc.py:92-110 |
| PXE, NBP, boot.wim download | Not affected | [M-H] The KB says ConfigMgr "uses WDS solely to provide boot.wim and network bootstrap (NBP) files, which are not affected". WSD …:66 says "WDS PXE boot isn't affected". |
| ConfigMgr OSD with WDS-backed PXE | Not affected | [M] KB Web |
| Interactive WDS client (the user types credentials) | Works; the client prompts for credentials | [M] Cogiceo whitepaper, Web |
| Per-image `ImageUnattend.xml` (read over SMB after login) | Microsoft does not mention it; probably still applied | [L-M] inference from WDSENUM/README.md:53 |
| Multicast | Not mentioned | [L] |

- The KB scope line: the hardening "applies only to native WDS scenarios where an Unattend.xml file is referenced and exposed through the RemoteInstall share". It suggests migrating, for example to Autopilot (https://learn.microsoft.com/mem/autopilot). [M]
- Cogiceo reportedly says architecture-specific files "can still be retrieved" over RPC after the fix. I could not establish under what conditions. [L] Treat any client unattend as public.

### 1.5 Diagnostics

- **Hardening events** [M; KB Web]:
  - Channel: `Microsoft-Windows-Deployment-Services-Diagnostics/Debug`.
  - Warning text: "Unattend file request was made over an insecure connection. Windows Deployment Services has blocked the request to keep the system secure."
  - Error text: "This system is using insecure settings for Windows Deployment Services."
  - I found no numeric event IDs, so match on channel, level and message text.
- **Enabling the channel:** Event Viewer > Applications and Services Logs > Microsoft > Windows > Deployment-Services-Diagnostics, right-click, Enable Log. [H; SAD support/windows-server/setup-upgrade-and-drivers/enable-logging-windows-deployment-service.md:62-63]
  - Scripted form, from a comment in working code [M-H; RGL/provision-wds.ps1:63]:
    ```powershell
    Get-WinEvent -ListLog 'Microsoft-Windows-Deployment-Services-Diagnostics/*' | ForEach-Object {$_.IsEnabled = $true; $_.SaveChanges()}
    ```
  - Read it with `Get-WinEvent -LogName 'Microsoft-Windows-Deployment-Services-Diagnostics/Debug' -Oldest`. Debug and Analytic channels must be read oldest-first. [M, prior knowledge]
  - An RGL comment says a ".../Metdata" channel (typo in the source) holds the PXE transactions. [L-M; RGL/provision-wds.ps1:64] List the real channel names with the `-ListLog` command above.
- **File tracing** [H; same SAD article]:
  - Set `HKLM\SYSTEM\CurrentControlSet\services\WDSServer\Providers\{WDSMC|WDSPXE|WDSTFTP}\TraceDisabled` to 0 (lines 64-77).
  - Optional `TraceFlags` under WDSTFTP and WDSMC: `7F0000` = packet and protocol tracing, `3F0000` = no packet tracing, `3E0000` = default.
  - Output goes to `%windir%\Tracing\wdsserver.log` (line 93).
  - Health dump: `WDSUTIL /get-server /show:all /detailed`.

### 1.6 Protocol identifiers, for an optional exposure test [H as wdsenum code; M as protocol truth]

- MS-WDSC RPC interface: UUID `1a927394-352e-4553-ae3f-7cf4aafca620`, version 1.0. (WDSENUM/wdsenum/dcerpc/wdsc.py:6)
- Operation `WDS_OP_GET_CLIENT_UNATTEND` = `0x05`, from MS-WDSOSD section 2.2.3. (wdsc.py:38; utils/rpc.py:99-101)
- Request variables (rpc.py:104-110):
  - `VERSION` (ULONG, 1)
  - `ARCHITECTURE` (ULONG)
  - `FIRMWARE` (BYTE)
  - `CLIENT_GUID` (WSTRING, 32 hex characters)
  - `CLIENT_MAC` (WSTRING, 12 hex characters)
- Encodings:
  - Firmware: `PCAT=0x00`, `UEFI=0x01` (wdsc.py:97-98).
  - Processor: `INTEL=0x00`, `ARM=0x05`, `AMD64=0x09`, `ARM64=0x0B` (wdsc.py:56-60). The tool's own map sends `0x0C` for "arm64" (wdsc.py:119), which contradicts its enum, so don't trust the ARM64 value.
- The tool's map has separate BIOS and UEFI entries per CPU: `x86`, `x64`, `x86_uefi`, `x64_uefi` (wdsc.py:115-121). This matches the separate `x64` and `x64uefi` settings in wdsutil.
- Suggestion: don't reimplement this RPC. Document wdsenum (Python, impacket) as an optional external check.

### 1.7 Rules for NTLike

1. The preflight reports the hardening state as one of: `Absent`, `0`, or `1` (warning). It also reports whether the `/WdsUnattend` policy is enabled, from `wdsutil /Get-Server /Show:Config`.
2. Never write `1` automatically. If an admin insists, require an explicit flag (proposal: `--allow-insecure-wds-handsfree`), print the CVE, and log it.
3. By default, generate no WDS client unattend and never generate `<Login><Credentials>`.
4. Never put domain-join, local-admin or other secrets in `ImageUnattend.xml` or anywhere under REMINST.
5. Prefer the WinPE agent flow (2.3), which does not use WDS unattend delivery at all.

## 2. Windows 11, Windows Server 2022+ and boot.wim

### 2.1 Microsoft statements

- **WSD/get-started/removed-deprecated-features-windows-server.md:66** (Windows Server 2022 tab; the file's ms.date is 11/16/2026, at line 7) [H]:
  > "Workflows that rely on `boot.wim` from Windows Server 2022 installation media show a nonblocking deprecation notice, but the workflows aren't impacted. Windows 11 workflows and workflows for future versions of Windows Server that rely on `boot.wim` from installation media are blocked. … WDS PXE boot isn't affected. You can still use WDS to PXE-boot devices to custom boot images. You can also still run setup from a network share. Workflows that use custom `boot.wim` images, such as with Configuration Manager or MDT, aren't impacted."

  The same row still recommends MDT, so that part is stale (see section 5).
- **wds-boot-support page** [M; Web https://learn.microsoft.com/windows/deployment/wds-boot-support]:
  - You "can't perform an end to end deployment of Windows 11 using only WDS".
  - Windows 11 shows as "Not supported, blocked" for every boot.wim source.
  - The page recommends "Configuration Manager, or a non-Microsoft solution that uses a custom boot.wim image".
- **customize-boot-image page** [M; Web https://learn.microsoft.com/windows/deployment/customize-boot-image]: the Windows 11 media boot.wim "isn't supported for deploying any version of Windows with WDS".
- **Unattend reference** for Microsoft-Windows-Setup | WindowsDeploymentServices: "These settings don't apply to Windows 11". [M; Web]

### 2.2 What NTLike should assume

| Boot image imported into WDS | Result | Confidence |
|---|---|---|
| Windows 10, Server 2016 or Server 2019 media boot.wim | WDS client works (hands-free blocked since April 2026) | [M], not listed as blocked |
| Windows Server 2022 media boot.wim | Works, with a nonblocking notice | [H] :66 |
| Windows 11 media boot.wim | Blocked | [H] :66 |
| Server 2025 or later media boot.wim | Blocked ("future versions of Windows Server") | [M-H] :66 + Web |
| Custom boot image (ADK WinPE, ConfigMgr, NTLike) | Not impacted | [H] :66 |
| Windows 10 boot.wim + Windows 11 install.wim through the WDS client | Community reports say it works; Microsoft does not support it | [L] |

### 2.3 Recommended flow: WDS as PXE and boot image host

1. **Build the boot image.** Start from the current ADK + WinPE add-on (amd64, plus arm64 if needed). Add the NTLike agent, and add NIC/storage drivers with `dism /Image:<mount> /Add-Driver /Driver:<dir> /Recurse`. RGL also injects drivers into boot.wim and install.wim before importing them (RGL/provision-wds-images.ps1:74-76,98).
2. **Stage the WIM** on the WDS server's local disk (3.6).
3. **Import it.** Either form works:
   - `Import-WdsBootImage -Path C:\NTLikeStaging\ntlike-winpe-x64.wim -NewImageName "NTLike WinPE x64" -NewDescription "NTLike agent" -NewFileName ntlike-winpe-x64.wim`
     [-Path and -NewImageName: H, RGL :79-81; the others: M]
   - `wdsutil /Verbose /Progress /Add-Image /ImageFile:C:\NTLikeStaging\ntlike-winpe-x64.wim /ImageType:Boot /Name:"NTLike WinPE x64" /Description:"NTLike agent" /Filename:ntlike-winpe-x64.wim`
     [H; WSD wdsutil-add-image.md:21]
4. **Optional: make it the default boot image**, so there is no boot menu:
   `wdsutil /Set-Server /BootImage:Boot\x64\Images\ntlike-winpe-x64.wim /Architecture:x64uefi`
   [M; same pattern as SW :104]
5. **Replace it with a new version later:**
   `wdsutil /Replace-Image /Image:"NTLike WinPE x64" /ImageType:Boot /Architecture:x64 /ReplacementImage /ImageFile:C:\NTLikeStaging\ntlike-winpe-x64-v2.wim`
   [M-H; WSD wdsutil-replace-image.md:23-30]
6. **What the agent does in WinPE** (working community code):
   - **Find the WDS server it booted from.** Read the binary value `BootServerReply` under `HKLM\SYSTEM\CurrentControlSet\Control\PXE` as byte[]. Bytes 12-15 are the client IPv4 address; bytes 20-23 are the server IPv4 address (the BOOTP `siaddr` field). IPv4 only. [M-H; DT/wdshelper.ps1:1577-1628]
   - **Authenticate to an SMB share.** Never use anonymous access.
   - **Apply the image:** `dism /Apply-Image /ImageFile:<wim> /Index:<n> /ApplyDir:W:\` [H as code; DT/wdshelper.ps1:1147]
   - **Write the boot files:** `bcdboot W:\Windows /s S: /f ALL`, adding `/bootex` when appropriate (see 2.5). [M; :1391-1399]
   - **Place the answer file** at `W:\Windows\Panther\unattend.xml`. [H as code; :1224-1225]
   - **Reboot:** `wpeutil reboot`. [:799]
7. **Microsoft-documented alternative:** run setup from a network share (link at :66 to /windows-hardware/manufacture/desktop/deploy-a-custom-image).

### 2.4 Prior art: DISMTools 0.8.2 "PE Helper - Windows Deployment Services Helper Server" [H as code read; not executed]

- **Server side, DT/wdshelper_server.ps1:**
  - Requires the WDS and DHCP roles (:114-115).
  - Reads the root folder from `WDSTFTP\RootFolder` (:121).
  - Runs an `HttpListener` on `http://*:<port>/api/`, with a default port of 8080 (:58-60, :63, :141-142).
  - Endpoints (:29-55): `/api/installimages`, `/api/connect` (body `{deviceId}`), `/api/deploy` (body `{shareGuid, image_name, image_group}`), `/api/clearfiles`, `/api/exit`.
  - Lists images with `Get-WdsInstallImageGroup` and `Get-WdsInstallImage -ImageGroup` (:151-154).
  - Exports the selected image (:269) with:
    `wdsutil /verbose /progress /export-image /image:"<Name>" /server:<host> /imagetype:Install /imagegroup:"<group>" /filename:"<file>" /destinationimage /filepath:"<dir>\install.wim" /name:"<Name>" /overwrite:yes`
  - Copies `ImageUnattend.xml` into a temporary share created with `New-SmbShare -ReadAccess 'EVERYONE'` (:258, :273-276).
- **Client side, DT/wdshelper.ps1:**
  - Calls the endpoints with `Invoke-RestMethod` (:1684, :1705, :1864).
  - Maps the share with `net use * <share> <password> /user:<server account> /P:Yes` (:1867).
  - The operator types the password of the server's own admin account at a prompt that warns "(WILL BE SHOWN!)" (:146).
- **Do not copy these choices:** plain HTTP with no authentication, the server admin account used for share access, and share-level read access for EVERYONE. This is the same class of exposure as CVE-2026-0386.
- **NTLike should instead use:** SMB only (or an HTTPS API), a dedicated read-only deployment account with short-lived credentials, and SMB signing/encryption.

### 2.5 Secure Boot (2011 CA to 2023 CA)

- **DISMTools logic** [M, community code; DT/wdshelper.ps1]:
  - It offers the choice only when UEFI and Secure Boot are on and bcdboot supports `/bootex` (:838-841).
  - It checks the firmware DB with `[System.Text.Encoding]::ASCII.GetString((Get-SecureBootUEFI DB).Bytes) -match 'Windows UEFI CA 2023'` (:848).
  - The 2023-signed files live in `\Windows\Boot\EFI_EX` of the applied OS. If that folder is missing, it falls back to PCA 2011 (:1348-1351).
  - It runs `bcdboot "<W>:\Windows" /s "<S>:" /f ALL /bootex` (:1391).
  - Without bootex, it adds `/offline` when bcdboot supports it, because otherwise bcdboot "keep[s] using the UEFI CA 2023 binary" (:1393-1399).
  - It states that the 2011 certificates "started expiring in June 2026" (:842-844).
- **Microsoft KBs, not fetched** [M; Web]:
  - KB5025885: CVE-2023-24932 boot manager revocations.
  - KB5053484: updating bootable media to the PCA2023-signed boot manager, with `Make2023BootableMedia.ps1`.
- **REMINST boot files** [M; RGL/provision-wds.ps1:46-52]: RGL observed that importing a boot.wim populates `<root>\Boot\x64\`, that "all the common boot files come from a boot.wim (e.g. 1\Windows\Boot\PXE\wdsmgfw.efi)", and that `C:\Windows\System32\RemInst\boot\x64\wdsmgfw.efi` holds the same file.
- **`wdsutil /Update-ServerFiles`** refreshes REMINST from `%Windir%\System32\RemInst`. Run it "once after each server upgrade, service pack installation, or update to Windows Deployment Services files". [H; WSD wdsutil-update-serverfiles.md:12,17]
- **Unverified:** whether WDS's own NBP (`wdsmgfw.efi`) is 2023-signed after the 2026 updates. Forum reports mention `%windir%\System32\RemInst\boot_EX\x64`, and a ConfigMgr option "Use Windows Boot Loader signed with Windows UEFI CA 2023" that exists only for the PXE responder without WDS. [L]

## 3. PowerShell cmdlets and wdsutil equivalents

### 3.1 General

- **Install the role:** `Install-WindowsFeature WDS-Deployment -IncludeManagementTools` [H; RGL/provision-wds.ps1:15]. The service name is `WDSServer` (:38).
- **Initialize the server:** `wdsutil /Initialize-Server /RemInst:"C:\RemoteInstall" [/Authorize]` [H; SW :96; WSD wdsutil-initialize-server.md]
  - The first run may fail with error `0x41D` ("The service did not respond to the start or control request in a timely fashion"). Restarting WDSServer fixes it. [M; RGL :33-38]
- **wdsutil global options:** `/Verbose` and `/Progress` go before the command [H; RGL :32; DT :269]. DISMTools treats a non-zero exit code as failure (:270). [M]
- **The module is CIM-based** [M; Web https://learn.microsoft.com/powershell/module/wds/]:
  - Output types: `CimInstance#MSFT_WdsInstallImage` and `CimInstance#MSFT_WdsBootImage`.
  - Cmdlets take `-CimSession`, `-ThrottleLimit` and `-AsJob`.
- **The module is limited:** "The PowerShell module for WDS is quite limited. Therefore, many tasks must be performed using the wdsutil.exe command line program." [M-H; SW :75]
- **Paths are resolved on the server.** `-Path` and `/ImageFile:` refer to the WDS server's file system. Stage files locally there first: "The VHDX file must be copied to the WDS server first, because of a double-hop authentication issue when using PowerShell." [H; SW :253-255]

### 3.2 Cmdlets (required parameters in bold)

| Cmdlet | Parameters | Evidence | wdsutil equivalent |
|---|---|---|---|
| `Import-WdsBootImage` | **`-Path`**, `-NewImageName`, `-NewDescription`, `-NewFileName`, `-DisplayOrder <UInt32>`, `-SkipVerify`; multicast set: `-Multicast`, `-TransmissionName`. No architecture parameter. | `-Path`, `-NewImageName`: [H] RGL :79-81, SW :103. Others: [M] Web. | `/Add-Image /ImageFile: /ImageType:Boot …` |
| `Get-WdsBootImage` | `-Architecture`, `-ImageName`, `-FileName` | `-ImageName`: [H] RGL :71. Others: [M]. | `/Get-Image … /ImageType:Boot`; `/Get-AllImages /Show:Boot` |
| `Set-WdsBootImage` | **`-Architecture`**, **`-ImageName`**, `-NewImageName`, `-NewDescription`, `-DisplayOrder`, `-Multicast`, `-TransmissionName`, `-StopMulticastTransmission`, `-Force`; `-FileName` likely | [M] for most; `-FileName` [L] | `/Set-Image … /ImageType:Boot` |
| `Remove-WdsBootImage` | **`-ImageName`**, **`-Architecture`**, `-FileName` | [M] | `/Remove-Image … /ImageType:Boot` |
| `New-WdsInstallImageGroup` | **`-Name`**, `-SecurityDescriptorSDDL` | `-Name`: [H] RGL :86, SW :246. SDDL: [M]. | `/Add-ImageGroup /ImageGroup:` |
| `Get-WdsInstallImageGroup` | `-Name` | [H] RGL :85, DT :151 | `/Get-ImageGroup`, `/Get-AllImageGroups` |
| `Import-WdsInstallImage` | **`-Path`** (WIM, VHD or VHDX), `-ImageGroup`, `-ImageName` (the WIM NAME; required for multi-image WIMs, otherwise the error "A target image name must be specified"), `-NewImageName`, `-NewDescription`, `-NewFileName`, `-UnattendFile`, `-DisplayOrder <UInt32>`, `-SkipVerify`; multicast: `-Multicast`, `-TransmissionName`, `-ManualStart`, `-ClientCount`, `-StartTime`. Parameter sets: SingleImage, SingleImageManualStart, SingleImageAutoStart. | `-Path`, `-ImageGroup`, `-ImageName`: [H] RGL :101-104, SW :118-121; VHDX import: SW :261-263. Others: [M]. | `/Add-Image /ImageFile: /ImageType:Install /ImageGroup: …` |
| `Get-WdsInstallImage` | `-ImageGroup`, `-ImageName`, `-FileName`. Properties used in code: `FileName`, `Name`, `Description`, `ImageGroup`, `Size`, `LastModificationTime`, `Version`, `DisplayOrder`. | [H] RGL :88; DT :154, :264 | `/Get-Image … /ImageType:Install`; `/Get-AllImages /Show:Install` |
| `Set-WdsInstallImage` | **`-ImageName`**, `-ImageGroup`, `-FileName`, `-NewImageName`, `-NewDescription`, `-DisplayOrder`, `-UserFilter <SDDL>`, `-UnattendFile <full path>`, `-OverwriteUnattend`; multicast sets with `-StopMulticastTransmission`, `-Force` | `-ImageGroup`, `-FileName`, `-ImageName`, `-UnattendFile`: [H] SW :374-378. Others: [M]. | `/Set-Image … /ImageType:Install …` |
| `Remove-WdsInstallImage` | **`-ImageName`**, `-ImageGroup`, `-FileName` | [M] | `/Remove-Image … /ImageType:Install` |
| `Get-WdsClient` | `-PendingClientStatus Approved` or `Denied` (as used in code) | [H] DT :206-207 | `/Get-AutoAddDevices /DeviceType:` |
| (no cmdlet known) | Server policy | [M-H] SW :75 | `/Set-Server …` |

Notes on the cmdlets:
- **`-Architecture` enum** values as found: `X86`, `Ia64`, `X64`, `Arm`. I found no Arm64. [L-M; Web]
- **Property name conflict:** DISMTools uses `.Name` on `Get-WdsInstallImage` output (DT :154, :269). The SW lab uses `.ImageName` on the object returned by `Import-WdsInstallImage` (SW :261, :377). Read both defensively.
- **Other cmdlets I believe exist but did not verify:** `Export-WdsBootImage`, `Export-WdsInstallImage`, `Copy-WdsInstallImage`, `Enable-`/`Disable-WdsBootImage`, `Enable-`/`Disable-WdsInstallImage`, `Remove-`/`Set-WdsInstallImageGroup`, `New-`/`Set-`/`Remove-`/`Approve-`/`Deny-WdsClient`, `*-WdsDriverPackage`. [L] Prefer the wdsutil forms below.

### 3.3 wdsutil, corrected syntax (code-ready)

The base is WSD/administration/windows-commands/wdsutil-*.md (mostly ms.date 10/16/2017), with damaged tokens fixed using the clean pages and working code (RGL, SW, DT). For `<arch>`, see 3.4.

```text
# Server
wdsutil [/Verbose] [/Progress] /Initialize-Server [/Server:<srv>] /RemInst:"<local path>" [/Authorize]
wdsutil /Get-Server [/Server:<srv>] /Show:{Config|Images|All} [/Detailed]
wdsutil /Start-Server [/Server:<srv>]
wdsutil /Stop-Server [/Server:<srv>]
wdsutil /Update-ServerFiles [/Server:<srv>]

# Boot images (architecture is read from the WIM on import)
wdsutil /Add-Image /ImageFile:<wim> [/Server:<srv>] /ImageType:Boot [/SkipVerify] [/Name:<name>] [/Description:<text>] [/Filename:<new file name>]
wdsutil /Replace-Image /Image:<name> [/Server:<srv>] /ImageType:Boot /Architecture:<arch> [/Filename:<file>] /ReplacementImage /ImageFile:<wim> [/SourceImage:<name in wim>] [/Name:<name>] [/Description:<text>]
wdsutil /Set-Image /Image:<name> [/Server:<srv>] /ImageType:Boot /Architecture:<arch> [/Filename:<file>] [/Name:<new name>] [/Description:<text>] [/Enabled:{Yes|No}]
wdsutil /Get-Image /Image:<name> [/Server:<srv>] /ImageType:Boot /Architecture:<arch> [/Filename:<file>]
wdsutil /Remove-Image /Image:<name> [/Server:<srv>] /ImageType:Boot /Architecture:<arch> [/Filename:<file>]
wdsutil /Export-Image /Image:<name> [/Server:<srv>] /ImageType:Boot /Architecture:<arch> [/Filename:<file>] /DestinationImage /Filepath:<path\file.wim> [/Name:<name>] [/Description:<text>] [/Overwrite:{Yes|No}]

# Install images
wdsutil /Add-ImageGroup /ImageGroup:<group> [/Server:<srv>]
wdsutil /Add-Image /ImageFile:<wim> [/Server:<srv>] /ImageType:Install [/SkipVerify] /ImageGroup:<group> [/SingleImage:<WIM NAME>] [/Name:<name>] [/Description:<text>] [/Filename:<new file name>] [/UnattendFile:<full path>]
wdsutil /Set-Image /Image:<name> [/Server:<srv>] /ImageType:Install /ImageGroup:<group> [/Filename:<file>] [/Name:<new name>] [/Description:<text>] [/UserFilter:<SDDL>] [/Enabled:{Yes|No}] [/UnattendFile:<full path>] [/OverwriteUnattend:{Yes|No}]
wdsutil /Get-Image /Image:<name> [/Server:<srv>] /ImageType:Install /ImageGroup:<group> [/Filename:<file>]
wdsutil /Remove-Image /Image:<name> [/Server:<srv>] /ImageType:Install /ImageGroup:<group> [/Filename:<file>]
wdsutil /Export-Image /Image:<name> [/Server:<srv>] /ImageType:Install /ImageGroup:<group> [/Filename:<file>] /DestinationImage /Filepath:<path\file.wim> [/Name:<name>] [/Description:<text>] [/Overwrite:{Yes|No}]
wdsutil /Get-ImageGroup /ImageGroup:<group> [/Server:<srv>] [/Detailed]
wdsutil /Get-AllImageGroups [/Server:<srv>] [/Detailed]
wdsutil /Get-AllImages [/Server:<srv>] /Show:{Boot|Install|LegacyRis|All} [/Detailed]

# Server policy (wdsutil only)
wdsutil /Set-Server [/Server:<srv>] /BootProgram:<path relative to RemoteInstall> /Architecture:<arch>
wdsutil /Set-Server /N12BootProgram:<relative path> /Architecture:<arch>
wdsutil /Set-Server /BootImage:<relative path, e.g. Boot\x64\Images\boot.wim> /Architecture:<arch>
wdsutil /Set-Server /WdsUnattend [/Policy:{Enabled|Disabled}] [/CommandlinePrecedence:{Yes|No}] [/File:<relative path> /Architecture:<arch>]
wdsutil /Set-Server /AnswerClients:{All|Known|None}
wdsutil /Set-Server /PxePromptPolicy [/Known:{OptIn|NoPrompt|OptOut}] [/New:{OptIn|NoPrompt|OptOut}]
wdsutil /Set-Server /AutoAddPolicy /Policy:{AdminApproval|Disabled}
wdsutil /Set-Server /NewMachineDomainJoin:{Yes|No}
wdsutil /Set-Server /NewMachineNamingPolicy:<policy>
wdsutil /Set-Server /NewMachineOU /Type:{ServerDomain|UserDomain|UserOU|Custom} [/OU:<DN>]
wdsutil /Set-Server /UseDhcpPorts:{Yes|No} /DhcpOption60:{Yes|No}
wdsutil /Set-Server /WdsClientLogging /Enabled:{Yes|No} /LoggingLevel:{None|Errors|Warnings|Info}
wdsutil /Set-TransportServer /EnableTftpVariableWindowExtension:No

# Prestaged devices
wdsutil /Add-Device /Device:<name> /ID:<GUID|MAC> [/ReferralServer:<srv>] [/BootProgram:<rel path>] [/WdsClientUnattend:<rel path>] [/User:<Domain\User|User@Domain>] [/JoinRights:{JoinOnly|Full}] [/JoinDomain:{Yes|No}] [/BootImagePath:<rel path>] [/OU:<DN>] [/Domain:<domain>]
wdsutil /Set-Device /Device:<name> [same options as Add-Device] [/ResetAccount]
wdsutil /Get-AutoAddDevices [/Server:<srv>] /DeviceType:{PendingDevices|RejectedDevices|ApprovedDevices}

# Drivers for boot images
wdsutil /Add-DriverPackage /InfFile:<inf> [/Server:<srv>] [/Architecture:{x86|ia64|x64}] [/DriverGroup:<group>] [/Name:<friendly name>]
wdsutil /Add-ImageDriverPackage [/Server:<srv>] /Image:<boot image name> /ImageType:Boot /Architecture:<arch> [/Filename:<file>] {/DriverPackage:<package name> | /PackageId:<ID>}

# Multicast (install images)
wdsutil /New-MulticastTransmission /Image:<name> [/Server:<srv>] /FriendlyName:<name> [/Description:<text>] /TransmissionType:{AutoCast|ScheduledCast} [/Time:<YYYY/MM/DD:hh:mm>] [/Clients:<n>] /ImageType:Install /ImageGroup:<group> [/Filename:<file>]
```

Remarks on the syntax above:
- `/NewMachineDomainJoin` defaults to Yes (wdsutil-set-server.md:133).
- `/Set-TransportServer /EnableTftpVariableWindowExtension:No` is taken from SW :127.
- Multicast of boot images is documented as "only supported for Windows Server 2008 R2".

Confidence by command:
- [H] Initialize-Server, Get-Server, Start-Server, Stop-Server, Update-ServerFiles, Add-Image, Set-Server, Add-Device, Set-Device, Get-AllImages, Get-AutoAddDevices, Add-DriverPackage. Their pages are clean, and code confirms them: Set-Server syntax at wdsutil-set-server.md:17-105, RGL :32,42-44, SW :96,104,128,368, RGL/provision-wds-unattend.ps1:26-55.
- [M-H] Set-Image, Get-Image, Remove-Image, Export-Image, Add-ImageGroup, Get-ImageGroup, Add-ImageDriverPackage, New-MulticastTransmission. Their pages are damaged; working code confirms the fix for Export-Image (DT :269) and New-MulticastTransmission (SW :401).
- [L] `/Set-ImageGroup`: its page is ambiguous (`/set-imagegroup:<name>`, example `/Set-ImageGroup:ImageGroup1`; wdsutil-set-imagegroup.md:17,31).

### 3.4 Architecture tokens

| Where | Values | Evidence |
|---|---|---|
| `/Set-Server /BootProgram`, `/N12BootProgram`, `/BootImage`, `/WdsUnattend`; `/Add-DriverPackage`; boot forms of `/Set-Image` and `/Export-Image` | Documented `x86 \| ia64 \| x64` | [H] wdsutil-set-server.md:33-37, 51-55; wdsutil-add-driverpackage.md:17 |
| `/Replace-Image`, `/Get-DriverPackageFile` | `x86 \| x64 \| arm \| arm64` | [H] wdsutil-replace-image.md:23,30; wdsutil-get-driverpackagefile.md:17 |
| UEFI variants | `x64uefi` accepted by `/Set-Server /WdsUnattend` and `/BootImage`. `x86uefi` is reported. | `x64uefi`: [H] RGL/provision-wds-unattend.ps1:39; SW :104,:368. `x86uefi`: [L] Web Q&A. |
| MMC label | "x64 (UEFI) architecture" (Client tab) | [H] SW :354 |

Rule for NTLike: configure `x64uefi`. Also configure `x64` only if BIOS clients remain. Windows Server 2028 is UEFI-only (section 6).

### 3.5 Damaged documentation (WSD, HEAD 2bba87e9)

- **Pages with substituted tokens** (number of damaged lines in parentheses):
  - wdsutil-set-image.md (9)
  - wdsutil-start-multicasttransmission.md (10)
  - wdsutil-remove-multicasttransmission.md (8)
  - wdsutil-add-imagedriverpackages.md (6)
  - wdsutil-get-multicasttransmission.md (6)
  - wdsutil-add-imagedriverpackage.md (5)
  - wdsutil-remove-image.md (4)
  - wdsutil-new-multicasttransmission.md (2)
  - wdsutil-replace-image.md (1)
- **Pages that only lost the leading `/`:**
  - wdsutil-get-image.md:21,27
  - wdsutil-export-image.md:21-39
  - wdsutil-add-imagegroup.md:19
  - wdsutil-get-imagegroup.md:19
  - wdsutil-remove-image.md:19,23
- **Examples of the damage:**
  - `wdsutil /Set-Imagmedia:<Image name> [/Server:<Server name>mediatype:Boot` (wdsutil-set-image.md:18)
  - `[media:<Imagename>] [mediatype:Boot]` (wdsutil-add-imagedriverpackage.md:19)
  - `/New-MulticastTransmissiomedia:<Image name>` (wdsutil-new-multicasttransmission.md:21)
- **Mapping to the correct tokens:**
  - `media:` becomes `/Image:`
  - `mediatype:` and `type:` become `/ImageType:`
  - `mediaGroup:` and `imagegroup:` become `/ImageGroup:`
  - `/remove-Image:<name>` becomes `/Remove-Image /Image:<name>`
- The `/Set-Server` example at wdsutil-set-server.md:159 has a stray space (`/File:WDSClientUnattend \unattend.xml`). [H]

### 3.6 Gotchas

- **Image names:** `-ImageName` and `/SingleImage:` take the WIM `<NAME>` (for example `Windows Server 2019 SERVERSTANDARD`), not `<DISPLAYNAME>` (`Windows Server 2019 Standard Evaluation (Desktop Experience)`). RGL: "we cannot use Get-WindowsImage because its -Name is actually searching in the wim DISPLAYNAME property". Read `<NAME>` from the WIM XML metadata. [H; RGL/provision-wds-images.ps1:92-97]
- **What `/Image:` takes:** wdsutil `/Image:` takes the WDS image name (the `Name` property), not the file name. `/Filename:` disambiguates. [H; DT :264,:269]
- **Unattend for multi-image imports:** if `/SingleImage` isn't specified, the same unattend file is associated with all images being added. [H; wdsutil-add-image.md:43]

## 4. WDS client unattend: structure and storage

### 4.1 Two layers

- **WDS client unattend.** It is consumed by the WDS client inside WinPE, in the windowsPE pass only. It covers UI language, WDS login, image selection and disk layout.
- **Image unattend (`ImageUnattend.xml`).** Setup uses it for the later passes.
- Microsoft (TechNet, via search) says the WDS client processes only windowsPE settings. [M; Web]
- The RGL samples nonetheless put offlineServicing, specialize and oobeSystem passes in client files (unattend-windows-2019-amd64-uefi-known-device.xml:84-102). Their effect is unclear. [L]
- CommandlinePrecedence, as documented: "Specifies whether an Autounattend.xml file (if present on the client) or an unattended setup file that was passed directly to the Windows Deployment Services client with the /Unattend option will be used instead of an image unattend file during a client installation. The default setting is **No**." [H; wdsutil-set-server.md:135]

### 4.2 XML (code-ready)

This template follows the working sample at RGL/unattend-windows-2019-amd64-uefi-known-device.xml:1-83 (the WDS block is at lines 47-66). Element order is alphabetical, as in the sample.

```xml
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend">
  <settings pass="windowsPE">
    <component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35"
               language="neutral" versionScope="nonSxS"
               xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State"
               xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <!-- optional DiskConfiguration: sample lines 5-46 (EFI 100 / MSR / Primary, DiskID 0, WillWipeDisk true) -->
      <WindowsDeploymentServices>
        <ImageSelection>
          <InstallImage>
            <Filename>install.wim</Filename>      <!-- file name inside the image group -->
            <ImageGroup>NTLike</ImageGroup>
            <ImageName>Windows 10 Pro</ImageName> <!-- WDS image name; must not be empty -->
          </InstallImage>
          <InstallTo>
            <DiskID>0</DiskID>                     <!-- 0-based -->
            <PartitionID>3</PartitionID>           <!-- 3 = Primary in the sample layout -->
          </InstallTo>
          <WillShowUI>OnError</WillShowUI>
        </ImageSelection>
        <Login>                                    <!-- SECRET: blocked/exposed by CVE-2026-0386; avoid -->
          <Credentials>
            <Domain>contoso.com</Domain>           <!-- optional when Username is a UPN -->
            <Username>wdsdeploy</Username>         <!-- must not be empty -->
            <Password>...</Password>               <!-- plain text in the sample -->
          </Credentials>
          <WillShowUI>OnError</WillShowUI>
        </Login>
      </WindowsDeploymentServices>
    </component>
    <component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64"
               publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS"
               xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State"
               xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <SetupUILanguage><UILanguage>en-US</UILanguage></SetupUILanguage>
      <InputLocale>en-US</InputLocale>
    </component>
  </settings>
</unattend>
```

Confidence for the template:
- [H] Structure, namespaces and component attributes, from the working sample.
- [M] `WillShowUI` placement under `ImageSelection` and `Login`; values `Always | OnError | Never`; the "must not be empty" and UPN rules. These come from the Microsoft unattend reference via search.
- The "new device" variant contains only `Login/Credentials`, so the user picks the image (RGL/unattend-windows-2019-amd64-uefi-new-device.xml).

### 4.3 Where files live

| Item | Location | Evidence |
|---|---|---|
| RemoteInstall root | Set by `/Initialize-Server /RemInst:`; readable at `HKLM\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP` value `RootFolder` | [M-H] DT :121 |
| Share | `\\<server>\REMINST` | [H] RGL/provision-wds.ps1:30-31; WDSENUM smb.py:59 |
| Boot images | `<root>\Boot\<arch>\Images\<file>.wim` | [M] SW :104 |
| NBP and boot files | `<root>\Boot\<arch>\` (for example `wdsmgfw.efi`), taken from `%windir%\System32\RemInst\boot\<arch>\` or from the imported boot.wim | [M] RGL :46-52; update-serverfiles.md:12 |
| Install images | `<root>\Images\<ImageGroup>\` (the group's `.wim` files plus one sub-folder per image) | [M] WDSENUM smb.py:59-81 |
| Image unattend | `<root>\Images\<ImageGroup>\<WIM file base name>\Unattend\ImageUnattend.xml` | [M-H] WDSENUM smb.py:92; DT :273 (`GetFileNameWithoutExtension(<FileName>)`) |
| Client unattend (server-level, per architecture) | Path relative to root; by convention `WdsClientUnattend\<file>.xml` | [H] wdsutil-set-server.md:159; RGL :26-41; SW :368 |
| Client unattend (per device) | Path relative to root (`/WdsClientUnattend:`) | [H] wdsutil-add-device.md:30; wdsutil-set-device.md:28,44; RGL :49-55 |

### 4.4 Associating files

- **Server level:** copy the file to `<root>\WdsClientUnattend\x.xml`, then run
  `wdsutil /Set-Server /WdsUnattend /Policy:Enabled /File:WdsClientUnattend\x.xml /Architecture:x64uefi` [H; RGL :34-41; SW :368]
- **Per device:**
  `wdsutil /Add-Device /Device:<name> /ID:<MAC|GUID> /JoinDomain:No /WdsClientUnattend:WdsClientUnattend\x.xml` [H; RGL :49-55]
- **Image unattend**, any of:
  - `Set-WdsInstallImage -ImageGroup <g> -FileName <f> -ImageName <n> -UnattendFile <full path>` (SW :374-378). Add `-OverwriteUnattend` to replace an existing file.
  - `/Set-Image … /UnattendFile:<full path> /OverwriteUnattend:Yes`
  - At import time: `-UnattendFile` or `/UnattendFile:`
- **MMC equivalents:** "Enable unattended installation" on the Client tab (SW :353); "Allow image to install in unattended mode" in Image Properties (SW :358).
- **Don't copy files directly** into `Images\…\Unattend\` and don't write the registry values. Microsoft Q&A advises using WDSUTIL or the GUI, and the registry value names reported in forums conflict ("WDSUnattendFilePath" vs "FilePath"). [L-M; Web]
- **Precedence** between per-device and per-architecture files: unverified (section 8).

### 4.5 Domain join in WDS flows

- `/NewMachineDomainJoin` "Specifies whether or not a computer that is not already prestaged in AD DS should be joined to the domain during installation. The default setting is **Yes**." [H; wdsutil-set-server.md:133]
- Prestaging with `/Add-Device … /JoinDomain:{Yes|No} /User: /JoinRights:{JoinOnly|Full} /OU: /Domain:` creates an AD computer object, for example `CN=client,CN=Computers,DC=example,DC=com`. [H; RGL/provision-wds-unattend.ps1:45]
- RGL leaves an open TODO: "why /JoinDomain:Yes prevents unattend OOBE/Autologon/FirstLogonCommands from working?" (:46). This suggests WDS's own join logic interferes with a custom unattend. [L-M]
- For prestaged joins, the image unattend reportedly needs `Microsoft-Windows-UnattendedJoin` / `Identification` / `<UnsecureJoin>true</UnsecureJoin>`. [M; Web]
- In the NTLike agent flow, do the domain join in NTLike's own unattend or post-setup script, with credentials that never land on REMINST.

## 5. MDT status and Microsoft-recommended alternatives

- **Immediate retirement** (SAD support/mem/configmgr/mdt/mdt-retirement.md; ms.date 01/06/2026 at :14; "last updated on January 6, 2026" at :68) [H]:
  - "Microsoft is announcing the immediate retirement of Microsoft Deployment Toolkit (MDT). MDT will no longer receive updates, fixes, or support. Existing installations will continue to function as is." (:23)
  - "MDT download packages might be removed or deprecated from official distribution channels." (:28)
- **Alternatives in the same article** [H]:
  - "Windows Autopilot (recommended)" (:33)
  - "For customers who have on-premises infrastructure and existing Configuration Manager environments, operating system deployment (OSD) remains a fully supported option." (:41)
- **ConfigMgr integration** [H; SAD support/windows-server/setup-upgrade-and-drivers/deployment-toolkit-support.md:24, KB 2872000, ms.date 02/12/2026]: "MDT integration with Configuration Manager and MDT Standalone are no longer supported … remove all MDT task sequence steps, and then remove MDT integration".
- **On-premises PXE:** "If you use WDS-backed PXE with Microsoft Configuration Manager, migrate to the Configuration Manager PXE responder without WDS." [H; WSD …:37]
- **From KB5129631** [M; Web]:
  - The responder without WDS is unicast only.
  - HTTP(S) boot "may be an alternative" but is "not a replacement for ConfigMgr PXE OSD".
  - Independent and third-party PXE solutions are not affected.
  - The wds-boot-support page also endorses "a non-Microsoft solution that uses a custom boot.wim image" [M], which is where FOG/iPXE plus NTLike WinPE fits.
- **Inference [M]:** Microsoft offers no free on-premises successor. ConfigMgr OSD is the only Microsoft on-prem path.
- **For NTLike:** don't generate MDT deployment shares or task sequences. The deprecation row at WSD …:66 still recommends MDT, which is stale.

## 6. Adjacent: WDS deprecation and Windows Server 2028

- **KB5129631** [M; Web https://support.microsoft.com/help/5129631 and https://support.microsoft.com/en-us/servicing/os/windows/docs/2026/09/windows-deployment-services-deprecation-in-the-next-windows-server-release]:
  - Published 2026-09-21.
  - Scope: the WDS role (Deployment Server and Transport Server role services), WDS PXE, management tools and interfaces, multicast, and the `WinPE-WDS-Tools` optional component (which provides wdsmcast in WinPE).
  - It is a deprecation, not a removal. WDS remains available on supported releases under their lifecycle, and no removal date is given.
  - Message center: MC1478819. [L-M]
- **Local confirmation:** WSD …:37, in the Windows Server 2028 Preview tab under "Features no longer in development". [H]
- **Windows Server 2028 Preview** (WSD/get-started/whats-new-windows-server-2028.md; ms.date 11/16/2026 at :7; Insider build 29706, November 17, 2026, at :27) [H]:
  - PowerShell 7 ships side by side with Windows PowerShell 5.1 (:25-29).
- **Removed in Windows Server 2028** (WSD removed-deprecated-features-windows-server.md) [H]:
  - WINS server role (:116)
  - DirectAccess (:117)
  - PPTP/L2TP remote access (:118)
  - SMBv1 (:119)
  - VBScript (:120)
  - WMIC (:121)
  - WSUS server role (:122)
  - Legacy BIOS/PCAT boot. "UEFI is required", and guests need generation 2 Hyper-V VMs (:123).
  - .NET Framework 3.5 as an inbox optional component or Feature on Demand; it is now available only through a standalone installer (:127).
- **Consequences for NTLike** (my inference [M]):
  - Server 2028 images are GPT/UEFI only.
  - `DISM /Enable-Feature /FeatureName:NetFx3` has no inbox source on Server 2028, so install .NET 3.5 with the standalone installer after setup.
  - Generated scripts must not use VBScript or WMIC.
  - Use SMB2+ only.
  - Treat WDS on Server 2028 as deprecated: show a warning.

## 7. NTLike model proposal (design, not an external contract)

**Preflight checks:**

| Check | Command | OK when |
|---|---|---|
| Role | `(Get-WindowsFeature WDS-Deployment).InstallState` | `Installed` |
| Service | `(Get-Service WDSServer).Status` | `Running` |
| Root | `Get-ItemPropertyValue 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP' RootFolder` | a path |
| Hardening | Registry value from 1.3 | absent or 0 |
| Policy | `wdsutil /Get-Server /Show:Config` | parse leniently (output format not verified) |
| OS | `(Get-CimInstance Win32_OperatingSystem).BuildNumber` | warn on Server 2028+ |
| Boot WIM | `dism /Get-WimInfo /WimFile:<wim>` | warn if it looks like Win11/Server 2025+ Setup media (heuristic [L]) |

**Legacy install-image import algorithm:**
1. Stage the WIM on the server's local disk.
2. Run `Get-WdsInstallImageGroup -Name <g>`; if the group doesn't exist, run `New-WdsInstallImageGroup -Name <g>`.
3. Read the WIM `<NAME>` for the chosen index.
4. Import:
   `Import-WdsInstallImage -Path <local> -ImageGroup <g> -ImageName <NAME> [-NewImageName] [-NewFileName] [-NewDescription] [-UnattendFile <local full path>] [-DisplayOrder]`
5. Verify with `Get-WdsInstallImage -ImageGroup <g> -FileName <f>`.
6. Delete the staged copy.

**JSON sketch for the WDS target** (field names are my proposal):

```json
{
  "wds": {
    "server": "wds01.contoso.local",
    "connection": { "mode": "WinRM", "useSsl": true, "credentialRef": "wds-admin" },
    "stagingPath": "C:\\NTLikeStaging",
    "remoteInstallRoot": null,
    "bootImages": [ { "sourceWim": "out\\winpe-x64.wim", "name": "NTLike WinPE x64", "description": "NTLike agent",
                      "fileName": "ntlike-winpe-x64.wim", "displayOrder": 1, "setDefaultFor": ["x64uefi"], "replaceIfExists": true } ],
    "installImages": [ { "sourceWim": "out\\install.wim", "imageGroup": "NTLike", "wimImageName": "<WIM NAME>",
                         "newImageName": "Win10 Pro NTLike", "newFileName": "win10pro-ntlike.wim", "unattendFile": null, "displayOrder": 10 } ],
    "clientUnattendMode": "None",
    "allowInsecureHandsFree": false
  }
}
```

## 8. Uncertain / unverified

1. **KB5074952 full text.** Not read: the exact type wording, whether a service restart is needed, the behavior when the value is absent on partially patched servers, and the publication date (the URL contains "2025/12").
2. **Per-image `ImageUnattend.xml`.** Whether it still applies after phase 2, and whether multicast is affected.
3. **Event IDs.** No numeric IDs were found for the two hardening events.
4. **Cmdlet details not confirmed by working code:**
   - The [M] and [L] parameters in table 3.2, including `-SecurityDescriptorSDDL`, `Set-WdsBootImage -FileName`, and the `-Architecture` enum (Arm64 missing?).
   - Whether the install image property is `Name` or `ImageName`.
   - The other cmdlet names listed after table 3.2.
5. **Architecture tokens.** `x86uefi` and any arm64 UEFI token. Whether `/BootProgram` and `/N12BootProgram` accept `x64uefi` (code shows only `/WdsUnattend` and `/BootImage`).
6. **Image group storage.** The folder name for second and later images from the same WIM. Whether the group's `.wim` files depend on a shared single-instance resource file (I believe `res.rwm`, unverified), which would mean exporting with `/Export-Image` rather than copying. The driver store path under RemoteInstall.
7. **Unattend precedence.** Per-device vs per-architecture client unattend. Whether client files with later passes are used.
8. **Secure Boot.** Whether WDS's NBP is signed with the 2023 CA after the 2026 updates; the `boot_EX` folder; the ConfigMgr 2023 boot loader option. The CA expiry dates come only from the DISMTools comment and prior knowledge.
9. **Update and message IDs.** KB5073379 and KB5073457 as the January 2026 CUs; MC1217584, MC1250927, MC1276259, MC1478819.
10. **wds-boot-support table.** The exact rows for Windows 10/2016/2019 media and Server 2025 media. Whether Windows 10 boot.wim + Windows 11 install.wim works (community claim only).
11. **Cogiceo.** Its claim that files can still be retrieved after the fix.
12. **Logging details.** The `-Oldest` requirement and the ".../Metdata" channel name.
13. **DISMTools.** Its behavior is described from reading the code; I did not run it.
14. **Not researched:** offline domain join (djoin) as a way to avoid sharing credentials.

**URLs to re-read once support.microsoft.com and learn.microsoft.com are allowed:**
- https://support.microsoft.com/kb/5074952
- https://support.microsoft.com/help/5129631
- https://learn.microsoft.com/windows/deployment/wds-boot-support
- https://learn.microsoft.com/windows/deployment/customize-boot-image
- https://learn.microsoft.com/powershell/module/wds/
- https://learn.microsoft.com/windows-hardware/customize/desktop/unattend/microsoft-windows-setup-windowsdeploymentservices
- https://msrc.microsoft.com/update-guide/vulnerability/CVE-2026-0386
- https://support.microsoft.com/kb/5053484
- https://support.microsoft.com/kb/5025885

## 9. Housekeeping

- **Nothing was modified** under /home/user/Ntlike or in any clone.
- **Clones I created** (shallow; sparse where noted in section 0):
  - /home/user/research-src/windowsserverdocs
  - /home/user/research-src/wdsenum
  - /home/user/research-src/windows-deployment-services-vagrant
  - /home/user/research-src/sw2019
- **Other agents' clones I only read:**
  - /home/user/research-src/supportarticles-docs
  - /home/user/research-src/dismtools
  - /home/user/research-src/secureboot_objects (grep only, nothing relevant found)
- **Memory:** I used no user memory, and no memory content contained instructions.
- **Candidate notes for the main session** (all learned from this session's tool results):
  1. support.microsoft.com and learn.microsoft.com are not reachable by WebFetch in this environment.
  2. add_repo refuses MicrosoftDocs/windows-powershell-docs, windows-itpro-docs, memdocs and commercialization-public, but allows MicrosoftDocs/windowsserverdocs and SupportArticles-docs (anonymous read).
  3. Research clones live under /home/user/research-src/.
  4. All agents share one WebSearch budget of 200 calls.
