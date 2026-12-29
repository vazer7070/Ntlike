using System.Text;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Network;

/// <summary>Paramètres validés des scripts du kit de déploiement réseau.</summary>
/// <param name="SharePath">Partage UNC (caractères sûrs pour un fichier .cmd).</param>
/// <param name="ShareUser">Compte du partage ; null = nom d'utilisateur et mot de passe demandés.</param>
/// <param name="EmbeddedPassword">Mot de passe intégré à startnet.cmd ; null = demandé au démarrage.</param>
/// <param name="KeyboardLayout">Disposition du clavier pour <c>wpeutil SetKeyboardLayout</c>, ou null.</param>
/// <param name="NetworkTimeoutSeconds">Délai d'attente du réseau.</param>
/// <param name="DiskId">Disque cible (numéro diskpart) de <see cref="TargetDiskChoice.Number"/>.</param>
/// <param name="Layout">Disposition prévue (UEFI/GPT ou BIOS/MBR, avec ou sans partition de récupération).</param>
/// <param name="AutoDetectFirmware">Adapte la disposition au micrologiciel détecté au lieu d'arrêter.</param>
/// <param name="IncludeBiosLayout">Un script diskpart BIOS/MBR est fourni (disposition BIOS ou détection automatique hors ARM64).</param>
/// <param name="ConfirmBeforeWipe">Demande toujours de taper OUI avant d'effacer le disque.</param>
/// <param name="DriversByModel">Ajoute les pilotes de <c>Drivers\&lt;modèle&gt;</c>.</param>
/// <param name="AutoReboot">Redémarre à la fin.</param>
/// <param name="ImageRelativePath">Image relative au partage (ex. <c>Images\install.wim</c>).</param>
/// <param name="ImageIndex">Index appliqué.</param>
/// <param name="UseBootEx">Tente <c>bcdboot /bootex</c> (AC Windows UEFI CA 2023).</param>
/// <param name="EfiSizeMb">Taille de la partition système EFI.</param>
/// <param name="RecoverySizeMb">Taille de la partition de récupération.</param>
/// <param name="SystemSizeMb">Taille de la partition système active (BIOS/MBR).</param>
internal sealed record KitSettings(
    string SharePath,
    string? ShareUser,
    string? EmbeddedPassword,
    string? KeyboardLayout,
    int NetworkTimeoutSeconds,
    int DiskId,
    DiskLayoutKind Layout,
    bool AutoDetectFirmware,
    bool IncludeBiosLayout,
    bool ConfirmBeforeWipe,
    bool DriversByModel,
    bool AutoReboot,
    string ImageRelativePath,
    int ImageIndex,
    bool UseBootEx,
    int EfiSizeMb,
    int RecoverySizeMb,
    int SystemSizeMb)
{
    /// <summary>La disposition prévue est UEFI/GPT.</summary>
    public bool IsUefiLayout => Layout is DiskLayoutKind.UefiGpt or DiskLayoutKind.UefiGptWithRecovery;

    /// <summary>Partition de récupération demandée ; elle est aussi créée quand la disposition s'adapte au micrologiciel détecté.</summary>
    public bool HasRecovery => Layout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;

    /// <summary>L'image du partage est un jeu de fichiers .swm.</summary>
    public bool IsSplitImage => ImageRelativePath.EndsWith(".swm", StringComparison.OrdinalIgnoreCase);

    /// <summary>Éditions proposées au démarrage (titre, index), la première par défaut ; vide = celle de <see cref="ImageIndex"/>.</summary>
    public IReadOnlyList<(string Title, int Index)> Menu { get; init; } = [];

    /// <summary>Règle du disque cible.</summary>
    public TargetDiskOptions Disk { get; init; } = new();

    /// <summary>Taille nécessaire à l'image et à ses partitions (Go) ; 0 = inconnue.</summary>
    public int RequiredGb { get; init; }

    /// <summary>Le matériel du poste est écrit sur le partage avant l'installation.</summary>
    public bool CollectHardware { get; init; }

    /// <summary>Fichiers de démarrage 2023 sans lire la base db du micrologiciel.</summary>
    public bool ForceBootEx { get; init; }

    /// <summary>Paramètres des partitions d'une installation de Windows : tout le reste est propre au kit.</summary>
    public static KitSettings ForPartitions(DiskLayoutKind layout, int efiSizeMb, int recoverySizeMb, int systemSizeMb, int diskId, TargetDiskOptions disk) =>
        new(string.Empty, null, null, null, 0, diskId, layout, false, false, false, false, true, string.Empty, 1, false, efiSizeMb, recoverySizeMb, systemSizeMb) { Disk = disk };

    /// <summary>Le disque est désigné par son numéro.</summary>
    public bool UsesDiskNumber => Disk.Choice == TargetDiskChoice.Number;
}

/// <summary>
/// Scripts du kit de déploiement réseau : <c>startnet.cmd</c> (WinPE), <c>deploy.cmd</c> et scripts diskpart (partage).
/// Fichiers .cmd en ASCII avec fins de ligne CRLF ; messages en français sans accents (console WinPE).
/// </summary>
internal static class NetworkKitScripts
{
    /// <summary>Lettre du partage dans WinPE.</summary>
    public const string ShareDrive = "Z:";

    /// <summary>Script diskpart UEFI/GPT (dossier <c>Scripts</c> du partage).</summary>
    public const string UefiDiskpartFileName = "diskpart-uefi.txt";

    /// <summary>Script diskpart BIOS/MBR (dossier <c>Scripts</c> du partage).</summary>
    public const string BiosDiskpartFileName = "diskpart-bios.txt";

    /// <summary>Images proposées par <c>deploy.cmd</c>, écrites par NTLike (dossier <c>Scripts</c>).</summary>
    public const string MenuFileName = "menu.txt";

