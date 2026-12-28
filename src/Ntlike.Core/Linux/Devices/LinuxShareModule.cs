using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Partages réseau (<c>linux.shares</c>).</summary>
/// <remarks>Les lignes de <c>/etc/fstab</c> sont refaites à la fin de l'installation : les installeurs réécrivent ce fichier.</remarks>
public sealed partial class LinuxShareModule : LinuxModule
{
    private const string Root = "linux.shares";

    public override string Section => "shares";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LinuxModules.Count(options.Shares.Count, "partage", "partages");
    }

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SecretPath().Match(path) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < options.Shares.Count
            ? Purpose(options.Shares[index])
            : null;
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < context.Options.Shares.Count; i++)
        {
            var share = context.Options.Shares[i];
            var path = PresetPath.Index(Root, i);
            if (LinuxShareSource.Parse(share.Source) is not { } source || (source.Kind == LinuxShareKind.Other && share.Opening == LinuxShareOpening.Folder))
            {
                context.Error(
                    "NTL-LDEV-121", path + ".source", string.IsNullOrWhiteSpace(share.Source) ? "Adresse du partage manquante." : $"Partage impossible : {ShortText.Cut(LinuxShareSource.Shown(share.Source), 60)}",
                    "Formes attendues : //serveur/partage (SMB), serveur:/chemin (NFS).");
                continue;
            }

            if (source.HasPassword)
            {
                context.Error("NTL-LDEV-132", path + ".source", "Mot de passe écrit dans l'adresse : il serait visible.", "Le compte et son mot de passe ont leurs champs.");
            }

            if (share.Opening == LinuxShareOpening.Bookmark)
            {
                if (context.Options.Desktop.Environment is null && context.Image?.Edition == "server")
                {
                    context.Warn("NTL-LDEV-129", path + ".opening", "Signet sans effet : cette image n'a pas de bureau.");
                }

                continue;
            }

            CheckFolder(context, LinuxShareMount.Folder(share, source), folders, path);
            CheckSignIn(context, share, source, path);
            if (share.Options?.Any(c => char.IsControl(c)) == true)
            {
                context.Error("NTL-LDEV-126", path + ".options", "Options de montage sur plusieurs lignes.");
            }
            else if (LinuxShareMount.Split(share.Options).Any(o => o.Split('=') is ["pass" or "password" or "password2", _, ..]))
            {
                context.Warn("NTL-LDEV-135", path + ".options", "Mot de passe lisible par tous dans /etc/fstab.");
            }

            if (share.Group?.Trim() is { Length: > 0 } group)
            {
                if (group.Any(c => char.IsControl(c) || c is ',' or ':'))
                {
                    context.Error("NTL-LDEV-127", path + ".group", $"Nom de groupe impossible : « {ShortText.Cut(group, 40)} »");
                }
                else if (!LinuxShareMount.HasGroup(share, source))
                {
                    context.Warn("NTL-LDEV-134", path + ".group", "Groupe sans effet : le serveur décide des accès.");
                }
            }

            if (share.Version?.Trim() is { Length: > 0 } version && !Version().IsMatch(version))
            {
                context.Error("NTL-LDEV-128", path + ".version", $"Version du protocole impossible : « {ShortText.Cut(version, 20)} »");
            }
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var shares = context.Options.Shares.Select((share, i) => (Share: share, Index: i, Source: LinuxShareSource.Parse(share.Source)))
            .Where(s => s.Source is not null).ToList();

        // La session d'essai écrit son fstab à chaque démarrage.
        if (shares.Count == 0 || context.Target.Kind != LinuxTargetKind.Installed)
        {
            yield break;
        }

        yield return new LinuxStep
        {
            Name = "shares-packages",
            Title = "Paquets des partages",
            Phase = PlanPhase.EnableFeatures,
            Stage = LinuxStage.Install,
            Body = "ntl_shares_packages \"$@\"",
            Arguments = shares.SelectMany(s => Packages(s.Share, s.Source!)).Distinct(StringComparer.Ordinal).ToList(),
            NeedsNetwork = true,
            IsLongRunning = true,
        };

        var mounts = shares.Where(s => s.Share.Opening == LinuxShareOpening.Folder && s.Source!.Kind != LinuxShareKind.Other)
            .Select(s => (s.Share, s.Index, Source: s.Source!, Folder: LinuxShareMount.Folder(s.Share, s.Source!))).ToList();
        var body = new List<string>();
        var secrets = new Dictionary<string, string>();
        foreach (var (share, index, source, folder) in mounts.Where(m => m.Source.Kind == LinuxShareKind.Smb && LinuxShareMount.SignIn(m.Share, m.Source) == LinuxShareSignIn.Account))
        {
            var variable = FormattableString.Invariant($"SHARE_{index + 1}");
            var password = context.Secret(share.Password, Purpose(share), PresetPath.Index(Root, index) + ".password") ?? string.Empty;
            if (password.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                context.Common.AddIssue(IssueSeverity.Error, "NTL-LDEV-002", $"Mot de passe du partage {folder} sur plusieurs lignes.", PresetPath.Index(Root, index) + ".password");
                password = string.Empty;
            }

            secrets[variable] = password;
            var (user, domain) = Account(LinuxShareMount.Account(share, source));
            body.Add($"ntl_share_account {LinuxShell.Quote(LinuxShareMount.AccountFile(folder))} {LinuxShell.Quote(user)} {LinuxShell.Quote(domain)} {variable}");
        }

        var lines = mounts.Select(m => Line(m.Share, m.Source, m.Folder)).ToList();
        if (mounts.Count > 0)
        {
            lines.Add("ntl_shares_end");
        }

        body.AddRange(lines);
        var bookmarks = shares.Where(s => s.Share.Opening == LinuxShareOpening.Bookmark).ToList();
        body.AddRange(bookmarks.Select(s => $"ntl_share_bookmark {LinuxShell.Quote(s.Source!.Address)} {LinuxShell.Quote(Label(s.Share, s.Source))}"));
        yield return new LinuxStep
        {
            Name = "shares",
            Title = "Partages réseau",
            Stage = LinuxStage.Domain,
            Body = string.Join('\n', body),
            Lines = [.. mounts.Select(m => $"{m.Folder} : {m.Source.Device}"), .. bookmarks.Select(s => $"{Label(s.Share, s.Source!)} : {s.Source!.Address}")],
            Secrets = secrets,
        };

        if (mounts.Count == 0)
        {
            yield break;
        }

        foreach (var moment in LinuxIdentityModule.Moments(context).Where(m => m != LinuxMoment.Image))
        {
            yield return new LinuxStep
            {
                Name = "shares-mounts",
                Title = "Partages réseau",
                Phase = PlanPhase.PostSetup,
                Moment = moment,
                Stage = LinuxStage.Domain,
                Body = string.Join('\n', lines),
                Lines = mounts.Select(m => m.Folder).ToList(),
            };
        }

        if (mounts.Any(m => m.Share.SignIn == LinuxShareSignIn.Kerberos))
        {
            yield return new LinuxStep
            {
                Name = "shares-computer",
                Title = "Compte de l'ordinateur pour les partages",
                Phase = PlanPhase.PostSetup,
                Moment = LinuxMoment.FirstBoot,
                Stage = LinuxStage.Domain,
                Body = "ntl_share_computer " + LinuxShareMount.Computer,
                Lines = mounts.Where(m => m.Share.SignIn == LinuxShareSignIn.Kerberos).Select(m => m.Folder).ToList(),
                ContinueOnError = true,
            };
        }
    }

    private static string Line(LinuxShareOptions share, LinuxShareSource source, string folder) =>
        $"ntl_share {(source.Kind == LinuxShareKind.Smb ? "cifs" : "nfs")} {LinuxShell.Quote(source.Device)} {LinuxShell.Quote(folder)} {LinuxShell.Quote(string.Join(',', LinuxShareMount.Options(share, source)))}";

    private static string Label(LinuxShareOptions share, LinuxShareSource source) => share.Name?.Trim() is { Length: > 0 } name ? name.ReplaceLineEndings(" ") : source.Name;

    private static string Purpose(LinuxShareOptions share) =>
        $"Mot de passe de « {(LinuxShareSource.Parse(share.Source) is { } source ? LinuxShareMount.Account(share, source) : share.Account?.Trim())} » pour {LinuxShareSource.Shown(share.Source)}";

    private static IEnumerable<string> Packages(LinuxShareOptions share, LinuxShareSource source)
    {
        if (share.Opening == LinuxShareOpening.Bookmark)
        {
            yield return source.Kind switch { LinuxShareKind.Smb => "files-smb", LinuxShareKind.Nfs => "files-nfs", _ => source.Address.StartsWith("smb:", StringComparison.Ordinal) ? "files-smb" : "files" };
        }
        else if (source.Kind != LinuxShareKind.Other)
        {
            yield return source.Kind == LinuxShareKind.Smb ? "smb" : "nfs";
            if (share.SignIn == LinuxShareSignIn.Kerberos)
            {
                yield return "kerberos";
            }
        }
    }

    /// <summary>Compte et domaine : <c>EXEMPLE\alice</c> ; un nom complet (<c>alice@exemple.local</c>) reste entier.</summary>
    internal static (string User, string Domain) Account(string? account)
    {
        var text = account?.Trim() ?? string.Empty;
        return text.IndexOfAny(['\\', '/']) is var slash and > 0 ? (text[(slash + 1)..], text[..slash]) : (text, string.Empty);
    }

    private static void CheckFolder(LinuxCheckContext context, string folder, HashSet<string> folders, string path)
    {
        path += ".folder";
        if (LinuxPath.Problem(folder) is { } problem)
        {
            context.Error("NTL-LDEV-122", path, $"Dossier « {ShortText.Cut(folder, 50)} » : {problem}.");
        }
        else if (LinuxEssentialPaths.Contains(folder))
        {
            context.Warn("NTL-LDEV-123", path, $"Le partage cacherait un dossier du système : {ShortText.Cut(folder, 50)}");
        }
        else if (!folders.Add(folder))
        {
            context.Error("NTL-LDEV-124", path, $"Deux partages dans le même dossier : {ShortText.Cut(folder, 50)}");
        }
    }

    private static void CheckSignIn(LinuxCheckContext context, LinuxShareOptions share, LinuxShareSource source, string path)
    {
        if (source.User is not null)
        {
            if (source.Kind == LinuxShareKind.Nfs || share.SignIn == LinuxShareSignIn.Kerberos)
            {
                context.Warn("NTL-LDEV-125", path + ".source", "Compte de l'adresse sans effet pour ce partage.");
            }
            else if (LinuxShareMount.Account(share, source) != source.User)
            {
                context.Error("NTL-LDEV-133", path + ".source", "Un autre compte est écrit dans l'adresse.");
            }
        }

        if (LinuxShareMount.SignIn(share, source) == LinuxShareSignIn.Account)
        {
            if (source.Kind == LinuxShareKind.Nfs)
            {
                context.Warn("NTL-LDEV-125", path + ".signIn", "Compte sans effet : NFS ne connaît que l'adresse du poste ou un ticket Kerberos.");
            }
            else if (LinuxShareMount.Account(share, source) is not { Length: > 0 } account || account.Any(char.IsControl))
            {
                context.Error("NTL-LDEV-130", path + ".account", "Compte du partage manquant.");
            }
        }
        else if (share.SignIn == LinuxShareSignIn.Kerberos && !context.Options.Domain.HasKerberos)
        {
            context.Warn("NTL-LDEV-131", path + ".signIn", "Ticket Kerberos demandé sans jonction à un domaine.");
        }
    }

    [GeneratedRegex(@"^linux\.shares\[(\d+)\]\.password$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretPath();

    [GeneratedRegex(@"^(default|[1-4](\.[0-9]){0,2}|3\.02)$", RegexOptions.CultureInvariant)]
    private static partial Regex Version();
}
