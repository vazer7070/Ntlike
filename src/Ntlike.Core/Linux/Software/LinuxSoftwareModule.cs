using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Software;

/// <summary>Logiciels hors dépôts (<c>linux.software</c>).</summary>
public sealed partial class LinuxSoftwareModule : LinuxModule
{
    public override string Section => "software";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LinuxModules.Count(options.Software.Items.Count(i => i.Enabled), "logiciel", "logiciels");
    }

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SecretPath().Match(path) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < options.Software.Items.Count
            ? $"Arguments secrets de « {Name(options.Software.Items[index])} »"
            : null;
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        for (var i = 0; i < context.Options.Software.Items.Count; i++)
        {
            if (context.Options.Software.Items[i] is { Enabled: true } item)
            {
                Check(context, item, $"linux.software.items[{i}]");
            }
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        for (var i = 0; i < context.Options.Software.Items.Count; i++)
        {
            if (context.Options.Software.Items[i] is { Enabled: true } and not { Snapin: SoftwareSnapin.Only })
            {
                yield return Step(context, context.Options.Software.Items[i], Secret(context, context.Options.Software.Items[i], i));
            }
        }
    }

    /// <summary>
    /// Fichiers que la construction téléchargera pour ces logiciels, là où elle les cherchera ; <see cref="SoftwareDownload.Index"/> est la
    /// position du logiciel dans le preset.
    /// </summary>
    public static IReadOnlyList<SoftwareDownload> Downloads(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Preset.Linux.Software.Items
            .Select((item, index) => (item, index))
            .Where(s => s.item is { Enabled: true, Embed: true } && IsUrl(s.item.Source.Trim()) && Uri.IsWellFormedUriString(s.item.Source.Trim(), UriKind.Absolute))
            .Select(s =>
            {
                var downloads = new LinuxDownloads(context);
                downloads.Add(Name(s.item), s.item.Source.Trim(), s.item.Sha256);
                return downloads.Items[0] with { Index = s.index };
            })
            .ToList();
    }

    /// <summary>Arguments secrets en clair ; null s'il n'y en a pas.</summary>
    internal static string? Secret(LinuxPlanContext context, LinuxSoftwareItem item, int index) =>
        item.SecretArguments is null ? null : context.Secret(item.SecretArguments, SecretPurpose(item), $"linux.software.items[{index}].secretArguments");

    /// <summary>Libellé de la saisie des arguments secrets.</summary>
    internal static string SecretPurpose(LinuxSoftwareItem item) => $"arguments secrets de « {Name(item)} »";

    /// <summary>Installation d'un logiciel, dans l'image ou par un snapin.</summary>
    internal static LinuxStep Step(LinuxPlanContext context, LinuxSoftwareItem item, string? secret)
    {
        var name = Name(item);
        var source = item.Source.Trim();
        var arguments = new List<string> { "kind=" + char.ToLowerInvariant(item.Kind.ToString()[0]) + item.Kind.ToString()[1..], "name=" + name };
        var inputs = new List<LinuxInput>();
        var secrets = new Dictionary<string, string>();

        // snapd et l'identité des snaps n'existent que sur un système démarré.
        var moment = item.Kind == LinuxSoftwareKind.Snap && item.Moment == LinuxMoment.Image && context.Image.HasRoot ? LinuxMoment.FirstBoot : item.Moment;
        if (IsUrl(source))
        {
            var file = LinuxDownloads.FileName(source);
            if (item.Embed)
            {
                inputs.Add(new LinuxInput("logiciel", context.Downloads.Add(name, source, item.Sha256)));
                arguments.Add("input=logiciel");
            }
            else
            {
                arguments.AddRange(["url=" + new Uri(source).AbsoluteUri, "sha256=" + item.Sha256?.Trim().ToLowerInvariant()]);
            }

            arguments.Add("file=" + WithExtension(file, item, context.Image.Family));
        }
        else if (IsIdentifier(item))
        {
            arguments.Add("package=" + source);
        }
        else
        {
            var path = context.HostPath(source);
            inputs.Add(new LinuxInput("logiciel", item.CopyWholeFolder && WinPath.GetDirectoryName(path) is { } folder ? folder : path));
            arguments.AddRange(["input=logiciel", "file=" + WinPath.GetFileName(path)]);
        }

        Add("arguments", item.Arguments);
        Add("destination", item.Destination);
        Add("detection", item.Detection);
        if (item.TimeoutMinutes > 0)
        {
            Add("timeout", item.TimeoutMinutes.ToString(CultureInfo.InvariantCulture));
        }

        arguments.AddRange(item.SuccessExitCodes.Distinct().Select(c => "code=" + c.ToString(CultureInfo.InvariantCulture)));
        if (secret is not null)
        {
            secrets["SECRET"] = secret;
        }

        return new LinuxStep
        {
            Name = "software-" + Slug(name),
            Title = name,
            Phase = PlanPhase.PostSetup,
            Moment = moment,
            Stage = LinuxStage.Software,
            Body = "ntl_software \"$@\"",
            Arguments = arguments,
            Lines = [IsUrl(source) ? source.Split('?')[0] : source],
            Inputs = inputs,
            Secrets = secrets,
            NeedsNetwork = moment != LinuxMoment.Image && (IsIdentifier(item) || (IsUrl(source) && !item.Embed)),
            IsLongRunning = true,
            ContinueOnError = item.ContinueOnError,
            Conditions = item.Conditions,
            Restart = item.RestartAfter,
        };

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                arguments.Add($"{key}={value.Trim()}");
            }
        }
    }

    private static void Check(LinuxCheckContext context, LinuxSoftwareItem item, string path)
    {
        var name = Name(item);
        var source = item.Source.Trim();
        if (source.Length == 0)
        {
            context.Error("NTL-LSOF-101", path + ".source", $"« {name} » sans source.", "Fichier de l'ordinateur, adresse https, paquet des dépôts, ou identifiant d'un snap ou d'un Flatpak.");
            return;
        }

        var extension = WinPath.GetExtension(IsUrl(source) ? LinuxDownloads.FileName(source) : source).ToLowerInvariant();
        if (item.Kind == LinuxSoftwareKind.Package && extension.Length > 0 && context.Family is { } family && Extensions(family) is { } expected && extension is ".deb" or ".rpm"
            && extension != expected)
        {
            context.Error("NTL-LSOF-102", path + ".source", $"« {name} » : paquet {extension} pour un système {expected}.");
        }

        if (item.Kind == LinuxSoftwareKind.Package && IsIdentifier(item))
        {
            LinuxPackageModule.CheckKnown(context, source, path + ".source", "NTL-LPKG-114");
        }

        if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(item.Sha256))
        {
            context.Warn("NTL-LSOF-103", path + ".source", $"« {name} » : adresse http sans empreinte, le fichier peut être modifié en chemin.");
        }

        if (IsUrl(source) && Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.UserInfo.Length > 0)
        {
            context.Error("NTL-LSOF-104", path + ".source", $"« {name} » : identifiants dans l'adresse, lisibles dans l'image.");
        }

        if (item.Sha256?.Trim() is { Length: > 0 } sha && !(sha.Length == 64 && sha.All(char.IsAsciiHexDigit)))
        {
            context.Error("NTL-LSOF-105", path + ".sha256", $"« {name} » : empreinte SHA-256 invalide.", "64 chiffres hexadécimaux.");
        }

        if (item.Destination?.Trim() is { Length: > 0 } destination && !destination.StartsWith('/'))
        {
            context.Error("NTL-LSOF-106", path + ".destination", $"« {name} » : dossier absolu attendu.", "Exemple : /opt/outil");
        }

        if (item is { Kind: LinuxSoftwareKind.Snap, Moment: LinuxMoment.Image } && context.Image?.HasRoot != false)
        {
            context.Info("NTL-LSOF-107", path + ".moment", $"« {name} » : un snap s'installe au premier démarrage.", "snapd ne fonctionne que sur un système démarré.");
        }

        if (item.Kind == LinuxSoftwareKind.Installer && string.IsNullOrWhiteSpace(item.Arguments) && item.SecretArguments is null)
        {
            context.Info("NTL-LSOF-108", path + ".arguments", $"« {name} » : sans argument, l'installateur peut attendre une réponse.");
        }

        if (item.CopyWholeFolder && IsUrl(source))
        {
            context.Warn("NTL-LSOF-109", path + ".copyWholeFolder", $"« {name} » : seul le fichier de l'adresse est téléchargé.");
        }

        if (item.TimeoutMinutes < 0)
        {
            context.Error("NTL-LSOF-110", path + ".timeoutMinutes", $"« {name} » : délai négatif.");
        }

        if (item is { Conditions: not null, Moment: LinuxMoment.Image, Kind: not LinuxSoftwareKind.Snap } && context.Image?.HasRoot != false && LinuxConditions.Arguments(item.Conditions).Count > 0)
        {
            context.Warn("NTL-LSOF-111", path + ".conditions", $"« {name} » : conditions sans effet pendant la construction.", "Elles s'évaluent sur le poste : à la fin de l'installation ou au premier démarrage.");
        }

        if (item.Snapin == SoftwareSnapin.Only && context.Preset.Deployment.Fog is not { Enabled: true, GenerateSnapins: true } and not { Enabled: true, Publish: { Enabled: true, UploadSnapins: true } })
        {
            context.Warn("NTL-LSOF-114", path + ".snapin", $"« {name} » : snapin seulement, mais aucun snapin n'est demandé.", "Le logiciel ne serait installé nulle part : demandez les snapins dans l'intégration FOG.");
        }

        LinuxConditions.Check(context, item.Conditions, path, "NTL-LSOF-112");
        if (item.SecretArguments is not null && item.Kind is LinuxSoftwareKind.AppImage or LinuxSoftwareKind.Archive)
        {
            context.Warn("NTL-LSOF-113", path + ".secretArguments", $"« {name} » : les arguments secrets seraient lisibles dans l'image.");
        }
    }

    private static string? Extensions(LinuxFamily family) => family switch
    {
        LinuxFamily.Debian => ".deb",
        LinuxFamily.RedHat or LinuxFamily.Suse => ".rpm",
        _ => null,
    };

    private static bool IsUrl(string source) => source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Vrai si la source est un fichier de l'ordinateur, et non une adresse ou un identifiant.</summary>
    internal static bool IsHostFile(LinuxSoftwareItem item) => !IsUrl(item.Source.Trim()) && !IsIdentifier(item);

    /// <summary>Paquets que des logiciels prennent dans les dépôts de l'image, à la construction.</summary>
    internal static IEnumerable<string> RepositoryPackages(LinuxOptions options) => options.Software.Items
        .Where(i => i is { Enabled: true, Kind: LinuxSoftwareKind.Package, Moment: LinuxMoment.Image } and not { Snapin: SoftwareSnapin.Only } && IsIdentifier(i))
        .Select(i => i.Source.Trim()).Distinct(StringComparer.Ordinal);

    /// <summary>Paquet des dépôts, snap ou Flatpak désigné par son nom, et non par un fichier.</summary>
    public static bool IsIdentifier(LinuxSoftwareItem item) => item.Kind switch
    {
        LinuxSoftwareKind.Package => RepositoryName().IsMatch(item.Source.Trim()) && !PackageFile().IsMatch(item.Source.Trim()),
        LinuxSoftwareKind.Snap => !item.Source.TrimEnd().EndsWith(".snap", StringComparison.OrdinalIgnoreCase),
        LinuxSoftwareKind.Flatpak => WinPath.GetExtension(item.Source.TrimEnd()).ToLowerInvariant() is not (".flatpak" or ".flatpakref"),
        _ => false,
    };

    /// <summary>Une adresse comme <c>…/download?format=deb</c> ne nomme pas le fichier : le gestionnaire de paquets veut son extension.</summary>
    private static string WithExtension(string file, LinuxSoftwareItem item, LinuxFamily family) =>
        item.Kind == LinuxSoftwareKind.Package && Extensions(family) is { } extension && WinPath.GetExtension(file).ToLowerInvariant() is not (".deb" or ".rpm") ? file + extension : file;

    internal static string Name(LinuxSoftwareItem item) =>
        item.Name.Trim() is { Length: > 0 } name ? name.ReplaceLineEndings(" ") : WinPath.GetFileNameWithoutExtension(item.Source.Trim().Split('?')[0]) is { Length: > 0 } file ? file : "logiciel";

    private static string Slug(string name) => NotSlug().Replace(name.ToLowerInvariant(), "-").Trim('-') is { Length: > 0 } slug ? slug : "logiciel";

    /// <summary>Nom d'un paquet, avec sa version ou son architecture ; ni chemin, ni jeton.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9+._-]+(:[a-z0-9_]+)?(=[A-Za-z0-9+._:~*-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryName();

    [GeneratedRegex(@"\.(deb|rpm|run|zst|xz|gz|zip|exe|msi)$|\.pkg\.tar", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PackageFile();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    [GeneratedRegex(@"^linux\.software\.items\[(\d+)\]\.secretArguments$")]
    private static partial Regex SecretPath();
}
