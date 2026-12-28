using Ntlike.Core.Deployment.Disks;

namespace Ntlike.Core.Tests.Deployment.Disks;

/// <summary>Disque annoncé pour un poste FOG, d'après le seul disque que FOG inventorie.</summary>
public sealed class FogDiskPreviewTests
{
    private const string Model = "Samsung SSD 980 1TB";

    [Theory]
    [InlineData(null, null, null, null, "", false)]
    [InlineData(null, null, null, Model, Model, false)]
    [InlineData(null, "/dev/sda", null, Model, "/dev/sda", false)]
    [InlineData(null, "S64D", null, Model, Model, false)]
    [InlineData(null, "ZN1", null, Model, "ZN1", true)]
    [InlineData(null, null, "acpi=off diskselect=1", Model, "À demander", true)]
    [InlineData(TargetDiskChoice.Only, null, null, Model, Model, false)]
    [InlineData(TargetDiskChoice.Only, null, null, null, "Le seul", false)]
    [InlineData(TargetDiskChoice.Largest, null, "smallsize=1", Model, "Le plus grand", false)]
    [InlineData(TargetDiskChoice.Smallest, "/dev/sdb", "largesize=1", null, "/dev/sdb", false)]
    public void Preview_SaysWhatIsKnown_AndWhatIsNot(TargetDiskChoice? choice, string? device, string? arguments, string? model, string expected, bool uncertain)
    {
        var rule = choice is { } c ? FogTargetDisk.From(new TargetDiskOptions { Choice = c }) : null;

        var preview = FogDiskPreview.Of(rule, device, arguments, model, model is null ? null : "s64d ");

        Assert.Equal((expected, uncertain), (preview.Text, preview.IsUncertain));
    }
}
