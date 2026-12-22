using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>Service à créer (<c>additions.services</c>) ; chaque saisie est écrite aussitôt dans le preset.</summary>
public sealed partial class ServiceAdditionRow : ObservableObject
{
    private readonly Action<ServiceAdditionRow> _edited;
    private string _dependsOn;

    public ServiceAdditionRow(ServiceAddition model, Action<ServiceAdditionRow> edited)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _edited = edited ?? throw new ArgumentNullException(nameof(edited));
        _dependsOn = string.Join(", ", model.DependsOn);
    }

    public static IReadOnlyList<Choice<ServiceStartMode>> ModeChoices { get; } = Choices.ForEnum<ServiceStartMode>(ServiceRow.ModeLabel);

    public static IReadOnlyList<Choice<ServiceAccount>> AccountChoices { get; } = Choices.ForEnum<ServiceAccount>(a => a switch
    {
        ServiceAccount.LocalSystem => "Système local",
        ServiceAccount.LocalService => "Service local",
        ServiceAccount.NetworkService => "Service réseau",
        _ => null,
    });

    public ServiceAddition Model { get; }

    public IReadOnlyList<Choice<ServiceStartMode>> Modes => ModeChoices;

    public IReadOnlyList<Choice<ServiceAccount>> Accounts => AccountChoices;

    /// <summary>Problème signalé par le validateur, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IssueText))]
    private ValidationIssue? _issue;

    /// <summary>Problème et son explication, pour une infobulle.</summary>
    public string? IssueText => IssueNote.Join(Issue?.Message, Issue?.Detail);

    public string Name
    {
        get => Model.Name;
        set => Edit(value != Model.Name, () => Model.Name = value ?? string.Empty);
    }

    public string? DisplayName
    {
        get => Model.DisplayName;
        set => Edit(value != Model.DisplayName, () => Model.DisplayName = NullIfBlank(value));
    }

    public string? Description
    {
        get => Model.Description;
        set => Edit(value != Model.Description, () => Model.Description = NullIfBlank(value));
    }

    public string CommandLine
    {
        get => Model.CommandLine;
        set => Edit(value != Model.CommandLine, () => Model.CommandLine = value ?? string.Empty);
    }

    public ServiceStartMode StartMode
    {
        get => Model.StartMode;
        set => Edit(value != Model.StartMode, () => Model.StartMode = value);
    }

    public string ModeLabel => ServiceRow.ModeLabel(StartMode);

    public ServiceAccount Account
    {
        get => Model.Account;
        set => Edit(value != Model.Account, () => Model.Account = value);
    }

    /// <summary>Noms courts séparés par des virgules.</summary>
    public string DependsOn
    {
        get => _dependsOn;
        set
        {
            var text = value ?? string.Empty;
            Edit(text != _dependsOn, () =>
            {
                _dependsOn = text;
                Model.DependsOn.Clear();
                Model.DependsOn.AddRange(text.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            });
        }
    }

    public bool IsEnabled
    {
        get => Model.Enabled;
        set => Edit(value != Model.Enabled, () => Model.Enabled = value);
    }

    /// <summary>Copie, à inscrire dans le preset.</summary>
    internal ServiceAddition Copy() => new()
    {
        Name = Model.Name,
        DisplayName = Model.DisplayName,
        Description = Model.Description,
        CommandLine = Model.CommandLine,
        StartMode = Model.StartMode,
        Account = Model.Account,
        DependsOn = [.. Model.DependsOn],
        Enabled = Model.Enabled,
    };

    private void Edit(bool isChange, Action write)
    {
        if (isChange)
        {
            write();
            OnPropertyChanged(string.Empty);
            _edited(this);
        }
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
