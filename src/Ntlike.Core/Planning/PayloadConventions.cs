using Ntlike.Core.Utilities;

namespace Ntlike.Core.Planning;

/// <summary>
/// Conventions partagées entre modules pour la charge utile copiée dans l'image et pour les extraits
/// de post-installation (<see cref="PostSetupHook"/>).
/// </summary>
/// <remarks>
/// <para>Arborescence dans l'image (relative à la racine de l'image montée) :</para>
/// <list type="bullet">
/// <item><c>Windows\Setup\Scripts\SetupComplete.cmd</c> : point d'entrée exécuté par le programme d'installation (module Post-installation).</item>
/// <item><c>Windows\Setup\NTLike\Scripts</c> : scripts générés (PostSetup.ps1, FirstLogon.ps1, UserFirstLogon.ps1…).</item>
/// <item><c>Windows\Setup\NTLike\Software</c> : installateurs copiés (un sous-dossier par logiciel).</item>
/// <item><c>Windows\Setup\NTLike\Deploy</c> : fichiers des intégrations de déploiement (agent FOG…).</item>
/// <item><c>Windows\Setup\NTLike\Network</c> : cartes et lecteurs réseau ; ces scripts restent sur le poste.</item>
/// <item><c>Windows\Setup\NTLike\Naming</c> : question du nom de l'ordinateur ; ce script reste sur le poste.</item>
/// <item><c>Windows\Setup\NTLike\Domain</c> : fichiers liés à la jonction au domaine.</item>
/// </list>
/// <para>
/// Contrat des extraits SetupComplete (<see cref="PlanContributions.SetupCompleteHooks"/>), exécutés en SYSTEM par
/// Windows PowerShell 5.1 dans le script principal. Le module Post-installation y définit, avant tout extrait :
/// </para>
/// <list type="bullet">
/// <item><c>$NtlikeRoot</c> : racine de la charge utile sur le poste (<c>$env:SystemRoot\Setup\NTLike</c>).</item>
/// <item><c>$NtlikeLogDir</c> : dossier des journaux (<c>PostSetupOptions.LogDirectory</c>).</item>
/// <item><c>Write-NtlikeLog [-Message] &lt;string&gt; [-Level Info|Warning|Error]</c> : journalisation (fichier + console).</item>
/// <item><c>Wait-NtlikeNetwork [-TimeoutSeconds &lt;int&gt;]</c> : attend une connexion réseau, renvoie <c>$true</c>/<c>$false</c>.</item>
/// <item><c>Invoke-NtlikeProcess -FilePath &lt;string&gt; [-ArgumentList &lt;string&gt;] [-SuccessExitCodes &lt;int[]&gt;] [-TimeoutMinutes &lt;int&gt;]</c> :
/// lance un processus, attend sa fin, renvoie le code de sortie et lève une exception s'il n'est pas dans la liste
/// (par défaut 0, 3010, 1641 ; 3010/1641 demandent un redémarrage).</item>
/// <item><c>Request-NtlikeReboot</c> : demande un redémarrage à la fin de la post-installation.</item>
/// </list>
/// <para>
/// Un extrait signale un échec en levant une exception ; il ne doit pas appeler <c>exit</c>. Les extraits par
/// utilisateur (<see cref="PlanContributions.UserFirstLogonHooks"/>) disposent de <c>$NtlikeRoot</c> et de
/// <c>Write-NtlikeLog</c> (journal dans <c>%LOCALAPPDATA%\NTLike</c>), sans élévation.
/// </para>
/// </remarks>
public static class PayloadConventions
{
    /// <summary>Racine de la charge utile NTLike dans l'image : <c>Windows\Setup\NTLike</c>.</summary>
    public const string RootInImage = @"Windows\Setup\NTLike";

    /// <summary>Dossier des scripts de SetupComplete dans l'image : <c>Windows\Setup\Scripts</c>.</summary>
    public const string SetupScriptsInImage = @"Windows\Setup\Scripts";

    /// <summary>Expression PowerShell de la racine de la charge utile sur le poste déployé.</summary>
    public const string RootPowerShellExpression = "(Join-Path $env:SystemRoot 'Setup\\NTLike')";

    /// <summary>Racine de la charge utile dans un fichier .cmd sur le poste déployé.</summary>
    public const string RootCmdExpression = @"%SystemRoot%\Setup\NTLike";

    /// <summary>Sous-dossier des scripts générés.</summary>
    public const string ScriptsFolder = "Scripts";

    /// <summary>Sous-dossier des installateurs de logiciels.</summary>
    public const string SoftwareFolder = "Software";

    /// <summary>Sous-dossier des fichiers de déploiement (FOG, WDS, kit réseau).</summary>
    public const string DeploymentFolder = "Deploy";

    /// <summary>Sous-dossier des fichiers de jonction au domaine.</summary>
    public const string DomainFolder = "Domain";

    /// <summary>Nom de la variable PowerShell de la racine de la charge utile dans les extraits.</summary>
    public const string RootVariable = "$NtlikeRoot";

    /// <summary>Nom de la variable PowerShell du dossier des journaux dans les extraits.</summary>
    public const string LogDirectoryVariable = "$NtlikeLogDir";

    /// <summary>Fonction de journalisation disponible dans les extraits.</summary>
    public const string LogFunction = "Write-NtlikeLog";

    /// <summary>Fonction d'attente du réseau disponible dans les extraits SetupComplete.</summary>
    public const string WaitNetworkFunction = "Wait-NtlikeNetwork";

    /// <summary>Fonction de lancement de processus disponible dans les extraits SetupComplete.</summary>
    public const string InvokeProcessFunction = "Invoke-NtlikeProcess";

    /// <summary>Fonction de demande de redémarrage disponible dans les extraits SetupComplete.</summary>
    public const string RequestRebootFunction = "Request-NtlikeReboot";

    /// <summary>Chemin, relatif à la racine de l'image, d'un élément de la charge utile (ex. <c>InImage("Deploy", "fog-agent.msi")</c>).</summary>
    public static string InImage(params string[] parts) => WinPath.Combine([RootInImage, .. parts]);
}
