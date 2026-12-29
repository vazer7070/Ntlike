using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Import;

/// <summary>Travail retrouvé après un arrêt brutal.</summary>
/// <param name="PresetPath">Fichier du preset, ou null s'il n'avait jamais été enregistré.</param>
/// <param name="Date">Dernière copie.</param>
/// <param name="File">Fichier de la copie.</param>
public sealed record LostPreset(Preset Preset, string? PresetPath, DateTimeOffset Date, string File);

/// <summary>
/// Copie du preset en cours, tant qu'il n'est pas enregistré. Une copie laissée par un NTLike qui ne tourne plus est un travail
/// perdu, à proposer. Mots de passe : comme <see cref="PresetHistory"/>.
/// </summary>
public sealed class PresetAutosave
{
    private readonly string _root;
    private readonly ISecretProtector? _protector;
    private readonly TimeProvider _time;
    private readonly string _file;

    /// <param name="root">Dossier des copies ; null = celui de l'utilisateur.</param>
    /// <param name="protectors">Chiffrements de l'ordinateur ; le premier disponible sert.</param>
    /// <param name="time">Horloge.</param>
    public PresetAutosave(string? root = null, IEnumerable<ISecretProtector>? protectors = null, TimeProvider? time = null)
    {
        _root = root ?? Path.Combine(PresetHistory.DefaultRoot, "En cours");
        _protector = protectors?.FirstOrDefault(p => p.IsAvailable);
        _time = time ?? TimeProvider.System;
        _file = Path.Combine(_root, $"{Environment.ProcessId}-{Guid.NewGuid():N}.json");
    }

    /// <summary>Écrit la copie.</summary>
    /// <exception cref="IOException">Écriture impossible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    public void Save(Preset preset, string? presetPath)
    {
        ArgumentNullException.ThrowIfNull(preset);
        PresetHistory.CreatePrivate(_root);
        var copy = new Copy
        {
            ProcessId = Environment.ProcessId,
            ProcessStart = StartOf(Environment.ProcessId),
            PresetPath = presetPath,
            Date = _time.GetUtcNow(),
            Preset = PresetTree.ToJson(PresetHistory.HideSecrets(preset, _protector)),
        };
        var temporary = _file + ".tmp";
        File.WriteAllText(temporary, NtlikeJson.Serialize(copy));
        File.Move(temporary, _file, overwrite: true);
    }

    /// <summary>Le preset est enregistré, ou abandonné exprès : la copie ne sert plus.</summary>
    public void Clear() => Delete(_file);

    /// <summary>Copies laissées par des NTLike arrêtés, de la plus récente à la plus ancienne.</summary>
    public IReadOnlyList<LostPreset> FindLost()
    {
        if (!Directory.Exists(_root))
        {
            return [];
        }

        var found = new List<LostPreset>();
        foreach (var file in Directory.EnumerateFiles(_root, "*.json").Where(f => f != _file))
        {
            try
            {
                if (NtlikeJson.Deserialize<Copy>(File.ReadAllText(file)) is { Preset: { } preset } copy && !(copy.ProcessStart is { } start && StartOf(copy.ProcessId) == start))
                {
                    found.Add(new LostPreset(PresetSerializer.Load(preset.ToJsonString()).Preset, copy.PresetPath, copy.Date, file));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or PresetFormatException)
            {
                // Copie coupée pendant son écriture : rien à reprendre.
            }
        }

        return found.OrderByDescending(l => l.Date).ToList();
    }

    /// <summary>Oublie un travail repris ou refusé.</summary>
    public static void Forget(LostPreset lost)
    {
        ArgumentNullException.ThrowIfNull(lost);
        Delete(lost.File);
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sera proposée de nouveau au prochain démarrage.
        }
    }

    /// <summary>Instant de démarrage d'un programme : un numéro de processus est réemployé par Windows.</summary>
    private static long? StartOf(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime().Ticks / TimeSpan.TicksPerSecond;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private sealed class Copy
    {
        public int ProcessId { get; set; }

        public long? ProcessStart { get; set; }

        public string? PresetPath { get; set; }

        public DateTimeOffset Date { get; set; }

        public JsonObject? Preset { get; set; }
    }
}
