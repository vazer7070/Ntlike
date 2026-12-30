using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Déclencheurs de la phase système : noms des choix de <see cref="PostSetupOptions.Launch"/>, mécanismes qu'ils mettent en place,
/// et ce que NTLike en écrit dans l'image (Launch.cmd, Launch.xml, ruche SYSTEM). <c>Templates/PostSetup/Launch.ps1</c> en
/// décrit le fonctionnement sur le poste.
/// </summary>
public static class PostSetupTriggers
{
    private const string NewLine = "\r\n";

    /// <summary>Repère écrit dans Launch.cmd.</summary>
    internal const string Marker = "NTLIKE-LAUNCH";

    /// <summary>Étape du plan qui écrit les déclencheurs ; son titre les nomme.</summary>
    public const string StepId = "postsetup.launch";

    /// <summary>Commande RunSynchronous de la passe specialize ; moins de 259 caractères.</summary>
    public static string SpecializeCommandLine { get; } = "cmd.exe /d /c " + LaunchCommand("Specialize");

    /// <summary>Nom court d'un choix, le même dans l'interface, la ligne de commande et le plan.</summary>
    public static string Label(PostSetupLaunch launch) => launch switch
    {
        PostSetupLaunch.SetupComplete => "SetupComplete.cmd",
        PostSetupLaunch.AfterOobe => "Après l'OOBE",
        PostSetupLaunch.BeforeOobe => "Avant l'OOBE",
        PostSetupLaunch.FirstLogon => "Première session",
        _ => "Automatique",
    };

    /// <summary>Mécanismes d'un choix. <see cref="PostSetupLaunchers.Specialize"/> suppose un fichier de réponses de NTLike.</summary>
    public static PostSetupLaunchers For(PostSetupLaunch launch) => launch switch
    {
        PostSetupLaunch.SetupComplete => PostSetupLaunchers.SetupComplete,
        PostSetupLaunch.AfterOobe => PostSetupLaunchers.PostOobe | PostSetupLaunchers.Startup,
        PostSetupLaunch.BeforeOobe => PostSetupLaunchers.Specialize | PostSetupLaunchers.PreOobe | PostSetupLaunchers.Startup,
        PostSetupLaunch.FirstLogon => PostSetupLaunchers.Startup,
        _ => PostSetupLaunchers.SetupComplete | PostSetupLaunchers.PostOobe | PostSetupLaunchers.Startup,
    };

    /// <summary>Mécanismes énumérés, dans l'ordre où Windows les atteint (ex. « SetupComplete.cmd, FirstBoot\PostOobe, tâche au démarrage »).</summary>
    public static string Describe(PostSetupLaunchers launchers) => string.Join(", ", new[]
    {
        launchers.HasFlag(PostSetupLaunchers.Specialize) ? "passe specialize" : null,
        launchers.HasFlag(PostSetupLaunchers.PreOobe) ? @"FirstBoot\PreOobe" : null,
        launchers.HasFlag(PostSetupLaunchers.SetupComplete) ? PostSetupPaths.SetupCompleteFileName : null,
        launchers.HasFlag(PostSetupLaunchers.PostOobe) ? @"FirstBoot\PostOobe" : null,
        launchers.HasFlag(PostSetupLaunchers.Startup) ? "tâche au démarrage" : null,
    }.OfType<string>());

    /// <summary>Le mécanisme passe par Launch.cmd.</summary>
    internal static bool NeedsLaunchScript(PostSetupLaunch launch) => For(launch) != PostSetupLaunchers.SetupComplete;

