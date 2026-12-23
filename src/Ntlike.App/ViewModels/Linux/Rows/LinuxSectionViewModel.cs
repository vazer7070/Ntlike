using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Linux.Rows;

/// <summary>Page d'une section Linux : listes d'éléments, propriétés seules, et valeurs proposées par l'image ouverte.</summary>
/// <typeparam name="TInventory">Ce que la page lit dans l'image.</typeparam>
public abstract class LinuxSectionViewModel<TInventory> : AdditionPageViewModel
    where TInventory : class
{
    private readonly string _root;

    /// <param name="root">Chemin de la section dans le preset (<c>linux.kernel</c>).</param>
    private protected LinuxSectionViewModel(AdditionServices services, LinuxContents contents, IPlanInputs inputs, ActivityLog log, string root)
        : base(services.Session)
    {
        Services = services;
        Contents = contents;
        _root = root;
        Fields = new LinuxFieldSet(services, inputs, root, OnChanged);
        Reading = new LinuxImageReadingViewModel(contents, log, ReadAsync, () => Show(null));
        contents.Invalidated += (_, _) => Check();
    }

    internal override Task Inspection => Task.WhenAll(base.Inspection, Fields.Checking, Reading.Completion);

    /// <summary>Système de l'image dont la page propose le contenu.</summary>
    public LinuxImageReadingViewModel Reading { get; }

    protected AdditionServices Services { get; }

    protected LinuxContents Contents { get; }

    private protected LinuxFieldSet Fields { get; }

    public override async Task OnActivatedAsync()
    {
        _ = Reading.ActivateAsync();
        await base.OnActivatedAsync();
        await Inspection;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        Fields.Cancel();
        Reading.Deactivate();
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
        Check();
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        _ = Fields.CheckAsync(EditDelay);
    }

    protected override void OnSessionChanged()
    {
        base.OnSessionChanged();
        Check();
    }

    private void Check()
    {
        if (IsActive)
        {
            _ = Fields.CheckAsync(TimeSpan.Zero);
        }
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        var inventory = await Contents.ReadAsync(_root, Read, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Show(inventory);
    }
}
