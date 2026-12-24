using System.Globalization;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Install;

/// <summary>
/// Réponses à donner à un installeur, quel que soit son format : les réglages d'une installation (la principale ou un
/// <see cref="LinuxInstallProfile"/>), réunis de toutes les sections du preset. Un <see cref="LinuxAnswerWriter"/> les écrit.
/// </summary>
public sealed class LinuxAnswers
{
    private readonly LinuxPlanContext _context;

    private LinuxAnswers(LinuxPlanContext context, LinuxMediaContent content, LinuxInstallProfile? profile, string id)
    {
        _context = context;
        Content = content;
        Id = id;
        var install = context.Options.Install;
        Install = profile is null ? install : Merge(install, profile);
        IsMain = profile is null;
        Title = profile is null || string.IsNullOrWhiteSpace(profile.Name) ? (install.Unattended ? "Installation automatique" : "Installation préparée") : profile.Name.Trim();
        Path = profile is null ? "linux.install" : $"linux.install.profiles[{install.Profiles.IndexOf(profile)}]";
        var identity = context.Options.Identity;
        OwnExtra = First(profile?.Extra);
        OwnHostName = First(profile?.HostName);
        HostName = LinuxAccounts.InstallerHostName(OwnHostName ?? identity.HostName);
        Account = IsAskedLater(context.Image, install) ? null : identity.Accounts.FirstOrDefault(LinuxAccounts.IsOrdinary);
        Storage = LinuxStorage.Of(Install, context.Image.Installer);
        Questions = install.Questions.Where(q => !string.IsNullOrWhiteSpace(q)).Select(q => q.Trim()).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Nom des fichiers et de l'entrée de menu (<c>auto</c>, <c>auto-2</c>).</summary>
    public string Id { get; }

    /// <summary>Titre dans le menu de démarrage.</summary>
    public string Title { get; }

    /// <summary>Première installation, celle que le menu choisit seul.</summary>
    public bool IsMain { get; }

    /// <summary>Chemin dans le preset, pour les problèmes.</summary>
    public string Path { get; }

    public LinuxImageInfo Image => _context.Image;

    public LinuxOptions Options => _context.Options;

    /// <summary>Réglages de cette installation, différences du profil comprises.</summary>
    public LinuxInstallOptions Install { get; }

    public LinuxStorage Storage { get; }

    /// <summary>Contenu que les modules demandent au support : noyau installé, paramètres.</summary>
    public LinuxMediaContent Content { get; }

    /// <summary>Nom que l'installeur peut écrire, ou null.</summary>
    public string? HostName { get; }

    /// <summary>Nom propre au profil, avec ses jetons ; null si l'installation prend celui du preset.</summary>
    public string? OwnHostName { get; }

    /// <summary>Lignes propres au profil ; null si l'installation prend celles de la principale.</summary>
    internal string? OwnExtra { get; }

    /// <summary>L'utilisateur crée son compte au premier démarrage : demandé, et l'image a un assistant pour le faire.</summary>
    internal static bool IsAskedLater(LinuxImageInfo? image, LinuxInstallOptions install) =>
        install.Oem && image?.Installer is not (LinuxInstaller.Subiquity or LinuxInstaller.DebianInstaller or LinuxInstaller.Archinstall);

    /// <summary>Compte créé par l'installeur ; null s'il n'y en a pas ou si l'utilisateur le crée au premier démarrage.</summary>
    public LinuxAccount? Account { get; }

    /// <summary>Écrans gardés.</summary>
    public IReadOnlyList<string> Questions { get; }

    /// <summary>Adresse du miroir, ou null.</summary>
    public string? Mirror => MirrorOf(Options);

    /// <summary>Miroirs de <c>linux.repositories</c> que le poste emploie, installeur compris ; aucun s'ils ne servent qu'à la construction.</summary>
    internal static (string? Mirror, string? Security) MachineMirrors(LinuxOptions options) =>
        options.Repositories.MirrorBuildOnly ? default : (First(options.Repositories.Mirror), First(options.Repositories.SecurityMirror));

    /// <summary>Adresse complète du proxy, ou null.</summary>
    public string? Proxy => ProxyOf(Options);

    internal static string? MirrorOf(LinuxOptions options) => First(options.Install.Mirror, MachineMirrors(options).Mirror);

    internal static string? ProxyOf(LinuxOptions options) =>
        First(options.Install.Proxy, options.Network.Proxy.Url) is { } url ? (url.Contains("://", StringComparison.Ordinal) ? url : "http://" + url) : null;

    /// <summary>Empreinte du mot de passe du compte ; null sans mot de passe.</summary>
    public string? AccountHash() => Account is null ? null : LinuxAccounts.PasswordHash(
        _context, Account.Password, LinuxAccounts.Purpose(Account.Name), string.Create(CultureInfo.InvariantCulture, $"linux.identity.accounts[{Options.Identity.Accounts.IndexOf(Account)}].password"));

    /// <summary>Empreinte du mot de passe de root ; null sans mot de passe.</summary>
    public string? RootHash() => LinuxAccounts.PasswordHash(_context, Options.Identity.RootPassword, LinuxAccounts.Purpose("root"), "linux.identity.rootPassword");

    /// <summary>Phrase de passe du disque ; vide si elle n'a pu être résolue, null si le disque n'est pas chiffré.</summary>
    public string? Passphrase() => Storage.IsEncrypted ? Secret(Install.DiskPassphrase, LinuxInstallModule.PassphrasePurpose, "linux.install.diskPassphrase") ?? string.Empty : null;

    /// <summary>Secret en clair, ou null avec une erreur du plan.</summary>
    public string? Secret(SecretValue? secret, string purpose, string path) => _context.Secret(secret, purpose, path);

    /// <summary>Signale un problème de cette installation.</summary>
    public void Warn(string code, string message, string property, string? detail = null) =>
        _context.Common.AddIssue(Validation.IssueSeverity.Warning, code, message, $"{Path}.{property}", detail);

    /// <summary>NTLike écrit les réponses d'une installation au moins : son compte est créé par l'installeur, ses étapes sont lancées à la fin.</summary>
    public static bool AreWritten(LinuxImageInfo image, LinuxOptions options) => CanWrite(image, options) && OwnFiles(options).Any(o => !o);

    /// <summary>NTLike écrit les réponses de toutes les installations : aucune n'emploie un fichier de l'utilisateur, qui ne lance pas les étapes.</summary>
    public static bool AreAllWritten(LinuxImageInfo image, LinuxOptions options) => CanWrite(image, options) && OwnFiles(options).All(o => !o);

    private static bool CanWrite(LinuxImageInfo image, LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        return options.Install.Enabled && LinuxAnswerWriter.For(image.Installer) is { IsAvailable: true };
    }

    /// <summary>Pour chaque installation, la principale d'abord : elle emploie un fichier de l'utilisateur.</summary>
    private static IEnumerable<bool> OwnFiles(LinuxOptions options) => options.Install.Profiles.Select(p => p.AnswerFile).Prepend(options.Install.AnswerFile).Select(f => !string.IsNullOrEmpty(f));

    /// <summary>Installations du preset : la principale, puis les profils.</summary>
    public static IReadOnlyList<LinuxAnswers> All(LinuxPlanContext context, LinuxMediaContent content)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(content);
        return
        [
            new LinuxAnswers(context, content, null, "auto"),
            .. context.Options.Install.Profiles.Select((p, i) => new LinuxAnswers(context, content, p, string.Create(CultureInfo.InvariantCulture, $"auto-{i + 2}"))),
        ];
    }

    private static string? First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    internal static LinuxInstallOptions Merge(LinuxInstallOptions install, LinuxInstallProfile profile)
    {
        var merged = install.Copy();
        merged.Variant = First(profile.Variant, install.Variant);
        merged.Layout = profile.Layout ?? install.Layout;
        merged.Disk = First(profile.Disk, install.Disk) ?? string.Empty;
        merged.FileSystem = First(profile.FileSystem, install.FileSystem) ?? string.Empty;
        merged.Partitions = profile.Partitions.Count > 0 ? profile.Partitions : install.Partitions;
        merged.End = profile.End ?? install.End;
        merged.AnswerFile = profile.AnswerFile;
        merged.Extra = First(profile.Extra, install.Extra);
        return merged;
    }
}