    /// <summary>
    /// Opérations de la ruche SYSTEM hors ligne montée sous <paramref name="systemMountRoot"/>. Les déclencheurs d'une construction
    /// précédente de la même image sont d'abord effacés.
    /// </summary>
    internal static List<RegistryOperation> RegistryOperations(PostSetupLaunch launch, string systemMountRoot)
    {
        var root = systemMountRoot.TrimEnd('\\');
        var service = $@"{root}\{OfflineHives.ControlSetToken}\Services\{PostSetupPaths.LaunchServiceName}";
        var preOobe = $@"{root}\{PostSetupPaths.FirstBootKey}\PreOobe";
        var postOobe = $@"{root}\{PostSetupPaths.FirstBootKey}\PostOobe";
        var launchers = For(launch);
        var operations = new List<RegistryOperation>
        {
            RegistryOperation.DeleteKey(service),
            RegistryOperation.DeleteValue(preOobe, PostSetupPaths.FirstBootValueName),
            RegistryOperation.DeleteValue(postOobe, PostSetupPaths.FirstBootValueName),
        };
        if (launchers.HasFlag(PostSetupLaunchers.PreOobe))
        {
            operations.Add(FirstBoot(preOobe, "PreOobe"));
        }

        if (launchers.HasFlag(PostSetupLaunchers.PostOobe))
        {
            operations.Add(FirstBoot(postOobe, "PostOobe"));
        }

        if (launchers.HasFlag(PostSetupLaunchers.Startup))
        {
            var image = RegistryOperation.SetString(service, "ImagePath", @"%SystemRoot%\System32\cmd.exe /d /q /c " + LaunchCommand("Service"), RegistryValueType.ExpandString);
            image.Comment = "NTLike : crée la tâche de lancement au premier démarrage, puis s'efface";
            operations.Add(image);
            operations.Add(RegistryOperation.SetString(service, "DisplayName", "NTLike - lancement de la post-installation"));
            operations.Add(RegistryOperation.SetString(service, "ObjectName", "LocalSystem"));
            operations.Add(RegistryOperation.SetString(service, "DependOnService", "Schedule", RegistryValueType.MultiString));
            operations.Add(RegistryOperation.SetDword(service, "Type", 0x10));
            operations.Add(RegistryOperation.SetDword(service, "Start", 2));
            operations.Add(RegistryOperation.SetDword(service, "ErrorControl", 0));
        }

        return operations;
    }

