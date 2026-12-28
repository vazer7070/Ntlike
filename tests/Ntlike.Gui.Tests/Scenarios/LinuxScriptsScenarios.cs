using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Scripts » d'une image Linux.</summary>
internal sealed class LinuxScriptsScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxScriptsViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-scripts", static (host, _) =>
        {
            LinuxFilesScenarios.Open(host, CreatePreset());
            var page = host.Get<LinuxScriptsViewModel>();
            page.List.Selected = page.List.Items[3];
        }),
        new("linux-scripts-session", static (host, _) =>
        {
            LinuxFilesScenarios.Open(host, CreatePreset());
            var page = host.Get<LinuxScriptsViewModel>();
            page.List.Selected = page.List.Items.First(i => i.Name == "Compte de messagerie");
        }),
        new("linux-scripts-fichier", static (host, _) =>
        {
            LinuxFilesScenarios.Open(host, CreatePreset());
            var page = host.Get<LinuxScriptsViewModel>();
            page.List.Selected = page.List.Items[1];
        }),
    ];

    private static Preset CreatePreset()
    {
        var preset = LinuxSystemSample.Preset();
        preset.Linux.Scripts.Items.AddRange(
        [
            new() { Name = "Sauvegarder la configuration", Moment = LinuxScriptMoment.ImageStart, Content = "cp -a /etc /root/etc-origine\n" },
            new() { Name = "Durcissement", Path = @"{preset}\scripts\durcissement.sh", Arguments = "--niveau 2" },
            new()
            {
                Name = "Inscrire le poste", Moment = LinuxScriptMoment.FirstBoot, Content = "#!/usr/bin/env python3\nimport sys\nprint(sys.argv)\n", Arguments = "--jeton {secret}",
                SecretArguments = SecretValue.PromptAtBuild(), NeedsNetwork = true, RestartAfter = RestartBehavior.WhenRequested, SuccessExitCodes = [0, 3], ContinueOnError = true,
                Conditions = new DeploymentConditions { Manufacturers = ["Dell*"], ComputerKinds = [ComputerKind.Laptop] },
            },
            new() { Name = "Fond d'écran", Moment = LinuxScriptMoment.FirstLogin, Content = "gsettings set …\n", Enabled = false },
            new() { Moment = LinuxScriptMoment.Install },
            new() { Name = "Compte de messagerie", Moment = LinuxScriptMoment.FirstLogin, Content = "configurer-messagerie \"$@\"\n", Arguments = "--jeton {secret}", SecretArguments = SecretValue.PromptAtBuild() },
        ]);
        return preset;
    }
}
