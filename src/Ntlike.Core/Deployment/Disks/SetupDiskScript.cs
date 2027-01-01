using System.Xml.Linq;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Deployment.Disks;

/// <summary>Ce que l'installation automatique applique sur le disque choisi.</summary>
internal sealed record SetupDiskSettings
{
    /// <summary>Partitions, disque et règle.</summary>
    public required KitSettings Partitions { get; init; }

    /// <summary>Taille nécessaire (Go) ; 0 = inconnue.</summary>
    public int RequiredGb { get; init; }

    /// <summary>Index de l'édition dans le fichier d'installation.</summary>
    public int? ImageIndex { get; init; }

    /// <summary>Nom de l'édition, si l'index n'est pas connu. Sans l'un ni l'autre, une image à plusieurs éditions la demande.</summary>
    public string? ImageName { get; init; }

    /// <summary>
    /// Valeurs <c>EditionID</c> de l'édition voulue, d'après la clé ou <c>ei.cfg</c>, quand ni l'index ni le nom ne la désignent : la
    /// seule édition de l'image qui en porte une est installée.
    /// </summary>
    public IReadOnlyList<string> EditionIds { get; init; } = [];

    /// <summary>Clavier du poste (ex. <c>040c:0000040c</c>).</summary>
    public string? InputLocale { get; init; }

    /// <summary>Dossiers de pilotes du fichier de réponses.</summary>
    public IReadOnlyList<string> DriverPaths { get; init; } = [];

    /// <summary>Le fichier de réponses a une passe offlineServicing.</summary>
    public bool HasOfflineServicing { get; init; }
}

/// <summary>
/// Installation automatique qui choisit elle-même son disque. L'installation de Windows lit <c>DiskConfiguration</c> avant
/// d'exécuter la moindre commande : la règle ne peut donc pas y écrire un numéro. Le fichier de réponses porte alors des
/// scripts, copiés dans WinPE par ses commandes windowsPE, qui choisissent le disque, appliquent l'image et redémarrent. Dès
/// qu'un doute existe, ils ne touchent à rien et l'installation de Windows continue jusqu'à sa page des disques.
/// </summary>
internal static class SetupDiskScript
{
    /// <summary>Dossier des scripts dans WinPE.</summary>
    public const string WorkDirectory = @"X:\NTLike";

    /// <summary>Script principal.</summary>
    public const string InstallFileName = "install.cmd";

    /// <summary>Script diskpart.</summary>
    public const string DiskpartFileName = "layout.txt";

    /// <summary>Espace de noms du bloc qui porte les scripts : l'installation de Windows ignore ce qui n'est pas du sien.</summary>
    public static readonly XNamespace Ns = "urn:ntlike:setup";

    private const string Loader = @"X:\ntlike.vbs";
    private const string Failed = "if %ERRORLEVEL% NEQ 0 ";
    private const string MediaDrivers = "%NTL_SRC%\\$WinPEDriver$";

    /// <summary>
    /// Commandes windowsPE : elles écrivent un petit script qui retrouve le fichier de réponses, en extrait les fichiers et lance
    /// l'installation. Un éditeur XML peut avoir changé les fins de ligne : elles sont refaites. Chacune tient dans les 259 caractères d'un élément <c>Path</c>.
    /// </summary>
    public static IReadOnlyList<UnattendCommand> Commands { get; } =
    [
        .. new[]
        {
            "On Error Resume Next",
            "Set F=CreateObject(\"Scripting.FileSystemObject\")",
            "Set W=CreateObject(\"WScript.Shell\")",
            "L=W.RegRead(\"HKLM\\SYSTEM\\Setup\\UnattendFile\")+\"/X:\\Windows\\Panther\\unattend.xml\"",
            "If L=\"\" Then L=\"X:\\Windows\\Panther\\unattend.xml\"",
            "For Each D In F.Drives",
            "L=L+\"/\"+D.DriveLetter+\":\\autounattend.xml\"",
            "Next",
            "For Each P In Split(L,\"/\")",
            "T=\"\"",
            "T=F.OpenTextFile(P,1).ReadAll",
            "B=Split(T,\"<File name=\"\"\")",
            "If UBound(B)=3 Then Exit For",
            "Next",
            "If UBound(B)=3 Then",
            "F.CreateFolder \"" + WorkDirectory + "\"",
            "Err.Clear",
            "For I=1 To 3",
            "C=InStr(B(I),\"[CDATA[\")+7",
            "Set O=F.CreateTextFile(\"" + WorkDirectory + "\\\"+Left(B(I),InStr(B(I),\"\"\"\")-1),True)",
            "O.Write Replace(Replace(Mid(B(I),C,InStr(B(I),\"]]>\")-C),vbCrLf,vbLf),vbLf,vbCrLf)",
            "O.Close",
            "Next",
            "If Err.Number=0 Then W.Run \"cmd.exe /c " + WorkDirectory + "\\" + InstallFileName + " \"\"\"+P+\"\"\"\",1,True",
            "End If",
        }.Select((line, i) => new UnattendCommand
        {
            CommandLine = "cmd.exe /c " + (i == 0 ? ">" : ">>") + Loader + " echo " + line,
            Description = i == 0 ? "Choix du disque par NTLike" : null,
        }),
        new UnattendCommand { CommandLine = "cscript.exe //Nologo //E:vbscript " + Loader, Description = "Installation sur le disque choisi" },
    ];

