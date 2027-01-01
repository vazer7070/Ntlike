using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Registration;

/// <summary>
/// Extension « ntlike » du serveur FOG : elle écoute l'inscription (<c>HOST_REGISTER</c>) et donne aux postes des presets leur nom, leur
/// domaine et leur disque. Le code est commun ; chaque preset dépose sa règle, nommée d'après l'identifiant de son inscription.
/// </summary>
public sealed class FogRegistrationPlugin
{
    /// <summary>Nom de l'extension dans FOG.</summary>
    public const string Name = "ntlike";

    /// <summary>Version annoncée à FOG.</summary>
    public const string Version = "1.0.0";

    /// <summary>Début de la description d'un hôte dont le nom reste à donner.</summary>
    public const string ToRenameMark = "[NTLike] a renommer : ";

    /// <summary>Installateur, à lancer en root sur le serveur.</summary>
    public const string InstallFileName = "install.sh";

    private static readonly JsonSerializerOptions RuleJson = new() { Encoder = JavaScriptEncoder.Default };

    private FogRegistrationPlugin(string slug, string pattern, string image, IReadOnlyList<string> images, IReadOnlyList<string> groups, string? domain, string rule)
    {
        Slug = slug;
        Pattern = pattern;
        Image = image;
        Images = images;
        Groups = groups;
        Domain = domain;
        Rule = rule;
    }

    /// <summary>Identifiant de la règle sur le serveur.</summary>
    public string Slug { get; }

    /// <summary>Modèle de nom calculé par l'extension ; vide quand FOG nomme lui-même.</summary>
    public string Pattern { get; }

    /// <summary>Image publiée par le preset : sa règle passe avant celles qui la citent ou qui partagent un groupe. Vide si elle est inconnue.</summary>
    public string Image { get; }

    public IReadOnlyList<string> Images { get; }

    public IReadOnlyList<string> Groups { get; }

    /// <summary>Domaine donné aux postes ; null sans jonction par le client FOG.</summary>
    public string? Domain { get; }

    /// <summary>Contenu du fichier de règle.</summary>
    internal string Rule { get; }

