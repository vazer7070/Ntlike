using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Rapport d'un ordinateur, ouvert à la place de la liste.</summary>
public sealed partial class FogReportDetailViewModel : ObservableObject
{
    private readonly FogContext _context;

    /// <summary>Rapport de la construction de son image, si elle a été faite ici.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImageReport))]
    private string? _imageReport;

    public FogReportDetailViewModel(ComputerReportEntry entry, FogContext context)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        Operation = context.CreateOperation();
        Sections = [.. ComputerReportText.Details(entry)];
        Loading = FindImageReportAsync();
    }

    public ComputerReportEntry Entry { get; }

    public string Name => Entry.Name;

    public ComputerVerdict Verdict => Entry.Verdict;

    public string VerdictText => ComputerReportText.Verdict(Entry.Verdict);

    public string When => ComputerReportText.Date(Entry);

    public IReadOnlyList<string> Reasons => Entry.Reasons;

    public IReadOnlyList<ComputerReportSection> Sections { get; }

    /// <summary>Dernières lignes des journaux ; null sans erreur.</summary>
    public string? Journal => Entry.Report?.Journal is { Count: > 0 } lines ? string.Join(Environment.NewLine, lines) : null;

    public bool HasImageReport => ImageReport is not null;

    public FogOperation Operation { get; }

    /// <summary>Recherche du rapport de l'image ; attendue par les tests.</summary>
    internal Task Loading { get; }

    [RelayCommand]
    private void OpenImageReport()
    {
        if (ImageReport is { } file)
        {
            _context.Shell.OpenFile(file);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_context.Dialogs.SaveFile("Enregistrer le rapport", "Page web (*.html)|*.html|Données (*.json)|*.json", FileName(Name) + ".html") is { } path)
        {
            var isData = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && Entry.Report is not null;
            await Operation.RunAsync("Écriture de " + path, (_, token) => Task.Run(() => _context.Files.WriteAllText(path, isData ? Entry.Report!.ToJson() : ComputerReportExport.Html(Entry), TextFileEncoding.Utf8), token));
        }
    }

    /// <summary>Le nom vient de l'ordinateur.</summary>
    private static string FileName(string name) => name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_') ? name : "Rapport";

    private async Task FindImageReportAsync()
    {
        if (Entry.Report?.Image.Id is not { Length: > 0 } id)
        {
            return;
        }

        var (files, workspace) = (_context.Files, _context.Build.Layout.Root);
        try
        {
            ImageReport = await Task.Run(() => ImageReports.Find(files, workspace, id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Sans rapport de construction, le bouton reste absent.
        }
    }
}
