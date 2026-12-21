using System.Globalization;
using System.Text;
using Ntlike.Core.Planning;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Génère <c>Windows\Setup\Scripts\SetupComplete.cmd</c> : ASCII pur, fins de ligne CRLF. Le fichier exécute d'abord le
/// SetupComplete.cmd d'origine renommé (<see cref="PostSetupPaths.OemSetupCompleteFileName"/>) dans un cmd.exe distinct,
/// puis PostSetup.ps1 avec Windows PowerShell 5.1, journalise chaque code de sortie et se termine toujours par
/// <c>exit /b 0</c> (Windows ignore ce code ; un échec ne doit pas masquer la suite).
/// </summary>
internal static class SetupCompleteCmdGenerator
{
    private const string NewLine = "\r\n";

    public static string Generate(PostSetupModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append(NewLine);
        void Log(string text) => Line(">>\"%NTL_LOG%\" echo [%DATE% %TIME%] " + text);

        Line("@echo off");
        Line("rem " + PostSetupPaths.SetupCompleteMarker);
        Line("rem " + CommentText(EmbeddedHeader()));
        Line("rem Execute par le programme d'installation de Windows (compte SYSTEM) apres l'OOBE ; Windows ignore son code de sortie.");
        Line("rem Preset : " + CommentText(model.PresetName) + " ; generation " + model.BuildStamp + " (UTC).");
        Line("rem 1. SetupComplete.cmd d'origine (renomme " + PostSetupPaths.OemSetupCompleteFileName + "), dans un cmd.exe distinct.");
        Line("rem 2. " + PostSetupPaths.PostSetupScriptName + " (Windows PowerShell 5.1), sortie dans PostSetup.console.log.");
        Line("setlocal EnableExtensions DisableDelayedExpansion");
        Line("set \"NTL_ROOT=" + PayloadConventions.RootCmdExpression + "\"");
        Line("set \"NTL_SCRIPTS=%SystemRoot%\\Setup\\Scripts\"");
        Line("set \"NTL_LOGDIR=" + model.LogDirectory + "\"");
        Line("if not exist \"%NTL_LOGDIR%\\\" mkdir \"%NTL_LOGDIR%\" >nul 2>&1");
        Line("if not exist \"%NTL_LOGDIR%\\\" set \"NTL_LOGDIR=%SystemRoot%\\Temp\"");
        Line("set \"NTL_LOG=%NTL_LOGDIR%\\SetupComplete.log\"");
        Log("Debut de SetupComplete.cmd (NTLike " + model.BuildStamp + ").");
        Line();
        Line("if not exist \"%NTL_SCRIPTS%\\" + PostSetupPaths.OemSetupCompleteFileName + "\" goto ntl_powershell");
        Log("Execution du SetupComplete.cmd d'origine (" + PostSetupPaths.OemSetupCompleteFileName + ").");
        Line("pushd \"%NTL_SCRIPTS%\"");
        Line("\"%SystemRoot%\\System32\\cmd.exe\" /d /c \"\"%NTL_SCRIPTS%\\" + PostSetupPaths.OemSetupCompleteFileName + "\"\" >>\"%NTL_LOG%\" 2>&1");
        Log(PostSetupPaths.OemSetupCompleteFileName + " termine avec le code %ERRORLEVEL%.");
        Line("popd");
        Line();
        Line(":ntl_powershell");
        Line("rem Windows PowerShell 64 bits, y compris si ce fichier est lance par un processus 32 bits (Sysnative).");
        Line("set \"NTL_PS=%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"");
        Line("if exist \"%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\" set \"NTL_PS=%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\"");
        Line("if exist \"%NTL_ROOT%\\Scripts\\" + PostSetupPaths.PostSetupScriptName + "\" goto ntl_run");
        Log(PostSetupPaths.PostSetupScriptName + " absent : rien a executer.");
        Line("goto ntl_end");
        Line();
        Line(":ntl_run");
        Log("Lancement de " + PostSetupPaths.PostSetupScriptName + ".");
        Line("\"%NTL_PS%\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%NTL_ROOT%\\Scripts\\"
            + PostSetupPaths.PostSetupScriptName + "\" >>\"%NTL_LOGDIR%\\PostSetup.console.log\" 2>&1");
        Log(PostSetupPaths.PostSetupScriptName + " termine avec le code %ERRORLEVEL% (0 = succes, 1 = echecs, 2 = arret apres un echec bloquant, 3 = erreur fatale).");
        Line();
        Line(":ntl_end");
        Log("Fin de SetupComplete.cmd.");
        Line("endlocal");
        Line("exit /b 0");
        return sb.ToString();
    }

    /// <summary>
    /// Texte ASCII sûr pour une ligne <c>rem</c> : accents retirés, caractères spéciaux de cmd.exe (<c>% ^ &amp; | &lt; &gt; "</c>
    /// et caractères de contrôle) remplacés par un espace.
    /// </summary>
    internal static string CommentText(string? value)
    {
        var sb = new StringBuilder();
        foreach (var c in PowerShellLiteral.SingleLine(value, 120).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var replacement = c switch
            {
                'œ' => "oe",
                'Œ' => "OE",
                'æ' => "ae",
                'Æ' => "AE",
                'ø' => "o",
                'Ø' => "O",
                'đ' => "d",
                'Đ' => "D",
                'ł' => "l",
                'Ł' => "L",
                'ß' => "ss",
                '…' => "...",
                '«' or '»' or '“' or '”' => "'",
                '’' or '‘' => "'",
                _ => null,
            };
            if (replacement is not null)
            {
                sb.Append(replacement);
                continue;
            }

            var safe = c < 128 && (char.IsAsciiLetterOrDigit(c) || " .,;:_()'/+=-#@[]{}~$*?".Contains(c, StringComparison.Ordinal));
            sb.Append(safe ? c : ' ');
        }

        var text = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "-" : text;
    }

    private static string EmbeddedHeader() => Catalog.EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt");
}
