using Ntlike.App.ViewModels.Linux.Rows;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Liste de noms dont l'ordre compte.</summary>
public sealed class RowNamesTests
{
    [Fact]
    public void TheEndsOfTheList_OnlyMoveInside()
    {
        List<string> names = ["un", "deux", "trois"];
        var list = new RowNames("Noms", () => names, () => { }) { CanMove = true };
        var notified = 0;
        list.MoveUpCommand.CanExecuteChanged += (_, _) => notified++;
        Assert.Equal([false, true, true], list.Rows.Select(list.MoveUpCommand.CanExecute));
        Assert.Equal([true, true, false], list.Rows.Select(list.MoveDownCommand.CanExecute));

        list.MoveUpCommand.Execute(list.Rows[1]);

        Assert.Equal(["deux", "un", "trois"], names);
        Assert.Equal([false, true, true], list.Rows.Select(list.MoveUpCommand.CanExecute));
        Assert.True(notified > 0);
        list.RemoveCommand.Execute(list.Rows[2]);
        Assert.False(list.MoveDownCommand.CanExecute(list.Rows[1]));
    }
}
