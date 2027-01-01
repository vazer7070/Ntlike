<#
.SYNOPSIS
  Cherche des mots de passe d'essai dans tout un Windows, sous toutes les formes connues, et dit où ils sont, jamais leur valeur.
.DESCRIPTION
  Sans -Root : le Windows qui tourne, dans une console d'administrateur. Les ruches du registre sont d'abord copiées, sauf SAM et
  SECURITY, où tout est chiffré ; le secret LSA de l'ouverture de session automatique est comparé.
  Avec -Root : un disque monté (E:\) ou un dossier. Les ruches sont lues comme des fichiers.
  Formes : texte, texte échappé (XML, JSON, URL, PowerShell), Base64 d'un texte UTF-16 ou UTF-8 (mots de passe d'un fichier de
  réponses compris) ; chacune en UTF-8, UTF-16 et Latin-1. Journaux d'événements, tâches et ruches sont lus octet par octet. Un
  contenu compressé ou chiffré n'est pas reconnu.
  Renvoie un objet par lieu : Secret (son nom), Lieu, Forme, Nombre.
.PARAMETER Variables
  Variables d'environnement qui contiennent les secrets.
.PARAMETER Secrets
  Secrets par nom, à la place des variables d'environnement.
.PARAMETER Exclude
  Chemins à ignorer (caractères génériques), en plus des fichiers d'échange.
.PARAMETER Since
  Laisse de côté les fichiers créés et modifiés avant cette date : ceux de Windows et des logiciels, sur un poste installé depuis.
  Les dossiers des comptes, de ProgramData, des journaux, des tâches et de l'installation sont lus en entier.
.EXAMPLE
  $env:MDP = 'Essai-0123456789'; .\Find-Secrets.ps1 -Variables MDP -Root E:\
