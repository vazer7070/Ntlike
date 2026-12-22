using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Spectre.Console.Testing;

namespace Ntlike.Cli.Tests;

public class InfrastructureTests
{
    [Fact]
    public void BuildSettings_RequiresSourceAndPositiveIndexes()
    {
        Assert.False(new BuildSettings { PresetPath = "p.json" }.Validate().Successful);
        Assert.False(new BuildSettings { PresetPath = "p.json", Source = "a.iso", Indexes = [0] }.Validate().Successful);
        Assert.False(new BuildSettings { PresetPath = "p.json", Source = "a.wim", Indexes = [1, 2], MountedDirectory = "m" }.Validate().Successful);
        Assert.True(new BuildSettings { PresetPath = "p.json", Source = "a.iso", Indexes = [6] }.Validate().Successful);
    }

    [Fact]
    public void BuildSettings_ToRequestMapsEveryOption()
    {
        var settings = new BuildSettings
        {
            PresetPath = "p.json",
            Source = @"D:\ISO\Win11.iso",
            Indexes = [6, 1, 6],
            Workspace = @"E:\Atelier",
            InPlace = true,
            IsoOutput = @"E:\Sortie\win.iso",
        };

        var request = settings.ToRequest(presetDirectory: @"D:\Presets");

        Assert.Equal(@"D:\ISO\Win11.iso", request.SourcePath);
        Assert.Equal([1, 6], request.Indexes);
        Assert.Equal(@"E:\Atelier", request.WorkspaceRoot);
        Assert.False(request.CopySourceToWorkspace);
        Assert.Equal(@"E:\Sortie\win.iso", request.IsoOutputPath);
        Assert.Equal(@"D:\Presets", request.PresetDirectory);
        Assert.Equal(SourceKind.Iso, request.ResolveSourceKind());
    }

    [Fact]
    public void ConsoleObserver_PrintsStepsWarningsAndOutcomes()
    {
        var console = new TestConsole();
        var observer = new ConsoleExecutionObserver(console, verbose: true);
        var step = new PlanStep { Id = "install#1:mount:001", Title = "Montage de l'édition 1" };

        observer.StepStarted(step, 1, 3);
        observer.ActionStarted(step, new WriteTextFileAction(@"C:\x\unattend.xml", "secret") { Sensitive = true });
        observer.Output("[==== 40.0% ]");
        observer.Progress(42);
        observer.Warning("Rien à supprimer");
        observer.StepCompleted(step, new StepResult { StepId = step.Id, Title = step.Title, Outcome = StepOutcome.Succeeded });

        var text = console.Output;
        Assert.Contains("(1/3)", text);
        Assert.Contains("Montage de l'édition 1", text);
        Assert.Contains(@"Écrire C:\x\unattend.xml (UTF-8, contenu sensible)", text);
        Assert.DoesNotContain("secret\n", text);
        Assert.Contains("40 %", text);
        Assert.Contains("Avertissement", text);
        Assert.Contains("réussie", text);
    }

    [Fact]
    public void ConsoleSecretResolver_RefusesToPromptWhenNotInteractive()
    {
        var console = new TestConsole();
        var resolver = ConsoleSecretResolver.Create(console, []);

        Assert.Throws<SecretResolutionException>(() => resolver.Resolve(SecretValue.PromptAtBuild("Mot de passe"), "Jonction"));
        Assert.Equal("clair", resolver.Resolve(SecretValue.FromPlain("clair"), "Essai"));
    }

    [Fact]
    public void ConsoleSecretResolver_PromptsWhenInteractive()
    {
        var console = new TestConsole().Interactive();
        console.Input.PushTextWithEnter("s3cret");
        var resolver = ConsoleSecretResolver.Create(console, []);

        Assert.Equal("s3cret", resolver.Resolve(SecretValue.PromptAtBuild("Mot de passe"), "Jonction"));
    }
}