    /// <summary>Le modèle emploie les mots de Windows, que FOG seul ne connaît pas.</summary>
    public static bool UsesWindowsTokens(string? mask) =>
        mask is not null && (mask.Contains("{MAC", StringComparison.OrdinalIgnoreCase) || mask.Contains("{SERIAL", StringComparison.OrdinalIgnoreCase) || mask.Contains("{RANDOM", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Hôte inscrit dont l'extension n'a pas pu donner le nom : il garde celui de FOG (son adresse, 12 chiffres) et attend un nom avant
    /// toute jonction.
    /// </summary>
    public static bool IsToRename(FogHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return IsMarked(host) && IsAddress(host.Name);
    }

    /// <summary>FOG donne l'adresse pour nom à un hôte inscrit sans nom.</summary>
    internal static bool IsAddress(string? name) => name is { Length: NetworkAddress.Length } && name.All(char.IsAsciiHexDigit);

    /// <summary>La description porte encore la marque de l'extension.</summary>
    internal static bool IsMarked(FogHost host) => host.Description?.StartsWith(ToRenameMark, StringComparison.Ordinal) == true;

    /// <summary>Description sans la marque ni la raison écrites par l'extension.</summary>
    internal static string WithoutMark(string description)
    {
        const string End = ". ";
        if (!description.StartsWith(ToRenameMark, StringComparison.Ordinal))
        {
            return description;
        }

        var end = description.IndexOf(End, StringComparison.Ordinal);
        return end < 0 ? string.Empty : description[(end + End.Length)..].Trim();
    }

    /// <summary>L'inscription du preset passe par l'extension.</summary>
    public static bool IsRequested(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset.Deployment.Fog is { Enabled: true, Registration: { Enabled: true, Plugin.Enabled: true } };
    }

    /// <summary>Le client FOG joint les postes au domaine du preset, avec les réglages que donne l'extension.</summary>
    internal static bool GivesDomain(Preset preset) =>
        IsRequested(preset) && preset.Deployment.Fog.Registration.Plugin.JoinDomain
        && preset.Domain is { Mode: DomainJoinMode.FogClient } domain && !string.IsNullOrWhiteSpace(domain.Domain);

    /// <summary>
    /// Sans l'extension, un poste inscrit n'aurait pas le nom ou le domaine demandés, ou serait effacé sur un autre disque que celui de
    /// la règle.
    /// </summary>
    internal static bool IsNeeded(Preset preset)
    {
        if (!IsRequested(preset))
        {
            return false;
        }

        var registration = preset.Deployment.Fog.Registration;
        return UsesWindowsTokens(registration.NameMask) || GivesDomain(preset) || (registration.DeployImmediately && Disk(preset.Deployment.Fog) is not null);
    }

    /// <summary>Disque que l'extension donne aux postes inscrits.</summary>
    private static FogTargetDisk? Disk(FogOptions fog) =>
        string.IsNullOrWhiteSpace(fog.Registration.Plugin.PrimaryDisk)
            ? FogTargetDisk.From(fog.Publish.TargetDisk)
            : new FogTargetDisk(fog.Registration.Plugin.PrimaryDisk.Trim(), string.Empty, []);

    /// <summary>Modèle que FOG doit employer : l'adresse seule quand l'extension donne ensuite le nom.</summary>
    internal static string ServerMask(FogRegistrationOptions registration) =>
        registration.Plugin.Enabled && UsesWindowsTokens(registration.NameMask) ? "MAC" : registration.NameMask.Trim();

    /// <summary>Raison qui rend le modèle inutilisable, compte tenu de l'extension ; null s'il convient.</summary>
    public static string? MaskError(FogRegistrationOptions registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!registration.Plugin.Enabled || !UsesWindowsTokens(registration.NameMask))
        {
            return FogHostNames.RegistrationMaskError(registration.NameMask);
        }

        if (registration.NameMask.Contains('*', StringComparison.Ordinal) || registration.NameMask.Contains("{SYSSERIAL}", StringComparison.Ordinal))
        {
            return "Modèle de nom : les jetons de FOG et de Windows ne se mélangent pas.";
        }

        return ComputerNameOption.Check(new UnattendOptions { ComputerNameMode = ComputerNameMode.Pattern, ComputerName = registration.NameMask })?.Message;
    }

    /// <summary>Extension décrite par le preset.</summary>
    /// <param name="preset">Preset dont l'inscription est activée.</param>
    /// <param name="imageName">Nom de l'image publiée.</param>
    public static FogRegistrationPlugin FromPreset(Preset preset, string? imageName)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var registration = preset.Deployment.Fog.Registration;
        var options = registration.Plugin;
        var pattern = UsesWindowsTokens(registration.NameMask) ? registration.NameMask.Trim() : string.Empty;
        var images = Names([imageName ?? string.Empty, .. options.Images ?? []]);
        var groups = Names([.. registration.Groups ?? [], .. options.Groups ?? []]);
        var domain = GivesDomain(preset) ? preset.Domain.Domain!.Trim() : null;
        var publish = preset.Deployment.Fog.Publish;
        var disk = Disk(preset.Deployment.Fog);
        var arguments = Names(publish.Groups ?? []).Intersect(groups, StringComparer.OrdinalIgnoreCase).Any() ? publish.GroupKernelArguments?.Trim() ?? string.Empty : string.Empty;
        var rule = new JsonObject
        {
            ["enabled"] = true,
            ["pattern"] = pattern,
            ["strict"] = preset.Unattend.ComputerNameFallback == ComputerNameFallback.None,
            ["ignored"] = Array(NetworkAddress.Prefixes(preset.Unattend.ComputerNameIgnoredAddresses)),
            ["image"] = imageName?.Trim() ?? string.Empty,
            ["images"] = Array(images),
            ["groups"] = Array(groups),
            ["join"] = domain is not null,
            ["domain"] = domain ?? string.Empty,
            ["ou"] = domain is null ? string.Empty : preset.Domain.OrganizationalUnit?.Trim() ?? string.Empty,
            ["enforce"] = options.Enforce,
            ["disk"] = disk?.KernelDevice ?? string.Empty,
            ["arguments"] = disk?.MergeArguments(arguments) ?? arguments,
        };

        // Un fichier PHP, pas du JSON : FOG expose le dossier de ses extensions à son serveur web.
        var text = $"<?php\n// {ScriptText.ToAscii(ScriptText.GeneratedHeader())}\nreturn json_decode({PhpQuote(rule.ToJsonString(RuleJson))}, true);\n";
        return new FogRegistrationPlugin(registration.Slug.Trim(), pattern, imageName?.Trim() ?? string.Empty, images, groups, domain, text);
    }

