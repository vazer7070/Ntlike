using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>
/// Vérifications des scripts générés. La syntaxe PowerShell est analysée par l'AST de <c>pwsh</c> (s'il est installé) ;
/// les constructions propres à PowerShell 7 sont refusées car les scripts visent Windows PowerShell 5.1. Sous Windows,
/// chaque script est aussi analysé par Windows PowerShell 5.1, dont l'analyseur fait autorité. Chaque problème indique le
/// moteur qui l'a signalé. Définir <c>NTLIKE_REQUIRE_PWSH=1</c> (CI) pour échouer si <c>pwsh</c> est absent.
/// </summary>
public static class ScriptChecks
{
    /// <summary>Résultats par script : le même script est souvent vérifié par plusieurs tests.</summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyList<string>> Results = new(StringComparer.Ordinal);

    /// <summary><c>pwsh</c> (PowerShell 7) est installé.</summary>
    public static bool PowerShellAvailable => PowerShellEngine.Seven is not null;

    /// <summary>Windows PowerShell 5.1 est disponible (Windows uniquement).</summary>
    public static bool WindowsPowerShellAvailable => PowerShellEngine.Desktop is not null;

    /// <summary>
    /// Erreurs de syntaxe et constructions PS7 trouvées dans le script, précédées du nom du moteur
    /// (<c>[Windows PowerShell 5.1…]</c>) ; vide si le script est conforme ou si aucun moteur n'est installé.
    /// </summary>
    public static IReadOnlyList<string> PowerShell51Problems(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (PowerShellEngine.Seven is null && Environment.GetEnvironmentVariable("NTLIKE_REQUIRE_PWSH") == "1")
        {
            throw new InvalidOperationException("pwsh est requis (NTLIKE_REQUIRE_PWSH=1) mais introuvable.");
        }

        return Results.GetOrAdd(script, static text =>
        {
            var problems = new List<string>();
            if (PowerShellEngine.Seven is { } pwsh)
            {
                problems.AddRange(Analyze(pwsh, text));
            }

            if (PowerShellEngine.Desktop is { } powershell)
            {
                problems.AddRange(Analyze(powershell, text));
            }

            return problems;
        });
    }

    /// <summary>Texte d'une fonction d'un modèle embarqué, dont l'accolade finale est en début de ligne.</summary>
    public static string Function(string template, string name)
    {
        var text = Ntlike.Core.Catalog.EmbeddedTemplates.ReadText(template).ReplaceLineEndings("\n");
        var start = text.IndexOf("function " + name + " {", StringComparison.Ordinal);
        var end = start;
        do
        {
            // Une accolade en début de ligne peut aussi fermer le C# d'un texte @'…'@.
            end = text.IndexOf("\n}\n", end, StringComparison.Ordinal) + 2;
        }
        while (Regex.Count(text[start..end], "@['\"]\n") != Regex.Count(text[start..end], "\n['\"]@"));
        return text[start..(end + 1)];
    }

