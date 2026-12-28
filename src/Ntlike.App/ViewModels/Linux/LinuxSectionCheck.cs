using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Contrôle d'une page Linux, relancé après chaque modification ; ses remarques vont aux champs reliés par leur chemin.</summary>
internal sealed class LinuxSectionCheck(ProjectSession session, LinuxSectionChecker checker)
{
    private readonly List<(string Path, bool Items, Action<FieldIssue?> Show)> _targets = [];
    private readonly LatestTask _check = new();

    /// <summary>Fin du contrôle en cours.</summary>
    public Task Completion => _check.Completion;

    /// <summary>Reçoit toutes les remarques, pour les listes.</summary>
    public Action<IReadOnlyList<ValidationIssue>>? Checked { get; init; }

    /// <summary>Comme <see cref="Checked"/>, quand la suite du contrôle attend une lecture : il n'est fini qu'après elle.</summary>
    public Func<IReadOnlyList<ValidationIssue>, CancellationToken, Task>? CheckedAsync { get; init; }

    public TextFieldViewModel Track(string path, TextFieldViewModel field)
    {
        _targets.Add((path, true, field.SetChecked));
        return field;
    }

    /// <summary>Remarque affichée à côté d'une liste ou d'un choix, avec celles de ses éléments sauf s'ils les montrent eux-mêmes.</summary>
    public IssueSlot Slot(string path, bool items = true)
    {
        var slot = new IssueSlot();
        _targets.Add((path, items, issue => slot.Issue = issue));
        return slot;
    }

    public void Cancel() => _check.Cancel();

    public Task Start(TimeSpan delay) => _check.Start(async token =>
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, token);
        }

        var issues = await checker.CheckAsync(session, token);
        token.ThrowIfCancellationRequested();
        foreach (var (path, items, show) in _targets)
        {
            show(issues.Where(i => i.Path == path || (items && i.Path!.StartsWith(path + "[", StringComparison.Ordinal))).OrderByDescending(i => i.Severity).Select(DesktopText.ToField).FirstOrDefault());
        }

        Checked?.Invoke(issues);
        if (CheckedAsync is not null)
        {
            await CheckedAsync(issues, token);
        }
    });
}
