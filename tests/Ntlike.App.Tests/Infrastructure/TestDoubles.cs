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

    public string? OpenFile(string title, string filter, string? initialDirectory = null) =>
        FilesToOpen.Count > 0 ? FilesToOpen.Dequeue() : null;

    public IReadOnlyList<string> OpenFiles(string title, string filter, string? initialDirectory = null) =>
        FilesToOpen.Count > 0 && FilesToOpen.Dequeue() is { } file ? [file] : [];

    public string? OpenFolder(string title, string? initialDirectory = null) =>
        FoldersToOpen.Count > 0 ? FoldersToOpen.Dequeue() : null;

    /// <summary>Filtre et nom proposés par la dernière demande d'un fichier à écrire.</summary>
    public (string Filter, string? Name) LastSave { get; private set; }

    public string? SaveFile(string title, string filter, string? defaultFileName = null, string? initialDirectory = null)
    {
        LastSave = (filter, defaultFileName);
        return FilesToSave.Count > 0 ? FilesToSave.Dequeue() : null;
    }

    public bool Confirm(string title, string message, bool isDanger = false)
    {
        Messages.Add(("confirm", title, message));
        return ConfirmAnswer;
    }

    public void ShowInfo(string title, string message) => Messages.Add(("info", title, message));

    public void ShowWarning(string title, string message) => Messages.Add(("warning", title, message));

    public void ShowError(string title, string message) => Messages.Add(("error", title, message));

    public string? PromptSecret(string title, string label) => SecretAnswers.Count > 0 ? SecretAnswers.Dequeue() : null;

    public string? PromptText(string title, string label, string? defaultValue = null) =>
        TextAnswers.Count > 0 ? TextAnswers.Dequeue() : defaultValue;
}

public sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; private set; }

    public void SetText(string text) => Text = text;
}