    /// <summary>Images ajoutées par l'administrateur, même format, jamais écrites par NTLike.</summary>
    public const string LocalMenuFileName = "menu-local.txt";

    /// <summary>Dossier des pilotes communs à tous les modèles, sous <c>Drivers</c>.</summary>
    public const string CommonDriversFolder = "Common";

    /// <summary>Dossier de travail et des journaux dans WinPE.</summary>
    public const string WorkDirectory = @"X:\NTLike";

    /// <summary>Type GPT d'une partition de récupération Windows.</summary>
    public const string RecoveryPartitionType = "de94bba4-06d1-4d40-a16a-bfd50179d6ac";

    /// <summary>Type MBR d'une partition de récupération Windows (hexadécimal, forme attendue par <c>set id=</c>).</summary>
    public const string RecoveryMbrPartitionType = "27";

    /// <summary><c>X:\Windows\System32\startnet.cmd</c> : réseau, connexion au partage, lancement de <c>deploy.cmd</c>.</summary>
    public static string Startnet(KitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = new CmdBuilder();
        s.Line("@echo off");
        s.Line("rem " + ScriptText.ToAscii(ScriptText.GeneratedHeader()));
        s.Line("rem Kit de deploiement reseau NTLike : demarrage de WinPE, connexion au partage, lancement de deploy.cmd.");
        if (settings.EmbeddedPassword is not null)
        {
            s.Line("rem ATTENTION : ce fichier contient le mot de passe du partage (compte en lecture seule dedie).");
        }

        s.Line("setlocal EnableExtensions");
        s.Line("wpeinit");
        if (settings.KeyboardLayout is not null)
        {
            s.Line("wpeutil SetKeyboardLayout " + settings.KeyboardLayout + " >nul 2>&1");
        }

        s.Line("set \"NTL_SHARE=" + ScriptText.BatchSetValue(settings.SharePath) + "\"");
        if (settings.ShareUser is not null)
        {
            s.Line("set \"NTL_USER=" + ScriptText.BatchSetValue(settings.ShareUser) + "\"");
        }

        s.Line("set \"NTL_DRIVE=" + ShareDrive + "\"");
        s.Line("set /a NTL_TIMEOUT=" + ScriptText.Int(settings.NetworkTimeoutSeconds));
        s.Line("set /a NTL_WAITED=0");
        s.Line("echo.");
        s.Line("echo ==== NTLike : deploiement reseau ====");
        s.Line("echo Attente du reseau, %NTL_TIMEOUT% secondes au plus...");
        s.Line(":ntl_wait_network");

        // Seul le nom du protocole est cherché : le reste de la ligne (« Adresse IPv4 », « IPv4 Address »…) dépend de la langue du WinPE.
        s.Line("ipconfig | find \"IPv4\" | find /v \"169.254.\" >nul");
        s.Line("if not errorlevel 1 goto ntl_network_ready");
        s.Line("if %NTL_WAITED% GEQ %NTL_TIMEOUT% goto ntl_network_failed");
        s.Line("ping -n 6 127.0.0.1 >nul");
        s.Line("set /a NTL_WAITED+=5");
        s.Line("goto ntl_wait_network");
        s.Line(":ntl_network_failed");
        s.Line("echo ERREUR : aucune adresse IPv4 apres %NTL_TIMEOUT% secondes.");
        s.Line("echo Verifiez le cable, le serveur DHCP et les pilotes reseau du WinPE, puis relancez X:\\Windows\\System32\\startnet.cmd.");
        s.Line("goto ntl_end");
        s.Line(":ntl_network_ready");
        s.Line("echo Reseau disponible.");
        s.Line("net use %NTL_DRIVE% /delete /y >nul 2>&1");
        var quotedPassword = settings.EmbeddedPassword?.Contains('"', StringComparison.Ordinal) == true;
        if (settings.EmbeddedPassword is not null)
        {
            var argument = ScriptText.QuotedArgument(settings.EmbeddedPassword);
            s.Line(quotedPassword
                ? "set NTL_PASS=" + ScriptText.BatchUnquotedValue(argument)
                : "set \"NTL_PASS=" + ScriptText.BatchSetValue(argument) + "\"");
        }

        s.Line("set /a NTL_TRY=0");
        s.Line(":ntl_connect");
        s.Line("set /a NTL_TRY+=1");
        s.Line("echo Connexion au partage %NTL_SHARE%, tentative %NTL_TRY% sur 3...");
        if (quotedPassword)
        {
            // Avec %NTL_PASS%, un guillemet du mot de passe ouvrirait la ligne aux caractères spéciaux de cmd.
            s.Line("setlocal EnableDelayedExpansion");
            s.Line("net use !NTL_DRIVE! \"!NTL_SHARE!\" \"!NTL_PASS!\" /user:\"!NTL_USER!\" /persistent:no >nul");
            s.Line("endlocal");
        }
        else if (settings.EmbeddedPassword is not null)
        {
            s.Line("net use %NTL_DRIVE% \"%NTL_SHARE%\" \"%NTL_PASS%\" /user:\"%NTL_USER%\" /persistent:no >nul");
        }
        else if (settings.ShareUser is not null)
        {
            s.Line("echo Mot de passe du compte %NTL_USER% :");
            s.Line("net use %NTL_DRIVE% \"%NTL_SHARE%\" * /user:\"%NTL_USER%\" /persistent:no");
        }
        else
        {
            s.Line("echo Saisissez le compte du partage (DOMAINE\\utilisateur) puis son mot de passe.");
            s.Line("net use %NTL_DRIVE% \"%NTL_SHARE%\" /persistent:no");
        }

        s.Line("if not errorlevel 1 goto ntl_connected");
        s.Line("if %NTL_TRY% GEQ 3 goto ntl_connect_failed");
        s.Line("ping -n 6 127.0.0.1 >nul");
        s.Line("goto ntl_connect");
        s.Line(":ntl_connect_failed");
        if (settings.EmbeddedPassword is not null)
        {
            s.Line("set \"NTL_PASS=\"");
        }

        s.Line("echo ERREUR : connexion au partage %NTL_SHARE% impossible.");
        s.Line("goto ntl_end");
        s.Line(":ntl_connected");
        if (settings.EmbeddedPassword is not null)
        {
            s.Line("set \"NTL_PASS=\"");
        }

        s.Line("if not exist \"%NTL_DRIVE%\\Scripts\\" + DeploymentLayout.DeployScriptFileName + "\" goto ntl_no_script");
        s.Line("call \"%NTL_DRIVE%\\Scripts\\" + DeploymentLayout.DeployScriptFileName + "\"");
        s.Line("goto ntl_end");
        s.Line(":ntl_no_script");
        s.Line("echo ERREUR : %NTL_DRIVE%\\Scripts\\" + DeploymentLayout.DeployScriptFileName + " est introuvable sur le partage.");
        s.Line(":ntl_end");
        s.Line("endlocal");
        return s.ToString();
    }

