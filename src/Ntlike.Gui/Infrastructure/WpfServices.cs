using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Ntlike.App.Services;
using Ntlike.Gui.Dialogs;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Répartiteur WPF.</summary>
public sealed class WpfDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;

    public WpfDispatcher()
        : this(Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher)
    {
    }

    public WpfDispatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public bool CheckAccess() => _dispatcher.CheckAccess();

    public void PostLater(Action action) => _dispatcher.BeginInvoke(action, DispatcherPriority.Background);

    public void Post(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action, DispatcherPriority.Background);
        }
    }

    public Task InvokeAsync(Action action) =>
        _dispatcher.CheckAccess() ? RunInline(action) : _dispatcher.InvokeAsync(action).Task;

    private static Task RunInline(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}

/// <summary>Presse-papiers WPF (réessaie si le presse-papiers est verrouillé par une autre application).</summary>
public sealed class WpfClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (COMException) when (attempt < 5)
            {
                Thread.Sleep(50);
            }
        }
    }
}

/// <summary>Boîtes de dialogue WPF.</summary>
public sealed class WpfDialogService : IDialogService
{
    private const string AppName = "NTLike";

    private static Window? Owner =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    public string? OpenFile(string title, string filter, string? initialDirectory = null)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            InitialDirectory = ExistingDirectory(initialDirectory),
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public IReadOnlyList<string> OpenFiles(string title, string filter, string? initialDirectory = null)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            Multiselect = true,
            CheckFileExists = true,
            InitialDirectory = ExistingDirectory(initialDirectory),
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileNames : [];
    }

    public string? OpenFolder(string title, string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = ExistingDirectory(initialDirectory),
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    public string? SaveFile(string title, string filter, string? defaultFileName = null, string? initialDirectory = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName ?? string.Empty,
            OverwritePrompt = true,
            InitialDirectory = ExistingDirectory(initialDirectory),
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public bool Confirm(string title, string message, bool isDanger = false)
    {
        var result = Show(message, title, MessageBoxButton.YesNo, isDanger ? MessageBoxImage.Warning : MessageBoxImage.Question,
            isDanger ? MessageBoxResult.No : MessageBoxResult.Yes);
        return result == MessageBoxResult.Yes;
    }

    public void ShowInfo(string title, string message) => Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public void ShowWarning(string title, string message) => Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public void ShowError(string title, string message) => Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public string? PromptSecret(string title, string label) => InputDialog.Prompt(Owner, title, label, null, isSecret: true);

    public string? PromptText(string title, string label, string? defaultValue = null) =>
        InputDialog.Prompt(Owner, title, label, defaultValue, isSecret: false);

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var caption = string.IsNullOrEmpty(title) ? AppName : $"{AppName} — {title}";
        var owner = Owner;
        return owner is null
            ? MessageBox.Show(message, caption, buttons, image, defaultResult)
            : MessageBox.Show(owner, message, caption, buttons, image, defaultResult);
    }

    private static string? ExistingDirectory(string? path) =>
        !string.IsNullOrEmpty(path) && System.IO.Directory.Exists(path) ? path : null;
}
