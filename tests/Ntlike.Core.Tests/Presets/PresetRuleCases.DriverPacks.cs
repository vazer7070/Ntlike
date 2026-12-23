using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Packs de pilotes des constructeurs.</summary>
internal sealed class DriverPackRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>(StringComparer.Ordinal)
    {
        ["DRV-020 pack sans modèle"] = Pack("NTL-DRV-020", "model", o => o.Model = " "),
        ["DRV-020 pack FOG sans modèle"] = new("NTL-DRV-020", IssueSeverity.Error, p =>
        {
            var fog = p.Deployment.Fog;
            fog.Enabled = fog.ModelDrivers.Enabled = true;
            fog.ServerUrl = "http://fog/fog";
            fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Pack = new DriverPackReference() });
        }, "deployment.fog.modelDrivers.models[0].pack.model"),
        ["DRV-021 adresse"] = Pack("NTL-DRV-021", "address", o => o.Address = "ftp://exemple.test/a.cab"),
        ["DRV-022 empreinte"] = Pack("NTL-DRV-022", "sha256", o => o.Sha256 = "1234"),
        ["DRV-023 version"] = Pack("NTL-DRV-023", "osVersion", o => o.OsVersion = "24H2"),
        ["DRV-024 programme sans empreinte"] = Pack("NTL-DRV-024", "sha256", o => o.Address = "https://downloads.dell.com/a.exe"),
        ["DRV-024 adresse http"] = Pack("NTL-DRV-024", "sha256", o => o.Address = "http://srv01/a.cab"),
        ["DRV-101 pack sans cible"] = Pack("NTL-DRV-101", "targets", o => o.Targets = ImageTargets.None),
    };

    private static RuleCase Pack(string code, string path, Action<DriverPackReference> change) => new(code, IssueSeverity.Error, p =>
    {
        var pack = new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450" };
        change(pack);
        p.Drivers.Packs.Add(pack);
    }, "drivers.packs[0]." + path);
}
