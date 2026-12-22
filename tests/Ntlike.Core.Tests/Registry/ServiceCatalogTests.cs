using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Registry;

public class ServiceCatalogTests
{
    private static ServiceCatalog Catalog => ServiceCatalog.Default;

    [Fact]
    public void Default_catalog_loads_and_is_valid()
    {
        Assert.True(Catalog.Entries.Count > 50);
        Assert.Empty(ServiceCatalog.Validate(Catalog.Entries.ToList()));
    }

    [Fact]
    public void Ids_and_service_names_are_unique()
    {
        Assert.Equal(Catalog.Entries.Count, Catalog.Entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(Catalog.Entries.Count, Catalog.Entries.Select(e => e.ServiceName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Catalog.Entries, e => Assert.Equal(e.ServiceName.ToLowerInvariant(), e.Id));
    }

    [Fact]
    public void Entries_are_complete_and_translatable()
    {
        Assert.All(Catalog.Entries, e =>
        {
            Assert.True(ServiceCatalog.IsValidServiceName(e.ServiceName), e.Id);
            Assert.False(string.IsNullOrWhiteSpace(e.Name), e.Id);
            Assert.False(string.IsNullOrWhiteSpace(e.Category), e.Id);
            Assert.False(string.IsNullOrWhiteSpace(e.Description), e.Id);
            Assert.True(!string.IsNullOrWhiteSpace(e.Source) || e.Notes?.Contains("Réf.", StringComparison.Ordinal) == true, e.Id);
            foreach (var operation in RegistryPlanner.BuildServiceOperations(e.ServiceName, e.SuggestedStartMode ?? ServiceStartMode.Disabled))
            {
                var translation = OfflineRegistryTranslator.TranslateKey(operation.Key);
                Assert.Equal(OfflineHiveKind.System, translation.Hive);
                Assert.StartsWith(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\", translation.OfflineKey!, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void Lookup_by_name_and_id()
    {
        var diagTrack = Catalog.FindByServiceName("diagtrack");
        Assert.NotNull(diagTrack);
        Assert.Equal("DiagTrack", diagTrack!.ServiceName);
        Assert.Same(diagTrack, Catalog.Find(" DIAGTRACK "));
        Assert.Null(Catalog.FindByServiceName("NoSuchService"));
        Assert.Null(Catalog.Find(null));
    }

    [Fact]
    public void Driver_start_modes_are_reserved_to_drivers()
    {
        Assert.All(Catalog.Entries.Where(e => !e.IsDriver), e =>
        {
            Assert.NotEqual(ServiceStartMode.Boot, e.ClientDefault);
            Assert.NotEqual(ServiceStartMode.System, e.ClientDefault);
        });
        Assert.Contains(Catalog.Entries, e => e.IsDriver);
        Assert.Contains(Catalog.Entries, e => e.IsUserServiceTemplate);
    }

    [Fact]
    public void Default_start_mode_depends_on_the_system_family()
    {
        var entry = new ServiceEntry { ClientDefault = ServiceStartMode.Manual, ServerDefault = ServiceStartMode.Disabled };
        Assert.Equal(ServiceStartMode.Manual, entry.DefaultStartMode(isServer: false));
        Assert.Equal(ServiceStartMode.Disabled, entry.DefaultStartMode(isServer: true));
    }

    [Theory]
    [InlineData("DiagTrack", true)]
    [InlineData("WpnUserService", true)]
    [InlineData("MSSQL$SQLEXPRESS", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(" DiagTrack", false)]
    [InlineData(@"Services\DiagTrack", false)]
    [InlineData("Diag/Track", false)]
    [InlineData("Diag\tTrack", false)]
    [InlineData(null, false)]
    public void Service_name_validation(string? name, bool valid)
    {
        Assert.Equal(valid, ServiceCatalog.IsValidServiceName(name));
    }

    [Fact]
    public void FromJson_reports_problems()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "services": [
                { "id": "svc", "serviceName": "Svc", "name": "Un", "category": "Test", "clientDefault": "boot" },
                { "id": "svc", "serviceName": "svc", "name": "Deux", "category": "Test" },
                { "id": "Bad_Id", "serviceName": "A\\B", "name": "", "category": "" }
              ]
            }
            """;

        var error = Assert.Throws<InvalidDataException>(() => ServiceCatalog.FromJson(json));
        Assert.Contains("svc : mode client Boot/System réservé aux pilotes", error.Message);
        Assert.Contains("svc : identifiant en double", error.Message);
        Assert.Contains("service « svc » en double", error.Message);
        Assert.Contains("Bad_Id : identifiant invalide", error.Message);
        Assert.Contains(@"nom de service invalide « A\B »", error.Message);
        Assert.Contains("nom manquant", error.Message);
        Assert.Contains("catégorie manquante", error.Message);
        Assert.Throws<InvalidDataException>(() => ServiceCatalog.FromJson("{}"));
        Assert.Throws<InvalidDataException>(() => ServiceCatalog.FromJson("{ \"services\": 3 }"));
    }

    [Fact]
    public void Catalog_covers_the_services_of_a_windows_11_image()
    {
        Assert.True(Catalog.Entries.Count >= 280, $"{Catalog.Entries.Count} services");
        string[] names = ["Dhcp", "Dnscache", "WlanSvc", "dot3svc", "LanmanServer", "Netlogon", "BFE", "mpssvc", "TrustedInstaller", "msiserver", "Schedule", "W32Time", "InventorySvc", "whesvc", "vmicheartbeat", "USBSTOR", "UCPD"];
        Assert.All(names, name => Assert.NotNull(Catalog.FindByServiceName(name)));
    }

    [Fact]
    public void Suggestions_change_something_and_never_target_essential_services()
    {
        Assert.All(Catalog.Entries.Where(e => e.SuggestedStartMode is not null), e => Assert.NotEqual(e.ClientDefault, e.SuggestedStartMode));
        Assert.All(Catalog.Entries.Where(e => e.Risk == RiskLevel.Dangerous && !e.Tags.Contains("opt-in")), e => Assert.Null(e.SuggestedStartMode));
    }

    [Fact]
    public void Risky_entries_explain_why()
    {
        Assert.All(Catalog.Entries.Where(e => e.Risk >= RiskLevel.Risky), e => Assert.False(string.IsNullOrWhiteSpace(e.Notes)));
    }
}
