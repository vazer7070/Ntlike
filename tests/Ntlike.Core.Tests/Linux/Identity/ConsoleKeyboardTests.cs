using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Tests.Linux.Install;
using Ntlike.Core.Tests.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Identity;

/// <summary>
/// Clavier de la console d'après celui du preset. TestData/Linux/installers : claviers du paquet kbd et <c>kbd-model-map</c> de systemd, relevés dans une
/// racine d'Arch de 2026.
/// </summary>
public sealed class ConsoleKeyboardTests
{
    private static string[] Data(string name) => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "installers", name));

    private static HashSet<string> Known { get; } = Data("arch-keymaps.txt").Select(l => Path.GetFileName(l).Replace(".map.gz", string.Empty, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Claviers et variantes que propose l'interface.</summary>
    private static List<(string Layout, string Variant)> Product()
    {
        var source = File.ReadAllText(PresetTestFiles.InRepo("src/Ntlike.App/Services/Linux/LinuxChoices.cs")).ReplaceLineEndings("\n");
        var (layouts, variants) = (Table("Keyboards"), Table("KeyboardVariants").Prepend(string.Empty).ToList());
        Assert.InRange(layouts.Count, 30, 60);
        Assert.InRange(variants.Count, 12, 30);
        return [.. layouts.SelectMany(l => variants.Select(v => (l, v)))];

        List<string> Table(string name) =>
            [.. Regex.Matches(Regex.Match(source, $@"IReadOnlyList<InternationalChoice> {name} \{{ get; \}} =\s*\[(.*?)\n    \];", RegexOptions.Singleline).Groups[1].Value, "new\\(\"([^\"]+)\"").Select(m => m.Groups[1].Value)];
    }

    private static LinuxStepTrial Root()
    {
        var trial = new LinuxStepTrial();
        foreach (var map in Data("arch-keymaps.txt"))
        {
            trial.WithFile("/usr/share/kbd/keymaps/" + map);
        }

        return trial.WithFile("/usr/share/systemd/kbd-model-map", string.Join('\n', Data("kbd-model-map.txt")) + "\n");
    }

    [Fact]
    public void Every_keyboard_of_the_product_has_a_map()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Root();
        var all = Product();
        var maps = trial.InRoot(string.Empty, string.Concat(all.Select(k => $"ntl_identity_keymap '{k.Layout.Split(',')[0]}' '{k.Variant}'; echo\n")), hasTarget: true).TrimEnd('\n').Split('\n');
        Assert.Equal(all.Count, maps.Length);
        Assert.All(all.Zip(maps), p => Assert.True(Known.Contains(p.Second), $"{p.First} : {p.Second}"));

        // « us » ne remplace que les claviers que la console n'a pas.
        Assert.Equal(["us", "ara", "cn", "kr", "vn"], all.Zip(maps).Where(p => p.First.Variant.Length == 0 && p.Second == "us").Select(p => p.First.Layout).OrderBy(l => l != "us").ThenBy(l => l, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("fr", "bepo", "fr-bepo")]
    [InlineData("fr", "bepo_afnor", "fr-bepo")]
    [InlineData("fr", "afnor", "fr-afnor")]
    [InlineData("fr", "oss", "fr-latin9")]
    [InlineData("fr", "", "fr")]
    [InlineData("fr", "inconnue", "fr")]
    [InlineData("be", "", "be-latin1")]
    [InlineData("ch", "", "sg")]
    [InlineData("ch", "fr", "fr_CH")]
    [InlineData("gb", "", "uk")]
    [InlineData("gb", "dvorak", "dvorak-uk")]
    [InlineData("us", "intl", "us-acentos")]
    [InlineData("us", "altgr-intl", "us-acentos")]
    [InlineData("us", "colemak", "colemak")]
    [InlineData("fr", "dvorak", "dvorak-fr")]
    [InlineData("fr", "mac", "mac-fr")]
    [InlineData("de", "nodeadkeys", "de-latin1-nodeadkeys")]
    [InlineData("at", "", "de")]
    [InlineData("br", "", "br-abnt2")]
    [InlineData("ma", "", "fr")]
    [InlineData("cz", "", "cz-us-qwertz")]
    [InlineData("ua", "", "ua-utf")]
    public void Map_is_the_closest(string layout, string variant, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Root();
        Assert.Equal(expected, trial.InRoot(string.Empty, $"ntl_identity_keymap '{layout}' '{variant}'", hasTarget: true));
    }

    /// <summary>Fedora et openSUSE ont les claviers de X11 dans keymaps/xkb ; une image sans le paquet kbd n'a rien à comparer.</summary>
    [Fact]
    public void Maps_of_x11_and_images_without_maps()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        Assert.Equal("be-latin1 fr", trial.InRoot(string.Empty, "echo -n \"$(ntl_identity_keymap be '') $(ntl_identity_keymap fr bepo)\"", hasTarget: true));
        trial.WithFile("/usr/lib/kbd/keymaps/xkb/fr-bepo_afnor.map.gz").WithFile("/usr/lib/kbd/keymaps/xkb/cn.map.gz").WithFile("/usr/lib/kbd/keymaps/legacy/i386/bepo/fr-bepo.map.gz");
        Assert.Equal("fr-bepo_afnor cn us", trial.InRoot(string.Empty, "echo -n \"$(ntl_identity_keymap fr bepo_afnor) $(ntl_identity_keymap cn '') $(ntl_identity_keymap jp '')\"", hasTarget: true));
    }

    /// <summary>archinstall reçoit un clavier de la console, et l'initramfs le même : la phrase de passe se tape au démarrage.</summary>
    [Theory]
    [InlineData("be", "", "be-latin1")]
    [InlineData("fr,us", "bepo,", "fr-bepo")]
    public void Arch_types_the_disk_phrase_with_the_keyboard_of_the_preset(string layout, string variant, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var files = LinuxAnswerTexts.Content(LinuxSamples.Arch(), o =>
        {
            o.Identity.KeyboardLayout = layout;
            o.Identity.KeyboardVariant = variant;
            o.Install.DiskPassphrase = LinuxAnswerTexts.Plain("phrase");
        }).Files;
        var script = files.Single(f => f.Path == "ntlike/auto.sh").Content!;
        var call = $"\nntl_arch_keyboard '{layout}' '{variant}'\n";
        Assert.InRange(script.IndexOf(call, StringComparison.Ordinal), 1, script.IndexOf("\narchinstall --config", StringComparison.Ordinal));

        using var trial = Root();
        trial.WithFile("/etc/vconsole.conf", $"KEYMAP={layout}\nFONT=default8x16\n").WithFile("/etc/mdadm.conf").WithFile("/config.json", files.Single(f => f.Path == "ntlike/auto.json").Content!);
        var functions = (LinuxShell.Template("common/keyboard.sh") + LinuxShell.Template("install/archinstall.sh")).Replace("local NTL_TARGET=''", $"local NTL_TARGET='{trial.Root}'", StringComparison.Ordinal);
        var (code, text) = LinuxStepTrial.Bash(
            $"arch-chroot() {{ echo \"$2 $(grep KEYMAP \"$1/etc/vconsole.conf\")\"; }}\nconfig='{trial.In("/config.json")}'\nNTL_LUKS=x NTL_PVS='' NTL_KEEPS=''\n{functions}{call}grep -o '\"kb_layout\": \"[^\"]*\"' \"$config\"; rm -f -- \"$config\"\nntl_arch_boot '{trial.Root}' none");
        Assert.Equal((0, $"\"kb_layout\": \"{expected}\"\nmkinitcpio KEYMAP={expected}\n"), (code, text));
        Assert.Equal($"FONT=default8x16\nKEYMAP={expected}\n", trial.Read("/etc/vconsole.conf"));
    }
}
