using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.Services;

public class BuildServiceTests
{
    [Fact]
    public void CreateRequest_WithoutSource_Throws()
    {
        using var host = new TestHost();
        var service = host.Get<BuildService>();

        var error = Assert.Throws<InvalidOperationException>(() => service.CreateRequest());
        Assert.Contains("source", error.Message);
    }

    [Fact]
    public void CreateRequest_UsesSessionSelectionAndSettings()
    {
        using var host = new TestHost();
        var session = host.Session;
        session.SourcePath = @"D:\ISO\Win11.iso";
        session.PresetPath = @"D:\Presets\poste.ntlike.json";
        session.Editions.Add(new WimImageInfo { Index = 1, Name = "Windows 11 Famille" });
        session.Editions.Add(new WimImageInfo { Index = 6, Name = "Windows 11 Pro" });
        session.SelectedIndexes.Add(6);
        session.SelectedIndexes.Add(6);
        host.Get<AppSettings>().WorkspaceRoot = @"E:\Atelier";

        var request = host.Get<BuildService>().CreateRequest();

        Assert.Equal(@"D:\ISO\Win11.iso", request.SourcePath);
        Assert.Equal(SourceKind.Iso, request.ResolveSourceKind());
        Assert.Equal([6], request.Indexes);
        Assert.Equal(2, request.KnownImages.Count);
        Assert.Equal(@"E:\Atelier", request.WorkspaceRoot);
        Assert.Equal(@"D:\Presets", request.PresetDirectory);
    }

    [Fact]
    public void CreateRequest_FallsBackToSelectedEdition()
    {
        using var host = new TestHost();
        var session = host.Session;
        session.SourcePath = @"D:\Images\install.wim";
        session.SelectedEdition = new WimImageInfo { Index = 3, Name = "Windows 11 Éducation" };

        var request = host.Get<BuildService>().CreateRequest();

        Assert.Equal([3], request.Indexes);
        Assert.Null(request.PresetDirectory);
    }

    [Fact]
    public void CreatePlan_BuildsAPlanForTheSessionPreset()
    {
        using var host = new TestHost();
        host.Session.SourcePath = @"D:\Images\install.wim";
        host.Session.Preset.Name = "Essai";

        var plan = host.Get<BuildService>().CreatePlan();

        Assert.Equal("Essai", plan.PresetName);
    }

    [Fact]
    public void UiSecretResolver_PromptsThroughTheDialogService()
    {
        var dialogs = new FakeDialogService();
        dialogs.SecretAnswers.Enqueue("s3cret");
        var resolver = UiSecretResolver.Create([], dialogs);

        Assert.Equal("s3cret", resolver.Resolve(SecretValue.PromptAtBuild("Mot de passe du compte de jonction"), "Jonction"));
    }
}
