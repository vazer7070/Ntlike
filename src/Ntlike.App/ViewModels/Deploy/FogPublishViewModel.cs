using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Élément de l'aperçu ou du compte rendu d'une publication.</summary>
public sealed record FogPublishLine(FogPublishOutcome Outcome, string Title, string State, string? Detail)
{
    public bool IsFailure => Outcome == FogPublishOutcome.Failed;

    public bool IsWarning => Outcome == FogPublishOutcome.Skipped;

    public static FogPublishLine From(FogPublishItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var state = item.Outcome switch
        {
            FogPublishOutcome.Created => item.IsPreview ? "À créer" : "Créé",
            FogPublishOutcome.Updated => item.IsPreview ? "À mettre à jour" : "Mis à jour",
            FogPublishOutcome.Skipped => "Laissé de côté",
            FogPublishOutcome.Failed => "Échec",
            _ => "Identique",
        };
        var details = new[] { item.Error }
            .Concat(item.Outcome == FogPublishOutcome.Created ? [] : item.Changes.Select(c => c.ToString()))
            .Concat(item.Warnings)
            .Concat(item.Notes)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.Ordinal);
        var detail = string.Join(Environment.NewLine, details);
        return new FogPublishLine(item.Outcome, item.Title, state, detail.Length == 0 ? null : detail);
    }
}

/// <summary>Publication : réglages de <c>deployment.fog.publish</c>, aperçu des changements puis envoi, sans construire l'image.</summary>
public sealed partial class FogPublishViewModel : FogSectionViewModel
{
    /// <summary>Preset de l'aperçu montré : c'est lui qui est envoyé.</summary>
    private Preset? _previewed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private bool _isPreview;

    [ObservableProperty]
    private string? _summary;

    public FogPublishViewModel(FogContext context)
        : base(context)
    {
        Groups = new FogNamesFieldViewModel(() => Publish.Groups, FieldChanged);
        TargetDisk = new TargetDiskViewModel(() => Publish.TargetDisk, number: null, FieldChanged);
    }

    public override IReadOnlyList<string> IssuePaths => ["publish"];

    public bool Enabled
    {
        get => Publish.Enabled;
        set => Change(Publish.Enabled, value, v => Publish.Enabled = v, nameof(Enabled));
    }

    public bool CreateImage
    {
        get => Publish.CreateImage;
        set => Change(Publish.CreateImage, value, v => Publish.CreateImage = v, nameof(CreateImage));
    }

    public bool UploadSnapins
    {
        get => Publish.UploadSnapins;
        set => Change(Publish.UploadSnapins, value, v => Publish.UploadSnapins = v, nameof(UploadSnapins));
    }

    public bool UploadWinPE
    {
        get => Publish.UploadWinPE;
        set => Change(Publish.UploadWinPE, value, v => Publish.UploadWinPE = v, nameof(UploadWinPE));
    }

    public bool ActiveDirectoryDefaults
    {
        get => Publish.ActiveDirectoryDefaults;
        set => Change(Publish.ActiveDirectoryDefaults, value, v => Publish.ActiveDirectoryDefaults = v, nameof(ActiveDirectoryDefaults));
    }

    public FogNamesFieldViewModel Groups { get; }

    public string? GroupKernelArguments
    {
        get => Publish.GroupKernelArguments;
        set => Change(Publish.GroupKernelArguments, Verbatim(value), v => Publish.GroupKernelArguments = v, nameof(GroupKernelArguments));
    }

    /// <summary>Disque des hôtes de ces groupes et des postes importés.</summary>
    public TargetDiskViewModel TargetDisk { get; }

    public bool GroupActiveDirectory
    {
        get => Publish.GroupActiveDirectory;
        set => Change(Publish.GroupActiveDirectory, value, v => Publish.GroupActiveDirectory = v, nameof(GroupActiveDirectory));
    }

    /// <summary>Aperçu, ou compte rendu de l'envoi.</summary>
    public ObservableCollection<FogPublishLine> Lines { get; } = [];

    public bool HasReport => Lines.Count > 0;

    private bool CanPreview => Operation.IsIdle && !Connection.IsConnecting;

    /// <summary>Compare le preset et le serveur ; rien n'est écrit.</summary>
    [RelayCommand(CanExecute = nameof(CanPreview))]
    private async Task PreviewAsync()
    {
        Close();
        if (!Connection.IsConnected)
        {
            await Connection.ConnectAsync();
            if (!Connection.IsConnected)
            {
                return;
            }
        }

        // Copie : le preset reste modifiable, et l'envoi correspondra à l'aperçu.
        var preset = PresetSerializer.Load(PresetSerializer.Save(Session.Preset)).Preset;
        FogPublishReport? report = null;
        await Operation.RunAsync("Comparaison avec le serveur", async (progress, token) => report = await RunAsync(preset, apply: false, progress, token));
        if (report is not null)
        {
            Show(report);
            _previewed = preset;
            IsPreview = true;
        }
    }

