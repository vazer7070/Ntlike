using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Exécute pour de vrai, avec bash, les étapes d'un preset Linux dont les chemins sont dans un dossier temporaire.</summary>
internal sealed partial class LinuxStepTrial : IDisposable
{
    /// <summary>Un essai ne touche jamais aux paquets de la machine : un vrai gestionnaire l'arrête.</summary>
    private static readonly string Guard = string.Concat(
        new[] { "apt", "apt-get", "dnf", "dnf5", "yum", "zypper", "pacman", "snap", "flatpak" }.Select(m => $"{m}() {{ echo 'gestionnaire réel : {m}' >&2; kill $$; }}\n"));

    private readonly string _session = Directory.CreateTempSubdirectory("ntlike-etape-").FullName;

    /// <summary>Dossier qui tient lieu d'image.</summary>
    public string Root { get; } = Directory.CreateTempSubdirectory("ntlike-racine-").FullName;

    /// <summary>bash est là : ces essais ne font rien sous Windows.</summary>
    public static bool IsAvailable => !OperatingSystem.IsWindows() && File.Exists("/bin/bash");

    /// <summary>Compte qui exécute les tests : le seul propriétaire qu'il peut donner sans être administrateur.</summary>
    public static string Owner { get; } = IsAvailable ? Bash("printf '%s:%s' \"$(id -u)\" \"$(id -g)\"").Text : "root:root";

    public static readonly LinuxImageInfo Image = new() { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("minimal", 2048, 4096)] };

    public static BuildPlan Plan(Action<LinuxOptions> change, LinuxImageInfo? image = null, string source = "/images/x.iso")
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux, Build = { ImageIdentity = false } };
        change(preset.Linux);
        return new PlanBuilder().Build(preset, new BuildRequest { SourcePath = source, WorkspaceRoot = "/travail", LinuxImage = image ?? Image });
    }

    /// <summary>Scripts des modules, sans l'ouverture ni la fermeture de l'image.</summary>
    public static IReadOnlyList<LinuxScript> Scripts(BuildPlan plan) =>
        plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script).Where(s => s.Place == LinuxPlace.Root).ToList();

    /// <summary>Exécute les scripts du plan dans l'ordre.</summary>
    /// <returns>Sortie des étapes, avertissements compris.</returns>
    public string Run(BuildPlan plan)
    {
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        return string.Concat(Scripts(plan).Select(s =>
        {
            var (code, text) = Run(s);
            Assert.True(code == 0, $"{s.Name} : code {code}\n{text}");
            return text;
        }));
    }

    public (int Code, string Text) Run(LinuxScript script)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_session, script.Name)).FullName;
        Directory.CreateDirectory(Path.Combine(directory, "inputs"));
        foreach (var input in script.Inputs)
        {
            File.CreateSymbolicLink(Path.Combine(directory, "inputs", input.Name), input.HostPath);
        }

        File.WriteAllText(Path.Combine(directory, "common.sh"), LinuxShell.Common() + "\n" + Guard);
        File.WriteAllText(Path.Combine(directory, "step.sh"), script.Text());
        var secrets = string.Concat(script.Secrets.Select(s => $"{s.Key}={Convert.ToBase64String(Encoding.UTF8.GetBytes(s.Value))}\n"));
        return Bash($"NTL_DIR='{directory}' NTL_MOMENT=install bash '{directory}/step.sh'", secrets);
    }

    public string In(string path) => Root + path;

    public LinuxStepTrial WithFile(string path, string content = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(path))!);
        File.WriteAllText(In(path), content);
        return this;
    }

    public string Read(string path) => File.ReadAllText(In(path));

    /// <summary>Droits en octal.</summary>
    public string Mode(string path) => Bash($"stat -c %a '{In(path)}'").Text.Trim();

    /// <summary>Tout ce que contient l'image, chemins depuis sa racine.</summary>
    public IEnumerable<string> All() =>
        Directory.EnumerateFileSystemEntries(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Select(p => p[Root.Length..]).Order(StringComparer.Ordinal);

    public static (int Code, string Text) Bash(string command, string input = "")
    {
        using var process = Process.Start(new ProcessStartInfo("bash", ["-c", command + " 2>&1"]) { RedirectStandardOutput = true, RedirectStandardInput = true })!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, text);
    }

    /// <summary>Exécute des fonctions des étapes avec de faux outils, donnés avant elles.</summary>
    public static string Functions(string tools, string commands) => Functions(LinuxShell.Common(), tools, commands);

    /// <summary>
    /// Mêmes fonctions dans <see cref="Root"/>. Celles qui n'ont pas de <c>NTL_TARGET</c> y sont menées en changeant leurs chemins.
    /// </summary>
    public string InRoot(string tools, string commands, bool hasTarget = false) => hasTarget
        ? Functions(LinuxShell.Common(), $"NTL_TARGET='{Root}'\n" + tools, commands)
        : Functions(Paths().Replace(LinuxShell.Common().Replace("$NTL_TARGET/", "/", StringComparison.Ordinal), Root + "$0"), tools, Paths().Replace(commands, Root + "$0")).Replace(Root, string.Empty, StringComparison.Ordinal);

    [GeneratedRegex(@"(?<![\w$}.*])/(etc|usr/lib/systemd|usr/share/[a-z-]*sessions)/")]
    private static partial Regex Paths();

    private static string Functions(string common, string tools, string commands)
    {
        var file = Path.GetTempFileName();
        File.WriteAllText(file, common + "\nNTL_FAMILY=debian NTL_MOMENT=image\n" + Guard + tools + "\n" + commands);
        var (code, text) = Bash($"bash -eu '{file}'");
        File.Delete(file);
        Assert.True(code == 0, text);
        return text;
    }

    public void Dispose()
    {
        Directory.Delete(_session, recursive: true);
        Directory.Delete(Root, recursive: true);
    }
}