    /// <summary>
    /// Analyse un script avec un moteur PowerShell. La stratégie d'exécution de la machine est ignorée, et la variable
    /// <c>PSModulePath</c> retirée : héritée de <c>pwsh</c>, elle empêcherait Windows PowerShell de charger ses modules.
    /// </summary>
    internal static IReadOnlyList<string> Analyze(string executable, string script)
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-ps-");
        try
        {
            var scriptPath = Path.Combine(directory.FullName, "script.ps1");
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var checkerPath = Path.Combine(directory.FullName, "check.ps1");
            File.WriteAllText(checkerPath, CheckerScript, new UTF8Encoding(true));

            var start = new ProcessStartInfo(executable, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", checkerPath, scriptPath])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            start.Environment.Remove("PSModulePath");
            using var process = Process.Start(start) ?? throw new InvalidOperationException($"Impossible de lancer {executable}.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("Analyse PowerShell trop longue.");
            }

            var problems = stdout.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (process.ExitCode is not (0 or 1) || (process.ExitCode == 1 && problems.Count == 0))
            {
                problems.Add($"[{Path.GetFileName(executable)}] échec de l'analyse (code {process.ExitCode}) : {stderr.Result.Trim()}");
            }

            return problems;
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Échoue avec la liste des problèmes si le script n'est pas du PowerShell 5.1 valide.</summary>
    public static void AssertPowerShell51(string script)
    {
        var problems = PowerShell51Problems(script);
        Assert.True(problems.Count == 0, "Script PowerShell non conforme :" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Même contrôle pour un extrait exécuté par un Windows installé, qui n'a pas toujours mieux que PowerShell 4.0 (Windows Server 2012 R2). Un
    /// script complet le demande lui-même par sa première ligne : <see cref="AssertPowerShell51"/> suffit alors.
    /// </summary>
    public static void AssertPowerShell40(string script) => AssertPowerShell51("#Requires -Version 4.0\r\n" + script);

    /// <summary>
    /// Échoue si un extrait contenant un secret comporte l'un des mots qui font journaliser d'office un bloc de script par Windows
    /// PowerShell (événement 4104, lisible par tout utilisateur connecté), même si la journalisation n'est pas activée.
    /// </summary>
    public static void AssertNoAutomaticScriptLogging(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var found = AutomaticallyLoggedWords.Where(w => script.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(found.Count == 0, "Mots qui font journaliser le script d'office : " + string.Join(", ", found));
    }

    /// <summary>Mots de <c>ScriptBlock.CheckSuspiciousContent</c> (code source public de PowerShell), recherchés sans tenir compte de la casse.</summary>
    private static readonly string[] AutomaticallyLoggedWords =
        ("Add-Type DllImport DefineDynamicAssembly DefineDynamicModule DefineType DefineConstructor CreateType DefineLiteral DefineEnum DefineField ILGenerator "
        + "Emit UnverifiableCodeAttribute DefinePInvokeMethod GetTypes GetAssemblies Methods Properties GetConstructor GetDefaultMembers GetEvent GetField "
        + "GetInterface GetMember GetMethod GetNestedType GetProperties GetProperty InvokeMember MakeArrayType MakeByRefType MakeGenericType MakePointerType "
        + "DeclaringMethod DeclaringType ReflectedType TypeHandle TypeInitializer UnderlyingSystemType InteropServices Marshal AllocHGlobal PtrToStructure "
        + "StructureToPtr FreeHGlobal IntPtr MemoryStream DeflateStream FromBase64String EncodedCommand Bypass ToBase64String ExpandString GetPowerShell "
        + "OpenProcess VirtualAlloc VirtualFree WriteProcessMemory CreateUserThread CloseHandle GetDelegateForFunctionPointer CreateThread memcpy LoadLibrary "
        + "GetModuleHandle GetProcAddress VirtualProtect FreeLibrary ReadProcessMemory CreateRemoteThread AdjustTokenPrivileges WriteByte OpenThreadToken "
        + "PtrToString ZeroFreeGlobalAllocUnicode GetTokenInformation SetThreadToken ImpersonateLoggedOnUser RevertToSelf GetLogonSessionData "
        + "CreateProcessWithToken DuplicateTokenEx OpenWindowStation OpenDesktop MiniDumpWriteDump AddSecurityPackage EnumerateSecurityPackages GetProcessHandle "
        + "DangerousGetHandle CryptoServiceProvider Cryptography RijndaelManaged CryptoStream CreateEncryptor CreateDecryptor TransformFinalBlock DeviceIoControl "
        + "SetInformationProcess PasswordDeriveBytes GetAsyncKeyState GetKeyboardState GetForegroundWindow BindingFlags NonPublic ScriptBlockLogging "
        + "LogPipelineExecutionDetails ProtectedEventLogging").Split(' ');

    /// <summary>Fichier .cmd/.bat : fins de ligne CRLF uniquement et ASCII (sauf <c>chcp 65001</c> en tête).</summary>
    public static void AssertBatchFile(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] == '\n')
            {
                Assert.True(i > 0 && content[i - 1] == '\r', $"Fin de ligne LF sans CR à la position {i}.");
            }

            if (content[i] == '\r')
            {
                Assert.True(i + 1 < content.Length && content[i + 1] == '\n', $"CR isolé à la position {i}.");
            }
        }

        var hasUtf8CodePage = content.Contains("chcp 65001", StringComparison.OrdinalIgnoreCase);
        if (!hasUtf8CodePage)
        {
            var nonAscii = content.Select((c, i) => (c, i)).FirstOrDefault(x => x.c > 127);
            Assert.True(nonAscii.c == default, $"Caractère non ASCII '{nonAscii.c}' à la position {nonAscii.i} (ajouter chcp 65001 ou l'éviter).");
        }
    }

    /// <summary>
    /// Analyse le script avec l'AST et signale les jetons PS7 (??, ??=, ?., ?[, &amp;&amp;, ||, opérateur ternaire)
    /// et les paramètres -Parallel. Sortie : une ligne par problème, précédée du moteur et de sa version ; code 1 s'il y en
    /// a. Exécuté par <c>pwsh</c> et par Windows PowerShell 5.1 : valide avec les deux, sans applet de module (chargement
    /// automatique inutile) et avec une sortie en UTF-8 quelle que soit la page de codes de la console.
    /// </summary>
    internal const string CheckerScript = """
        param([string]$Path)
        $tokens = $null
        $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
        $problems = [System.Collections.Generic.List[string]]::new()
        foreach ($e in $errors) { $problems.Add("Ligne $($e.Extent.StartLineNumber): $($e.Message)") }
        $forbidden = @('QuestionQuestion', 'QuestionQuestionEquals', 'QuestionDot', 'QuestionLBracket', 'AndAnd', 'OrOr', 'QuestionMark')
        foreach ($t in $tokens) {
            if ($forbidden -contains $t.Kind.ToString()) {
                $problems.Add("Ligne $($t.Extent.StartLineNumber): syntaxe PowerShell 7 interdite '$($t.Text)' ($($t.Kind))")
            }
        }
        $parallel = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandParameterAst] -and $n.ParameterName -eq 'Parallel' }, $true)
        foreach ($p in $parallel) { $problems.Add("Ligne $($p.Extent.StartLineNumber): -Parallel n'existe pas en PowerShell 5.1") }
        # La virgule passe avant le plus : « 'a' + $x, $y » est un seul texte, pas une liste de deux.
        foreach ($sum in $ast.FindAll({ param($n) ($n -is [System.Management.Automation.Language.BinaryExpressionAst]) -and ($n.Operator -eq 'Plus') -and ($n.Right -is [System.Management.Automation.Language.ArrayLiteralAst]) }, $true)) {
            $problems.Add("Ligne $($sum.Extent.StartLineNumber): liste sans parenthèses après un + : $($sum.Right.Extent.Text)")
        }
        # Lancé par « powershell.exe -File », 5.1 calcule les valeurs par défaut du script avant de connaître son dossier.
        if ($ast.ParamBlock) {
            foreach ($v in $ast.ParamBlock.FindAll({ param($n) $n -is [System.Management.Automation.Language.VariableExpressionAst] }, $true)) {
                if (@('PSScriptRoot', 'PSCommandPath', 'MyInvocation') -contains $v.VariablePath.UserPath) { $problems.Add("Ligne $($v.Extent.StartLineNumber): $($v.Extent.Text) est vide dans une valeur par défaut du script") }
            }
        }
        # Script d'un Windows installé : rien de ce qui est venu après PowerShell 4.0, .NET Framework 4.5.1 et Windows Server 2012 R2.
        if ($ast.ScriptRequirements -and $ast.ScriptRequirements.RequiredPSVersion -and $ast.ScriptRequirements.RequiredPSVersion.Major -eq 4) {
            # D'après les assemblys de référence de Microsoft (Microsoft.PowerShell.4 et .5.ReferenceAssemblies) et la documentation de 5.1.
            $commands = @('Add-LocalGroupMember', 'Disable-LocalUser', 'Enable-LocalUser', 'Get-LocalGroup', 'Get-LocalGroupMember', 'Get-LocalUser', 'New-LocalGroup',
                'New-LocalUser', 'Remove-LocalGroup', 'Remove-LocalGroupMember', 'Remove-LocalUser', 'Rename-LocalGroup', 'Rename-LocalUser', 'Set-LocalGroup', 'Set-LocalUser',
                'Clear-RecycleBin', 'Compress-Archive', 'ConvertFrom-SddlString', 'ConvertFrom-String', 'Expand-Archive', 'Format-Hex', 'Get-Clipboard', 'Get-CmsMessage',
                'Get-ComputerInfo', 'Get-ItemPropertyValue', 'Get-TimeZone', 'Import-PowerShellDataFile', 'New-FileCatalog', 'New-Guid', 'New-TemporaryFile', 'Protect-CmsMessage',
                'Register-ArgumentCompleter', 'Set-Clipboard', 'Set-TimeZone', 'Test-FileCatalog', 'Unprotect-CmsMessage', 'Write-Information',
                'Find-Module', 'Find-Package', 'Get-InstalledModule', 'Get-Package', 'Get-PackageProvider', 'Install-Module', 'Install-Package', 'Install-PackageProvider',
                'Install-Script', 'Save-Module', 'Set-PSRepository', 'Uninstall-Package',
                'Disable-PnpDevice', 'Enable-PnpDevice', 'Get-PnpDevice', 'Get-PnpDeviceProperty', 'Add-WindowsCapability', 'Get-WindowsCapability', 'Remove-WindowsCapability',
                'Copy-UserInternationalSettingsToSystem', 'Get-InstalledLanguage', 'Install-Language', 'Set-SystemPreferredUILanguage', 'Uninstall-Language')
            # Fonctions qui savent se passer de la commande : liste vide, présence vérifiée avant, ou autre méthode ensuite.
            $aware = @('Install-NtlikeWingetModulePackage', 'Get-NtlHostCapabilities', 'Sync-NtlCapabilities', 'Add-NtlLanguage', 'Sync-NtlRemovedLanguages',
                'Sync-NtlLanguages', 'Sync-NtlDefaultLanguage', 'Set-NtlSystemAccountLanguage', 'Test-NtlLink')
            $parameters = @('NoNewline', 'InformationAction', 'InformationVariable', 'SkipLast', 'FullyQualifiedModule', 'IncludeInvocationHeader', 'OutputDirectory', 'NoWait')
            $types = @('InformationRecord', 'HostInformationMessage', 'CodeGeneration', 'RuntimeInformation', 'ArgumentCompleter')
            $members = @('new', 'FromUnixTimeSeconds', 'FromUnixTimeMilliseconds', 'ToUnixTimeSeconds', 'ToUnixTimeMilliseconds', 'GetRSAPrivateKey', 'GetRSAPublicKey')
            # PowerShell 5.0 l'a ajoutée aux fichiers : avant, elle est vide sans erreur. « Target », venue avec elle, est aussi un nom de nos données.
            $properties = @('LinkType')
            $isAware = {
                param($n)
                $function = $n.Parent
                while ($function -and ($function -isnot [System.Management.Automation.Language.FunctionDefinitionAst])) { $function = $function.Parent }
                $function -and ($aware -contains $function.Name)
            }
            foreach ($node in $ast.FindAll({ param($n) $true }, $true)) {
                $found = $null
                $kind = $node.GetType().Name
                if (($kind -eq 'TypeDefinitionAst') -or ($kind -eq 'UsingStatementAst')) { $found = 'class, enum ou using' }
                elseif ($kind -eq 'CommandAst') {
                    $name = $node.GetCommandName()
                    if ($commands -contains $name) {
                        if (-not (& $isAware $node)) { $found = $name }
                    }
                    elseif (($name -eq 'Get-ChildItem') -and ($node.Extent.Text -match ' -Depth\b')) { $found = 'Get-ChildItem -Depth' }
                    elseif (($name -eq 'New-Item') -and ($node.Extent.Text -match '\b(SymbolicLink|Junction|HardLink)\b')) { $found = 'New-Item, lien' }
                }
                elseif (($kind -eq 'CommandParameterAst') -and ($parameters -contains $node.ParameterName)) { $found = '-' + $node.ParameterName }
                # Spécification de PowerShell 3.0, § 7.12 : opérateur réservé, le script entier est refusé.
                elseif (($node -is [System.Management.Automation.Language.RedirectionAst]) -and ([int]$node.FromStream -eq 6)) { $found = 'flux 6' }
                elseif ((($kind -eq 'TypeExpressionAst') -or ($kind -eq 'TypeConstraintAst')) -and ($types -contains $node.TypeName.FullName.Split('.')[-1])) { $found = '[' + $node.TypeName.FullName + ']' }
                elseif (($kind -eq 'InvokeMemberExpressionAst') -and $node.Static -and ($members -contains [string]$node.Member.Value)) { $found = '::' + $node.Member.Value + '()' }
                elseif (($kind -eq 'MemberExpressionAst') -and (-not $node.Static) -and ($properties -contains [string]$node.Member.Value) -and -not (& $isAware $node)) { $found = '.' + $node.Member.Value }
                if ($found) { $problems.Add("Ligne $($node.Extent.StartLineNumber): absent de PowerShell 4.0 ou de Windows Server 2012 R2 : $found") }
            }
        }
        $engine = 'PowerShell '
        if ('Desktop' -eq $PSVersionTable.PSEdition) { $engine = 'Windows PowerShell ' }
        $text = [System.Text.StringBuilder]::new()
        foreach ($p in $problems) {
            [void]$text.Append('[').Append($engine).Append($PSVersionTable.PSVersion.ToString()).Append('] ').Append(($p -replace '\s+', ' ')).Append("`n")
        }
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($text.ToString())
        $stdout = [System.Console]::OpenStandardOutput()
        $stdout.Write($bytes, 0, $bytes.Length)
        $stdout.Flush()
        if ($problems.Count -gt 0) { exit 1 }
        exit 0
        """;
}
