using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Linux.Install;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Registration;

/// <summary>Enregistrement dans les réponses des installeurs qui ne trouvent leurs paquets que chez l'éditeur.</summary>
public sealed class LinuxRegistrationAnswersTests
{
    private static readonly XNamespace Y = "http://www.suse.com/1.0/yast2ns";

    private static readonly LinuxImageInfo RedHat = LinuxSamples.AlmaLinux() with { Distribution = "rhel", Edition = "boot" };
    private static readonly LinuxImageInfo Agama = LinuxSamples.Leap16() with { Distribution = "sles", Edition = "online" };
    private static readonly LinuxImageInfo Yast = LinuxSamples.Leap15() with { Distribution = "sles", Edition = "online" };

    private static void Ask(LinuxOptions options)
    {
        options.Registration.Key = Plain("cle-1, cle-2");
        options.Registration.Organization = "Mon Site";
        options.Registration.Server = "https://satellite.exemple.fr:8443/rhsm";
        options.Network.Proxy.Url = "http://proxy.exemple.fr:3128";
    }

    [Fact]
    public void Red_Hat_registers_before_its_packages()
    {
        var text = Of(RedHat, Ask);
        Assert.Contains(
            "\nrhsm --organization=\"Mon Site\" --activation-key=cle-1 --activation-key=cle-2 --server-hostname=satellite.exemple.fr --proxy=http://proxy.exemple.fr:3128\n", text, StringComparison.Ordinal);

        // La clé ne reste pas dans les kickstarts gardés par le poste.
        Assert.Contains("inst.nosave=all_ks", Content(RedHat, Ask).Entries.Single().Parameters);
    }

    [Fact]
    public void SUSE_registers_its_product()
    {
        static void Code(LinuxOptions options)
        {
            options.Registration.Key = Plain(" CODE<&>1 ");
            options.Registration.Email = "linux@exemple.fr";
            options.Registration.Server = "rmt.exemple.fr";
        }

        var product = JsonNode.Parse(Of(Agama, Code))!["product"]!;
        Assert.Equal(("SLES", "CODE<&>1", "linux@exemple.fr", "https://rmt.exemple.fr"),
            ((string?)product["id"], (string?)product["registrationCode"], (string?)product["registrationEmail"], (string?)product["registrationUrl"]));

        var section = XDocument.Parse(Of(Yast, Code)).Root!.Element(Y + "suse_register")!;
        Assert.Equal(["true", "false", "CODE<&>1", "linux@exemple.fr", "https://rmt.exemple.fr"], section.Elements().Take(5).Select(e => e.Value));

        // Le produit seul n'a ni noyau ni système de base.
        Assert.Equal(["sle-module-basesystem 15.6 x86_64", "sle-module-server-applications 15.6 x86_64"], Addons(section));
        section = XDocument.Parse(Of(Yast with { Distribution = "sled" }, Code)).Root!.Element(Y + "suse_register")!;
        Assert.Equal(["sle-module-basesystem 15.6 x86_64", "sle-module-desktop-applications 15.6 x86_64"], Addons(section));
        section = XDocument.Parse(Of(Yast with { Version = "12.5" }, Code)).Root!.Element(Y + "suse_register")!;
        Assert.Empty(Addons(section));

        // RMT n'a pas besoin de code.
        product = JsonNode.Parse(Of(Agama, o => o.Registration.Server = "http://rmt.exemple.fr"))!["product"]!;
        Assert.Null(product["registrationCode"]);
        Assert.Equal("http://rmt.exemple.fr", (string?)product["registrationUrl"]);

        static IEnumerable<string> Addons(XElement section) => section.Elements(Y + "addons").Elements().Select(a => string.Join(' ', a.Elements().Select(e => e.Value)));
    }

    /// <summary>La clé ne va sur le support que si l'installeur en a besoin et si rien ne la remplace.</summary>
    [Fact]
    public void The_key_stays_off_the_media_when_nothing_needs_it()
    {
        Check(false, RedHat with { Edition = "dvd" }, _ => { });
        Check(true, RedHat with { Edition = "dvd" }, o => o.Install.Updates = true);
        Check(true, RedHat, _ => { });
        Check(false, RedHat, o => o.Install.Mirror = "http://miroir.exemple.fr/rhel");
        Check(false, RedHat, o => o.Install.Offline = true);
        Check(false, RedHat, o => o.Install.Extra = "rhsm --organization=1 --activation-key=autre");
        Check(false, RedHat, o => o.Packages.Remove.Add("subscription-manager"));
        Check(false, RedHat, o => (o.Registration.Key, o.Registration.Account, o.Registration.Password) = (null, "moi", Plain("cle-1")));
        Check(false, LinuxSamples.AlmaLinux() with { Edition = "boot" }, _ => { });
        Check(false, Agama with { Edition = "full" }, _ => { });
        Check(true, Agama with { Edition = "full" }, o => o.Install.Updates = true);
        Check(true, Yast, _ => { });
        Check(false, LinuxSamples.Leap16() with { Edition = "online" }, _ => { });

        static void Check(bool expected, LinuxImageInfo image, Action<LinuxOptions> change)
        {
            var text = string.Concat(Content(image, o => { Ask(o); change(o); }).Files.Select(f => f.Content));
            Assert.Equal(expected, text.Contains("cle-1", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Updates_of_SUSE_no_longer_warn()
    {
        Assert.Contains("NTL-LINS-154", Codes(_ => { }));
        Assert.DoesNotContain("NTL-LINS-154", Codes(o => o.Registration.Key = Plain("cle")));

        static IEnumerable<string> Codes(Action<LinuxOptions> change)
        {
            var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
            (preset.Linux.Install.Enabled, preset.Linux.Install.Updates) = (true, true);
            change(preset.Linux);
            var issues = new List<ValidationIssue>();
            new LinuxInstallModule().Check(new LinuxCheckContext(preset, Yast with { Edition = "full" }, issues.Add));
            return issues.Select(i => i.Code);
        }
    }
}
