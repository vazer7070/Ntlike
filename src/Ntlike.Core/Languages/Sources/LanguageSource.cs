using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Languages.Sources;

/// <summary>Fichier de langue trouvé dans une source.</summary>
/// <param name="Tag">Langue, ou écriture pour des polices.</param>
/// <param name="Path">Chemin dans la source.</param>
/// <param name="Size">Taille.</param>
/// <param name="Architecture">Architecture ; Unknown si le nom ne la dit pas.</param>
public sealed record LanguageFile(string Tag, string Path, long Size, ImageArchitecture Architecture);

/// <summary>
/// Dossier ou ISO qui contient des langues ou des fonctionnalités à la demande, reconnu à son contenu : « Languages and Optional Features »,
/// ISO de langues ou de fonctionnalités de Windows 10 et Server, modules d'interface, langues de Windows PE de l'ADK, support de Windows traduit.
/// </summary>
public sealed partial class LanguageSource
{
    /// <summary>Paquets de <c>sources\sxs</c> dans tout support de Windows.</summary>
    private static readonly string[] OnEveryMedia = [.. new[] { "NetFX3", "Browser.InternetExplorer" }.Select(n => FeatureOnDemandCatalog.Find(n)?.Package).OfType<string>()];

    private LanguageSource(string path, bool isImage)
    {
        Path = path;
        IsImage = isImage;
    }

    /// <summary>Dossier ou fichier ISO.</summary>
    public string Path { get; }

    public bool IsImage { get; }

    /// <summary>Modules linguistiques de Windows client.</summary>
    public IReadOnlyList<LanguageFile> ClientPacks { get; private init; } = [];

    /// <summary>Modules linguistiques de Windows Server.</summary>
    public IReadOnlyList<LanguageFile> ServerPacks { get; private init; } = [];

    /// <summary>Modules d'interface en paquet .cab.</summary>
    public IReadOnlyList<LanguageFile> InterfacePacks { get; private init; } = [];

    /// <summary>Modules d'interface en application.</summary>
    public IReadOnlyList<LanguageFile> InterfaceApps { get; private init; } = [];

    /// <summary>Composants de langue.</summary>
    public IReadOnlyDictionary<LanguageFeature, IReadOnlyList<LanguageFile>> Features { get; private init; } = new Dictionary<LanguageFeature, IReadOnlyList<LanguageFile>>();

    /// <summary>Langues de Windows PE (<c>WinPE_OCs\fr-fr\lp.cab</c>).</summary>
    public IReadOnlyList<LanguageFile> WinPE { get; private init; } = [];

