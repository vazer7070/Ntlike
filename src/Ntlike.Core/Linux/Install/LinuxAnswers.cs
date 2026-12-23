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
        HostName = LinuxAccounts.InstallerHostName(string.IsNullOrWhiteSpace(profile?.HostName) ? identity.HostName : profile.HostName);
        Account = install.Oem ? null : identity.Accounts.FirstOrDefault(LinuxAccounts.IsOrdinary);
        Storage = LinuxStorage.Of(Install);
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

    /// <summary>Compte créé par l'installeur ; null s'il n'y en a pas ou si l'utilisateur le crée au premier démarrage.</summary>
    public LinuxAccount? Account { get; }

    /// <summary>Écrans gardés.</summary>
    public IReadOnlyList<string> Questions { get; }

    /// <summary>Adresse du miroir, ou null.</summary>
    public string? Mirror => MirrorOf(Options);

    /// <summary>Adresse complète du proxy, ou null.</summary>
    public string? Proxy => ProxyOf(Options);

    internal static string? MirrorOf(LinuxOptions options) => First(options.Install.Mirror, options.Repositories.MirrorBuildOnly ? null : options.Repositories.Mirror);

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

    /// <summary>NTLike écrit les réponses de l'installeur de cette image.</summary>
    public static bool AreWritten(LinuxImageInfo image, LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        return options.Install is { Enabled: true, AnswerFile: null or "" } && LinuxAnswerWriter.For(image.Installer) is { IsAvailable: true };
    }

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
