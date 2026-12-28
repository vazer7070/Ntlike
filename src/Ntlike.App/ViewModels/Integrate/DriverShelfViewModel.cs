using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Pack gardé sur le disque.</summary>
/// <param name="Pack">Pack.</param>
/// <param name="IsWanted">Le preset ouvert, ou un preset récent, le demande.</param>
public sealed record DriverShelfRow(ShelvedDriverPack Pack, bool IsWanted)
{
    public string Name => string.Join(", ", Pack.Packs.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(3)) + (Pack.Packs.Count > 3 ? "…" : string.Empty);

    public string? System => Pack.Pack.Os?.Text;

    /// <summary>Date de la révision, ou son numéro.</summary>
    public string? Revision => Pack.Pack.Date is { } date ? Text(date) : Pack.Pack.Version;

    public string Size => IntegrationText.Size(Pack.SizeBytes);

    public string LastUsed => Text(DateOnly.FromDateTime(Pack.LastUsed.LocalDateTime));

    public string State => Pack.IsSuperseded ? "Remplacé" : IsWanted ? string.Empty : "Inutilisé";

    /// <summary>Modèles servis et dossier.</summary>
    public string Details => string.Join("\n", Pack.Packs.Select(p => p.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).Append(Pack.Folder));

    private static string Text(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}

/// <summary>Packs gardés sur le disque (<c>{workspace}\Drivers</c>), communs à tous les presets : taille, dernier usage et suppression.</summary>
public sealed partial class DriverShelfViewModel(ProjectSession session, IDialogService dialogs, BusyService busy, ActivityLog log) : ObservableObject
{
    private readonly LatestTask _reading = new();

    public ObservableCollection<DriverShelfRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    private DriverShelfRow? _selected;

    /// <summary>« Packs sur le disque (3, 4,2 Go) ».</summary>
    [ObservableProperty]
    private string _header = "Packs sur le disque";

    /// <summary>Un pack a été supprimé.</summary>
    internal event EventHandler? Deleted;

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Reading => _reading.Completion;

    private string Root => DriverPackStore.DefaultRoot(IntegrationPaths.FromSession(session).WorkspaceRoot);

    /// <summary>Relit le dossier.</summary>
    internal Task ReadAsync() => _reading.Start(async token =>
    {
        var (root, current, recent) = (Root, session.Preset, session.Settings.RecentPresets.ToList());
        var rows = await Task.Run(
            () =>
            {
                var packs = DriverPackShelf.Read(root, token);
                var unused = packs.Count == 0 ? [] : DriverPackShelf.Unused(packs, recent.Select(Load).OfType<Preset>().Prepend(current));
                return packs.Select(p => new DriverShelfRow(p, !unused.Contains(p))).ToList();
            },
            token);
        token.ThrowIfCancellationRequested();
        var folder = Selected?.Pack.Folder;
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }

        Selected = Rows.FirstOrDefault(r => r.Pack.Folder == folder);
        Header = rows.Count == 0 ? "Packs sur le disque" : $"Packs sur le disque ({rows.Count}, {IntegrationText.Size(rows.Sum(r => r.Pack.SizeBytes))})";
        DeleteOldCommand.NotifyCanExecuteChanged();
        DeleteUnusedCommand.NotifyCanExecuteChanged();
    });

    private bool HasSelection => Selected is not null;

    private bool HasOld => Rows.Any(r => r.Pack.IsSuperseded);

    private bool HasUnused => Rows.Any(r => !r.IsWanted);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task DeleteAsync() => DeleteAsync("Supprimer un pack", [Selected!]);

    /// <summary>Révisions qu'une plus récente remplace.</summary>
    [RelayCommand(CanExecute = nameof(HasOld))]
    private Task DeleteOldAsync() => DeleteAsync("Supprimer les anciennes révisions", [.. Rows.Where(r => r.Pack.IsSuperseded)]);

    /// <summary>Packs que ni le preset ouvert ni les presets récents ne demandent.</summary>
    [RelayCommand(CanExecute = nameof(HasUnused))]
    private Task DeleteUnusedAsync() => DeleteAsync("Supprimer les packs inutilisés", [.. Rows.Where(r => !r.IsWanted)]);

    private async Task DeleteAsync(string title, IReadOnlyList<DriverShelfRow> rows)
    {
        if (!dialogs.Confirm(title, $"{IntegrationText.Join([.. rows.Select(r => r.Name)])}\n\n{IntegrationText.Size(rows.Sum(r => r.Pack.SizeBytes))} à libérer.", isDanger: true))
        {
            return;
        }

        var root = Root;
        using (busy.Begin("Suppression des packs…"))
        {
            try
            {
                await Task.Run(() =>
                {
                    foreach (var row in rows)
                    {
                        DriverPackShelf.Delete(root, row.Pack);
                    }
                });
                log.Success($"{IntegrationText.Count(rows.Count, "pack supprimé", "packs supprimés")} : {IntegrationText.Size(rows.Sum(r => r.Pack.SizeBytes))}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                log.Error($"Suppression impossible : {ex.Message}");
                dialogs.ShowError(title, ex.Message);
            }
        }

        await ReadAsync();
        Deleted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Preset récent ; null s'il n'est plus lisible.</summary>
    private static Preset? Load(string path)
    {
        try
        {
            return PresetSerializer.LoadFile(path).Preset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            return null;
        }
    }
}
