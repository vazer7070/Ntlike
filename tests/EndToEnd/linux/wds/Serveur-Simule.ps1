# Serveur Windows simulé pour Set-NtlikeWdsBoot.ps1 : registre, services, wdsutil, fonctionnalités, IIS, droits et pare-feu.
# À charger (. Serveur-Simule.ps1) avant de lancer le script, avec Windows PowerShell 5.1 ou PowerShell 7. L'état se lit et s'écrit dans le
# fichier -State ; RemoteInstall et ProgramData sont de vrais dossiers, sous -Root. Le départ est celui d'un vrai Windows Server 2025.
param(
    [Parameter(Mandatory = $true)][string]$State,
    [Parameter(Mandatory = $true)][string]$Root,
    # Ce que wdsutil fait d'un chemin écrit avec « / » : le garder, le refuser, ou le réécrire avec « \ ».
    [ValidateSet('Garder', 'Refuser', 'Convertir')][string]$Slash = 'Garder',
    # Architectures que ce wdsutil connaît.
    [string[]]$Architectures = @('x86', 'x64', 'x86uefi', 'x64uefi', 'arm64'),
    [switch]$WithIis,
    # wdsutil refuse /N12BootProgram pour les postes UEFI.
    [switch]$WithoutUefiN12,
    # IIS sans sa bibliothèque de configuration, tant que Web-Scripting-Tools n'est pas installé.
    [switch]$WithoutLibrary
)

