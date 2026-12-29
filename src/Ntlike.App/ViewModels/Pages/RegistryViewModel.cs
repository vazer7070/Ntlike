using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Page « Registre » : opérations de registre, explorateur des ruches de l'image et fichiers .reg, vérifiés comme à la planification.
/// Écrit <c>registry.regFiles</c> et <c>registry.operations</c>.
/// </summary>
public sealed partial class RegistryViewModel : PageViewModel
{
    /// <summary>Onglet « Opérations ».</summary>
    public const int OperationsTab = 0;

    /// <summary>Onglet « Image ».</summary>
    public const int ImageTab = 1;

    /// <summary>Onglet « Fichiers .reg ».</summary>
    public const int FilesTab = 2;

    private const string RegFilter = "Fichiers de registre (*.reg)|*.reg|Tous les fichiers (*.*)|*.*";
    private const int MaxListedLines = 8;

    private readonly IDialogService _dialogs;
    private readonly ActivityLog _log;
    private readonly BusyService _busy;
    private readonly IFileSystem _fileSystem;
    private readonly RegFileInspector _inspector;
    private readonly PresetPathResolver _paths;
    private readonly PresetSectionValidator _validator;
    private readonly Lock _workLock = new();
    private CancellationTokenSource? _checkCancellation;
    private bool _isActive;
    private int _pendingWork;

    public RegistryViewModel(
        ProjectSession session,
        IDialogService dialogs,
        ActivityLog log,
        BusyService busy,
        IFileSystem fileSystem,
        RegFileInspector inspector,
        PresetPathResolver paths,
        PresetSectionValidator validator,
        ImageRegistryReader registry,
        IMessenger messenger)
        : base(session)
    {
        _dialogs = dialogs;
        _log = log;
        _busy = busy;
        _fileSystem = fileSystem;
        _inspector = inspector;
        _paths = paths;
        _validator = validator;
        Browser = new RegistryBrowserViewModel(session, messenger, registry, OpenOperation, DiscardOperations);
        RegFiles = new PathListEditorViewModel(() => Session.Preset.Registry.RegFiles, session.MarkDirty, dialogs, () => _paths.PresetDirectory)
        {
            AllowFolders = false,
            FileFilter = RegFilter,
            DialogTitle = "Ajouter des fichiers .reg",
        };
        RegFiles.Changed += (_, _) => SyncFiles();
        ReloadWithPreset(Reload);
        Reload();
    }

    public override string Title => "Registre";

    public override string Glyph => "\uE8D7";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 30;

    /// <summary>Onglet affiché.</summary>
    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Explorateur des ruches de l'image.</summary>
    public RegistryBrowserViewModel Browser { get; }

    /// <summary>Saisie des chemins de fichiers .reg (la page affiche elle-même la liste, dans <see cref="Files"/>).</summary>
    public PathListEditorViewModel RegFiles { get; }

