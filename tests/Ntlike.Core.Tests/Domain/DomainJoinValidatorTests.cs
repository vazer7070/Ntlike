using Ntlike.Core.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Domain;

/// <summary>Validation de la configuration de jonction, mode par mode.</summary>
public sealed class DomainJoinValidatorTests
{
    private static DomainJoinOptions Join(DomainJoinMode mode) => new()
    {
        Mode = mode,
        Domain = "corp.contoso.local",
        Username = "svc-join",
        Password = SecretValue.FromPlain("J0in!"),
    };

    [Fact]
    public void No_join_has_no_issue() => Assert.Empty(DomainJoinValidator.Validate(new DomainJoinOptions()));

    [Fact]
    public void Answer_file_join_warns_about_plain_text_credentials()
    {
        var issues = DomainJoinValidator.Validate(Join(DomainJoinMode.Unattend));

        Assert.Equal(["NTL-DOM-014"], issues.Codes());
        Assert.Equal(IssueSeverity.Warning, issues[0].Severity);
    }

    [Theory]
    [InlineData(null, "svc-join", true, "NTL-DOM-001")]
    [InlineData("corp..local", "svc-join", true, "NTL-DOM-002")]
    [InlineData("corp.contoso.local", null, true, "NTL-DOM-003")]
    [InlineData("corp.contoso.local", @"CORP\svc-join", true, "NTL-DOM-004")]
    [InlineData("corp.contoso.local", "svc-join", false, "NTL-DOM-005")]
    public void Missing_or_invalid_join_settings_are_errors(string? domain, string? username, bool password, string code)
    {
        var options = Join(DomainJoinMode.PostSetup);
        options.Domain = domain;
        options.Username = username;
        options.Password = password ? options.Password : null;

        var issues = DomainJoinValidator.Validate(options);

        Assert.Contains(issues, i => i.Code == code && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Organizational_unit_is_checked_against_the_domain()
    {
        var options = Join(DomainJoinMode.Unattend);
        options.OrganizationalUnit = "OU=Postes,DC=fabrikam,DC=com";
        var mismatch = DomainJoinValidator.Validate(options);

        options.OrganizationalUnit = "Postes";
        var invalid = DomainJoinValidator.Validate(options);

        Assert.Contains(mismatch, i => i.Code == "NTL-DOM-016" && i.Severity == IssueSeverity.Warning);
        Assert.Contains(invalid, i => i.Code == "NTL-DOM-006" && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Unsecure_join_needs_no_credentials()
    {
        var options = new DomainJoinOptions { Mode = DomainJoinMode.Unattend, Domain = "corp.contoso.local", UnsecureJoin = true };

        Assert.Equal(["NTL-DOM-023"], DomainJoinValidator.Validate(options).Codes());
    }

    [Fact]
    public void Offline_blob_checks()
    {
        var options = new DomainJoinOptions { Mode = DomainJoinMode.OfflineBlob, OrganizationalUnit = "OU=Postes,DC=corp,DC=contoso,DC=local" };
        var unattend = UnattendTestData.Minimal();

        var issues = DomainJoinValidator.Validate(options, unattend);

        Assert.Contains(issues, i => i.Code == "NTL-DOM-007" && i.Severity == IssueSeverity.Error);
        Assert.Contains(issues, i => i.Code == "NTL-DOM-021" && i.Severity == IssueSeverity.Warning);
        Assert.Contains(issues, i => i.Code == "NTL-DOM-012" && i.Severity == IssueSeverity.Warning);
        Assert.Contains(issues, i => i.Code == "NTL-DOM-011" && i.Severity == IssueSeverity.Warning);

        unattend.ComputerNameMode = ComputerNameMode.Fixed;
        Assert.DoesNotContain("NTL-DOM-011", DomainJoinValidator.Validate(options, unattend).Codes());
    }

    [Fact]
    public void Post_setup_join_clamps_retry_settings()
    {
        var options = Join(DomainJoinMode.PostSetup);
        options.RetryCount = 0;
        options.RetryDelaySeconds = 99999;

        var issues = DomainJoinValidator.Validate(options);

        Assert.Equal(2, issues.Count(i => i.Code == "NTL-DOM-018"));
        Assert.Contains("NTL-DOM-019", issues.Codes(IssueSeverity.Info));
        Assert.Equal(1, DomainJoinValidator.EffectiveRetryCount(options));
        Assert.Equal(3600, DomainJoinValidator.EffectiveRetryDelaySeconds(options));
    }

    [Fact]
    public void Fog_client_ignores_credentials_and_names()
    {
        var options = Join(DomainJoinMode.FogClient);
        var unattend = UnattendTestData.Minimal();
        unattend.ComputerNameMode = ComputerNameMode.Fixed;

        var issues = DomainJoinValidator.Validate(options, unattend);

        Assert.Contains("NTL-DOM-017", issues.Codes(IssueSeverity.Info));
        Assert.Contains("NTL-DOM-022", issues.Codes(IssueSeverity.Warning));
        Assert.Contains("NTL-DOM-027", issues.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void Workgroup_and_local_administrators()
    {
        var workgroup = new DomainJoinOptions { Mode = DomainJoinMode.Workgroup, Workgroup = "COMPTA;RH", LocalAdministrators = { "CORP\\Support" } };
        var issues = DomainJoinValidator.Validate(workgroup);

        Assert.Contains("NTL-DOM-015", issues.Codes(IssueSeverity.Error));
        Assert.Contains("NTL-DOM-025", issues.Codes(IssueSeverity.Warning));

        var join = Join(DomainJoinMode.Unattend);
        join.LocalAdministrators.Add("a\\b\\c");
        Assert.Contains("NTL-DOM-028", DomainJoinValidator.Validate(join).Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Pattern_names_with_answer_file_join_are_discouraged()
    {
        var unattend = UnattendTestData.Minimal();
        unattend.ComputerNameMode = ComputerNameMode.Pattern;

        Assert.Contains("NTL-DOM-020", DomainJoinValidator.Validate(Join(DomainJoinMode.Unattend), unattend).Codes(IssueSeverity.Warning));
    }

    [Theory]
    [InlineData(@"CORP\Support", "CORP", "Support")]
    [InlineData("Support@corp.contoso.local", "corp.contoso.local", "Support")]
    [InlineData("Support", "corp.contoso.local", "Support")]
    [InlineData(@" CORP \ Admins du poste ", "CORP", "Admins du poste")]
    public void Domain_account_names_are_parsed(string value, string domain, string name) =>
        Assert.Equal(new DomainAccountName(domain, name), DomainAccountName.TryParse(value, "corp.contoso.local"));

    [Theory]
    [InlineData(@"a\b\c")]
    [InlineData("a@b@c")]
    [InlineData(@"CORP\")]
    [InlineData("")]
    [InlineData(@"CORP\Sup*port")]
    public void Invalid_domain_account_names_are_rejected(string value) =>
        Assert.Null(DomainAccountName.TryParse(value, "corp.contoso.local"));

    [Fact]
    public void Credential_domain_defaults_to_the_joined_domain()
    {
        var options = Join(DomainJoinMode.Unattend);
        Assert.Equal("corp.contoso.local", DomainJoinValidator.CredentialDomain(options));

        options.CredentialDomain = " CORP ";
        Assert.Equal("CORP", DomainJoinValidator.CredentialDomain(options));
    }
}
