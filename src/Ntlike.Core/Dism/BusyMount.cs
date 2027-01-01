using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Dism;

/// <summary>Programme, ou ruche chargée, qui empêche le démontage d'une image.</summary>
/// <param name="Name">Nom du programme (<c>notepad.exe</c>) ou racine de la ruche (<c>HKLM\…</c>).</param>
/// <param name="ProcessId">Identifiant du processus ; null pour une ruche chargée.</param>
public sealed record MountHolder(string Name, int? ProcessId = null);

/// <summary>Cherche ce qui tient un dossier de montage. Rien n'est arrêté ni déchargé.</summary>
public interface IMountHolders
{
    /// <summary>Ce qui a été trouvé dans ce délai ; vide hors de Windows.</summary>
    /// <param name="mountDirectory">Dossier de montage.</param>
    /// <param name="limit">Durée au plus : une image montée compte plus de cent mille fichiers.</param>
    /// <param name="cancellationToken">Arrête la recherche ; ce qui est déjà trouvé est rendu.</param>
    Task<IReadOnlyList<MountHolder>> FindAsync(string mountDirectory, TimeSpan limit, CancellationToken cancellationToken = default);
}

/// <summary>Échec d'un enregistrement ou d'un démontage parce qu'un fichier de l'image est encore ouvert.</summary>
public static class BusyMount
{
    /// <summary>Durée de la recherche, au plus.</summary>
    public static readonly TimeSpan SearchLimit = TimeSpan.FromSeconds(5);

    private const int Shown = 8;

    private static readonly HashSet<uint> Codes = [32, 0xC0040007, 0xC004000A, 0xC1420116, 0xC1420117];

    private static readonly HashSet<string> Operations = new(StringComparer.OrdinalIgnoreCase) { "/Unmount-Image", "/Unmount-Wim", "/Commit-Image", "/Commit-Wim" };

    /// <summary>Vrai si DISM dit, par ce code, que le dossier de montage est utilisé.</summary>
    public static bool IsBusy(uint code) => Codes.Contains(DismErrors.Normalize(code));

    /// <summary>Dossier d'une commande d'enregistrement ou de démontage ; null pour toute autre commande.</summary>
    public static string? DirectoryOf(string? arguments)
    {
        const string Option = "/MountDir:";
        return DismErrors.OperationName(arguments) is { } operation && Operations.Contains(operation)
            ? CommandLine.Split(arguments!).FirstOrDefault(t => t.StartsWith(Option, StringComparison.OrdinalIgnoreCase))?[Option.Length..]
            : null;
    }

    /// <summary>Ce qui tient le dossier, en une phrase ; null si la commande ou le code n'est pas concerné.</summary>
    public static async Task<string?> ExplainAsync(IMountHolders? holders, string? arguments, uint code, TimeSpan? limit = null, CancellationToken cancellationToken = default)
    {
        if (holders is null || !IsBusy(code) || DirectoryOf(arguments) is not { Length: > 0 } directory)
        {
            return null;
        }

        try
        {
            return Describe(await holders.FindAsync(directory, limit is { } shorter && shorter < SearchLimit ? shorter : SearchLimit, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Phrase de l'erreur : les programmes à fermer, puis les ruches à décharger.</summary>
    public static string Describe(IReadOnlyList<MountHolder> holders)
    {
        ArgumentNullException.ThrowIfNull(holders);
        var programs = holders.Where(h => h.ProcessId is not null).Select(h => $"{h.Name} (PID {h.ProcessId})").ToList();
        var hives = holders.Where(h => h.ProcessId is null).Select(h => h.Name).ToList();
        if (programs.Count + hives.Count == 0)
        {
            return "Aucun programme trouvé : fermez l'Explorateur et les consoles ouverts dans ce dossier, puis réessayez.";
        }

        List<string> sentences = [];
        if (programs.Count > 0)
        {
            sentences.Add($"Dossier utilisé par {List(programs)} : fermez, puis réessayez.");
        }

        if (hives.Count > 0)
        {
            sentences.Add($"Registre de l'image encore chargé : {List(hives)}.");
        }

        return string.Join(' ', sentences);
    }

    private static string List(List<string> names) =>
        string.Join(", ", names.Take(Shown)) + (names.Count > Shown ? $" et {ActionText.Count(names.Count - Shown, "autre", "autres")}" : string.Empty);
}
