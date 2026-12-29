using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

/// <summary>Contexte optionnel de validation (catalogues connus, informations sur l'image).</summary>
public sealed class PresetValidationContext
{
    /// <summary>Retourne vrai si l'identifiant de réglage existe dans le catalogue (null = non vérifié).</summary>
    public Func<string, bool>? IsKnownTweak { get; init; }

    /// <summary>Build de l'image cible, si connue.</summary>
    public int? TargetBuild { get; init; }

    /// <summary>Vrai si la cible est une édition serveur.</summary>
    public bool? TargetIsServer { get; init; }

    /// <summary>Retourne vrai si l'identifiant de fuseau horaire Windows est connu (null = format seul vérifié).</summary>
    public Func<string, bool>? IsKnownTimeZone { get; init; }

    /// <summary>Retourne vrai si la langue ou les paramètres régionaux (ex. <c>fr-FR</c>) sont connus (null = format seul vérifié).</summary>
    public Func<string, bool>? IsKnownLocale { get; init; }

    /// <summary>Image Linux à personnaliser, si elle est connue.</summary>
    public LinuxImageInfo? LinuxImage { get; init; }

    /// <summary>Paquets de ses dépôts, s'ils ont été lus ; null = les noms ne sont pas contrôlés.</summary>
    public LinuxPackageIndex? LinuxPackages { get; init; }
}

/// <summary>
/// Validation d'un preset : cohérence entre sections, formats (noms, langues, fuseaux, clés), chemins, secrets et risques
/// connus (déploiement FOG/WDS, jonction au domaine). Pure : ne lit ni le disque ni le réseau.
/// </summary>
/// <remarks>
/// Codes <c>NTL-PRESET-0xx</c> (général) et <c>NTL-&lt;DOMAINE&gt;-1xx</c> (sections), messages en français ; la liste
/// complète figure dans <c>docs/presets.md</c>. Une erreur rend le plan non exécutable ; un avertissement signale un
/// risque ou un réglage probablement involontaire ; une information explique un comportement.
/// </remarks>
public static partial class PresetValidator
{
    private static readonly PresetValidationContext EmptyContext = new();

    /// <summary>Valide le preset. Ne modifie pas le preset ; l'ordre des problèmes suit l'ordre des sections.</summary>
    public static IReadOnlyList<ValidationIssue> Validate(Preset preset, PresetValidationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var checker = new Checker(preset, context ?? EmptyContext);
        checker.Run();
        return checker.Issues;
    }

    private sealed partial class Checker(Preset preset, PresetValidationContext context)
    {
        private const int MaxShownLength = 60;

        private readonly List<ValidationIssue> _issues = [];

        public IReadOnlyList<ValidationIssue> Issues => _issues;

        private Preset P { get; } = preset;

        private PresetValidationContext Context { get; } = context;

        /// <summary>Le preset sans les retraits que le niveau ou une fonction protégée écarte, aux mêmes places.</summary>
        private Preset Removals { get; } = EffectiveRemovals.WithoutBundles(preset).Preset;

        private UnattendOptions? U => P.Unattend;

        private DeploymentOptions? Deploy => P.Deployment;

        private FogOptions? Fog => Deploy?.Fog;

        private WdsOptions? Wds => Deploy?.Wds;

        private NetworkDeployOptions? Network => Deploy?.Network;

        private bool FogEnabled => Fog?.Enabled == true;

        private bool WdsEnabled => Wds?.Enabled == true;

        private bool NetworkEnabled => Network?.Enabled == true;

        /// <summary>Une machine de référence est capturée par FOG : les postes déployés sont des copies passées par sysprep.</summary>
        private bool FogCaptureKit => FogEnabled && Fog!.GenerateCaptureKit;

        private bool UnattendEnabled => U?.Enabled == true;

        /// <summary>Un fichier personnalisé remplace le fichier généré (utilisé tel quel).</summary>
        private bool UsesCustomAnswerFile => UnattendEnabled && Has(U!.CustomAnswerFile);

        /// <summary>Un fichier de réponses est produit et utilisé quelque part (support, image, WDS, kit réseau, kit de capture FOG).</summary>
        private bool AnswerFileProduced =>
            UnattendEnabled
            && (U!.EmbedInImage
                || U.WriteToMedia
                || (WdsEnabled && Wds!.AttachUnattend)
                || NetworkEnabled
                || FogCaptureKit);

        /// <summary>Le fichier de réponses produit est généré par NTLike (contributions injectées).</summary>
        private bool GeneratedAnswerFile => AnswerFileProduced && !UsesCustomAnswerFile;

        /// <summary>
        /// Le fichier de réponses généré contient un mot de passe de jonction : compte du domaine, ou compte ordinateur créé à l'avance.
        /// </summary>
        private bool JoinPasswordInAnswerFile =>
            GeneratedAnswerFile && !JoinMovedToPostSetup && P.Domain is { Mode: DomainJoinMode.Unattend } d && (!d.UnsecureJoin || IsSet(d.MachinePassword));