#>
[CmdletBinding()]
param(
    [string[]] $Variables = @(),
    [hashtable] $Secrets = @{},
    [string] $Root,
    [string[]] $Exclude = @(),
    [datetime] $Since = [datetime]::MinValue
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$source = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NtlikeSearch
{
    public sealed class Pattern
    {
        public string Secret; public string Form; public byte[] Bytes;
        public Pattern(string secret, string form, byte[] bytes) { Secret = secret; Form = form; Bytes = bytes; }
    }

    public sealed class Hit
    {
        public string Secret; public string Place; public string Form; public int Count;
    }

    // Recherche de plusieurs suites d'octets en une lecture : les deux premiers octets écartent presque toutes les positions.
    public sealed class Scanner
    {
        private const int Block = 1 << 20;
        private readonly Pattern[] _patterns;
        private readonly string[] _names;
        private readonly string[] _values;
        private readonly List<Pattern>[] _starts = new List<Pattern>[65536];
        private readonly int _longest;
        private readonly byte[] _buffer;
        public long Files; public long Bytes; public long Older;
        public DateTime Since = DateTime.MinValue;
        public string[] Always = new string[0];
        public readonly List<string> Unreadable = new List<string>();
        public readonly List<Hit> Hits = new List<Hit>();

        public Scanner(Pattern[] patterns, string[] names, string[] values)
        {
            _patterns = patterns;
            _names = names;
            _values = values;
            foreach (Pattern p in patterns)
            {
                int key = p.Bytes[0] | (p.Bytes[1] << 8);
                if (_starts[key] == null) { _starts[key] = new List<Pattern>(); }
                _starts[key].Add(p);
                _longest = Math.Max(_longest, p.Bytes.Length);
            }
            _buffer = new byte[Block + _longest];
        }

        public void ScanFile(string path, string place)
        {
            try
            {
                bool hive; int before = Hits.Count;
                using (FileStream stream = new FileStream(Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan))
                {
                    Files++;
                    Scan(stream, place, out hive);
                }

                if (hive && Hits.Count > before) { NameValues(path, place, before); }
            }
            catch (Exception e)
            {
                if (!IsRefusal(e)) { throw; }
                Unreadable.Add(place);
            }
        }

        private static bool IsRefusal(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException || e is System.Security.SecurityException;
        }

        // Windows PowerShell 5.1 ne lit un chemin de plus de 260 caractères que sous cette forme.
        private static string Long(string path)
        {
            return Path.DirectorySeparatorChar == '\\' && path.Length > 200 && !path.StartsWith("\\\\", StringComparison.Ordinal) ? "\\\\?\\" + path : path;
        }

        // Une ruche où un secret a été trouvé est relue clé par clé : le lieu devient la clé et la valeur.
        private void NameValues(string path, string place, int first)
        {
            byte[] bytes;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[stream.Length];
                int done = 0, read;
                while (done < bytes.Length && (read = stream.Read(bytes, done, bytes.Length - done)) > 0) { done += read; }
            }

            Dictionary<string, Hit> live = new Dictionary<string, Hit>();
            new Hive(bytes).Walk(delegate(string key, string name, byte[] data)
            {
                foreach (Pattern p in _patterns)
                {
                    if (IndexOf(data, p.Bytes) < 0) { continue; }
                    string value = place + " : " + key + "!" + (name.Length == 0 ? "(par défaut)" : name);
                    live[p.Secret + "\n" + p.Form + "\n" + value] = new Hit { Secret = p.Secret, Form = p.Form, Place = value, Count = 1 };
                }
            });
            if (live.Count > 0)
            {
                // Formes nommées : le lieu précis remplace celui de la ruche.
                for (int i = Hits.Count - 1; i >= first; i--)
                {
                    foreach (Hit named in live.Values) { if (named.Secret == Hits[i].Secret && named.Form == Hits[i].Form) { Hits.RemoveAt(i); break; } }
                }
                Hits.AddRange(live.Values);
            }

            for (int i = first; i < Hits.Count; i++) { if (Hits[i].Place == place) { Hits[i].Place = place + " (valeur supprimée, nom de clé ou journal de la ruche)"; } }
        }

        private static int IndexOf(byte[] data, byte[] pattern)
        {
            for (int i = 0; i + pattern.Length <= data.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j]) { j++; }
                if (j == pattern.Length) { return i; }
            }
            return -1;
        }

        public void Scan(Stream stream, string place, out bool hive)
        {
            hive = false;
            Dictionary<Pattern, int> found = new Dictionary<Pattern, int>();
            int kept = 0;
            while (true)
            {
                int read = stream.Read(_buffer, kept, _buffer.Length - kept);
                if (read <= 0) { break; }
                Bytes += read;
                int length = kept + read;
                if (kept == 0 && length > 4 && _buffer[0] == 'r' && _buffer[1] == 'e' && _buffer[2] == 'g' && _buffer[3] == 'f') { hive = true; }
                for (int i = 0; i + 1 < length; i++)
                {
                    List<Pattern> candidates = _starts[_buffer[i] | (_buffer[i + 1] << 8)];
                    if (candidates == null) { continue; }
                    foreach (Pattern p in candidates)
                    {
                        // Une suite entièrement dans la partie gardée a déjà été comptée.
                        if (i + p.Bytes.Length <= length && i + p.Bytes.Length > kept && Matches(p.Bytes, i))
                        {
                            int count; found.TryGetValue(p, out count); found[p] = count + 1;
                        }
                    }
                }
                kept = Math.Min(length, _longest - 1);
                Buffer.BlockCopy(_buffer, length - kept, _buffer, 0, kept);
            }
            foreach (KeyValuePair<Pattern, int> pair in found) { Add(pair.Key.Secret, place, pair.Key.Form, pair.Value); }
        }

        private void ScanName(string text, string place)
        {
            for (int i = 0; i < _values.Length; i++)
            {
                if (text.IndexOf(_values[i], StringComparison.OrdinalIgnoreCase) >= 0) { Add(_names[i], place, "nom du fichier", 1); }
            }
        }

        private void Add(string secret, string place, string form, int count)
        {
            Hits.Add(new Hit { Secret = secret, Place = place, Form = form, Count = count });
        }

        private bool Matches(byte[] bytes, int offset)
        {
            for (int j = 2; j < bytes.Length; j++) { if (_buffer[offset + j] != bytes[j]) { return false; } }
            return true;
        }

        // Tous les fichiers d'un dossier, sans suivre les jonctions.
        public void ScanFolder(string folder, string[] excluded, Dictionary<string, bool> hives)
        {
            Stack<string> folders = new Stack<string>();
            folders.Push(folder);
            while (folders.Count > 0)
            {
                string current = folders.Pop();
                FileSystemInfo[] entries;
                try { entries = new DirectoryInfo(Long(current)).GetFileSystemInfos(); }
                catch (Exception e)
                {
                    if (!IsRefusal(e)) { throw; }
                    Unreadable.Add(current);
                    continue;
                }
                string start = current[current.Length - 1] == Path.DirectorySeparatorChar ? current : current + Path.DirectorySeparatorChar;
                foreach (FileSystemInfo entry in entries)
                {
                    string path = start + entry.Name;
                    if (IsExcluded(path, excluded)) { continue; }
                    ScanName(entry.Name, path);
                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        if ((entry.Attributes & FileAttributes.ReparsePoint) == 0) { folders.Push(path); }
                    }
                    else if (hives.ContainsKey(path)) { continue; }
                    else if (entry.CreationTimeUtc < Since && entry.LastWriteTimeUtc < Since && !IsExcluded(path, Always)) { Older++; }
                    else { ScanFile(path, path); }
                }
            }
        }

        private static bool IsExcluded(string path, string[] excluded)
        {
            foreach (string pattern in excluded)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(path, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) { return true; }
            }
            return false;
        }
    }

    // Ruche du registre lue sans Windows : clés, valeurs et données (blocs « db » compris).
    public sealed class Hive
    {
        public delegate void ValueHandler(string key, string name, byte[] data);
        private readonly byte[] _bytes;

        public Hive(byte[] bytes) { _bytes = bytes; }

        public void Walk(ValueHandler handler) { Key(Cell(Int(0x24)), "", handler, 0); }

        private void Key(int cell, string parent, ValueHandler handler, int depth)
        {
            if (cell == 0 || depth > 512 || !Is(cell, 'n', 'k')) { return; }
            string name = Name(cell + 0x4C, Short(cell + 0x48), (Short(cell + 2) & 0x20) != 0);
            string key = depth == 0 ? "" : (parent.Length == 0 ? name : parent + "\\" + name);
            int count = Int(cell + 0x24), list = count > 0 ? Cell(Int(cell + 0x28)) : 0;
            for (int i = 0; list != 0 && i < count && list + 4 * i + 4 <= _bytes.Length; i++)
            {
                int value = Cell(Int(list + 4 * i));
                if (value == 0 || !Is(value, 'v', 'k')) { continue; }
                handler(key, Name(value + 0x14, Short(value + 2), (Short(value + 0x10) & 1) != 0), Data(value));
            }
            if (Int(cell + 0x14) > 0) { Keys(Cell(Int(cell + 0x1C)), key, handler, depth + 1); }
        }

        private void Keys(int list, string parent, ValueHandler handler, int depth)
        {
            if (list == 0 || depth > 512) { return; }
            int count = Short(list + 2);
            for (int i = 0; i < count; i++)
            {
                if (Is(list, 'l', 'f') || Is(list, 'l', 'h')) { Key(Cell(Int(list + 4 + 8 * i)), parent, handler, depth); }
                else if (Is(list, 'l', 'i')) { Key(Cell(Int(list + 4 + 4 * i)), parent, handler, depth); }
                else if (Is(list, 'r', 'i')) { Keys(Cell(Int(list + 4 + 4 * i)), parent, handler, depth); }
            }
        }

        private byte[] Data(int value)
        {
            uint size = (uint)Int(value + 4);
            if ((size & 0x80000000) != 0) { return Copy(value + 8, (int)Math.Min(size & 0x7FFFFFFF, 4)); }
            int cell = Cell(Int(value + 8));
            if (cell == 0) { return new byte[0]; }
            if (size <= 16344 || !Is(cell, 'd', 'b')) { return Copy(cell, (int)size); }
            MemoryStream data = new MemoryStream();
            int list = Cell(Int(cell + 4));
            for (int i = 0; list != 0 && i < Short(cell + 2); i++)
            {
                byte[] part = Copy(Cell(Int(list + 4 * i)), (int)Math.Min(16344, size - data.Length));
                data.Write(part, 0, part.Length);
            }
            return data.ToArray();
        }

        private int Cell(int offset) { return offset <= 0 || offset + 0x1004 >= _bytes.Length ? 0 : offset + 0x1004; }

        private bool Is(int at, char first, char second) { return at + 2 <= _bytes.Length && _bytes[at] == first && _bytes[at + 1] == second; }

        private int Int(int at) { return at < 0 || at + 4 > _bytes.Length ? 0 : BitConverter.ToInt32(_bytes, at); }

        private int Short(int at) { return at < 0 || at + 2 > _bytes.Length ? 0 : BitConverter.ToUInt16(_bytes, at); }

        private byte[] Copy(int at, int length)
        {
            if (at <= 0 || length <= 0 || at >= _bytes.Length) { return new byte[0]; }
            byte[] copy = new byte[Math.Min(length, _bytes.Length - at)];
            Buffer.BlockCopy(_bytes, at, copy, 0, copy.Length);
            return copy;
        }

        private string Name(int at, int length, bool ascii)
        {
            byte[] bytes = Copy(at, length);
            return ascii ? Encoding.GetEncoding(28591).GetString(bytes) : Encoding.Unicode.GetString(bytes);
        }
    }

    // Secret LSA « DefaultPassword » : mot de passe de l'ouverture de session automatique.
    public static class Lsa
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Text { public ushort Length; public ushort Maximum; public IntPtr Buffer; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes { public int Length; public IntPtr Root; public IntPtr Name; public int Flags; public IntPtr Security; public IntPtr Quality; }

        [DllImport("advapi32.dll")] private static extern uint LsaOpenPolicy(IntPtr system, ref Attributes attributes, uint access, out IntPtr policy);
        [DllImport("advapi32.dll")] private static extern uint LsaRetrievePrivateData(IntPtr policy, ref Text name, out IntPtr data);
        [DllImport("advapi32.dll")] private static extern uint LsaFreeMemory(IntPtr memory);
        [DllImport("advapi32.dll")] private static extern uint LsaClose(IntPtr policy);
        [DllImport("advapi32.dll")] private static extern int LsaNtStatusToWinError(uint status);

        public static string Read(string name)
        {
            IntPtr policy; IntPtr data = IntPtr.Zero;
            Attributes attributes = new Attributes(); attributes.Length = Marshal.SizeOf(typeof(Attributes));
            uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x4, out policy);
            if (status != 0) { throw new System.ComponentModel.Win32Exception(LsaNtStatusToWinError(status)); }
            Text key = new Text(); key.Buffer = Marshal.StringToHGlobalUni(name); key.Length = (ushort)(name.Length * 2); key.Maximum = (ushort)(key.Length + 2);
            try
            {
                status = LsaRetrievePrivateData(policy, ref key, out data);
                // STATUS_OBJECT_NAME_NOT_FOUND : aucun mot de passe.
                if (status == 0xC0000034) { return null; }
                if (status != 0) { throw new System.ComponentModel.Win32Exception(LsaNtStatusToWinError(status)); }
                if (data == IntPtr.Zero) { return null; }
                Text value = (Text)Marshal.PtrToStructure(data, typeof(Text));
                return value.Buffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(value.Buffer, value.Length / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(key.Buffer);
                if (data != IntPtr.Zero) { LsaFreeMemory(data); }
                LsaClose(policy);
            }
        }
    }
}
'@
# Windows PowerShell 5.1 prend un avertissement du compilateur pour une erreur.
if (-not ('NtlikeSearch.Scanner' -as [type])) { Add-Type -TypeDefinition $source -IgnoreWarnings }

