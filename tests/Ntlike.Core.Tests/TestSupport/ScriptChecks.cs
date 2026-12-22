using System.Diagnostics;
using System.Text;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>
/// Vérifications des scripts générés. La syntaxe PowerShell est analysée par l'AST de <c>pwsh</c> (s'il est installé) ;
/// les constructions propres à PowerShell 7 sont refusées car les scripts visent Windows PowerShell 5.1.
/// Définir <c>NTLIKE_REQUIRE_PWSH=1</c> (CI) pour échouer si <c>pwsh</c> est absent.
/// </summary>
public static class ScriptChecks
{
    private static readonly Lazy<string?> Pwsh = new(FindPwsh);

    public static bool PowerShellAvailable => Pwsh.Value is not null;

    /// <summary>Erreurs de syntaxe et constructions PS7 trouvées dans le script (vide si conforme ou pwsh absent).</summary>
    public static IReadOnlyList<string> PowerShell51Problems(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (Pwsh.Value is null)
        {
            if (Environment.GetEnvironmentVariable("NTLIKE_REQUIRE_PWSH") == "1")
            {
                throw new InvalidOperationException("pwsh est requis (NTLIKE_REQUIRE_PWSH=1) mais introuvable.");
            }

            return [];
        }

        var directory = Directory.CreateTempSubdirectory("ntlike-ps-");
        try
        {
            var scriptPath = Path.Combine(directory.FullName, "script.ps1");
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var checkerPath = Path.Combine(directory.FullName, "check.ps1");
            File.WriteAllText(checkerPath, CheckerScript, new UTF8Encoding(true));

            var start = new ProcessStartInfo(Pwsh.Value, ["-NoProfile", "-NonInteractive", "-File", checkerPath, scriptPath])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer pwsh.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("Analyse PowerShell trop longue.");
            }

            var problems = stdout.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (process.ExitCode is not (0 or 1))
            {
                problems.Add($"pwsh a échoué (code {process.ExitCode}) : {stderr.Result}");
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

    private static string? FindPwsh()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "pwsh.exe" } : new[] { "pwsh" };
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Analyse le script avec l'AST et signale les jetons PS7 (??, ??=, ?., ?[, &amp;&amp;, ||, opérateur ternaire)
    /// et les paramètres -Parallel. Sortie : une ligne par problème ; code 1 s'il y en a.
    /// </summary>
    private const string CheckerScript = """
        param([string]$Path)
        $tokens = $null
        $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
        $problems = New-Object System.Collections.Generic.List[string]
        foreach ($e in $errors) { $problems.Add("Ligne $($e.Extent.StartLineNumber): $($e.Message)") }
        $forbidden = @('QuestionQuestion', 'QuestionQuestionEquals', 'QuestionDot', 'QuestionLBracket', 'AndAnd', 'OrOr', 'QuestionMark')
        foreach ($t in $tokens) {
            if ($forbidden -contains $t.Kind.ToString()) {
                $problems.Add("Ligne $($t.Extent.StartLineNumber): syntaxe PowerShell 7 interdite '$($t.Text)' ($($t.Kind))")
            }
        }
        $parallel = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandParameterAst] -and $n.ParameterName -eq 'Parallel' }, $true)
        foreach ($p in $parallel) { $problems.Add("Ligne $($p.Extent.StartLineNumber): -Parallel n'existe pas en PowerShell 5.1") }
        $problems | ForEach-Object { Write-Output $_ }
        if ($problems.Count -gt 0) { exit 1 } else { exit 0 }
        """;
}
