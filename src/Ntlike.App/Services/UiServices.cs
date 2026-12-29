namespace Ntlike.App.Services;

/// <summary>Boîtes de dialogue (implémentées en WPF dans Ntlike.Gui, simulées dans les tests).</summary>
public interface IDialogService
{
    /// <summary>Sélection d'un fichier. <paramref name="filter"/> au format WPF : <c>Images (*.iso;*.wim)|*.iso;*.wim|Tous (*.*)|*.*</c>.</summary>
    string? OpenFile(string title, string filter, string? initialDirectory = null);

    IReadOnlyList<string> OpenFiles(string title, string filter, string? initialDirectory = null);

    string? OpenFolder(string title, string? initialDirectory = null);

    string? SaveFile(string title, string filter, string? defaultFileName = null, string? initialDirectory = null);

    /// <summary>Demande une confirmation Oui/Non. <paramref name="isDanger"/> met en avant le risque.</summary>
    bool Confirm(string title, string message, bool isDanger = false);

    void ShowInfo(string title, string message);

    void ShowWarning(string title, string message);

    void ShowError(string title, string message);

    /// <summary>Saisie masquée (mot de passe, jeton). Null si annulé.</summary>
    string? PromptSecret(string title, string label);

    /// <summary>Saisie de texte. Null si annulé.</summary>
    string? PromptText(string title, string label, string? defaultValue = null);
}

/// <summary>Accès au thread d'interface.</summary>
public interface IUiDispatcher
{
    bool CheckAccess();

    void Post(Action action);

    /// <summary>Exécute l'action sur le fil de l'interface, une fois finie la commande ou la frappe en cours.</summary>
    void PostLater(Action action) => Post(action);

    Task InvokeAsync(Action action);
}

/// <summary>Répartiteur synchrone (tests et contextes sans interface).</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    public static ImmediateDispatcher Instance { get; } = new();

    public bool CheckAccess() => true;

    public void Post(Action action) => action();

    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}

public interface IClipboardService
{
    void SetText(string text);
}