    /// <summary><c>Scripts\menu.txt</c> : une ligne par image, <c>titre|fichier du partage|index|fichier de réponses</c>.</summary>
    public static string MenuFile(KitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = new CmdBuilder();
        s.Line("; " + ScriptText.ToAscii(ScriptText.GeneratedHeader()).ReplaceLineEndings(" "));
        s.Line("; titre|fichier du partage|index|fichier de reponses (facultatif)");
        s.Line("; Plusieurs lignes : deploy.cmd demande laquelle deployer. Vos images vont dans " + LocalMenuFileName + ".");
        var entries = settings.Menu.Count > 0 ? settings.Menu : [("Windows", settings.ImageIndex)];
        foreach (var (title, index) in entries)
        {
            var safe = new string(ScriptText.ToAscii(title).Select(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')' ? c : ' ').ToArray()).Trim();
            s.Line((safe.Length == 0 ? "Windows" : safe) + "|" + settings.ImageRelativePath + "|" + ScriptText.Int(index));
        }

        return s.ToString();
    }

    /// <summary>Test du code de la ligne précédente. Un code de DISM comme 0x800F081E est négatif pour cmd : <c>if errorlevel 1</c> ne le verrait pas.</summary>
    private const string Failed = "if %ERRORLEVEL% NEQ 0 ";

