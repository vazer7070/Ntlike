using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.Cli;

/// <summary>Crée le service DISM d'une exécution (journal et dossier temporaire de l'espace de travail). Remplaçable dans les tests.</summary>
public interface IDismServiceFactory
{
    IDismService Create(DismServiceOptions options);
}

internal sealed class DismServiceFactory(IProcessRunner runner, IToolLocator tools) : IDismServiceFactory
{
    public IDismService Create(DismServiceOptions options) => new DismService(runner, tools.DismPath, options);
}
