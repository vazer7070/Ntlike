using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;

namespace Ntlike.App.Services.Source;

/// <summary>
/// Échec d'une opération sur la source ou l'espace de travail, avec un message français prêt à afficher et, si possible,
/// une piste de résolution (<see cref="Explanation"/>).
/// </summary>
public sealed class SourceOperationException : Exception
{
    public SourceOperationException(string message, string? explanation = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Explanation = explanation;
    }

    /// <summary>Cause probable et solution (français), ou null.</summary>
    public string? Explanation { get; }
}

/// <summary>Mise en forme des erreurs pour les boîtes de dialogue et le journal.</summary>
public static class SourceErrors
{
    /// <summary>Message complet : texte de l'erreur puis, à la ligne, son explication.</summary>
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var explanation = ExplanationOf(exception);
        return string.IsNullOrWhiteSpace(explanation) ? exception.Message : exception.Message + "\n" + explanation;
    }

    /// <summary>Message sur une seule ligne pour le journal.</summary>
    public static string DescribeForLog(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var explanation = ExplanationOf(exception);
        var text = string.IsNullOrWhiteSpace(explanation) ? exception.Message : exception.Message + " " + explanation;
        return string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// Vrai pour les erreurs attendues d'une opération externe (DISM, PowerShell, fichiers, système Linux) : elles sont expliquées à
    /// l'utilisateur au lieu d'interrompre l'application.
    /// </summary>
    public static bool IsExpected(Exception exception) => exception
        is DismException
        or SourceOperationException
        or InvalidOperationException
        or IOException
        or UnauthorizedAccessException
        or System.Security.SecurityException
        or ArgumentException
        or NotSupportedException
        or TimeoutException
        or LinuxHostException
        or InstalledHostException
        or TrialHostException
        or SecretResolutionException;

    private static string? ExplanationOf(Exception exception) => exception switch
    {
        DismException dism => dism.Explanation,
        SourceOperationException source => source.Explanation,
        InstalledHostException installed => installed.Detail,
        TrialHostException trial => trial.Detail,
        _ => null,
    };
}

/// <summary>Conditions requises par DISM : Windows et droits d'administrateur.</summary>
public static class HostRequirements
{
    /// <summary>Ce qui empêche de lire ou de monter une image sur cette machine (français), ou null si tout est réuni.</summary>
    public static string? ExplainMissing(IHostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!host.IsWindows)
        {
            return "Windows est nécessaire pour lire et monter les images.";
        }

        return host.IsElevated
            ? null
            : "Droits d'administrateur nécessaires pour lire et monter les images.";
    }

    /// <summary>Lève <see cref="SourceOperationException"/> si la machine ne permet pas d'utiliser DISM.</summary>
    public static void Demand(IHostEnvironment host, string operation)
    {
        if (ExplainMissing(host) is { } missing)
        {
            throw new SourceOperationException(operation + " impossible.", missing);
        }
    }
}

/// <summary>Avancement d'une opération.</summary>
/// <param name="Message">Étape en cours (français).</param>
/// <param name="Percent">Pourcentage de l'étape, ou null s'il est inconnu.</param>
/// <param name="CanCancel">
/// Faux pendant une opération que DISM ne doit pas interrompre (montage, démontage) : l'annulation n'aurait d'effet qu'ensuite.
/// </param>
public sealed record SourceProgress(string Message, double? Percent = null, bool CanCancel = true);

/// <summary>
/// Progression appelée immédiatement sur le fil de l'opération (contrairement à <see cref="Progress{T}"/>, qui la publie en
/// différé et peut donc la livrer après la fin). Le destinataire doit être utilisable depuis n'importe quel fil.
/// </summary>
internal sealed class ImmediateProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
