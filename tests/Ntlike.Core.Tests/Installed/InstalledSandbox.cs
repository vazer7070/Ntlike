using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;

namespace Ntlike.Core.Tests.Installed;

/// <summary>
/// Ordinateur Windows simulé, qui garde son état d'une exécution à l'autre : le vrai script (<see cref="InstalledScript"/>) y tourne avec
/// <c>pwsh</c>. Registre, applications, capacités, fonctionnalités, tâches et pilotes sont des doublures ; les fichiers sont vrais.
/// </summary>
internal sealed class InstalledSandbox : IDisposable
{
    private const string FakeRegistry = """
        Add-Type -TypeDefinition @'
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;
        using System.Text;

        namespace Ntlike.Offline
        {
            public static class Registry
            {
                public static bool Online;
                private static readonly SortedDictionary<string, SortedDictionary<string, Data>> Keys = new SortedDictionary<string, SortedDictionary<string, Data>>(StringComparer.OrdinalIgnoreCase);

                public static void Load(string file)
                {
                    foreach (string line in File.ReadAllLines(file))
                    {
                        string[] f = line.Split('\t');
                        CreateKey(f[0]);
                        if (f.Length < 4) { continue; }
                        string text = f[3].Replace("\\n", "\n");
                        Keys[f[0]][f[1]] = f[2] == "d" ? new Data(4, BitConverter.GetBytes(int.Parse(text)))
                            : f[2] == "m" ? new Data(7, Encoding.Unicode.GetBytes(text.Replace("\n", "\0") + "\0\0"))
                            : f[2] == "s" ? new Data(1, Encoding.Unicode.GetBytes(text + "\0"))
                            : f[2] == "x" ? new Data(2, Encoding.Unicode.GetBytes(text + "\0"))
                            : new Data(f[2] == "b" ? 3 : int.Parse(f[2]), Convert.FromHexString(text));
                    }
                }

                private sealed class Data
                {
                    public readonly int Type;
                    public readonly byte[] Bytes;

                    public Data(int type, byte[] bytes) { Type = type; Bytes = bytes; }

                    public object Value
                    {
                        get
                        {
                            string text = Type == 1 || Type == 2 || Type == 7 ? Encoding.Unicode.GetString(Bytes) : null;
                            return Type == 4 ? (object)BitConverter.ToInt32(Bytes, 0) : Type == 7 ? text.Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries) : text != null ? (object)text.TrimEnd('\0') : Bytes;
                        }
                    }
                }

                public static void Save(string file)
                {
                    List<string> lines = new List<string>();
                    foreach (var key in Keys)
                    {
                        lines.Add(key.Key);
                        foreach (var value in key.Value)
                        {
                            object v = value.Value.Value;
                            int type = value.Value.Type;
                            string kind = type == 1 ? "s" : type == 2 ? "x" : type == 3 ? "b" : type == 4 ? "d" : type == 7 ? "m" : type.ToString();
                            string text = v is string[] ? string.Join("\n", (string[])v) : v is byte[] ? Convert.ToHexString((byte[])v) : v.ToString();
                            lines.Add(key.Key + "\t" + value.Key + "\t" + kind + "\t" + text.Replace("\n", "\\n"));
                        }
                    }
                    File.WriteAllLines(file, lines);
                }

                public static bool Exists(string key) { return Keys.ContainsKey(Check(key)); }

                public static string[] SubKeys(string key)
                {
                    string prefix = Check(key) + "\\";
                    return Keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.IndexOf('\\', prefix.Length) < 0).Select(k => k.Substring(prefix.Length)).ToArray();
                }

                public static string[] ValueNames(string key) { return Exists(key) ? Keys[key].Keys.ToArray() : new string[0]; }

                public static object Read(string key, string name)
                {
                    Data data;
                    return Exists(key) && Keys[key].TryGetValue(name, out data) ? data.Value : null;
                }

                public static byte[] ReadBytes(string key, string name, out int type)
                {
                    Data data;
                    type = 0;
                    if (!Exists(key) || !Keys[key].TryGetValue(name, out data)) { return null; }
                    type = data.Type;
                    return data.Bytes;
                }

                // Copie d'une ruche : une comparaison lit celle du profil par défaut.
                public static void Copy(string from, string to)
                {
                    CreateKey(to);
                    foreach (string key in Keys.Keys.Where(k => k.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)).ToArray())
                    {
                        CreateKey(to + key.Substring(from.Length));
                        foreach (var value in Keys[key]) { Keys[to + key.Substring(from.Length)][value.Key] = value.Value; }
                    }
                }

                // Ruche d'un Windows éteint : ses clés ne se lisent sous un nom que pendant qu'elle y est chargée.
                public static void Move(string from, string to)
                {
                    foreach (string key in Keys.Keys.Where(k => k.Equals(from, StringComparison.OrdinalIgnoreCase) || k.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)).ToArray())
                    {
                        Keys[to + key.Substring(from.Length)] = Keys[key];
                        Keys.Remove(key);
                    }
                }

                public static void CreateKey(string key)
                {
                    Check(key);
                    for (int i = key.IndexOf('\\'); ; i = key.IndexOf('\\', i + 1))
                    {
                        string part = i < 0 ? key : key.Substring(0, i);
                        if (!Keys.ContainsKey(part)) { Keys[part] = new SortedDictionary<string, Data>(StringComparer.OrdinalIgnoreCase); }
                        if (i < 0) { return; }
                    }
                }

                public static void Write(string key, string name, object value)
                {
                    CreateKey(key);
                    Keys[key][name] = value is int ? new Data(4, BitConverter.GetBytes((int)value)) : value is string[] ? new Data(7, Encoding.Unicode.GetBytes(string.Join("\0", (string[])value) + "\0\0")) : new Data(1, Encoding.Unicode.GetBytes((string)value + "\0"));
                }

                public static void WriteBytes(string key, string name, int type, byte[] data)
                {
                    CreateKey(key);
                    if (Keys[key].ContainsKey("REFUS")) { throw new InvalidOperationException("Accès refusé"); }
                    // UCPD : l'écriture semble réussir.
                    if (Keys[key].ContainsKey("MUET")) { return; }
                    Keys[key][name] = new Data(type, data);
                }

                public static bool DeleteValue(string key, string name) { return Exists(key) && Keys[key].Remove(name); }

                public static bool DeleteKey(string key)
                {
                    if (!Exists(key)) { return false; }
                    if (Keys[key].ContainsKey("REFUS")) { throw new InvalidOperationException("Accès refusé"); }
                    foreach (string k in Keys.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) || k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).ToArray()) { Keys.Remove(k); }
                    return true;
                }

                private static string Check(string key)
                {
                    if (string.IsNullOrEmpty(key) || key.EndsWith("\\") || (!Online && !key.StartsWith("NTLIKE_", StringComparison.Ordinal))) { throw new ArgumentException(key); }
                    return key;
                }
            }
        }

        namespace Ntlike.Installed
        {
            // Langue du système : GetSystemPreferredUILanguages n'existe que sous Windows.
            public static class Languages
            {
                public static string System() { return (string)Ntlike.Offline.Registry.Read("ESSAI", "Interface"); }
            }

            // Comme Microsoft.InternationalSettings.Commands.WinUserLanguage.
            public class TestUserLanguage
            {
                public TestUserLanguage(string languageTag) { LanguageTag = languageTag; }

                public string LanguageTag { get; private set; }
            }
        }
        '@

        """;

