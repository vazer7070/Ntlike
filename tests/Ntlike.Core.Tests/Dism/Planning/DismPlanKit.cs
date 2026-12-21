using System.Text;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Dism.Planning;

/// <summary>
/// Reproduit l'ordre de <see cref="PlanBuilder"/> pour les seules étapes du module DISM (préparation, montages,
/// paramètres, démontages, finalisation, boot.wim), sans les autres planificateurs.
/// </summary>
internal static class DismPlanKit
{
    public const string DismExe = "dism.exe";

    public const string Log = @"/English /LogPath:""C:\NTLike\Logs\dism.log""";

    public const string Scratch = @"/ScratchDir:""C:\NTLike\Scratch""";

    public static (List<PlanStep> Steps, PlanContext Context) Build(Preset preset, BuildRequest request, IPlanInputs? inputs = null, IToolLocator? tools = null)
    {
        var layout = new WorkspaceLayout(request.WorkspaceRoot);
        var context = new PlanContext(preset, request, layout, SecretResolver.Basic, tools ?? DefaultToolLocator.Instance, inputs);
        var steps = new List<PlanStep>();
        steps.AddRange(ImagePlanner.PrepareInstallImage(context));

        foreach (var (index, info) in PlanBuilder.ResolveEditions(request))
        {
            var target = new ImageTarget
            {
                Kind = ImageTargetKind.Install,
                ImageFile = context.InstallImagePath,
                Index = index,
                Name = info?.Name,
                Info = info,
                Build = info?.Build,
                MountDirectory = request.ExistingMountDirectory ?? layout.MountDirectoryFor(ImageTargetKind.Install),
                AlreadyMounted = request.ExistingMountDirectory is not null,
            };
            context.BeginEdition(target);
            steps.AddRange(ImagePlanner.Mount(context));
            if (preset.BootImage.ServiceWinRE)
            {
                context.Target = new ImageTarget
                {
                    Kind = ImageTargetKind.WinRE,
                    ImageFile = WinPath.InImage(target.MountDirectory, ImagePaths.WinRE),
                    Index = 1,
                    Name = "Windows RE",
                    MountDirectory = layout.MountDirectoryFor(ImageTargetKind.WinRE),
                };
                steps.AddRange(ImagePlanner.Mount(context));
                steps.AddRange(ImagePlanner.Unmount(context));
                context.Target = target;
            }

            steps.AddRange(ImagePlanner.ApplySettings(context));
            steps.AddRange(ImagePlanner.Unmount(context));
            context.EndEdition();
        }

        steps.AddRange(ImagePlanner.FinalizeInstallImage(context));

        if (preset.BootImage.Enabled && context.MediaRoot is not null)
        {
            var bootWim = WinPath.Combine(context.MediaRoot, "sources", "boot.wim");
            foreach (var (kind, index, enabled) in new[]
            {
                (ImageTargetKind.BootWinPE, 1, preset.BootImage.ProcessWinPE),
                (ImageTargetKind.BootSetup, 2, preset.BootImage.ProcessSetup),
            })
            {
                if (!enabled)
                {
                    continue;
                }

                context.BeginEdition(new ImageTarget
                {
                    Kind = kind,
                    ImageFile = bootWim,
                    Index = index,
                    Name = kind == ImageTargetKind.BootWinPE ? "Windows PE" : "Programme d'installation",
                    MountDirectory = layout.MountDirectoryFor(kind),
                });
                steps.AddRange(ImagePlanner.Mount(context));
                steps.AddRange(ImagePlanner.Unmount(context));
                context.EndEdition();
            }

            steps.AddRange(ImagePlanner.FinalizeBootImage(context));
        }

        return (steps, context);
    }

    private static readonly string[] EditionNames =
    [
        "Windows 11 Famille", "Windows 11 Famille N", "Windows 11 Famille Unilingue", "Windows 11 Éducation",
        "Windows 11 Éducation N", "Windows 11 Professionnel", "Windows 11 Professionnel N",
    ];

    /// <summary>Éditions plausibles d'un ISO Windows 11 français (index 1 à <paramref name="count"/>, 6 = Professionnel).</summary>
    public static List<WimImageInfo> Editions(int count = 7) => Enumerable.Range(1, count)
        .Select(i => new WimImageInfo
        {
            Index = i,
            Name = EditionNames[(i - 1) % EditionNames.Length],
            Architecture = ImageArchitecture.Amd64,
            Build = 26200,
            Languages = ["fr-FR"],
            DefaultLanguage = "fr-FR",
        })
        .ToList();

