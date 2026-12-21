using System.Reflection;

namespace Ntlike.Cli;

/// <summary>Codes de sortie de <c>ntlike</c> (documentés dans docs/cli.md).</summary>
public static class ExitCodes
{
    public const int Success = 0;

    /// <summary>Erreur générale.</summary>
    public const int Error = 1;

    /// <summary>Arguments invalides.</summary>
    public const int InvalidArguments = 2;

    /// <summary>Le preset ou le plan contient des erreurs de validation.</summary>
    public const int ValidationFailed = 3;

    /// <summary>Une étape de l'exécution a échoué.</summary>
    public const int ExecutionFailed = 4;

    /// <summary>Droits d'administrateur requis.</summary>
    public const int NotElevated = 5;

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
