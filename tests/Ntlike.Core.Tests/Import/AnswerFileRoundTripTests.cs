using System.Xml.Linq;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Unattend;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Import;

/// <summary>Un fichier écrit par NTLike, relu puis réécrit, est le même.</summary>
public sealed class AnswerFileRoundTripTests
{
    private const int Seeds = 250;

    [Fact]
    public void Samples_CoverEveryProperty()
    {
        Assert.Empty(typeof(UnattendOptions).GetProperties().Select(p => p.Name).Except(AnswerFileSamples.Unattend.Keys));
        Assert.Empty(typeof(DomainJoinOptions).GetProperties().Select(p => p.Name).Except(AnswerFileSamples.Domain.Keys));
    }

    [Theory]
    [InlineData(UnattendScenario.MediaInstall)]
    [InlineData(UnattendScenario.ImageEmbedded)]
    [InlineData(UnattendScenario.Sysprep)]
    [InlineData(UnattendScenario.WdsClient)]
    public void EveryFileNtlikeCanWrite_ComesBackIdentical(UnattendScenario scenario)
    {
        var failures = new List<string>();
        for (var seed = 0; seed < Seeds; seed++)
        {
            var (options, domain) = AnswerFileSamples.Create(seed);
            var wds = scenario == UnattendScenario.WdsClient ? new WdsClientSettings { Username = "svc-wds", Domain = "CORP", Password = "w & <", ImageName = "Windows 11 Pro", ImageGroup = "Postes" } : null;
            var first = UnattendTestData.Generate(scenario, options, domain, wds: wds);
            var import = AnswerFileReader.Read(first.Text);
            var second = Rewrite(import);

            void Check(bool condition, string what)
            {
                if (!condition)
                {
                    failures.Add($"graine {seed} : {what}");
                }
            }

            Check(import.Scenario == scenario || (scenario == UnattendScenario.Sysprep && first.Passes.All(p => p != "generalize")), $"scénario {import.Scenario}");
            // NTLike n'écrit le compte du client WDS que si le preset l'accepte : un import ne l'accepte pas à la place de l'utilisateur.
            var differences = import.Differences.Where(d => scenario != UnattendScenario.WdsClient || !d.Path.Contains("/WindowsDeploymentServices/Login", StringComparison.Ordinal)).ToList();
            Check(differences.Count == 0, string.Join(" ; ", differences));
            var fragments = string.Join(" ; ", import.Options.Fragments.Select(f => f.Name + " " + f.Xml));
            Check(options.Fragments.Count > 0 || import.Options.Fragments.Count == 0, "fragments : " + fragments);
            Check(options.Fragments.Count > 0 || Sorted(first.Text) == Sorted(second.Text), "texte différent : " + FirstDifference(first.Text, second.Text));
        }

        Assert.True(failures.Count == 0, $"{failures.Count} échecs.\n" + string.Join("\n", failures.Take(12)));
    }

    [Fact]
    public void Samples_OfEveryTemplate_ComeBackIdentical()
    {
        foreach (var template in PresetTemplates.List().Where(t => t.System == PresetSystem.Windows))
        {
            var preset = PresetTemplates.Create(template.Id);
            foreach (var scenario in new[] { UnattendScenario.MediaInstall, UnattendScenario.ImageEmbedded, UnattendScenario.Sysprep })
            {
                var first = UnattendTestData.Generate(scenario, preset.Unattend, preset.Domain, secrets: new FixedSecrets());
                var import = AnswerFileReader.Read(first.Text);
                Assert.Empty(import.Differences);

                // Une jonction hors ligne ne se voit qu'à ses effets : le fichier djoin n'est pas dans le fichier de réponses.
                if (preset.Domain.Mode != DomainJoinMode.OfflineBlob)
                {
                    Assert.Empty(import.Options.Fragments);
                    Assert.Equal(first.Text, Rewrite(import).Text);
                }
            }
        }
    }

    internal static UnattendDocument Rewrite(AnswerFileImport import) => UnattendTestData.Generate(
        import.Scenario,
        import.Options,
        import.Domain,
        wds: import.Wds is not { } wds ? null : new WdsClientSettings { Domain = wds.ClientDomain, Username = wds.ClientUsername, Password = wds.ClientPassword?.Data, ImageGroup = wds.ImageGroup, ImageName = wds.InstallImageName });

    private static string Sorted(string text) => XDocument.Parse(text).ToString();

    private static string FirstDifference(string left, string right)
    {
        var (a, b) = (left.Split('\n'), right.Split('\n'));
        var line = Enumerable.Range(0, Math.Max(a.Length, b.Length)).FirstOrDefault(i => a.ElementAtOrDefault(i) != b.ElementAtOrDefault(i));
        return $"ligne {line + 1} : {a.ElementAtOrDefault(line)?.Trim()} -> {b.ElementAtOrDefault(line)?.Trim()}";
    }

    private sealed class FixedSecrets : Security.ISecretResolver
    {
        public string? Resolve(Security.SecretValue? secret, string purpose) => secret is null ? null : "secret";
    }
}
