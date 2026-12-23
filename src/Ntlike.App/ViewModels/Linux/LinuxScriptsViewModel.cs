using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.App.ViewModels.Linux.Scripts;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Scripts à chaque moment de l'image et de l'installation (<c>linux.scripts</c>).</summary>
public sealed partial class LinuxScriptsViewModel : PageViewModel, ITextOrFileHost
{
    private const string Filter = "Scripts (*.sh;*.bash;*.py;*.pl)|*.sh;*.bash;*.py;*.pl|Tous les fichiers (*.*)|*.*";

    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly IPlanInputs _inputs;
    private readonly IReadOnlyList<ISecretProtector> _protectors;
    private readonly LinuxSectionCheck _check;
    private bool _isActive;

    public LinuxScriptsViewModel(ProjectSession session, IDialogService dialogs, IClipboardService clipboard, IPlanInputs inputs, LinuxSectionChecker checker, IEnumerable<ISecretProtector> protectors)
        : base(session)
    {
        _dialogs = dialogs;
        _clipboard = clipboard;
        _inputs = inputs;
        _protectors = [.. protectors];
        _check = new LinuxSectionCheck(session, checker) { Checked = ShowIssues };
        List = new StagedListViewModel(
            "Aucun script",
            () => Scripts.Where(s => s is not null).Select(Create),
            items =>
            {
                Scripts.Clear();
                Scripts.AddRange(items.Select(i => (LinuxScriptItem)i.Model));
            },
            OnEdited);
        session.PresetReplaced += (_, _) =>
        {
            List.Load();
            StartCheck(TimeSpan.Zero);
        };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.PresetPath) or nameof(ProjectSession.LinuxImage))
            {
                StartCheck(EditDelay);
            }
        };
        List.Load();
    }

    public override string Title => "Scripts";

    public override string Glyph => "\uE756";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 90;

    public override PageSystems Systems => PageSystems.Linux;

    public StagedListViewModel List { get; }

    /// <summary>Délai avant un contrôle pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan EditDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    internal Task Checking => _check.Completion;

    private List<LinuxScriptItem> Scripts => Session.Preset.Linux.Scripts.Items;

    private IntegrationPaths Paths => IntegrationPaths.FromSession(Session);

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        List.Load();
        return StartCheck(TimeSpan.Zero);
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _check.Cancel();
    }

    /// <summary>Ajoute des fichiers de script.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List.Add(paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0)
            .Select(p => Create(new LinuxScriptItem { Name = WinPath.GetFileNameWithoutExtension(LinuxFileText.HostName(p)), Path = Paths.MakePortable(p) })).ToList());
    }

    [RelayCommand]
    private void NewScript() => List.Add([Create(new LinuxScriptItem { Name = "Nouveau script", Content = "#!/bin/bash\n" })]);

    [RelayCommand]
    private void BrowseFiles() => AddFiles(_dialogs.OpenFiles("Ajouter des scripts", Filter, Paths.PresetDirectory));

    string? ITextOrFileHost.BrowseScript(string? current)
    {
        var resolved = Paths.Resolve(current);
        return _dialogs.OpenFile("Choisir un script", Filter, resolved is null ? Paths.PresetDirectory : WinPath.GetDirectoryName(resolved)) is { Length: > 0 } file
            ? Paths.MakePortable(file)
            : null;
    }

    string? ITextOrFileHost.ReadScript(string path)
    {
        try
        {
            if (Paths.Resolve(path) is { } resolved && _inputs.TryReadText(resolved) is { } text)
            {
                return text;
            }

            _dialogs.ShowError(Title, $"Fichier introuvable : {LinuxFileText.HostName(path)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _dialogs.ShowError(Title, $"Lecture impossible : {ex.Message}");
        }

        return null;
    }

    void ITextOrFileHost.Copy(string text) => _clipboard.SetText(text);

    private LinuxScriptItemViewModel Create(LinuxScriptItem script) => new(script, this, _protectors);

    private void OnEdited()
    {
        Session.MarkDirty();
        StartCheck(EditDelay);
    }

    private Task StartCheck(TimeSpan delay) => _isActive ? _check.Start(delay) : Task.CompletedTask;

    private void ShowIssues(IReadOnlyList<ValidationIssue> issues)
    {
        var texts = List.Items.OfType<LinuxScriptItemViewModel>().Where(i => i.UseText).Select(i => i.Model).ToHashSet();
        List.SetIssues(issues.Select(i => Locate(i, texts)).OfType<LocatedIssue>());
    }

    private LocatedIssue? Locate(ValidationIssue issue, HashSet<object> texts)
    {
        var match = ItemPath().Match(issue.Path!);
        var index = match.Success ? int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture) : int.MaxValue;
        if (index >= Scripts.Count)
        {
            return null;
        }

        var property = match.Groups["property"].Value;
        return new LocatedIssue(Scripts[index], property == "path" && texts.Contains(Scripts[index]) ? "content" : property, issue);
    }

    [GeneratedRegex(@"^linux\.scripts\.items\[(?<index>\d+)\](\.(?<property>\w+))?")]
    private static partial Regex ItemPath();
}
