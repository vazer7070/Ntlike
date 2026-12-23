using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Pxe;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Type de poste et le fichier de démarrage qui lui est proposé.</summary>
public sealed class PxeBootFileViewModel : ObservableObject
{
    private readonly Func<string?> _read;
    private readonly Action<string?> _write;
    private readonly string? _disabled;
    private readonly Action _changed;
    private readonly TypedTexts _typed = new();

    /// <param name="label">Type de poste.</param>
    /// <param name="defaultFile">Fichier que FOG publie, repris quand le type est proposé à nouveau.</param>
    /// <param name="suggestions">Autres fichiers de FOG.</param>
    /// <param name="read">Lecture du preset ; null = <paramref name="defaultFile"/> si <paramref name="disabled"/> n'est pas null.</param>
    /// <param name="write">Écriture du preset.</param>
    /// <param name="disabled">Valeur du preset pour un type non proposé : texte vide ou null.</param>
    /// <param name="changed">Appelé après chaque écriture.</param>
    public PxeBootFileViewModel(string label, string defaultFile, IEnumerable<string> suggestions, Func<string?> read, Action<string?> write, string? disabled, Action changed)
    {
        Label = label;
        DefaultFile = defaultFile;
        Suggestions = [.. suggestions];
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _disabled = disabled;
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public string Label { get; }

    public string DefaultFile { get; }

    public IReadOnlyList<string> Suggestions { get; }

    /// <summary>Le type de poste reçoit un fichier de démarrage.</summary>
    public bool IsOffered
    {
        get => StoredFile.Length > 0;
        set
        {
            if (value != IsOffered)
            {
                Write(value ? DefaultFile : _disabled);
            }
        }
    }

    public string File
    {
        get => _typed.Show(StoredFile);
        set
        {
            var text = _typed.Keep(value, (value ?? string.Empty).Trim());
            if (text != StoredFile)
            {
                Write(text.Length == 0 ? _disabled : text);
            }
        }
    }

    private string StoredFile => _read()?.Trim() ?? (_disabled is null ? string.Empty : DefaultFile);

    public void Reload()
    {
        OnPropertyChanged(nameof(File));
        OnPropertyChanged(nameof(IsOffered));
    }

    private void Write(string? value)
    {
        _write(value);
        Reload();
        _changed();
    }
}

/// <summary>Type de poste simulé par le diagnostic.</summary>
public sealed partial class PxeProbeClientViewModel(PxeProbeClient client, bool isSelected, Action changed) : ObservableObject
{
    public PxeProbeClient Client { get; } = client;

    public string Name => Client.Name;

    [ObservableProperty]
    private bool _isSelected = isSelected;

    partial void OnIsSelectedChanged(bool value) => changed();
}

/// <summary>Fichier de démarrage du serveur FOG, lu en TFTP comme le ferait un poste.</summary>
public sealed record PxeServerFile(string Label, string File, bool IsPresent, string State, string? Detail);