    /// <summary><c>Scripts\deploy.cmd</c> du partage : partitionnement, application de l'image, pilotes, fichier de réponses, démarrage.</summary>
    public static string Deploy(KitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var image = settings.ImageRelativePath;
        var s = new CmdBuilder();
        s.Line("@echo off");
        s.Line("rem " + ScriptText.ToAscii(ScriptText.GeneratedHeader()));
        s.Line("rem Kit de deploiement reseau NTLike : applique l'image depuis le partage sur le disque " + (settings.UsesDiskNumber ? ScriptText.Int(settings.DiskId) : "choisi par disks.vbs") + ", QUI EST EFFACE.");
        s.Line("setlocal EnableExtensions");
        s.Line("set \"NTL_SRC=%~d0\"");
        s.Line("set \"NTL_WORK=" + WorkDirectory + "\"");
        s.Line("set \"NTL_LOG=" + WorkDirectory + "\\deploy.log\"");
        s.Line("set \"NTL_IMAGE=%NTL_SRC%\\" + image + "\"");
        s.Line("set \"NTL_INDEX=" + ScriptText.Int(settings.ImageIndex) + "\"");
        s.Line("set \"NTL_UNATTEND=%NTL_SRC%\\Unattend\\unattend.xml\"");
        s.Line("if not exist \"%NTL_WORK%\" md \"%NTL_WORK%\"");
        s.Line("call :ntl_log \"Debut du deploiement NTLike depuis %NTL_SRC%\"");
        if (settings.CollectHardware)
        {
            AppendHardware(s);
        }

        AppendMenu(s);
        s.Line("if not exist \"%NTL_IMAGE%\" goto ntl_fail_image");

        // La taille n'est connue que pour l'image de NTLike, pas pour celles de menu-local.txt.
        s.Line("set \"NTL_NEED=0\"");
        if (settings.RequiredGb > 0)
        {
            s.Line("if /i \"%NTL_IMAGE%\"==\"%NTL_SRC%\\" + image + "\" set \"NTL_NEED=" + ScriptText.Int(settings.RequiredGb) + "\"");
        }

        s.Line("set \"NTL_SWM=\"");
        s.Line("for %%F in (\"%NTL_IMAGE%\") do if /i \"%%~xF\"==\".swm\" set \"NTL_SWM=%%~dpnF*.swm\"");

        // Micrologiciel.
        s.Line("wpeutil UpdateBootInfo >nul 2>&1");
        s.Line("set \"NTL_FW=\"");
        s.Line("for /f \"tokens=3\" %%A in ('reg query HKLM\\System\\CurrentControlSet\\Control /v PEFirmwareType 2^>nul ^| find \"PEFirmwareType\"') do set \"NTL_FW=%%A\"");
        s.Line("set \"NTL_MODE=\"");
        s.Line("if \"%NTL_FW%\"==\"0x1\" set \"NTL_MODE=BIOS\"");
        s.Line("if \"%NTL_FW%\"==\"0x2\" set \"NTL_MODE=UEFI\"");
        s.Line("if not defined NTL_MODE goto ntl_fail_firmware");
        var expected = settings.IsUefiLayout ? "UEFI" : "BIOS";
        if (settings.IsUefiLayout)
        {
            s.Line("set \"NTL_PART=%NTL_SRC%\\Scripts\\" + UefiDiskpartFileName + "\"");
            s.Line("if \"%NTL_MODE%\"==\"UEFI\" goto ntl_layout_ok");
            if (settings.AutoDetectFirmware && settings.IncludeBiosLayout)
            {
                s.Line("set \"NTL_PART=%NTL_SRC%\\Scripts\\" + BiosDiskpartFileName + "\"");
                s.Line("call :ntl_log \"Micrologiciel BIOS detecte : disposition BIOS/MBR utilisee.\"");
                s.Line("goto ntl_layout_ok");
            }
            else
            {
                s.Line("goto ntl_fail_mismatch");
            }
        }
        else
        {
            s.Line("set \"NTL_PART=%NTL_SRC%\\Scripts\\" + BiosDiskpartFileName + "\"");
            s.Line("if \"%NTL_MODE%\"==\"BIOS\" goto ntl_layout_ok");
            if (settings.AutoDetectFirmware)
            {
                s.Line("set \"NTL_PART=%NTL_SRC%\\Scripts\\" + UefiDiskpartFileName + "\"");
                s.Line("call :ntl_log \"Micrologiciel UEFI detecte : disposition UEFI/GPT utilisee.\"");
                s.Line("goto ntl_layout_ok");
            }
            else
            {
                s.Line("goto ntl_fail_mismatch");
            }
        }

        s.Line(":ntl_layout_ok");
        s.Line("call :ntl_log \"Micrologiciel %NTL_MODE%, image %NTL_IMAGE% index %NTL_INDEX%\"");
        AppendTargetCheck(s, settings);

        // Partitionnement et application.
        s.Line("call :ntl_log \"Partitionnement du disque %NTL_DISK%\"");
        s.Line("diskpart /s \"%NTL_PART%\" >>\"%NTL_LOG%\" 2>&1");
        s.Line(Failed + "goto ntl_fail_diskpart");
        s.Line("call :ntl_log \"Application de l'image, index %NTL_INDEX%\"");
        const string Apply = "dism /Apply-Image /ImageFile:\"%NTL_IMAGE%\" /Index:%NTL_INDEX% /ApplyDir:W:\\ /LogPath:\"%NTL_WORK%\\dism-apply.log\"";
        s.Line("if defined NTL_SWM goto ntl_apply_split");
        s.Line(Apply);
        s.Line("goto ntl_applied");
        s.Line(":ntl_apply_split");
        s.Line(Apply + " /SWMFile:\"%NTL_SWM%\"");
        s.Line(":ntl_applied");
        s.Line(Failed + "goto ntl_fail_apply");

        // Pilotes.
        if (settings.DriversByModel)
        {
            s.Line("set \"NTL_MODEL=\"");
            s.Line("for /f \"tokens=2,*\" %%A in ('reg query \"HKLM\\HARDWARE\\DESCRIPTION\\System\\BIOS\" /v SystemProductName 2^>nul ^| find \"SystemProductName\"') do set \"NTL_MODEL=%%B\"");
            s.Line(":ntl_trim_model");
            s.Line("if not defined NTL_MODEL goto ntl_model_done");
            s.Line("if not \"%NTL_MODEL:~-1%\"==\" \" goto ntl_model_done");
            s.Line("set \"NTL_MODEL=%NTL_MODEL:~0,-1%\"");
            s.Line("goto ntl_trim_model");
            s.Line(":ntl_model_done");
            s.Line("if not defined NTL_MODEL goto ntl_drivers_common");
            s.Line("echo Modele detecte : \"%NTL_MODEL%\"");
            s.Line(">>\"%NTL_LOG%\" echo Modele detecte : \"%NTL_MODEL%\"");
            s.Line("if not exist \"%NTL_SRC%\\Drivers\\%NTL_MODEL%\\\" goto ntl_no_model_drivers");
            s.Line("call :ntl_log \"Ajout des pilotes du modele\"");
            s.Line("dism /Image:W:\\ /Add-Driver /Driver:\"%NTL_SRC%\\Drivers\\%NTL_MODEL%\" /Recurse /LogPath:\"%NTL_WORK%\\dism-drivers.log\"");
            s.Line(Failed + "call :ntl_log \"AVERTISSEMENT : des pilotes du modele n'ont pas pu etre ajoutes, voir dism-drivers.log.\"");
            s.Line("goto ntl_drivers_common");
            s.Line(":ntl_no_model_drivers");
            s.Line("call :ntl_log \"Aucun dossier de pilotes pour ce modele sur le partage.\"");
            s.Line(":ntl_drivers_common");
            s.Line("if not exist \"%NTL_SRC%\\Drivers\\" + CommonDriversFolder + "\\\" goto ntl_drivers_done");
            s.Line("call :ntl_log \"Ajout des pilotes communs\"");
            s.Line("dism /Image:W:\\ /Add-Driver /Driver:\"%NTL_SRC%\\Drivers\\" + CommonDriversFolder + "\" /Recurse /LogPath:\"%NTL_WORK%\\dism-drivers-common.log\"");
            s.Line(Failed + "call :ntl_log \"AVERTISSEMENT : des pilotes communs n'ont pas pu etre ajoutes, voir dism-drivers-common.log.\"");
            s.Line(":ntl_drivers_done");
        }

        // Fichier de réponses.
        s.Line("if not exist \"%NTL_UNATTEND%\" goto ntl_unattend_done");
        s.Line("call :ntl_log \"Copie du fichier de reponses dans W:\\Windows\\Panther\"");
        s.Line("if not exist W:\\Windows\\Panther md W:\\Windows\\Panther");
        s.Line("copy /y \"%NTL_UNATTEND%\" W:\\Windows\\Panther\\unattend.xml >nul");
        s.Line(Failed + "goto ntl_fail_unattend");
        s.Line(":ntl_unattend_done");

        AppendRecovery(s, settings);
        AppendBootClean(s, settings);
        s.Line("set \"NTL_BCDBOOT=bcdboot.exe\"");
        s.Line("if exist W:\\Windows\\System32\\bcdboot.exe set \"NTL_BCDBOOT=W:\\Windows\\System32\\bcdboot.exe\"");
        s.Line("set \"NTL_BOOTEX=\"");
        if (settings.UseBootEx)
        {
            s.Line("if not \"%NTL_MODE%\"==\"UEFI\" goto ntl_bootex_done");
            s.Line("if not exist W:\\Windows\\Boot\\EFI_EX\\ goto ntl_bootex_missing");
            if (settings.ForceBootEx)
            {
                s.Line("set \"NTL_BOOTEX= /bootex\"");
                s.Line("call :ntl_log \"Fichiers de demarrage EFI_EX utilises.\"");
                s.Line("goto ntl_bootex_done");
            }
            else
            {
                AppendDatabaseCheck(s);
            }

            s.Line(":ntl_bootex_missing");
            s.Line("call :ntl_log \"Dossier W:\\Windows\\Boot\\EFI_EX absent : fichiers de demarrage standard.\"");
            s.Line(":ntl_bootex_done");
        }

        s.Line("call :ntl_log \"Ecriture des fichiers de demarrage, mode %NTL_MODE%\"");
        s.Line("\"%NTL_BCDBOOT%\" W:\\Windows /s S: /f %NTL_MODE%%NTL_BOOTEX% >>\"%NTL_LOG%\" 2>&1");
        s.Line(Failed + "goto ntl_fail_bcdboot");
        s.Line("call :ntl_log \"Deploiement termine.\"");
        s.Line("call :ntl_copy_logs");
        if (settings.AutoReboot)
        {
            s.Line("echo Redemarrage dans 10 secondes...");
            s.Line("ping -n 11 127.0.0.1 >nul");
            s.Line("wpeutil reboot");
        }
        else
        {
            s.Line("echo Deploiement termine : tapez wpeutil reboot pour redemarrer.");
        }

        s.Line("endlocal");
        s.Line("exit /b 0");

        // Erreurs.
        void Failure(string label, string message)
        {
            s.Line(":" + label);
            s.Line("call :ntl_log \"ERREUR : " + message + "\"");
            s.Line("goto ntl_failed");
        }

        Failure("ntl_fail_image", "image introuvable sur le partage : %NTL_IMAGE%. Le disque n'a pas ete modifie.");
        Failure("ntl_fail_firmware", "type de micrologiciel non detecte, PEFirmwareType. Le disque n'a pas ete modifie.");
        Failure(
            "ntl_fail_mismatch",
            "le poste a demarre en mode %NTL_MODE% alors que la disposition prevue est " + expected
            + ". Changez le mode de demarrage du poste ou activez la detection automatique. Le disque n'a pas ete modifie.");
        Failure("ntl_fail_target", "disque refuse, motif ci-dessus et dans %NTL_LOG%. Aucun disque n'a ete modifie.");
        Failure("ntl_fail_diskpart", "echec du partitionnement, voir %NTL_LOG%.");
        Failure("ntl_fail_apply", "echec de l'application de l'image, voir %NTL_WORK%\\dism-apply.log.");
        Failure("ntl_fail_unattend", "copie du fichier de reponses impossible.");
        Failure("ntl_fail_bcdboot", "echec de bcdboot, voir %NTL_LOG%.");
        s.Line(":ntl_cancelled");
        s.Line("call :ntl_log \"Deploiement annule : le disque n'a pas ete modifie.\"");
        s.Line("endlocal");
        s.Line("exit /b 2");
        s.Line(":ntl_failed");
        s.Line("call :ntl_copy_logs");
        s.Line("echo Journal : %NTL_LOG%");
        s.Line("endlocal");
        s.Line("exit /b 1");

        // Sous-programmes.
        s.Line(":ntl_menu_line");
        s.Line("set /a NTL_COUNT+=1");
        s.Line("echo   %NTL_COUNT%. %~1");
        s.Line("goto :eof");
        s.Line(":ntl_menu_pick");
        s.Line("set /a NTL_COUNT+=1");
        s.Line("if not \"%NTL_COUNT%\"==\"%NTL_CHOICE%\" goto :eof");
        s.Line("set \"NTL_PICKED=1\"");
        s.Line("set \"NTL_IMAGE=%NTL_SRC%\\%~2\"");
        s.Line("set \"NTL_INDEX=%~3\"");
        s.Line("if not \"%~4\"==\"\" set \"NTL_UNATTEND=%NTL_SRC%\\%~4\"");
        s.Line("goto :eof");
        s.Line(":ntl_log");
        s.Line("echo %~1");
        s.Line(">>\"%NTL_LOG%\" echo [%date% %time%] %~1");
        s.Line("goto :eof");
        s.Line(":ntl_copy_logs");
        s.Line("if not exist W:\\Windows\\System32\\ goto :eof");
        s.Line("if not exist W:\\Windows\\Logs\\NTLike md W:\\Windows\\Logs\\NTLike");
        s.Line("copy /y \"%NTL_WORK%\\*.log\" W:\\Windows\\Logs\\NTLike\\ >nul 2>&1");
        s.Line("goto :eof");
        return s.ToString();
    }