# --- IIS : mêmes types et mêmes membres que Microsoft.Web.Administration ; rien n'est gardé sans CommitChanges ---
# Écrits en C# 5, que Windows PowerShell 5.1 compile, avant que l'environnement ne change.
$references = @{}
if ($PSVersionTable.PSVersion.Major -lt 6) { $references.ReferencedAssemblies = 'System.Core', 'System.Runtime.Serialization', 'System.Xml' }
Microsoft.PowerShell.Utility\Add-Type @references -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Microsoft.Web.Administration
{
    public class EndPoint { public int Port { get; set; } }
    public class Binding
    {
        public string Protocol { get; set; }
        public string BindingInformation { get; set; }
        public string Host { get { return BindingInformation.Split(':')[2]; } }
        public EndPoint EndPoint { get { return new EndPoint { Port = int.Parse(BindingInformation.Split(':')[1]) }; } }
    }
    public class VirtualDirectory { public string Path { get; set; } public string PhysicalPath { get; set; } }
    public class VirtualDirectoryCollection : List<VirtualDirectory>
    {
        public VirtualDirectory this[string path] { get { return this.FirstOrDefault(d => d.Path == path); } }
        public VirtualDirectory Add(string path, string physicalPath)
        {
            if (!path.StartsWith("/") || this[path] != null) throw new InvalidOperationException("Cannot add duplicate collection entry");
            var item = new VirtualDirectory { Path = path, PhysicalPath = physicalPath };
            Add(item);
            return item;
        }
    }
    public class Application
    {
        public Application() { Path = "/"; VirtualDirectories = new VirtualDirectoryCollection(); }
        public string Path { get; set; }
        public VirtualDirectoryCollection VirtualDirectories { get; set; }
    }
    public class ApplicationCollection : List<Application> { public Application this[string path] { get { return this.FirstOrDefault(a => a.Path == path); } } }
    public class Site
    {
        public Site() { State = "Started"; Bindings = new List<Binding>(); Applications = new ApplicationCollection(); }
        public string Name { get; set; }
        public string State { get; set; }
        public List<Binding> Bindings { get; set; }
        public ApplicationCollection Applications { get; set; }
        internal ServerManager Owner;
        public string Start() { State = "Started"; Owner.CommitChanges(); return State; }
        public string Stop() { State = "Stopped"; return State; }
    }
    public class SiteCollection : List<Site>
    {
        internal ServerManager Owner;
        public Site this[string name] { get { return this.FirstOrDefault(s => s.Name == name); } }
        public Site Add(string name, string protocol, string binding, string physicalPath)
        {
            var site = new Site { Name = name, Owner = Owner, State = "Stopped" };
            site.Bindings.Add(new Binding { Protocol = protocol, BindingInformation = binding });
            var root = new Application();
            root.VirtualDirectories.Add("/", physicalPath);
            site.Applications.Add(root);
            Add(site);
            return site;
        }
    }
    public class ConfigurationElement
    {
        public Dictionary<string, object> Attributes = new Dictionary<string, object>();
        public object GetAttributeValue(string name) { object value; return Attributes.TryGetValue(name, out value) ? value : null; }
        public virtual void SetAttributeValue(string name, object value) { Attributes[name] = value; }
    }
    public class ConfigurationElementCollection : List<ConfigurationElement>
    {
        internal List<string> Own;
        public ConfigurationElement CreateElement(string tag) { return new ConfigurationElement(); }
        public new ConfigurationElement Add(ConfigurationElement element)
        {
            var extension = (string)element.GetAttributeValue("fileExtension");
            if (this.Any(e => (string)e.GetAttributeValue("fileExtension") == extension)) throw new InvalidOperationException("Cannot add duplicate collection entry of type 'mimeMap' " + extension);
            base.Add(element);
            Own.Add(extension);
            return element;
        }
    }
    public class RefusedCollection
    {
        private readonly List<string> own;
        private readonly string name;
        public RefusedCollection(List<string> own, string name) { this.own = own; this.name = name; }
        public int Count { get { return own.Contains(name + "=clear") ? 0 : 3; } }
        public void Clear() { own.Add(name + "=clear"); }
    }
    public class ConfigurationSection : ConfigurationElement
    {
        internal List<string> Own;
        public ConfigurationElementCollection GetCollection()
        {
            var all = new ConfigurationElementCollection();
            foreach (var extension in new[] { ".htm", ".bin", ".iso" }.Concat(Own))
            {
                var element = new ConfigurationElement();
                element.SetAttributeValue("fileExtension", extension);
                ((List<ConfigurationElement>)all).Add(element);
            }
            all.Own = Own;
            return all;
        }
        public RefusedCollection GetCollection(string name) { return new RefusedCollection(Own, name); }
        public override void SetAttributeValue(string name, object value)
        {
            var at = Own.FindIndex(o => o.StartsWith(name + "="));
            if (at < 0) Own.Add(name + "=" + value); else Own[at] = name + "=" + value;
        }
    }
    public class Configuration
    {
        internal Dictionary<string, List<string>> Locations;
        public ConfigurationSection GetSection(string path, string location)
        {
            List<string> own;
            if (!Locations.TryGetValue(location, out own)) { Locations[location] = own = new List<string>(); }
            return new ConfigurationSection { Own = own };
        }
        public void RemoveLocationPath(string location) { Locations.Remove(location); }
    }
    public class Store
    {
        public Store() { Sites = new SiteCollection(); Locations = new Dictionary<string, List<string>>(); }
        public SiteCollection Sites { get; set; }
        public Dictionary<string, List<string>> Locations { get; set; }
        private static DataContractJsonSerializer Serializer() { return new DataContractJsonSerializer(typeof(Store), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }); }
        internal static Store Load(string path) { using (var stream = File.OpenRead(path)) { return (Store)Serializer().ReadObject(stream); } }
        internal void Save(string path)
        {
            var stream = new MemoryStream();
            Serializer().WriteObject(stream, this);
            File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()).Replace("\\/", "/"));
        }
    }
    public class ServerManager
    {
        public static string File;
        private readonly Store store;
        public ServerManager()
        {
            store = Store.Load(File);
            store.Sites.Owner = this;
            foreach (var site in store.Sites) site.Owner = this;
        }
        public static void Reset()
        {
            var store = new Store();
            store.Sites.Add("Default Web Site", "http", "*:80:", "%SystemDrive%\\inetpub\\wwwroot").State = "Started";
            store.Save(File);
        }
        public SiteCollection Sites { get { return store.Sites; } }
        public Configuration GetApplicationHostConfiguration() { return new Configuration { Locations = store.Locations }; }
        public void CommitChanges() { store.Save(File); }
    }
}
'@
[Microsoft.Web.Administration.ServerManager]::File = $State + '.iis'