    /// <summary>Fichiers de l'installateur à lancer soi-même sur le serveur FOG, à poser dans un même dossier.</summary>
    /// <exception cref="InvalidOperationException">L'inscription du preset ne passe pas par l'extension, ou son modèle de nom est refusé.</exception>
    public static IReadOnlyDictionary<string, string> Installer(Preset preset)
    {
        if (!IsRequested(preset))
        {
            throw new InvalidOperationException("Ce preset ne demande pas l'extension d'inscription.");
        }

        return MaskError(preset.Deployment.Fog.Registration) is { } error
            ? throw new InvalidOperationException(error)
            : FromPreset(preset, new FogPublishInputs().ImageName(preset)).Kit();
    }

    /// <summary>Kit d'installation manuelle, écrit avec les autres fichiers de FOG ; la publication, elle, passe par SSH.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var preset = context.Preset;
        if (!IsRequested(preset) || MaskError(preset.Deployment.Fog.Registration) is not null)
        {
            yield break;
        }

        var directory = DeploymentLayout.FogRegistrationDirectory(context.Layout);
        var plugin = FromPreset(preset, new FogPublishInputs().ImageName(preset));
        yield return new PlanStep
        {
            Id = context.StepId("fog-registration"),
            Title = "FOG : extension d'inscription",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new CreateDirectoryAction(directory) { Description = "Dossier de l'extension" },
                .. plugin.Kit().Select(f => new WriteTextFileAction(WinPath.Combine(directory, f.Key), f.Value)
                {
                    Description = f.Key switch
                    {
                        InstallFileName => "Script à lancer sur le serveur FOG",
                        "rule.php" => "Règle du preset : " + string.Join(" ; ", plugin.Describe()),
                        _ => "Extension de FOG",
                    },
                }),
            ],
        };
    }

    /// <summary>Ce que l'extension donne aux postes inscrits.</summary>
    internal IEnumerable<string> Describe()
    {
        if (Pattern.Length > 0)
        {
            yield return "nom " + Pattern;
        }

        if (Domain is not null)
        {
            yield return "domaine " + Domain;
        }
    }

    /// <summary>Fichiers installés, par chemin relatif au dossier de l'extension.</summary>
    internal IReadOnlyDictionary<string, string> Files() => new Dictionary<string, string>
    {
        ["config/plugin.config.php"] = FogDriverKit.Render("Fog-Plugin.config.php", new() { ["VERSION"] = Version }),
        ["src/Hooks/NtlikeRegistration.php"] = HookText(),
        [$"config/rules/{Slug}.php"] = Rule,
    };

    /// <summary>Fichiers du kit d'installation, à plat.</summary>
    internal IReadOnlyDictionary<string, string> Kit() => new Dictionary<string, string>
    {
        ["plugin.config.php"] = Files()["config/plugin.config.php"],
        ["NtlikeRegistration.php"] = HookText(),
        ["rule.php"] = Rule,
        [InstallFileName] = InstallScript(Slug),
    };

    internal static string InstallScript(string slug) => FogDriverKit.Render("Fog-InstallPlugin.sh", new() { ["RULE"] = FogDriverKit.ShellQuote(slug) });

    /// <summary>Empreintes des fichiers, comme les donne <c>sha256sum</c>.</summary>
    internal IReadOnlyDictionary<string, string> Hashes() =>
        Files().ToDictionary(f => f.Key, f => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(f.Value))));

    private static string HookText() => FogDriverKit.Render("Fog-PluginHook.php", new()
    {
        ["PLACEHOLDERS"] = PhpArray(ComputerNamePatternScript.PlaceholderSerials.ToLowerInvariant().Split(' ')),
        ["RANDOM"] = ScriptText.Int(ComputerNamePatternScript.DefaultRandomLength),
        ["RESERVED"] = PhpArray(ComputerNameRules.ReservedNameList.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct()),
    });

    /// <summary>Texte présent dans la seule règle du preset qui publie cette image, tel que <see cref="Rule"/> l'écrit.</summary>
    internal string ImageMark => PhpQuote("\"image\":" + JsonSerializer.Serialize(Image, RuleJson))[1..^1];

    /// <summary>Littéral PHP entre apostrophes.</summary>
    internal static string PhpQuote(string value) => "'" + value.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("'", @"\'", StringComparison.Ordinal) + "'";

    private static string PhpArray(IEnumerable<string> values) => "[" + string.Join(", ", values.Select(PhpQuote)) + "]";

    private static JsonArray Array(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);

    private static List<string> Names(IEnumerable<string> names) =>
        names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
