using System.Text;
using Ntlike.App.Services.Registry;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class RegFileInspectorTests
{
    private const string Header = "Windows Registry Editor Version 5.00\r\n\r\n";

    private static async Task<RegFileInspection> Inspect(InMemoryPlanInputs inputs, string path = @"C:\Presets\x.reg", string? presetPath = null)
    {
        using var host = new TestHost();
        host.Session.LoadPreset(host.Session.Preset, presetPath);
        return await new RegFileInspector(inputs, new PresetPathResolver(host.Session)).InspectAsync(path);
    }

    [Fact]
    public void EveryKeyIsTranslatedToItsDestination() => UiThread.Run(async () =>
    {
        var inputs = new InMemoryPlanInputs().AddText(@"C:\Presets\x.reg", Header + """
            [HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]
            "Actif"=dword:00000001

            [HKEY_CURRENT_USER\Software\Contoso]
            "Dossier"=hex(2):25,00,54,00,45,00,4d,00,50,00,25,00,00,00

            [HKEY_CURRENT_USER\Software\Classes\.log]
            @="txtfile"

            [HKEY_USERS\S-1-5-21-1-2-3-1001\Software\Contoso]
            "Site"="Lyon"
            """, Encoding.Unicode);

        var result = await Inspect(inputs);

        Assert.True(result.WasRead);
        Assert.False(result.HasSyntaxErrors);
        Assert.Equal((2, 1, 1), (result.OfflineCount, result.DeferredCount, result.RefusedCount));
        Assert.Equal(["Ruche SOFTWARE", "Profil par défaut", "1re ouverture de session", "Refusée"], result.Operations.Select(o => o.Destination));
        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE\Contoso", result.Operations[0].DestinationSummary);
        Assert.Equal("REG_DWORD = 1", result.Operations[0].Effect);
        Assert.Equal("REG_EXPAND_SZ = %TEMP%", result.Operations[1].Effect);
        Assert.Equal(RegistryOperationPreview.DefaultValueName, result.Operations[2].ValueName);
        Assert.True(result.Operations[2].IsDeferred);
        Assert.Equal(IssueSeverity.Error, result.Severity);
        Assert.Contains("S-1-5-21-1-2-3-1001", result.Messages[0].Text);
        Assert.Contains(result.Messages, m => m.Text.Contains("« Convertir »"));
    });

    [Fact]
    public void SyntaxErrorsGiveTheirLineAndHideTheContent() => UiThread.Run(async () =>
    {
        var inputs = new InMemoryPlanInputs().AddText(@"C:\Presets\x.reg", Header + """
            [HKEY_LOCAL_MACHINE\SOFTWARE\Contoso]
            "Actif"=dword:xyz
            "Bon"="oui"
            """);

        var result = await Inspect(inputs);

        Assert.True(result.HasSyntaxErrors);
        Assert.Empty(result.Operations);
        Assert.StartsWith("Ligne 4 : ", result.Messages[0].Text);
        Assert.Equal(IssueSeverity.Error, result.Messages[0].Severity);
    });

    [Fact]
    public void AnAnsiFileIsReadLikeRegeditDoes() => UiThread.Run(async () =>
    {
        var bytes = Encoding.Latin1.GetBytes("REGEDIT4\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n\"Site\"=\"Orléans\"\r\n");
        var result = await Inspect(new InMemoryPlanInputs().AddBytes(@"C:\Presets\x.reg", bytes));

        Assert.Equal("REG_SZ = Orléans", Assert.Single(result.Operations).Effect);
        Assert.Contains(result.Messages, m => m.Severity == IssueSeverity.Info && m.Text.Contains("Windows-1252"));
        Assert.Equal(IssueSeverity.Info, result.Severity);
    });

    [Fact]
    public void MissingAndEmptyFilesAreExplained() => UiThread.Run(async () =>
    {
        var missing = await Inspect(new InMemoryPlanInputs());
        Assert.False(missing.WasRead);
        Assert.Contains("introuvable", Assert.Single(missing.Messages).Text);

        var empty = await Inspect(new InMemoryPlanInputs().AddText(@"C:\Presets\x.reg", Header));
        Assert.True(empty.WasRead);
        Assert.Contains("Aucune opération", Assert.Single(empty.Messages).Text);
        Assert.Equal(IssueSeverity.Warning, empty.Severity);
    });

    [Fact]
    public void PathsAreResolvedLikeThePlannerDoes() => UiThread.Run(async () =>
    {
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Presets\regles\x.reg", Header + "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n");

        foreach (var path in new[] { @"{preset}\regles\x.reg", @"regles\x.reg" })
        {
            var result = await Inspect(inputs, path, @"D:\Presets\poste.ntlike.json");
            Assert.True(result.WasRead, path);
            Assert.Equal(path, result.Path);
            Assert.Equal(@"D:\Presets\regles\x.reg", result.ResolvedPath);
        }

        var media = await Inspect(inputs, @"{media}\sources\x.reg");
        Assert.False(media.WasRead);
        Assert.Equal(IssueSeverity.Warning, media.Severity);
    });

    [Fact]
    public void PortablePathsStartWithThePresetToken()
    {
        using var host = new TestHost();
        var paths = new PresetPathResolver(host.Session);
        Assert.Equal(@"D:\Presets\x.reg", paths.ToPortablePath(@"D:\Presets\x.reg"));

        host.Session.LoadPreset(host.Session.Preset, @"D:\Presets\poste.ntlike.json");
        Assert.Equal(@"{preset}\x.reg", paths.ToPortablePath(@"D:\Presets\x.reg"));
        Assert.Equal(@"{preset}\regles\x.reg", paths.ToPortablePath(@"d:\presets\regles\x.reg"));
        Assert.Equal(@"D:\Presets2\x.reg", paths.ToPortablePath(@"D:\Presets2\x.reg"));
        Assert.Equal(@"E:\x.reg", paths.ToPortablePath(@"E:\x.reg"));
    }

    [Theory]
    [InlineData(RegistryValueType.DWord, "255", "255 (0xff)")]
    [InlineData(RegistryValueType.DWord, "0x5", "5")]
    [InlineData(RegistryValueType.DWord, "abc", "abc")]
    [InlineData(RegistryValueType.MultiString, "a\nb", "a | b")]
    [InlineData(RegistryValueType.MultiString, null, "(liste vide)")]
    [InlineData(RegistryValueType.Binary, "01ff", "01 ff")]
    [InlineData(RegistryValueType.String, "", "(vide)")]
    public void DataIsFormattedOnOneLine(RegistryValueType type, string? data, string expected) =>
        Assert.Equal(expected, RegistryOperationPreview.FormatData(type, data));

    [Fact]
    public void DeletingAnEssentialKeyIsReported()
    {
        var essential = RegistryOperationPreview.Create(RegistryOperation.DeleteKey(@"HKLM\SOFTWARE\Microsoft"));
        Assert.True(essential.Severity >= IssueSeverity.Warning);
        Assert.Contains("essentielle", essential.Message);
        Assert.True(RegistryOperationPreview.Create(RegistryOperation.DeleteKey(@"HKLM\SOFTWARE")).IsRefused);
        Assert.Null(RegistryOperationPreview.Create(RegistryOperation.DeleteKey(@"HKLM\SOFTWARE\Contoso")).Message);
    }
}
