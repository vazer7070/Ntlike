using System.Text.RegularExpressions;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Unattend;

namespace Ntlike.App.Services.Registry;

/// <summary>Éditions et clés de produit proposées par la page « Paramètres système ». Toute autre valeur reste acceptée.</summary>
public sealed partial class EditionChoices
{
    private readonly ProjectSession _session;
    private readonly IDismService _dism;
    private (string Mount, IReadOnlyList<string> Targets)? _known;
    private int _generation;

    public EditionChoices(ProjectSession session, IDismService dism)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _dism = dism ?? throw new ArgumentNullException(nameof(dism));
        session.Contents.Invalidated += (_, _) =>
        {
            _known = null;
            _generation++;
        };
    }

    /// <summary>Éditions du catalogue pour un poste, un serveur, ou les deux si l'édition visée est inconnue.</summary>
    public static IReadOnlyList<InternationalChoice> Editions(bool? isServer) => [.. WindowsEditions.All(isServer).Select(e => new InternationalChoice(e.Id, e.Name))];

    /// <summary>Clés génériques du catalogue, d'abord celles de l'édition demandée et de sa build.</summary>
    public static IReadOnlyList<InternationalChoice> Keys(bool? isServer, string? edition, int? build) =>
    [
        .. ProductKeyCatalog.All
            .Where(e => isServer is null || e.IsServer == isServer)
            .OrderByDescending(e => edition is not null && e.EditionIds.Contains(edition, StringComparer.OrdinalIgnoreCase) && e.AppliesToBuild(build))
            .Select(e => new InternationalChoice(e.Key, e.Name)),
    ];

    /// <summary>Nom français d'une édition, ou null si elle est inconnue.</summary>
    public static string? DescribeEdition(string edition) => WindowsEditions.Describe(edition);

    /// <inheritdoc cref="WindowsEditions.ProductName"/>
    public static string ProductName(string edition, int build) => WindowsEditions.ProductName(edition, build);

    /// <summary>Nom du produit d'une clé générique, ou null.</summary>
    public static string? DescribeKey(string key) => ProductKeyCatalog.FindByKey(key)?.Name;

    /// <summary>Éditions que DISM accepte pour l'image montée, ou null si elles ne sont pas connues.</summary>
    public async Task<IReadOnlyList<string>?> ReadTargetsAsync(CancellationToken cancellationToken = default)
    {
        if (_session.Mounted is not { } image)
        {
            return null;
        }

        if (_known is { } known && known.Mount == image.MountDirectory)
        {
            return known.Targets;
        }

        var generation = _generation;
        var result = await _dism.RunAsync(DismArgs.GetTargetEditions(image.ImageRef), cancellationToken: cancellationToken);
        var targets = TargetEditionRegex().Matches(result.Output).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (result.ExitCode != 0 || targets.Count == 0)
        {
            return null;
        }

        if (generation == _generation)
        {
            _known = (image.MountDirectory, targets);
        }

        return targets;
    }

    [GeneratedRegex(@"^\s*Target Edition\s*:\s*(\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex TargetEditionRegex();
}
