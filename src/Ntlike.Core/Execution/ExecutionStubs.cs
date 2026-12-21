using Ntlike.Core.Registry;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Execution;

// MODULE : Exécution. Stubs du squelette (signatures contractuelles) : à implémenter dans des fichiers propres au module,
// puis supprimer ce fichier.

/// <summary>Exécution réelle de processus (System.Diagnostics.Process).</summary>
public sealed class ProcessRunner : IProcessRunner
{
    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}

/// <summary>Système de fichiers réel.</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    public bool FileExists(string path) => throw new NotImplementedException();

    public bool DirectoryExists(string path) => throw new NotImplementedException();

    public void CreateDirectory(string path) => throw new NotImplementedException();

    public void WriteAllText(string path, string content, TextFileEncoding encoding) => throw new NotImplementedException();

    public string ReadAllText(string path) => throw new NotImplementedException();

    public void Copy(string source, string destination, bool recurse, bool overwrite) => throw new NotImplementedException();

    public void Delete(string path, bool recurse) => throw new NotImplementedException();

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => throw new NotImplementedException();
}

/// <summary>Exécute un <see cref="BuildPlan"/> (portées, retours arrière, actions dynamiques DISM, simulation).</summary>
public sealed class PlanExecutor
{
    /// <param name="registry">Écriture native du registre pour <see cref="ApplyRegistryAction"/> (obligatoire hors simulation si le plan en contient).</param>
    public PlanExecutor(IProcessRunner runner, IFileSystem fileSystem, IDismService dism, IToolLocator? tools = null, IRegistryEditor? registry = null)
    {
    }

    public Task<ExecutionResult> ExecuteAsync(BuildPlan plan, ExecutionOptions? options = null, IExecutionObserver? observer = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}

/// <summary>Options d'export PowerShell.</summary>
public sealed class ScriptExportOptions
{
    public bool IncludeComments { get; init; } = true;

    /// <summary>Ajoute <c>#Requires -RunAsAdministrator</c>.</summary>
    public bool RequireAdministrator { get; init; } = true;

    /// <summary>Inclut le contenu des fichiers sensibles (mots de passe) dans le script ; sinon un paramètre est demandé.</summary>
    public bool IncludeSensitiveContent { get; init; }
}

/// <summary>Exporte un plan en script Windows PowerShell 5.1 autonome et lisible.</summary>
public sealed class PowerShellScriptExporter
{
    public string Export(BuildPlan plan, ScriptExportOptions? options = null) => throw new NotImplementedException();
}

/// <summary>Rendu texte d'un plan (aperçu « what-if »).</summary>
public static class PlanTextRenderer
{
    public static string Render(BuildPlan plan, bool includeCommands = true) => throw new NotImplementedException();
}
