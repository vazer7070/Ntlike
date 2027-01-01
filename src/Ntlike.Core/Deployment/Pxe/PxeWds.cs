using System.Globalization;
using System.Text;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>iPXE servi par WDS, déduit du preset.</summary>
/// <param name="Options">Choix de <c>deployment.pxe.wds</c>.</param>
/// <param name="Title">Nom de l'entrée du menu qui enchaîne le script.</param>
public sealed record PxeWdsSettings(PxeWdsOptions Options, string Title)
{
    /// <summary>Adresse complète du script iPXE enchaîné ; null s'il est lu sur le serveur TFTP du preset, ou absent.</summary>
    public string? Script { get; init; }

    /// <summary>Script lu sur le serveur TFTP du preset, ou null.</summary>
    public string? ScriptFile { get; init; }

    /// <summary>Vrai si un script est enchaîné.</summary>
    public bool HasScript => Script is not null || ScriptFile is not null;

    /// <summary>Origine des programmes iPXE (dossier, archive ou adresse) ; null = ceux que FOG publie.</summary>
    public string? Source { get; init; }

    /// <summary>Adresse web du script à publier par IIS ; null s'il ne passe pas par le web.</summary>
    public string? WebUrl { get; init; }

    /// <summary>Dossier à publier : chemin du serveur, ou relatif au script.</summary>
    public string WebFolder { get; init; } = "web";

    /// <summary>Entrée démarrée sans choix : Windows à la place d'un script absent.</summary>
    internal PxeWdsEntry Start => Options.DefaultEntry == PxeWdsEntry.Script && !HasScript ? PxeWdsEntry.Windows : Options.DefaultEntry;

    /// <summary>Vrai si le menu peut démarrer Windows par WDS.</summary>
    public bool HasWindows => Start == PxeWdsEntry.Windows || (Options.WindowsEntry && Options.MenuSeconds is not null);