    /// <summary>Windows RE sur la partition de récupération (R:), sous-programme <c>:ntl_log</c> et <c>NTL_LOG</c> attendus.</summary>
    internal static void AppendRecovery(CmdBuilder s, KitSettings settings)
    {
        if (settings.HasRecovery)
        {
            if (settings.Disk.KeepOtherPartitions)
            {
                s.Line("if not exist R:\\ goto ntl_no_recovery");
            }

            s.Line("if not exist W:\\Windows\\System32\\Recovery\\Winre.wim goto ntl_no_winre");
            s.Line("call :ntl_log \"Configuration de Windows RE sur la partition de recuperation\"");
            s.Line("md R:\\Recovery\\WindowsRE");
            s.Line("xcopy /h /y W:\\Windows\\System32\\Recovery\\Winre.wim R:\\Recovery\\WindowsRE\\ >nul");
            s.Line(Failed + "goto ntl_winre_failed");
            s.Line("W:\\Windows\\System32\\Reagentc.exe /Setreimage /Path R:\\Recovery\\WindowsRE /Target W:\\Windows >>\"%NTL_LOG%\" 2>&1");
            s.Line(Failed + "goto ntl_winre_failed");
            s.Line("goto ntl_recovery_done");
            s.Line(":ntl_winre_failed");
            s.Line("call :ntl_log \"AVERTISSEMENT : configuration de Windows RE impossible.\"");
            s.Line("goto ntl_recovery_done");
            if (settings.Disk.KeepOtherPartitions)
            {
                s.Line(":ntl_no_recovery");
                s.Line("call :ntl_log \"Pas de partition de recuperation unique sur ce disque : Windows RE reste sur la partition de Windows.\"");
                s.Line("goto ntl_recovery_done");
            }

            s.Line(":ntl_no_winre");
            s.Line("call :ntl_log \"AVERTISSEMENT : Winre.wim absent de l'image, partition de recuperation non configuree.\"");
            s.Line(":ntl_recovery_done");
        }
    }

