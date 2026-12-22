using System.Globalization;

namespace Ntlike.App.Services.Finish;

/// <summary>Textes français communs aux pages « Sortie » et « Appliquer ».</summary>
public static class FinishText
{
    /// <summary>Durée lisible : « 8 s », « 12 min 30 s », « 1 h 05 min ».</summary>
    public static string Duration(TimeSpan duration) => duration switch
    {
        { TotalSeconds: < 1 } => "moins d'une seconde",
        { TotalMinutes: < 1 } => $"{(int)duration.TotalSeconds} s",
        { TotalHours: < 1 } => duration.Seconds == 0 ? $"{duration.Minutes} min" : $"{duration.Minutes} min {duration.Seconds:00} s",
        _ => $"{(int)duration.TotalHours} h {duration.Minutes:00} min",
    };

    /// <summary>Taille en Go (« 48,3 Go »).</summary>
    public static string Gigabytes(long bytes) =>
        (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.GetCultureInfo("fr-FR")) + " Go";

    /// <summary>Quantité accordée : « 1 étape », « 12 étapes ».</summary>
    public static string Count(int value, string singular, string? plural = null) =>
        value is 0 or 1 ? $"{value} {singular}" : $"{value} {plural ?? singular + "s"}";
}
