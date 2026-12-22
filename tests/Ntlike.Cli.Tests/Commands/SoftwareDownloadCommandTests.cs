using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Imaging;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

/// <summary><c>software download</c> : logiciels récupérés sans construire l'image, à la main ou par un script exporté.</summary>
public sealed class SoftwareDownloadCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public SoftwareDownloadCommandTests() => _host.Updates.Add(1, "Fichiers", "2026-12-01", "agent.exe", "outil.msi");

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void OnlyTheEmbeddedSoftwareIsDownloaded_OncePerDay()
    {
        var target = Path.Combine(_directory.Path, "logiciels");

        var first = _host.Run("software", "download", PresetFile(), "--directory", target, "--yes");
        var again = _host.Run("software", "download", PresetFile(), "--directory", target, "--yes");
        _host.Host.Now = _host.Host.Now.AddDays(1);
        var tomorrow = _host.Run("software", "download", PresetFile(), "--directory", target, "--yes");

        Assert.All([first, again, tomorrow], r => Assert.Equal(ExitCodes.Success, r.ExitCode));
        Assert.Equal("contenu de agent.exe", File.ReadAllText(Assert.Single(Directory.GetFiles(target, "agent.exe", SearchOption.AllDirectories))));
        Assert.Contains("Déjà récupéré", again.Output);
        Assert.Equal(["agent.exe", "outil.msi", "agent.exe", "outil.msi"], _host.Updates.Downloads);
        Assert.DoesNotContain("jeton", first.All);
    }

    [Fact]
    public void AnItemGoesStraightIntoTheRequestedFolder()
    {
        var target = Path.Combine(_directory.Path, "outil");

        var result = _host.Run("software", "download", PresetFile(), "--item", "3", "--directory", target, "--yes", "--workspace", _directory.Path);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.True(File.Exists(Path.Combine(target, "outil.msi")));
        Assert.Equal(["outil.msi"], _host.Updates.Downloads);
    }

    [Fact]
    public void Refusals()
    {
        var notEmbedded = _host.Run("software", "download", PresetFile(), "--item", "1", "--directory", _directory.Path, "--yes");
        var unattended = _host.Run("software", "download", PresetFile());
        var winget = _host.Run("software", "download", PresetFile(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Winget, PackageId = "Editeur.Outil", Embed = true }), "--directory", _directory.Path, "--yes");
        var item = _host.Run("software", "download", PresetFile(), "--item", "0");
        var architecture = _host.Run("software", "download", PresetFile(), "--architecture", "mips");

        Assert.Equal(ExitCodes.ValidationFailed, notEmbedded.ExitCode);
        Assert.Contains("embed", notEmbedded.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, unattended.ExitCode);
        Assert.Equal(ExitCodes.WindowsRequired, winget.ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, item.ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, architecture.ExitCode);
        Assert.Empty(_host.Updates.Downloads);
    }

    [Fact]
    public void WhatIf_NamesTheSourceWithoutItsParameters()
    {
        var result = _host.Run("software", "download", PresetFile(), "--what-if");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("https://fichiers.test/agent.exe", result.Output);
        Assert.DoesNotContain("jeton", result.All);
        Assert.Empty(_host.Updates.Downloads);
    }

    /// <summary>Les options écrites dans un script exporté sont celles de la commande.</summary>
    [Fact]
    public void TheOptionsOfTheExportedScriptAreAccepted()
    {
        var target = Path.Combine(_directory.Path, "dossier avec espaces");
        var action = new DownloadSoftwareAction(
            new SoftwareDownload { Index = 1, Name = "Agent", Directory = target, Url = "https://fichiers.test/agent.exe", FileName = "agent.exe", Architecture = ImageArchitecture.Arm64 }, "20261222");
        Assert.Equal($"--item 2 --directory \"{target}\" --architecture arm64", action.CommandOptions);

        var result = _host.Run([.. action.Command.Split(' '), "--item", "2", "--directory", target, "--architecture", "arm64", PresetFile(), "--yes", "--workspace", _directory.Path]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.True(File.Exists(Path.Combine(target, "agent.exe")));
    }

    private string PresetFile(params SoftwareItem[] software)
    {
        var preset = new Preset { Name = "Logiciels" };
        preset.PostSetup.Software.AddRange(software is { Length: > 0 }
            ? software
            :
            [
                new SoftwareItem { Name = "Copié", Source = @"D:\Logiciels\copie.exe" },
                new SoftwareItem { Name = "Agent", Source = "https://fichiers.test/agent.exe?jeton=123", Arguments = "/S", Embed = true },
                new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = "https://fichiers.test/outil.msi", Embed = true },
            ]);
        return _directory.Save(preset);
    }
}