        /// <summary>Sans nom de repli, la jonction du fichier de réponses est faite après l'installation.</summary>
        private bool JoinMovedToPostSetup => P.Domain is { } domain && Domain.DomainPlanner.IsMovedToPostSetup(P.Unattend, domain);

        private bool ProcessesBootWinPE => P.BootImage is { Enabled: true, ProcessWinPE: true };

        private bool ProcessesBootSetup => P.BootImage is { Enabled: true, ProcessSetup: true };

        /// <summary>Winre.wim est dans l'image d'installation : il est traité même si boot.wim ne l'est pas.</summary>
        private bool ProcessesWinRE => P.BootImage is { ServiceWinRE: true };

        /// <summary>
        /// Le kit réseau construit sa propre image Windows PE et y ajoute les pilotes (pas les mises à jour) qui visent bootWinPE.
        /// </summary>
        private bool KitTakesWinPEDrivers => NetworkEnabled && Network!.KitImageSource != NetworkKitImageSource.None;

        private int? Build => Context.TargetBuild;

        public void Run()
        {
            CheckGeneral();
            CheckUnusedSections();
            if (P.System == PresetSystem.Linux)
            {
                CheckLinux();
                CheckComputerReport(P.PostSetup.Report);
                CheckCommands();
                CheckFog();
                CheckFogAutomation();
                CheckFogCapture();
                CheckFogServerSsh();
                CheckPxe();
                CheckLinuxPxe();
                return;
            }

            CheckComponents();
            CheckSystemContent();
            CheckLanguages();
            CheckUpdatesAndDrivers();
            CheckRegistry();
            CheckServices();
            CheckSettings();
            CheckAdditions();
            CheckCommands();
            CheckUnattend();
            CheckDomain();
            CheckPostSetup();
            CheckMedia();
            CheckOutput();
            CheckVirtualDisk();
            CheckFog();
            CheckFogAutomation();
            CheckFogCapture();
            CheckFogModelDrivers();
            CheckFogServerSsh();
            CheckPxe();
            CheckWds();
            CheckNetworkKit();
            CheckUpgrade();
            CheckSecureBoot();
        }

        /// <summary>Sections de l'autre système qui portent des réglages.</summary>
        private void CheckUnusedSections()
        {
            foreach (var section in PresetSections.FilledButUnused(P))
            {
                Info("NTL-PRESET-031", section, P.System == PresetSystem.Linux ? "Section propre à Windows, sans effet sur une image Linux." : "Section propre à Linux, sans effet sur une image Windows.", section switch
                {
                    "deployment.wds" => "Pour démarrer Linux par WDS : deployment.pxe.dhcpServers, wds.",
                    "deployment.network" => "Pour installer Linux par le réseau : deployment.pxe.linux.",
                    _ => null,
                });
            }
        }

        /// <summary>Contrôles des modules Linux, dans l'ordre des sections.</summary>
        private void CheckLinux()
        {
            var context = new LinuxCheckContext(P, Context.LinuxImage, _issues.Add) { Packages = Context.LinuxPackages };
            foreach (var module in LinuxModules.All)
            {
                module.Check(context);
            }
        }

        /// <summary>Problème avec un détail, montré à la demande.</summary>
        private void Report(IssueSeverity severity, string code, string? path, string message, string? detail = null) =>
            _issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });

        private void Error(string code, string? path, string message, string? detail = null) => Report(IssueSeverity.Error, code, path, message, detail);

        private void Warning(string code, string? path, string message, string? detail = null) => Report(IssueSeverity.Warning, code, path, message, detail);

        private void Info(string code, string? path, string message, string? detail = null) => Report(IssueSeverity.Info, code, path, message, detail);

        private static bool Has([NotNullWhen(true)] string? value) => !string.IsNullOrWhiteSpace(value);

        private static bool IsSet([NotNullWhen(true)] SecretValue? secret) => secret is not null && !secret.IsEmpty;

        private static string Show(string? value)
        {
            var text = value ?? string.Empty;
            return "« " + (text.Length <= MaxShownLength ? text : text[..MaxShownLength] + "…") + " »";
        }

        private static string Index(string path, int index) => PresetPath.Index(path, index);

        /// <summary>Éléments non null d'une liste avec leur index (une liste null ne produit rien : signalée par ailleurs).</summary>
        private static IEnumerable<(int Index, T Item)> Items<T>(List<T>? list)
            where T : class
        {
            if (list is null)
            {
                yield break;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is { } item)
                {
                    yield return (i, item);
                }
            }
        }

        /// <summary>Signale les entrées vides et les doublons (casse ignorée) d'une liste de textes.</summary>
        private void CheckStringList(List<string>? list, string path, string emptyCode, string duplicateCode, string what)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, item) in Items(list))
            {
                if (!Has(item))
                {
                    Error(emptyCode, Index(path, i), $"Entrée vide dans la liste {what}.");
                }
                else if (!seen.Add(item.Trim()))
                {
                    Warning(duplicateCode, Index(path, i), $"{Show(item)} figure plusieurs fois dans la liste {what}.");
                }
            }
        }

        private static string FormatList(IEnumerable<string> values) => string.Join(", ", values);

        private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        private static string CamelCase(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
    }
}
