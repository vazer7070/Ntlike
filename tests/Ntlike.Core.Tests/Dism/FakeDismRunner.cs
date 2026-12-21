using Ntlike.Core.Execution;

namespace Ntlike.Core.Tests.Dism;

/// <summary>Réponse préparée d'un faux dism.exe.</summary>
internal sealed record FakeDismResponse(int ExitCode, string StandardOutput, string StandardError = "")
{
    public bool TimedOut { get; init; }

    /// <summary>Diffuse la sortie standard ligne par ligne (découpage sur LF uniquement : les CR internes restent).</summary>
    public bool Stream { get; init; } = true;

    /// <summary>Renvoie une sortie vide dans le résultat (seule la diffusion porte le texte).</summary>
    public bool OmitOutputInResult { get; init; }

    /// <summary>Action exécutée pendant le « processus » (ex. annuler le jeton de l'appelant).</summary>
    public Action? During { get; init; }
}

/// <summary>Faux <see cref="IProcessRunner"/> : enregistre les demandes et rejoue des réponses préparées.</summary>
internal sealed class FakeDismRunner : IProcessRunner
{
    private readonly Queue<FakeDismResponse> _responses = new();

    public List<ProcessRequest> Requests { get; } = [];

    public List<CancellationToken> Tokens { get; } = [];

    public string LastArguments => Requests[^1].Arguments;

    public FakeDismRunner Returns(int exitCode, string standardOutput, string standardError = "") =>
        Returns(new FakeDismResponse(exitCode, standardOutput, standardError));

    public FakeDismRunner Returns(FakeDismResponse response)
    {
        _responses.Enqueue(response);
        return this;
    }

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        Tokens.Add(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var response = _responses.Count > 0
            ? _responses.Dequeue()
            : new FakeDismResponse(0, "The operation completed successfully.\r\n");

        response.During?.Invoke();
        if (response.Stream && outputLine is not null)
        {
            foreach (var line in response.StandardOutput.Split('\n'))
            {
                outputLine(line.TrimEnd('\r'));
            }

            foreach (var line in response.StandardError.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                outputLine(line.TrimEnd('\r'));
            }
        }

        var result = response.OmitOutputInResult
            ? new ProcessResult(response.ExitCode, string.Empty, string.Empty, TimeSpan.FromSeconds(1))
            : new ProcessResult(response.ExitCode, response.StandardOutput, response.StandardError, TimeSpan.FromSeconds(1));
        return Task.FromResult(result with { TimedOut = response.TimedOut });
    }
}

/// <summary>Progression synchrone (contrairement à <see cref="Progress{T}"/>), pour des assertions déterministes.</summary>
internal sealed class RecordingProgress<T> : IProgress<T>
{
    public List<T> Values { get; } = [];

    public void Report(T value) => Values.Add(value);
}
