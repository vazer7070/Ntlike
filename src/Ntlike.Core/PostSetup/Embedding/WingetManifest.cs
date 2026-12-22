using System.Globalization;

namespace Ntlike.Core.PostSetup.Embedding;

/// <summary>Ce qu'un poste doit savoir pour lancer sans winget un installateur récupéré par <c>winget download</c>.</summary>
/// <param name="File">Installateur, relatif au dossier du logiciel.</param>
/// <param name="Kind"><c>Msi</c>, <c>Exe</c> ou <c>Msix</c>.</param>
/// <param name="Arguments">Arguments silencieux complets.</param>
/// <param name="SuccessExitCodes">Codes de succès propres au paquet, en plus de 0.</param>
/// <param name="RebootExitCodes">Codes de succès qui demandent un redémarrage.</param>
/// <param name="Sha256">Empreinte publiée par le manifeste.</param>
/// <param name="ProductCode">Code de produit MSI, s'il est connu.</param>
/// <param name="Main">Installateur demandé, et non une de ses dépendances.</param>
internal sealed record EmbeddedInstaller(
    string File,
    string Kind,
    string Arguments,
    IReadOnlyList<int> SuccessExitCodes,
    IReadOnlyList<int> RebootExitCodes,
    string? Sha256,
    string? ProductCode,
    bool Main);

/// <summary>Contenu de <see cref="PostSetupPaths.EmbeddedPackageFileName"/>.</summary>
internal sealed record EmbeddedPackage(string Id, string? Version, IReadOnlyList<EmbeddedInstaller> Installers);

/// <summary>Manifeste YAML que <c>winget download</c> écrit à côté de l'installateur (fusionné, avec le seul installateur retenu).</summary>
internal sealed record WingetManifest
{
    public string? PackageId { get; private init; }

    public string? Version { get; private init; }

    /// <summary>Type de l'installateur (<c>msi</c>, <c>wix</c>, <c>burn</c>, <c>inno</c>, <c>nullsoft</c>, <c>exe</c>, <c>msix</c>, <c>zip</c>…).</summary>
    public string InstallerType { get; private init; } = "exe";

    /// <summary>Type de l'installateur contenu dans une archive zip.</summary>
    public string? NestedInstallerType { get; private init; }

    /// <summary>Fichier à lancer dans une archive zip.</summary>
    public string? NestedInstallerFile { get; private init; }

    public string? Silent { get; private init; }

    public string? Custom { get; private init; }

    public string? Sha256 { get; private init; }

    public string? ProductCode { get; private init; }

    public IReadOnlyList<int> SuccessExitCodes { get; private init; } = [];

    public IReadOnlyList<int> RebootExitCodes { get; private init; } = [];

    public static WingetManifest Parse(string yaml)
    {
        var root = YamlNode.Parse(yaml);
        var installer = root["Installers"].Items.FirstOrDefault() ?? new YamlNode();
        YamlNode Get(string name) => installer.Map.TryGetValue(name, out var own) ? own : root[name];
        string? Text(string name) => string.IsNullOrWhiteSpace(Get(name).Text) ? null : Get(name).Text;
        var switches = Get("InstallerSwitches");
        var expected = Get("ExpectedReturnCodes").Items;
        List<int> Codes(params string[] responses) => expected
            .Where(e => responses.Contains(e["ReturnResponse"].Text, StringComparer.OrdinalIgnoreCase))
            .Select(e => Number(e["InstallerReturnCode"].Text)).OfType<int>().ToList();
        return new WingetManifest
        {
            PackageId = root["PackageIdentifier"].Text,
            Version = root["PackageVersion"].Text,
            InstallerType = (Text("InstallerType") ?? "exe").ToLowerInvariant(),
            NestedInstallerType = Text("NestedInstallerType")?.ToLowerInvariant(),
            NestedInstallerFile = Get("NestedInstallerFiles").Items.Select(i => i["RelativeFilePath"].Text).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)),
            Silent = string.IsNullOrWhiteSpace(switches["Silent"].Text) ? null : switches["Silent"].Text!.Trim(),
            Custom = string.IsNullOrWhiteSpace(switches["Custom"].Text) ? null : switches["Custom"].Text!.Trim(),
            Sha256 = Text("InstallerSha256"),
            ProductCode = Text("ProductCode"),
            SuccessExitCodes = [.. Get("InstallerSuccessCodes").Items.Select(i => Number(i.Text)).OfType<int>(), .. Codes("alreadyInstalled")],
            RebootExitCodes = Codes("rebootRequiredToFinish", "rebootInitiated"),
        };
    }

    /// <summary>Arguments silencieux : ceux du manifeste, sinon ceux de la famille d'installateurs.</summary>
    public string SilentArguments(string type)
    {
        var silent = Silent ?? type switch
        {
            "burn" => "/quiet /norestart",
            "inno" => "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            "nullsoft" => "/S",
            _ => null,
        };
        return string.Join(' ', new[] { silent, Custom }.Where(t => t is not null));
    }

    /// <summary>Codes de sortie écrits en décimal, en non signé (3221225477) ou en hexadécimal.</summary>
    private static int? Number(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? unchecked((int)hex) : null;
        }

        return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number is >= int.MinValue and <= uint.MaxValue
            ? unchecked((int)number)
            : null;
    }
}
