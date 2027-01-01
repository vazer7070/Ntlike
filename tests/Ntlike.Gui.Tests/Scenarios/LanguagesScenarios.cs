using System.IO;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Langues » remplie : fichiers à fournir, puis sources complètes et une édition par langue.</summary>
internal sealed class LanguagesScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LanguagesViewModel), typeof(AdditionsViewModel), typeof(FeaturesViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("langues", static (host, dism) =>
        {
            var preset = CreatePreset();
            preset.Languages.Setup = true;
            host.Session.LoadPreset(preset, Path.Combine(CreateFiles(), "langues.ntlike.json"));
            SampleImage.Mount(host, dism);
            host.Main.Pages.OfType<LanguagesViewModel>().Single().List.Filter = ContentFilter.Changed;
        }),
        new("langues-source", static (host, dism) =>
        {
            var preset = CreatePreset();
            preset.Languages.Sources.Add(@"{preset}\LanguagesAndOptionalFeatures");
            preset.Languages.Layout = LanguageLayout.ImagePerLanguage;

            // La racine du support au lieu du dossier des paquets : la page propose le bon.
            preset.Features.AddCapabilities.Add("OpenSSH.Server~~~~0.0.1.0");
            preset.Features.CapabilitySource = "{preset}";
            host.Session.LoadPreset(preset, Path.Combine(CreateFiles(), "langues.ntlike.json"));
            SampleImage.Mount(host, dism);
            host.Main.Pages.OfType<LanguagesViewModel>().Single().ShowsOptions = true;
        }),
        new("net35", static (host, dism) =>
        {
            var preset = new Preset { Name = "Windows 11 26H1" };
            preset.Features.EnableFeatures.Add("NetFx3");
            preset.Features.NetFx3Installer = @"{preset}\dotnet-3.5.exe";
            host.Session.LoadPreset(preset, Path.Combine(CreateFiles(), "langues.ntlike.json"));
            SampleImage.Mount(host, dism);
        }),
    ];

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Postes en trois langues" };
        preset.Languages.Add.AddRange(["de-DE", "ja-JP", "ca-ES", "xx-YY"]);
        preset.Languages.Remove.Add("en-US");
        preset.Languages.Default = "de-DE";
        preset.Features.AddCapabilities.AddRange(["Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0", "OpenSSH.Server~~~~0.0.1.0"]);
        return preset;
    }

    private static string CreateFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "NTLike-langues");
        var folder = Path.Combine(root, "LanguagesAndOptionalFeatures");
        Directory.CreateDirectory(folder);
        const string package = "-Package~31bf3856ad364e35~amd64~~.cab";
        foreach (var file in new[]
                 {
                     "Microsoft-Windows-Client-Language-Pack_x64_de-de.cab",
                     "Microsoft-Windows-Client-Language-Pack_x64_ja-jp.cab",
                     "Microsoft-Windows-Lip-Language-Pack_x64_ca-es.cab",
                     "Microsoft-Windows-LanguageFeatures-Basic-de-de" + package,
                     "Microsoft-Windows-LanguageFeatures-Basic-ja-jp" + package,
                     "Microsoft-Windows-LanguageFeatures-Fonts-Jpan" + package,
                     "OpenSSH-Server" + package,
                 })
        {
            File.WriteAllBytes(Path.Combine(folder, file), [0]);
        }

        return root;
    }
}