    private bool CanSend => IsPreview && Operation.IsIdle && Connection.IsConnected && Lines.Any(l => l.Outcome is FogPublishOutcome.Created or FogPublishOutcome.Updated);

    /// <summary>Envoie ce que montre l'aperçu.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (_previewed is not { } preset)
        {
            return;
        }

        IsPreview = false;
        Lines.Clear();
        OnPropertyChanged(nameof(HasReport));
        FogPublishReport? report = null;
        await Operation.RunAsync("Publication", async (progress, token) => report = await RunAsync(preset, apply: true, progress, token));
        if (report is null)
        {
            // Annulé ou interrompu : les éléments déjà terminés restent affichés.
            return;
        }

        Show(report);
        if (report.HasFailures)
        {
            Context.Log.Error("Publication FOG : " + report.Summary);
        }
        else
        {
            Context.Log.Success("Publication FOG : " + report.Summary);
        }

        await Connection.ReloadListsAsync();
    }

    private bool CanClose => Operation.IsIdle;

    /// <summary>Referme l'aperçu ou le compte rendu.</summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        Lines.Clear();
        Summary = null;
        IsPreview = false;
        _previewed = null;
        OnPropertyChanged(nameof(HasReport));
    }

    public override void Reload()
    {
        Groups.Reload();
        TargetDisk.Reload();
        Close();
        base.Reload();
    }

    public override void OnConnectionChanged()
    {
        Groups.SetKnown(Connection.Lists.Groups.Select(g => g.Name));
        base.OnConnectionChanged();
    }

    protected override void RefreshCommands()
    {
        PreviewCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    private async Task<FogPublishReport> RunAsync(Preset preset, bool apply, IProgress<FogProgress> progress, CancellationToken token)
    {
        var client = Connection.Require();
        var inputs = CreateInputs();
        var relay = new FogRelay<FogPublishProgress>(p =>
        {
            progress.Report(new FogProgress(p.Current ?? p.Finished?.Title ?? "Publication", p.Percent));
            if (apply && p.Finished is { } item)
            {
                Context.Dispatcher.Post(() =>
                {
                    Lines.Add(FogPublishLine.From(item));
                    OnPropertyChanged(nameof(HasReport));
                });
            }
        });
        return await Task.Run(
            async () =>
            {
                using var publisher = new FogPublisher(
                    client,
                    preset,
                    inputs,
                    Connection.Secrets,
                    t => Connection.SignInAsync(preset.Deployment.Fog.Publish, t),
                    t => FogConnector.OpenShellAsync(preset.Deployment.Fog, Connection.Secrets, Context.Services.GetService(typeof(IFogServerShellFactory)) as IFogServerShellFactory, t));
                return apply
                    ? await publisher.PublishAsync(relay, token).ConfigureAwait(false)
                    : await publisher.PreviewAsync(relay, token).ConfigureAwait(false);
            },
            token);
    }

    /// <summary>Fichiers de la dernière construction, et version de l'image choisie.</summary>
    private FogPublishInputs CreateInputs()
    {
        var output = FogPublishInputs.FromOutput(
            Context.Build.Layout.OutputDirectory,
            string.IsNullOrEmpty(Session.PresetPath) ? null : Core.Utilities.WinPath.GetDirectoryName(Session.PresetPath),
            Context.Build.Layout.Root);
        var edition = TargetEdition.Of(Session);
        return new FogPublishInputs
        {
            Build = edition?.Build,
            IsServer = edition?.IsServer ?? false,
            Architecture = edition?.Architecture ?? default,
            OsId = output.OsId,
            SnapinsDirectory = output.SnapinsDirectory,
            WinPEMediaDirectory = output.WinPEMediaDirectory,
            PresetDirectory = output.PresetDirectory,
            OutputDirectory = output.OutputDirectory,
            WorkspaceDirectory = output.WorkspaceDirectory,
        };
    }

    private void Show(FogPublishReport report)
    {
        Lines.Clear();
        foreach (var item in report.Items)
        {
            Lines.Add(FogPublishLine.From(item));
        }

        Summary = report.Items.Count == 0 ? "Rien à publier" : null;
        OnPropertyChanged(nameof(HasReport));
        RefreshCommands();
    }
}