    internal static PxeWdsSettings FromPreset(Preset preset, PxeSettings settings)
    {
        var (options, fog) = (preset.Deployment.Pxe.Wds, preset.Deployment.Fog);
        var file = settings.BootFiles.Ipxe;
        var isWeb = file is not null && PxeSettings.IsHttpUrl(file);
        var isAddress = file?.Contains("://", StringComparison.Ordinal) == true;
        var linux = LinuxNetworkSettings.IsRequested(preset) ? LinuxNetworkSettings.FromPreset(preset, string.Empty, p => p) : null;
        return new PxeWdsSettings(options, isWeb || !fog.Enabled ? preset.Name : "FOG")
        {
            Script = isAddress ? file : null,
            ScriptFile = isAddress ? null : file?.Replace('\\', '/').TrimStart('/'),
            Source = Clean(options.BootFiles) ?? (fog.Enabled ? $"tftp://{settings.Server}" : null),
            WebUrl = linux is { Ssh: null } ? linux.Url : isWeb && linux is null ? file![..file!.LastIndexOf('/')] : null,

            // Un jeton ne vaut que sur l'ordinateur de construction.
            WebFolder = Clean(options.WebFolder) ?? (linux is null ? "web" : Clean(linux.Options.Folder) is { } folder && !folder.Contains('{', StringComparison.Ordinal) ? folder : linux.Name),
        };
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>Script du serveur WDS, et script qu'iPXE lit une fois démarré.</summary>
internal static class PxeWds
{
    /// <summary>Dossier, sous celui des images d'une architecture, et premier programme que WDS annonce toujours à chaque type de poste.</summary>
    private static readonly IReadOnlyDictionary<PxeClientKind, (string Architecture, string File)> Places = new Dictionary<PxeClientKind, (string, string)>
    {
        [PxeClientKind.Bios] = ("x86", "wdsnbp.com"),
        [PxeClientKind.UefiX86] = ("x86", "wdsmgfw.efi"),
        [PxeClientKind.UefiX64] = ("x64", "wdsmgfw.efi"),
        [PxeClientKind.UefiArm64] = ("arm64", "wdsmgfw.efi"),
    };

    /// <summary>Script Windows PowerShell 5.1 du serveur WDS.</summary>
    public static string ServerScript(PxeSettings settings, PxeWdsSettings wds)
    {
        var programs = new StringBuilder();
        foreach (var type in PxeClientType.All)
        {
            if (IpxePrograms.Clean(settings.BootFiles.For(type.Kind)) is not { } file)
            {
                continue;
            }

            var (architecture, name) = Places[type.Kind];
            programs.Append(CultureInfo.InvariantCulture, $"    @{{ Name = '{type.Name}'; Architecture = '{architecture}'; Place = 'Boot\\{architecture}\\{name}'; File = {ScriptText.PsQuote(file)}; Next = @({string.Join(", ", Next(file, architecture))}) }}\n");
        }

        return ScriptText.Crlf(ScriptText.Render("Pxe-WdsBoot.ps1", new Dictionary<string, string>
        {
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["IIS"] = ScriptText.PsBool(wds.Options.Iis),
            ["WEBURL"] = ScriptText.PsQuote(wds.WebUrl),
            ["WEBFOLDER"] = IsRooted(wds.WebFolder) ? ScriptText.PsQuote(wds.WebFolder) : $"Join-Path $PSScriptRoot {ScriptText.PsQuote(wds.WebFolder)}",
            ["PROGRAMS"] = programs.ToString().TrimEnd('\n'),
            ["WINDOWS"] = ScriptText.PsBool(wds.HasWindows),
        }));
    }

    /// <summary>
    /// Fichiers que lit un chargeur signé, et leurs places. Sous un autre nom que le sien, celui d'iPXE lit <c>ipxe.efi</c> à côté de lui. Celui d'une distribution
    /// garde les noms de sa suite, et la cherche à la racine s'il ne reconnaît pas les « \ » de WDS.
    /// </summary>
    private static IEnumerable<string> Next(string file, string architecture)
    {
        var next = IpxePrograms.Next(file).Select(f => (File: f, Name: f.Path[(f.Path.LastIndexOf('/') + 1)..])).ToList();
        var isIpxe = !next.Any(f => f.Name.StartsWith("grub", StringComparison.OrdinalIgnoreCase));
        foreach (var (item, name) in next)
        {
            var place = $@"Boot\{architecture}\{(isIpxe && !item.IsOptional ? "ipxe.efi" : name)}";
            yield return $"@{{ File = {ScriptText.PsQuote(item.Path)}; Places = @({ScriptText.PsQuote(place)}{(isIpxe ? string.Empty : ", " + ScriptText.PsQuote(name))}); Optional = {ScriptText.PsBool(item.IsOptional)} }}";
        }
    }

    /// <summary>Script qu'iPXE lit à la racine du serveur : il enchaîne le script du preset au lieu de redemander à WDS le programme qui l'a démarré.</summary>
    public static string Autoexec(PxeSettings settings, PxeWdsSettings wds)
    {
        var options = wds.Options;
        var text = new StringBuilder();
        void Line(string line) => text.Append(line).Append('\n');
        var start = wds.Start switch { PxeWdsEntry.Windows => "windows", PxeWdsEntry.Disk => "disk", _ => "script" };

        Line("#!ipxe");
        Line("# " + LinuxNetworkScript.Ascii(ScriptText.GeneratedHeader()));
        if (wds.HasScript)
        {
            Line("set ntl-script " + (wds.Script ?? $"tftp://{settings.ServerText}/{wds.ScriptFile}"));
        }

        // « dhcp » seul attend aussi IPv6 depuis iPXE 2, et s'en contente.
        Line("ifconf -c dhcp netX || ifconf -c dhcp || goto failed");
        Line("set ntl-wds ${next-server}");
        Line("isset ${proxydhcp/next-server} && set ntl-wds ${proxydhcp/next-server} ||");
        Line("isset ${pxebs/next-server} && set ntl-wds ${pxebs/next-server} ||");
        Line("set ntl-entry " + start);
        Line(":menu");
        if (options.MenuSeconds is { } seconds)
        {
            Line("menu NTLike");
            if (wds.HasScript)
            {
                Line("item script " + LinuxNetworkScript.Ascii(wds.Title));
            }

            if (wds.HasWindows)
            {
                Line("item windows Windows (WDS)");
            }

            if (options.DiskEntry || start == "disk")
            {
                Line("item disk Disque local");
            }

            Line($"choose --default {start}{(seconds > 0 ? $" --timeout {(seconds * 1000).ToString(CultureInfo.InvariantCulture)}" : string.Empty)} ntl-entry || goto disk");
        }

        Line("goto ${ntl-entry}");
        if (wds.HasScript)
        {
            Line(":script");
            if (wds.ScriptFile is not null)
            {
                Line("set next-server " + settings.ServerText);
            }

            Line("chain ${ntl-script} || goto failed");
            Line("exit");
        }

        if (wds.HasWindows)
        {
            AddWindows(Line, options.MenuSeconds is not null);
        }

        Line(":disk");
        Line("exit");
        Line(":failed");
        Line("echo NTLike : echec du demarrage");
        Line(options.MenuSeconds is null ? "prompt --timeout 30000 || exit 1" : "prompt --timeout 30000 && goto menu || exit 1");
        Line("exit 1");
        return text.ToString();
    }

    /// <summary>
    /// En BIOS, le premier programme d'origine de WDS reprend le poste. En UEFI, ceux de WDS refusent d'être lancés par iPXE 2 : le script du serveur écrit un menu
    /// de ses images, que wimboot démarre.
    /// </summary>
    private static void AddWindows(Action<string> line, bool hasMenu)
    {
        line(":windows");
        line("iseq ${platform} pcbios && goto bios ||");
        line("chain tftp://${ntl-wds}/Boot/NTLike/windows.ipxe || goto failed");
        line(hasMenu ? "goto menu" : "exit");

        // Ce programme lit le serveur et son propre nom dans les réponses DHCP qu'iPXE lui rend.
        const string program = @"boot\x86\wdsnbp.com";
        line(":bios");
        line("set netX/next-server ${ntl-wds}");
        line("set netX/filename " + program);
        foreach (var scope in new[] { "proxydhcp", "pxebs" })
        {
            line($"isset ${{{scope}/next-server}} && set {scope}/filename {program} ||");
        }

        line(@"chain tftp://${ntl-wds}/Boot\NTLike\wds\x86\wdsnbp.com || goto failed");
        line("exit");
    }

    private static bool IsRooted(string path) => path.StartsWith('\\') || path.StartsWith('/') || path is [_, ':', ..] || path.StartsWith('%');
}