    private const string Doubles = """
        $TestStatePath = Join-Path $TestRoot 'etat.json'
        $TestState = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($TestStatePath))
        function Write-TestCall { param([string]$Text) [System.IO.File]::AppendAllText((Join-Path $TestRoot 'appels.txt'), $Text + "`n") }
        # Comme Windows, DISM charge lui-même les ruches d'un Windows éteint : il refuse tant qu'un autre programme les tient.
        $TestBusy = 'The process cannot access the file because it is being used by another process.'
        $TestLoaded = New-Object System.Collections.ArrayList
        $TestHeld = 0
        $TestSoftware = $(if ($NtlHost.Online) { 'SOFTWARE' } else { 'NTLIKE_FILE_SOFTWARE' })
        function Assert-TestImage { param([bool]$Online, [string]$Path)
            if ($Online -ne $NtlHost.Online) { throw 'DISM agit sur un autre Windows' }
            if ($Online) { return }
            if ($Path -ne $NtlHost.Mount) { throw ('image introuvable : ' + $Path) }
            if ($TestLoaded.Count) { throw $TestBusy }
            # Il rend quelquefois les fichiers un instant après avoir fini.
            $script:TestHeld = [int]@($TestState.held)[0] }
        function Assert-TestRunning { if (-not $NtlHost.Online) { throw 'commande du Windows démarré' } }
        function Assert-TestList { param([string]$Name) if (@($TestState.lists) -contains $Name) { throw 'La demande n''est pas prise en charge. (0x80070032)' } }
        function Get-AppxProvisionedPackage { param([switch]$Online, [string]$Path) Assert-TestImage $Online $Path; Assert-TestList 'apps'; foreach ($n in $TestState.provisioned) { [pscustomobject]@{ DisplayName = ($n -split '_')[0]; PackageName = $n } } }
        function Remove-AppxProvisionedPackage { param([switch]$Online, [string]$Path, [string]$PackageName) Assert-TestImage $Online $Path;
            if (@($TestState.refused) -contains $PackageName) { throw 'refusé par Windows (0x80073CFA)' }
            $TestState.provisioned = @($TestState.provisioned | Where-Object { $_ -ne $PackageName }); Write-TestCall ('déprovisionne ' + $PackageName) }
        function Get-AppxPackage { param([switch]$AllUsers) Assert-TestRunning; Assert-TestList 'apps'; foreach ($a in $TestState.installed) { [pscustomobject]@{ Name = ($a.name -split '_')[0]; PackageFullName = $a.name; IsFramework = $false; IsResourcePackage = $false; SignatureKind = $a.kind; InstallLocation = $a.folder } } }
        function Remove-AppxPackage { param([string]$Package, [switch]$AllUsers) Assert-TestRunning;
            if (@($TestState.refused) -contains $Package) { throw 'refusé par Windows (0x80073CFA)' }
            $TestState.installed = @($TestState.installed | Where-Object { $_.name -ne $Package }); Write-TestCall ('désinstalle ' + $Package) }
        function Get-WindowsCapability { param([switch]$Online, [string]$Path, [switch]$LimitAccess) Assert-TestImage $Online $Path; Assert-TestList 'capabilities'; $TestState.capabilities }
        function Remove-WindowsCapability { param([switch]$Online, [string]$Path, [string]$Name) Assert-TestImage $Online $Path;
            if (@($TestState.capabilities | Where-Object { $_.Name -eq $Name -and $_.State -eq 'Installed' }).Count -eq 0) { throw 'absent (0x800F080C)' }
            foreach ($c in $TestState.capabilities) { if ($c.Name -eq $Name) { $c.State = 'NotPresent' } }
            return [pscustomobject]@{ RestartNeeded = $false } }
        function Add-WindowsCapability { param([switch]$Online, [string]$Path, [string]$Name, [string[]]$Source, [switch]$LimitAccess) Assert-TestImage $Online $Path; foreach ($c in $TestState.capabilities) { if ($c.Name -eq $Name) { $c.State = 'Installed' } }; Write-TestCall (('ajoute ' + $Name + ' ' + ($Source -join '|') + $(if ($LimitAccess) { ' /LimitAccess' })) -replace [regex]::Escape($TestRoot), '') }
        function Get-DiskImage { param([string]$ImagePath) [pscustomobject]@{ Attached = $false } }
        function Mount-NtlDisc { param([string]$Path) [void]$script:NtlDiscs.Add($Path); return ($Path + '.contenu') }
        function Dismount-DiskImage { param([string]$ImagePath) Write-TestCall ('démonte ' + (Split-Path -Leaf $ImagePath)) }
        function Get-WindowsOptionalFeature { param([switch]$Online, [string]$Path) Assert-TestImage $Online $Path; $TestState.features }
        function Disable-WindowsOptionalFeature { param([switch]$Online, [string]$Path, [string]$FeatureName, [switch]$Remove, [switch]$NoRestart) Assert-TestImage $Online $Path; foreach ($f in $TestState.features) { if ($f.FeatureName -eq $FeatureName) { $f.State = 'Disabled' } }; return [pscustomobject]@{ RestartNeeded = [bool]$Online } }
        function Enable-WindowsOptionalFeature { param([switch]$Online, [string]$Path, [string]$FeatureName, [switch]$All, [string]$Source, [switch]$LimitAccess, [switch]$NoRestart) Assert-TestImage $Online $Path; foreach ($f in $TestState.features) { if ($f.FeatureName -eq $FeatureName) { $f.State = 'Enabled' } }; Write-TestCall ('active ' + $FeatureName + ' ' + $Source) }
        function Remove-WindowsPackage { param([switch]$Online, [string]$Path, [string]$PackageName, [switch]$NoRestart) Assert-TestImage $Online $Path;
            if (@($TestState.refused) -contains $PackageName) { throw 'refusé par Windows (0x800F0825)' }
            if ($TestState.together) { foreach ($c in $TestState.capabilities) { $c.State = 'NotPresent' } }
            [Ntlike.Offline.Registry]::Write($TestPackages + $PackageName, 'CurrentState', [int]0) }
        function Get-WindowsDriver { param([switch]$Online, [string]$Path) Assert-TestImage $Online $Path; $TestState.drivers }
        function Remove-WindowsDriver { param([string]$Path, [string]$Driver) Assert-TestImage $false $Path; $TestState.drivers = @($TestState.drivers | Where-Object { $_.Driver -ne $Driver }); Write-TestCall ('retire le pilote ' + $Driver) }
        function Get-CimInstance { [CmdletBinding()] param([string]$Namespace, [string]$ClassName, [string]$Filter) Assert-TestRunning;
            if ($Namespace -like '*dmmap') {
                # Le pont WMI n'existe pas sous Windows Server, et ne répond qu'à SYSTEM.
                if (-not $TestState.licensing -or $TestState.licensing -is [array]) { throw 'Espace de noms non valide' }
                if (-not (Test-NtlSystem)) { throw 'Accès refusé' }
                if ($ClassName -ne 'MDM_WindowsLicensing' -or $Filter -ne "ParentID='./Vendor/MSFT' and InstanceID='WindowsLicensing'") { throw 'Requête non valide' }
                if (@($TestState.licensing.next).Count -gt 0) { $TestState.licensing.status = $TestState.licensing.next[0]; $TestState.licensing.next = @($TestState.licensing.next | Select-Object -Skip 1) }
                return [pscustomobject]@{ Class = $ClassName; Status = $TestState.licensing.status }
            }
            if ($ClassName -eq 'SoftwareLicensingService') { return [pscustomobject]@{ Class = $ClassName } }
            $entry = $TestState.cim.PSObject.Properties[$ClassName]; if ($entry) { $entry.Value } }
        function Get-Service { [CmdletBinding()] param([string]$Name) Assert-TestRunning; foreach ($n in [Ntlike.Offline.Registry]::SubKeys('SYSTEM\ControlSet001\Services')) { if ($n -like $Name) { [pscustomobject]@{ Name = $n; Status = $(if (@($TestState.stopped) -contains $n) { 'Stopped' } else { 'Running' }) } } } }
        function Start-Service { [CmdletBinding()] param([string]$Name) Assert-TestRunning; $TestState.stopped = @($TestState.stopped | Where-Object { $_ -ne $Name }); Write-TestCall ('démarre ' + $Name) }
        function Stop-Service { [CmdletBinding()] param([string]$Name, [switch]$Force) Assert-TestRunning; Write-TestCall ('arrête ' + $Name) }
        function Get-NtlScheduledTasks { Assert-TestRunning; $TestState.tasks }
        function New-Object {
            [CmdletBinding()] param([Parameter(Position = 0)][string]$TypeName, [Parameter(Position = 1)][object[]]$ArgumentList, [string]$ComObject)
            if (-not $ComObject) { if ($ArgumentList) { return , (Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName -ArgumentList $ArgumentList) } return , (Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName) }
            $scheduler = [pscustomobject]@{}
            $scheduler | Add-Member -MemberType ScriptMethod -Name Connect -Value { }
            $scheduler | Add-Member -MemberType ScriptMethod -Name GetFolder -Value { param($p) $f = [pscustomobject]@{ Path = $p }; $f | Add-Member -MemberType ScriptMethod -Name DeleteTask -Value { param($n, $z) Write-TestCall ('supprime la tâche ' + $this.Path + ' ' + $n) }; return $f }
            return $scheduler
        }
        function Invoke-NtlTool { param([string]$File, [string[]]$Arguments, [int[]]$Success = @(0))
            if ($Arguments[0] -in 'load', 'unload') {
                $hive = $Arguments[1].Substring(5)
                $kept = $(if ($hive -in 'NTLIKE_SOFTWARE', 'NTLIKE_SYSTEM') { $hive -replace '^NTLIKE_', 'NTLIKE_FILE_' })
                if ($Arguments[0] -eq 'load') {
                    if (@($TestState.locked) -contains $Arguments[1]) { throw 'fichier verrouillé' }
                    if ($kept) {
                        if (-not (Test-Path -LiteralPath $Arguments[2] -PathType Leaf)) { throw 'fichier introuvable' }
                        if ($TestHeld -gt 0) { $script:TestHeld--; throw $TestBusy }
                        [Ntlike.Offline.Registry]::Move($kept, $hive)
                    }
                    else { [Ntlike.Offline.Registry]::CreateKey($hive); if ($hive -eq 'NTLIKE_INSTALLED_COPY') { [Ntlike.Offline.Registry]::Copy('NTLIKE_INSTALLED_USER', $hive) } }
                    [void]$TestLoaded.Add($hive)
                }
                else {
                    if ($kept) { [Ntlike.Offline.Registry]::Move($hive, $kept) }
                    $TestLoaded.Remove($hive)
                }
                [System.IO.File]::WriteAllText((Join-Path $TestRoot 'chargees.txt'), ($TestLoaded -join "`n"))
            }
            Write-TestCall (($File + ' ' + ($Arguments -join ' ')) -replace [regex]::Escape($TestRoot), '') }
        function Test-NtlikeDetection { param([hashtable]$Detection) return (@($TestState.detected) -contains ([string]$Detection.ProductCode + $Detection.Path)) }
        function Get-NtlikeUnmetCondition { param($Conditions) if (@($Conditions.Models) -contains 'Autre') { return 'modèle' } }
        function Register-NtlKeepTask { Write-TestCall 'enregistre la tâche' }
        function Unregister-NtlKeepTask { Write-TestCall 'retire la tâche' }
        function Test-NtlServicing { return $false }

        # ----- Langues : les refus sont ceux de Windows.
        $TestPackages = $TestSoftware + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages\'
        function Get-TestLanguages { foreach ($n in [Ntlike.Offline.Registry]::SubKeys($TestPackages.TrimEnd('\'))) { if ($n -like '*Language*Pack*' -and [Ntlike.Offline.Registry]::Read($TestPackages + $n, 'CurrentState') -eq 112) { ($n -split '~')[3] } } }
        function Add-TestLanguage { param([string]$Tag, [string]$Kind = 'Client') [Ntlike.Offline.Registry]::Write($TestPackages + 'Microsoft-Windows-' + $Kind + '-LanguagePack-Package~31bf3856ad364e35~amd64~' + $Tag + '~10.0.26100.1', 'CurrentState', [int]112) }
        function Get-Command { [CmdletBinding()] param([string]$Name) if (@($TestState.without) -notcontains $Name) { Microsoft.PowerShell.Core\Get-Command -Name $Name -ErrorAction SilentlyContinue } }
        function Add-WindowsPackage { param([switch]$Online, [string]$Path, [string]$PackagePath, [switch]$NoRestart) Assert-TestImage $Online $Path;
            if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) { throw 'Le fichier est introuvable (0x80070002)' }
            if ($Online -and -not $NoRestart) { throw 'question posée : redémarrer maintenant ?' }
            $name = [System.IO.Path]::GetFileNameWithoutExtension($PackagePath) -split '_'
            Add-TestLanguage -Tag $name[2] -Kind ($name[0] -split '-')[2]
            Write-TestCall ('ajoute le paquet ' + $name[2]); return [pscustomobject]@{ RestartNeeded = [bool]$Online } }
        function Add-AppxProvisionedPackage { param([switch]$Online, [string]$Path, [string]$PackagePath, [string]$LicensePath, [switch]$SkipLicense) Assert-TestImage $Online $Path;
            if (-not $LicensePath -and -not $SkipLicense) { throw 'licence absente' }
            $tag = ([System.IO.Path]::GetFileName($PackagePath) -split '\.')[1]
            $TestState.provisioned = @($TestState.provisioned) + @('Microsoft.LanguageExperiencePack' + $tag + '_1.0_neutral__8wekyb3d8bbwe'); Write-TestCall ('ajoute l''application ' + $tag + $(if ($LicensePath) { ' avec sa licence' })) }
        function Install-Language { param([string]$Language, [switch]$ExcludeFeatures, [switch]$CopyToSettings) Assert-TestRunning;
            if (@($TestState.update) -notcontains $Language) { throw ('langue inconnue de Windows Update : ' + $Language) }
            Add-TestLanguage -Tag $Language; Write-TestCall ('Install-Language ' + $Language + $(if ($ExcludeFeatures) { ' sans composants' })) }
        function Get-InstalledLanguage { param([string]$Language) Assert-TestRunning; foreach ($t in @(Get-TestLanguages)) { if ($t -eq $Language) { [pscustomobject]@{ LanguageId = $t; LanguagePacks = 'LpCab' } } } }
        function Set-SystemPreferredUILanguage { param([string]$Language) Assert-TestRunning;
            if (@(Get-TestLanguages) -notcontains $Language) { throw 'langue non installée' }
            [Ntlike.Offline.Registry]::Write('ESSAI', 'Interface', $Language); Write-TestCall ('langue du système ' + $Language) }
        function Set-WinSystemLocale { param([string]$SystemLocale) Assert-TestRunning; [Ntlike.Offline.Registry]::Write('SYSTEM\CurrentControlSet\Control\Nls\Language', 'Default', [System.Globalization.CultureInfo]::GetCultureInfo($SystemLocale).LCID.ToString('x4')); Write-TestCall ('non Unicode ' + $SystemLocale) }
        # Windows rend ces listes d'un bloc, comme un seul objet.
        function New-WinUserLanguageList { param([string[]]$Language) $l = New-Object 'System.Collections.Generic.List[Ntlike.Installed.TestUserLanguage]'; foreach ($t in $Language) { $l.Add($t) }; return , $l }
        function Get-WinUserLanguageList { return , (New-WinUserLanguageList -Language 'fr-FR', 'en-US') }
        function Set-WinUserLanguageList { param($LanguageList, [switch]$Force) if (-not $Force) { throw 'question posée' }; Write-TestCall ('langues du compte ' + (@($LanguageList | ForEach-Object { $_.LanguageTag }) -join ', ')) }
        function Set-WinUILanguageOverride { param([string]$Language) [Ntlike.Offline.Registry]::Write('HKU\.DEFAULT\Control Panel\Desktop', 'PreferredUILanguagesPending', [string[]]@($Language)) }
        function Set-Culture { param([string]$CultureInfo) [Ntlike.Offline.Registry]::Write('HKU\.DEFAULT\Control Panel\International', 'LocaleName', $CultureInfo) }
        function Get-WinHomeLocation { [pscustomobject]@{ GeoId = 84 } }
        function Set-WinHomeLocation { param([int]$GeoId) Write-TestCall ('pays ' + $GeoId) }
        function Copy-TestAccount { param([string]$Locale) [Ntlike.Offline.Registry]::Write('NTLIKE_INSTALLED_USER\Control Panel\International', 'LocaleName', $Locale) }
        function Copy-UserInternationalSettingsToSystem { param([bool]$WelcomeScreen, [bool]$NewUser)
            if (-not (Test-NtlSystem)) { throw 'mauvais compte' }
            if ($WelcomeScreen -and $NewUser) { Copy-TestAccount -Locale ([Ntlike.Offline.Registry]::Read('HKU\.DEFAULT\Control Panel\International', 'LocaleName')) } }
        function Start-Process { param([string]$FilePath, [string]$ArgumentList, [switch]$Wait)
            if (-not (Test-NtlSystem) -or -not $ArgumentList.StartsWith('intl.cpl,,/f:"')) { throw 'appel imprévu' }
            $xml = [xml][System.IO.File]::ReadAllText($ArgumentList.Substring(14).TrimEnd('"'))
            $root = $xml.DocumentElement
            if ($root.NamespaceURI -ne 'urn:longhornGlobalizationUnattend' -or $root.UserList.User.UserID -ne 'Current' -or $root.UserList.User.CopySettingsToDefaultUserAcct -ne 'true') { return }
            $locale = $root.UserLocale.Locale.Name
            [Ntlike.Offline.Registry]::Write('HKU\.DEFAULT\Control Panel\International', 'LocaleName', $locale)
            Copy-TestAccount -Locale $locale
            Write-TestCall ('intl.cpl ' + $root.MUILanguagePreferences.MUILanguage.Value + ' ' + $root.MUILanguagePreferences.MUIFallback.Value + ' ' + $root.InputPreferences.InputLanguageID.ID) }

        # ----- Compte SYSTEM : la tâche est un vrai processus, qui partage l'état simulé.
        function Test-NtlSystem { return [bool]($env:NTL_TEST_SYSTEM -or ($TestState.isSystem -eq $true)) }
        function Get-NtlSystemAccount { return 'SYSTEM' }
        function Protect-NtlPrivateFolder { param([string]$Path) if (@(Get-ChildItem -LiteralPath $Path).Count) { throw 'dossier déjà rempli' }; Write-TestCall 'protège le dossier' }
        function New-ScheduledTaskAction { param([string]$Execute, [string]$Argument) @{ Execute = $Execute; Argument = $Argument } }
        function New-ScheduledTaskPrincipal { param([string]$UserId, [string]$LogonType, [string]$RunLevel) @{ UserId = $UserId } }
        function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [timespan]$ExecutionTimeLimit) @{} }
        function Register-ScheduledTask { param([string]$TaskName, $Action, $Principal, $Settings, [switch]$Force) $script:TestTask = $Action; Write-TestCall ('tâche ' + ($Action.Argument -replace '^.*-Action', '-Action' -replace [regex]::Escape($TestRoot), '' -replace '[0-9a-f]{32}', '#' -replace '\\', '/')) }
        function Start-ScheduledTask { param([string]$TaskName)
            if ($TestState.taskFails) { return }
            [Ntlike.Offline.Registry]::Save((Join-Path $TestRoot 'registre.txt'))
            [System.IO.File]::WriteAllText($TestStatePath, (ConvertTo-Json -InputObject $TestState -Depth 6))
            $arguments = [regex]::Matches(($script:TestTask.Argument -replace '^.*?-File', '-File'), '"([^"]*)"|(\S+)') | ForEach-Object { if ($_.Groups[1].Success) { $_.Groups[1].Value } else { $_.Value } }
            $env:NTL_TEST_SYSTEM = '1'
            try { $null = & ([System.Diagnostics.Process]::GetCurrentProcess().MainModule.FileName) -NoLogo -NoProfile -NonInteractive @arguments } finally { $env:NTL_TEST_SYSTEM = $null }
            [Ntlike.Offline.Registry]::Load((Join-Path $TestRoot 'registre.txt'))
            $script:TestState = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($TestStatePath)) }
        function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName, [string]$TaskPath) if ($TaskName) { [pscustomobject]@{ State = 'Ready' } } else { $TestState.leftTasks } }
        function Get-ScheduledTaskInfo { param([string]$TaskName) [pscustomobject]@{ LastTaskResult = 267011 } }
        function Unregister-ScheduledTask { [CmdletBinding()] param([string]$TaskName, [string]$TaskPath, [bool]$Confirm) Write-TestCall $(if (@($TestState.leftTasks | ForEach-Object { $_.TaskName }) -contains $TaskName) { 'supprime le reste ' + $TaskName } else { 'supprime la tâche SYSTEM' }) }

        # ----- Édition et clé : la clé n'arrive que par InvokeMethod.
        $NtlEditionPause = 1
        $NtlEditionGrace = 1
        function New-NtlCimKey { param([string]$Name) return , @(@{ Name = $Name; Value = $script:NtlKey }) }
        function New-CimSession {
            $session = [pscustomobject]@{}
            $session | Add-Member -MemberType ScriptMethod -Name Dispose -Value { }
            $session | Add-Member -MemberType ScriptMethod -Name InvokeMethod -Value {
                param($space, $instance, $method, $list)
                $key = [string]$list[0].Value
                if ($key -cnotmatch '^[0-9A-Z]{5}(-[0-9A-Z]{5}){4}$') { throw 'paramètre non valide' }
                Write-TestCall ($method + ' ' + $key.Substring(24))
                $result = { param($v) [pscustomobject]@{ ReturnValue = [pscustomobject]@{ Value = $v } } }
                if ($instance.Class -eq 'SoftwareLicensingService') {
                    if ($method -ne 'InstallProductKey' -or $list[0].Name -ne 'ProductKey') { throw 'méthode non valide' }
                    if (@($TestState.refused) -contains $key) { return (& $result 3221549122) }
                    $TestState.cim | Add-Member -NotePropertyName SoftwareLicensingProduct -NotePropertyValue ([pscustomobject]@{ PartialProductKey = $key.Substring(24) }) -Force
                    # Une clé acceptée peut changer l'édition, comme slmgr /ipk.
                    if ($TestState.keyEdition -is [string]) { [Ntlike.Offline.Registry]::Write('SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'EditionID', $TestState.keyEdition) }
                    return (& $result 0)
                }
                if ($list[0].Name -ne 'param') { throw 'paramètre non valide' }
                $fits = @($TestState.licensing.keys) -contains $key
                if ($method -eq 'CheckApplicabilityMethod') { if (-not $fits -and $TestState.licensing.throws) { throw 'La clé ne convient pas' }; return (& $result ([int]$fits)) }
                if ($method -ne 'UpgradeEditionWithProductKeyMethod' -or -not $fits) { throw 'méthode non valide' }
                $TestState.licensing.next = $TestState.licensing.after
                return (& $result 0)
            }
            return $session
        }
        """;

