using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Options communes à un logiciel et à un script.</summary>
internal interface IExecutionOptions
{
    SecretValue? SecretArguments { get; set; }

    string? WorkingDirectory { get; set; }

    DeploymentConditions? Conditions { get; set; }

    RestartBehavior RestartAfter { get; set; }

    RegistryBitness RegistryView { get; set; }
}

/// <summary>Dossier de travail, secret, redémarrage et conditions d'un logiciel ou d'un script.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.ExecutionOptionsView</c>.</remarks>
public sealed class ExecutionOptionsViewModel : ObservableObject
{
    private readonly IExecutionOptions _model;
    private readonly Action _changed;

    internal ExecutionOptionsViewModel(IExecutionOptions model, IEnumerable<ISecretProtector> protectors, Action changed)
    {
        _model = model;
        _changed = changed;
        WorkingDirectory = new("Dossier de travail", () => model.WorkingDirectory, TextFieldViewModel.Free(v => model.WorkingDirectory = v), changed)
        {
            Placeholder = "Dossier du fichier",
            ToolTip = "Sur le poste ; variables %ProgramFiles%… acceptées",
        };
        SecretArguments = new("Arguments secrets", () => model.SecretArguments, v => model.SecretArguments = v, protectors, changed)
        {
            ToolTip = "Remplacent {secret} dans les arguments, ou s'ajoutent à la fin ; absents des journaux",
        };
        Conditions = new ConditionsViewModel(() => model.Conditions, v => model.Conditions = v, changed);
    }

    public TextFieldViewModel WorkingDirectory { get; }

    public SecretFieldViewModel SecretArguments { get; }

    public ConditionsViewModel Conditions { get; }

    public IReadOnlyList<Choice<RestartBehavior>> Restarts => PostSetupText.Restarts;

