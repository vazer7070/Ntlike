using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Linux.Rows;

/// <summary>Page d'une section Linux : listes d'éléments, propriétés seules, et valeurs proposées par l'image ouverte.</summary>
/// <typeparam name="TInventory">Ce que la page lit dans l'image.</typeparam>
public abstract partial class LinuxSectionViewModel<TInventory> : AdditionPageViewModel
    where TInventory : class
{
    private readonly LinuxContents _contents;
    private readonly string _root;
    private readonly LatestTask _reading = new();

    /// <summary>Erreur de lecture de l'image.</summary>
    [ObservableProperty]
    private string? _error;

    /// <param name="root">Chemin de la section dans le preset (<c>linux.kernel</c>).</param>
    private protected LinuxSectionViewModel(AdditionServices services, LinuxContents contents, IPlanInputs inputs, string root)
        : base(services.Session)
    {
        Services = services;
        _contents = contents;
        _root = root;
        Fields = new LinuxFieldSet(services, inputs, root, OnChanged);
        contents.Invalidated += (_, _) => Refresh();
        contents.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LinuxContents.Target))
            {
                Refresh();
            }
        };
    }

    internal override Task Inspection => Task.WhenAll(base.Inspection, Fields.Checking, Reading);

    /// <summary>Fin de la lecture de l'image.</summary>
    internal Task Reading => _reading.Completion;

    protected AdditionServices Services { get; }

    private protected LinuxFieldSet Fields { get; }

    public override async Task OnActivatedAsync()
    {
        Read();
        await base.OnActivatedAsync();
        await Inspection;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        Fields.Cancel();
        _reading.Cancel();
    }

    /// <summary>Lit l'image, hors du fil de l'interface.</summary>
    private protected abstract TInventory Read(ILinuxRoot root, CancellationToken cancellationToken);

    /// <summary>Montre ce que l'image propose ; null sans image.</summary>
    private protected abstract void Show(TInventory? inventory);

    /// <summary>Propose les mêmes valeurs dans un champ de chaque élément d'une liste.</summary>
    /// <param name="index">Rang du champ parmi les <see cref="RowSuggestion"/> de l'élément.</param>
    private protected static void Suggest(AdditionListViewModel list, int index, IReadOnlyList<Choice<string>> choices)
    {
        foreach (var row in list.Items.OfType<LinuxRowViewModel>())
        {
            row.Fields.OfType<RowSuggestion>().ElementAt(index).Choices = choices;
        }
    }

    protected override void Load()
    {
        base.Load();
        Fields.Load();
        if (IsActive)
        {
            _ = Fields.CheckAsync(TimeSpan.Zero);
        }
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        _ = Fields.CheckAsync(EditDelay);
    }

    protected override void OnSessionChanged()
    {
        base.OnSessionChanged();
        Refresh();
    }

    private void Refresh()
    {
        if (IsActive)
        {
            Read();
            _ = Fields.CheckAsync(TimeSpan.Zero);
        }
    }

    private void Read() => _reading.Start(async token =>
    {
        Error = null;
        TInventory? inventory = null;
        try
        {
            inventory = await _contents.ReadAsync(_root, Read, token);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            Error = RemoveText.Of(ex);
        }

        token.ThrowIfCancellationRequested();
        Show(inventory);
    });
}
