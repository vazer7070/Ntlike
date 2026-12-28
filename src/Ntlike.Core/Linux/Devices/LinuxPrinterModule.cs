using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Imprimantes (<c>linux.printers</c>).</summary>
/// <remarks>
/// Une imprimante dont le pilote est connu entre dans l'image sans être jointe. Une imprimante automatique est interrogée au démarrage par une
/// unité à part, jusqu'à sa réponse : les étapes du premier démarrage retiendraient l'écran de connexion.
/// </remarks>
public sealed partial class LinuxPrinterModule : LinuxModule
{
    private const string Root = "linux.printers";

    public override string Section => "printers";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LinuxModules.Count(options.Printers.Count, "imprimante", "imprimantes");
    }

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SecretPath().Match(path) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < options.Printers.Count
            ? Purpose(options.Printers[index])
            : null;
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var printers = context.Options.Printers;
        for (var i = 0; i < printers.Count; i++)
        {
            var printer = printers[i];
            var path = PresetPath.Index(Root, i);
            var name = printer.Name.Trim();
            if (NameProblem(name) is { } problem)
            {
                context.Error("NTL-LDEV-101", path + ".name", name.Length == 0 ? "Nom de l'imprimante manquant." : $"Nom d'imprimante « {ShortText.Cut(name, 40)} » : {problem}.");
            }
            else if (printers.Take(i).Any(p => string.Equals(p.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            {
                context.Error("NTL-LDEV-102", path + ".name", $"Deux imprimantes nommées « {ShortText.Cut(name, 40)} ».", "CUPS ne distingue pas les majuscules des minuscules.");
            }

            CheckAddress(context, printer, path);
            CheckSignIn(context, printer, path);
            if (HasPpd(printer) && !string.IsNullOrWhiteSpace(printer.Model))
            {
                context.Warn("NTL-LDEV-106", path + ".model", "Le fichier .ppd l'emporte sur le modèle.");
            }

            for (var j = 0; j < printer.Options.Count; j++)
            {
                if (!Option().IsMatch(printer.Options[j].Trim()))
                {
                    context.Error("NTL-LDEV-107", PresetPath.Index(path + ".options", j), $"Option « {ShortText.Cut(printer.Options[j], 40)} » : NOM=VALEUR attendu.");
                }
            }

            foreach (var (names, list) in new[] { (printer.Allow, "allow"), (printer.Deny, "deny") })
            {
                for (var j = 0; j < names.Count; j++)
                {
                    if (names[j].Trim().TrimStart('@').Length == 0 || names[j].Any(c => char.IsControl(c) || c is ',' or '"' or '\''))
                    {
                        context.Error("NTL-LDEV-108", PresetPath.Index($"{path}.{list}", j), $"Utilisateur ou groupe impossible : « {ShortText.Cut(names[j], 40)} »");
                    }
                }
            }

            if (printer.Allow.Count > 0 && printer.Deny.Count > 0)
            {
                context.Warn("NTL-LDEV-109", path + ".deny", "Refus sans effet : la liste des autorisés décide.");
            }
        }

        CheckSystem(context, printers);
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var printers = context.Options.Printers.Select((printer, i) => (Printer: printer, Index: i, Uri: LinuxPrinterAddress.Complete(printer.Address, IsAutomatic(printer))))
            .Where(p => p.Uri is not null && p.Printer.Name.Trim().Length > 0 && !LinuxPrinterAddress.HasPassword(p.Printer.Address)).ToList();
        if (printers.Count == 0)
        {
            yield break;
        }

        yield return new LinuxStep
        {
            Name = "printers-packages",
            Title = "Paquets d'impression",
            Phase = PlanPhase.EnableFeatures,
            Stage = LinuxStage.Install,
            Body = "ntl_printers_packages \"$@\"",
            Arguments = Packages(printers.Select(p => (p.Printer, p.Uri!))).Distinct(StringComparer.Ordinal).ToList(),
            NeedsNetwork = true,
            IsLongRunning = true,
        };

        var now = new StringBuilder();
        var later = new StringBuilder();
        var inputs = new List<LinuxInput>();
        var secrets = new Dictionary<string, string>();
        foreach (var (printer, index, uri) in printers)
        {
            var arguments = Arguments(context, printer, index, uri!, inputs, secrets);
            if (IsAutomatic(printer))
            {
                later.Append("ntl_printer_later ").AppendJoin(' ', arguments.Select(LinuxShell.Quote)).Append('\n');
            }
            else
            {
                now.Append("ntl_printer ").AppendJoin(' ', arguments.Select(LinuxShell.Quote)).Append('\n');
            }
        }

        var body = new StringBuilder();
        if (now.Length > 0)
        {
            body.Append("ntl_printers_begin\n").Append(now).Append("ntl_printers_stop\n");
        }

        if (printers.Any(p => p.Printer.Shared))
        {
            body.Append("ntl_printers_share\n");
        }

        body.Append("ntl_printers_enable");
        if (later.Length > 0)
        {
            body.Append('\n').Append(later).Append("ntl_printers_later");
        }

        yield return new LinuxStep
        {
            Name = "printers",
            Title = "Imprimantes",
            Stage = LinuxStage.Deployment,
            Body = body.ToString(),
            Lines = printers.Select(p => $"{p.Printer.Name.Trim()} : {p.Uri}{(IsAutomatic(p.Printer) ? " (au premier démarrage)" : string.Empty)}").ToList(),
            Inputs = inputs,
            Secrets = secrets,
        };
    }

    /// <summary>L'imprimante donne elle-même son pilote (IPP Everywhere, AirPrint).</summary>
    public static bool IsAutomatic(LinuxPrinterOptions printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        return !HasPpd(printer) && (string.IsNullOrWhiteSpace(printer.Model) || printer.Model.Trim() == "everywhere");
    }

    private static bool HasPpd(LinuxPrinterOptions printer) => !string.IsNullOrWhiteSpace(printer.PpdFile);

    private static string Purpose(LinuxPrinterOptions printer) => $"Mot de passe de « {printer.Account?.Trim()} » pour l'imprimante {printer.Name.Trim()}";

    private static string? NameProblem(string name) =>
        name.Length == 0 ? "nom vide"
        : name.Any(char.IsWhiteSpace) ? "espace interdit"
        : name.FirstOrDefault(c => char.IsControl(c) || c is '/' or '#' or '?' or '\'' or '"' or '\\') is not '\0' and var bad ? $"« {bad} » interdit"
        : name[0] is '-' or '@' ? $"« {name[0]} » interdit au début"
        : Encoding.UTF8.GetByteCount(name) > 127 ? "127 caractères au plus"
        : null;

    private static void CheckAddress(LinuxCheckContext context, LinuxPrinterOptions printer, string path)
    {
        path += ".address";
        if (LinuxPrinterAddress.HasPassword(printer.Address))
        {
            context.Error("NTL-LDEV-104", path, "Mot de passe écrit dans l'adresse : il serait visible.", "Le compte et son mot de passe ont leurs champs.");
            return;
        }

        if (LinuxPrinterAddress.Complete(printer.Address, IsAutomatic(printer)) is not { } uri)
        {
            context.Error(
                "NTL-LDEV-103", path, string.IsNullOrWhiteSpace(printer.Address) ? "Adresse de l'imprimante manquante." : $"Adresse impossible : {ShortText.Cut(printer.Address.Trim(), 60)}",
                @"Formes attendues : 192.168.1.20, ipp://serveur/printers/hall, socket://192.168.1.20:9100, lpd://serveur/file, \\serveur\imprimante.");
            return;
        }

        var scheme = LinuxPrinterAddress.Scheme(uri)!;
        if (!LinuxPrinterAddress.KnownSchemes.Contains(scheme))
        {
            context.Warn("NTL-LDEV-105", path, $"Protocole « {ShortText.Cut(scheme, 30)} » inconnu de CUPS seul.", "Il faut le programme qui l'ajoute dans /usr/lib/cups/backend.");
        }
        else if (IsAutomatic(printer) && !LinuxPrinterAddress.IsAutomatic(uri))
        {
            context.Error("NTL-LDEV-110", path, $"Pas de pilote automatique en {scheme}.", "Choisissez un modèle, un fichier .ppd, ou raw pour un serveur qui convertit lui-même.");
        }
    }

    private static void CheckSignIn(LinuxCheckContext context, LinuxPrinterOptions printer, string path)
    {
        if (printer.SignIn == LinuxPrinterSignIn.Account)
        {
            if (string.IsNullOrWhiteSpace(printer.Account) || printer.Account.Any(char.IsControl))
            {
                context.Error("NTL-LDEV-111", path + ".account", "Compte de l'imprimante manquant.");
            }

            if (LinuxPrinterAddress.Complete(printer.Address, IsAutomatic(printer)) is { } uri && LinuxPrinterAddress.Scheme(uri) is not ("smb" or "ipp" or "ipps" or "http" or "https"))
            {
                context.Warn("NTL-LDEV-112", path + ".signIn", "Compte sans effet avec ce protocole.");
            }
        }
        else if (printer.SignIn == LinuxPrinterSignIn.Kerberos && !context.Options.Domain.HasKerberos)
        {
            context.Warn("NTL-LDEV-113", path + ".signIn", "Ticket Kerberos demandé sans jonction à un domaine.");
        }
    }

    private static void CheckSystem(LinuxCheckContext context, List<LinuxPrinterOptions> printers)
    {
        if (printers.FindLastIndex(p => p.IsDefault) is var last && printers.FindIndex(p => p.IsDefault) != last)
        {
            context.Warn("NTL-LDEV-114", PresetPath.Index(Root, last) + ".isDefault", "Plusieurs imprimantes par défaut : la dernière l'emporte.");
        }

        if (printers.Count > 0 && context.Options.Settings.Apply.Any(id => id.Split('=')[0].EndsWith(".no-printing", StringComparison.Ordinal)))
        {
            context.Warn("NTL-LDEV-115", Root, "Imprimantes sans effet : un réglage arrête le service d'impression.");
        }

        // Fedora, Red Hat et openSUSE installent un pare-feu actif, qui n'ouvre pas ce port ; une racine seule n'en a pas.
        var firewall = context.Options.Security.Firewall;
        var isClosed = firewall.Enabled is { } enabled ? enabled && firewall.BlockIncoming : context.Image is { Family: LinuxFamily.RedHat or LinuxFamily.Suse, Kind: not LinuxImageKind.RootFileSystem };
        if (printers.FindIndex(p => p.Shared) is var shared and >= 0 && isClosed && !firewall.Rules.Any(r => r is { Direction: LinuxFirewallDirection.Incoming, Block: false } && !LinuxSecurityModule.IsWithoutPort(r.Protocol) && r.Port.Trim() is "631" or "ipp" or "cups" or "CUPS" or ""))
        {
            context.Warn("NTL-LDEV-116", PresetPath.Index(Root, shared) + ".shared", "Partage sans effet : le pare-feu ferme le port 631.");
        }
    }

    private static IEnumerable<string> Packages(IEnumerable<(LinuxPrinterOptions Printer, string Uri)> printers)
    {
        foreach (var (printer, uri) in printers)
        {
            var scheme = LinuxPrinterAddress.Scheme(uri);
            if (scheme == "smb")
            {
                yield return "smb";
                if (printer.SignIn == LinuxPrinterSignIn.Kerberos)
                {
                    yield return "kerberos";
                }
            }

            if (scheme is "dnssd" or "mdns" || printer.Shared || uri.Contains(".local", StringComparison.OrdinalIgnoreCase))
            {
                yield return "mdns";
            }

            foreach (var package in printer.Packages.Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                yield return "package=" + package;
            }
        }
    }

    private static List<string> Arguments(LinuxPlanContext context, LinuxPrinterOptions printer, int index, string uri, List<LinuxInput> inputs, Dictionary<string, string> secrets)
    {
        var path = PresetPath.Index(Root, index);
        var arguments = new List<string> { "name=" + printer.Name.Trim(), "uri=" + uri };
        if (HasPpd(printer))
        {
            var file = context.HostPath(printer.PpdFile!.Trim());
            if (HostInputs.IsMissing(context.Common, file))
            {
                context.Common.AddIssue(IssueSeverity.Error, "NTL-LDEV-001", $"Introuvable : {file}", path + ".ppdFile");
            }

            var input = new LinuxInput(FormattableString.Invariant($"printer-{index + 1}.ppd"), file);
            inputs.Add(input);
            arguments.Add("ppd=" + input.Name);
        }
        else
        {
            arguments.Add("model=" + (IsAutomatic(printer) ? "everywhere" : printer.Model!.Trim()));
        }

        foreach (var (key, value) in new[] { ("location", printer.Location), ("description", printer.Description), ("paper", printer.PaperSize) })
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                arguments.Add($"{key}={value.Trim().ReplaceLineEndings(" ")}");
            }
        }

        if (printer.TwoSided != LinuxPrinterSides.Unchanged)
        {
            arguments.Add("sides=" + printer.TwoSided switch { LinuxPrinterSides.OneSided => "one", LinuxPrinterSides.LongEdge => "long", _ => "short" });
        }

        if (printer.Color is { } color)
        {
            arguments.Add(color ? "color=1" : "color=0");
        }

        arguments.AddRange(Values("option", printer.Options));
        arguments.AddRange(Values("allow", printer.Allow));
        arguments.AddRange(printer.Allow.Count == 0 ? Values("deny", printer.Deny) : []);
        if (printer.IsDefault)
        {
            arguments.Add("default=1");
        }

        if (printer.Shared)
        {
            arguments.Add("shared=1");
        }

        switch (printer.SignIn)
        {
            case LinuxPrinterSignIn.Ask:
                arguments.Add("auth=username,password");
                break;
            case LinuxPrinterSignIn.Kerberos:
                arguments.Add("auth=negotiate");
                break;
            case LinuxPrinterSignIn.Account when !string.IsNullOrWhiteSpace(printer.Account):
                var variable = FormattableString.Invariant($"PRINTER_{index + 1}");
                secrets[variable] = context.Secret(printer.Password, Purpose(printer), path + ".password") ?? string.Empty;
                arguments.Add("account=" + printer.Account.Trim());
                arguments.Add("secret=" + variable);
                break;
        }

        return arguments;
    }

    private static IEnumerable<string> Values(string key, IEnumerable<string> values) => values.Select(v => v.Trim()).Where(v => v.Length > 0).Select(v => $"{key}={v}");

    [GeneratedRegex(@"^linux\.printers\[(\d+)\]\.password$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretPath();

    [GeneratedRegex(@"^[A-Za-z0-9_.*-]+=[^\r\n]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Option();
}
