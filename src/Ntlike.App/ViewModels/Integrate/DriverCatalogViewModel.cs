using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Pilotes du catalogue Microsoft Update pour un périphérique : recherche par identifiant, téléchargement, ajout aux sources du preset.</summary>
public sealed partial class DriverCatalogViewModel(ProjectSession session, IUpdateCatalog catalog, OnlineUpdateDownloader downloader, ActivityLog log) : ObservableObject
{
    private readonly LatestTask _reading = new();
    private ImageTargets _targets = ImageTargets.Install;

    /// <summary>Résultats, le plus récent d'abord.</summary>
    public ObservableCollection<OnlineUpdateRow> Rows { get; } = [];

    /// <summary>La recherche est montrée.</summary>
    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>Périphérique et identifiant cherché.</summary>
    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>« Aucun résultat », ou l'échec de la recherche.</summary>
    [ObservableProperty]
    private string? _message;

    /// <summary>Une source a été ajoutée au preset.</summary>
    internal event EventHandler? SourceAdded;

    /// <summary>Fin de la recherche en cours.</summary>
    internal Task Reading => _reading.Completion;

    /// <summary>
    /// Cherche les pilotes d'un périphérique, de l'identifiant le plus précis au plus large : le catalogue ne trouve que les identifiants que le pilote
    /// déclare.
    /// </summary>
    /// <param name="device">Périphérique.</param>
    /// <param name="targets">Images auxquelles le pilote manque.</param>
    public Task SearchAsync(HardwareDevice device, ImageTargets targets)
    {
        _targets = targets == ImageTargets.None ? ImageTargets.Install : targets;
        Rows.Clear();
        IsOpen = true;
        Message = null;
        Title = device.DisplayName;
        return _reading.Start(async token =>
        {
            IsLoading = true;
            try
            {
                foreach (var id in device.HardwareIds.Concat(device.CompatibleIds.Take(2)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6))
                {
                    Title = $"{device.DisplayName} · {id}";
                    var page = await Task.Run(() => catalog.SearchAsync(id, 1, CatalogRead.Normal, token), token);
                    token.ThrowIfCancellationRequested();
                    var found = page.Updates.Where(u => u.IsDriver).OrderByDescending(u => u.Date).ToList();
                    if (found.Count == 0)
                    {
                        continue;
                    }

                    foreach (var update in found)
                    {
                        Rows.Add(new OnlineUpdateRow(update) { IsInPreset = Find(FolderOf(update)) is not null });
                    }

                    return;
                }

                Message = "Aucun résultat";
            }
            catch (UpdateCatalogException ex)
            {
                token.ThrowIfCancellationRequested();
                Message = ex.Message;
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    IsLoading = false;
                }
            }
        });
    }

    [RelayCommand]
    internal void Close()
    {
        _reading.Cancel();
        IsLoading = false;
        IsOpen = false;
        Rows.Clear();
    }

    /// <summary>Télécharge un pilote, l'extrait et l'ajoute aux sources.</summary>
    [RelayCommand]
    private void Add(OnlineUpdateRow? row)
    {
        if (row?.Update is not { } update)
        {
            return;
        }

        var (folder, preset, targets) = (FolderOf(update), session.Preset, _targets);
        WorkspaceFolders.Prepare(folder, IntegrationPaths.FromSession(session).WorkspaceRoot);
        row.Follow(downloader.AddDriver(update, folder, () =>
        {
            // Un autre preset a pu être ouvert pendant le téléchargement : il ne reçoit rien.
            if (!ReferenceEquals(preset, session.Preset))
            {
                log.Info($"Pilote téléchargé : {folder}");
                return;
            }

            if (Find(folder) is { } existing)
            {
                existing.Targets |= targets;
            }
            else
            {
                preset.Drivers.Sources.Add(new DriverSource { Path = folder, Label = update.Title, Targets = targets });
            }

            row.IsInPreset = true;
            session.MarkDirty();
            log.Success($"Pilote ajouté : {update.Title}.");
            SourceAdded?.Invoke(this, EventArgs.Empty);
        }));
    }

    private string FolderOf(CatalogUpdate update) => OnlineUpdateDownloader.DriverFolder(IntegrationPaths.FromSession(session).WorkspaceRoot, update);

    private DriverSource? Find(string folder) => session.Preset.Drivers.Sources.Find(s => s is not null && WinPath.EqualsPath(s.Path, folder));
}
