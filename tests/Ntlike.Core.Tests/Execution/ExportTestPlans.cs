using Ntlike.Core.Dism;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Plans d'exemple couvrant toutes les actions et les cas de guillemets délicats.</summary>
public static class ExportTestPlans
{
    public const string Secret = "P@ssw0rd-Très-Secret!";

    public const string Mount = @"C:\NTLike\Mount\Install";

    /// <summary>Valeurs délicates pour les chaînes PowerShell et les lignes de commande.</summary>
    public static readonly string[] TrickyValues =
    [
        "simple",
        "avec espaces",
        "l'apostrophe",
        "guillemets \"doubles\"",
        @"C:\Dossier avec espace\",
        @"C:\fin\\",
        "dollar $env:TEMP et `backtick`",
        "typographiques ‘ ’ ‚ ‛ “ ” „",
        "unicode é à ç ß 日本 🙂",
        "",
        "@' et '@ et \"@",
        "#> fin de commentaire",
        "tab\tet saut\r\nde ligne",
    ];

    public static BuildPlan Rich()
    {
        var context = TestContexts.Create();
        var layout = context.Layout;
        var prepare = new PlanStep
        {
            Id = "prepare",
            Title = "Préparer l'espace de travail",
            Phase = PlanPhase.Prepare,
            Actions =
            [
                new CreateDirectoryAction(@"C:\NTLike\Output"),
                new CopyAction(@"D:\Sources\Pilotes réseau", @"C:\NTLike\Media\$OEM$\Pilotes") { Description = "Copier les pilotes" },
                new CopyAction(@"D:\Sources\readme.txt", @"C:\NTLike\Output\readme.txt") { Recurse = false, Overwrite = false },
                new WriteTextFileAction(@"C:\NTLike\Media\notes.txt", "Première ligne\nDeuxième ligne : « guillemets »\n"),
                new WriteTextFileAction(@"C:\NTLike\Media\$OEM$\$$\Setup\Scripts\SetupComplete.cmd", "@echo off\r\nexit /b 0\r\n") { Encoding = TextFileEncoding.Ascii },
                new WriteTextFileAction(@"C:\NTLike\Media\mixte.txt", "a\r\nb\nc\rd") { Overwrite = false },
                new WriteTextFileAction(@"C:\NTLike\Media\unicode.txt", "UTF-16 : 日本語\r\n") { Encoding = TextFileEncoding.Utf16LeBom },
                new WriteTextFileAction(@"C:\NTLike\Media\terminateur.txt", "ligne\n'@\nfin") { Encoding = TextFileEncoding.Utf8Bom },
                new WriteTextFileAction(@"C:\NTLike\Media\invalide.cmd", "echo é") { Encoding = TextFileEncoding.Ascii },
                new MessageAction("Préparation de l'espace de travail"),
                new MessageAction("Le support contient des fichiers inattendus") { Level = MessageLevel.Warning },
            ],
        };
        var mount = new PlanStep
        {
            Id = "install#1:mount",
            Title = "Monter install.wim #1",
            Phase = PlanPhase.Mount,
            TargetLabel = "install.wim #1 — Windows 11 Pro",
            IsLongRunning = true,
            OpensScope = new ScopeOpen("install#1",
            [
                DismCommand.Create(context, DismArgs.UnmountImage(Mount, commit: false), "Démonter sans enregistrer"),
                DismCommand.Create(context, DismArgs.CleanupMountpoints(), "Nettoyer les points de montage"),
            ]),
            Actions =
            [
                DismCommand.Create(context, DismArgs.MountImage(@"C:\NTLike\Media\sources\install.wim", 1, Mount), "Monter l'image") with { Retries = 2, RetryDelaySeconds = 5, TimeoutSeconds = 3600 },
            ],
        };
        var hives = new PlanStep
        {
            Id = "install#1:hives.load",
            Title = "Charger les ruches",
            Phase = PlanPhase.Registry,
            OpensScope = new ScopeOpen("install#1:hives", [new RunProcessAction("reg.exe", @"unload HKLM\NTLIKE_SOFTWARE") { AllowFailure = true }]),
            Actions =
            [
                new RunProcessAction("reg.exe", @"load HKLM\NTLIKE_SOFTWARE ""C:\NTLike\Mount\Install\Windows\System32\config\SOFTWARE"""),
                new RunProcessAction("reg.exe", @"load HKLM\NTLIKE_SYSTEM ""C:\NTLike\Mount\Install\Windows\System32\config\SYSTEM"""),
            ],
        };
        var registry = new PlanStep
        {
            Id = "install#1:registry",
            Title = "Réglages du registre",
            Phase = PlanPhase.Registry,
            Actions =
            [
                new ApplyRegistryAction(
                [
                    RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0),
                    RegistryOperation.SetString(@"HKLM\NTLIKE_SOFTWARE\NTLike", null, "Valeur « par défaut » avec \"guillemets\" et \\ antislash"),
                    RegistryOperation.SetString(@"HKLM\NTLIKE_SOFTWARE\NTLike", "Liste", "un\ndeux", RegistryValueType.MultiString),
                    new RegistryOperation { Key = @"HKLM\NTLIKE_SOFTWARE\NTLike", Name = "Binaire", Type = RegistryValueType.Binary, Data = "01,ff,10" },
                    new RegistryOperation { Kind = RegistryOperationKind.SetValue, Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", Name = "Start", Data = "4", OnlyIfKeyExists = true },
                    new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", Name = "DelayedAutostart", OnlyIfKeyExists = true },
                    RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\CrashControl", "AutoReboot", 0),
                    RegistryOperation.DeleteKey(@"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\Run\OneDrive"),
                    new RegistryOperation { Key = @"HKLM\NTLIKE_SOFTWARE\Invalide", Name = "Mauvais", Data = "pas un nombre" },
                ]),
                new ApplyRegistryAction(
                [
                    RegistryOperation.SetDword(@"HKLM\NTLIKE_PE_SYSTEM\{ControlSet}\Control\Test", "A", 1),
                    RegistryOperation.SetDword(@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\Test", "B", 2),
                ]),
                new UnhidePackagesAction(@"HKLM\NTLIKE_SOFTWARE"),
            ],
            Finally = [new RunProcessAction("reg.exe", @"unload HKLM\NTLIKE_SYSTEM") { AllowFailure = true }],
        };
        var components = new PlanStep
        {
            Id = "install#1:components",
            Title = "Supprimer des composants",
            Phase = PlanPhase.RemoveComponents,
            Actions =
            [
                new RemoveProvisionedAppxAction(Mount, ["Microsoft.Bing*", "*Xbox*", "Nom[1]"]),
                new RemoveCapabilitiesAction(Mount, ["App.StepsRecorder", "Browser.InternetExplorer"]),
                new DisableFeaturesAction(Mount, ["SMB1Protocol*"]) { RemovePayload = true },
                new RemovePackagesAction(Mount, ["Microsoft-Windows-Hello-Face-Package*"]) { ContinueOnItemError = false },
                new RemoveDriversAction(Mount, ["prnms*.inf"]),
                new RemoveDriversAction(Mount, []),
            ],
        };
        var post = new PlanStep
        {
            Id = "install#1:post",
            Title = "Scripts PowerShell",
            Phase = PlanPhase.PostSetup,
            Actions =
            [
                new PowerShellAction("$ErrorActionPreference = 'Stop'\r\nWrite-Output \"Bonjour l'équipe\"\r\nexit 0") { TimeoutSeconds = 600 },
                new PowerShellAction("$texte = @'\n'@ en début de ligne\n'@\nWrite-Output $texte") { AllowFailure = true, Description = "Script avec ici-chaîne" },
            ],
        };
        var unattend = new PlanStep
        {
            Id = "media:unattend",
            Title = "Écrire autounattend.xml",
            Phase = PlanPhase.Unattend,
            Actions =
            [
                new WriteTextFileAction(@"C:\NTLike\Media\autounattend.xml", $"<Password><Value>{Secret}</Value></Password>") { Sensitive = true, Encoding = TextFileEncoding.Utf8 },
                new WriteTextFileAction(@"C:\NTLike\Media\$OEM$\autounattend.xml", $"<AdministratorPassword>{Secret}</AdministratorPassword>\r\n") { Sensitive = true, Overwrite = false },
            ],
        };
        var unload = new PlanStep
        {
            Id = "install#1:hives.unload",
            Title = "Décharger les ruches",
            ClosesScope = new ScopeClose("install#1:hives"),
            Actions = [new RunProcessAction("reg.exe", @"unload HKLM\NTLIKE_SOFTWARE")],
            Finally = [new RunProcessAction("reg.exe", @"unload HKLM\NTLIKE_SYSTEM") { AllowFailure = true }, new MessageAction("Ruches déchargées")],
        };
        var unmount = new PlanStep
        {
            Id = "install#1:unmount",
            Title = "Démonter et enregistrer",
            Phase = PlanPhase.Unmount,
            ClosesScope = new ScopeClose("install#1"),
            IsLongRunning = true,
            Actions = [DismCommand.Create(context, DismArgs.UnmountImage(Mount, commit: true), "Démonter et enregistrer l'image")],
        };
        var cleanup = new PlanStep
        {
            Id = "cleanup",
            Title = "Nettoyage facultatif",
            Phase = PlanPhase.Cleanup,
            OnFailure = FailurePolicy.Continue,
            Actions =
            [
                new DeletePathAction(@"C:\NTLike\Temp") { TakeOwnership = true },
                new DeletePathAction(@"C:\NTLike\Scratch\fichier.tmp") { Recurse = false, IgnoreMissing = false },
                new RunProcessAction(@"C:\Program Files\Outil NTLike\outil.exe", "/password:Secr3t /x") { SuccessExitCodes = [0, 1], WorkingDirectory = @"C:\NTLike\Temp" },
            ],
        };
        var empty = new PlanStep { Id = "empty", Title = "Étape sans action" };

        return new BuildPlan
        {
            Title = "Windows 11 « allégé » de l'équipe",
            PresetName = "Démo",
            CreatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(1)),
            Layout = layout,
            Steps = [prepare, mount, hives, registry, components, post, unattend, unload, unmount, cleanup, empty],
            Issues =
            [
                new ValidationIssue(IssueSeverity.Warning, "NTL-TEST-010", "Avertissement de démonstration") { Path = "registry.tweaks[0]" },
                new ValidationIssue(IssueSeverity.Info, "NTL-TEST-011", "Information #> piège"),
            ],
        };
    }
}