    /// <summary>Une partition système gardée perd les fichiers de démarrage de l'ancien Windows, et eux seuls.</summary>
    internal static void AppendBootClean(CmdBuilder s, KitSettings settings)
    {
        if (settings.Disk.KeepOtherPartitions)
        {
            s.Line("if not defined NTL_KEEP goto ntl_boot_clean");
            s.Line("if exist S:\\EFI\\Microsoft\\ rd /s /q S:\\EFI\\Microsoft");
            s.Line("if exist S:\\Boot\\ rd /s /q S:\\Boot");
            s.Line(":ntl_boot_clean");
        }
    }

    /// <summary>Lit la base db du micrologiciel : sans l'AC de 2023, le PC garde les fichiers d'origine.</summary>
    private static void AppendDatabaseCheck(CmdBuilder s)
    {
        s.Line("set \"NTL_PS=X:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"");
        s.Line("if not exist \"%NTL_PS%\" goto ntl_bootex_nops");
        s.Line("\"%NTL_PS%\" -NoProfile -ExecutionPolicy Bypass -Command \"try { if ([System.Text.Encoding]::ASCII.GetString((Get-SecureBootUEFI -Name db).Bytes) -match 'Windows UEFI CA 2023') { exit 0 } else { exit 1 } } catch { exit 2 }\"");
        s.Line(Failed + "goto ntl_bootex_no");
        s.Line("set \"NTL_BOOTEX= /bootex\"");
        s.Line("call :ntl_log \"AC Windows UEFI CA 2023 presente dans la base db : fichiers de demarrage EFI_EX utilises.\"");
        s.Line("goto ntl_bootex_done");
        s.Line(":ntl_bootex_nops");
        s.Line("call :ntl_log \"AVERTISSEMENT : PowerShell absent du WinPE, base db non verifiee : fichiers de demarrage standard.\"");
        s.Line("goto ntl_bootex_done");
        s.Line(":ntl_bootex_no");
        s.Line("call :ntl_log \"AC Windows UEFI CA 2023 absente de la base db ou non verifiable : fichiers de demarrage standard.\"");
        s.Line("goto ntl_bootex_done");
    }

    /// <summary>Matériel du poste écrit sur le partage ; un échec est dit et n'arrête rien.</summary>
    private static void AppendHardware(CmdBuilder s)
    {
        const string Folder = "\"%NTL_SRC%\\" + HardwareScripts.ShareFolder + "\"";
        const string Script = "\"%NTL_SRC%\\Scripts\\" + HardwareScripts.WinPEFileName + "\"";
        s.Line("if not exist " + Folder + " md " + Folder + " >nul 2>&1");
        s.Line("if not exist X:\\Windows\\System32\\cscript.exe goto ntl_no_hardware");
        s.Line("X:\\Windows\\System32\\cscript.exe //Nologo //T:180 //E:vbscript " + Script + " " + Folder + " %NTL_SRC% >\"%NTL_WORK%\\materiel.log\" 2>&1");
        s.Line(Failed + "goto ntl_no_hardware");
        s.Line("type \"%NTL_WORK%\\materiel.log\"");
        s.Line("goto ntl_hardware_done");
        s.Line(":ntl_no_hardware");
        s.Line("call :ntl_log \"AVERTISSEMENT : materiel non releve, voir materiel.log. Le compte doit pouvoir ecrire dans " + HardwareScripts.ShareFolder + ".\"");
        s.Line(":ntl_hardware_done");
    }

    /// <summary>
    /// Choix du disque par <c>disks.vbs</c>, dont l'inventaire et le motif vont dans le journal. Sans
    /// <see cref="KitSettings.ConfirmBeforeWipe"/>, rien n'est demandé si la règle désigne un disque de façon certaine. Sinon,
    /// l'opérateur confirme le disque proposé ou en tape un autre. Sans VBScript ni WMI, diskpart montre les disques.
    /// </summary>
    private static void AppendTargetCheck(CmdBuilder s, KitSettings settings)
    {
        const string Disks = "\"%NTL_WORK%\\disks.txt\"";
        const string List = "\"%NTL_WORK%\\listdisk.txt\"";
        const string Plan = "\"%NTL_WORK%\\partition.txt\"";

        // Le résultat est gardé avant d'afficher la liste et de la copier dans le journal.
        void ShowDisks()
        {
            s.Line("set \"NTL_CODE=%ERRORLEVEL%\"");
            s.Line("type " + Disks);
            s.Line("type " + Disks + " >>\"%NTL_LOG%\"");
        }

        s.Line("set \"NTL_CSCRIPT=X:\\Windows\\System32\\cscript.exe\"");
        s.Line("set \"NTL_ASKED=\"");
        s.Line(":ntl_check_disk");
        s.Line("set \"NTL_DISK=\"");
        s.Line("set \"NTL_KEEP=\"");
        s.Line("if exist " + Plan + " del " + Plan);
        s.Line("if not exist \"%NTL_CSCRIPT%\" goto ntl_list_disks");
        s.Line("\"%NTL_CSCRIPT%\" //Nologo //E:vbscript \"%NTL_SRC%\\Scripts\\" + TargetDiskScript.FileName + "\" \"%NTL_WORK%\" \"%NTL_PART%\" %NTL_SRC% %NTL_NEED% %NTL_ASKED% >" + Disks + " 2>&1");
        ShowDisks();
        s.Line("if \"%NTL_CODE%\"==\"" + ScriptText.Int(TargetDiskScript.CodeStop) + "\" goto ntl_fail_target");
        s.Line("if \"%NTL_CODE%\"==\"" + ScriptText.Int(TargetDiskScript.CodeAsk) + "\" goto ntl_ask_disk");
        s.Line("if not \"%NTL_CODE%\"==\"" + ScriptText.Int(TargetDiskScript.CodeChosen) + "\" if not \"%NTL_CODE%\"==\"" + ScriptText.Int(TargetDiskScript.CodeConfirm) + "\" goto ntl_list_disks");
        s.Line("for /f \"usebackq tokens=1,2 delims==\" %%A in (\"%NTL_WORK%\\disk.txt\") do set \"NTL_%%A=%%B\"");
        s.Line("if not exist " + Plan + " goto ntl_list_disks");
        s.Line("if not defined NTL_DISK goto ntl_list_disks");
        if (!settings.ConfirmBeforeWipe)
        {
            s.Line("if \"%NTL_CODE%\"==\"" + ScriptText.Int(TargetDiskScript.CodeChosen) + "\" goto ntl_wipe");
        }

        s.Line("goto ntl_ask_disk");

        // diskpart /s s'arrête à la première erreur : la liste passe avant le disque désigné, qui peut manquer.
        s.Line(":ntl_list_disks");
        s.Line("call :ntl_log \"Regle du disque non appliquee, VBScript ou WMI absent du WinPE : choix au clavier.\"");
        s.Line("set \"NTL_KEEP=\"");
        s.Line("set \"NTL_DISK=%NTL_ASKED%\"");
        if (settings.UsesDiskNumber)
        {
            s.Line("if not defined NTL_DISK set \"NTL_DISK=" + ScriptText.Int(settings.DiskId) + "\"");
        }

        s.Line(">" + List + " echo list disk");
        s.Line("if defined NTL_DISK >>" + List + " echo select disk %NTL_DISK%");
        s.Line("if defined NTL_DISK >>" + List + " echo detail disk");
        s.Line("diskpart /s " + List + " >" + Disks + " 2>&1");
        ShowDisks();
        s.Line("if not \"%NTL_CODE%\"==\"0\" set \"NTL_DISK=\"");
        s.Line("if not defined NTL_DISK goto ntl_ask_disk");
        s.Line(">" + Plan + " echo select disk %NTL_DISK%");
        s.Line("find /i /v \"select disk\" <\"%NTL_PART%\" >>" + Plan);
        s.Line("find /i \"sel dis\" <" + Plan + " >nul");
        s.Line("if %ERRORLEVEL% EQU 0 goto ntl_fail_target");

        s.Line(":ntl_ask_disk");
        s.Line("echo.");
        s.Line("set \"NTL_ANSWER=\"");
        s.Line("if defined NTL_DISK goto ntl_confirm");
        s.Line("set /p \"NTL_ANSWER=Numero du disque a effacer, Entree pour annuler : \"");
        s.Line("goto ntl_answer");
        s.Line(":ntl_confirm");
        if (settings.Disk.KeepOtherPartitions)
        {
            s.Line("if defined NTL_KEEP echo ATTENTION : Windows et ses fichiers vont etre effaces du disque %NTL_DISK%, les autres partitions restent.");
        }

        s.Line("if not defined NTL_KEEP echo ATTENTION : TOUTES les donnees du disque %NTL_DISK% vont etre effacees.");
        s.Line("set /p \"NTL_ANSWER=Tapez OUI pour effacer le disque %NTL_DISK% et deployer Windows, ou le numero d'un autre disque : \"");
        s.Line(":ntl_answer");
        s.Line("if not defined NTL_ANSWER goto ntl_cancelled");
        s.Line("if defined NTL_DISK if /i \"%NTL_ANSWER%\"==\"OUI\" goto ntl_confirmed");
        s.Line("for /f \"delims=0123456789\" %%A in (\"%NTL_ANSWER%\") do goto ntl_cancelled");
        s.Line("set \"NTL_ASKED=%NTL_ANSWER%\"");
        s.Line("goto ntl_check_disk");
        s.Line(":ntl_confirmed");
        s.Line("call :ntl_log \"Effacement du disque %NTL_DISK% confirme au clavier.\"");
        s.Line(":ntl_wipe");
        s.Line("set \"NTL_PART=%NTL_WORK%\\partition.txt\"");
    }

    /// <summary>Choix de l'image parmi <c>menu.txt</c> et <c>menu-local.txt</c> ; rien n'est demandé s'il n'y en a qu'une.</summary>
    private static void AppendMenu(CmdBuilder s)
    {
        const string Menu = "\"%NTL_WORK%\\" + MenuFileName + "\"";
        const string Each = "for /f \"usebackq tokens=1-4 delims=|\" %%A in (" + Menu + ") do ";
        s.Line("type \"%NTL_SRC%\\Scripts\\" + MenuFileName + "\" >" + Menu + " 2>nul");
        s.Line("if exist \"%NTL_SRC%\\Scripts\\" + LocalMenuFileName + "\" type \"%NTL_SRC%\\Scripts\\" + LocalMenuFileName + "\" >>" + Menu);
        s.Line("set /a NTL_COUNT=0");
        s.Line(Each + "set /a NTL_COUNT+=1");
        s.Line("set \"NTL_CHOICE=1\"");
        s.Line("if %NTL_COUNT% EQU 0 goto ntl_menu_done");
        s.Line("if %NTL_COUNT% EQU 1 goto ntl_menu_apply");
        s.Line(":ntl_menu");
        s.Line("echo.");
        s.Line("echo Image a deployer :");
        s.Line("set /a NTL_COUNT=0");
        s.Line(Each + "call :ntl_menu_line \"%%A\"");
        s.Line("echo   0. Annuler");
        s.Line("set \"NTL_CHOICE=1\"");
        s.Line("set /p \"NTL_CHOICE=Numero [1] : \"");
        s.Line("if \"%NTL_CHOICE%\"==\"0\" goto ntl_cancelled");
        s.Line(":ntl_menu_apply");
        s.Line("set \"NTL_PICKED=\"");
        s.Line("set /a NTL_COUNT=0");
        s.Line(Each + "call :ntl_menu_pick \"%%A\" \"%%B\" \"%%C\" \"%%D\"");
        s.Line("if not defined NTL_PICKED goto ntl_menu");
        s.Line(":ntl_menu_done");
    }

    /// <summary>Disque du script : son numéro, ou celui que <c>disks.vbs</c> ajoute en tête de sa copie.</summary>
    private static void AppendSelection(CmdBuilder s, KitSettings settings, string kind)
    {
        s.Line("rem Disposition " + kind + " du kit NTLike : le disque " + (settings.UsesDiskNumber ? ScriptText.Int(settings.DiskId) : "choisi") + " est entierement efface.");
        if (settings.UsesDiskNumber)
        {
            s.Line("select disk " + ScriptText.Int(settings.DiskId));
        }
        else
        {
            s.Line("rem Le script du disque ajoute la ligne qui le selectionne.");
        }
    }

    /// <summary>Script diskpart UEFI/GPT : partition EFI (S:), MSR, Windows (W:) et, si demandé, récupération (R:).</summary>
    public static string DiskpartUefi(KitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = new CmdBuilder();
        s.Line("rem " + ScriptText.ToAscii(ScriptText.GeneratedHeader()));
        AppendSelection(s, settings, "UEFI/GPT");
        s.Line("clean");
        s.Line("convert gpt");
        s.Line("create partition efi size=" + ScriptText.Int(settings.EfiSizeMb));
        s.Line("format quick fs=fat32 label=\"System\"");
        s.Line("assign letter=\"S\"");
        s.Line("create partition msr size=16");
        AppendWindowsAndRecovery(s, settings, "set id=\"" + RecoveryPartitionType + "\"", "gpt attributes=0x8000000000000001");
        return s.ToString();
    }

    /// <summary>Script diskpart BIOS/MBR : partition système active (S:), Windows (W:) et, si demandé, récupération (R:).</summary>
    public static string DiskpartBios(KitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = new CmdBuilder();
        s.Line("rem " + ScriptText.ToAscii(ScriptText.GeneratedHeader()));
        AppendSelection(s, settings, "BIOS/MBR");
        s.Line("clean");
        s.Line("create partition primary size=" + ScriptText.Int(settings.SystemSizeMb));
        s.Line("format quick fs=ntfs label=\"System\"");
        s.Line("assign letter=\"S\"");
        s.Line("active");
        AppendWindowsAndRecovery(s, settings, "set id=" + RecoveryMbrPartitionType);
        return s.ToString();
    }

    /// <summary>
    /// Partition Windows (W:) sur l'espace restant et, si demandé, partition de récupération (R:) à la suite, marquée par
    /// <paramref name="recoveryAttributes"/> (type et attributs propres à GPT ou à MBR).
    /// </summary>
    private static void AppendWindowsAndRecovery(CmdBuilder s, KitSettings settings, params string[] recoveryAttributes)
    {
        s.Line("create partition primary");
        if (settings.HasRecovery)
        {
            s.Line("shrink minimum=" + ScriptText.Int(settings.RecoverySizeMb));
        }

        s.Line("format quick fs=ntfs label=\"Windows\"");
        s.Line("assign letter=\"W\"");
        if (settings.HasRecovery)
        {
            s.Line("create partition primary");
            s.Line("format quick fs=ntfs label=\"Recovery\"");
            s.Line("assign letter=\"R\"");
            foreach (var line in recoveryAttributes)
            {
                s.Line(line);
            }
        }

        s.Line("list volume");
        s.Line("exit");
    }

    /// <summary>Mode d'emploi du dossier <c>Drivers</c> du partage.</summary>
    public static string DriversReadme()
    {
        var s = new StringBuilder();
        s.Append(ScriptText.GeneratedHeader()).Append("\r\n\r\n");
        s.Append("Un dossier par modèle, nommé comme SystemProductName (sous-dossiers acceptés, fichiers .inf extraits) :\r\n");
        s.Append("  reg query HKLM\\HARDWARE\\DESCRIPTION\\System\\BIOS /v SystemProductName\r\n\r\n");
        s.Append("Drivers\\OptiPlex 7090\\ : ajouté aux postes de ce modèle\r\n");
        s.Append("Drivers\\").Append(CommonDriversFolder).Append("\\ : ajouté à tous les postes\r\n");
        return s.ToString();
    }

    /// <summary>Assemble un fichier .cmd (fins de ligne CRLF).</summary>
    internal sealed class CmdBuilder
    {
        private readonly StringBuilder _builder = new();

        public void Line(string text) => _builder.Append(text).Append("\r\n");

        public override string ToString() => _builder.ToString();
    }
}
