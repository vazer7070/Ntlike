using System.Globalization;

namespace Ntlike.Core.Downloads;

/// <summary>Étape d'un téléchargement.</summary>
public enum DownloadStage
{
    /// <summary>Réception du fichier.</summary>
    Download,

    /// <summary>Contrôle de l'empreinte.</summary>
    Verify,

    /// <summary>Préparation du support d'installation.</summary>
    Prepare,
}

/// <summary>Avancement d'un téléchargement.</summary>
/// <param name="Stage">Étape.</param>
/// <param name="Bytes">Octets traités dans l'étape.</param>
/// <param name="Total">Octets à traiter, si connus.</param>
/// <param name="BytesPerSecond">Débit lissé ; null s'il n'est pas encore connu.</param>
/// <param name="Remaining">Temps restant de l'étape ; null s'il n'est pas connu.</param>
public sealed record DownloadProgress(
    DownloadStage Stage,
    long Bytes,
    long? Total,
    double? BytesPerSecond = null,
    TimeSpan? Remaining = null)
{
    /// <summary>Avancement de la préparation (0 à 100), qui ne se mesure pas en octets.</summary>
    public double? StagePercent { get; init; }

    /// <summary>Événement à signaler en une phrase (nouvelle tentative, reprise impossible).</summary>
    public string? Notice { get; init; }

    /// <summary>Pourcentage de l'étape (0 à 100) ; null s'il n'est pas connu.</summary>
    public double? Percent => StagePercent ?? (Total is > 0 ? Math.Clamp(100d * Bytes / Total.Value, 0, 100) : null);
}

/// <summary>Textes français des tailles, débits et durées.</summary>
public static class DownloadText
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly string[] Units = ["o", "Ko", "Mo", "Go", "To"];

    /// <summary>Taille (ex. « 6,6 Go »).</summary>
    public static string Size(long bytes) => Format(bytes);

    /// <summary>Débit (ex. « 52 Mo/s »).</summary>
    public static string Rate(double bytesPerSecond) => Format(bytesPerSecond) + "/s";

    /// <summary>Quantité reçue (ex. « 2,9 Go sur 6,6 Go »).</summary>
    public static string Amount(long bytes, long? total) => total is null ? Size(bytes) : $"{Size(bytes)} sur {Size(total.Value)}";

    /// <summary>Durée arrondie (ex. « 1 h 05 », « 12 min », « 40 s »).</summary>
    public static string Duration(TimeSpan duration)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, duration.TotalSeconds));
        if (seconds < 60)
        {
            return $"{seconds} s";
        }

        var minutes = (seconds + 59) / 60;
        return minutes < 60 ? $"{minutes} min" : string.Create(CultureInfo.InvariantCulture, $"{minutes / 60} h {minutes % 60:00}");
    }

    private static string Format(double value)
    {
        value = Math.Max(0, value);
        var unit = 0;
        while (value >= 1000 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit >= 3 && value < 100 ? "0.0" : "0", French) + " " + Units[unit];
    }
}
