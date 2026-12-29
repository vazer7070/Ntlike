using Ntlike.Core.Conversion;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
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
        var outputs = LinuxMedia.For(image.Kind)!.Outputs(new LinuxPlanContext(new PlanContext(preset, request, new WorkspaceLayout("/travail"), new SecretResolver()), image));
        Assert.Equal(destination, Assert.Single(outputs).Item2.Replace('\\', '/'));
    }

    [Theory]
    [InlineData("copie.iso")]
    [InlineData("copie")]
    [InlineData(".vhdx")]
    public void An_unknown_result_has_no_preset(string name) => Assert.Null(LinuxConversion.CreatePreset(LinuxSamples.UbuntuServer(), "/resultats/" + name));
}
