using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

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
    public void CreatePlan_ValidatesWithTheBuiltInCatalogsByDefault()
    {
        using var host = new TestHost();
        host.Session.SourcePath = @"D:\Images\install.wim";
        host.Session.Preset.Registry.Tweaks.Add("reglage.qui.n.existe.pas");
        var service = host.Get<BuildService>();

        // Sans contexte, le catalogue intégré est utilisé ; un contexte explicite reste prioritaire.
        Assert.Contains(service.CreatePlan().Issues, i => i.Code == "NTL-REG-102");
        Assert.DoesNotContain(service.CreatePlan(null, new PresetValidationContext()).Issues, i => i.Code == "NTL-REG-102");
    }

    [Fact]
    public void CreatePreviewPlan_NeverPrompts_AndCannotBeExecutedOrExportedWithSecrets()
    {
        using var host = new TestHost();
        UseDomainJoin(host.Session, SecretValue.PromptAtBuild("Mot de passe de jonction"));
        var service = host.Get<BuildService>();

        var plan = service.CreatePreviewPlan();

        Assert.True(BuildService.IsPreview(plan));
        Assert.Empty(host.Dialogs.Messages);
        Assert.False(service.HasPromptedSecrets);
        Assert.DoesNotContain(plan.Issues, i => i.Code.StartsWith("NTL-SECRET", StringComparison.Ordinal));
        Assert.NotEmpty(BuildService.GetSensitiveParameters(plan));
        Assert.Throws<InvalidOperationException>(() => { _ = service.ExecuteAsync(plan); });
        Assert.Throws<InvalidOperationException>(() => service.ExportScript(plan, new ScriptExportOptions { IncludeSensitiveContent = true }));
        Assert.Throws<InvalidOperationException>(() => BuildService.WriteSensitiveContentFiles(plan, Path.GetTempPath()));
    }

    [Fact]
    public async Task ExecuteAsync_SimulatesAPreviewPlan()
    {
        using var host = new TestHost();
        UseDomainJoin(host.Session, SecretValue.PromptAtBuild("Mot de passe de jonction"));
        var service = host.Get<BuildService>();

        var result = await service.ExecuteAsync(
            service.CreatePreviewPlan(), new ExecutionOptions { WhatIf = true, AllowPlanWithErrors = true });

        Assert.True(result.Success, result.Error);
        Assert.True(result.WhatIf);
    }

    [Fact]
    public async Task CreatePlanAsync_AsksForEachSecretOnce_AndForgetsOnRequest()
    {
        using var host = new TestHost();
        UseDomainJoin(host.Session, SecretValue.PromptAtBuild("Mot de passe de jonction"));
        var service = host.Get<BuildService>();
        host.Dialogs.SecretAnswers.Enqueue(Secret);

        var plan = await service.CreatePlanAsync();

        Assert.False(BuildService.IsPreview(plan));
        Assert.Contains(plan.AllActions.OfType<WriteTextFileAction>(), a => a.Sensitive && a.Content.Contains(EncodedSecret, StringComparison.Ordinal));
        Assert.Empty(host.Dialogs.SecretAnswers);
        Assert.True(service.HasPromptedSecrets);

        // La réponse est réutilisée (la file est vide : une nouvelle question donnerait une annulation).
        Assert.NotNull(await service.CreatePlanAsync());

        service.ForgetPromptedSecrets();
        Assert.False(service.HasPromptedSecrets);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreatePlanAsync());

        // Une saisie annulée n'est pas retenue : le secret est redemandé.
        host.Dialogs.SecretAnswers.Enqueue(Secret);
        Assert.NotNull(await service.CreatePlanAsync());
    }

    [Fact]
    public async Task CreatePlanAsync_WorksOnACopyOfThePreset()
    {
        using var host = new TestHost();
        host.Session.SourcePath = @"D:\Images\install.wim";
        host.Session.Preset.Name = "Avant";

        var pending = host.Get<BuildService>().CreatePlanAsync(preview: true);
        host.Session.Preset.Name = "Après";

        Assert.Equal("Avant", (await pending).PresetName);
    }

    [Fact]
    public void Render_MasksTheSecretsResolvedForThePlan()
    {
        using var host = new TestHost();
        UseDomainJoin(host.Session, SecretValue.FromPlain(Secret));
        host.Session.Preset.Name = "Poste " + Secret;

        var plan = host.Get<BuildService>().CreatePlan();

        Assert.Contains(Secret, plan.Title);
        Assert.DoesNotContain(Secret, BuildService.Render(plan));
        Assert.Contains(SecretMasker.Mask, BuildService.Render(plan));
        Assert.Equal("a " + SecretMasker.Mask, BuildService.GetMasker(plan).Apply("a " + Secret));
    }

    [Fact]
    public async Task ExecuteAsync_MasksTheSecretsResolvedForThePlan()
    {
        var runner = new FakeProcessRunner().When(r => r.Arguments.Contains("/bavard", StringComparison.Ordinal), lines: ["mot de passe : " + Secret, "autre : jeton42"]);
        using var host = new TestHost(s => s.AddSingleton<IProcessRunner>(runner).AddSingleton<IFileSystem>(new FakeFileSystem()));
        UseDomainJoin(host.Session, SecretValue.FromPlain(Secret));
        var service = host.Get<BuildService>();
        var plan = service.CreatePlan();
        plan.Steps.Clear();
        plan.Issues.Clear();
        plan.Steps.Add(new PlanStep { Id = "t.1", Title = "Essai", Phase = PlanPhase.Prepare, Actions = [new RunProcessAction("outil.exe", "/bavard")] });
        var observer = new RecordingObserver();

        var result = await service.ExecuteAsync(plan, new ExecutionOptions { SensitiveValues = ["jeton42"] }, observer);

        Assert.True(result.Success, result.Error);
        Assert.Contains(observer.Lines, l => l.Contains(SecretMasker.Mask, StringComparison.Ordinal));
        Assert.DoesNotContain(observer.Lines, l => l.Contains(Secret, StringComparison.Ordinal) || l.Contains("jeton42", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_LimitsTheProcessorsOfTheSettings()
    {
        var runner = new FakeProcessRunner();
        using var host = new TestHost(s => s.AddSingleton<IProcessRunner>(runner).AddSingleton<IFileSystem>(new FakeFileSystem()));
        var service = host.Get<BuildService>();
        host.Session.Settings.Processors = 3;
        host.Session.SourcePath = @"D:\Images\install.wim";
        var plan = service.CreatePlan();
        plan.Steps.Clear();
        plan.Issues.Clear();
        plan.Steps.Add(new PlanStep { Id = "t.1", Title = "Essai", Phase = PlanPhase.Prepare, Actions = [new RunProcessAction("outil.exe", "/essai")] });

        Assert.True((await service.ExecuteAsync(plan)).Success);
        Assert.Equal(3, Assert.Single(runner.Requests, r => r.Arguments == "/essai").Processors);
    }

    [Fact]
    public void ExportScript_UsesTheToolsOfTheExecutor_AndMasksSecrets()
    {
        using var host = new TestHost(s => s.AddSingleton<IToolLocator>(new AdkTools()));
        UseDomainJoin(host.Session, SecretValue.FromPlain(Secret));
        var service = host.Get<BuildService>();
        var plan = service.CreatePlan();
        plan.Steps.Add(new PlanStep { Id = "t.1", Title = "Essai " + Secret, Phase = PlanPhase.Cleanup, Actions = [new MessageAction("Valeur " + Secret)] });

        var script = service.ExportScript(plan);

        Assert.Contains(AdkTools.Dism, script);
        Assert.DoesNotContain(Secret, script);
        Assert.Contains("$SensitiveContentDirectory", script);

        // Un outil choisi explicitement reste prioritaire.
        Assert.DoesNotContain(AdkTools.Dism, service.ExportScript(
            new BuildPlan { Title = "t", Layout = new WorkspaceLayout(@"C:\NTLike"), Steps = { new PlanStep { Id = "a", Title = "b", Phase = PlanPhase.Prepare, Actions = [new RemovePackagesAction(@"C:\m", ["x"])] } } },
            new ScriptExportOptions { Tools = DefaultToolLocator.Instance }));
    }

    [Fact]
    public void ExportScriptToFile_And_WriteSensitiveContentFiles_WriteUtf8WithBom()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ntlike-app-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var host = new TestHost();
            UseDomainJoin(host.Session, SecretValue.FromPlain(Secret));
            var service = host.Get<BuildService>();
            var plan = service.CreatePlan();
            var script = Path.Combine(directory, "export", "plan.ps1");

            service.ExportScriptToFile(plan, script);
            var written = BuildService.WriteSensitiveContentFiles(plan, Path.Combine(directory, "secrets"));

            byte[] bom = [0xEF, 0xBB, 0xBF];
            Assert.Equal(bom, File.ReadAllBytes(script)[..3]);
            Assert.DoesNotContain(Secret, File.ReadAllText(script));
            Assert.DoesNotContain(EncodedSecret, File.ReadAllText(script));
            Assert.Equal(BuildService.GetSensitiveParameters(plan).Count, written.Count);
            Assert.Contains(written, f => File.ReadAllText(f).Contains(EncodedSecret, StringComparison.Ordinal));
        }
        finally
        {
            TestFolder.Delete(directory);
        }
    }

    [Fact]
    public async Task CreateIsoPlanAsync_UsesTheIsoOptionsOfThePreset()
    {
        using var host = new TestHost();
        host.Session.Preset.Name = "Poste standard";
        host.Session.Preset.Output.IsoLabel = "POSTE";

        var plan = await host.Get<BuildService>().CreateIsoPlanAsync(@"D:\Support\Win11");

        Assert.Contains(plan.Steps, s => s.Phase == PlanPhase.Iso);
        Assert.Contains(@"Output\Poste standard.iso", BuildService.Render(plan));
        Assert.False(BuildService.IsPreview(plan));
    }

    [Fact]
    public void DescribeFinalInstallImage_ExplainsTheRenumbering()
    {
        using var host = new TestHost();
        var service = host.Get<BuildService>();
        Assert.Null(service.DescribeFinalInstallImage());

        host.Session.SourcePath = @"D:\ISO\Win11.iso";
        host.Session.Editions.Add(new WimImageInfo { Index = 1, Name = "Famille" });
        host.Session.Editions.Add(new WimImageInfo { Index = 4, Name = "Éducation" });
        host.Session.Editions.Add(new WimImageInfo { Index = 6, Name = "Pro" });
        host.Session.SelectedIndexes.Add(4);
        host.Session.SelectedIndexes.Add(6);
        host.Session.Preset.Output.RemoveOtherEditions = true;
        host.Session.Preset.Output.Compression = CompressionKind.Recovery;

        var image = service.DescribeFinalInstallImage();

        Assert.NotNull(image);
        Assert.Equal(InstallImageFormat.Esd, image.Format);
        Assert.True(image.IsRenumbered);
        Assert.Equal(1, image.FinalIndexOf(4));
        Assert.Equal(2, image.FinalIndexOf(6));
    }

    [Fact]
    public void ResolveIsoOutput_ExpandsTokens_WithOrWithoutASource()
    {
        using var host = new TestHost();
        host.Get<AppSettings>().WorkspaceRoot = @"E:\Atelier";
        host.Session.Preset.Name = "Poste";
        var service = host.Get<BuildService>();

        Assert.Equal(@"E:\Atelier\Output\Poste.iso", service.ResolveIsoOutput().Path);

        host.Session.SourcePath = @"D:\ISO\Win11.iso";
        host.Session.Preset.Output.IsoPath = @"{output}\essai";
        Assert.Equal(@"E:\Atelier\Output\essai.iso", service.ResolveIsoOutput().Path);

        host.Session.Preset.Output.IsoPath = @"{mount}\essai.iso";
        Assert.NotNull(service.ResolveIsoOutput().Error);
    }

    [Fact]
    public void UiSecretResolver_PromptsThroughTheDialogService()
    {
        var dialogs = new FakeDialogService();
        dialogs.SecretAnswers.Enqueue("s3cret");
        var resolver = UiSecretResolver.Create([], dialogs);

        Assert.Equal("s3cret", resolver.Resolve(SecretValue.PromptAtBuild("Mot de passe du compte de jonction"), "Jonction"));
    }

    private const string Secret = "S3cret-de-jonction!";

    /// <summary>Forme du secret dans le fichier lu par un script d'un module.</summary>
    private static readonly string EncodedSecret = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Secret));

    private static void UseDomainJoin(ProjectSession session, SecretValue password)
    {
        session.SourcePath = @"D:\Images\install.wim";
        var domain = session.Preset.Domain;
        domain.Mode = DomainJoinMode.PostSetup;
        domain.Domain = "entreprise.local";
        domain.Username = "jonction";
        domain.Password = password;
    }

    private sealed class AdkTools : IToolLocator
    {
        public const string Dism = @"C:\ADK\Deployment Tools\amd64\DISM\dism.exe";

        public string DismPath => Dism;

        public string RegPath => "reg.exe";

        public string PowerShellPath => "powershell.exe";

        public string? OscdimgPath => null;

        public string? WinPEAddonPath => null;
    }

    private sealed class RecordingObserver : IExecutionObserver
    {
        public List<string> Lines { get; } = new();

        public void StepStarted(PlanStep step, int stepNumber, int stepCount)
        {
        }

        public void ActionStarted(PlanStep step, PlanAction action)
        {
        }

        public void Output(string line) => Lines.Add(line);

        public void Progress(double percent)
        {
        }

        public void Warning(string message) => Lines.Add(message);

        public void StepCompleted(PlanStep step, StepResult result)
        {
        }
    }

    [Fact]
    public async Task OnlineUpdates_AreDownloadedForARealPlan_AndOnlyNamedInAPreview()
    {
        using var host = new TestHost();
        var workspace = OpenWithOnlineUpdates(host);
        try
        {
            var service = host.Get<BuildService>();

            var preview = await service.CreatePlanAsync(preview: true);
            Assert.Contains(preview.Issues, i => i.Code == "NTL-UPD-023");
            Assert.Empty(host.UpdateCatalog.Searches);

            var plan = await service.CreatePlanAsync();
            Assert.Equal([FakeUpdateCatalog.Lcu, "windows11.0-kb5043080-x64.msu"], host.UpdateCatalog.Transfers);
            Assert.DoesNotContain(plan.Issues, i => i.Code is "NTL-UPD-023" or "NTL-UPD-025");
            Assert.Contains(plan.Steps, s => s.Title.Contains("KB5072033", StringComparison.Ordinal));
            Assert.False(BuildService.IsPreview(plan));
            Assert.Empty(host.Session.Preset.Updates.Packages);
            Assert.Contains(host.Get<ActivityLog>().Entries, e => e.Message.Contains("KB5072033", StringComparison.Ordinal));

            // L'aperçu suivant montre les fichiers téléchargés, sans réseau.
            var searches = host.UpdateCatalog.Searches.Count;
            preview = await service.CreatePlanAsync(preview: true);
            Assert.Contains(preview.Steps, s => s.Title.Contains("KB5072033", StringComparison.Ordinal));
            Assert.Equal(searches, host.UpdateCatalog.Searches.Count);
        }
        finally
        {
            TestFolder.Delete(workspace);
        }
    }

    [Fact]
    public async Task OnlineUpdates_WithoutNetwork_GiveOneErrorAndAPlan()
    {
        using var host = new TestHost();
        var workspace = OpenWithOnlineUpdates(host);
        try
        {
            host.UpdateCatalog.Failure = new UpdateCatalogException(CatalogErrorKind.Network, "Catalogue injoignable.", "https://catalogue.test/");
            var plan = await host.Get<BuildService>().CreatePlanAsync();
            var error = Assert.Single(plan.Issues, i => i.Code == "NTL-UPD-025");
            Assert.NotNull(error.Detail);
            Assert.NotEmpty(plan.Steps);
        }
        finally
        {
            TestFolder.Delete(workspace);
        }
    }

    [Fact]
    public async Task OnlineUpdates_AreCancelledFromTheStatusBar()
    {
        using var host = new TestHost();
        var workspace = OpenWithOnlineUpdates(host);
        try
        {
            var busy = host.Get<BusyService>();
            using var cancellation = new CancellationTokenSource();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.UpdateCatalog.BeforeTransfer = token =>
            {
                started.TrySetResult();
                return Task.Delay(Timeout.Infinite, token);
            };
            using (busy.Begin("Construction du plan…", cancellation))
            {
                var plan = host.Get<BuildService>().CreatePlanAsync(cancellationToken: cancellation.Token);
                await started.Task;
                Assert.True(busy.CanCancel);
                Assert.Contains("KB5072033", busy.Message);
                busy.CancelCommand.Execute(null);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plan);
            }

            Assert.False(busy.CanCancel);
            Assert.False(busy.IsBusy);
        }
        finally
        {
            TestFolder.Delete(workspace);
        }
    }

    private static string OpenWithOnlineUpdates(TestHost host)
    {
        var workspace = Directory.CreateTempSubdirectory("ntlike-build-").FullName;
        host.Get<AppSettings>().WorkspaceRoot = workspace;
        host.Session.SourcePath = @"D:\Images\install.wim";
        var edition = new WimImageInfo { Index = 6, Name = "Windows 11 Professionnel", Architecture = ImageArchitecture.Amd64, Build = 26100, EditionId = "Professional" };
        host.Session.Editions.Add(edition);
        host.Session.SelectedEdition = edition;
        host.Session.Preset.Updates.Online = new OnlineUpdateOptions { Enabled = true, Kinds = [UpdateKind.Cumulative] };
        return workspace;
    }
}
