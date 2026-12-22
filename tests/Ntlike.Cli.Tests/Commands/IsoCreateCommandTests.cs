using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

public sealed class IsoCreateCommandTests : IDisposable
{
    private const string Media = @"D:\Support";
    private const string Iso = @"D:\ISO\Win11-perso.iso";

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();
    private readonly List<string> _scripts = [];

    public IsoCreateCommandTests()
    {
        _host.Dism.Images = [TestPresets.Edition(1)];
        _host.Files.Add(Media + @"\sources\install.wim").Add(Media + @"\sources\boot.wim");
        _host.Runner.Handler = _ =>
        {
            // Les scripts temporaires sont supprimés après l'exécution : ils sont relus pendant l'appel.
            _scripts.AddRange(_host.Files.Files.Values.Where(content => content.Contains("$NtlIsoPath", StringComparison.Ordinal)));
            return FakeProcessRunner.Ok();
        };
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Create_RunsTheStepsAndPrintsTheResult()
    {
        var result = Create("--label", "WIN11_PERSO", "--no-prompt");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Création de l'ISO terminée", result.Output);
        Assert.Contains($"ISO créé : {Iso}", result.Output);
        Assert.Contains("Journal : ", result.Output);
        Assert.True(File.Exists(_directory.File("iso.log")));

        // Certificat « auto » : boot.wim est monté en lecture seule, puis démonté sans enregistrer.
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Mount-Image", StringComparison.Ordinal) && r.Arguments.Contains("/ReadOnly", StringComparison.Ordinal));
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("/Unmount-Image", StringComparison.Ordinal) && r.Arguments.Contains("/Discard", StringComparison.Ordinal));
        var script = Assert.Single(_scripts.Distinct());
        Assert.Contains(Iso, script);
        Assert.Contains("WIN11_PERSO", script);
        Assert.StartsWith(@"C:\NTLike\", Assert.Single(_host.Dism.CreatedWith).ScratchDirectory);
    }

    [Fact]
    public void Pca2011_NeitherMountsBootWimNorNeedsAdministratorRights()
    {
        using var user = CliTestHost.Windows(elevated: false);
        user.Files.Add(Media + @"\sources\install.wim");
        user.Runner.Handler = _ => FakeProcessRunner.Ok();

        var refused = user.Run(Arguments());
        var accepted = user.Run([.. Arguments(), "--certificate", "pca2011", "--boot", "uefi"]);

        Assert.Equal(ExitCodes.NotElevated, refused.ExitCode);
        Assert.Contains("fichiers de démarrage 2023", refused.Errors);
        Assert.Equal(ExitCodes.Success, accepted.ExitCode);
        Assert.NotEmpty(user.Runner.Requests);
        Assert.DoesNotContain(user.Runner.Requests, r => r.Arguments.Contains("/Mount-Image", StringComparison.Ordinal));
        Assert.Empty(user.Dism.Calls);
    }

    [Fact]
    public void WhatIf_SimulatesOnAnySystem()
    {
        using var linux = new CliTestHost();

        var result = linux.Run("iso", "create", Media, "-o", Iso, "--boot", "UEFI", "--certificate", "UefiCa2023", "--what-if");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Simulation terminée", result.Output);
        Assert.Contains("contenu non vérifié", result.Output);
        Assert.Contains("NTL-ISO-010", result.Output);
        Assert.Contains($"Création de {Iso}", result.Output);
        Assert.DoesNotContain("ISO créé", result.Output);
        Assert.Empty(linux.Runner.Requests);
        Assert.Empty(linux.Files.Files);
        Assert.Empty(linux.Files.Directories);
    }

    [Fact]
    public void WithoutWhatIf_OtherSystemsAreRefused()
    {
        using var linux = new CliTestHost();

        var result = linux.Run("iso", "create", Media, "-o", Iso);

        Assert.Equal(ExitCodes.WindowsRequired, result.ExitCode);
        Assert.Contains("--what-if", result.Errors);
    }

    [Fact]
    public void LocalMediaFolder_IsVerified()
    {
        using var linux = new CliTestHost();
        var missing = linux.Run("iso", "create", _directory.File("absent"), "-o", Iso, "--what-if");
        _directory.Write(Path.Combine("vide", "lisezmoi.txt"), "x");
        var empty = linux.Run("iso", "create", _directory.File("vide"), "-o", Iso, "--what-if");
        _directory.Write(Path.Combine("support", "sources", "install.wim"), "x");
        var withoutBoot = linux.Run("iso", "create", _directory.File("support"), "-o", Iso, "--what-if");
        var inside = linux.Run("iso", "create", _directory.File("support"), "-o", _directory.File(Path.Combine("support", "win.iso")), "--what-if");

        Assert.Equal(ExitCodes.ValidationFailed, missing.ExitCode);
        Assert.Contains("NTL-MEDIA-002", missing.Output);
        Assert.Contains("l'ISO n'est pas créé : 1 erreur", missing.Errors);
        Assert.Equal(ExitCodes.ValidationFailed, empty.ExitCode);
        Assert.Contains("NTL-MEDIA-003", empty.Output);
        Assert.Equal(ExitCodes.Success, withoutBoot.ExitCode);
        Assert.Contains("NTL-MEDIA-011", withoutBoot.Output);
        Assert.Equal(ExitCodes.ValidationFailed, inside.ExitCode);
        Assert.Contains("NTL-ISO-005", inside.Output);
    }

    [Fact]
    public void Arm64Media_StartsWithUefiOnly()
    {
        var edition = TestPresets.Edition(1);
        edition.Architecture = ImageArchitecture.Arm64;
        _host.Dism.Images = [edition];

        var result = Create();

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("NTL-ISO-008", result.Output);
    }

    [Fact]
    public void UnreadableMedia_IsReportedAndTheIsoIsStillCreated()
    {
        _host.Dism.Failure = new DismException("Fichier endommagé.", 13, "0x8007000D", string.Empty);

        var result = Create("--certificate", "pca2011");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Architecture du support non lue : Fichier endommagé.", result.Output);
    }

    [Fact]
    public void UnreadableBootImage_IsAWarningWithAutoAndAFailureWithUefiCa2023()
    {
        _host.Runner.Handler = r => r.Arguments.Contains("/Mount-Image", StringComparison.Ordinal)
            ? new ProcessResult(5, "Error: 5\nAccès refusé.", string.Empty, TimeSpan.Zero)
            : FakeProcessRunner.Ok();

        var automatic = Create();
        var forced = Create("--certificate", "uefica2023");

        Assert.Equal(ExitCodes.Success, automatic.ExitCode);
        Assert.Contains("Avertissement", automatic.Output);
        Assert.Contains("ISO créé", automatic.Output);
        Assert.Equal(ExitCodes.ExecutionFailed, forced.ExitCode);
        Assert.Contains("Création de l'ISO interrompue", forced.Output);
        Assert.DoesNotContain("ISO créé", forced.Output);
    }

    [Theory]
    [InlineData("--output est obligatoire", "iso", "create", Media)]
    [InlineData("--output est obligatoire", "iso", "create", Media, "-o", "support.img")]
    [InlineData("Étiquette « Été 2026 » non valide", "iso", "create", Media, "-o", Iso, "--label", "Été 2026")]
    [InlineData("Valeurs : bios-uefi, uefi", "iso", "create", Media, "-o", Iso, "--boot", "bios")]
    [InlineData("Valeurs : auto, pca2011, uefica2023", "iso", "create", Media, "-o", Iso, "--certificate", "2023")]
    [InlineData("--workspace", "iso", "create", Media, "-o", Iso, "--workspace", " ")]
    [InlineData("dossier", "iso", "create")]
    public void InvalidArguments_GiveExitCode2(string message, params string[] arguments)
    {
        var result = _host.Run(arguments);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(message, result.Errors);
        Assert.Empty(_host.Runner.Requests);
    }

    private string[] Arguments() => ["iso", "create", Media, "-o", Iso, "--log", _directory.File("iso.log")];

    private CliResult Create(params string[] options) => _host.Run([.. Arguments(), .. options]);
}