$global:FakePath = $State
$global:FakeSlash = $Slash
$global:FakeArchitectures = $Architectures
$global:FakeLibrary = -not $WithoutLibrary
$global:FakeUefiN12 = -not $WithoutUefiN12
$env:ProgramData = Join-Path $Root 'ProgramData'
if (-not $env:SystemRoot) { $env:SystemRoot = Join-Path $Root 'Windows' }
$env:SystemDrive = $Root

# ConvertFrom-Json rend des objets ; tout le reste emploie des tables.
function ConvertTo-FakeTable($Value) {
    if ($Value -is [System.Management.Automation.PSCustomObject]) {
        $table = @{}
        foreach ($property in $Value.PSObject.Properties) { $table[$property.Name] = ConvertTo-FakeTable $property.Value }
        return $table
    }
    if ($Value -is [array]) { return , @($Value | ForEach-Object { ConvertTo-FakeTable $_ }) }
    return $Value
}

$wds = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers'
$remote = Join-Path $Root 'RemoteInstall'
if (Test-Path $State) {
    $global:Fake = ConvertTo-FakeTable ([System.IO.File]::ReadAllText($State) | ConvertFrom-Json)
}
else {
    foreach ($architecture in 'x86', 'x64', 'arm', 'arm64') {
        $folder = Join-Path $remote ('Boot/' + $architecture)
        $null = New-Item -ItemType Directory -Force $folder
        foreach ($name in @(if ($architecture -like 'x*') { 'wdsnbp.com', 'pxeboot.com', 'pxeboot.n12' }) + 'wdsmgfw.efi', 'bootmgfw.efi') {
            [System.IO.File]::WriteAllText((Join-Path $folder $name), "Windows $architecture $name")
        }
    }

    $null = New-Item -ItemType Directory -Force $env:ProgramData
    $bootPrograms = $wds + '\WDSPXE\Providers\BINLSVC\BootPrograms\'
    $global:Fake = @{
        Registry = @{
            ($wds + '\WDSTFTP') = @{ RootFolder = $remote; ReadFilter = @('\boot\*', '\tmp\*', 'boot\*', 'tmp\*') }
            ($wds + '\WDSPXE\Providers\BINLSVC') = @{ netbootAnswerRequests = 'TRUE' }
            # Aucune clé pour les postes UEFI x86 et x64, tant que personne n'a choisi leur programme.
            ($bootPrograms + 'x86') = @{ 'Default' = 'boot\x86\pxeboot.com'; 'N12' = 'boot\x86\pxeboot.n12' }
            ($bootPrograms + 'x64') = @{ 'Default' = 'boot\x64\pxeboot.com'; 'N12' = 'boot\x64\pxeboot.n12' }
            ($bootPrograms + 'arm') = @{ 'Default' = 'boot\arm\bootmgfw.efi'; 'N12' = 'boot\arm\bootmgfw.efi' }
            ($bootPrograms + 'arm64') = @{ 'Default' = 'boot\arm64\bootmgfw.efi'; 'N12' = 'boot\arm64\bootmgfw.efi' }
        }
        Services = @{ WDSServer = 'Running'; W3SVC = 'Stopped'; WAS = 'Stopped' }
        Features = @('WDS', 'WDS-Deployment')
        Grants = @()
        Firewall = @()
    }
    if ($WithIis) {
        $global:Fake.Features += 'Web-Server', 'Web-Static-Content', 'Web-Filtering'
    }
}