    private static readonly string[] Hives = ["SOFTWARE", "SYSTEM"];

    private readonly PowerShellHarness _ps = new();
    private readonly List<string> _registry = [];

    public InstalledSandbox()
    {
        Directory.CreateDirectory(Mount);
        Directory.CreateDirectory(_ps.PathOf("windows", "System32"));
        Tool("sc.exe", "echo \"sc $*\" >> \"$NTL_FAKE_DIR/appels.txt\"\n");
        Tool("dism.exe", "if [ -s \"$NTL_FAKE_DIR/chargees.txt\" ]; then echo 'Error: 32'; exit 32; fi\necho 'Default system UI language : fr-FR'\n");

        Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", "Professional");
        Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", "25H2");
        Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "26200");
        Number(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 6584);
        Text(@"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName", "ComputerName", "PC-12");
    }

    private void Tool(string name, string script)
    {
        var path = _ps.CreateFile("#!/bin/sh\n" + script, "windows", "System32", name);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Le Windows simulé devient celui d'un disque, éteint : ses ruches sont des fichiers, et DISM les ouvre lui-même.</summary>
    /// <param name="held">Refus de Windows après chaque appel de DISM, qui n'a pas encore rendu les fichiers.</param>
    public void SwitchOff(int held = 0)
    {
        Windows = Windows with { Root = @"E:\", Online = false };
        State["held"] = held;
        foreach (var hive in Hives)
        {
            CreateFile(@"Windows\System32\config\" + hive);
        }

        Number(@"SYSTEM\Select", "Current", 1);
        Text(@"SYSTEM\ControlSet001\Control\ComputerName\ComputerName", "ComputerName", "PC-12");
    }

    /// <summary>Code 3010 ; Linux n'en garde que l'octet bas.</summary>
    public static int Restart => OperatingSystem.IsWindows() ? 3010 : 3010 & 0xFF;

    /// <summary>Ordinateur pour lequel le script est fait.</summary>
    public InstalledWindows Windows { get; set; } = new() { Root = @"C:\", Online = true, Computer = "PC-12", Build = 26200, Revision = 6584, EditionId = "Professional" };

    public static bool Available => PowerShellHarness.Available;

    /// <summary>Racine du volume simulé.</summary>
    public string Mount => _ps.PathOf("disque");

    public JsonObject State { get; } = new()
    {
        ["provisioned"] = new JsonArray(),
        ["installed"] = new JsonArray(),
        ["capabilities"] = new JsonArray(),
        ["features"] = new JsonArray(),
        ["drivers"] = new JsonArray(),
        ["tasks"] = new JsonArray(),
        ["detected"] = new JsonArray(),
        ["refused"] = new JsonArray(),
        ["locked"] = new JsonArray(),
        ["cim"] = new JsonObject(),
        ["without"] = new JsonArray(),
        ["lists"] = new JsonArray(),
        ["update"] = new JsonArray(),
        ["stopped"] = new JsonArray(),
    };

    public string Calls => File.Exists(_ps.PathOf("appels.txt")) ? File.ReadAllText(_ps.PathOf("appels.txt")) : string.Empty;

    public IReadOnlyList<string> Registry => File.ReadAllLines(_ps.PathOf("registre.txt"));

    public string KeepState => File.ReadAllText(_ps.PathOf("tache", "state.json"));

    public string Log => File.ReadAllText(_ps.PathOf("journaux", "Installed.log"));

    public bool KeepExists => Directory.Exists(_ps.PathOf("tache"));

    public void Text(string key, string name, string value) => _registry.Add($"{key}\t{name}\ts\t{value}");

    public void Number(string key, string name, int value) => _registry.Add($"{key}\t{name}\td\t{value}");

    /// <summary>Liste (<c>REG_MULTI_SZ</c>).</summary>
    public void List(string key, string name, params string[] values) => _registry.Add($"{key}\t{name}\tm\t{string.Join("\\n", values)}");

    public void Key(string key) => _registry.Add(key);

    public void Add(string list, JsonNode? item) => State[list]!.AsArray().Add(item);

    /// <summary>Source de capacités ; un ISO monté montre le dossier de même nom, suivi de « .contenu ».</summary>
    public string CreateSource(string name, params string[] files)
    {
        var root = _ps.PathOf(name);
        var folder = root;
        if (name.EndsWith(".iso", StringComparison.Ordinal))
        {
            _ps.CreateFile("iso", name);
            folder += ".contenu";
        }

        foreach (var file in files)
        {
            var path = Path.Combine([folder, .. file.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        return root;
    }

    public string CreateFile(string relativePath) => _ps.CreateFile("x", ["disque", .. relativePath.Split('\\')]);

    public bool Exists(string relativePath) => Path.Exists(Path.Combine([Mount, .. relativePath.Split('\\')]));

    /// <summary>Exécute le script du preset ; l'état simulé est gardé pour la suivante.</summary>
    public PowerShellRun Run(Preset preset, string action = "Check", string arguments = "", IPlanInputs? inputs = null)
    {
        var script = InstalledScript.Generate(preset, inputs, Windows);
        return RunScript(script, action, arguments);
    }

    public PowerShellRun RunScript(string script, string action, string arguments)
    {
        var lines = script.Split("\r\n").ToList();
        Replace("$NtlMutex = ", $"'Global\\{Path.GetFileName(_ps.Root)}'");
        Replace("$NtlHome = ", $"'{_ps.PathOf("tache")}'");
        Replace("$NtlLogs = ", $"'{_ps.PathOf("journaux")}'");
        Replace("$NtlHost = ", lines.Single(l => l.StartsWith("$NtlHost = ", StringComparison.Ordinal))["$NtlHost = ".Length..].Replace("($env:SystemDrive + '\\')", $"'{Mount}'", StringComparison.Ordinal));
        lines.InsertRange(lines.IndexOf("$ErrorActionPreference = 'Stop'"), FakeRegistry.ReplaceLineEndings("\n").Split('\n').Append($"[Ntlike.Offline.Registry]::Online = $true; [Ntlike.Offline.Registry]::Load('{_ps.PathOf("registre.txt")}'); {Moves(back: false)}"));
        var execution = lines.IndexOf(InstalledScript.ExecutionMark);
        lines.InsertRange(execution, [$"$TestRoot = '{_ps.Root}'", .. Doubles.ReplaceLineEndings("\n").Split('\n')]);
        var exit = lines.IndexOf("exit (Invoke-NtlMain)");
        lines[exit] = "$TestCode = Invoke-NtlMain; if ($TestLoaded.Count) { [Console]::Error.WriteLine('Ruches encore chargées : ' + ($TestLoaded -join ', ')); $TestCode = 99 }; [Ntlike.Offline.Registry]::Online = $true; " + Moves(back: true) + "[Ntlike.Offline.Registry]::Save((Join-Path $TestRoot 'registre.txt')); [System.IO.File]::WriteAllText($TestStatePath, (ConvertTo-Json -InputObject $TestState -Depth 6)); exit $TestCode";
        if (_registry.Count > 0)
        {
            File.AppendAllLines(_ps.PathOf("registre.txt"), _registry);
            _registry.Clear();
        }

        if (!Windows.Online)
        {
            arguments = $"-Mount '{Mount}' {arguments}";
        }

        File.WriteAllText(_ps.PathOf("etat.json"), State.ToJsonString());
        File.WriteAllText(_ps.PathOf("installe.ps1"), string.Join("\r\n", lines), new UTF8Encoding(true));
        var run = _ps.RunScript($"$env:SystemRoot = '{_ps.PathOf("windows")}'\n$env:ProgramData = '{_ps.PathOf("programdata")}'\n& '{_ps.PathOf("installe.ps1")}' -Action {action} {arguments}\nexit $LASTEXITCODE\n");
        var after = JsonNode.Parse(File.ReadAllText(_ps.PathOf("etat.json")))!.AsObject();
        foreach (var name in after.Select(p => p.Key).ToList())
        {
            var value = after[name];
            after.Remove(name);
            State[name] = value is null ? new JsonArray() : value is JsonArray or JsonObject ? value : new JsonArray(value);
        }

        return run;

        string Moves(bool back) => Windows.Online ? string.Empty : string.Concat(Hives.Select(h => back
            ? $"[Ntlike.Offline.Registry]::Move('NTLIKE_FILE_{h}', '{h}'); "
            : $"[Ntlike.Offline.Registry]::Move('{h}', 'NTLIKE_FILE_{h}'); "));

        void Replace(string prefix, string value)
        {
            var index = Assert.Single(Enumerable.Range(0, lines.Count), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
            lines[index] = prefix + value;
        }
    }

    /// <summary>Compare le preset et relit le résultat ; le code 10 dit une différence ou une lecture incomplète.</summary>
    public InstalledComparison Compare(Preset preset, string arguments = "", IPlanInputs? inputs = null)
    {
        var path = _ps.PathOf("resultat.json");
        File.Delete(path);
        var run = Run(preset, "Check", $"-Output '{path}' {arguments}", inputs);
        Assert.True(File.Exists(path), run.Output + run.Error);
        var result = InstalledComparison.Parse(File.ReadAllText(path));
        Assert.NotNull(result);
        Assert.Equal(result.IsCompliant ? 0 : 10, run.ExitCode);
        return result;
    }

    public static IReadOnlyList<ReportEntry> ReportOf(PowerShellRun run) =>
        [.. run.Output.Split('\n').Where(l => l.StartsWith(ReportEntry.LinePrefix, StringComparison.Ordinal)).Select(l => ReportEntry.TryParse(l.TrimEnd('\r'))).OfType<ReportEntry>()];

    /// <summary>Dossier ou fichier du bac à sable.</summary>
    public string PathOf(params string[] parts) => _ps.PathOf(parts);

    public string Write(string name, string content) => _ps.CreateFile(content, name);

    public void Dispose() => _ps.Dispose();
}
