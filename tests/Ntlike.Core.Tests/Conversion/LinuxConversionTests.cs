using Ntlike.Core.Conversion;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Conversion;

/// <summary>Chaque résultat proposé pour une image Linux se construit, et lui seul.</summary>
public sealed class LinuxConversionTests
{
    private static readonly Dictionary<string, Func<LinuxImageInfo>> Images = new(StringComparer.Ordinal)
    {
        ["Ubuntu"] = LinuxSamples.UbuntuServer,
        ["Debian"] = LinuxSamples.DebianInstaller,
        ["Mint"] = LinuxSamples.Mint,
        ["AlmaLinux"] = LinuxSamples.AlmaLinux,
        ["Arch"] = LinuxSamples.Arch,
        ["Fedora"] = LinuxSamples.FedoraLive,
        ["Leap"] = () => LinuxSamples.Leap16(),
        ["Disque"] = () => LinuxSamples.UbuntuServer() with { Kind = LinuxImageKind.Disk },
        ["Archive"] = () => LinuxSamples.UbuntuServer() with { Kind = LinuxImageKind.RootFileSystem },
    };

    public static TheoryData<string, string> Conversions()
    {
        var data = new TheoryData<string, string>();
        foreach (var (name, image) in Images)
        {
            foreach (var format in LinuxConversion.Formats(image()))
            {
                data.Add(name, format.Extension);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Conversions))]
    public void Every_proposed_result_is_planned_alone(string name, string extension)
    {
        var image = Images[name]();
        var destination = "/resultats/copie" + extension;
        var preset = LinuxConversion.CreatePreset(image, destination)!;
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var plan = new PlanBuilder().Build(preset, request);

        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error);
        var outputs = LinuxConversion.OutputsOf(preset, request).Select(o => o.Replace('\\', '/')).ToList();
        if (outputs.Count == 1)
        {
            Assert.Equal(destination, outputs[0]);
        }
        else
        {
            // Un fichier par système, au nom du système.
            Assert.Equal(image.Variants.Select(v => $"/resultats/copie-{v.Id}{extension}").Order(StringComparer.Ordinal), outputs.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void A_disk_is_copied_without_being_opened()
    {
        var image = LinuxSamples.UbuntuServer() with { Kind = LinuxImageKind.Disk };
        var request = new BuildRequest { SourcePath = "/images/x.img", WorkspaceRoot = "/travail", LinuxImage = image };
        var scripts = new PlanBuilder().Build(LinuxConversion.CreatePreset(image, "/resultats/a.vhdx")!, request).Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script.Body).ToList();

        Assert.Contains(scripts, s => s.Contains("ntl_image_copy \"$SOURCE\"", StringComparison.Ordinal));
        Assert.DoesNotContain(scripts, s => s.Contains("ntl_image_open", StringComparison.Ordinal) || s.Contains("ntl_image_close", StringComparison.Ordinal));
    }

    [Fact]
    public void An_installer_only_gives_its_content()
    {
        Assert.Equal([".zip"], LinuxConversion.Formats(LinuxSamples.DebianInstaller()).Select(f => f.Extension));
        Assert.Null(LinuxConversion.CreatePreset(LinuxSamples.DebianInstaller(), "/resultats/a.vhdx"));
        Assert.Null(LinuxConversion.CreatePreset(LinuxSamples.UbuntuServer() with { Kind = LinuxImageKind.Disk }, "/resultats/a.zip"));
    }

    [Theory]
    [InlineData("copie.iso")]
    [InlineData("copie")]
    [InlineData(".vhdx")]
    public void An_unknown_result_has_no_preset(string name) => Assert.Null(LinuxConversion.CreatePreset(LinuxSamples.UbuntuServer(), "/resultats/" + name));
}
