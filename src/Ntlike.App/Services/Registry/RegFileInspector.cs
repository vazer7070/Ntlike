using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Registry;

/// <summary>Remarque sur un fichier .reg (erreur de syntaxe, avertissement, information).</summary>
/// <param name="Severity">Gravité.</param>
/// <param name="Text">Message français, avec le numéro de ligne s'il est connu.</param>
public sealed record RegFileMessage(IssueSeverity Severity, string Text);

/// <summary>Résultat de l'examen d'un fichier .reg : lecture, analyse et traduction de chaque clé vers l'image.</summary>
public sealed class RegFileInspection
{
    /// <summary>Chemin tel qu'écrit dans le preset.</summary>
    public required string Path { get; init; }

    /// <summary>Chemin réel du fichier lu, ou null s'il n'a pas pu être déterminé.</summary>
    public string? ResolvedPath { get; init; }

    /// <summary>Faux si le fichier n'a pas pu être lu (absent, illisible ou connu seulement à l'exécution).</summary>
    public bool WasRead { get; init; }

    /// <summary>Opérations lues, avec leur destination dans l'image.</summary>
    public IReadOnlyList<RegistryOperationPreview> Operations { get; init; } = [];

    /// <summary>Remarques, de la plus grave à la moins grave.</summary>
    public IReadOnlyList<RegFileMessage> Messages { get; init; } = [];

    /// <summary>Le fichier contient des erreurs de syntaxe : la planification l'ignore entièrement.</summary>
    public bool HasSyntaxErrors { get; init; }

    /// <summary>Gravité la plus élevée (<see cref="IssueSeverity.Info"/> si tout va bien).</summary>
    public IssueSeverity Severity => Messages.Count == 0 ? IssueSeverity.Info : Messages.Max(m => m.Severity);

    /// <summary>Nombre d'opérations écrites dans les ruches de l'image.</summary>
    public int OfflineCount => Operations.Count(o => !o.IsRefused && !o.IsDeferred);

    /// <summary>Nombre d'opérations reportées à la première ouverture de session.</summary>
    public int DeferredCount => Operations.Count(o => !o.IsRefused && o.IsDeferred);

    /// <summary>Nombre d'opérations refusées.</summary>
    public int RefusedCount => Operations.Count(o => o.IsRefused);
}

/// <summary>
/// Lit et vérifie un fichier .reg comme le fera la planification (<see cref="RegistryPlanner"/>) : encodage, syntaxe,
/// puis traduction de chaque clé. Ne modifie rien.
/// </summary>
public sealed class RegFileInspector
{
    private readonly IPlanInputs _inputs;
    private readonly PresetPathResolver _paths;

    public RegFileInspector(IPlanInputs inputs, PresetPathResolver paths)
    {
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    /// <summary>Examine un fichier de la liste du preset (jetons et chemins relatifs acceptés). La lecture se fait en arrière-plan.</summary>
    public Task<RegFileInspection> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);

        // Le preset et ses dossiers ne sont consultés que sur le fil appelant.
        if (PresetPathResolver.IsKnownAtRunTimeOnly(path))
        {
            return Task.FromResult(Unread(path, null, IssueSeverity.Warning,
                "Emplacement créé pendant la construction : le fichier ne peut pas être vérifié maintenant, et il doit exister au moment de créer le plan."));
        }

        if (_paths.TryResolve(path) is not { } resolved)
        {
            return Task.FromResult(Unread(path, null, IssueSeverity.Error, "Chemin invalide."));
        }

        return Task.Run(() => Inspect(path, resolved), cancellationToken);
    }

    /// <summary>Lit un fichier choisi par l'utilisateur (chemin absolu), par exemple pour l'importer.</summary>
    public Task<RegFileInspection> InspectFileAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        return Task.Run(() => Inspect(fullPath, fullPath), cancellationToken);
    }

    private RegFileInspection Inspect(string path, string resolved)
    {
        string? text;
        var ansi = false;
        try
        {
            text = _inputs.TryReadText(resolved);
            if (text is not null && text.Contains('\uFFFD') && _inputs.TryReadBytes(resolved) is { } bytes && !HasByteOrderMark(bytes))
            {
                // Sans BOM, regedit lit les fichiers .reg dans la page de code ANSI : même repli que la planification.
                text = DecodeAnsi(bytes);
                ansi = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Unread(path, resolved, IssueSeverity.Error, $"Lecture impossible : {ex.Message}");
        }

        if (text is null)
        {
            return Unread(path, resolved, IssueSeverity.Error, $"Fichier introuvable : {resolved}");
        }

        var parsed = RegFileParser.Parse(text);
        var messages = parsed.Diagnostics
            .Select(d => new RegFileMessage(d.Severity, d.ToString()))
            .ToList();
        if (ansi)
        {
            messages.Add(new RegFileMessage(
                IssueSeverity.Info,
                "Texte non Unicode : lu en Windows-1252 (ANSI), comme le fait regedit. Un enregistrement en UTF-16 évite toute ambiguïté sur les accents."));
        }

        // Un fichier qui contient une erreur de syntaxe est ignoré en entier par la planification : ne rien laisser croire.
        List<RegistryOperationPreview> operations = [];
        if (parsed.HasErrors)
        {
            messages.Add(new RegFileMessage(
                IssueSeverity.Info,
                "Ces erreurs bloquent la construction : corrigez le fichier, puis relancez la vérification."));
        }
        else
        {
            operations.AddRange(parsed.Operations.Select(o => RegistryOperationPreview.Create(o, forwardSlashIsSeparator: false)));
            if (operations.Count == 0)
            {
                messages.Add(new RegFileMessage(IssueSeverity.Warning, "Aucune opération de registre dans ce fichier."));
            }

            messages.AddRange(operations
                .Where(o => o.Message is not null)
                .Select(o => new RegFileMessage(o.Severity, o.Message!))
                .Distinct());
            if (operations.Any(o => o.IsRefused))
            {
                messages.Add(new RegFileMessage(
                    IssueSeverity.Info,
                    "Une seule clé refusée suffit à bloquer la construction : corrigez le fichier, ou convertissez-le en opérations pour l'écarter."));
            }
        }

        return new RegFileInspection
        {
            Path = path,
            ResolvedPath = resolved,
            WasRead = true,
            Operations = operations,
            HasSyntaxErrors = parsed.HasErrors,
            Messages = messages.OrderByDescending(m => m.Severity).ToList(),
        };
    }

    private static RegFileInspection Unread(string path, string? resolved, IssueSeverity severity, string message) => new()
    {
        Path = path,
        ResolvedPath = resolved,
        Messages = [new RegFileMessage(severity, message)],
    };

    private static bool HasByteOrderMark(byte[] bytes) =>
        bytes is [0xEF, 0xBB, 0xBF, ..] or [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];

    private static string DecodeAnsi(byte[] bytes) =>
        (CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1).GetString(bytes);
}
