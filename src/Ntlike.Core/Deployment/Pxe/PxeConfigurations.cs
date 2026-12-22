using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>
/// Configurations de démarrage réseau : ISC dhcpd, Kea DHCPv4, dnsmasq en proxyDHCP. Elles donnent à chaque type de poste son
/// fichier, puis à iPXE son script. Un iPXE de BIOS reçoit le fichier BIOS : le script de FOG emploie des commandes absentes
/// des ROM iPXE courantes, et les fichiers BIOS de FOG chargent ce script d'eux-mêmes.
/// </summary>
public static class PxeConfigurations
{
    private const string BiosClass = "PXEClient:Arch:00000";

    private static readonly JsonSerializerOptions KeaJson = new() { WriteIndented = true, IndentSize = 4, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Instructions ISC à inclure (<c>include</c>) dans <c>dhcpd.conf</c>, au niveau global ou dans un bloc <c>subnet</c> : la
    /// place de l'inclusion choisit les étendues.
    /// </summary>
    public static string IscInclude(PxeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var text = new StringBuilder();
        AppendIsc(text, settings, string.Empty);
        return text.ToString();
    }

    /// <summary>Fichier <c>dhcpd.conf</c> complet, ou null sans étendue ni plage d'adresses.</summary>
    public static string? IscConfiguration(PxeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings is not { Network: { } network, Range: { } range })
        {
            return null;
        }

        var text = new StringBuilder();
        text.Append("authoritative;\ndefault-lease-time 21600;\nmax-lease-time 43200;\n\n");
        text.Append($"subnet {network.Network} netmask {network.Mask} {{\n");
        text.Append($"    range {range.Start} {range.End};\n");
        if (range.Gateway is { } gateway)
        {
            text.Append($"    option routers {gateway};\n");
        }

        if (range.DnsServers.Count > 0)
        {
            text.Append($"    option domain-name-servers {string.Join(", ", range.DnsServers)};\n");
        }

        text.Append('\n');
        AppendIsc(text, settings, "    ");
        return text.Append("}\n").ToString();
    }

    /// <summary>Tableau <c>client-classes</c> de Kea DHCPv4 (JSON), à inclure par <c>&lt;?include "…"?&gt;</c>.</summary>
    public static string KeaClientClasses(PxeSettings settings) => KeaClasses(settings).ToJsonString(KeaJson).ReplaceLineEndings("\n") + "\n";

