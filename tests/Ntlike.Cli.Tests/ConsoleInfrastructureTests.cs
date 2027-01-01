using Ntlike.Cli.Reports;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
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
    [InlineData("Failed to convert '1,6' to Int32[]. Valid values are", "Valeur invalide : « 1,6 » (nombre entier attendu ; répétez l'option pour indiquer plusieurs valeurs).")]
    [InlineData("Failed to convert 'abc' to Nullable`1.", "Valeur invalide : « abc » (nombre entier attendu).")]
    [InlineData("Failed to convert 'abc' to Int32.", "Valeur invalide : « abc » (nombre entier attendu).")]
    [InlineData("Failed to convert 'abc' to Version.", "Valeur invalide : « abc » (type attendu : Version).")]
    [InlineData("Expected an option value.", "Valeur manquante après « = » ou « : ».")]
    [InlineData("Invalid long option name.", "Nom d'option invalide.")]
    [InlineData("Autre message", "Autre message")]
    [InlineData("", "Ligne de commande invalide.")]
    public void ParserMessages_AreTranslated(string message, string expected) =>
        Assert.Equal(expected, ParserMessages.Translate(message));

    [Theory]
    [InlineData("preset new -o", "L'option -o attend une valeur.")]
    [InlineData("validate p.ntlike.json --source", "L'option --source attend une valeur.")]
    [InlineData("catalog list tweaks --search --json", "L'option --search attend une valeur ; une valeur qui commence par un tiret s'écrit --search=--json.")]
    [InlineData("build p.ntlike.json --source a.iso -- --what-if", "« -- » n'est pas pris en charge : les arguments qui le suivent seraient ignorés.")]
    [InlineData("validate p.ntlike.json --", "« -- » n'est pas pris en charge : les arguments qui le suivent seraient ignorés.")]
    [InlineData("catalog list tweaks --search -1", null)]
    [InlineData("catalog list tweaks --search=-x --json", null)]
    [InlineData("build p.ntlike.json -s a.iso --what-if", null)]
    [InlineData("", null)]
    public void Arguments_ThatTheParserWouldMisreadAreRefused(string commandLine, string? expected) =>
        Assert.Equal(expected, ArgumentGuard.FindProblem(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)));

    /// <summary>L'analyseur remplaçait la valeur manquante par « __default_command » et créait un fichier de ce nom.</summary>
    [Fact]
    public void OptionWithoutValue_IsAnArgumentError()
    {
        using var host = new CliTestHost();

        var result = host.Run("preset", "new", "--name");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Equal(string.Empty, result.Output);
        Assert.Contains("L'option --name attend une valeur.", result.Errors);
        Assert.Contains("ntlike <commande> --help", result.Errors);
    }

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
        Assert.Equal(ExitCodes.ValidationFailed, Handle(new SecretResolutionException("Variable absente"), out _));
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

    /// <summary>« :fog: » est un symbole pour Spectre.Console : un chemin, un nom d'étape ou un message n'en contiennent jamais.</summary>
    [Fact]
    public async Task ColonNames_AreNeverReplacedByASymbol()
    {
        const string text = "publish:fog:capture [x] :warning: C:\\a:b";
        var console = new TestConsole { Profile = { Width = 200 } };

        console.WriteMarkupLine($"[bold]{text}[/]");
        console.WriteNote(text);
        console.WriteWarning(text);
        console.WriteError(text);
        console.WriteFull(ConsoleOutput.CreateTable(text).AddTextRow(text));
        console.WriteFull(ConsoleOutput.CreatePropertyTable().AddTextRow("Étape", text));
        IssueReport.Write(console, [new ValidationIssue(IssueSeverity.Warning, "NTL-X-001", text) { Detail = text }], SecretMasker.Default);
        ExecutionReport.Write(console, new ExecutionResult { Error = text, ErrorCode = "NTL-X-001", Steps = { new StepResult { StepId = ":fog:", Title = text, Outcome = StepOutcome.Failed, Error = text } } }, SecretMasker.Default);

        console.Interactive();
        console.Input.PushTextWithEnter("o");
        Assert.True(await Confirmation.AskAsync(console, text, CancellationToken.None));
        console.Input.PushTextWithEnter("secret");
        Assert.Equal("secret", MaskedInput.Ask(console, text, CancellationToken.None));

        Assert.True(console.Output.Split(text).Length - 1 >= 13, console.Output);
        Assert.DoesNotContain(console.Output, c => char.IsSurrogate(c) || c == '\u26a0');
    }

    [Fact]
    public void EveryLineOfADetail_IsIndented()
    {
        var console = new TestConsole { Profile = { Width = 200 } };

        IssueReport.Write(console, [new ValidationIssue(IssueSeverity.Info, "NTL-X-001", "Conservés") { Detail = "Spooler\r\nPrintNotify\n\nPrintWorkflow" }], SecretMasker.Default);

        Assert.Equal(["      Spooler", "      PrintNotify", "      PrintWorkflow"], console.Lines.Select(l => l.TrimEnd()).Where(l => l.Length > 0).Skip(2));
    }

    /// <summary>L'aide écrit elle-même les descriptions : aucune ne doit contenir un nom entre deux-points.</summary>
    [Fact]
    public void Help_ContainsNoSymbol()
    {
        using var host = new CliTestHost();

        Assert.All(CommandModel.Leaves, command =>
        {
            var output = host.Run([.. command.Path.Split(' '), "--help"]).Output;
            Assert.DoesNotContain(output, char.IsSurrogate);
        });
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
