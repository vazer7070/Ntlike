using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Compte local créé par le fichier de réponses.</summary>
public sealed class LocalAccountViewModel : ObservableObject
{
    private readonly Action _edited;

    public LocalAccountViewModel(LocalAccount model, SecretStore secrets, Action edited)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _edited = edited ?? throw new ArgumentNullException(nameof(edited));
        Name = new TextFieldViewModel("Nom", () => model.Name, TextFieldViewModel.Free(v => model.Name = v ?? string.Empty), edited);
        DisplayName = new TextFieldViewModel("Nom complet", () => model.DisplayName, TextFieldViewModel.Free(v => model.DisplayName = v), edited);
        Description = new TextFieldViewModel("Description", () => model.Description, TextFieldViewModel.Free(v => model.Description = v), edited);
        Password = new SecretFieldViewModel("Mot de passe", secrets, () => model.Password, v => model.Password = v, edited);
    }

    public LocalAccount Model { get; }

    public TextFieldViewModel Name { get; }

    public TextFieldViewModel DisplayName { get; }

    public TextFieldViewModel Description { get; }

    public SecretFieldViewModel Password { get; }

    public bool IsAdministrator
    {
        get => Model.IsAdministrator;
        set
        {
            if (value != Model.IsAdministrator)
            {
                Model.IsAdministrator = value;
                OnPropertyChanged();
                _edited();
            }
        }
    }

    /// <summary>Remarques du compte ; celles du compte entier sont sous son nom.</summary>
    internal void ShowIssues(IReadOnlyList<(string Property, ValidationIssue Issue)> issues)
    {
        FieldIssue? Worst(Func<string, bool> property) => FieldIssue.Worst(issues.Where(i => property(i.Property)).Select(i => UnattendText.ToFieldIssue(i.Issue)));

        Password.Issue = Worst(p => p == "password");
        DisplayName.SetChecked(Worst(p => p == "displayName"));
        Description.SetChecked(Worst(p => p == "description"));
        Name.SetChecked(Worst(p => p is not ("password" or "displayName" or "description")));
    }
}
