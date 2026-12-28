using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Reports;

/// <summary>Identité de la construction, écrite dans l'image.</summary>
public sealed class BuildIdentityTests
{
    private static readonly DateTimeOffset Date = new(2026, 12, 28, 14, 30, 12, TimeSpan.FromHours(1));

    [Fact]
    public void Identifier_depends_on_the_date_and_the_workspace_only()
    {
        var identity = BuildIdentity.For("Poste", Date, @"C:\NTLike");

        Assert.Matches("^20261228-143012-[0-9A-F]{6}$", identity.Id);
        Assert.Equal(identity, BuildIdentity.For("Poste", Date, @"C:\NTLike"));
        Assert.Equal(identity.Id, BuildIdentity.For("Renommé", Date, @"C:\NTLike").Id);
        Assert.Equal(3, new[] { identity, BuildIdentity.For("Poste", Date.AddTicks(1), @"C:\NTLike"), BuildIdentity.For("Poste", Date, @"D:\NTLike") }
            .Select(i => i.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(@"C:\NTLike", @"c:\ntlike", true)]
    [InlineData(@"C:\NTLike", "C:/NTLike/./", true)]
    [InlineData(@"C:\NTLike", @"C:\Autre\..\NTLike\", true)]
    [InlineData(@"\\serveur\images", @"\\SERVEUR\Images", true)]
    [InlineData("/srv/NTLike", "/srv/./NTLike", true)]
    [InlineData("/srv/NTLike", "/srv/ntlike", false)]
    public void The_same_folder_gives_the_same_identifier(string a, string b, bool isSame) =>
        Assert.Equal(isSame, BuildIdentity.For("Poste", Date, new WorkspaceLayout(a).Root).Id == BuildIdentity.For("Poste", Date, new WorkspaceLayout(b).Root).Id);

    [Fact]
    public void Every_edition_receives_the_identity_just_before_its_unmount()
    {
        var plan = new PlanBuilder().Build(new Preset { Name = "Poste", Build = { Inventory = false } }, TestContexts.IsoRequest(1, 6));

        PlanAssert.WellFormed(plan.Steps);
        var steps = plan.Steps.Where(s => s.Id.Contains(":identity:", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, steps.Count);
        Assert.All(steps, s => Assert.NotNull(plan.Steps[plan.Steps.IndexOf(s) + 1].ClosesScope));
        var values = steps[0].Actions.OfType<ApplyRegistryAction>().Single().Operations;
        Assert.All(values, v => Assert.Equal(@"HKLM\NTLIKE_SOFTWARE\NTLike\Build", v.Key));
        Assert.Equal(["Id", "Preset", "Date", "Version"], values.Select(v => v.Name));
        Assert.Equal(plan.Identity, BuildIdentity.Read(name => values.Single(v => v.Name == name).Data));
    }

    [Fact]
    public void Nothing_is_written_when_the_preset_wants_no_trace()
    {
        var preset = new Preset { Name = "Poste", Build = { ImageIdentity = false } };

        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(1));

        Assert.DoesNotContain(plan.Steps.ActionsOf<ApplyRegistryAction>().SelectMany(a => a.Operations), o => o.Key.Contains("NTLike", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Poste")]
    [InlineData("Salle \"B\" $HOME `id` \\ l'été")]
    [InlineData("deux\nlignes")]
    public void Linux_file_is_read_back(string name)
    {
        var identity = BuildIdentity.For(name, Date, "/srv");

        var content = identity.ToLinux();

        Assert.Equal(identity with { PresetName = name.Replace('\n', ' ') }, BuildIdentity.ReadLinux(content));
        Assert.Equal(4, content.Count(c => c == '\n'));
    }

    [NonWindowsFact]
    public void A_shell_reads_the_Linux_file()
    {
        var identity = BuildIdentity.For("Salle \"B\" $HOME `id` \\ l'été", Date, "/srv");
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, identity.ToLinux());
            using var bash = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("bash", ["-c", $". '{file}'; printf '%s|%s' \"$BUILD_ID\" \"$PRESET\""]) { RedirectStandardOutput = true })!;
            Assert.Equal($"{identity.Id}|{identity.PresetName}", bash.StandardOutput.ReadToEnd());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("PRETTY_NAME=\"Ubuntu\"\n")]
    [InlineData(null)]
    public void Another_file_has_no_identity(string? content) => Assert.Null(BuildIdentity.ReadLinux(content));
}
