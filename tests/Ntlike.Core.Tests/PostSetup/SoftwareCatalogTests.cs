using Ntlike.Core.Catalog;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

public class SoftwareCatalogTests
{
    private const string PackageIdPattern = @"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,127}$";

    public static TheoryData<string> EntryIds()
    {
        var data = new TheoryData<string>();
        foreach (var entry in SoftwareCatalog.Entries)
        {
            data.Add(entry.Id);
        }

        return data;
    }

    [Fact]
    public void Catalog_IsEmbeddedAndLoads()
    {
        Assert.Contains(SoftwareCatalog.FileName, EmbeddedCatalog.ListFiles());
        Assert.True(SoftwareCatalog.Entries.Count >= 160);
        Assert.Same(SoftwareCatalog.Entries, SoftwareCatalog.Entries);
    }

    [Fact]
    public void Ids_AreUniqueStableKebabCase()
    {
        var ids = SoftwareCatalog.Entries.Select(e => e.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ids, id => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", id));
    }

    [Theory]
    [MemberData(nameof(EntryIds))]
    public void Entry_IsComplete(string id)
    {
        var entry = SoftwareCatalog.Find(id)!;

        Assert.False(string.IsNullOrWhiteSpace(entry.Name));
        Assert.False(string.IsNullOrWhiteSpace(entry.Description));
        Assert.False(string.IsNullOrWhiteSpace(entry.Category));
        Assert.Equal(RiskLevel.Safe, entry.Risk);
        Assert.True(entry.Supports(SoftwareInstallMethod.Winget) || entry.Supports(SoftwareInstallMethod.Chocolatey));
        Assert.NotNull(entry.Homepage);
        Assert.True(Uri.TryCreate(entry.Homepage, UriKind.Absolute, out var homepage) && homepage.Scheme == Uri.UriSchemeHttps, entry.Homepage);
        if (entry.WingetId is not null)
        {
            Assert.Matches(PackageIdPattern, entry.WingetId);
            Assert.Contains('.', entry.WingetId);
        }

        if (entry.ChocolateyId is not null)
        {
            Assert.Matches(PackageIdPattern, entry.ChocolateyId);
        }

        Assert.All(entry.Requires, r =>
        {
            Assert.NotEqual(entry.Id, r, StringComparer.OrdinalIgnoreCase);
            Assert.NotNull(SoftwareCatalog.Find(r));
        });
    }

    [Theory]
    [MemberData(nameof(EntryIds))]
    public void InstallerRecipe_IsConsistent(string id)
    {
        var entry = SoftwareCatalog.Find(id)!;
        if (entry.InstallerKind is not { } kind)
        {
            Assert.Null(entry.SilentArguments);
            Assert.Null(entry.SuccessExitCodes);
            return;
        }

        Assert.Contains(kind, new[] { SoftwareKind.Exe, SoftwareKind.Msi });
        if (kind == SoftwareKind.Exe)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.SilentArguments));
        }

        if (entry.SuccessExitCodes is { } codes)
        {
            Assert.Contains(0, codes);
            Assert.Equal(codes.Count, codes.Distinct().Count());
        }
    }

    [Theory]
    [MemberData(nameof(EntryIds))]
    public void EverySupportedMethod_PlansWithoutErrorOrWarning(string id)
    {
        var entry = SoftwareCatalog.Find(id)!;
        foreach (var method in Enum.GetValues<SoftwareInstallMethod>().Where(entry.Supports))
        {
            var source = method == SoftwareInstallMethod.Installer
                ? @"D:\Installers\" + entry.Id + (entry.InstallerKind == SoftwareKind.Msi ? ".msi" : ".exe")
                : null;
            var item = SoftwareCatalog.CreateItem(entry, method, source);

            var preview = Preview(NewPreset(p => p.PostSetup.Software.Add(item)));

            Assert.DoesNotContain(preview.Issues, i => i.Severity != IssueSeverity.Info);
            Assert.Contains(preview.Files, f => f.FileName == "PostSetup.ps1");
        }
    }

    [Fact]
    public void CreateItem_Winget_UsesThePackageId()
    {
        var item = SoftwareCatalog.CreateItem("7-zip", SoftwareInstallMethod.Winget, @"D:\ignoré.exe");

        Assert.Equal(SoftwareKind.Winget, item.Kind);
        Assert.Equal("7zip.7zip", item.PackageId);
        Assert.Equal("7-Zip", item.Name);
        Assert.Equal("7-zip", item.CatalogId);
        Assert.Null(item.Source);
        Assert.Null(item.Arguments);
        Assert.Equal(PostSetupPhase.SetupComplete, item.Phase);
    }

    [Fact]
    public void CreateItem_Chocolatey_UsesThePackageId()
    {
        var item = SoftwareCatalog.CreateItem("libreoffice", SoftwareInstallMethod.Chocolatey);

        Assert.Equal(SoftwareKind.Chocolatey, item.Kind);
        Assert.Equal("libreoffice-fresh", item.PackageId);
    }

    [Fact]
    public void CreateItem_Installer_AppliesTheSilentRecipe()
    {
        var git = SoftwareCatalog.CreateItem("git", SoftwareInstallMethod.Installer, @" D:\Installers\Git-2.47.0-64-bit.exe ");
        var reader = SoftwareCatalog.CreateItem("adobe-acrobat-reader", SoftwareInstallMethod.Installer, "https://download.example.org/reader.exe");
        var keepass = SoftwareCatalog.CreateItem("keepassxc", SoftwareInstallMethod.Installer, @"D:\Installers\KeePassXC.msi");

        Assert.Equal(SoftwareKind.Exe, git.Kind);
        Assert.Equal(@"D:\Installers\Git-2.47.0-64-bit.exe", git.Source);
        Assert.Equal("/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTEXITCODE=3010", git.Arguments);
        Assert.Equal([0, 3010, 1641], git.SuccessExitCodes);
        Assert.Equal([0, 1638, 1641, 3010], reader.SuccessExitCodes);
        Assert.Equal(SoftwareKind.Msi, keepass.Kind);
        Assert.Null(keepass.Arguments);
    }

    [Fact]
    public void CreateItem_PerUserPackage_IsInstalledAtEachUsersFirstLogon()
    {
        var spotify = SoftwareCatalog.CreateItem("spotify", SoftwareInstallMethod.Winget);

        Assert.Equal(PostSetupPhase.EveryUserFirstLogon, spotify.Phase);
        Assert.All(SoftwareCatalog.Entries.Where(e => e.PerUser), e => Assert.Null(e.ChocolateyId));
    }

    [Fact]
    public void PackageIds_AreUnique()
    {
        var winget = SoftwareCatalog.Entries.Where(e => e.WingetId is not null).Select(e => e.WingetId!).ToList();

        Assert.Equal(winget.Count, winget.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void CreateItem_ReturnsIndependentItems()
    {
        var first = SoftwareCatalog.CreateItem("adobe-acrobat-reader", SoftwareInstallMethod.Installer, @"D:\a.exe");
        first.SuccessExitCodes.Add(42);

        var second = SoftwareCatalog.CreateItem("adobe-acrobat-reader", SoftwareInstallMethod.Installer, @"D:\a.exe");

        Assert.DoesNotContain(42, second.SuccessExitCodes);
        Assert.DoesNotContain(42, SoftwareCatalog.Find("adobe-acrobat-reader")!.SuccessExitCodes!);
    }

    [Fact]
    public void CreateItem_RejectsUnknownIdsUnsupportedMethodsAndMissingSources()
    {
        Assert.Throws<KeyNotFoundException>(() => SoftwareCatalog.CreateItem("inconnu", SoftwareInstallMethod.Winget));
        Assert.Throws<ArgumentException>("method", () => SoftwareCatalog.CreateItem("spotify", SoftwareInstallMethod.Installer, @"D:\spotify.exe"));
        Assert.Throws<ArgumentException>("method", () => SoftwareCatalog.CreateItem("dotnet-desktop-runtime-8", SoftwareInstallMethod.Chocolatey));
        Assert.Throws<ArgumentException>("source", () => SoftwareCatalog.CreateItem("7-zip", SoftwareInstallMethod.Installer, " "));
        Assert.Throws<ArgumentNullException>(() => SoftwareCatalog.CreateItem((SoftwareCatalogEntry)null!, SoftwareInstallMethod.Winget));
    }

    [Theory]
    [InlineData("7-ZIP", "7-zip")]
    [InlineData(" vlc ", "vlc")]
    [InlineData("absent", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Find_IgnoresCaseAndSpaces(string? id, string? expected) =>
        Assert.Equal(expected, SoftwareCatalog.Find(id)?.Id);

    [Fact]
    public void PowerShell7_RequiresWindows10Version1809()
    {
        var entry = SoftwareCatalog.Find("powershell-7")!;

        Assert.False(entry.AppliesToBuild(17134));
        Assert.True(entry.AppliesToBuild(17763));
        Assert.True(entry.AppliesToBuild(null));
    }
}
