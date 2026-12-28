using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.Core.Linux.Registration;

/// <summary>Enregistrement écrit dans les réponses de l'installeur, quand l'installation a besoin des dépôts de l'éditeur.</summary>
/// <remarks>La clé est alors sur le support : ailleurs, l'étape du poste suffit. Elle trouve ensuite le poste déjà enregistré et règle ce qui est activé.</remarks>
internal static class LinuxRegistrationAnswers
{
    /// <summary>Ce que l'utilisateur a pu écrire lui-même dans les lignes ajoutées.</summary>
    private static readonly string[] Own = ["rhsm ", "suse_register", "registrationCode", "registrationUrl"];

    /// <summary>L'installeur enregistre le poste : une image sans paquets, ou des mises à jour voulues, sans autre dépôt.</summary>
    public static bool AreNeeded(LinuxImageInfo? image, LinuxOptions options, LinuxInstallOptions install)
    {
        if (image is null || LinuxRegistration.Of(image) is not { } publisher || !install.Enabled || !string.IsNullOrEmpty(install.AnswerFile) || install.Offline == true || LinuxAnswers.MirrorOf(options) is not null
            || Own.Any(o => install.Extra?.Contains(o, StringComparison.Ordinal) == true) || !CanWrite(image, options.Registration)
            || LinuxRemovalRequest.Of(options, image.Family, image.Distribution, image.Architecture).Names(LinuxRegistration.Package(publisher)))
        {
            return false;
        }

        var hasPackages = image.Installer == LinuxInstaller.Anaconda ? KickstartWriter.HasRepository(image) : !AgamaWriter.IsOnline(image);
        return !hasPackages || (install.Updates == true && !options.Repositories.Add.Any(r => r is { Enabled: true, BuildOnly: false }));
    }

    /// <summary>Une des installations du preset au moins.</summary>
    public static bool AreNeeded(LinuxImageInfo? image, LinuxOptions options) =>
        options.Install.Profiles.Select(p => LinuxAnswers.Merge(options.Install, p)).Prepend(options.Install).Any(i => AreNeeded(image, options, i));

    /// <summary>« rhsm » du kickstart ; Anaconda prend lui-même l'autorité d'un serveur Satellite.</summary>
    public static void AddTo(KickstartText text, LinuxAnswers answers)
    {
        if (!AreNeeded(answers.Image, answers.Options, answers.Install))
        {
            return;
        }

        var options = answers.Options.Registration;
        text.Title("Abonnement");
        text.Line(
        [
            "rhsm", KickstartText.Option("organization", options.Organization),
            .. (Key(answers) ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => KickstartText.Option("activation-key", k)),
            KickstartText.Option("server-hostname", LinuxRegistration.Server(options.Server)?.Host), KickstartText.Option("proxy", answers.Proxy),
        ]);
    }

    /// <summary>Enregistrement du produit, pour Agama.</summary>
    public static void AddTo(JsonObject product, LinuxAnswers answers)
    {
        foreach (var (name, value) in Suse(answers, "registrationCode", "registrationEmail", "registrationUrl"))
        {
            product[name] = value;
        }
    }

    /// <summary>Section « suse_register » d'AutoYaST ; null si l'installeur n'enregistre pas le poste.</summary>
    /// <param name="answers">Installation.</param>
    /// <param name="profile">Espace de noms du profil.</param>
    /// <param name="config">Espace de noms des types.</param>
    /// <param name="modules">Modules dont le produit a besoin (<c>Basesystem</c>) : depuis SUSE Linux Enterprise 15, le produit seul n'a pas de paquets, et AutoYaST n'en ajoute aucun.</param>
    public static XElement? Section(LinuxAnswers answers, XNamespace profile, XNamespace config, IReadOnlyList<string> modules)
    {
        var values = Suse(answers, "reg_code", "email", "reg_server").ToList();
        if (values.Count == 0)
        {
            return null;
        }

        var version = answers.Image.Version ?? string.Empty;
        var addons = PreseedWriter.Major(answers.Image) >= 15 && version.Length > 0 ? modules : [];
        return new XElement(
            profile + "suse_register", Flag("do_registration", true), Flag("install_updates", answers.Install.Updates == true), values.Select(v => new XElement(profile + v.Name, v.Value)),
            addons.Count == 0 ? null : new XElement(profile + "addons", new XAttribute(config + "type", "list"), addons.Select(m => new XElement(
                profile + "addon", new XAttribute(config + "type", "map"), new XElement(profile + "name", "sle-module-" + m.ToLowerInvariant()), new XElement(profile + "version", version),
                new XElement(profile + "arch", RpmMediaPool.Architecture(answers.Image))))));

        XElement Flag(string name, bool value) => new(profile + name, new XAttribute(config + "type", "boolean"), value ? "true" : "false");
    }

    private static IEnumerable<(string Name, string Value)> Suse(LinuxAnswers answers, string code, string email, string server)
    {
        if (!AreNeeded(answers.Image, answers.Options, answers.Install))
        {
            yield break;
        }

        var options = answers.Options.Registration;
        if (LinuxRegistration.HasKey(options) && Key(answers) is { Length: > 0 } key)
        {
            yield return (code, key);
        }

        if (options.Email?.Trim() is { Length: > 0 } address)
        {
            yield return (email, address);
        }

        if (options.Server?.Trim() is { Length: > 0 } url)
        {
            yield return (server, url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url);
        }
    }

    /// <summary>L'installeur de RHEL veut une clé d'activation et son organisation ; celui de SUSE, un code ou un serveur RMT.</summary>
    private static bool CanWrite(LinuxImageInfo image, LinuxRegistrationOptions options) => image.Installer switch
    {
        LinuxInstaller.Anaconda => image.Distribution == "rhel" && LinuxRegistration.HasKey(options) && !string.IsNullOrWhiteSpace(options.Organization),
        LinuxInstaller.Agama or LinuxInstaller.Yast => LinuxRegistration.Of(image) == LinuxPublisher.Suse && LinuxRegistration.IsRequested(image, options),
        _ => false,
    };

    private static string? Key(LinuxAnswers answers) => answers.Secret(answers.Options.Registration.Key, LinuxRegistrationModule.KeyPurpose, "linux.registration.key")?.ReplaceLineEndings(string.Empty).Trim();
}