function Save-FakeServer { [System.IO.File]::WriteAllText($global:FakePath, (ConvertTo-Json $global:Fake -Depth 8)) }
$global:Calls = New-Object 'System.Collections.Generic.List[string]'

# --- Registre ---
function Find-FakeKey([string]$Path) { @($global:Fake.Registry.Keys | Where-Object { $_ -eq $Path })[0] }
function Test-Path {
    param([Parameter(Position = 0)][string]$Path, [string]$LiteralPath, [string]$PathType = 'Any')
    $p = $LiteralPath + $Path
    if ($p -like 'HKLM:*') { return $null -ne (Find-FakeKey $p) }
    if ($p.EndsWith('Microsoft.Web.Administration.dll')) { return $global:Fake.Features -contains 'Web-Static-Content' -and ($global:FakeLibrary -or $global:Fake.Features -contains 'Web-Scripting-Tools') }
    return Microsoft.PowerShell.Management\Test-Path -LiteralPath $p -PathType $PathType
}
function Get-ItemProperty {
    param([string]$LiteralPath)
    $key = Find-FakeKey $LiteralPath
    if ($null -eq $key) { throw "clé absente : $LiteralPath" }
    [pscustomobject]$global:Fake.Registry[$key]
}
function New-ItemProperty {
    param([string]$LiteralPath, [string]$Name, $Value, [string]$PropertyType, [switch]$Force)
    if ($PropertyType -eq 'MultiString' -and $Value -isnot [string[]]) { throw 'REG_MULTI_SZ attend un tableau de chaînes' }
    $global:Fake.Registry[(Find-FakeKey $LiteralPath)][$Name] = $Value
    $global:Calls.Add("registre $Name")
    Save-FakeServer
}
function Remove-ItemProperty {
    [CmdletBinding()]param([string]$LiteralPath, [string]$Name)
    $global:Fake.Registry[(Find-FakeKey $LiteralPath)].Remove($Name)
    Save-FakeServer
}
function Remove-Item {
    [CmdletBinding()]param([Parameter(Position = 0)][string]$Path, [string]$LiteralPath, [switch]$Recurse, [switch]$Force)
    $p = $LiteralPath + $Path
    if ($p -like 'HKLM:*') { $global:Fake.Registry.Remove((Find-FakeKey $p)); Save-FakeServer; return }
    Microsoft.PowerShell.Management\Remove-Item -LiteralPath $p -Recurse:$Recurse -Force:$Force
}

