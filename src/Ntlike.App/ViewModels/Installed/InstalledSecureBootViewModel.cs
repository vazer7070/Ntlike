using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Planning;
using Ntlike.Core.SecureBoot;

namespace Ntlike.App.ViewModels.Installed;

/// <summary>Une ligne de l'état Secure Boot.</summary>
public sealed record SecureBootLine(string Label, string Value, bool IsProblem);

/// <summary>Onglet « Secure Boot » : certificats de cet ordinateur, et étapes de Microsoft vers 2023.</summary>
public sealed partial class InstalledSecureBootViewModel : ObservableObject
{
    private readonly InstalledContext _context;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Lines))]
    private ComputerSecureBoot? _state;

    /// <summary>L'ordinateur n'a pas d'UEFI.</summary>
    [ObservableProperty]
    private bool _isMissing;

    public InstalledSecureBootViewModel(InstalledContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        context.Changed += (_, _) => Notify();
        context.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstalledContext.Windows))
            {
                Set(null, isMissing: false);
            }
        };
    }

    public InstalledContext Context => _context;

    public IReadOnlyList<SecureBootLine> Lines => State is null ? [] : [.. State.Lines().Where(l => l.Value.Length > 0).Select(l => new SecureBootLine(l.Label, l.Value, l.IsProblem))];

    private bool CanRun => _context.IsOnlineReady;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task ReadAsync() => _context.Operation.RunAsync("Lecture de Secure Boot…", "Secure Boot", async (_, token) =>
    {
        var state = await _context.Host.ReadSecureBootAsync(_context.Build.Layout, token).ConfigureAwait(true);
        Set(state, state is null);
    });

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task DeployAsync() => PrepareAsync(SecureBootStep.Deploy, "Installe les certificats et le gestionnaire de démarrage de 2023.");

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RevokeAsync() => PrepareAsync(SecureBootStep.Revoke, "Ne se défait pas : les supports et serveurs PXE signés en 2011 ou trop anciens ne le démarreront plus.");

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task ApplySvnAsync() => PrepareAsync(SecureBootStep.Svn, "Ne se défait pas : les gestionnaires de démarrage plus anciens ne le démarreront plus.");

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task StopAsync() => PrepareAsync(SecureBootStep.Stop, "Annule ce que Windows n'a pas encore fait.");

    private async Task PrepareAsync(SecureBootStep step, string consequence)
    {
        var plan = SecureBootPreparation.Plan(_context.Windows!, step, new BuildRequest { WorkspaceRoot = _context.Build.Layout.Root }, _context.Build.Tools);
        var before = _context.Run;
        await _context.RunAsync(SecureBootPreparation.Label(step), plan, whatIf: false, consequence).ConfigureAwait(true);
        if (!ReferenceEquals(before, _context.Run))
        {
            // Même en échec, l'étape a pu changer le micrologiciel.
            await ReadAsync().ConfigureAwait(true);
        }
    }

    private void Set(ComputerSecureBoot? state, bool isMissing) => (State, IsMissing) = (state, isMissing);

    private void Notify()
    {
        ReadCommand.NotifyCanExecuteChanged();
        DeployCommand.NotifyCanExecuteChanged();
        RevokeCommand.NotifyCanExecuteChanged();
        ApplySvnCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }
}
