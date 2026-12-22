using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Integrate;

/// <summary>Mises en forme communes aux pages « Intégrer ».</summary>
internal static partial class IntegrationText
{
    /// <summary>Longueur au-delà de laquelle un message est coupé à l'écran.</summary>
    private const int MaxMessageLength = 120;

    /// <summary>Noms de propriétés du fichier preset cités par les messages du moteur, et leur équivalent à l'écran.</summary>
    private static readonly (string PropertyName, string Label)[] InterfaceTerms =
    [
        ("« kind » (ServicingStack, SafeOS, SetupDynamicUpdate, LanguagePack…)", "son type"),
        ("Indiquez « kind » = Checkpoint pour les points de contrôle", "Choisissez le type « Point de contrôle » pour les autres"),
        ("« recurse » est désactivé", "« Sous-dossiers » est décoché"),
        ("« recurse »", "« Sous-dossiers »"),
        ("activez « bootImage.serviceWinRE »", "activez le traitement de WinRE dans la page « Images de démarrage »"),
        ("(« features.addCapabilities »)", "de la page « Ajouts »"),
        ("« resetBase » n'a d'effet qu'avec « startComponentCleanup » (dism /StartComponentCleanup /ResetBase)", "/ResetBase n'a d'effet qu'avec le nettoyage du magasin"),
        (" (« capabilitySource »)", string.Empty),
        ("« capabilitySource »", "« Dossier source »"),
        ("« featureSource »", "« Dossier source »"),
        (" (« packagePath »)", string.Empty),
        (" (« path »)", string.Empty),
        (" (install, winRE, bootWinPE, bootSetup)", string.Empty),
    ];

    /// <summary>Remplace les noms de propriétés JSON d'un message par les libellés de l'interface.</summary>
    public static string ForInterface(string message)
    {
        foreach (var (name, label) in InterfaceTerms)
        {
            message = message.Replace(name, label, StringComparison.Ordinal);
        }

        return message;
    }

    /// <summary>Coupe un long message du moteur après sa première phrase ; la suite est montrée à la demande.</summary>
    public static (string Message, string? Detail) Shorten(string message)
    {
        if (message.Length <= MaxMessageLength)
        {
            return (message, null);
        }

        foreach (var separator in new[] { ". ", " ; ", " : " })
        {
            if (message.LastIndexOf(separator, MaxMessageLength - 1, StringComparison.Ordinal) is > 20 and var index)
            {
                return (message[..index] + ".", Capitalize(message[(index + separator.Length)..]));
            }
        }

        // La précision finale entre parenthèses est la moins utile.
        if (message.TrimEnd('.').EndsWith(')') && message.LastIndexOf(" (", StringComparison.Ordinal) is > 20 and < MaxMessageLength and var parenthesis)
        {
            return (message[..parenthesis] + ".", message);
        }

        // Phrase unique trop longue : coupée à une virgule ou entre deux mots, et montrée entière à la demande.
        var cut = message.LastIndexOf(", ", MaxMessageLength - 1, StringComparison.Ordinal) is > 40 and var comma ? comma : message.LastIndexOf(' ', MaxMessageLength - 1);
        return cut > 0 ? (message[..cut] + "…", message) : (message, null);
    }

    /// <summary>« 1 paquet », « 3 paquets ».</summary>
    public static string Count(int count, string singular, string? plural = null) =>
        $"{count} {(count > 1 ? plural ?? singular + "s" : singular)}";

    /// <summary>Taille lisible : « 45 Mo ».</summary>
    public static string Size(long bytes)
    {
        string[] units = ["o", "Ko", "Mo", "Go", "To"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString(value < 10 && unit > 0 ? "0.#" : "0", CultureInfo.GetCultureInfo("fr-FR"))} {units[unit]}";
    }

    public static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>Libellé d'architecture (x64, ARM64…), ou null si elle est inconnue.</summary>
    public static string? Architecture(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Amd64 => "x64",
        ImageArchitecture.Arm64 => "ARM64",
        _ => null,
    };

    /// <summary>
    /// Avertissement si des images ciblées ne sont pas traitées par le preset (réglages de la page « Images de démarrage »),
    /// ou null.
    /// </summary>
    public static string? UnprocessedTargets(ImageTargets targets, BootImageOptions? boot)
    {
        var ignored = new List<string>();
        if (targets.HasFlag(ImageTargets.WinRE) && boot is not { ServiceWinRE: true })
        {
            ignored.Add("WinRE");
        }

        if (targets.HasFlag(ImageTargets.BootWinPE) && boot is not { Enabled: true, ProcessWinPE: true })
        {
            ignored.Add("WinPE");
        }

        if (targets.HasFlag(ImageTargets.BootSetup) && boot is not { Enabled: true, ProcessSetup: true })
        {
            ignored.Add("Programme d'installation");
        }

        return ignored.Count == 0 ? null : $"Non traité : {string.Join(", ", ignored)} (page « Images de démarrage »).";
    }

    /// <summary>Remarque d'un catalogue sans ses renvois à la documentation interne (« Réf. F07. »), ou null si elle est vide.</summary>
    public static string? CatalogNote(string? notes) =>
        CatalogReference().Replace(notes ?? string.Empty, string.Empty).Trim() is { Length: > 0 } text ? text : null;

    /// <summary>
    /// Retire l'empreinte ajoutée par le catalogue Microsoft Update aux noms de fichiers
    /// (<c>windows11.0-kb5043080-x64_9534…83e8.msu</c>), illisible et sans intérêt à l'écran.
    /// </summary>
    public static string WithoutHash(string text) => CatalogHash().Replace(text, string.Empty);

    /// <summary>Liste tronquée : « a, b … et 3 autres ».</summary>
    public static string Join(IReadOnlyList<string> items, int max = 5)
    {
        if (items.Count <= max)
        {
            return string.Join(", ", items);
        }

        var rest = items.Count - max;
        return string.Join(", ", items.Take(max)) + $" … et {rest} autre{(rest > 1 ? "s" : string.Empty)}";
    }

    [GeneratedRegex(@"_[0-9a-f]{40}(?=\.(?:msu|cab)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CatalogHash();

    [GeneratedRegex(@"\s*Réf\. [A-Z]\d+\.", RegexOptions.CultureInvariant)]
    private static partial Regex CatalogReference();
}