    public static BuildRequest Request(SourceKind kind, string source, params int[] indexes) => new()
    {
        SourcePath = source,
        SourceKind = kind,
        WorkspaceRoot = TestSupport.TestContexts.Workspace,
        Indexes = indexes.ToList(),
        Timestamp = TestSupport.TestContexts.FixedTime,
    };

    /// <summary>Arguments DISM des actions (sans le programme), dans l'ordre.</summary>
    public static List<string> DismArguments(this IEnumerable<PlanStep> steps) =>
        steps.SelectMany(s => s.Actions).OfType<RunProcessAction>().Select(a => a.Arguments).ToList();

    public static IEnumerable<PowerShellAction> Scripts(this IEnumerable<PlanStep> steps) =>
        steps.SelectMany(s => s.Actions.Concat(s.Finally).Concat(s.OpensScope?.Rollback ?? [])).OfType<PowerShellAction>();

    public static PlanStep Step(this IEnumerable<PlanStep> steps, string name) =>
        steps.Single(s => s.Id.Contains(":" + name + ":", StringComparison.Ordinal));

    public static IEnumerable<PlanStep> StepsNamed(this IEnumerable<PlanStep> steps, string name) =>
        steps.Where(s => s.Id.Contains(":" + name + ":", StringComparison.Ordinal));

    /// <summary>Partie spécifique d'un script (après les fonctions communes).</summary>
    public static string Body(this PowerShellAction action)
    {
        const string marker = "function Convert-NtlikeInstallImage";
        var start = action.Script.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "Fonctions communes absentes du script.");
        var end = action.Script.IndexOf("\r\n}\r\n", start, StringComparison.Ordinal);
        return action.Script[(end + 5)..];
    }

    /// <summary>Variable injectée dans un script (<c>$Nom = valeur</c>).</summary>
    public static string Variable(this PowerShellAction action, string name)
    {
        var prefix = "$" + name + " = ";
        var line = action.Script.Split("\r\n").FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        Assert.True(line is not null, $"Variable {name} absente du script.");
        return line![prefix.Length..];
    }

    public static string Describe(IEnumerable<PlanStep> steps)
    {
        var builder = new StringBuilder();
        foreach (var step in steps)
        {
            builder.Append(step.Id).Append(" | ").Append(step.Title).Append(" | ").Append(step.Phase).AppendLine();
            foreach (var action in step.Actions)
            {
                builder.Append("    ").AppendLine(Format(action));
            }

            foreach (var action in step.Finally)
            {
                builder.Append("    finally ").AppendLine(Format(action));
            }

            if (step.OpensScope is { } scope)
            {
                builder.Append("    opens ").AppendLine(scope.ScopeId);
                foreach (var action in scope.Rollback)
                {
                    builder.Append("      rollback ").AppendLine(Format(action));
                }
            }

            if (step.ClosesScope is { } closes)
            {
                builder.Append("    closes ").AppendLine(closes.ScopeId);
            }
        }

        return builder.ToString();
    }

    /// <summary>Problèmes d'un code donné.</summary>
    public static List<Validation.ValidationIssue> IssuesOf(this PlanContext context, string code) =>
        context.Issues.Where(i => i.Code == code).ToList();

    private static string Format(PlanAction action) => action switch
    {
        RunProcessAction run => $"run {run.FileName} {run.Arguments}" + (run.AllowFailure ? " [allow]" : string.Empty) + (run.Retries > 0 ? $" [retries {run.Retries}]" : string.Empty),
        PowerShellAction ps => $"ps {ps.Description}",
        CreateDirectoryAction dir => $"mkdir {dir.Path}",
        DeletePathAction del => $"delete {del.Path}",
        _ => action.GetType().Name,
    };
}

/// <summary>Outils fictifs (dism.exe de l'ADK).</summary>
internal sealed class AdkTools : IToolLocator
{
    public const string AdkDism = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe";

    public string DismPath => AdkDism;

    public string RegPath => "reg.exe";

    public string PowerShellPath => "powershell.exe";

    public string? OscdimgPath => null;

    public string? WinPEAddonPath => null;
}
