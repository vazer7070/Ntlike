using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Files;

/// <summary>
/// Fichiers copiés, écrits, modifiés, liés et retirés. Les retraits viennent en dernier : rien de ce que fait le reste du plan ne les défait.
/// Ce qui est à la fois retiré et ajouté est remplacé.
/// </summary>
public sealed partial class LinuxFileModule : LinuxModule
{
    public override string Section => "files";

    [GeneratedRegex("^([0-7]{1,4}|[ugoa]*([-+=][rwxXst]*|[-+=][ugo])+(,[ugoa]*([-+=][rwxXst]*|[-+=][ugo])+)*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Mode();

    [GeneratedRegex("^([A-Za-z0-9_][A-Za-z0-9_.@-]*\\$?)?(:[A-Za-z0-9_][A-Za-z0-9_.@-]*\\$?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Owner();

    /// <summary>Droits que « chmod » accepte : octal (<c>0640</c>) ou lettres (<c>u+rwX,o-w</c>).</summary>
    public static bool IsMode(string? mode) => !string.IsNullOrEmpty(mode) && Mode().IsMatch(mode);

    /// <summary>Propriétaire et groupe, par nom ou par numéro : <c>root:root</c>, <c>1000:1000</c>, <c>www-data</c>, <c>:mail</c>.</summary>
    public static bool IsOwner(string? owner) => !string.IsNullOrEmpty(owner) && Owner().IsMatch(owner);

    /// <summary>Chemin où arrive une copie : un chemin terminé par « / » est le dossier qui reçoit la source.</summary>
    public static string Destination(LinuxFileCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return copy.Path is ['/', _, ..] && copy.Path.EndsWith('/') ? copy.Path + SourceName(copy) : copy.Path;
    }

    private static string SourceName(LinuxFileCopy copy)
    {
        var source = copy.Source.Replace('\\', '/').TrimEnd('/');
        return source[(source.LastIndexOf('/') + 1)..];
    }

    public override IEnumerable<string> Describe(LinuxOptions options) =>
    [
        .. LinuxModules.Count(options.Files.Remove.Count(l => !LinuxPathRules.IsKeep(l)), "chemin retiré", "chemins retirés"),
        .. LinuxModules.Count(options.Files.Write.Count + options.Files.Copy.Count, "élément ajouté", "éléments ajoutés"),
        .. LinuxModules.Count(options.Files.Edit.Count, "texte remplacé", "textes remplacés"),
        .. LinuxModules.Count(options.Files.Links.Count, "lien créé", "liens créés"),
        .. LinuxModules.Count(options.Files.Permissions.Count, "changement de droits", "changements de droits"),
    ];

    public override void Check(LinuxCheckContext context)
    {
        var options = context.Options.Files;
        CheckRemovals(context, options.Remove);
        for (var i = 0; i < options.Write.Count; i++)
        {
            var (file, path) = (options.Write[i], PresetPath.Index("linux.files.write", i));
            CheckTarget(context, file.Path, path + ".path");
            if (file.Path.Length > 1 && file.Path.EndsWith('/'))
            {
                context.Error("NTL-LFIC-101", path + ".path", $"Chemin « {file.Path} » : nom de fichier absent.");
            }

            CheckMode(context, file.Mode, path + ".mode");
            CheckOwner(context, file.Owner, path + ".owner");
        }

        for (var i = 0; i < options.Copy.Count; i++)
        {
            var (copy, path) = (options.Copy[i], PresetPath.Index("linux.files.copy", i));
            if (string.IsNullOrWhiteSpace(copy.Source))
            {
                context.Error("NTL-LFIC-106", path + ".source", "Fichier à copier non indiqué.");
            }

            if (copy.Path != "/")
            {
                CheckTarget(context, copy.Path, path + ".path");
            }

            if (copy.Mode is not null)
            {
                CheckMode(context, copy.Mode, path + ".mode");
            }

            CheckOwner(context, copy.Owner, path + ".owner");
        }

        CheckDuplicates(context, options);
        for (var i = 0; i < options.Edit.Count; i++)
        {
            var (edit, path) = (options.Edit[i], PresetPath.Index("linux.files.edit", i));
            CheckTarget(context, edit.Path, path + ".path");
            if (string.IsNullOrEmpty(edit.Find))
            {
                context.Error("NTL-LFIC-108", path + ".find", "Texte recherché non indiqué.");
            }
            else if (edit.Regex && LinuxTextPattern.Problem(edit.Find) is { } problem)
            {
                context.Error("NTL-LFIC-109", path + ".find", $"Expression régulière incorrecte : {problem}.");
            }
        }

        for (var i = 0; i < options.Links.Count; i++)
        {
            var (link, path) = (options.Links[i], PresetPath.Index("linux.files.links", i));
            CheckTarget(context, link.Path, path + ".path");
            if (string.IsNullOrEmpty(link.Target) || link.Target.AsSpan().ContainsAny('\0', '\n') || LinuxPathRules.Bare(link.Target) == LinuxPathRules.Bare(link.Path))
            {
                context.Error("NTL-LFIC-110", path + ".target", $"Destination du lien « {link.Path} » incorrecte.");
            }
        }

        for (var i = 0; i < options.Permissions.Count; i++)
        {
            var (permission, path) = (options.Permissions[i], PresetPath.Index("linux.files.permissions", i));
            CheckTarget(context, permission.Path, path + ".path");
            if (permission is { Mode: null, FolderMode: null, Owner: null })
            {
                context.Warn("NTL-LFIC-111", path, $"Ni droits ni propriétaire pour « {permission.Path} ».");
            }

            CheckMode(context, permission.Mode ?? "0", path + ".mode");
            CheckMode(context, permission.FolderMode ?? "0", path + ".folderMode");
            CheckOwner(context, permission.Owner ?? "root", path + ".owner");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var options = context.Options.Files;
        var (replaced, removed) = SplitRemovals(options);
        var body = new List<string>();
        var inputs = new List<LinuxInput>();
        body.AddRange(replaced.Select(r => Call("ntl_files_replace", [.. r])));

        for (var i = 0; i < options.Copy.Count; i++)
        {
            var copy = options.Copy[i];
            var source = context.HostPath(copy.Source);
            if (context.IsFirstTarget && HostInputs.IsMissing(context.Common, source))
            {
                context.Common.AddIssue(IssueSeverity.Error, "NTL-LFIC-001", $"Introuvable : {source}", PresetPath.Index("linux.files.copy", i) + ".source");
            }

            var name = string.Create(CultureInfo.InvariantCulture, $"file-{i + 1}");
            inputs.Add(new LinuxInput(name, source));
            body.Add(Call("ntl_file_copy", name, Destination(copy), copy.Mode, copy.Owner, SourceName(copy)));
        }

        body.AddRange(options.Write.Select(f => Call(f.Append ? "ntl_file_append" : "ntl_file_write", f.Path, f.Mode, f.Owner, f.Content)));
        body.AddRange(options.Edit.Select(e => Call("ntl_file_edit", e.Path, LinuxTextPattern.IsMultiline(e) ? "whole" : "line", LinuxTextPattern.Find(e), LinuxTextPattern.Replace(e))));
        body.AddRange(options.Links.Select(l => Call("ntl_file_link", LinuxPathRules.Bare(l.Path), l.Target)));
        body.AddRange(options.Permissions.Select(p => Call("ntl_file_permissions", [p.Path, p.Mode, FolderMode(p), p.Owner, .. p.Recursive ? new[] { "recursive" } : []])));
        if (body.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "files",
                Title = "Fichiers",
                Phase = PlanPhase.Files,
                Stage = LinuxStage.Files,
                Lines =
                [
                    .. replaced.Select(r => "Vider " + r[0]),
                    .. options.Copy.Select(c => $"Copier {c.Source} vers {Destination(c)}"),
                    .. options.Write.Select(f => (f.Append ? "Compléter " : "Écrire ") + f.Path),
                    .. options.Edit.Select(e => "Modifier " + e.Path),
                    .. options.Links.Select(l => $"Lier {l.Path} à {l.Target}"),
                    .. options.Permissions.Select(p => $"Droits de {p.Path} : {string.Join(' ', new[] { p.Mode, p.Owner }.Where(v => v is not null))}"),
                ],
                Body = string.Join('\n', body),
                Inputs = inputs,
            };
        }

        if (removed.Any(l => !LinuxPathRules.IsKeep(l)))
        {
            yield return new LinuxStep
            {
                Name = "files-remove",
                Title = options.Remove.Count == 1 ? "Retrait d'un chemin" : "Retrait de fichiers",
                Phase = PlanPhase.Files,
                Stage = LinuxStage.LastRemovals,
                Lines = options.Remove,
                Body = "ntl_files_remove \"$@\"",
                Arguments = removed,
            };
        }
    }

    /// <summary>
    /// Destinations vidées avant les ajouts (dossier retiré puis copié : remplacé), et retraits de la fin, où ce qui a été ajouté est gardé.
    /// </summary>
    private static (List<List<string>> Before, List<string> Last) SplitRemovals(LinuxFileOptions options)
    {
        var added = options.Copy.Where(c => c.Path != "/").Select(Destination).Concat(options.Write.Where(f => !f.Append).Select(f => f.Path)).Concat(options.Links.Select(l => l.Path))
            .Select(LinuxPathRules.Bare).Distinct(StringComparer.Ordinal).ToList();
        var all = new LinuxPathRules(options.Remove);
        var before = new List<List<string>>();
        foreach (var path in added)
        {
            if (all.Evaluate(path) is { State: LinuxPathState.Removed or LinuxPathState.Partial, Line: var line } && !LinuxPathRules.IsKeep(options.Remove[line]) && new LinuxPathRules([options.Remove[line]]).Evaluate(path).State == LinuxPathState.Removed)
            {
                before.Add([path, .. options.Remove.Skip(line + 1).Where(l => LinuxPathRules.IsKeep(l) && LinuxPathRules.Bare(l).StartsWith(path + "/", StringComparison.Ordinal))]);
            }
        }

        var kept = added.Concat(options.Write.Where(f => f.Append).Select(f => LinuxPathRules.Bare(f.Path))).Distinct(StringComparer.Ordinal).ToList();
        var last = new List<string>();
        foreach (var line in options.Remove)
        {
            last.Add(line);
            if (!LinuxPathRules.IsKeep(line))
            {
                var rules = new LinuxPathRules([line]);
                last.AddRange(kept.Where(p => rules.Evaluate(p).State == LinuxPathState.Removed).Select(p => "!" + p));
            }
        }

        return (before, last);
    }

    /// <summary>Droits des dossiers : ceux demandés, sinon ceux des fichiers, avec le droit d'entrer là où il y a celui de lire.</summary>
    private static string? FolderMode(LinuxFilePermission permission)
    {
        if (permission.FolderMode is not null || permission.Mode is null || !permission.Recursive || !permission.Mode.All(char.IsAsciiDigit))
        {
            return permission.FolderMode ?? permission.Mode;
        }

        var mode = Convert.ToInt32(permission.Mode, 8);
        return Convert.ToString(mode | ((mode & 0x124) >> 2), 8).PadLeft(4, '0');
    }

    private static string Call(string function, params IReadOnlyList<string?> arguments) =>
        function + string.Concat(arguments.Select(a => " " + LinuxShell.Quote(a?.Replace("\r\n", "\n", StringComparison.Ordinal))));

    private static void CheckRemovals(LinuxCheckContext context, List<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var path = PresetPath.Index("linux.files.remove", i);
            var bare = LinuxPathRules.IsKeep(lines[i]) ? lines[i][1..] : lines[i];
            if (LinuxPath.Problem(bare) is { } problem)
            {
                context.Error("NTL-LFIC-101", path, $"Chemin « {bare} » : {problem}.");
            }
            else if (LinuxEssentialPaths.Hit(lines, i) is { } essential)
            {
                context.Warn("NTL-LFIC-102", path, $"Retrait d'un élément essentiel : {essential}", "Le système installé risque de ne plus démarrer ou de ne plus se mettre à jour.");
            }
            else if (LinuxPathRules.IsKeep(lines[i]) && !lines.Take(i).Any(l => !LinuxPathRules.IsKeep(l) && (LinuxPathRules.HasWildcards(l) || LinuxPathRules.HasWildcards(bare) || new LinuxPathRules([l]).Evaluate(LinuxPathRules.Bare(bare)).State == LinuxPathState.Removed)))
            {
                context.Warn("NTL-LFIC-103", path, $"« {lines[i]} » est sans effet.", "Une ligne « ! » garde ce que retirent les lignes placées avant elle.");
            }
        }
    }

    private static void CheckTarget(LinuxCheckContext context, string? value, string path)
    {
        if (LinuxPath.Problem(value) is { } problem)
        {
            context.Error("NTL-LFIC-101", path, $"Chemin « {value} » : {problem}.");
        }
        else if (value!.Split('/')[1] is "proc" or "sys" or "dev" or "run")
        {
            context.Warn("NTL-LFIC-107", path, $"« {value} » disparaîtra au démarrage.", "/proc, /sys, /dev et /run sont en mémoire.");
        }
    }

    private static void CheckMode(LinuxCheckContext context, string mode, string path)
    {
        if (!IsMode(mode))
        {
            context.Error("NTL-LFIC-104", path, $"Droits « {mode} » incorrects.", "Octal (0644) ou lettres (u+rwX,o-w).");
        }
    }

    private static void CheckOwner(LinuxCheckContext context, string owner, string path)
    {
        if (!IsOwner(owner))
        {
            context.Error("NTL-LFIC-105", path, $"Propriétaire « {owner} » incorrect.", "Utilisateur et groupe, par nom ou par numéro (root:root).");
        }
    }

    private static void CheckDuplicates(LinuxCheckContext context, LinuxFileOptions options)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        var items = options.Copy.Select((c, i) => (Path: Destination(c), Property: PresetPath.Index("linux.files.copy", i)))
            .Concat(options.Write.Select((f, i) => (f.Path, Property: PresetPath.Index("linux.files.write", i), f.Append)).Where(f => !f.Append).Select(f => (f.Path, f.Property)))
            .Concat(options.Links.Select((l, i) => (l.Path, Property: PresetPath.Index("linux.files.links", i))));
        foreach (var (item, property) in items.Where(i => i.Path is not ("" or "/")))
        {
            if (!known.Add(LinuxPathRules.Bare(item)))
            {
                context.Warn("NTL-LFIC-112", property + ".path", $"« {item} » est ajouté plusieurs fois.");
            }
        }
    }
}
