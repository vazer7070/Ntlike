using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.App.ViewModels.Linux.Scripts;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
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
    private readonly LatestTask _check = new();
    private bool _isActive;

    public LinuxScriptsViewModel(ProjectSession session, IDialogService dialogs, IClipboardService clipboard, IPlanInputs inputs, IEnumerable<ISecretProtector> protectors)
        : base(session)
    {
        _dialogs = dialogs;
        _clipboard = clipboard;
        _inputs = inputs;
        _protectors = [.. protectors];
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

    private Task StartCheck(TimeSpan delay) => !_isActive
        ? Task.CompletedTask
        : _check.Start(async token =>
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token);
            }

            var scripts = Scripts.ToArray();
            var request = AnalysisRequest.FromSession(Session, Session.Preset);
            var context = new PresetValidationContext { LinuxImage = Session.LinuxImage };
            var issues = await Task.Run(() => Collect(request, context), token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var texts = List.Items.OfType<LinuxScriptItemViewModel>().Where(i => i.UseText).Select(i => i.Model).ToHashSet(ReferenceEqualityComparer.Instance);
            List.SetIssues(issues.Where(i => i.Index < scripts.Length)
                .Select(i => new LocatedIssue(scripts[i.Index], i.Property == "path" && texts.Contains(scripts[i.Index]) ? "content" : i.Property, i.Issue)));
        });

    private List<(int Index, string Property, ValidationIssue Issue)> Collect(AnalysisRequest request, PresetValidationContext context)
    {
        var issues = new List<(int, string, ValidationIssue)>();
        foreach (var issue in PresetValidator.Validate(request.Preset, context).Where(i => i.Severity != IssueSeverity.Info))
        {
            if (ItemPath().Match(issue.Path ?? string.Empty) is { Success: true } match)
            {
                issues.Add((int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture), match.Groups["property"].Value, issue));
            }
        }

        var scripts = request.Preset.Linux.Scripts.Items;
        for (var i = 0; i < scripts.Count && _inputs.IsAvailable; i++)
        {
            if (string.IsNullOrWhiteSpace(scripts[i].Content) && !string.IsNullOrWhiteSpace(scripts[i].Path) && request.Paths.Resolve(scripts[i].Path) is { } file && !_inputs.FileExists(file))
            {
                issues.Add((i, "path", new ValidationIssue(IssueSeverity.Warning, string.Empty, "Fichier introuvable.") { Detail = file }));
            }
        }

        return issues;
    }

    [GeneratedRegex(@"^linux\.scripts\.items\[(?<index>\d+)\](\.(?<property>\w+))?")]
    private static partial Regex ItemPath();
}
