using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Ce qu'un vrai plan écrit dans sa source modifiée sur place : une coupure à ces étapes-là ne dit rien d'un remplacement.</summary>
public sealed class SourceUseTests
{
    // L'apostrophe est doublée dans un script ; « D:\Win11 », d'où viennent des fichiers du preset, n'est pas « D:\Win ».
    [Theory]
    [InlineData(@"D:\Win")]
    [InlineData(@"D:\L'image et l’autre")]
    [InlineData(@"E:\")]
    public void The_steps_that_write_into_a_media_folder_are_known(string folder)
    {
        var plan = Build(new BuildRequest { SourcePath = folder, SourceKind = SourceKind.MediaFolder, CopySourceToWorkspace = false });

        // « media.verify » et la commande de l'utilisateur comptent : rien ne dit qu'elles ne font que lire. Montages, ISO et kit ne font que lire.
        Assert.Equal(
            [
                "global:media.verify", "global:install.prepare",
                "install#1:resume-point", "install#1:commit", "install#1:unmount", "install#2:resume-point", "install#2:commit", "install#2:unmount",
                "global:install.rename", "global:install.export", "global:install.split",
                "boot#1:commit", "boot#1:unmount", "boot#2:commit", "boot#2:unmount", "global:boot.rebuild",
                "global:unattend.media", "global:media-content", "global:command", "global:iso.bootfiles",
            ],
            Writing(plan));
    }

    [Fact]
    public void The_steps_that_write_into_an_image_file_are_known()
    {
        var plan = Build(new BuildRequest { SourcePath = @"D:\Win\install.wim", SourceKind = SourceKind.Wim });

        Assert.Equal(
            [
                "install#1:resume-point", "install#1:commit", "install#1:unmount", "install#2:resume-point", "install#2:commit", "install#2:unmount",
                "global:install.rename", "global:install.export", "global:install.split",
                "global:command",
            ],
            Writing(plan));
    }

    private static List<string> Writing(BuildPlan plan)
    {
        Assert.True(plan.Contents!.ModifiesSource);
        return [.. plan.Steps.Where(s => SourceUse.Writes(plan, s, plan.Contents.SourcePath)).Select(s => StepFingerprint.Name(s.Id))];
    }

    private static BuildPlan Build(BuildRequest request)
    {
        (request.WorkspaceRoot, request.Indexes, request.Timestamp) = (TestContexts.Workspace, [1, 2], TestContexts.FixedTime);
        return new PlanBuilder().Build(
            new Preset
            {
                Name = "Poste",
                Build = { ResumePoint = ResumePointKind.Copy },
                BootImage = { Enabled = true },
                Updates = { Packages = [new UpdatePackage { Path = @"D:\Win11\windows11.0-kb5072033-x64.msu" }] },
                Settings = { Appearance = new AppearanceOptions { Wallpaper = @"D:\Win11\fond.jpg" } },
                Media = new MediaOptions { Files = [new MediaFile { Source = @"D:\p\outils", Destination = "outils" }], RemovePaths = ["support"], SetupProductKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T" },
                Unattend = { Enabled = true },
                Commands = [new BuildCommandItem { Name = "Support", Stage = BuildStage.MediaReady, Kind = BuildCommandKind.PowerShell, Path = @"D:\p\support.ps1" }],
                Output = { CreateIso = true, SplitImage = true, Renames = [new EditionRename { Index = 1, Name = "Poste" }] },
                Deployment = { Wds = { Enabled = true }, Network = { Enabled = true } },
            },
            request);
    }
}
