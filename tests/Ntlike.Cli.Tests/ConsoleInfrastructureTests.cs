using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Testing;

namespace Ntlike.Cli.Tests;

public class ConsoleInfrastructureTests
{
    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(120, true)]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    public void ApplyWidth_FixesUnusableOrRedirectedWidth(int detected, bool redirected)
    {
        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new FixedWidthOutput(writer, detected) });

        ConsoleFactory.ApplyWidth(console.Profile, redirected);
        console.WriteLine("texte complet");

        Assert.Equal(ConsoleFactory.FallbackWidth, console.Profile.Width);
        Assert.Contains("texte complet", writer.ToString());
    }

    [Fact]
    public void ApplyWidth_KeepsTheWidthOfAnInteractiveTerminal()
    {
        var profile = new TestConsole().Profile;
        profile.Width = 120;

        ConsoleFactory.ApplyWidth(profile, outputRedirected: false);

        Assert.Equal(120, profile.Width);
    }

    [Fact]
    public void Create_RedirectedConsoleIsWidePlainAndNotInteractive()
    {
        using var writer = new StringWriter();

        var console = ConsoleFactory.Create(writer, outputRedirected: true, inputRedirected: false);
        console.MarkupLine("[red]Erreur[/] en couleur");

        Assert.Equal(ConsoleFactory.FallbackWidth, console.Profile.Width);
        Assert.False(console.Profile.Capabilities.Ansi);
        Assert.False(console.Profile.Capabilities.Interactive);
        Assert.Equal("Erreur en couleur\n", writer.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Create_ConsoleIsNotInteractiveWhenTheInputIsRedirected()
    {
        using var writer = new StringWriter();

        Assert.False(ConsoleFactory.Create(writer, outputRedirected: false, inputRedirected: true).Profile.Capabilities.Interactive);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public void Prompts_UseTheErrorConsoleOnlyWhenTheOutputIsRedirected(bool outputInteractive, bool errorInteractive, bool expectedOnError)
    {
        var output = new TestConsole();
        output.Profile.Capabilities.Interactive = outputInteractive;
        var error = new TestConsole();
        error.Profile.Capabilities.Interactive = errorInteractive;

        Assert.Same(expectedOnError ? error : output, new ErrorConsole(error).ForPrompts(output));
    }

    [Fact]
    public void WriteFull_NeverCutsPathsWhenRedirected()
    {
        var console = new TestConsole(); // largeur 80
        var path = @"\\serveur\partage\" + string.Join('\\', Enumerable.Repeat("dossier", 30)) + @"\install.wim";
        var table = ConsoleOutput.CreateTable("Chemin", "Code").AddTextRow(path, "NTL-MEDIA-001");

        console.WriteFull(table);
        console.WriteMarkupLine($"Écrit : [bold]{path}[/]");
        console.WriteRawLine(path + "[/]");

        Assert.Equal(3, console.Output.Split(path).Length - 1);
        Assert.Contains("NTL-MEDIA-001", console.Output);
        Assert.Equal(80, console.Profile.Width);
    }

    [Fact]
    public void WriteJson_UsesStableCamelCaseNamesWithoutEscapingAccents()
    {
        var console = new TestConsole();

        console.WriteJson(new { NomComplet = "Édition [1]", Vide = (string?)null, Gravite = Ntlike.Core.Validation.IssueSeverity.Warning });

        Assert.Contains("\"nomComplet\": \"Édition [1]\"", console.Output);
        Assert.Contains("\"gravite\": \"warning\"", console.Output);
        Assert.DoesNotContain("vide", console.Output);
    }

    [Fact]
    public void Cancellation_FirstRequestCancelsGracefullyThenLetsTheProcessStop()
    {
        var messages = new List<string>();
        using var cancellation = new ConsoleCancellation(messages.Add, listen: false);

        Assert.False(cancellation.Token.IsCancellationRequested);
        Assert.True(cancellation.Request());
        Assert.True(cancellation.Token.IsCancellationRequested);
        Assert.False(cancellation.Request());
        Assert.Contains("retour arrière", Assert.Single(messages));
    }

    [Theory]
    [InlineData("Unknown command 'foo'.", "Commande inconnue : « foo ».")]
    [InlineData("Unknown option 'what-iff'.", "Option inconnue : « what-iff ».")]
    [InlineData("Command 'plan' is missing required argument 'preset'.", "Argument obligatoire manquant : « preset » (commande « plan »).")]
    [InlineData("Option 'source' is defined but no value has been provided.", "L'option « source » attend une valeur.")]
    [InlineData("Autre message", "Autre message")]
    [InlineData("", "Ligne de commande invalide.")]
    public void ParserMessages_AreTranslated(string message, string expected) =>
        Assert.Equal(expected, ParserMessages.Translate(message));

    [Fact]
    public void ExceptionHandler_MapsExceptionsToExitCodes()
    {
        Assert.Equal(ExitCodes.NotElevated, Handle(new CliException(ExitCodes.NotElevated, "Refusé", "Relancez."), out var text));
        Assert.Contains("Refusé", text);
        Assert.Contains("Relancez.", text);
        Assert.Equal(ExitCodes.Cancelled, Handle(new OperationCanceledException(), out text));
        Assert.Contains("Opération annulée.", text);
        Assert.Equal(ExitCodes.ExecutionFailed, Handle(new DismException("échec", 740, null, string.Empty, "Relancez en administrateur."), out text));
        Assert.Contains("740", text);
        Assert.Contains("Relancez en administrateur.", text);
        Assert.Equal(ExitCodes.RemoteServiceFailed, Handle(new FogCertificateException("Empreinte différente"), out _));
        Assert.Equal(ExitCodes.RemoteServiceFailed, Handle(new HttpRequestException("Hôte introuvable"), out _));
        Assert.Equal(ExitCodes.Error, Handle(new SecretResolutionException("Variable absente"), out _));
        Assert.Equal(ExitCodes.Error, Handle(new IOException("Disque plein"), out _));
    }

    [Fact]
    public void ExceptionHandler_ShowsTheStackOnlyInDebugMode()
    {
        var console = new TestConsole();
        ExceptionHandler.Handle(new InvalidOperationException("panne [rouge]"), console, debug: false);
        Assert.Contains("panne [rouge]", console.Output);
        Assert.DoesNotContain(nameof(InvalidOperationException), console.Output);

        ExceptionHandler.Handle(new InvalidOperationException("panne"), console, debug: true);
        Assert.Contains(nameof(InvalidOperationException), console.Output);
    }

    [Fact]
    public void Observer_LabelsEveryOutcomeAndMasksKnownSecrets()
    {
        var console = new TestConsole();
        var observer = new ConsoleExecutionObserver(console, verbose: true, new SecretMasker(["M0tDeP@sse"]));
        var step = new PlanStep { Id = "fog:001", Title = "Envoi vers FOG" };

        observer.StepStarted(step, 1, 2);
        observer.ActionStarted(step, new RunProcessAction("outil.exe", "positionnel M0tDeP@sse"));
        observer.Output("réponse M0tDeP@sse");
        observer.Warning("attention M0tDeP@sse");
        observer.StepCompleted(step, new StepResult { StepId = step.Id, Title = step.Title, Outcome = StepOutcome.Failed, Error = "refus M0tDeP@sse" });
        observer.StepCompleted(step, new StepResult { StepId = step.Id, Title = step.Title, Outcome = StepOutcome.NotRun });
        observer.StepCompleted(step, new StepResult { StepId = step.Id, Title = step.Title, Outcome = StepOutcome.Skipped });

        Assert.DoesNotContain("M0tDeP@sse", console.Output);
        Assert.Contains("Exécuter outil.exe", console.Output);
        Assert.Contains("Étape en échec", console.Output);
        Assert.Contains("Étape non exécutée : Envoi vers FOG", console.Output);
        Assert.Contains("Étape ignorée : Envoi vers FOG", console.Output);
    }

    [Theory]
    [InlineData(0.85, "850 ms")]
    [InlineData(12.4, "12 s")]
    [InlineData(185, "3 min 05 s")]
    [InlineData(3725, "1 h 02 min")]
    public void DurationText_IsReadable(double seconds, string expected) =>
        Assert.Equal(expected, DurationText.Format(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void UnknownCommandAndOption_AreFrenchUsageErrorsOnStandardError()
    {
        using var host = new CliTestHost();

        var command = host.Run("inconnue");
        Assert.Equal(ExitCodes.InvalidArguments, command.ExitCode);
        Assert.Empty(command.Output);
        Assert.Contains("Commande inconnue : « inconnue ».", command.Errors);

        var option = host.Run("version", "--tout");
        Assert.Equal(ExitCodes.InvalidArguments, option.ExitCode);
        Assert.Contains("Option inconnue : « tout ».", option.Errors);
    }

    [Fact]
    public void Help_IsFrench()
    {
        using var host = new CliTestHost();

        var result = host.Run("--help");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("UTILISATION:", result.Output);
        Assert.Contains("version", result.Output);
    }

    private static int Handle(Exception exception, out string output)
    {
        var console = new TestConsole();
        var code = ExceptionHandler.Handle(exception, console, debug: false);
        output = console.Output;
        return code;
    }

    /// <summary>Sortie dont la largeur détectée est imposée (–1 ou 0 sans terminal).</summary>
    private sealed class FixedWidthOutput(TextWriter writer, int width) : IAnsiConsoleOutput
    {
        public TextWriter Writer => writer;

        public bool IsTerminal => false;

        public int Width => width;

        public int Height => 25;

        public void SetEncoding(System.Text.Encoding encoding)
        {
        }
    }
}
