using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using LinuxProxy = Ntlike.Core.Linux.Network.LinuxProxy;

namespace Ntlike.Core.Linux.Registration;

/// <summary>Enregistrement du poste auprès de l'éditeur (<c>linux.registration</c>), avant les étapes qui lisent ses dépôts.</summary>
/// <remarks>Jamais dans l'image : une identité par poste. Un poste déjà enregistré le reste ; seuls les services et dépôts sont réglés.</remarks>
public sealed partial class LinuxRegistrationModule : LinuxModule
{
    private const string Root = "linux.registration";

    /// <summary>Service, dépôt (« * » compris) ou module d'un éditeur.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9*?][A-Za-z0-9*?._/:+-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Item();

    public override string Section => "registration";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Registration.HasContent)
        {
            yield return "abonnement";
        }
    }

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        ArgumentNullException.ThrowIfNull(options);
        return path.ToLowerInvariant() switch
        {
            Root + ".key" => KeyPurpose,
            Root + ".password" => PasswordPurpose(options.Registration),
            _ => null,
        };
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Options.Registration;
        if (!options.HasContent)
        {
            return;
        }

        CheckServer(context, options);
        CheckNames(context, options);
        var hasAccount = LinuxRegistration.HasAccount(options);
        var hasPassword = options.Password is { IsEmpty: false };
        if (hasAccount != hasPassword)
        {
            context.Error("NTL-LSUB-103", Root + (hasAccount ? ".password" : ".account"), hasAccount ? "Mot de passe du compte manquant." : "Compte manquant pour ce mot de passe.");
        }

        var publisher = LinuxRegistration.Of(context.Image, options);
        if (publisher is not { } editor)
        {
            if (context.Image?.Distribution is { Length: > 0 } distribution)
            {
                context.Warn("NTL-LSUB-105", Root, $"Abonnement sans objet pour {context.Image.Name ?? distribution}.");
            }

            return;
        }

        if (!LinuxRegistration.IsRequested(context.Image, options))
        {
            context.Warn("NTL-LSUB-101", Root + ".key", editor == LinuxPublisher.RedHat ? "Ni clé d'activation, ni compte : aucun enregistrement."
                : $"{LinuxRegistration.KeyName(editor)} manquant : aucun enregistrement.");
        }
        else if (LinuxRemovalRequest.Of(context.Options, context.Image!.Family, context.Image.Distribution, context.Image.Architecture).Names(LinuxRegistration.Package(editor)))
        {
            context.Warn("NTL-LSUB-106", Root, $"Aucun enregistrement : {LinuxRegistration.Package(editor)} est retiré.");
        }

        CheckUnused(context, options, editor);
        if (editor == LinuxPublisher.RedHat)
        {
            CheckRedHat(context, options);
        }

        CheckMoment(context, options, context.Image!, editor);
        if (LinuxRegistrationAnswers.AreNeeded(context.Image, context.Options))
        {
            if (LinuxRegistration.HasKey(options))
            {
                context.Warn("NTL-LSUB-114", Root + ".key", $"{LinuxRegistration.KeyName(editor)} lisible sur le support.",
                    "L'installeur en a besoin pour trouver ses paquets : quiconque tient le support ou lit le dossier PXE peut la lire. Un miroir l'évite.");
            }

            if (editor == LinuxPublisher.Suse && !string.IsNullOrWhiteSpace(options.Server) && !string.IsNullOrWhiteSpace(options.ServerCertificate))
            {
                context.Warn("NTL-LSUB-115", Root + ".serverCertificate", "L'installeur de SUSE ne reçoit pas cette autorité : il peut refuser le serveur.");
            }
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Options.Registration;
        if (context.Target.Kind != LinuxTargetKind.Installed || !options.HasContent || LinuxRegistration.Of(context.Image, options) is not { } publisher
            || !LinuxRegistration.IsRequested(context.Image, options) && options.Enable.Count + options.Disable.Count == 0)
        {
            yield break;
        }

        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        if (LinuxRegistration.HasKey(options))
        {
            Add("KEY", options.Key, KeyPurpose, ".key", trim: true);
        }
        else if (publisher == LinuxPublisher.RedHat && LinuxRegistration.HasAccount(options))
        {
            Add("PASSWORD", options.Password, PasswordPurpose(options), ".password", trim: false);
        }

        var proxy = context.Options.Network.Proxy;
        if (LinuxNetworkModule.ProxyUrl(proxy) is { Length: > 0 } url)
        {
            secrets["PROXY"] = url;
        }

        var inputs = new List<LinuxInput>();
        var arguments = Arguments(context, options, publisher, proxy, inputs);

        // Sans système racine, tout se fait à la fin de l'installation.
        if (options.When == LinuxRegistrationTime.Install && (!context.Image.HasRoot || context.Image.Installer != LinuxInstaller.None))
        {
            yield return Step(context.Image.HasRoot ? LinuxMoment.Install : LinuxMoment.Image);
        }

        // Un disque, une archive ou une image FOG sert à plusieurs postes : chacun s'enregistre lui-même.
        if (options.When == LinuxRegistrationTime.FirstBoot || context.Image.HasRoot && (context.Image.Installer == LinuxInstaller.None || MakesSystems(context)))
        {
            yield return Step(LinuxMoment.FirstBoot);
        }

        void Add(string name, SecretValue? secret, string purpose, string path, bool trim)
        {
            var value = context.Secret(secret, purpose, Root + path) ?? string.Empty;
            value = trim ? value.Trim() : value;
            if (value.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                context.Common.AddIssue(IssueSeverity.Error, "NTL-LSUB-001", $"{purpose} sur plusieurs lignes.", Root + path);
                value = string.Empty;
            }

            secrets[name] = value;
        }

        LinuxStep Step(LinuxMoment moment) => new()
        {
            Name = "registration",
            Title = "Abonnement " + LinuxRegistration.Name(publisher),
            Phase = moment == LinuxMoment.Image ? PlanPhase.Settings : PlanPhase.PostSetup,
            Moment = moment,
            Stage = LinuxStage.Repositories,
            Lines = Lines(options, publisher),
            Body = "ntl_registration \"$@\"",
            Arguments = arguments,
            Inputs = inputs,
            Secrets = secrets,
            NeedsNetwork = true,
            NeedsInstaller = moment == LinuxMoment.Install,
            ContinueOnError = true,
            IsLongRunning = true,
            TimeoutMinutes = 15,
            Attempts = 3,
        };
    }

    internal const string KeyPurpose = "Clé de l'abonnement";

    private static string PasswordPurpose(LinuxRegistrationOptions options) => $"Mot de passe du compte « {options.Account?.Trim()} »";

    private static bool MakesSystems(LinuxPlanContext context) =>
        LinuxOutputFiles.Disks(context.Image, context.Options.Output).Count > 0
        || LinuxOutputFiles.Archives(context.Image, context.Options.Output, context.Common.Request.SourcePath).Count > 0
        || FogDirectImagePlanner.IsRequested(context.Preset);

    /// <summary>Arguments de <c>ntl_registration</c>, sans secret.</summary>
    private static List<string> Arguments(LinuxPlanContext context, LinuxRegistrationOptions options, LinuxPublisher publisher, LinuxProxy proxy, List<LinuxInput> inputs)
    {
        var arguments = new List<string> { "publisher", publisher switch { LinuxPublisher.Ubuntu => "ubuntu", LinuxPublisher.RedHat => "redhat", _ => "suse" } };
        LinuxArguments.Add(arguments, "server", options.Server);
        if (publisher == LinuxPublisher.RedHat)
        {
            LinuxArguments.Add(arguments, "organization", options.Organization);
            LinuxArguments.Add(arguments, "account", LinuxRegistration.HasKey(options) ? null : options.Account);
        }
        else if (publisher == LinuxPublisher.Suse)
        {
            LinuxArguments.Add(arguments, "email", options.Email);
        }

        if (!string.IsNullOrWhiteSpace(options.Server) && options.ServerCertificate?.Trim() is { Length: > 0 } certificate)
        {
            inputs.Add(new LinuxInput("registration-authority", context.HostPath(certificate)));
            arguments.AddRange(["certificate", inputs[^1].Name]);
        }

        if (!string.IsNullOrWhiteSpace(proxy.Url))
        {
            arguments.AddRange(["direct", string.Join(',', new[] { "localhost", "127.0.0.1", "::1" }.Concat(proxy.Exceptions.Select(e => e.Trim()).Where(e => e.Length > 0)))]);
        }

        if (LinuxRemovalRequest.Of(context.Options, context.Image.Family, context.Image.Distribution, context.Image.Architecture).Names(LinuxRegistration.Package(publisher)))
        {
            arguments.AddRange(["client", "removed"]);
        }

        LinuxArguments.Add(arguments, "disable", options.Disable);
        LinuxArguments.Add(arguments, "enable", options.Enable);
        return arguments;
    }

    private static List<string> Lines(LinuxRegistrationOptions options, LinuxPublisher publisher)
    {
        var lines = new List<string>();
        if (publisher == LinuxPublisher.RedHat)
        {
            Add("Organisation : ", options.Organization);
            Add("Compte : ", LinuxRegistration.HasKey(options) ? null : options.Account);
        }

        Add("Serveur : ", options.Server);
        Add("Désactiver : ", string.Join(", ", options.Disable));
        Add("Activer : ", string.Join(", ", options.Enable));
        return lines.Count > 0 ? lines : [LinuxRegistration.KeyName(publisher)];

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add(label + value.Trim());
            }
        }
    }

    private static void CheckServer(LinuxCheckContext context, LinuxRegistrationOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Server))
        {
            if (!string.IsNullOrWhiteSpace(options.ServerCertificate))
            {
                context.Warn("NTL-LSUB-108", Root + ".serverCertificate", "Autorité de certification sans effet : aucun serveur choisi.");
            }
        }
        else if (LinuxRegistration.Server(options.Server) is null)
        {
            context.Error("NTL-LSUB-104", Root + ".server", $"Adresse de serveur impossible : {ShortText.Cut(options.Server.Trim(), 60)}", "Formes acceptées : satellite.exemple.fr, serveur:8443, https://rmt.exemple.fr.");
        }
    }

    private static void CheckNames(LinuxCheckContext context, LinuxRegistrationOptions options)
    {
        foreach (var (list, name) in new[] { (options.Enable, "enable"), (options.Disable, "disable") })
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (!Item().IsMatch(list[i]?.Trim() ?? string.Empty))
                {
                    context.Error("NTL-LSUB-109", PresetPath.Index($"{Root}.{name}", i), $"Nom « {ShortText.Cut(list[i], 60)} » impossible.");
                }
                else if (name == "enable" && options.Disable.Exists(d => string.Equals(d?.Trim(), list[i].Trim(), StringComparison.Ordinal)))
                {
                    context.Warn("NTL-LSUB-110", PresetPath.Index($"{Root}.{name}", i), $"« {list[i].Trim()} » est activé et désactivé : il reste activé.");
                }
            }
        }
    }

    /// <summary>Champs que le programme de l'éditeur ne connaît pas.</summary>
    private static void CheckUnused(LinuxCheckContext context, LinuxRegistrationOptions options, LinuxPublisher publisher)
    {
        if (LinuxRegistration.HasKey(options) && LinuxRegistration.HasAccount(options) && publisher == LinuxPublisher.RedHat)
        {
            context.Warn("NTL-LSUB-107", Root + ".account", "Clé d'activation et compte donnés : seule la clé sert.");
        }

        foreach (var (value, name, label, user) in new[]
        {
            (options.Organization, "organization", "Organisation", LinuxPublisher.RedHat), (options.Account, "account", "Compte", LinuxPublisher.RedHat),
            (options.Email, "email", "Adresse électronique", LinuxPublisher.Suse),
        })
        {
            if (user != publisher && !string.IsNullOrWhiteSpace(value))
            {
                context.Warn("NTL-LSUB-108", $"{Root}.{name}", $"{label} sans effet pour {LinuxRegistration.Name(publisher)}.");
            }
        }
    }

    private static void CheckRedHat(LinuxCheckContext context, LinuxRegistrationOptions options)
    {
        if (LinuxRegistration.HasKey(options) && string.IsNullOrWhiteSpace(options.Organization))
        {
            context.Error("NTL-LSUB-102", Root + ".organization", "Organisation manquante : une clé d'activation ne vaut que pour la sienne.");
        }

        if (string.IsNullOrWhiteSpace(options.ServerCertificate) && LinuxRegistration.Server(options.Server) is { } server
            && !server.Host.EndsWith(".redhat.com", StringComparison.OrdinalIgnoreCase))
        {
            context.Warn(
                "NTL-LSUB-111", Root + ".serverCertificate", "Sans son autorité de certification, le serveur sera sans doute refusé.",
                $"Satellite la donne à l'adresse https://{server.Host}/pub/katello-server-ca.crt.");
        }
    }

    private static void CheckMoment(LinuxCheckContext context, LinuxRegistrationOptions options, LinuxImageInfo image, LinuxPublisher publisher)
    {
        if (options.When == LinuxRegistrationTime.Install && image.HasRoot && image.Installer == LinuxInstaller.None)
        {
            context.Warn("NTL-LSUB-112", Root + ".when", "Enregistrement au premier démarrage : cette image n'a pas d'installeur.");
        }

        var packages = context.Options.Packages;
        if (publisher != LinuxPublisher.Ubuntu && image.HasRoot && packages.Install.Count + packages.InstallGroups.Count > 0 && context.Options.Repositories.Add.Count == 0)
        {
            context.Warn("NTL-LSUB-113", "linux.packages.install", $"Les dépôts de {LinuxRegistration.Name(publisher)} ne s'ouvrent qu'au premier démarrage, après ces paquets.",
                "Ajoutez un dépôt ou les fichiers des paquets, ou installez-les par un script du premier démarrage.");
        }
    }
}
