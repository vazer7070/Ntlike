using Ntlike.Core.PostSetup;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.PostSetup;

public class ActiveSetupRegistrationTests
{
    // Valeurs de référence calculées indépendamment (uuid.uuid5 de Python, espace de noms da8a2fee-407b-4e4d-8fe8-935099494628).
    [Theory]
    [InlineData("Test", "{BDEBA491-91E6-530B-8A90-A8B08F6AD354}")]
    [InlineData("  test ", "{BDEBA491-91E6-530B-8A90-A8B08F6AD354}")]
    [InlineData("NTLike", "{823FBFE8-B4DB-5E57-875D-EEC33F802EF4}")]
    [InlineData("", "{823FBFE8-B4DB-5E57-875D-EEC33F802EF4}")]
    [InlineData(null, "{823FBFE8-B4DB-5E57-875D-EEC33F802EF4}")]
    [InlineData("Démo « Atelier » l’été", "{35DC98DA-031F-57B8-85DA-2C024C21D0F8}")]
    [InlineData("De\u0301mo « Atelier » l’e\u0301te\u0301", "{35DC98DA-031F-57B8-85DA-2C024C21D0F8}")]
    public void ComponentId_IsANameBasedUuidV5(string? presetName, string expected)
    {
        var id = ActiveSetupRegistration.ComponentId(presetName);

        Assert.Equal(expected, id);
        Assert.Matches("^\\{[0-9A-F]{8}-[0-9A-F]{4}-5[0-9A-F]{3}-[89AB][0-9A-F]{3}-[0-9A-F]{12}\\}$", id);
    }

    [Fact]
    public void ComponentId_DiffersBetweenPresets() =>
        Assert.NotEqual(ActiveSetupRegistration.ComponentId("Bureau"), ActiveSetupRegistration.ComponentId("Atelier"));

    [Theory]
    [InlineData("2026-12-01T10:00:00+00:00", "2026,1201,1000,0")]
    [InlineData("2026-12-01T12:00:00+02:00", "2026,1201,1000,0")]
    [InlineData("2027-01-09T00:05:00+00:00", "2027,109,5,0")]
    [InlineData("2026-12-31T23:59:00-01:00", "2027,101,59,0")]
    public void VersionFor_UsesTheUtcBuildTimestamp(string timestamp, string expected)
    {
        var version = ActiveSetupRegistration.VersionFor(DateTimeOffset.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(expected, version);
        var parts = version.Split(',');
        Assert.Equal(4, parts.Length);
        Assert.All(parts, p => Assert.InRange(p.Length, 1, 8));
    }

    [Fact]
    public void StubPath_RunsHiddenWindowsPowerShellWithFileLast()
    {
        var stub = ActiveSetupRegistration.StubPath();

        Assert.StartsWith("\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" ", stub, StringComparison.Ordinal);
        Assert.Contains(" -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden ", stub);
        Assert.EndsWith(" -File \"%SystemRoot%\\Setup\\NTLike\\Scripts\\UserFirstLogon.ps1\"", stub, StringComparison.Ordinal);
        Assert.True(stub.All(c => c < 128));
    }

    [Fact]
    public void Operations_WriteTheComponentValues()
    {
        var operations = ActiveSetupRegistration.Operations(@"HKLM\NTLIKE_SOFTWARE\", "Test", new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));

        const string key = @"HKLM\NTLIKE_SOFTWARE\Microsoft\Active Setup\Installed Components\{BDEBA491-91E6-530B-8A90-A8B08F6AD354}";
        Assert.Collection(
            operations,
            o => Value(o, null, RegistryValueType.String, "NTLike - Test"),
            o => Value(o, "StubPath", RegistryValueType.ExpandString, ActiveSetupRegistration.StubPath()),
            o => Value(o, "Version", RegistryValueType.String, "2026,1201,1000,0"),
            o => Value(o, "IsInstalled", RegistryValueType.DWord, "1"));
        Assert.All(operations, o =>
        {
            Assert.Equal(key, o.Key);
            Assert.Equal(RegistryOperationKind.SetValue, o.Kind);
            Assert.False(string.IsNullOrWhiteSpace(o.Comment));
            Assert.False(o.OnlyIfKeyExists);
        });
    }

    private static void Value(RegistryOperation operation, string? name, RegistryValueType type, string data)
    {
        Assert.Equal(name, operation.Name);
        Assert.Equal(type, operation.Type);
        Assert.Equal(data, operation.Data);
    }

    [Fact]
    public void Operations_RequireAMountRoot() =>
        Assert.ThrowsAny<ArgumentException>(() => ActiveSetupRegistration.Operations(" ", "Test", DateTimeOffset.UnixEpoch));

    [Theory]
    [InlineData("Test", "NTLike - Test")]
    [InlineData("  Atelier\r\nBureau  ", "NTLike - Atelier Bureau")]
    [InlineData(null, "NTLike - NTLike")]
    public void DisplayName_IsASingleLineLabel(string? presetName, string expected) =>
        Assert.Equal(expected, ActiveSetupRegistration.DisplayName(presetName));

    [Fact]
    public void InstalledComponentsKey_IsTheOnlinePath() =>
        Assert.Equal(@"HKLM\SOFTWARE\Microsoft\Active Setup\Installed Components", ActiveSetupRegistration.InstalledComponentsKey);
}