    /// <summary>Langues du programme d'installation : <c>sources\fr-FR</c> d'un support de Windows, ou <c>WinPE-Setup_fr-FR.cab</c> pour boot.wim.</summary>
    public IReadOnlyList<string> Setup => [.. SetupFiles.Select(f => f.Tag).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private IReadOnlyList<LanguageFile> SetupFiles { get; init; } = [];

    /// <summary>Fonctionnalités à la demande hors langues ; <see cref="LanguageFile.Tag"/> est le nom de leur paquet.</summary>
    public IReadOnlyList<LanguageFile> OtherFeatures { get; private init; } = [];

    /// <summary>Build annoncée par le nom de la source, ou null.</summary>
    public int? Build { get; private init; }

    /// <summary>Taille des fichiers reconnus.</summary>
    public long Size { get; private init; }

    /// <summary>La source contient au moins une langue ou une fonctionnalité.</summary>
    public bool IsUseful => ClientPacks.Count + ServerPacks.Count + InterfacePacks.Count + InterfaceApps.Count + Features.Count + WinPE.Count + Setup.Count + OtherFeatures.Count > 0;

    /// <summary>Des fonctionnalités sont dans un sous-dossier : DISM ne les y cherche pas.</summary>
    public bool HasNestedFeatures { get; private init; }

    /// <summary>Contient des fonctionnalités à la demande.</summary>
    public bool HasFeatures => Features.Count + OtherFeatures.Count > 0;

    /// <summary>Langues dont l'interface est dans la source.</summary>
    public IReadOnlyList<string> Languages =>
    [
        .. ClientPacks.Concat(ServerPacks).Concat(InterfacePacks).Concat(InterfaceApps).Select(f => LanguageCatalog.Normalize(f.Tag)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>Contenu en quelques mots.</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            void Add(int count, string one, string many)
            {
                if (count > 0)
                {
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"{count} {(count > 1 ? many : one)}"));
                }
            }

            Add(Languages.Count, "langue", "langues");
            Add(Features.Values.Sum(f => f.Count), "composant de langue", "composants de langue");
            Add(OtherFeatures.Count, "fonctionnalité", "fonctionnalités");
            Add(WinPE.Select(f => f.Tag).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "langue de Windows PE", "langues de Windows PE");
            Add(Setup.Count, "langue du programme d'installation", "langues du programme d'installation");
            return string.Join(", ", parts);
        }
    }

    /// <summary>Lit une source ; null si elle est absente ou illisible.</summary>
    /// <param name="inputs">Fichiers de l'ordinateur.</param>
    /// <param name="path">Dossier ou ISO.</param>
    public static LanguageSource? Read(IPlanInputs inputs, string path)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var isImage = IsImagePath(path);
        if (isImage)
        {
            return inputs.ListImage(path) is { } files ? Parse(path, true, files) : null;
        }

        if (!inputs.DirectoryExists(path))
        {
            return null;
        }

        var root = WinPath.DirectoryPrefix(path).Length;
        return Parse(path, false, [.. inputs.EnumerateFiles(path, "*", recurse: true).Where(f => f.Length > root && IsInteresting(f)).Select(f => new DiscFile(f[root..], inputs.GetFileSize(f) ?? 0))]);
    }

    /// <summary>Fichier ISO, d'après son extension.</summary>
    public static bool IsImagePath(string path) => WinPath.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reconnaît une source d'après ses fichiers.</summary>
    public static LanguageSource Parse(string path, bool isImage, IReadOnlyList<DiscFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        List<LanguageFile> client = [], server = [], interfaces = [], apps = [], winPE = [], setup = [], others = [];
        var features = new Dictionary<LanguageFeature, List<LanguageFile>>();
        var size = 0L;
        var nested = false;
        foreach (var file in files)
        {
            var name = WinPath.GetFileName(file.Path);
            var known = true;
            if (PackName().Match(name) is { Success: true } pack)
            {
                (pack.Groups[1].Value.ToUpperInvariant() switch { "CLIENT" => client, "SERVER" => server, _ => interfaces })
                    .Add(new LanguageFile(LanguageCatalog.Normalize(pack.Groups[3].Value), file.Path, file.Size, Architecture(pack.Groups[2].Value)));
            }
            else if (AppName().Match(name) is { Success: true } app)
            {
                apps.Add(new LanguageFile(LanguageCatalog.Normalize(app.Groups[1].Value), file.Path, file.Size, ImageArchitecture.Unknown));
            }
            else if (WinPEName().Match(file.Path) is { Success: true } pe)
            {
                winPE.Add(new LanguageFile(LanguageCatalog.Normalize(pe.Groups[2].Value), file.Path, file.Size, Architecture(pe.Groups[1].Value)));
            }
            else if (FeatureName().Match(name) is { Success: true } feature && Enum.TryParse<LanguageFeature>(feature.Groups[1].Value, ignoreCase: true, out var kind))
            {
                if (!features.TryGetValue(kind, out var list))
                {
                    features[kind] = list = [];
                }

                var tag = feature.Groups[2].Value;
                list.Add(new LanguageFile(kind == LanguageFeature.Fonts ? tag : LanguageCatalog.Normalize(tag), file.Path, file.Size, Architecture(feature.Groups[3].Value)));
            }
            else if (OtherFeatureName().Match(name) is { Success: true } other)
            {
                others.Add(new LanguageFile(other.Groups[1].Value, file.Path, file.Size, Architecture(other.Groups[2].Value)));
            }
            else if (SetupName().Match(file.Path) is { Success: true } resource)
            {
                setup.Add(new LanguageFile(LanguageCatalog.Normalize(resource.Groups[1].Value), file.Path, file.Size, ImageArchitecture.Unknown));
            }
            else if (WinPESetupName().Match(file.Path) is { Success: true } texts)
            {
                setup.Add(new LanguageFile(LanguageCatalog.Normalize(texts.Groups[2].Value), file.Path, file.Size, Architecture(texts.Groups[1].Value)));
            }
            else
            {
                known = false;
            }

            nested |= known && name.Length != file.Path.Length && OtherFeatureName().IsMatch(name);
            size += known ? file.Size : 0;
        }

        return new LanguageSource(path, isImage)
        {
            ClientPacks = client,
            ServerPacks = server,
            InterfacePacks = interfaces,
            InterfaceApps = apps,
            Features = features.ToDictionary(f => f.Key, f => (IReadOnlyList<LanguageFile>)f.Value),
            WinPE = winPE,
            SetupFiles = setup,
            OtherFeatures = others,
            HasNestedFeatures = nested,
            Build = BuildName().Match(path) is { Success: true } build ? int.Parse(build.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            Size = size,
        };
    }

    /// <summary>Module linguistique ou d'interface de cette langue, ou null.</summary>
    public LanguageFile? FindPack(LanguageInfo language, bool isServer, ImageArchitecture architecture)
    {
        ArgumentNullException.ThrowIfNull(language);
        return Pick(isServer ? ServerPacks : ClientPacks, language.Tag, architecture) ?? (isServer ? null : Pick(InterfacePacks, language.Tag, architecture));
    }

    public LanguageFile? FindApp(string tag) => Pick(InterfaceApps, tag, ImageArchitecture.Unknown);

    /// <summary>Paquet d'un composant de langue, ou null.</summary>
    public LanguageFile? Find(LanguageCapability capability, ImageArchitecture architecture) =>
        Features.TryGetValue(capability.Feature, out var files) ? Pick(files, capability.Tag, architecture) : null;

    /// <summary>La source contient cette fonctionnalité à la demande ; langues comprises.</summary>
    /// <param name="identity">Nom ou identité, ex. <c>OpenSSH.Server~~~~0.0.1.0</c>.</param>
    /// <param name="architecture">Architecture de l'image.</param>
    public bool Holds(string identity, ImageArchitecture architecture)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return LanguageCapability.Parse(identity) is { } language ? Find(language, architecture) is not null
            : FeatureOnDemandCatalog.Find(identity)?.Package is { } package ? Pick(OtherFeatures, package, architecture) is not null

            // Paquet au nom inconnu : tout support de Windows a les deux de sources\sxs, qui ne disent rien des autres.
            : OtherFeatures.Any(f => !OnEveryMedia.Contains(f.Tag, StringComparer.OrdinalIgnoreCase));
    }

    public LanguageFile? FindWinPE(string tag, ImageArchitecture architecture) => Pick(WinPE, tag, architecture);

    /// <summary>Textes du programme d'installation dans cette langue, ou null.</summary>
    public LanguageFile? FindSetup(string tag, ImageArchitecture architecture) => Pick(SetupFiles, tag, architecture);

    /// <summary>Le support a déjà les textes de son programme d'installation dans cette langue ; un fichier WinPE-Setup n'en est pas un.</summary>
    /// <param name="tag">Langue.</param>
    public bool HasSetupTexts(string tag) =>
        SetupFiles.Any(f => f.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase) && WinPath.GetFileName(f.Path).Equals("setup.exe.mui", StringComparison.OrdinalIgnoreCase));

    private static LanguageFile? Pick(IReadOnlyList<LanguageFile> files, string tag, ImageArchitecture architecture) =>
        files.FirstOrDefault(f => f.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase)
            && (f.Architecture == ImageArchitecture.Unknown || architecture == ImageArchitecture.Unknown || f.Architecture == architecture));

    /// <summary>Seuls ces fichiers font une source ; un dossier de l'utilisateur peut contenir bien d'autres choses.</summary>
    private static bool IsInteresting(string path) =>
        WinPath.GetExtension(path).ToUpperInvariant() is ".CAB" or ".APPX" or ".MSIX" || SetupName().IsMatch(path);

    private static ImageArchitecture Architecture(string text) => text.ToUpperInvariant() switch
    {
        "X64" or "AMD64" => ImageArchitecture.Amd64,
        "X86" => ImageArchitecture.X86,
        "ARM64" => ImageArchitecture.Arm64,
        _ => ImageArchitecture.Unknown,
    };

    [GeneratedRegex(@"\AMicrosoft-Windows-(Client|Server|Lip)-Language-Pack_(x64|x86|arm64|amd64)_([a-z]{2,3}(?:-[a-z0-9]+)+)\.cab\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackName();

    [GeneratedRegex(@"\ALanguageExperiencePack\.([a-z]{2,3}(?:-[a-z0-9]+)*)\.Neutral\.(?:appx|msix)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AppName();

    [GeneratedRegex(@"\AMicrosoft-Windows-LanguageFeatures-([a-z]+)-([a-z]{2,4}(?:-[a-z0-9]+)*)-Package~[0-9a-f]+~([a-z0-9]+)~~\.cab\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeatureName();

    [GeneratedRegex(@"\A(.+-Package)~[0-9a-f]+~([a-z0-9]+)~~\.cab\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherFeatureName();

    // Un dossier lu ailleurs que sous Windows a l'autre séparateur.
    [GeneratedRegex(@"(?:[\\/]|\A)(?:(amd64|x64|x86|arm64)[\\/])?WinPE_OCs[\\/]([a-z]{2,3}(?:-[a-z0-9]+)+)[\\/]lp\.cab\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WinPEName();

    [GeneratedRegex(@"(?:[\\/]|\A)(?:(amd64|x64|x86|arm64)[\\/])?WinPE_OCs[\\/]([a-z]{2,3}(?:-[a-z0-9]+)+)[\\/]WinPE-Setup(?:-[a-z]+)?_\2\.cab\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WinPESetupName();

    [GeneratedRegex(@"(?:[\\/]|\A)sources[\\/]([a-z]{2,3}(?:-[a-z0-9]+)+)[\\/]setup\.exe\.mui\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetupName();

    [GeneratedRegex(@"(?<![0-9])(1[4-9][0-9]{3}|2[0-9]{4})\.[0-9]+\.[0-9]{6}-[0-9]{4}\.")]
    private static partial Regex BuildName();
}