    public RestartBehavior RestartAfter
    {
        get => _model.RestartAfter;
        set
        {
            if (_model.RestartAfter != value)
            {
                _model.RestartAfter = value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

    public IReadOnlyList<Choice<RegistryBitness>> RegistryViews => PostSetupText.RegistryViews;

    public RegistryBitness RegistryView
    {
        get => _model.RegistryView;
        set
        {
            if (_model.RegistryView != value)
            {
                _model.RegistryView = value;
                OnPropertyChanged();
                _changed();
            }
        }
    }
}

/// <summary>Conditions évaluées sur le poste ; aucune valeur n'impose rien.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.ConditionsView</c>.</remarks>
public sealed class ConditionsViewModel : ObservableObject
{
    private readonly Func<DeploymentConditions?> _read;
    private readonly Action<DeploymentConditions?> _write;
    private readonly Action _changed;

    /// <param name="linux">Élément d'une image Linux : la distribution remplace l'édition, le numéro de build n'existe pas.</param>
    public ConditionsViewModel(Func<DeploymentConditions?> read, Action<DeploymentConditions?> write, Action changed, bool linux = false)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Architectures = new[] { (ImageArchitecture.Amd64, "x64"), (ImageArchitecture.Arm64, "ARM64"), (ImageArchitecture.X86, "x86") }
            .Select(a => new ConditionChoice(a.Item2, () => _read()?.Architectures?.Contains(a.Item1) == true, on => Update(c => Toggle(c.Architectures ??= [], a.Item1, on)), OnChanged))
            .ToList();
        ComputerKinds = new[] { (ComputerKind.Laptop, "Portable"), (ComputerKind.Desktop, "Fixe"), (ComputerKind.VirtualMachine, "Machine virtuelle") }
            .Select(k => new ConditionChoice(k.Item2, () => _read()?.ComputerKinds?.Contains(k.Item1) == true, on => Update(c => Toggle(c.ComputerKinds ??= [], k.Item1, on)), OnChanged))
            .ToList();
        Manufacturers = List("Fabricants", "Dell* ; HP*", c => c.Manufacturers, (c, v) => c.Manufacturers = v);
        Models = List("Modèles", "Latitude 5* ; EliteBook 8*", c => c.Models, (c, v) => c.Models = v);
        ComputerNames = List("Noms d'ordinateur", "COMPTA-* ; ACCUEIL?", c => c.ComputerNames, (c, v) => c.ComputerNames = v);
        Editions = List(linux ? "Distributions" : "Éditions", linux ? "ubuntu-26* ; debian" : "Professional ; Enterprise*", c => c.Editions, (c, v) => c.Editions = v);
        MinimumBuild = Build("Build minimale", "22000", c => c.MinimumBuild, (c, v) => c.MinimumBuild = v);
        MaximumBuild = Build("Build maximale", "26200", c => c.MaximumBuild, (c, v) => c.MaximumBuild = v);
        MinimumBuild.IsVisible = !linux || read()?.MinimumBuild is not null;
        MaximumBuild.IsVisible = !linux || read()?.MaximumBuild is not null;
    }

    public IReadOnlyList<ConditionChoice> Architectures { get; }

    public IReadOnlyList<ConditionChoice> ComputerKinds { get; }

    public TextFieldViewModel Manufacturers { get; }

    public TextFieldViewModel Models { get; }

    public TextFieldViewModel ComputerNames { get; }

    public TextFieldViewModel Editions { get; }

    public TextFieldViewModel MinimumBuild { get; }

    public TextFieldViewModel MaximumBuild { get; }

    /// <summary>Titre du groupe replié, avec le nombre de conditions.</summary>
    public string Header => Count is var count and > 0 ? $"Conditions ({count})" : "Conditions";

    private int Count => _read() is not { } c ? 0 : new[]
    {
        c.Architectures?.Count > 0, c.ComputerKinds?.Count > 0, c.Manufacturers?.Count > 0, c.Models?.Count > 0, c.ComputerNames?.Count > 0,
        c.Editions?.Count > 0, c.MinimumBuild is not null || c.MaximumBuild is not null,
    }.Count(set => set);

    private static void Toggle<T>(List<T> list, T value, bool on)
    {
        list.RemoveAll(v => EqualityComparer<T>.Default.Equals(v, value));
        if (on)
        {
            list.Add(value);
        }
    }

    /// <summary>L'objet n'existe dans le preset que s'il contient une condition.</summary>
    private void Update(Action<DeploymentConditions> change)
    {
        var conditions = _read() ?? new DeploymentConditions();
        change(conditions);
        _write(conditions.IsEmpty ? null : conditions);
    }

    private void OnChanged()
    {
        OnPropertyChanged(nameof(Header));
        _changed();
    }

    /// <summary>Motifs séparés par des points-virgules.</summary>
    private TextFieldViewModel List(string label, string placeholder, Func<DeploymentConditions, List<string>?> get, Action<DeploymentConditions, List<string>> set) => new(
        label,
        () => _read() is { } c && get(c) is { Count: > 0 } values ? string.Join(" ; ", values) : null,
        text =>
        {
            Update(c => set(c, text.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
            return null;
        },
        OnChanged)
    {
        Placeholder = placeholder,
        ToolTip = "Jokers * et ? ; valeurs séparées par des points-virgules",
    };

    private TextFieldViewModel Build(string label, string placeholder, Func<DeploymentConditions, int?> get, Action<DeploymentConditions, int?> set) => new(
        label,
        () => _read() is { } c ? get(c)?.ToString(CultureInfo.InvariantCulture) : null,
        text =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                Update(c => set(c, null));
                return null;
            }

            return TextFieldViewModel.Number(v => Update(c => set(c, v)))(text);
        },
        OnChanged)
    {
        Placeholder = placeholder,
    };
}

/// <summary>Case d'une condition à choix multiples.</summary>
public sealed class ConditionChoice(string label, Func<bool> read, Action<bool> write, Action changed) : ObservableObject
{
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => read();
        set
        {
            if (read() != value)
            {
                write(value);
                OnPropertyChanged();
                changed();
            }
        }
    }
}