    /// <summary>Fichiers .reg du preset, dans l'ordre d'application.</summary>
    public ObservableCollection<RegFileRowViewModel> Files { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    [NotifyCanExecuteChangedFor(nameof(MoveFileUpCommand), nameof(MoveFileDownCommand), nameof(RemoveFileCommand), nameof(ConvertFileCommand))]
    private RegFileRowViewModel? _selectedFile;

    public bool HasFiles => Files.Count > 0;

    public bool HasSelectedFile => SelectedFile is not null;

    public string FilesHeader => Files.Count == 0 ? "Fichiers .reg" : $"Fichiers .reg ({Files.Count})";

    /// <summary>Vérification des fichiers en cours, ou terminée, avec celles qu'elle a remplacées.</summary>
    public Task FilesCheck { get; private set; } = Task.CompletedTask;

    /// <summary>Opérations personnalisées, dans l'ordre d'application.</summary>
    public ObservableCollection<RegistryOperationViewModel> Operations { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedOperation))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateOperationCommand), nameof(RemoveOperationCommand), nameof(MoveOperationUpCommand), nameof(MoveOperationDownCommand))]
    private RegistryOperationViewModel? _selectedOperation;

    public bool HasOperations => Operations.Count > 0;

    public bool HasSelectedOperation => SelectedOperation is not null;

    public string OperationsHeader => Operations.Count == 0 ? "Opérations" : $"Opérations ({Operations.Count})";

    /// <summary>Résumé des opérations, avec le nombre de celles à corriger.</summary>
    public string OperationsSummary
    {
        get
        {
            var text = Operations.Count switch
            {
                0 => "Aucune opération",
                1 => "1 opération",
                var n => $"{n} opérations",
            };
            return Operations.Count(o => !o.IsValid) switch
            {
                0 => text,
                var n => $"{text}, dont {n} à corriger",
            };
        }
    }

    /// <summary>Les fichiers ont pu changer depuis la dernière visite : ils sont relus à chaque affichage de la page.</summary>
    public override Task OnActivatedAsync()
    {
        _isActive = true;
        RefreshFiles();
        ValidateOperations();
        return SelectedTab == ImageTab ? Task.WhenAll(FilesCheck, Browser.ActivateAsync()) : FilesCheck;
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _checkCancellation?.Cancel();
        Browser.Deactivate();
        SelectedOperation?.NormalizeKey();
    }

    partial void OnSelectedTabChanged(int value)
    {
        if (_isActive && value == ImageTab)
        {
            _ = Browser.ActivateAsync();
        }
    }

    /// <summary>Relit le preset (chargement, nouveau preset).</summary>
    public void Reload()
    {
        StatusMessage = null;
        RegFiles.NewItem = string.Empty;
        RegFiles.Reload();
        Files.Clear();
        SyncFiles();
        SelectedFile = Files.FirstOrDefault();

        Operations.Clear();
        foreach (var operation in PresetOperations.Where(o => o is not null))
        {
            Operations.Add(new RegistryOperationViewModel(operation, OnOperationEdited));
        }

        ValidateOperations();
        SelectedOperation = Operations.FirstOrDefault();
    }

    // ----- Fichiers .reg -----

    /// <summary>Choisit des fichiers .reg ; leur chemin est relatif au preset (<c>{preset}</c>) quand ils sont rangés à côté de lui.</summary>
    [RelayCommand]
    private void BrowseRegFiles()
    {
        var files = _dialogs.OpenFiles("Ajouter des fichiers .reg", RegFilter, _paths.PresetDirectory);
        RegFiles.AddRange(files.Select(_paths.ToPortablePath));
    }

    /// <summary>Relit tous les fichiers.</summary>
    [RelayCommand]
    private void RefreshFiles()
    {
        foreach (var file in Files)
        {
            file.NeedsCheck = true;
        }

        StartCheck();
    }

    [RelayCommand(CanExecute = nameof(HasSelectedFile))]
    private void RemoveFile()
    {
        if (SelectedFile is { } file)
        {
            RemoveFile(file);
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveFileUp))]
    private void MoveFileUp() => MoveFile(-1);

    private bool CanMoveFileUp() => SelectedFile is not null && Files.IndexOf(SelectedFile) > 0;

    [RelayCommand(CanExecute = nameof(CanMoveFileDown))]
    private void MoveFileDown() => MoveFile(1);

    private bool CanMoveFileDown() => SelectedFile is not null && Files.IndexOf(SelectedFile) < Files.Count - 1;

    /// <summary>
    /// Remplace un fichier .reg par ses opérations, modifiables une par une. C'est aussi le moyen d'écarter les clés refusées
    /// d'un fichier, puisqu'une seule suffit à bloquer la construction.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanConvertFile))]
    private Task ConvertFileAsync() => RunAsync("Conversion du fichier .reg", async () =>
    {
        if (SelectedFile is not { } file)
        {
            return;
        }

        var inspection = await _inspector.InspectAsync(file.Path).ConfigureAwait(true);
        if (ReadImport(inspection, file.FileName) is not { } import)
        {
            return;
        }

        // Le fichier quitte la liste : ce qui ne peut pas être repris serait perdu sans rien dire.
        if (import.SkippedCount > 0
            && !_dialogs.Confirm("Convertir en opérations", $"Remplacer « {file.FileName} » par ses {import.Operations.Count} opérations ?" + DescribeSkipped(import)))
        {
            return;
        }

        // En tête de la liste : avant les opérations personnalisées, comme le fichier.
        InsertOperations(0, import.Operations);
        RemoveFile(file);
        SelectedTab = OperationsTab;
        ReportImport(import, file.FileName);
    });

    private bool CanConvertFile() => SelectedFile is { HasOperations: true };

    private List<string> PresetFiles => Session.Preset.Registry.RegFiles;

    private void RemoveFile(RegFileRowViewModel file)
    {
        var index = Files.IndexOf(file);
        if (index < 0)
        {
            return;
        }

        PresetFiles.RemoveAt(index);
        Session.MarkDirty();
        RegFiles.Reload();
        SyncFiles();
        SelectedFile = Files.Count == 0 ? null : Files[Math.Min(index, Files.Count - 1)];
    }

    private void MoveFile(int offset)
    {
        if (SelectedFile is not { } file || Files.IndexOf(file) is var index && (index < 0 || index + offset < 0 || index + offset >= Files.Count))
        {
            return;
        }

        (PresetFiles[index], PresetFiles[index + offset]) = (PresetFiles[index + offset], PresetFiles[index]);
        Session.MarkDirty();
        RegFiles.Reload();
        Files.Move(index, index + offset);
        SelectedFile = file;
        NotifyFileCommands();
    }

    /// <summary>Aligne les lignes affichées sur la liste du preset ; les fichiers déjà vérifiés ne sont pas relus.</summary>
    private void SyncFiles()
    {
        var selected = SelectedFile;
        var known = Files.ToList();
        var rows = new List<RegFileRowViewModel>();
        RegFileRowViewModel? added = null;
        foreach (var path in PresetFiles)
        {
            var row = known.FirstOrDefault(r => r.Path == (path ?? string.Empty));
            if (row is null)
            {
                row = new RegFileRowViewModel(path ?? string.Empty);
                added ??= row;
            }
            else
            {
                known.Remove(row);
            }

            rows.Add(row);
        }

        Files.Clear();
        foreach (var row in rows)
        {
            Files.Add(row);
        }

        SelectedFile = added ?? (selected is not null && rows.Contains(selected) ? selected : rows.FirstOrDefault());
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(FilesHeader));
        NotifyFileCommands();
        StartCheck();
    }

    private void NotifyFileCommands()
    {
        MoveFileUpCommand.NotifyCanExecuteChanged();
        MoveFileDownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Lit en arrière-plan les fichiers à vérifier (rien n'est lu tant que la page n'est pas affichée).</summary>
    private void StartCheck()
    {
        if (!_isActive)
        {
            return;
        }

        _checkCancellation?.Cancel();
        _checkCancellation = new CancellationTokenSource();
        var check = CheckFilesAsync(Files.Where(f => f.NeedsCheck).ToList(), _checkCancellation.Token);
        FilesCheck = FilesCheck.IsCompleted ? check : Task.WhenAll(FilesCheck, check);
    }

    private async Task CheckFilesAsync(IReadOnlyList<RegFileRowViewModel> rows, CancellationToken cancellationToken)
    {
        BeginWork();
        try
        {
            foreach (var row in rows)
            {
                RegFileInspection inspection;
                try
                {
                    inspection = await _inspector.InspectAsync(row.Path, cancellationToken).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Un fichier illisible ne doit pas empêcher de vérifier les suivants.
                    inspection = new RegFileInspection
                    {
                        Path = row.Path,
                        Messages = [new RegFileMessage(IssueSeverity.Error, $"Lecture impossible : {ex.Message}")],
                    };
                }

                cancellationToken.ThrowIfCancellationRequested();
                row.Apply(inspection, _validator.Validate($"registry.regFiles[{Files.IndexOf(row)}]"));
                ConvertFileCommand.NotifyCanExecuteChanged();
            }
        }
        catch (OperationCanceledException)
        {
            // Page quittée ou liste modifiée : une autre vérification prend le relais.
        }
        finally
        {
            EndWork();
        }
    }

    // ----- Opérations personnalisées -----

    /// <summary>Ajoute une opération après celle sélectionnée, sur la même clé.</summary>
    [RelayCommand]
    private void AddOperation() =>
        InsertOperations(NextOperationIndex, [new RegistryOperation { Key = SelectedOperation?.Operation.Key ?? string.Empty }]);

    [RelayCommand(CanExecute = nameof(HasSelectedOperation))]
    private void DuplicateOperation()
    {
        if (SelectedOperation is { } selected)
        {
            InsertOperations(NextOperationIndex, [OfflineRegistryTranslator.WithKey(selected.Operation, selected.Operation.Key)]);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedOperation))]
    private void RemoveOperation()
    {
        if (SelectedOperation is not { } selected)
        {
            return;
        }

        var index = Operations.IndexOf(selected);
        PresetOperations.Remove(selected.Operation);
        Operations.Remove(selected);
        SelectedOperation = Operations.Count == 0 ? null : Operations[Math.Min(index, Operations.Count - 1)];
        AfterOperationsChanged();
    }

    [RelayCommand(CanExecute = nameof(CanMoveOperationUp))]
    private void MoveOperationUp() => MoveOperation(-1);

    private bool CanMoveOperationUp() => SelectedOperation is not null && Operations.IndexOf(SelectedOperation) > 0;

    [RelayCommand(CanExecute = nameof(CanMoveOperationDown))]
    private void MoveOperationDown() => MoveOperation(1);

    private bool CanMoveOperationDown() => SelectedOperation is not null && Operations.IndexOf(SelectedOperation) < Operations.Count - 1;

    [RelayCommand(CanExecute = nameof(HasOperations))]
    private void ClearOperations()
    {
        if (_dialogs.Confirm("Tout supprimer", $"Supprimer les {Operations.Count} opérations de la liste ?"))
        {
            SelectedOperation = null;
            PresetOperations.Clear();
            Operations.Clear();
            AfterOperationsChanged();
        }
    }

    /// <summary>Ajoute à la liste les opérations d'un fichier .reg.</summary>
    [RelayCommand]
    private Task ImportOperationsAsync() => RunAsync("Importation du fichier .reg", async () =>
    {
        if (_dialogs.OpenFile("Importer un fichier .reg", RegFilter, _paths.PresetDirectory) is not { } path)
        {
            return;
        }

        var inspection = await _inspector.InspectFileAsync(path).ConfigureAwait(true);
        var name = new RegFileRowViewModel(path).FileName;
        if (ReadImport(inspection, name) is { } import)
        {
            InsertOperations(Operations.Count, import.Operations);
            ReportImport(import, name);
            if (import.SkippedCount > 0 || import.Remarks.Count > 0)
            {
                _dialogs.ShowWarning("Import partiel", StatusMessage + DescribeSkipped(import));
            }
        }
    });

    /// <summary>Écrit les opérations valides dans un fichier .reg (UTF-16 avec BOM, format de regedit).</summary>
    [RelayCommand(CanExecute = nameof(HasOperations))]
    private Task ExportOperationsAsync() => RunAsync("Exportation des opérations", async () =>
    {
        var valid = Operations.Where(o => o.IsValid).Select(o => o.Operation).ToList();
        if (valid.Count == 0)
        {
            _dialogs.ShowWarning("Export impossible", "Aucune opération valide.");
            return;
        }

        if (_dialogs.SaveFile("Exporter les opérations", RegFilter, "operations-registre.reg", _paths.PresetDirectory) is not { } path)
        {
            return;
        }

        var content = RegFileWriter.Write(valid);
        await Task.Run(() => _fileSystem.WriteAllText(path, content, TextFileEncoding.Utf16LeBom)).ConfigureAwait(true);
        StatusMessage = valid.Count == 1 ? "1 opération exportée." : $"{valid.Count} opérations exportées.";
        _log.Success($"{StatusMessage} Fichier : {path}");

        var remarks = new List<string>();
        if (Operations.Count > valid.Count)
        {
            remarks.Add($"Non exportées, en erreur : {Operations.Count - valid.Count}.");
        }

        if (valid.Count(o => o.OnlyIfKeyExists) is > 0 and var conditional)
        {
            remarks.Add($"Condition « si la clé existe » perdue : {conditional}.");
        }

        if (valid.Count(o => o is { Kind: RegistryOperationKind.SetValue, Sensitive: true }) is > 0 and var sensitive)
        {
            remarks.Add($"Valeurs sensibles écrites en clair : {sensitive}.");
        }

        if (remarks.Count > 0)
        {
            _dialogs.ShowWarning("Export", string.Join("\n", remarks));
        }
    });

    private List<RegistryOperation> PresetOperations => Session.Preset.Registry.Operations;

    private int NextOperationIndex => SelectedOperation is null ? Operations.Count : Operations.IndexOf(SelectedOperation) + 1;

    private void InsertOperations(int index, IReadOnlyList<RegistryOperation> operations)
    {
        // La liste du preset est repérée par l'opération qui suit : elle pourrait contenir des entrées nulles, non affichées.
        var presetIndex = index < Operations.Count ? PresetOperations.IndexOf(Operations[index].Operation) : PresetOperations.Count;
        PresetOperations.InsertRange(presetIndex, operations);
        for (var i = 0; i < operations.Count; i++)
        {
            Operations.Insert(index + i, new RegistryOperationViewModel(operations[i], OnOperationEdited));
        }

        AfterOperationsChanged();
        if (operations.Count > 0)
        {
            SelectedOperation = Operations[index];
        }
    }

    /// <summary>Inscrit une opération créée par l'explorateur ; elle remplace celle qui portait sur la même valeur ou la même clé.</summary>
    private void OpenOperation(RegistryOperation operation, bool edit)
    {
        var existing = Operations.FirstOrDefault(o => ReferenceEquals(o.Operation, operation));
        if (existing is null)
        {
            if (operation.Key.Contains('/', StringComparison.Ordinal))
            {
                _dialogs.ShowError("Registre", "« / » dans le nom de la clé : à écrire dans un fichier .reg.");
                return;
            }

            operation.Key = RegistryTarget.Portable(operation.Key);

            // Une création (« Nouvelle clé », « Nouvelle valeur ») n'a pas encore de nom : elle ne remplace rien.
            var isDraft = operation.Key.EndsWith('\\') || operation is { Kind: RegistryOperationKind.SetValue, Name: null, Data: null, Sensitive: false };
            var replaced = isDraft ? null : Operations.LastOrDefault(o => RegistryTarget.IsSame(o.Operation, operation));
            var index = replaced is null ? Operations.Count : Operations.IndexOf(replaced);
            if (replaced is not null)
            {
                PresetOperations.Remove(replaced.Operation);
                Operations.RemoveAt(index);
            }

            InsertOperations(index, [operation]);
            existing = Operations[index];
        }

        SelectedOperation = existing;
        if (edit)
        {
            SelectedTab = OperationsTab;
        }
    }

    private void DiscardOperations(IReadOnlyCollection<RegistryOperation> operations)
    {
        foreach (var row in Operations.Where(o => operations.Contains(o.Operation)).ToList())
        {
            PresetOperations.Remove(row.Operation);
            Operations.Remove(row);
        }

        SelectedOperation ??= Operations.FirstOrDefault();
        AfterOperationsChanged();
    }

    private void MoveOperation(int offset)
    {
        if (SelectedOperation is not { } selected || Operations.IndexOf(selected) is var index && (index < 0 || index + offset < 0 || index + offset >= Operations.Count))
        {
            return;
        }

        var first = PresetOperations.IndexOf(selected.Operation);
        var second = PresetOperations.IndexOf(Operations[index + offset].Operation);
        (PresetOperations[first], PresetOperations[second]) = (PresetOperations[second], PresetOperations[first]);
        Operations.Move(index, index + offset);
        SelectedOperation = selected;
        AfterOperationsChanged();
    }

    private void OnOperationEdited(RegistryOperationViewModel operation)
    {
        Session.MarkDirty();
        StatusMessage = null;
        operation.Refresh(_validator.Validate($"registry.operations[{PresetOperations.IndexOf(operation.Operation)}]"));
        OnPropertyChanged(nameof(OperationsSummary));
    }

    private void AfterOperationsChanged()
    {
        Session.MarkDirty();
        StatusMessage = null;
        ValidateOperations();
        MoveOperationUpCommand.NotifyCanExecuteChanged();
        MoveOperationDownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Recalcule les messages de toutes les opérations.</summary>
    private void ValidateOperations()
    {
        const string prefix = "registry.operations[";
        var issues = _validator.Validate(prefix)
            .ToLookup(i => i.Path![prefix.Length..].Split(']')[0], StringComparer.Ordinal);
        foreach (var operation in Operations)
        {
            operation.Refresh(issues[PresetOperations.IndexOf(operation.Operation).ToString(System.Globalization.CultureInfo.InvariantCulture)].ToList());
        }

        OnPropertyChanged(nameof(HasOperations));
        OnPropertyChanged(nameof(OperationsHeader));
        OnPropertyChanged(nameof(OperationsSummary));
        Browser.RefreshChanges();
        ClearOperationsCommand.NotifyCanExecuteChanged();
        ExportOperationsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>La clé quittée prend sa forme normalisée, même si le champ n'a pas perdu le focus.</summary>
    partial void OnSelectedOperationChanged(RegistryOperationViewModel? oldValue, RegistryOperationViewModel? newValue) => oldValue?.NormalizeKey();

    // ----- Import -----

    /// <summary>Opérations à reprendre d'un fichier lu, ou null après avoir expliqué pourquoi c'est impossible.</summary>
    private RegFileImport? ReadImport(RegFileInspection inspection, string fileName)
    {
        if (!inspection.WasRead || inspection.HasSyntaxErrors)
        {
            var errors = inspection.Messages.Where(m => m.Severity >= IssueSeverity.Warning).Select(m => m.Text).ToList();
            _dialogs.ShowError("Import impossible", $"« {fileName} » ne peut pas être importé.\n\n{ListLines(errors)}");
            return null;
        }

        var import = RegFileImport.From(inspection);
        if (import.Operations.Count == 0)
        {
            _dialogs.ShowError(
                "Import impossible",
                $"« {fileName} » : aucune opération à reprendre." + DescribeSkipped(import));
            return null;
        }

        return import;
    }

    private void ReportImport(RegFileImport import, string fileName)
    {
        StatusMessage = import.Operations.Count == 1
            ? $"1 opération importée de « {fileName} »."
            : $"{import.Operations.Count} opérations importées de « {fileName} ».";
        _log.Success(StatusMessage);
    }

    private static string DescribeSkipped(RegFileImport import)
    {
        var text = string.Empty;
        if (import.SkippedCount > 0)
        {
            text += $"\n\nNon reprises ({import.SkippedCount}) :\n{ListLines(import.SkipReasons)}";
        }

        if (import.Remarks.Count > 0)
        {
            text += $"\n\nÀ noter :\n{ListLines(import.Remarks)}";
        }

        return text;
    }

    private static string ListLines(IReadOnlyCollection<string> lines) =>
        string.Join('\n', lines.Take(MaxListedLines).Select(l => $"• {l}"))
        + (lines.Count > MaxListedLines ? $"\n… et {lines.Count - MaxListedLines} de plus" : string.Empty);

    /// <summary>Exécute une opération longue : occupation signalée, erreurs journalisées et affichées.</summary>
    private async Task RunAsync(string label, Func<Task> action)
    {
        BeginWork();
        try
        {
            using (_busy.Begin($"{label}…"))
            {
                await action().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"{label} : {ex.Message}");
            _dialogs.ShowError(label, ex.Message);
        }
        finally
        {
            EndWork();
        }
    }

    private void BeginWork() => CountWork(1);

    private void EndWork() => CountWork(-1);

    /// <summary>Une vérification et une commande peuvent se terminer en même temps quand il n'y a pas de fil d'interface (tests).</summary>
    private void CountWork(int change)
    {
        lock (_workLock)
        {
            _pendingWork += change;
            IsBusy = _pendingWork > 0;
        }
    }
}
