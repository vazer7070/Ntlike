using Ntlike.Core.Planning;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.TestSupport;

public class PlanAssertTests
{
    private const string Software = @"HKLM\NTLIKE_SOFTWARE";

    private static readonly RunProcessAction Load = new("reg.exe", "load \"" + Software + "\" \"C:\\M\\SOFTWARE\"");
    private static readonly RunProcessAction Unload = new("reg.exe", "unload \"" + Software + "\"");
    private static readonly ApplyRegistryAction Write = new([RegistryOperation.SetDword(Software + @"\X", "Y", 1)]);
    private static readonly UnhidePackagesAction Unhide = new(Software);

    [Fact]
    public void Loaded_hives_can_be_modified_then_unloaded()
    {
        PlanAssert.WellFormed([Step([Load, Write, Unhide], [Unload])]);
        PlanAssert.WellFormed([Step([Load, Write], [Unload]), Step([Load, Unhide], [Unload], "b")]);
    }

    [Fact]
    public void Unbalanced_or_missing_hives_are_reported()
    {
        AssertFails([Step([Write], [])], "Ruche modifiée sans avoir été chargée : " + Software);
        AssertFails([Step([Unhide], [])], "Ruche modifiée sans avoir été chargée : " + Software);
        AssertFails([Step([Load, Unload, Unhide], [])], "Ruche modifiée sans avoir été chargée : " + Software);
        AssertFails([Step([Load, Write], [])], "Ruches jamais déchargées : " + Software);
        AssertFails([Step([Load], []), Step([Write], [], "b"), Step([Unload], [], "c")], "Ruches jamais déchargées : " + Software);
        AssertFails([Step([Load, Load], [Unload])], "Ruche déjà chargée : " + Software);
        AssertFails([Step([Load, new UnhidePackagesAction(@"HKLM\SOFTWARE")], [Unload])], "HKLM\\SOFTWARE");
    }

    private static void AssertFails(PlanStep[] steps, string message)
    {
        var error = Record.Exception(() => PlanAssert.WellFormed(steps));
        Assert.NotNull(error);
        Assert.Contains(message, error.Message);
    }

    private static PlanStep Step(PlanAction[] actions, PlanAction[] cleanup, string id = "a") => new()
    {
        Id = id,
        Title = "Étape " + id,
        Actions = [.. actions],
        Finally = [.. cleanup],
    };
}
