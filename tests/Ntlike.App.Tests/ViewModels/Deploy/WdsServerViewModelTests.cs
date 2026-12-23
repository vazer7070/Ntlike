using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Deploy;

namespace Ntlike.App.Tests.ViewModels.Deploy;

public sealed class WdsServerViewModelTests
{
    [Fact]
    public void TheStatusIsReadOnlyOnDemand() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        await host.WdsPage.OnActivatedAsync();
        var server = host.WdsPage.Server;
        Assert.Empty(host.Server.Reads);
        Assert.Equal("Non lu", server.StateText);

        await server.ReadCommand.ExecuteAsync(null);
        Assert.Equal([null], host.Server.Reads);
        Assert.Equal((WdsServerState.Ready, "En service"), (server.State, server.StateText));
        Assert.Equal("SRV-WDS, Windows Server 2022 Standard, build 20348.4529", server.SystemText);
        Assert.Single(server.InstallImages);
        Assert.Single(server.BootImages);

        server.Server.Text = " srv2 ";
        Assert.Equal(WdsServerState.Unknown, server.State);
        Assert.Empty(server.InstallImages);
        await server.ReadCommand.ExecuteAsync(null);
        Assert.Equal("srv2", host.Server.Reads[^1]);
    });

    [Theory]
    [InlineData(false, null, null, "Rôle absent")]
    [InlineData(true, "Stopped", null, "Non initialisé")]
    [InlineData(true, "Stopped", @"D:\RemoteInstall", "Arrêté")]
    public void AnIncompleteServerIsNamed(bool installed, string? service, string? folder, string expected) => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        host.Server.Status = new WdsServerStatus { Installed = installed, Service = service, RootFolder = folder };
        var server = host.WdsPage.Server;
        await server.ReadCommand.ExecuteAsync(null);
        Assert.Equal((WdsServerState.Incomplete, expected), (server.State, server.StateText));
    });

    [Fact]
    public void AFailedReadShowsItsReasonWithoutADialog() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        host.Server.Failure = new SourceOperationException("Aucune réponse.", "WinRM");
        var server = host.WdsPage.Server;
        await server.ReadCommand.ExecuteAsync(null);
        Assert.Equal((WdsServerState.Failed, "Aucune réponse.", "WinRM"), (server.State, server.Error, server.ErrorDetail));
        Assert.Empty(host.Dialogs.Messages);

        host.Server.Failure = null;
        await server.ReadCommand.ExecuteAsync(null);
        Assert.Null(server.Error);
    });

    [Fact]
    public void ChangingTheServerCancelsTheReading() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        host.Server.Gate = new TaskCompletionSource();
        var server = host.WdsPage.Server;
        server.ReadCommand.Execute(null);
        Assert.Equal(WdsServerState.Reading, server.State);
        server.Server.Text = "autre";
        host.Server.Gate.SetResult();
        await server.Completion;
        Assert.Equal(WdsServerState.Unknown, server.State);
        Assert.Null(server.Status);
    });

    [Fact]
    public void ImageCommandsRunWdsutilThenRefresh() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var server = host.WdsPage.Server;
        Assert.False(server.RemoveInstallCommand.CanExecute(null));
        await server.ReadCommand.ExecuteAsync(null);
        server.SelectedInstall = server.InstallImages[0];
        server.SelectedBoot = server.BootImages[0];
        Assert.True(server.RemoveInstallCommand.CanExecute(null));

        await server.DisableInstallCommand.ExecuteAsync(null);
        await server.RemoveInstallCommand.ExecuteAsync(null);
        await server.SetDefaultBootCommand.ExecuteAsync(null);
        Assert.Equal(
            [
                "/Set-Image \"/Image:Windows 11\" /ImageType:Install /ImageGroup:Postes /Filename:install.wim /Enabled:No",
                "/Remove-Image \"/Image:Windows 11\" /ImageType:Install /ImageGroup:Postes /Filename:install.wim",
                @"/Set-Server /BootImage:Boot\x64\Images\boot.wim /Architecture:x64uefi",
            ],
            host.Server.Commands.Take(3));
        Assert.Equal(4, host.Server.Reads.Count);
        Assert.NotNull(server.SelectedInstall);
        Assert.Equal("Terminé.", server.Output);
    });

    [Fact]
    public void DestructiveCommandsAskFirst() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        host.Dialogs.ConfirmAnswer = false;
        var server = host.WdsPage.Server;
        await server.ReadCommand.ExecuteAsync(null);
        server.SelectedInstall = server.InstallImages[0];
        server.SelectedBoot = server.BootImages[0];
        server.FreeCommand = "/Uninitialize-Server";
        foreach (var command in new IAsyncRelayCommand[]
        {
            server.RemoveInstallCommand, server.RemoveBootCommand, server.StopServiceCommand, server.InstallRoleCommand,
            server.BlockHandsFreeCommand, server.ShareDhcpPortCommand, server.RemoveTransmissionCommand, server.RunFreeCommand,
        })
        {
            await command.ExecuteAsync(null);
        }

        Assert.Empty(host.Server.Commands);
        Assert.Equal(8, host.Dialogs.Messages.Count(m => m.Kind == "confirm"));
    });

    [Fact]
    public void AFailedCommandShowsTheOutputOfWdsutil() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        host.Server.Failure = new SourceOperationException("wdsutil a échoué (code 5).", "Accès refusé.");
        var server = host.WdsPage.Server;
        await server.StartServiceCommand.ExecuteAsync(null);
        Assert.Equal("Accès refusé.", server.Output);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "error");
        Assert.True(server.StartServiceCommand.CanExecute(null));
    });

    [Fact]
    public void ACommandCanBeCancelled() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        host.Server.Gate = new TaskCompletionSource();
        var page = host.WdsPage;
        var run = page.Server.StartServiceCommand.ExecuteAsync(null);
        Assert.True(page.Operation.IsRunning);
        Assert.False(page.Server.StopServiceCommand.CanExecute(null));
        page.Operation.CancelCommand.Execute(null);
        await run;
        Assert.Empty(host.Server.Commands);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
        Assert.True(page.Server.StopServiceCommand.CanExecute(null));
    });

    [Fact]
    public void PreparationCommandsUseTheAnswers() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var server = host.WdsPage.Server;
        host.Dialogs.TextAnswers.Enqueue(@"D:\Remote Install");
        await server.InitializeCommand.ExecuteAsync(null);
        host.Dialogs.TextAnswers.Enqueue(null);
        await server.InitializeCommand.ExecuteAsync(null);
        server.NewGroup = " Postes neufs ";
        await server.AddGroupCommand.ExecuteAsync(null);
        await server.InstallRoleCommand.ExecuteAsync(null);
        Assert.Contains("Redémarrage", server.Output, StringComparison.Ordinal);
        Assert.Equal([@"/Initialize-Server ""/RemInst:D:\Remote Install""", "/Add-ImageGroup \"/ImageGroup:Postes neufs\"", "rôle"], host.Server.Commands);
        Assert.Equal(string.Empty, server.NewGroup);
    });

    /// <summary>WDS et DHCP sur le même ordinateur : le conflit est montré et corrigé ; une initialisation l'évite.</summary>
    [Fact]
    public void ADhcpServerOnTheSameComputerKeepsItsPort() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var server = host.WdsPage.Server;
        await server.ReadCommand.ExecuteAsync(null);
        Assert.False(server.IsDhcpBlocked);

        host.Server.Status = FakeWdsServer.Ready() with { HasDhcpServer = true, ListensOnDhcpPort = true };
        await server.ReadCommand.ExecuteAsync(null);
        Assert.True(server.IsDhcpBlocked);
        await server.ShareDhcpPortCommand.ExecuteAsync(null);

        host.Server.Status = host.Server.Status with { RootFolder = null };
        await server.ReadCommand.ExecuteAsync(null);
        Assert.False(server.IsDhcpBlocked);
        host.Dialogs.TextAnswers.Enqueue(@"D:\RemoteInstall");
        await server.InitializeCommand.ExecuteAsync(null);
        Assert.Equal(["port DHCP", @"/Initialize-Server /RemInst:D:\RemoteInstall", "port DHCP"], host.Server.Commands);
    });

    [Fact]
    public void PxeAnswerOnlySendsWhatChanges() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var server = host.WdsPage.Server;
        Assert.False(server.ApplyPxeCommand.CanExecute(null));
        server.AnswerClients = WdsAnswerClients.Known;
        await server.ApplyPxeCommand.ExecuteAsync(null);
        server.AnswerClients = null;
        server.OtherPrompt = WdsPxePrompt.NoPrompt;
        await server.ApplyPxeCommand.ExecuteAsync(null);
        Assert.Equal(["/Set-Server /AnswerClients:Known", "/Set-Server /PxePromptPolicy /New:NoPrompt"], host.Server.Commands);
    });

    [Fact]
    public void MulticastTransmissionsAreCreatedStartedAndRemoved() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var server = host.WdsPage.Server;
        await server.ReadCommand.ExecuteAsync(null);
        server.MulticastTime = "demain";
        Assert.NotNull(server.MulticastError);
        await server.CreateTransmissionCommand.ExecuteAsync(null);
        Assert.Empty(host.Server.Commands);

        server.MulticastTime = string.Empty;
        await server.CreateTransmissionCommand.ExecuteAsync(null);
        (server.MulticastTime, server.MulticastClients, server.MulticastName) = ("2026-12-24 20:30", "12", "Salle 4");
        Assert.Null(server.MulticastError);
        await server.CreateTransmissionCommand.ExecuteAsync(null);
        await server.StartTransmissionCommand.ExecuteAsync(null);
        await server.RemoveTransmissionCommand.ExecuteAsync(null);
        host.Server.Output = "Salle 4 : 3 clients";
        await server.ListTransmissionsCommand.ExecuteAsync(null);

        const string Image = "\"/Image:Windows 11\" /ImageType:Install /ImageGroup:Postes /Filename:install.wim";
        Assert.Equal(
            [
                $"/New-MulticastTransmission {Image} \"/FriendlyName:Windows 11\" /TransmissionType:AutoCast",
                $"/New-MulticastTransmission {Image} \"/FriendlyName:Salle 4\" /TransmissionType:ScheduledCast /Time:2026/12/24:20:30 /Clients:12",
                $"/Start-MulticastTransmission {Image}",
                $"/Remove-MulticastTransmission {Image} /Force",
                "/Get-AllMulticastTransmissions /Show:All",
            ],
            host.Server.Commands);
        Assert.Equal("Salle 4 : 3 clients", server.Output);
    });

    [Fact]
    public void AFreeCommandAcceptsTheProgramName() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var server = host.WdsPage.Server;
        Assert.False(server.RunFreeCommand.CanExecute(null));
        server.FreeCommand = "wdsutil.exe /Get-Server /Show:All";
        await server.RunFreeCommand.ExecuteAsync(null);
        Assert.Equal(["/Get-Server /Show:All"], host.Server.Commands);
        server.CloseOutputCommand.Execute(null);
        Assert.Null(server.Output);
    });
}
