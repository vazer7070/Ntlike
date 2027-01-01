using Ntlike.App.Services;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Boîtes de dialogue simulées : réponses programmables, appels enregistrés.</summary>
public sealed class FakeDialogService : IDialogService
{
    public Queue<string?> FilesToOpen { get; } = new();

    public Queue<string?> FilesToSave { get; } = new();

    public Queue<string?> FoldersToOpen { get; } = new();

    public Queue<string?> TextAnswers { get; } = new();

    public Queue<string?> SecretAnswers { get; } = new();

    public bool ConfirmAnswer { get; set; } = true;

    public List<(string Kind, string Title, string Message)> Messages { get; } = new();

    /// <summary>Fichiers, dossiers et textes demandés, dans l'ordre.</summary>
    public List<string> Asked { get; } = new();

    /// <summary>Chemin choisi quand sa file est vide, selon la demande (« ouvrir », « enregistrer », « dossier ») et son filtre ; null = l'utilisateur annule.</summary>
    public Func<string, string, string?>? Otherwise { get; set; }

    public string? OpenFile(string title, string filter, string? initialDirectory = null) =>
        Ask("ouvrir", title) && FilesToOpen.Count > 0 ? FilesToOpen.Dequeue() : Otherwise?.Invoke("ouvrir", filter);

    public IReadOnlyList<string> OpenFiles(string title, string filter, string? initialDirectory = null) =>
        Ask("ouvrir", title) && (FilesToOpen.Count > 0 ? FilesToOpen.Dequeue() : Otherwise?.Invoke("ouvrir", filter)) is { } file ? [file] : [];

    public string? OpenFolder(string title, string? initialDirectory = null) =>
        Ask("dossier", title) && FoldersToOpen.Count > 0 ? FoldersToOpen.Dequeue() : Otherwise?.Invoke("dossier", string.Empty);

    /// <summary>Filtre et nom proposés par la dernière demande d'un fichier à écrire.</summary>
    public (string Filter, string? Name) LastSave { get; private set; }

    public string? SaveFile(string title, string filter, string? defaultFileName = null, string? initialDirectory = null)
    {
        LastSave = (filter, defaultFileName);
        return Ask("enregistrer", title) && FilesToSave.Count > 0 ? FilesToSave.Dequeue() : Otherwise?.Invoke("enregistrer", filter);
    }

    public bool Confirm(string title, string message, bool isDanger = false)
    {
        Messages.Add(("confirm", title, message));
        return ConfirmAnswer;
    }

    public void ShowInfo(string title, string message) => Messages.Add(("info", title, message));

    public void ShowWarning(string title, string message) => Messages.Add(("warning", title, message));

    public void ShowError(string title, string message) => Messages.Add(("error", title, message));

    public string? PromptSecret(string title, string label) => Ask("secret", title) && SecretAnswers.Count > 0 ? SecretAnswers.Dequeue() : null;

    public string? PromptText(string title, string label, string? defaultValue = null) =>
        Ask("texte", title) && TextAnswers.Count > 0 ? TextAnswers.Dequeue() : defaultValue;

    private bool Ask(string kind, string title)
    {
        Asked.Add($"{kind} : {title}");
        return true;
    }
}

public sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; private set; }

    public void SetText(string text) => Text = text;
}