    /// <summary>Fichier <c>kea-dhcp4.conf</c> complet, ou null sans étendue ni plage d'adresses.</summary>
    /// <param name="settings">Paramètres.</param>
    /// <param name="interfaces">Cartes réseau écoutées ; toutes par défaut.</param>
    public static string? KeaConfiguration(PxeSettings settings, params string[] interfaces)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings is not { Network: { } network, Range: { } range })
        {
            return null;
        }

        var options = new JsonArray();
        if (range.Gateway is { } gateway)
        {
            options.Add(Option("routers", gateway.ToString()));
        }

        if (range.DnsServers.Count > 0)
        {
            options.Add(Option("domain-name-servers", string.Join(", ", range.DnsServers)));
        }

        var root = new JsonObject
        {
            ["Dhcp4"] = new JsonObject
            {
                ["interfaces-config"] = new JsonObject { ["interfaces"] = Array(interfaces is { Length: > 0 } ? interfaces : ["*"]) },
                ["lease-database"] = new JsonObject { ["type"] = "memfile", ["lfc-interval"] = 3600 },
                ["valid-lifetime"] = 21600,
                ["max-valid-lifetime"] = 43200,
                ["client-classes"] = KeaClasses(settings),
                ["subnet4"] = new JsonArray(new JsonObject
                {
                    ["id"] = 1,
                    ["subnet"] = $"{network.Network}/{ScriptText.Int(network.PrefixLength)}",
                    ["pools"] = new JsonArray(new JsonObject { ["pool"] = $"{range.Start} - {range.End}" }),
                    ["option-data"] = options,
                }),
            },
        };
        return root.ToJsonString(KeaJson).ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>
    /// Fichier dnsmasq en proxyDHCP, sans DNS ni TFTP : le serveur DHCP du réseau garde les adresses. Les étiquettes
    /// <c>pxe-service</c> décident pour les postes UEFI, <c>dhcp-boot</c> pour le BIOS et iPXE.
    /// </summary>
    public static string DnsmasqProxy(PxeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var server = settings.ServerText;
        var files = settings.BootFiles;
        var types = PxeClientType.All.Where(t => files.For(t.Kind) is not null).ToList();
        var text = new StringBuilder();
        text.Append("port=0\nlog-dhcp\ndhcp-no-override\n");
        text.Append($"dhcp-range={settings.NetworkText},proxy,{settings.Network?.Mask.ToString() ?? settings.Mask}\n");
        text.Append("dhcp-userclass=set:ipxe,iPXE\n");
        foreach (var type in types)
        {
            foreach (var architecture in type.Architectures)
            {
                text.Append($"dhcp-match=set:{type.Tag},option:client-arch,{ScriptText.Int(architecture)}\n");
            }
        }

        // iPXE n'a aucune entrée de menu : avec une entrée, dnsmasq le renverrait sur le port 4011 avec le fichier du firmware.
        var http = settings.HttpBootUrl is null ? [] : types.Where(t => t.HttpArchitecture is not null).ToList();
        text.Append("pxe-prompt=\"PXE\",1\n");
        foreach (var type in types)
        {
            foreach (var architecture in type.Architectures)
            {
                text.Append($"pxe-service=tag:!ipxe,{ScriptText.Int(architecture)},\"PXE\",{Dnsmasq(files.For(type.Kind)!)},{server}\n");
            }
        }

        if (files.Ipxe is { } ipxe)
        {
            text.Append($"dhcp-boot=tag:ipxe,tag:!bios,{Dnsmasq(ipxe)},,{server}\n");
        }

        foreach (var type in types)
        {
            var ipxeTag = type.Kind == PxeClientKind.Bios ? string.Empty : "tag:!ipxe,";
            text.Append($"dhcp-boot=tag:{type.Tag},{ipxeTag}{Dnsmasq(files.For(type.Kind)!)},,{server}\n");
        }

        if (http.Count > 0)
        {
            text.Append("dhcp-pxe-vendor=PXEClient,HTTPClient\n");
            foreach (var type in http)
            {
                text.Append($"dhcp-match=set:http-{type.Tag},option:client-arch,{ScriptText.Int(type.HttpArchitecture!.Value)}\n");
                text.Append($"dhcp-option-force=tag:http-{type.Tag},option:vendor-class,HTTPClient\n");
                text.Append($"dhcp-boot=tag:http-{type.Tag},{Dnsmasq(HttpUrl(settings, type))}\n");
            }
        }

        return text.ToString();
    }

    /// <summary>Adresse http du fichier de démarrage d'un type de poste.</summary>
    internal static string HttpUrl(PxeSettings settings, PxeClientType type) =>
        settings.HttpBootUrl + settings.BootFiles.For(type.Kind)!.Replace('\\', '/').TrimStart('/');

    private static void AppendIsc(StringBuilder text, PxeSettings settings, string indent)
    {
        var files = settings.BootFiles;
        var branches = new List<(string Condition, string File, bool Http)>();
        if (files.Ipxe is { } ipxe)
        {
            branches.Add(("exists user-class and option user-class = \"iPXE\" and not (exists vendor-class-identifier and "
                + $"substring(option vendor-class-identifier, 0, 20) = \"{BiosClass}\")", ipxe, false));
        }

        foreach (var type in PxeClientType.All.Where(t => files.For(t.Kind) is not null))
        {
            var tests = type.Architectures.Select(a => $"substring(option vendor-class-identifier, 0, 20) = \"{PxeClientType.VendorClass(a)}\"");
            branches.Add((string.Join("\n" + indent + "    or ", tests), files.For(type.Kind)!, false));
            if (settings.HttpBootUrl is not null && type.HttpArchitecture is { } http)
            {
                branches.Add(($"substring(option vendor-class-identifier, 0, 21) = \"{PxeClientType.VendorClass(http, http: true)}\"", HttpUrl(settings, type), true));
            }
        }

        for (var i = 0; i < branches.Count; i++)
        {
            var (condition, file, http) = branches[i];
            text.Append($"{indent}{(i == 0 ? "if" : "elsif")} {condition} {{\n");
            if (http)
            {
                text.Append($"{indent}    option vendor-class-identifier \"HTTPClient\";\n");
            }
            else
            {
                text.Append($"{indent}    next-server {settings.ServerText};\n");
            }

            text.Append($"{indent}    filename \"{file.Replace("\\", "\\\\", StringComparison.Ordinal)}\";\n{indent}}}\n");
        }
    }

    private static JsonArray KeaClasses(PxeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var files = settings.BootFiles;
        var classes = new JsonArray();
        void Add(string name, string test, string file, bool http = false)
        {
            var entry = new JsonObject { ["name"] = name, ["test"] = test };
            if (http)
            {
                entry["option-data"] = new JsonArray(Option("vendor-class-identifier", "HTTPClient"));
            }
            else
            {
                entry["next-server"] = settings.ServerText;
                entry["option-data"] = new JsonArray(Option("tftp-server-name", settings.ServerText));
            }

            entry["boot-file-name"] = file;
            classes.Add(entry);
        }

        const string ipxeTest = "option[77].hex == 'iPXE' and not (substring(option[60].hex,0,20) == '" + BiosClass + "')";
        var notIpxe = string.Empty;
        if (files.Ipxe is { } ipxe)
        {
            Add("ntlike-ipxe", ipxeTest, ipxe);
            notIpxe = "not member('ntlike-ipxe') and ";
        }

        foreach (var type in PxeClientType.All.Where(t => files.For(t.Kind) is not null))
        {
            var tests = string.Join(" or ", type.Architectures.Select(a => $"substring(option[60].hex,0,20) == '{PxeClientType.VendorClass(a)}'"));
            Add("ntlike-" + type.Tag, notIpxe + (type.Architectures.Count > 1 ? $"({tests})" : tests), files.For(type.Kind)!);
            if (settings.HttpBootUrl is not null && type.HttpArchitecture is { } http)
            {
                Add("ntlike-http-" + type.Tag, $"substring(option[60].hex,0,21) == '{PxeClientType.VendorClass(http, http: true)}'", HttpUrl(settings, type), http: true);
            }
        }

        return classes;
    }

    private static JsonObject Option(string name, string data) => new() { ["name"] = name, ["data"] = data };

    private static JsonArray Array(IEnumerable<string> values) => new(values.Select(v => (JsonNode)v).ToArray());

    /// <summary>Valeur dnsmasq : entre guillemets si elle contient un séparateur.</summary>
    private static string Dnsmasq(string value) =>
        value.IndexOfAny([',', ' ', '#', '\\']) < 0 ? value : "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"";
}
