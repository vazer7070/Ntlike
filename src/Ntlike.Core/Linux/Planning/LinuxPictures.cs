using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Images de l'ordinateur qu'un plan rend lisibles au démarrage avant d'ouvrir l'image Linux ; une même image ne l'est qu'une fois.</summary>
public sealed class LinuxPictures(PlanContext context)
{
    private readonly List<LinuxPictureAction> _items = [];

    /// <summary>Demande une image et rend le chemin de l'ordinateur où elle sera, à donner à une <see cref="LinuxInput"/>.</summary>
    /// <param name="name">Nom stable du fichier obtenu, en minuscules.</param>
    /// <param name="source">Image de l'ordinateur.</param>
    /// <param name="maxWidth">Largeur maximale, en pixels.</param>
    /// <param name="maxHeight">Hauteur maximale, en pixels.</param>
    /// <param name="onlyPng">Seul le PNG convient.</param>
    public string Add(string name, string source, int maxWidth, int maxHeight, bool onlyPng = false)
    {
        var action = new LinuxPictureAction(source, WinPath.Combine(context.Layout.TempDirectory, "Images", name), maxWidth, maxHeight, onlyPng);
        if (!_items.Contains(action))
        {
            _items.Add(action);
        }

        return action.Target;
    }

    internal IEnumerable<PlanStep> Steps() => _items.Select(a => new PlanStep
    {
        Id = context.StepId("linux-picture"),
        Title = $"Image de démarrage {WinPath.GetFileName(a.Source)}",
        Phase = PlanPhase.Prepare,
        Actions = [a],
    });
}

/// <summary>Copie une image dans l'espace de travail, convertie si GRUB ou Plymouth ne la lisent pas.</summary>
public sealed record LinuxPictureAction(string Source, string Target, int MaxWidth, int MaxHeight, bool OnlyPng) : HostedAction
{
    public override string Summary => $"Préparer « {WinPath.GetFileName(Source)} »";

    public override IReadOnlyList<string> Details => ["Source : " + Source, "Résultat : " + Target];

    public override string? Command => null;

    public override bool HasChecks => false;

    public override IEnumerable<string?> Definition => [.. base.Definition, $"{MaxWidth}x{MaxHeight} {OnlyPng}"];

    public override IEnumerable<string> Reads => [Source];

    /// <summary>Copie simple : l'étape de l'image convertit alors elle-même ce qu'il faut, avec un programme du système.</summary>
    internal string Bash => $"mkdir -p -- \"$(dirname -- {LinuxShell.HostPath(Target)})\"; cp -- {LinuxShell.HostPath(Source)} {LinuxShell.HostPath(Target)}";

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var content = await File.ReadAllBytesAsync(LocalPathFileSystem.PathForThisComputer(Source), cancellationToken).ConfigureAwait(false);
        byte[] result;
        try
        {
            result = LinuxPicture.Convert(content, MaxWidth, MaxHeight, OnlyPng);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"{Source} : {ex.Message}", ex);
        }

        context.Files.CreateDirectory(WinPath.GetDirectoryName(Target)!);
        await File.WriteAllBytesAsync(LocalPathFileSystem.PathForThisComputer(Target), result, cancellationToken).ConfigureAwait(false);
        if (!ReferenceEquals(result, content))
        {
            context.Report("Image convertie en PNG.");
        }
    }
}
