using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Deploy;

/// <summary>Contexte d'une opération de NTLike lancée depuis une page, sans plan de construction.</summary>
internal sealed class FogHostedContext(
    IProcessRunner processes,
    IFileSystem files,
    IToolLocator tools,
    IServiceProvider services,
    IProgress<FogProgress> progress) : IHostedActionContext
{
    private readonly List<string> _warnings = [];
    private string _text = string.Empty;

    public IProcessRunner Processes => processes;

    public IFileSystem Files => files;

    public IToolLocator Tools => tools;

    /// <summary>Dernière ligne rapportée, bilan de l'opération.</summary>
    public string LastLine => _text;

    public IReadOnlyList<string> Warnings
    {
        get
        {
            lock (_warnings)
            {
                return [.. _warnings];
            }
        }
    }

    public T? GetService<T>()
        where T : class => services.GetService(typeof(T)) as T;

    public void Report(string message)
    {
        _text = message;
        progress.Report(new FogProgress(message));
    }

    public void ReportProgress(double percent) => progress.Report(new FogProgress(_text, percent));

    public void Warn(string message)
    {
        lock (_warnings)
        {
            _warnings.Add(message);
        }
    }
}