# --- Services et wdsutil ---
function Get-Service {
    [CmdletBinding()]param([string]$Name)
    if ($global:Fake.Services.ContainsKey($Name)) { [pscustomobject]@{ Name = $Name; Status = $global:Fake.Services[$Name] } }
}
function Start-Service { param([string]$Name) $global:Fake.Services[$Name] = 'Running'; Save-FakeServer }
function Stop-Service { param([string]$Name, [switch]$Force) $global:Fake.Services[$Name] = 'Stopped'; Save-FakeServer }
function Restart-Service { param([string]$Name, [switch]$Force) $global:Calls.Add("redémarrage $Name") }
function Stop-FakeUtil([int]$Code, [string]$Text) {
    # Le vrai wdsutil écrit en UTF-16 dans un tube, et PowerShell 7 le lit octet par octet.
    $global:LASTEXITCODE = $Code
    [string][char]0xFFFD * 2
    foreach ($line in '', 'Windows Deployment Services Management Utility [Version 10.0.26100.1150]', '', $Text) { [char]0 + -join ($line.ToCharArray() | ForEach-Object { [string]$_ + [char]0 }) }
}
# Comme Windows, sans tenir compte de la casse : le registre dit « boot\x64 », le dossier s'appelle « Boot ».
function Test-FakeProgram([string]$Program) {
    $found = $global:Fake.Registry['HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP'].RootFolder
    foreach ($part in $Program -split '[\\/]') {
        $entry = @(Get-ChildItem -LiteralPath $found -Force | Where-Object { $_.Name -eq $part })[0]
        if ($null -eq $entry) { return $false }
        $found = $entry.FullName
    }
    return $true
}
Set-Item -Path 'function:global:wdsutil.exe' -Value {
    $global:Calls.Add('wdsutil ' + ($args -join ' '))
    $options = @{}
    foreach ($a in $args) { $name, $value = ([string]$a) -split ':', 2; $options[$name] = $value }
    if (-not $options.ContainsKey('/Set-Server')) { return Stop-FakeUtil 87 'Paramètre incorrect.' }
    $architecture = $options['/Architecture']
    if ($global:FakeArchitectures -notcontains $architecture) { return Stop-FakeUtil 87 "Architecture non valide : $architecture" }
    if ($options.ContainsKey('/N12BootProgram') -and -not $global:FakeUefiN12 -and $architecture -in 'x86uefi', 'x64uefi', 'arm64') { return Stop-FakeUtil 87 'Paramètre incorrect : /N12BootProgram' }
    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSPXE\Providers\BINLSVC\BootPrograms\$architecture"
    foreach ($pair in @('/BootProgram', 'Default'), @('/N12BootProgram', 'N12')) {
        if (-not $options.ContainsKey($pair[0])) { continue }
        $program = $options[$pair[0]]
        if ($program.Contains('/') -and $global:FakeSlash -eq 'Refuser') { return Stop-FakeUtil 123 'Syntaxe du nom de fichier incorrecte.' }
        if (-not (Test-FakeProgram $program)) { return Stop-FakeUtil 2 "Fichier introuvable : $program" }
        if ($global:FakeSlash -eq 'Convertir') { $program = $program.Replace('/', '\') }
        if (-not (Test-Path $key)) { $global:Fake.Registry[$key] = @{} }
        $global:Fake.Registry[$key][$pair[1]] = $program
    }
    # Le premier choix crée aussi les clés des postes UEFI, avec les programmes de Windows.
    foreach ($other in @('x86uefi', 'x86'), @('x64uefi', 'x64') | Where-Object { $global:FakeArchitectures -contains $_[0] }) {
        $otherKey = "HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSPXE\Providers\BINLSVC\BootPrograms\$($other[0])"
        if (-not (Test-Path $otherKey)) { $global:Fake.Registry[$otherKey] = @{ 'Default' = "Boot\$($other[1])\bootmgfw.efi"; 'N12' = "Boot\$($other[1])\bootmgfw.efi" } }
    }
    Save-FakeServer
    Stop-FakeUtil 0 'La commande a réussi.'
}

# --- Fonctionnalités, droits, pare-feu ---
function Get-WindowsFeature {
    param([string[]]$Name)
    $all = 'WDS', 'WDS-Deployment', 'Web-Server', 'Web-WebServer', 'Web-Common-Http', 'Web-Static-Content', 'Web-Filtering', 'Web-Scripting-Tools'
    foreach ($f in $all) { if (-not $Name -or $Name -contains $f) { [pscustomobject]@{ Name = $f; Installed = $global:Fake.Features -contains $f } } }
}
function Install-WindowsFeature {
    param([string[]]$Name)
    $global:Fake.Features = @($global:Fake.Features; 'Web-Server'; 'Web-WebServer'; 'Web-Common-Http'; $Name | Select-Object -Unique)
    $null = New-Item -ItemType Directory -Force (Join-Path $env:SystemDrive 'inetpub/wwwroot')
    [System.IO.File]::WriteAllText((Join-Path $env:SystemDrive 'inetpub/wwwroot/iisstart.htm'), 'IIS')
    if (-not (Test-Path ($global:FakePath + '.iis'))) { [Microsoft.Web.Administration.ServerManager]::Reset() }
    Save-FakeServer
    [pscustomobject]@{ Success = $true; RestartNeeded = 'No' }
}
function Uninstall-WindowsFeature {
    param([string[]]$Name)
    $global:Fake.Features = @($global:Fake.Features | Where-Object { $Name -notcontains $_ })
    $global:Fake.Services.W3SVC = 'Stopped'; $global:Fake.Services.WAS = 'Stopped'
    [System.IO.File]::Delete($global:FakePath + '.iis')
    Save-FakeServer
    [pscustomobject]@{ Success = $true; RestartNeeded = 'No' }
}
function Get-Acl {
    param([string]$LiteralPath)
    $rules = @($global:Fake.Grants | Where-Object { $_.StartsWith($LiteralPath + '|') } | ForEach-Object { [pscustomobject]@{ IdentityReference = [pscustomobject]@{ Value = $_.Split('|')[1] } } })
    [pscustomobject]@{ Rules = $rules } | Add-Member -PassThru -MemberType ScriptMethod -Name GetAccessRules -Value { param($a, $b, $c) $this.Rules }
}
Set-Item -Path 'function:global:icacls.exe' -Value {
    $folder, $verb, $who = $args
    $sid = ($who -split ':\(')[0].TrimStart('*')
    if ($verb -eq '/grant') { $global:Fake.Grants = @($global:Fake.Grants; "$folder|$sid") } else { $global:Fake.Grants = @($global:Fake.Grants | Where-Object { $_ -ne "$folder|$sid" }) }
    Save-FakeServer
    $global:LASTEXITCODE = 0
}
function New-NetFirewallRule { param($Name, $DisplayName, $Direction, $Protocol, $LocalPort, $Action) $global:Fake.Firewall = @($global:Fake.Firewall; "$Name $LocalPort"); Save-FakeServer }
function Invoke-WebRequest { param([string]$Uri, [string]$Method, [switch]$UseBasicParsing, [int]$TimeoutSec) $global:Calls.Add("web $Uri"); if ($global:FakeWeb) { throw $global:FakeWeb } }
$global:FakeWeb = $null
function Remove-NetFirewallRule { [CmdletBinding()]param($Name) $global:Fake.Firewall = @($global:Fake.Firewall | Where-Object { $_ -notlike "$Name *" }); Save-FakeServer }

if ($WithIis -and -not (Test-Path ($State + '.iis'))) { [Microsoft.Web.Administration.ServerManager]::Reset() }
function Add-Type { param([string]$Path) if (-not $Path.EndsWith('Microsoft.Web.Administration.dll')) { throw "Add-Type $Path" } }

# Empreinte de tout ce que le script peut changer, pour comparer avant et après.
function Get-FakeServer {
    $hash = [System.Security.Cryptography.SHA256]::Create()
    $files = @(Get-ChildItem -Recurse -Force -File $remote, $env:ProgramData, (Join-Path $env:SystemDrive 'inetpub') -ErrorAction SilentlyContinue |
        Sort-Object FullName | ForEach-Object { $_.FullName.Substring($env:SystemDrive.Length) + '=' + [System.Convert]::ToBase64String($hash.ComputeHash([System.IO.File]::ReadAllBytes($_.FullName))) })
    $folders = @(Get-ChildItem -Recurse -Force -Directory $remote, $env:ProgramData | Sort-Object FullName | ForEach-Object { $_.FullName })
    $registry = foreach ($key in ($global:Fake.Registry.Keys | Sort-Object)) { foreach ($name in ($global:Fake.Registry[$key].Keys | Sort-Object)) { "$key $name=" + ($global:Fake.Registry[$key][$name] -join ';') } }
    $iis = $(if (Test-Path ($global:FakePath + '.iis')) { [System.IO.File]::ReadAllText($global:FakePath + '.iis') })
    @($files; $folders; $registry; ($global:Fake.Features | Sort-Object); ($global:Fake.Services.Keys | Sort-Object | ForEach-Object { $_ + '=' + $global:Fake.Services[$_] }); $global:Fake.Grants; $global:Fake.Firewall; $iis) -join "`n"
}
Save-FakeServer
