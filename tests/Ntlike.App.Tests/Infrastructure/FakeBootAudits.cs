using Ntlike.App.Services.SecureBoot;
using Ntlike.Core.Imaging;
using Ntlike.Core.SecureBoot;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Contrôles de supports préparés d'avance.</summary>
public sealed class FakeBootAudits : IBootAudits
{
    public Dictionary<string, BootAudit> Audits { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Calls { get; } = [];

    public Exception? FailNext { get; set; }

    public Task<BootAudit> ReadAsync(string source, IReadOnlyList<string> certificates, string? revocations, CancellationToken cancellationToken = default)
    {
        Calls.Add(string.Join(" ", new[] { source }.Concat(certificates).Append(revocations).Where(t => !string.IsNullOrEmpty(t))));
        if (FailNext is { } failure)
        {
            FailNext = null;
            return Task.FromException<BootAudit>(failure);
        }

        return Task.FromResult(Audits.TryGetValue(source, out var audit) ? audit : new BootAudit { Source = source, Families = FirmwareTrust.Families });
    }

    /// <summary>ISO de Windows 11 : 2011 au démarrage, les fichiers de 2023 dans ses images.</summary>
    public static BootAudit WindowsIso(string source) => Audit(
        source,
        ("bootmgr.efi", "", [Old("bootmgr.efi")], false),
        ("efisys.bin", "efisys.bin · efi/boot", [Old("bootx64.efi")], true),
        ("bootx64.efi", "efi/boot", [Old("bootx64.efi")], true),
        ("boot", "boot.wim #1-2 · Windows/Boot/EFI", [Old("bootmgfw.efi"), Old("bootmgr.efi")], false),
        ("boot", "boot.wim #1-2 · Windows/Boot/EFI_EX", [New("bootmgfw_EX.efi"), New("bootmgr_EX.efi")], false),
        ("install", "install.wim #1-11 · Windows/Boot/EFI", [Old("bootmgfw.efi"), Old("bootmgr.efi")], false),
        ("install", "install.wim #1-11 · Windows/Boot/EFI_EX", [New("bootmgfw_EX.efi"), New("bootmgr_EX.efi")], false));

    /// <summary>Serveur PXE de FOG : iPXE non signé, et shim signé par Microsoft.</summary>
    public static BootAudit PxeServer(string source) => Audit(
        source,
        ("snponly", "", [File("snponly.efi")], true),
        ("shim", "secureboot", [File("shimx64.efi", BootAuthority.MicrosoftUefiCa2011, BootAuthority.MicrosoftUefiCa2023)], true));

    public static BootAudit Audit(string source, params (string Key, string Place, BootFile[] Files, bool IsEntry)[] rows) => new()
    {
        Source = source,
        Families = FirmwareTrust.Families,
        Rows = [.. rows.Select(r => new BootAuditRow { Place = r.Place, Files = r.Files, IsEntry = r.IsEntry, Results = [.. FirmwareTrust.Families.Select(f => f.Check(r.Files[0]))] })],
    };

    public static BootFile Old(string name) => File(name, BootAuthority.WindowsPca2011) with { SecurityVersion = new SecurityVersion(5, 0), Version = new Version(10, 0, 26100, 1) };

    public static BootFile New(string name) => File(name, BootAuthority.WindowsUefiCa2023) with { SecurityVersion = new SecurityVersion(7, 0), Version = new Version(10, 0, 26100, 1) };

    public static BootFile File(string name, params BootAuthority[] authorities) => new()
    {
        Path = name,
        Size = 2_500_000,
        IsEfi = true,
        Architecture = ImageArchitecture.Amd64,
        Hash = string.Concat(Enumerable.Repeat("5F0A1C77", 8)),
        Signatures = [.. authorities.Select(a => new BootSignature { Authority = a, Chain = [] })],
    };

    /// <summary>Ordinateur qui accepte 2011 et 2023, bloqué par son micrologiciel.</summary>
    public static ComputerSecureBoot Computer() => new()
    {
        Enabled = true,
        Read = true,
        Firmware = "N3HET89W (1.61), 14/08/2026",
        Trusted = [new() { Name = "Microsoft Windows Production PCA 2011", Id = "E8E95F0733A55E8B" }, new() { Name = "Windows UEFI CA 2023", Id = "076F1FEA90AC2915" }],
        KeyExchange = [new() { Name = "Microsoft Corporation KEK CA 2011", Id = "A1117F516A32CEFC" }],
        PlatformKey = [new() { Name = "Lenovo Ltd. PK CA 2012", Id = "00" }],
        RevokedFiles = 431,
        BootManager = "Windows Production PCA 2011",
        Status = "InProgress",
        Confidence = "High Confidence",
        Task = "Ready",
        Events = [new() { Id = 1795, Date = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero) }],
    };
}