    /// <summary>Bloc du fichier de réponses qui porte les scripts.</summary>
    public static XElement Extensions(SetupDiskSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var partitions = settings.Partitions;
        XElement File(string name, string content) => new(Ns + "File", new XAttribute("name", name), new XCData(content.Replace("]]>", "]] >", StringComparison.Ordinal)));
        return new XElement(
            Ns + "Extensions",
            new XAttribute("xmlns", Ns.NamespaceName),
            File(InstallFileName, Install(settings)),
            File(TargetDiskScript.FileName, TargetDiskScript.Build(partitions.Disk, partitions.DiskId, partitions.EfiSizeMb, partitions.HasRecovery)),
            File(DiskpartFileName, partitions.IsUefiLayout ? NetworkKitScripts.DiskpartUefi(partitions) : NetworkKitScripts.DiskpartBios(partitions)));
    }

    /// <summary>
    /// <c>install.cmd</c> : support, image et édition contrôlés avant tout effacement ; disque choisi par <c>disks.vbs</c>, puis
    /// partitions, image, pilotes, <c>$OEM$</c>, fichier de réponses, Windows RE et démarrage.
    /// </summary>
    public static string Install(SetupDiskSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var partitions = settings.Partitions;
        var mode = partitions.IsUefiLayout ? "UEFI" : "BIOS";
        var s = new NetworkKitScripts.CmdBuilder();
        s.Line("@echo off");
        s.Line("rem " + ScriptText.ToAscii(ScriptText.GeneratedHeader()));
        s.Line("rem Installation de Windows sur le disque choisi par " + TargetDiskScript.FileName + ", QUI EST EFFACE.");
        s.Line("setlocal EnableExtensions");
        s.Line("set \"NTL_WORK=" + WorkDirectory + "\"");
        s.Line("set \"NTL_LOG=" + WorkDirectory + "\\deploy.log\"");
        s.Line("set \"NTL_XML=%~1\"");
        s.Line("call :ntl_log \"Debut de l'installation NTLike, fichier de reponses %NTL_XML%\"");
        if (settings.InputLocale is { } keyboard && NetworkKitPlanner.KeyboardLayoutId().IsMatch(keyboard))
        {
            s.Line("wpeutil SetKeyboardLayout " + keyboard + " >nul 2>&1");
        }

        // Le support du fichier de réponses d'abord : un autre disque peut porter d'anciens fichiers d'installation.
        s.Line("set \"NTL_IMAGE=\"");
        s.Line("set /a NTL_COUNT=0");
        s.Line("call :ntl_media \"%~d1\"");
        s.Line("if not defined NTL_IMAGE for %%D in (C D E F G H I J K L M N O P Q T U V Y Z) do call :ntl_media %%D:");
        s.Line("if not defined NTL_IMAGE goto ntl_no_media");
        s.Line("if %NTL_COUNT% GTR 1 goto ntl_no_media");
        s.Line("call :ntl_log \"Image %NTL_IMAGE%\"");
        AppendImage(s, settings);

        s.Line("wpeutil UpdateBootInfo >nul 2>&1");
        s.Line("set \"NTL_MODE=\"");
        s.Line("for /f \"tokens=3\" %%A in ('reg query HKLM\\System\\CurrentControlSet\\Control /v PEFirmwareType 2^>nul ^| find \"PEFirmwareType\"') do set \"NTL_MODE=%%A\"");
        s.Line("if not \"%NTL_MODE%\"==\"" + (partitions.IsUefiLayout ? "0x2" : "0x1") + "\" goto ntl_no_firmware");

        // Sans son pilote, un disque derrière un contrôleur RAID ou VMD n'est pas dans l'inventaire.
        var drivers = settings.DriverPaths.Where(IsSafePath).Prepend(MediaDrivers).ToList();
        foreach (var path in drivers)
        {
            s.Line("if exist \"" + path + "\\\" for /r \"" + path + "\" %%F in (*.inf) do drvload \"%%F\" >>\"%NTL_LOG%\" 2>&1");
        }

        AppendDisk(s, settings);

        s.Line("call :ntl_log \"Application de l'image\"");
        s.Line("if defined NTL_SWM dism /Apply-Image /ImageFile:\"%NTL_IMAGE%\" /SWMFile:\"%NTL_SWM%\" %NTL_EDITION% /ApplyDir:W:\\ /LogPath:\"%NTL_WORK%\\dism-apply.log\"");
        s.Line("if not defined NTL_SWM dism /Apply-Image /ImageFile:\"%NTL_IMAGE%\" %NTL_EDITION% /ApplyDir:W:\\ /LogPath:\"%NTL_WORK%\\dism-apply.log\"");
        s.Line(Failed + "goto ntl_failed");
        foreach (var path in drivers)
        {
            s.Line("if exist \"" + path + "\\\" dism /Image:W:\\ /Add-Driver /Driver:\"" + path + "\" /Recurse /LogPath:\"%NTL_WORK%\\dism-drivers.log\"");
            s.Line("if exist \"" + path + "\\\" " + Failed + "call :ntl_log \"AVERTISSEMENT : des pilotes n'ont pas pu etre ajoutes, voir dism-drivers.log.\"");
        }

        foreach (var (folder, target) in new[] { ("$$", "W:\\Windows"), ("$1", "W:\\") })
        {
            // robocopy rend 8 ou plus si un fichier n'a pas été copié, 1 à 7 sinon, et un nombre négatif si Windows l'arrête net.
            var source = "%NTL_SRC%\\sources\\$OEM$\\" + folder;
            s.Line("if exist \"" + source + "\\\" robocopy \"" + source + "\" " + target + " /E /R:1 /W:1 >>\"%NTL_LOG%\"");
            foreach (var failure in new[] { "GEQ 8", "LSS 0" })
            {
                s.Line("if exist \"" + source + "\\\" if %ERRORLEVEL% " + failure + " call :ntl_log \"AVERTISSEMENT : des fichiers de sources\\$OEM$\\" + folder + " n'ont pas ete copies.\"");
            }
        }

        s.Line("if not exist W:\\Windows\\Panther md W:\\Windows\\Panther");
        s.Line("copy /y \"%NTL_XML%\" W:\\Windows\\Panther\\unattend.xml >nul");
        s.Line(Failed + "goto ntl_failed");
        if (settings.HasOfflineServicing)
        {
            s.Line("dism /Image:W:\\ /Apply-Unattend:W:\\Windows\\Panther\\unattend.xml /LogPath:\"%NTL_WORK%\\dism-unattend.log\"");
            s.Line(Failed + "call :ntl_log \"AVERTISSEMENT : passe offlineServicing non appliquee, voir dism-unattend.log.\"");
        }

        NetworkKitScripts.AppendRecovery(s, partitions);
        NetworkKitScripts.AppendBootClean(s, partitions);
        s.Line("call :ntl_log \"Ecriture des fichiers de demarrage, mode " + mode + "\"");
        s.Line("bcdboot W:\\Windows /s S: >>\"%NTL_LOG%\" 2>&1");
        s.Line(Failed + "goto ntl_failed");
        if (partitions.IsUefiLayout)
        {
            // Sans cela, une clé USB première dans l'ordre de démarrage recommencerait l'installation.
            s.Line("bcdedit /set {fwbootmgr} bootsequence {bootmgr} >>\"%NTL_LOG%\" 2>&1");
            s.Line(Failed + "call :ntl_log \"AVERTISSEMENT : ordre de demarrage non modifie, retirez le support d'installation.\"");
        }

        s.Line("call :ntl_log \"Installation terminee, redemarrage.\"");
        s.Line("call :ntl_copy_logs");
        s.Line("wpeutil reboot");
        s.Line("ping -n 300 127.0.0.1 >nul");
        s.Line("exit /b 0");

        // Rien n'a été effacé : l'installation de Windows continue.
        s.Line(":ntl_no_media");
        s.Line("call :ntl_log \"Fichier d'installation introuvable, ou plusieurs supports.\"");
        s.Line("goto ntl_setup");
        s.Line(":ntl_no_edition");
        s.Line("call :ntl_log \"Edition absente de l'image ou non choisie.\"");
        s.Line("goto ntl_setup");
        s.Line(":ntl_no_firmware");
        s.Line("call :ntl_log \"Le poste n'a pas demarre en mode " + mode + ", que la disposition demande.\"");
        s.Line(":ntl_setup");
        s.Line("call :ntl_log \"Aucun disque n'a ete modifie : l'installation de Windows le demande.\"");
        s.Line("ping -n 16 127.0.0.1 >nul");
        s.Line("exit /b 0");
        s.Line(":ntl_failed");
        s.Line("call :ntl_log \"ERREUR apres l'effacement du disque %NTL_DISK%, voir %NTL_WORK%.\"");
        s.Line("call :ntl_copy_logs");
        s.Line("pause");
        s.Line("exit /b 0");

        s.Line(":ntl_media");
        s.Line("set \"NTL_FOUND=\"");
        foreach (var name in new[] { "swm", "esd", "wim" })
        {
            s.Line("if exist \"%~1\\sources\\install." + name + "\" set \"NTL_FOUND=%~1\\sources\\install." + name + "\"");
        }

        s.Line("if not defined NTL_FOUND goto :eof");
        s.Line("set /a NTL_COUNT+=1");
        s.Line("set \"NTL_SRC=%~1\"");
        s.Line("set \"NTL_IMAGE=%NTL_FOUND%\"");
        s.Line("set \"NTL_SWM=\"");
        s.Line("if /i \"%NTL_FOUND:~-4%\"==\".swm\" set \"NTL_SWM=%~1\\sources\\install*.swm\"");
        s.Line("goto :eof");
        if (AsksByEditionId(settings))
        {
            s.Line(":ntl_match");
            s.Line("for /f \"tokens=2 delims=: \" %%E in ('dism /English /Get-ImageInfo /ImageFile:\"%NTL_IMAGE%\" /Index:%~1 ^| find \"Edition : \"') do for %%K in ("
                + string.Join(' ', SafeIds(settings)) + ") do if /i \"%%E\"==\"%%K\" call :ntl_matched %~1");
            s.Line("goto :eof");
            s.Line(":ntl_matched");
            s.Line("set /a NTL_MATCH+=1");
            s.Line("set NTL_EDITION=/Index:%~1");
            s.Line("goto :eof");
        }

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

    /// <summary>Édition appliquée, contrôlée avant l'effacement ; demandée si le preset n'en choisit pas et que l'image en a plusieurs.</summary>
    private static void AppendImage(NetworkKitScripts.CmdBuilder s, SetupDiskSettings settings)
    {
        const string Info = "dism /Get-ImageInfo /ImageFile:\"%NTL_IMAGE%\"";
        var edition = settings.ImageIndex is { } index ? "/Index:" + ScriptText.Int(index)
            : IsSafeName(settings.ImageName) ? "/Name:\"" + settings.ImageName!.Trim() + "\""
            : null;
        if (edition is not null)
        {
            s.Line("set NTL_EDITION=" + edition);
            s.Line(Info + " %NTL_EDITION% >nul");
            s.Line(Failed + "goto ntl_no_edition");
            return;
        }

        s.Line("set NTL_EDITION=/Index:1");
        s.Line(Info + " /Index:2 >nul");
        s.Line(Failed + "goto ntl_edition_done");
        if (AsksByEditionId(settings))
        {
            s.Line("set /a NTL_MATCH=0");
            s.Line("for /f \"tokens=2 delims=: \" %%N in ('dism /English /Get-ImageInfo /ImageFile:\"%NTL_IMAGE%\" ^| find \"Index : \"') do call :ntl_match %%N");
            s.Line("call :ntl_log \"Edition " + string.Join(" ou ", SafeIds(settings)) + " : %NTL_MATCH% dans l'image\"");
            s.Line("if \"%NTL_MATCH%\"==\"1\" goto ntl_edition_done");
        }

        s.Line(Info);
        s.Line("set \"NTL_CHOICE=\"");
        s.Line("set /p \"NTL_CHOICE=Index de l'edition a installer, Entree pour laisser faire l'installation de Windows : \"");
        s.Line("if not defined NTL_CHOICE goto ntl_no_edition");
        s.Line("for /f \"delims=0123456789\" %%A in (\"%NTL_CHOICE%\") do goto ntl_no_edition");
        s.Line("set NTL_EDITION=/Index:%NTL_CHOICE%");
        s.Line(Info + " %NTL_EDITION% >nul");
        s.Line(Failed + "goto ntl_no_edition");
        s.Line(":ntl_edition_done");
    }

    private static bool AsksByEditionId(SetupDiskSettings settings) => settings.ImageIndex is null && !IsSafeName(settings.ImageName) && SafeIds(settings).Count > 0;

    private static List<string> SafeIds(SetupDiskSettings settings) => settings.EditionIds.Where(IsSafeId).ToList();

    /// <summary>Seul un disque désigné avec certitude est effacé.</summary>
    private static void AppendDisk(NetworkKitScripts.CmdBuilder s, SetupDiskSettings settings)
    {
        const string Disks = "\"%NTL_WORK%\\disks.txt\"";
        s.Line("set \"NTL_DISK=\"");
        s.Line("set \"NTL_KEEP=\"");
        s.Line("X:\\Windows\\System32\\cscript.exe //Nologo //E:vbscript \"%NTL_WORK%\\" + TargetDiskScript.FileName + "\" \"%NTL_WORK%\" \"%NTL_WORK%\\" + DiskpartFileName + "\" %NTL_SRC% "
            + ScriptText.Int(settings.RequiredGb) + " >" + Disks + " 2>&1");
        s.Line("set \"NTL_CODE=%ERRORLEVEL%\"");
        s.Line("type " + Disks);
        s.Line("type " + Disks + " >>\"%NTL_LOG%\"");
        s.Line("if not \"%NTL_CODE%\"==\"" + ScriptText.Int(TargetDiskScript.CodeChosen) + "\" goto ntl_setup");
        s.Line("for /f \"usebackq tokens=1,2 delims==\" %%A in (\"%NTL_WORK%\\disk.txt\") do set \"NTL_%%A=%%B\"");
        s.Line("if not defined NTL_DISK goto ntl_setup");
        s.Line("if not exist \"%NTL_WORK%\\partition.txt\" goto ntl_setup");
        s.Line("call :ntl_log \"Partitionnement du disque %NTL_DISK%\"");
        s.Line("diskpart /s \"%NTL_WORK%\\partition.txt\" >>\"%NTL_LOG%\" 2>&1");
        s.Line(Failed + "goto ntl_failed");
    }

    /// <summary>Le nom passe tel quel dans un script ASCII ; sinon, l'édition est demandée.</summary>
    internal static bool IsSafeName(string? name) => !string.IsNullOrWhiteSpace(name) && name.All(c => c is >= ' ' and <= '~' and not ('"' or '%' or '^' or '!'));

    internal static bool IsSafeId(string id) => id.Length > 0 && id.All(char.IsAsciiLetterOrDigit);

    private static bool IsSafePath(string path) => path.Length > 0 && !path.EndsWith('\\') && path.All(c => c is >= ' ' and <= '~' and not '"');
}
