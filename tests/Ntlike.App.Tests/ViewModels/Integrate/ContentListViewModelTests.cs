using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public class ContentListViewModelTests
{
    private readonly List<(string Ids, RowAction Action)> _applied = [];
    private readonly ContentListViewModel _list;

    public ContentListViewModelTests()
    {
        _list = new ContentListViewModel(
            (rows, action) =>
            {
                _applied.Add((string.Join(",", rows.Select(r => r.Id)), action));
                foreach (var row in rows)
                {
                    row.Choice = action switch { RowAction.Add => RowChoice.Added, RowAction.Remove => RowChoice.Removed, _ => RowChoice.None };
                }

                _list!.Refresh();
            },
            "Tous")
        {
            Filters = [],
            Favorites = new TestHost().Session.Favorites["essai"],
        };
        _list.SetRows([Row("a1", "Réseau", 1024 * 1024), Row("a2", "Réseau", 1536 * 1024), Row("b1", "Son", null)]);
    }

    private static ContentRow Row(string id, string group, long? size) => new([id], id) { Group = group, SizeBytes = size, IsPresent = id != "b1" };

    [Fact]
    public void SearchIgnoresAccentsAndFiltersCombine()
    {
        _list.SearchText = "reseau 2";
        Assert.Equal("a2", Assert.Single(_list.Rows).Id);

        _list.SearchText = string.Empty;
        _list.Filter = ContentFilter.Absent;
        Assert.Equal("b1", Assert.Single(_list.Rows).Id);

        _list.SelectedGroup = "Réseau";
        Assert.Empty(_list.Rows);
        _list.SelectedGroup = null!;
        Assert.Equal("Réseau", _list.SelectedGroup);
    }

    [Fact]
    public void GroupsAreClosedUntilOpenedOrSearched()
    {
        _list.IsGrouped = true;
        Assert.Equal(["Réseau", "Son"], _list.Rows.Select(r => r.Name));
        Assert.Equal((2, "2,5 Mo"), (_list.Rows[0].Count, _list.Rows[0].SizeText));

        _list.Rows[0].IsExpanded = true;
        Assert.Equal(["Réseau", "a1", "a2", "Son"], _list.Rows.Select(r => r.Name));
        _list.Rows[0].IsExpanded = false;

        _list.SearchText = "a";
        Assert.Contains(_list.Rows, r => r.Id == "a1");
        _list.IsGrouped = false;
        Assert.DoesNotContain(_list.Rows, r => r.IsGroup);
    }

    [Fact]
    public void AGroupHasThreeStates()
    {
        _list.IsGrouped = true;
        var group = _list.Rows[0];
        Assert.False(group.IsRemoved);

        _list.Find("a1")!.IsRemoved = true;
        Assert.Null(group.IsRemoved);

        group.IsRemoved = true;
        Assert.Equal(("a1,a2", RowAction.Remove), _applied[^1]);
        Assert.True(group.IsRemoved);

        group.IsRemoved = false;
        Assert.Equal(("a1,a2", RowAction.Reset), _applied[^1]);
        Assert.False(group.IsRemoved);
    }

    [Fact]
    public void ACheckBoxActsOnTheSelectionItBelongsTo()
    {
        _list.Selection = [_list.Find("a1")!, _list.Find("b1")!];

        _list.Find("a2")!.IsAdded = true;
        Assert.Equal(("a2", RowAction.Add), _applied[^1]);
        _list.Find("a1")!.IsRemoved = true;
        Assert.Equal(("a1,b1", RowAction.Remove), _applied[^1]);
        _list.ToggleRemoveCommand.Execute(null);
        Assert.Equal(("a1,b1", RowAction.Reset), _applied[^1]);

        _list.Selection = [];
        Assert.False(_list.AddCommand.CanExecute(null));
    }

    [Fact]
    public void LongEngineMessagesAreShortenedAndKeptWhole()
    {
        var text = "Le paquet est destiné à une autre version de Windows, " + new string('x', 60) + " alors que l'image contient une édition différente de celle attendue.";

        var line = IssueLine.From(new ValidationIssue(IssueSeverity.Warning, "NTL-X-001", text));

        Assert.InRange(line.Message.Length, 1, 121);
        Assert.Contains(text, line.ToolTip, StringComparison.Ordinal);
        Assert.Equal("Court.", IntegrationText.Shorten("Court.").Message);
    }
}
