using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>
/// Les scripts de NTLike tournent sous Windows PowerShell 5.1 et les essais, hors de Windows, sous PowerShell 7, qui n'écrit ni ne lit le JSON de la même façon.
/// Le module <c>Microsoft.PowerShell.Utility</c> y est donc remplacé par le même, où <c>ConvertTo-Json</c> et <c>ConvertFrom-Json</c> sont ceux de 5.1
/// (<c>TestData/WindowsPowerShellJson/JsonCommands.cs</c>).
/// </summary>
internal static class WindowsPowerShellJson
{
    private const string ModuleName = "Microsoft.PowerShell.Utility";
    private const string LibraryName = "Ntlike.WindowsPowerShellJson.dll";

    /// <summary>Pourquoi les essais n'ont pas ce module ; null quand ils l'ont.</summary>
    public static string? Problem { get; private set; }

#pragma warning disable CA2255 // Réservé aux applications : l'assembly de tests en tient lieu.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Install()
    {
        if (OperatingSystem.IsWindows() || PowerShellEngine.Seven is null)
        {
            return;
        }

        try
        {
            Environment.SetEnvironmentVariable("PSModulePath", ModulePath());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem = ex.Message;
        }
    }

    /// <summary>Valeur de <c>PSModulePath</c> qui place ce module avant celui de PowerShell 7 ; il est compilé au premier appel.</summary>
    public static string ModulePath()
    {
        var pwsh = PowerShellEngine.Seven ?? throw new InvalidOperationException("pwsh est introuvable.");
        var home = Path.GetDirectoryName(File.ResolveLinkTarget(pwsh, returnFinalTarget: true)?.FullName ?? pwsh)!;
        var modules = Path.Combine(home, "Modules");
        var manifest = File.ReadAllText(Path.Combine(modules, ModuleName, ModuleName + ".psd1"));
        var source = Path.Combine(AppContext.BaseDirectory, "TestData", "WindowsPowerShellJson", "JsonCommands.cs");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(home + manifest + File.ReadAllText(source))))[..16];
        var folder = Path.Combine(Path.GetTempPath(), $"ntlike-json-{Environment.UserName}-{hash}");
        var module = Path.Combine(folder, ModuleName);
        if (!File.Exists(Path.Combine(module, ModuleName + ".psd1")))
        {
            // Préparé à part puis renommé : plusieurs séries d'essais peuvent commencer ensemble.
            var draft = Directory.CreateDirectory($"{folder}-{Guid.NewGuid():N}").FullName;
            Compile(pwsh, source, Path.Combine(Directory.CreateDirectory(Path.Combine(draft, ModuleName)).FullName, LibraryName));
            File.WriteAllText(Path.Combine(draft, ModuleName, ModuleName + ".psd1"), Manifest(manifest, home));
            try
            {
                Directory.Move(draft, folder);
            }
            catch (IOException) when (File.Exists(Path.Combine(module, ModuleName + ".psd1")))
            {
                Directory.Delete(draft, recursive: true);
            }
        }

        return folder + Path.PathSeparator + modules;
    }

    private static string Manifest(string manifest, string home)
    {
        const string Library = "Microsoft.PowerShell.Commands.Utility.dll";
        var end = manifest.IndexOf("# SIG #", StringComparison.Ordinal);
        var text = (end < 0 ? manifest : manifest[..end]).Replace($"\"{Library}\"", $"'{Path.Combine(home, Library)}', '{LibraryName}'", StringComparison.Ordinal);
        return text.Contains(LibraryName, StringComparison.Ordinal) ? text : throw new InvalidOperationException("Manifeste inattendu : " + ModuleName);
    }

    private static void Compile(string pwsh, string source, string library)
    {
        var start = new ProcessStartInfo(pwsh, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", $"Add-Type -Path '{source}' -OutputAssembly '{library}' -OutputType Library -ErrorAction Stop"])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        start.Environment["POWERSHELL_TELEMETRY_OPTOUT"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer pwsh.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        TestProgram.End(process, 120, output, error);
        if (process.ExitCode != 0 || !File.Exists(library))
        {
            throw new InvalidOperationException("JsonCommands.cs : " + output.Result + error.Result);
        }
    }
}
