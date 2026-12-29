using Ntlike.Core.Inventory;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Updates;

namespace Ntlike.Core.Tests.Languages;

/// <summary>Relecture des langues d'une image, d'après ses paquets.</summary>
public class VerifyLanguagesActionTests
{
    private static ImageCbsPackageInfo Pack(string tag) => new($"Microsoft-Windows-Client-LanguagePack-Package~31bf3856ad364e35~amd64~{tag}~10.0.26100.1") { State = 112 };

    private static async Task<IReadOnlyList<ReportEntry>> Run(VerifyLanguagesAction action, params ImageCbsPackageInfo[] packages)
    {
        var context = new RealContext(new PackagesOnly(packages));
        await action.RunAsync(context, default);
        return context.Entries;
    }

    [Fact]
    public async Task WhatWasAskedIsThere_OneLineGivesTheLanguages()
    {
        var entry = Assert.Single(await Run(new("Édition 1", @"C:\Montage", ["de-DE"], ["en-US"], []), Pack("de-DE"), Pack("fr-FR")));

        Assert.Equal((ReportStatus.Info, VerifyLanguagesAction.ContentName, ReportSections.Features), (entry.Status, entry.Name, entry.Section));
        Assert.Contains("fr-FR", entry.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingLanguage_AndOneThatStays_AreSaid()
    {
        var entries = await Run(new("Édition 1", @"C:\Montage", ["de-DE"], ["en-*", "es-ES"], ["en-GB"]), Pack("en-US"), Pack("en-GB"), Pack("fr-FR"));

        Assert.Contains(entries, e => e.Status == ReportStatus.NotFound && e.Name.Contains("de-DE", StringComparison.Ordinal));
        Assert.Equal(["en-US"], entries.Where(e => e.Status == ReportStatus.Kept).Select(e => e.Name.Split('(')[^1].TrimEnd(')')));
    }

    [Fact]
    public async Task AnImageWithoutLanguagePack_IsNotAnError() =>
        Assert.Equal("aucune", Assert.Single(await Run(new("WinRE", @"C:\Montage", [], ["de-DE"], []))).Detail);
}
