using System.Reflection;

namespace Ntlike.Cli;

/// <summary>Codes de sortie de <c>ntlike</c> (documentés dans docs/cli.md) : valeurs stables, seulement complétées.</summary>
public static class ExitCodes
{
    public const int Success = 0;

    /// <summary>Erreur générale.</summary>
    public const int Error = 1;

    /// <summary>Arguments invalides.</summary>
    public const int InvalidArguments = 2;

    /// <summary>Le preset ou le plan contient des erreurs de validation, ou un secret est indisponible.</summary>
    public const int ValidationFailed = 3;

    /// <summary>Une étape de l'exécution a échoué.</summary>
    public const int ExecutionFailed = 4;

    /// <summary>Droits d'administrateur requis.</summary>
    public const int NotElevated = 5;

    /// <summary>Opération réservée à Windows (DISM, DPAPI, WDS, montage d'un ISO).</summary>
    public const int WindowsRequired = 6;

    /// <summary>Le plan est allé jusqu'au bout, mais au moins une étape ou un élément a échoué.</summary>
    public const int CompletedWithErrors = 7;

    /// <summary>Un service distant (serveur FOG) est injoignable, a refusé la requête ou une tâche surveillée n'a pas abouti.</summary>
    public const int RemoteServiceFailed = 8;

    /// <summary>Une autre construction est en cours sur cet ordinateur : rien n'a été exécuté.</summary>
    public const int Busy = 9;

    /// <summary>Une vérification faite avant la première étape a échoué (droits FOG, clé SSH, Hyper-V) : rien n'a été exécuté.</summary>
    public const int ChecksFailed = 10;

    /// <summary>Windows doit redémarrer avant la suite (installation de WSL).</summary>
    public const int RestartRequired = 11;

    /// <summary>Opération annulée (Ctrl+C).</summary>
    public const int Cancelled = 130;
}

internal static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(AppInfo).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";
}
