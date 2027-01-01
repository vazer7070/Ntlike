using Ntlike.Core.Presets;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>deployment.pxe.wds</c>.</summary>
internal sealed class PxeWdsRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["PXE-132 aucun script"] = Case("NTL-PXE-132", Warning, "ipxeBootFile", (p, _) => p.Deployment.Pxe.IpxeBootFile = string.Empty),
        ["PXE-133 origine"] = Case("NTL-PXE-133", Error, "wds.bootFiles", (_, o) => o.BootFiles = "ftp://srv/ipxe"),
        ["PXE-134 durée"] = Case("NTL-PXE-134", Error, "wds.menuSeconds", (_, o) => o.MenuSeconds = -1),
        ["PXE-135 rien à publier"] = Case("NTL-PXE-135", Warning, "wds.iis", (_, o) => (o.Iis, o.WindowsEntry) = (true, false)),
        ["PXE-136 fichiers envoyés"] = Case("NTL-PXE-136", Warning, "wds.iis", (p, o) =>
        {
            (o.Iis, o.WindowsEntry) = (true, false);
            p.System = PresetSystem.Linux;
            p.Deployment.Pxe.Linux.Enabled = true;
            p.Deployment.Fog.Ssh = new() { Enabled = true, UserName = "ntlike", KeyFile = "cle", HostKeyFingerprint = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU" };
        }),
        ["PXE-137 dossier"] = Case("NTL-PXE-137", Error, "wds.webFolder", (_, o) => o.WebFolder = @"D:\Web?"),
        ["PXE-138 https"] = Case("NTL-PXE-138", Warning, "wds.iis", (p, o) =>
        {
            o.Iis = true;
            p.Deployment.Pxe.IpxeBootFile = "https://wds.contoso.local/linux/boot.ipxe";
        }),
        ["PXE-139 aucun programme"] = Case("NTL-PXE-139", Warning, "biosBootFile", (p, _) =>
            (p.Deployment.Pxe.BiosBootFile, p.Deployment.Pxe.UefiX64BootFile, p.Deployment.Pxe.UefiArm64BootFile) = (string.Empty, string.Empty, string.Empty)),
    };

    private static RuleCase Case(string code, Core.Validation.IssueSeverity severity, string path, Action<Preset, PxeWdsOptions> change) => new(
        code,
        severity,
        preset =>
        {
            preset.Deployment.Pxe.Enabled = true;
            preset.Deployment.Pxe.DhcpServers = DhcpServerKinds.Wds;
            preset.Deployment.Pxe.ServerAddress = "192.168.1.10";
            change(preset, preset.Deployment.Pxe.Wds);
        },
        "deployment.pxe." + path);
}
