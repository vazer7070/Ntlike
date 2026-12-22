using System.Runtime.InteropServices;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Source;

/// <summary>Machine simulée : système et droits d'administrateur au choix.</summary>
internal sealed class FakeHostEnvironment : IHostEnvironment
{
    public bool IsWindows { get; set; } = true;

    public bool IsElevated { get; set; } = true;

    public string OsDescription => "Microsoft Windows 10.0.26100";

    public Architecture OsArchitecture => Architecture.X64;
}

/// <summary>Volumes simulés, par lettre de lecteur.</summary>
internal sealed class FakeDriveProbe : IDriveProbe
{
    public Dictionary<char, DriveDetails> Drives { get; } = new();

    public FakeDriveProbe Add(char letter, DriveType type = DriveType.Fixed, string? format = "NTFS", long? freeGigabytes = 200)
    {
        const long Gigabyte = 1024L * 1024 * 1024;
        Drives[letter] = new DriveDetails($@"{letter}:\", type, format, freeGigabytes * Gigabyte, 500 * Gigabyte);
        return this;
    }

    public DriveDetails? Find(string path) => path.Length > 0 && Drives.TryGetValue(char.ToUpperInvariant(path[0]), out var drive) ? drive : null;
}

/// <summary>Explorateur simulé : appels enregistrés, panne au choix.</summary>
internal sealed class FakeShellService : IShellService
{
    public List<string> Calls { get; } = new();

    public string? Failure { get; set; }

    public void OpenFolder(string path) => Record("dossier " + path);

    public void ShowInFolder(string filePath) => Record("fichier " + filePath);

    public void OpenFile(string path) => Record("ouvrir " + path);

    public void OpenUrl(string url) => Record("adresse " + url);

    private void Record(string call)
    {
        if (Failure is { } message)
        {
            throw new InvalidOperationException(message);
        }

        Calls.Add(call);
    }
}

/// <summary>Boîtes de dialogue des presets : réponses programmées, demandes enregistrées.</summary>
internal sealed class FakePresetDialogs : IPresetDialogs
{
    public PresetTemplateChoice? Template { get; set; }

    public PresetProperties? Properties { get; set; }

    public PresetSaveChoice SaveChoice { get; set; } = PresetSaveChoice.Save;

    public IReadOnlyList<PresetTemplateInfo> OfferedTemplates { get; private set; } = [];

    public List<PresetProperties> EditedProperties { get; } = new();

    public List<PresetSaveWarning> SaveWarnings { get; } = new();

    public PresetTemplateChoice? ChooseTemplate(IReadOnlyList<PresetTemplateInfo> templates)
    {
        OfferedTemplates = templates;
        return Template;
    }

    public PresetProperties? EditProperties(PresetProperties current)
    {
        EditedProperties.Add(current);
        return Properties;
    }

    public PresetSaveChoice ConfirmSave(PresetSaveWarning warning)
    {
        SaveWarnings.Add(warning);
        return SaveChoice;
    }
}

/// <summary>Outils et droits simulés.</summary>
internal sealed class FakeToolStatusProvider : IToolStatusProvider
{
    public ToolStatusReport Report { get; set; } = new(
        [
            new ToolStatusItem("DISM", ToolAvailability.Available, "Version 10.0.26100.1742, fournie par Windows", @"C:\Windows\System32\dism.exe"),
            new ToolStatusItem("oscdimg", ToolAvailability.Optional, "Absent"),
        ],
        IsAdkInstalled: false,
        "L'ADK n'est pas installé.");

    public ElevationReport Elevation { get; set; } = new(true, false, "NTLike s'exécute avec les droits d'administrateur.");

    public int Refreshes { get; private set; }

    public int Restarts { get; private set; }

    public bool RestartResult { get; set; } = true;

    public string? RestartFailure { get; set; }

    public ToolStatusReport GetTools(bool refresh = false)
    {
        Refreshes += refresh ? 1 : 0;
        return Report;
    }

    public ElevationReport GetElevation() => Elevation;

    public bool RestartElevated()
    {
        Restarts++;
        return RestartFailure is { } message ? throw new InvalidOperationException(message) : RestartResult;
    }
}

/// <summary>Fichiers de preset simulés : résultat de lecture au choix (conversion, avertissements), pannes, écritures enregistrées.</summary>
internal sealed class FakePresetFileStore : IPresetFileStore
{
    public Func<string, LoadedPreset> OnLoad { get; set; } = path => throw new FileNotFoundException($"Fichier absent : {path}");

    public Exception? SaveFailure { get; set; }

    public List<(string Path, DateTimeOffset? ModifiedAt)> Saved { get; } = new();

    public LoadedPreset Load(string path) => OnLoad(path);

    public void Save(string path, Preset preset)
    {
        if (SaveFailure is { } failure)
        {
            throw failure;
        }

        Saved.Add((path, preset.ModifiedAt));
    }
}
