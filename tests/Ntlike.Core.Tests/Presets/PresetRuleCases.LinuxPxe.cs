using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles de <c>deployment.pxe.linux</c>.</summary>
internal sealed class LinuxPxeRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["PXE-121 serveur"] = Case("NTL-PXE-121", Warning, "url", (p, _) => p.Deployment.Pxe.ServerAddress = null),
        ["PXE-122 adresse"] = Case("NTL-PXE-122", Error, "url", (_, o) => o.Url = "ftp://srv/x"),
        ["PXE-123 partage"] = Case("NTL-PXE-123", Error, "nfsPath", (_, o) => o.NfsPath = "/images/x"),
        ["PXE-124 MAC"] = Case("NTL-PXE-124", Error, "machines[0].mac", (_, o) => o.Machines.Add(new() { Mac = "52:54" })),
        ["PXE-125 nom"] = Case("NTL-PXE-125", Error, "machines[0].name", (_, o) => o.Machines.Add(new() { Mac = "525400000001", Name = "poste 1" })),
        ["PXE-126 deux fois"] = Case("NTL-PXE-126", Warning, "machines[1].mac", (_, o) => o.Machines.AddRange([new() { Mac = "525400000001" }, new() { Mac = "52-54-00-00-00-01" }])),
        ["PXE-127 image d'origine"] = Case("NTL-PXE-127", Warning, null, (p, _) => p.Linux.Output.Iso.Enabled = false, LinuxSamples.UbuntuServer()),
        ["PXE-128 disque"] = Case("NTL-PXE-128", Warning, "", (_, _) => { }, new LinuxImageInfo { Kind = LinuxImageKind.Disk }),
        ["PXE-129 NFS"] = Case("NTL-PXE-129", Warning, "source", (_, o) => o.Source = LinuxNetworkSource.Nfs, LinuxSamples.AlmaLinux()),
        ["PXE-130 durée"] = Case("NTL-PXE-130", Error, "menuSeconds", (_, o) => o.MenuSeconds = -1),
        ["PXE-131 secrets servis"] = Case("NTL-PXE-131", Warning, "", (p, _) => p.Linux.Identity.Accounts.Add(new() { Name = "marie", Password = SecretValue.PromptAtBuild() })),
        ["PXE-131 Wi-Fi"] = Case("NTL-PXE-131", Warning, "", (p, _) => p.Linux.Network.Wifi.Add(new() { Ssid = "Atelier", Key = SecretValue.FromPlain("cle-du-wifi") })),
        ["PXE-131 partage"] = Case("NTL-PXE-131", Warning, "", (p, _) => p.Linux.Shares.Add(new() { Password = SecretValue.PromptAtBuild() })),
        ["PXE-131 script"] = Case("NTL-PXE-131", Warning, "", (p, _) => p.Linux.Scripts.Items.Add(new() { Moment = LinuxScriptMoment.FirstBoot, SecretArguments = SecretValue.PromptAtBuild() })),
        ["PXE-131 script de première session"] = Case("NTL-PXE-131", Warning, "", (p, _) => p.Linux.Scripts.Items.Add(new() { Moment = LinuxScriptMoment.FirstLogin, SecretArguments = SecretValue.PromptAtBuild() })),
        ["PXE-131 logiciel de l'installeur"] = Case("NTL-PXE-131", Warning, "", (p, _) => p.Linux.Software.Items.Add(new() { SecretArguments = SecretValue.PromptAtBuild() }), LinuxSamples.AlmaLinux()),
        ["PXE-131 proxy"] = Case("NTL-PXE-131", Warning, "", (p, _) => p.Linux.Network.Proxy.Url = "compte:secret@proxy:3128"),
    };

    private static RuleCase Case(string code, Core.Validation.IssueSeverity severity, string? path, Action<Preset, LinuxNetworkOptions> change, LinuxImageInfo? image = null) => new(
        code,
        severity,
        preset =>
        {
            preset.System = PresetSystem.Linux;
            preset.Deployment.Pxe.ServerAddress = "10.0.0.1";
            preset.Deployment.Pxe.Linux.Enabled = true;
            change(preset, preset.Deployment.Pxe.Linux);
        },
        path is null ? "linux.output.iso.enabled" : ("deployment.pxe.linux." + path).TrimEnd('.'),
        image is null ? null : new PresetValidationContext { LinuxImage = image });
}
