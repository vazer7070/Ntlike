using Ntlike.Core.Deployment;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment;

/// <summary>Modes d'emploi des kits : des étapes et des faits, en lignes courtes.</summary>
public sealed class GeneratedReadmeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Readmes_AreShort(bool complete)
    {
        var preset = new Preset { Name = "Poste" };
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.SharePath = @"\\serveur\deploiement";
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ServerUrl = "https://fog.example/fog";
        preset.Deployment.Fog.GenerateCaptureKit = true;
        preset.Deployment.Fog.GenerateIpxeMenu = true;
        preset.Deployment.Fog.GenerateSnapins = true;
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Source = @"D:\Logiciels\outil.msi" });
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.ImportBootImage = complete;
        preset.Deployment.Wds.ConfigureClientUnattend = complete;
        preset.Deployment.Wds.AllowHandsFreeOverride = complete;

        var context = complete ? Deploy.Global(preset, tools: FakeAdkTools.Full) : Deploy.Global(preset, TestContexts.WimRequest());
        var files = DeploymentPlanner.CreateArtifacts(context)
            .SelectMany(s => s.Actions)
            .OfType<WriteTextFileAction>()
            .Where(a => a.Path.EndsWith(DeploymentLayout.ReadmeFileName, StringComparison.Ordinal))
            .ToList();

        if (Environment.GetEnvironmentVariable("NTLIKE_DUMP_README") is { Length: > 0 } dump)
        {
            foreach (var file in files)
            {
                File.WriteAllText(Path.Combine(dump, (complete ? "c-" : "s-") + file.Path[(file.Path.IndexOf("Output", StringComparison.Ordinal) + 7)..].Replace('\\', '-')), file.Content);
            }
        }

        Assert.Equal(5, files.Count);
        Assert.All(files, f =>
        {
            Assert.InRange(f.Content.Split('\n').Length, 5, 50);
            Assert.All(f.Content.Split('\n').Where(l => !l.StartsWith('|') && !l.StartsWith("Dism ", StringComparison.Ordinal)), l => Assert.True(l.Length <= 260, l));
        });
    }
}