# Partie d'un Base64 qui ne dépend ni de ce qui précède, ni de ce qui suit le secret, pour chacun des trois alignements.
function Get-Base64Core([byte[]] $Bytes) {
    foreach ($shift in 0..2) {
        $skip = @(0, 2, 1)[$shift]
        $length = $Bytes.Length - $skip
        $length -= $length % 3
        if ($length -ge 6) { [Convert]::ToBase64String($Bytes, $skip, $length) }
    }
}

function Get-Forms([string] $Value) {
    [pscustomobject]@{ Name = 'texte'; Text = $Value }
    $xml = $Value.Replace('&', '&amp;').Replace('<', '&lt;').Replace('>', '&gt;')
    [pscustomobject]@{ Name = 'XML'; Text = $xml }
    [pscustomobject]@{ Name = 'XML'; Text = $xml.Replace('"', '&quot;').Replace("'", '&apos;') }
    $json = $Value.Replace('\', '\\').Replace('"', '\"')
    [pscustomobject]@{ Name = 'JSON'; Text = $json }
    [pscustomobject]@{ Name = 'JSON'; Text = -join ($json.ToCharArray() | ForEach-Object { if ([int]$_ -gt 126 -or "$_" -in '<', '>', '&', "'", '+') { '\u{0:x4}' -f [int]$_ } else { $_ } }) }
    [pscustomobject]@{ Name = 'JSON'; Text = -join ($json.ToCharArray() | ForEach-Object { if ([int]$_ -gt 126 -or "$_" -in '<', '>', '&', "'", '+') { '\u{0:X4}' -f [int]$_ } else { $_ } }) }
    # Selon le programme, !'()* sont codés dans une adresse ou laissés tels quels.
    $url = [regex]::Replace([Uri]::EscapeDataString($Value), '[!''()*]', { '%{0:X2}' -f [int][char]$args[0].Value })
    [pscustomobject]@{ Name = 'URL'; Text = $url }
    [pscustomobject]@{ Name = 'URL'; Text = $url.Replace('%21', '!').Replace('%27', "'").Replace('%28', '(').Replace('%29', ')').Replace('%2A', '*') }
    [pscustomobject]@{ Name = 'PowerShell'; Text = $Value.Replace("'", "''") }
    foreach ($core in Get-Base64Core ([Text.Encoding]::Unicode.GetBytes($Value))) { [pscustomobject]@{ Name = "Base64 d'un texte UTF-16"; Text = $core } }
    foreach ($core in Get-Base64Core ([Text.Encoding]::UTF8.GetBytes($Value))) { [pscustomobject]@{ Name = "Base64 d'un texte UTF-8"; Text = $core } }
}

$wanted = [ordered]@{}
foreach ($name in $Variables) {
    $value = [Environment]::GetEnvironmentVariable($name)
    if (-not $value) { throw "Variable d'environnement vide : $name" }
    $wanted[$name] = $value
}
foreach ($name in $Secrets.Keys) { $wanted["$name"] = "$($Secrets[$name])" }
if ($wanted.Count -eq 0) { throw 'Aucun secret à chercher : -Variables ou -Secrets.' }

$encodings = [ordered]@{ 'UTF-8' = [Text.Encoding]::UTF8; 'UTF-16' = [Text.Encoding]::Unicode; 'UTF-16 BE' = [Text.Encoding]::BigEndianUnicode; 'Latin-1' = [Text.Encoding]::GetEncoding(28591) }
$patterns = New-Object 'System.Collections.Generic.List[NtlikeSearch.Pattern]'
foreach ($name in $wanted.Keys) {
    # Trop court, il se trouverait par hasard dans des milliers de fichiers.
    if ($wanted[$name].Length -lt 8) { throw "Secret de moins de 8 caractères : $name" }
    $seen = @{}
    foreach ($form in Get-Forms $wanted[$name]) {
        foreach ($encoding in $encodings.Keys) {
            $bytes = $encodings[$encoding].GetBytes($form.Text)
            $key = [BitConverter]::ToString($bytes)
            if ($seen.ContainsKey($key)) { continue }
            $seen[$key] = $true
            $patterns.Add((New-Object NtlikeSearch.Pattern $name, "$($form.Name), $encoding", $bytes))
        }
    }
}

$scanner = New-Object NtlikeSearch.Scanner $patterns.ToArray(), ([string[]]@($wanted.Keys)), ([string[]]@($wanted.Values))
$clock = [Diagnostics.Stopwatch]::StartNew()
$live = -not $Root
if ($live) { $Root = "$env:SystemDrive\" }
$Root = (Resolve-Path -LiteralPath $Root).ProviderPath
if ($Since -gt [datetime]::MinValue) {
    # Là où Windows et les programmes écrivent, une date ne dit pas tout : un journal ouvert garde l'ancienne, une copie celle de l'original.
    $scanner.Since = $Since.ToUniversalTime()
    $scanner.Always = @('^' + [regex]::Escape($Root.TrimEnd('\', '/')) + '[\\/](Users|ProgramData|Windows[\\/](Logs|Panther|Setup|Temp|debug|ServiceProfiles|System32[\\/](config|LogFiles|Tasks|winevt)))[\\/]')
}
# Fichiers d'échange : la mémoire de l'ordinateur, que Windows écrase.
$excluded = @('[\\/](pagefile|swapfile|hiberfil)\.sys$') + @($Exclude | ForEach-Object { '^' + [regex]::Escape($_).Replace('\*', '.*') + '$' })
$hives = New-Object 'System.Collections.Generic.Dictionary[string,bool]' ([StringComparer]::OrdinalIgnoreCase)

if ($live) {
    $copies = Join-Path ([IO.Path]::GetTempPath()) ('ntlike-ruches-' + [Guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Path $copies)
    try {
        # Les ruches ouvertes ne se lisent pas comme des fichiers : reg.exe les copie. hivelist donne le fichier de chacune.
        $list = Get-Item -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\hivelist'
        $index = 0
        foreach ($entry in $list.GetValueNames()) {
            $file = "$($list.GetValue($entry))"
            # Les autres noms sont ceux de ruches d'applications, que reg.exe ne copie pas.
            if (-not $file -or $entry -notmatch '^\\REGISTRY\\(MACHINE|USER)\\') { continue }
            $path = $file -replace '^\\Device\\HarddiskVolume\d+', $env:SystemDrive
            foreach ($suffix in '', '.LOG1', '.LOG2') { $hives["$path$suffix"] = $true }
            # Windows n'y garde que des empreintes et des secrets chiffrés, et un antivirus peut prendre leur copie pour un vol de mots de passe.
            if ($entry -in '\REGISTRY\MACHINE\SAM', '\REGISTRY\MACHINE\SECURITY') { continue }
            $key = $entry -replace '^\\REGISTRY\\MACHINE\\', 'HKLM\' -replace '^\\REGISTRY\\USER\\', 'HKU\'
            $copy = Join-Path $copies ("{0}.hiv" -f $index++)
            $previous = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            & "$env:SystemRoot\System32\reg.exe" save $key $copy /y 2>&1 | Out-Null
            $code = $LASTEXITCODE
            $ErrorActionPreference = $previous
            if ($code -ne 0) { $scanner.Unreadable.Add("Registre $key"); continue }
            $scanner.ScanFile($copy, "Registre $key")
        }
    }
    finally { Remove-Item -LiteralPath $copies -Recurse -Force -ErrorAction SilentlyContinue }

    $password = [NtlikeSearch.Lsa]::Read('DefaultPassword')
    foreach ($name in $wanted.Keys) {
        if ($password -and $password -ceq $wanted[$name]) { $scanner.Hits.Add((New-Object NtlikeSearch.Hit -Property @{ Secret = $name; Place = 'Secret LSA DefaultPassword'; Form = 'chiffré par Windows'; Count = 1 })) }
    }
    $password = $null
}
$scanner.ScanFolder($Root, [string[]]$excluded, $hives)

function Hide-Value([string] $Text) {
    foreach ($value in $wanted.Values) { $Text = $Text -replace [regex]::Escape($value), '***' }
    $Text
}
$result = @($scanner.Hits | Sort-Object Place, Secret, Form | ForEach-Object { [pscustomobject]@{ Secret = $_.Secret; Lieu = (Hide-Value $_.Place); Forme = $_.Form; Nombre = $_.Count } })
Write-Host ('{0} fichiers, {1:N1} Go lus en {2:N0} s ; {3} illisibles ; {4} antérieurs non lus ; {5} lieu(x).' -f $scanner.Files, ($scanner.Bytes / 1GB), $clock.Elapsed.TotalSeconds, $scanner.Unreadable.Count, $scanner.Older, @($result | ForEach-Object Lieu | Sort-Object -Unique).Count)
$scanner.Unreadable | Select-Object -First 50 | ForEach-Object { Write-Host ('  illisible : ' + (Hide-Value $_)) }
$result
