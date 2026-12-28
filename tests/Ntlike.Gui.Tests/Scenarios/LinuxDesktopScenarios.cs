using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Bureau » d'une image Linux : tout rempli, puis la recherche d'une clé de l'image.</summary>
internal sealed class LinuxDesktopScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxDesktopViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-bureau", static (host, _) =>
        {
            LinuxFilesScenarios.Open(host, CreatePreset());
            LinuxFilesScenarios.Wait(host.Get<LinuxDesktopViewModel>().OnActivatedAsync());
        }),
    ];

    private static Preset CreatePreset()
    {
        var preset = LinuxSystemSample.Preset();
        var desktop = preset.Linux.Desktop;
        desktop.Environment = "xfce";
        desktop.RemoveEnvironments.AddRange(["gnome", "xfce"]);
        desktop.AutoLogin = "Alice Dupont";
        desktop.SkipWelcome = true;
        desktop.Wallpaper = @"{preset}\images\fond.png";
        desktop.LockScreen = "/usr/share/backgrounds/absente.png";
        desktop.UserPicture = @"{preset}\images\logo.png";
        desktop.Dark = true;
        desktop.Theme = "Yaru-dark";
        desktop.Favorites = ["firefox_firefox.desktop", "org.gnome.Nautilus.desktop", "deux mots"];
        desktop.DefaultApplications.AddRange([new() { Type = "application/pdf", Application = "org.gnome.Papers.desktop" }, new() { Type = "x-scheme-handler/https" }]);
        desktop.Shortcuts.AddRange([new() { Name = "Intranet", Target = "https://intranet.entreprise.fr", Icon = @"{preset}\images\intranet.svg" }, new() { Name = "Partages", Target = "/srv/partages", OnDesktop = false }, new() { Name = "Agent d'assistance", Target = "/opt/assistance/agent --discret", AtLogin = true, InMenu = false, OnDesktop = false }]);
        desktop.RemoveAutostart.AddRange(["update-notifier.desktop", "ancien-agent.desktop"]);
        desktop.Fonts.Add(@"{preset}\polices");
        desktop.Dconf.AddRange(
        [
            new() { Key = "/org/gnome/desktop/interface/clock-format", Value = "'24h'", Locked = true },
            new() { Key = "/org/gnome/login-screen/banner-message-text", Value = "Bonjour", LoginScreen = true },
        ]);
        preset.Linux.Boot.Background = @"{preset}\images\fond.png";
        preset.Linux.Boot.Logo = @"{preset}\images\logo.svg";
        preset.Linux.Boot.SplashTheme = @"{preset}\themes\entreprise.rar";
        return preset;
    }
}