    /// <summary>
    /// Launch.cmd : point d'entrée des déclencheurs du registre, de la passe specialize et de la tâche. ASCII, CRLF, et toujours
    /// le code 0 : un autre code peut arrêter l'installation de Windows.
    /// </summary>
    internal static string LaunchScript(PostSetupModel model)
    {
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append(NewLine);
        void Log(string text) => Line(">>\"%NTL_LOG%\" echo [%DATE% %TIME%] " + text);
        var task = PostSetupPaths.LaunchTaskFullName;
        var service = @"HKLM\SYSTEM\CurrentControlSet\Services\" + PostSetupPaths.LaunchServiceName;

        Line("@echo off");
        Line("rem " + Marker);
        Line("rem Lance " + PostSetupPaths.PostSetupScriptName + " : %1 = Specialize, PreOobe, PostOobe, Startup (tache) ou Service (cree la tache).");
        Line("rem Le premier declencheur qui commence fait la phase ; les autres la trouvent en cours ou terminee.");
        Line("rem Preset : " + SetupCompleteCmdGenerator.CommentText(model.PresetName) + " ; generation " + model.BuildStamp + " (UTC).");
        Line("setlocal EnableExtensions DisableDelayedExpansion");
        Line("set \"NTL_TRIGGER=%~1\"");
        Line("set \"NTL_SCRIPTS=" + PayloadConventions.RootCmdExpression + "\\" + PayloadConventions.ScriptsFolder + "\"");
        Line("set \"NTL_LOGDIR=" + model.LogDirectory + "\"");
        Line("if not exist \"%NTL_LOGDIR%\\\" mkdir \"%NTL_LOGDIR%\" >nul 2>&1");
        Line("if not exist \"%NTL_LOGDIR%\\\" set \"NTL_LOGDIR=%SystemRoot%\\Temp\"");
        Line("set \"NTL_LOG=%NTL_LOGDIR%\\" + "Launch.cmd.log\"");
        Line("set \"NTL_PS=%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"");
        Line("if exist \"%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\" set \"NTL_PS=%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\"");
        Log("Declencheur %NTL_TRIGGER%.");
        Line("if not exist \"%NTL_SCRIPTS%\\" + PostSetupPaths.PostSetupScriptName + "\" goto ntl_clean");
        Line("if /i \"%NTL_TRIGGER%\"==\"Service\" goto ntl_service");
        Line();
        Line("rem Une seule ligne : le script peut supprimer ce fichier avant la fin.");
        Line(RunLine("%NTL_TRIGGER%") + " & exit /b 0");
        Line();
        Line(":ntl_service");
        Line("\"%SystemRoot%\\System32\\schtasks.exe\" /create /tn \"" + task + "\" /xml \"%NTL_SCRIPTS%\\" + PostSetupPaths.LaunchTaskFileName + "\" /f >>\"%NTL_LOG%\" 2>&1 || goto ntl_direct");
        Line("\"%SystemRoot%\\System32\\reg.exe\" delete \"" + service + "\" /f >>\"%NTL_LOG%\" 2>&1");
        Line("exit /b 0");
        Line();
        Line(":ntl_direct");
        Log("Tache refusee : l'attente a lieu sans elle, et le service reste pour le prochain demarrage.");
        Line("start \"\" /b " + RunLine("Startup"));
        Line("exit /b 0");
        Line();
        Line(":ntl_clean");
        Log(PostSetupPaths.PostSetupScriptName + " absent : les declencheurs sont retires.");
        foreach (var key in new[] { "PreOobe", "PostOobe" })
        {
            Line("\"%SystemRoot%\\System32\\reg.exe\" delete \"HKLM\\SYSTEM\\" + PostSetupPaths.FirstBootKey + "\\" + key + "\" /v " + PostSetupPaths.FirstBootValueName + " /f >nul 2>&1");
        }

        Line("\"%SystemRoot%\\System32\\reg.exe\" delete \"" + service + "\" /f >nul 2>&1");
        Line("\"%SystemRoot%\\System32\\schtasks.exe\" /delete /tn \"" + task + "\" /f >nul 2>&1");
        Line("del /f /q \"" + PostSetupPaths.OwedRestartOnTarget + "\" >nul 2>&1");
        Line("exit /b 0");
        return sb.ToString();
    }

    /// <summary>Tâche au démarrage, lancée aussi dès sa création ; ni limite de durée, ni arrêt sur batterie.</summary>
    internal static string LaunchTask() => string.Join(
        NewLine,
        "<?xml version=\"1.0\" encoding=\"UTF-16\"?>",
        "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">",
        "  <RegistrationInfo>",
        "    <Description>NTLike : post-installation, à la fin de l'installation de Windows. Se supprime d'elle-même.</Description>",
        "  </RegistrationInfo>",
        "  <Triggers>",
        "    <BootTrigger><Enabled>true</Enabled></BootTrigger>",
        "    <RegistrationTrigger><Enabled>true</Enabled></RegistrationTrigger>",
        "  </Triggers>",
        "  <Principals>",
        "    <Principal id=\"Author\">",
        "      <UserId>S-1-5-18</UserId>",
        "      <RunLevel>HighestAvailable</RunLevel>",
        "    </Principal>",
        "  </Principals>",
        "  <Settings>",
        "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>",
        "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>",
        "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>",
        "    <StartWhenAvailable>true</StartWhenAvailable>",
        "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>",
        "    <Enabled>true</Enabled>",
        "  </Settings>",
        "  <Actions Context=\"Author\">",
        "    <Exec>",
        "      <Command>%SystemRoot%\\System32\\cmd.exe</Command>",
        "      <Arguments>/d /q /c " + LaunchCommand("Startup") + "</Arguments>",
        "    </Exec>",
        "  </Actions>",
        "</Task>",
        string.Empty);

    private static string LaunchCommand(string trigger) => PostSetupPaths.ScriptOnTarget(PostSetupPaths.LaunchScriptName) + " " + trigger;

    /// <summary>
    /// Un journal de console par déclencheur : cmd.exe saute une commande dont un autre cmd.exe tient le journal ouvert, et la tâche garde
    /// le sien pendant toute l'attente. Celui de SetupComplete.cmd est PostSetup.console.log.
    /// </summary>
    private static string RunLine(string trigger) =>
        "\"%NTL_PS%\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%NTL_SCRIPTS%\\" + PostSetupPaths.PostSetupScriptName
        + "\" -Trigger " + trigger + " >>\"%NTL_LOGDIR%\\PostSetup.console-" + trigger + ".log\" 2>&1";

    /// <summary>« exit /b 0 » : un code différent arrête l'installation. La valeur reste en place si Windows ne l'efface pas : elle ne fait alors rien.</summary>
    private static RegistryOperation FirstBoot(string key, string trigger)
    {
        var operation = RegistryOperation.SetString(key, PostSetupPaths.FirstBootValueName, "cmd.exe /d /c " + LaunchCommand(trigger) + " & exit /b 0");
        operation.Comment = $"NTLike : post-installation ({trigger}), quelle que soit la clé de produit";
        return operation;
    }
}
