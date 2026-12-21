using Ntlike.Core.Planning;

namespace Ntlike.Core.Execution;

/// <summary>Demande d'exécution d'un processus.</summary>
public sealed record ProcessRequest(string FileName, string Arguments)
{
    public string? WorkingDirectory { get; init; }

    public TimeSpan? Timeout { get; init; }

    public IReadOnlyDictionary<string, string>? Environment { get; init; }
}

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, TimeSpan Duration)
{
    public bool TimedOut { get; init; }
}

/// <summary>Exécution de processus externes (dism.exe, reg.exe, powershell.exe...). Remplaçable dans les tests.</summary>
public interface IProcessRunner
{
    /// <param name="request">Programme et arguments.</param>
    /// <param name="outputLine">Reçoit chaque ligne de sortie standard et d'erreur, au fil de l'eau.</param>
    /// <param name="cancellationToken">Annule et termine l'arborescence de processus.</param>
    Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default);
}

/// <summary>Accès au système de fichiers utilisé par l'exécuteur (remplaçable dans les tests).</summary>
public interface IFileSystem
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    void WriteAllText(string path, string content, TextFileEncoding encoding);

    string ReadAllText(string path);

    /// <summary>Copie un fichier ou un dossier vers le chemin cible complet.</summary>
    void Copy(string source, string destination, bool recurse, bool overwrite);

    void Delete(string path, bool recurse);

    IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse);
}

/// <summary>Options d'exécution d'un plan.</summary>
public sealed class ExecutionOptions
{
    /// <summary>Simulation : aucune action n'est exécutée, chaque action est seulement journalisée.</summary>
    public bool WhatIf { get; init; }

    /// <summary>Poursuit après une étape en échec même si sa politique est Abort.</summary>
    public bool ContinueOnError { get; init; }

    /// <summary>Fichier journal texte (null = pas de fichier).</summary>
    public string? LogFile { get; init; }

    /// <summary>Exécute les étapes à partir de cet identifiant (reprise).</summary>
    public string? StartAtStepId { get; init; }
}

public enum StepOutcome
{
    Succeeded,
    SucceededWithWarnings,
    Failed,
    Skipped,
    Cancelled,
}

public sealed class StepResult
{
    public required string StepId { get; init; }

    public required string Title { get; init; }

    public StepOutcome Outcome { get; set; }

    public string? Error { get; set; }

    public List<string> Warnings { get; } = new();

    public TimeSpan Duration { get; set; }
}

public sealed class ExecutionResult
{
    public bool Success { get; set; }

    public bool Cancelled { get; set; }

    public List<StepResult> Steps { get; } = new();

    public TimeSpan Duration { get; set; }

    public bool RebootRequired { get; set; }

    public IEnumerable<string> Warnings => Steps.SelectMany(s => s.Warnings);
}

/// <summary>Observateur des événements d'exécution (interface graphique, console).</summary>
public interface IExecutionObserver
{
    void StepStarted(PlanStep step, int stepNumber, int stepCount);

    void ActionStarted(PlanStep step, PlanAction action);

    /// <summary>Ligne de sortie d'un processus ou message de l'exécuteur.</summary>
    void Output(string line);

    /// <summary>Progression de l'action en cours (0–100), si connue.</summary>
    void Progress(double percent);

    void Warning(string message);

    void StepCompleted(PlanStep step, StepResult result);
}

/// <summary>Observateur sans effet.</summary>
public sealed class NullExecutionObserver : IExecutionObserver
{
    public static NullExecutionObserver Instance { get; } = new();

    public void StepStarted(PlanStep step, int stepNumber, int stepCount)
    {
    }

    public void ActionStarted(PlanStep step, PlanAction action)
    {
    }

    public void Output(string line)
    {
    }

    public void Progress(double percent)
    {
    }

    public void Warning(string message)
    {
    }

    public void StepCompleted(PlanStep step, StepResult result)
    {
    }
}
