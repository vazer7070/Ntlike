using System.Globalization;
using System.Text;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Domain;

/// <summary>Paramètres de l'extrait de jonction après l'installation.</summary>
/// <param name="Domain">Nom DNS du domaine.</param>
/// <param name="Username">Compte de jonction tel qu'il est passé à <c>Add-Computer</c> (<c>DOMAINE\compte</c> ou UPN).</param>
/// <param name="Password">Mot de passe du compte de jonction (secret).</param>
/// <param name="OrganizationalUnit">Unité d'organisation (DN LDAP), facultative.</param>
/// <param name="NameMode">Mode de nommage ; <see cref="ComputerNameMode.Random"/> ne renomme pas le poste.</param>
/// <param name="ComputerName">Nom fixe ou modèle, déjà vérifié ; null : le poste garde son nom (ou le renommage en attente).</param>
/// <param name="RetryCount">Nombre de tentatives (découverte du contrôleur et jonction).</param>
/// <param name="RetryDelaySeconds">Délai entre deux tentatives.</param>
/// <param name="NetworkTimeoutSeconds">Attente maximale du réseau.</param>
/// <param name="LocalAdministrators">Comptes du domaine ajoutés aux administrateurs locaux après la jonction.</param>
/// <param name="Reboot">Demande un redémarrage après la jonction.</param>
/// <param name="NameRule">Règle du modèle de nom (carte de référence, adresses ignorées, repli) ; null = réglages habituels.</param>
/// <param name="CheckAccount">Vérifie d'abord à qui appartient le compte ordinateur de ce nom.</param>
internal sealed record PostSetupJoinSettings(
    string Domain,
    string Username,
    string Password,
    string? OrganizationalUnit,
    ComputerNameMode NameMode,
    string? ComputerName,
    int RetryCount,
    int RetryDelaySeconds,
    int NetworkTimeoutSeconds,
    IReadOnlyList<string> LocalAdministrators,
    bool Reboot,
    ComputerNameRule? NameRule = null,
    bool CheckAccount = false)
{
    /// <summary>Modèle de nom, s'il y en a un.</summary>
    public ComputerNameRule? Pattern => NameMode != ComputerNameMode.Pattern || ComputerName is null
        ? null
        : NameRule ?? new ComputerNameRule(ComputerName, ComputerNameAddress.BuiltInWiredFirst, [], ComputerNameFallback.OtherIdentifier);

    /// <summary>Le nom peut faire attendre la jonction : impossible à calculer, ou déjà pris par un autre poste.</summary>
    public bool ChecksName => CheckAccount || Pattern is { IsStrict: true };

    /// <summary>N'affiche jamais le mot de passe.</summary>
    public override string ToString() => $"Jonction de {Domain} avec {Username}";
}

/// <summary>
/// Extraits PowerShell 5.1 des jonctions exécutées par la post-installation (SetupComplete, compte SYSTEM). Ils utilisent
/// les fonctions du script principal (<c>Write-NtlikeLog</c>, <c>Wait-NtlikeNetwork</c>, <c>Request-NtlikeReboot</c>, <c>Register-NtlikeAdministratorRetry</c>),
/// signalent un échec en levant une exception, ne journalisent jamais de secret et ne lisent jamais le texte (localisé) d'un
/// outil de Windows.
/// </summary>
internal static class DomainJoinScripts
{
    /// <summary>NERR_UserExists (lmerr.h) : un compte du même nom existe ; la jonction est retentée une fois sans création.</summary>
    public const int AccountExistsError = 2224;

    /// <summary>NERR_AccountReuseBlockedByPolicy (0xaac, lmerr.h) : réutilisation du compte ordinateur interdite ; échec définitif.</summary>
    public const int AccountReuseBlockedError = 2732;

    /// <summary>
    /// Conditions documentées de réutilisation d'un compte ordinateur existant (« Failure when you use an existing computer
    /// account to join a domain », Microsoft Learn ; KB5020276).
    /// </summary>
    public const string AccountReuseExplanation =
        "Un compte ordinateur de ce nom existe déjà dans le domaine et la stratégie de sécurité interdit de le réutiliser (erreur 2732, 0xaac). "
        + "Windows ne le permet que si le compte de jonction a lui-même créé ce compte, si celui-ci a été créé par un membre des groupes "
        + "Admins du domaine, Administrateurs de l'entreprise ou Administrateurs, ou si son propriétaire figure dans la stratégie de groupe "
        + "« Domain controller: Allow computer account re-use during domain join » (mises à jour du 14 mars 2023 ou ultérieures sur les postes "
        + "et les contrôleurs de domaine). Être propriétaire du compte ne suffit pas. Solutions : joindre avec le compte qui l'a créé, "
        + "supprimer l'ancien compte s'il ne sert plus, donner un autre nom au poste ou configurer cette stratégie.";

    /// <summary>
    /// Erreurs qu'une nouvelle tentative ne peut pas corriger (codes Win32 et NetSetup), avec leur explication. Insister avec un
    /// mot de passe refusé verrouillerait en outre le compte de jonction.
    /// </summary>
    internal static IReadOnlyList<(int Code, string Explanation)> FinalJoinErrors { get; } =
    [
        (AccountReuseBlockedError, AccountReuseExplanation),
        (1326, "Nom d'utilisateur ou mot de passe du compte de jonction incorrect."),
        (1330, "Le mot de passe du compte de jonction a expiré."),
        (1331, "Le compte de jonction est désactivé."),
        (1907, "Le mot de passe du compte de jonction doit être changé avant sa première utilisation."),
        (1909, "Le compte de jonction est verrouillé."),
        (8557, "Le compte de jonction a atteint le nombre de comptes ordinateurs qu'il peut créer (10 par défaut) ou n'a pas le droit "
            + "d'ajouter des stations de travail au domaine : déléguez-lui la création de comptes ordinateurs dans l'unité d'organisation."),
    ];

    /// <summary>
    /// Fonctions de la jonction, sans dépendance à la langue de Windows : contrôleurs de domaine (DNS SRV), test d'un port TCP et
    /// code d'erreur d'<c>Add-Computer</c>. La cmdlet ne donne que le texte du code (<c>Win32Exception</c>) : il est comparé à
    /// celui que le même processus produit pour les codes connus ; à défaut, <c>netsetup.log</c> (jamais traduit) donne le code de
    /// la dernière jonction.
    /// </summary>
    internal const string JoinFunctions = """
        function Get-NtlikeDomainController {
            # Noms DNS des contrôleurs du domaine (enregistrements SRV), par priorité ; rien si le DNS ne les connaît pas.
            param([string]$DomainName)
            try {
                Resolve-DnsName -Name "_ldap._tcp.dc._msdcs.$DomainName" -Type SRV -DnsOnly -ErrorAction Stop |
                    Where-Object { $_.Type -eq 'SRV' } | Sort-Object -Property Priority |
                    ForEach-Object { ([string]$_.NameTarget).TrimEnd('.') } | Where-Object { $_ }
            }
            catch { }
        }
        function Test-NtlikeTcpPort {
            # Vrai si l'une des adresses du serveur accepte une connexion TCP sur ce port.
            param([string]$HostName, [int]$Port, [int]$TimeoutMilliseconds = 3000)
            try { $addresses = @([System.Net.Dns]::GetHostAddresses($HostName)) } catch { return $false }
            foreach ($address in $addresses) {
                $client = New-Object -TypeName System.Net.Sockets.TcpClient -ArgumentList $address.AddressFamily
                try {
                    $attempt = $client.BeginConnect($address, $Port, $null, $null)
                    if ($attempt.AsyncWaitHandle.WaitOne($TimeoutMilliseconds, $false)) {
                        $client.EndConnect($attempt)
                        return $true
                    }
                }
                catch { }
                finally { $client.Close() }
            }
            return $false
        }
        function Get-NtlikeJoinErrorCode {
            # Code d'erreur de la dernière jonction, 0 s'il est inconnu.
            param([string]$Message, [int[]]$KnownCodes, [string]$LogPath, [long]$LogOffset)
            foreach ($code in $KnownCodes) {
                $text = (New-Object -TypeName System.ComponentModel.Win32Exception -ArgumentList $code).Message
                if ($text -and $Message.Contains($text)) { return $code }
            }
            $status = 0
            try {
                $stream = New-Object -TypeName System.IO.FileStream -ArgumentList $LogPath, ([System.IO.FileMode]::Open), ([System.IO.FileAccess]::Read), ([System.IO.FileShare]::ReadWrite)
                try {
                    if ($LogOffset -le $stream.Length) { $null = $stream.Seek($LogOffset, [System.IO.SeekOrigin]::Begin) }
                    $reader = New-Object -TypeName System.IO.StreamReader -ArgumentList $stream
                    foreach ($line in [regex]::Matches($reader.ReadToEnd(), 'NetpDoDomainJoin: status: 0x([0-9a-fA-F]+)')) {
                        $status = [System.Convert]::ToInt32($line.Groups[1].Value, 16)
                    }
                }
                finally { $stream.Dispose() }
            }
            catch { $status = 0 }
            return $status
        }
        """;

    /// <summary>
    /// Extrait de jonction au domaine (contient le mot de passe du compte de jonction). Le poste est d'abord renommé, puis joint
    /// sous ce nom (<c>JoinWithNewName</c>, exemple 10 de la documentation d'<c>Add-Computer</c>) : le compte ordinateur est créé ou
    /// réutilisé directement sous son nom définitif, avec un seul redémarrage. <c>Add-Computer -NewName</c> joindrait sous le nom
    /// provisoire puis renommerait le compte, ce qui échoue si l'ancien compte du poste existe encore.
    /// </summary>
    public static string PostSetupJoin(PostSetupJoinSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var q = PowerShellLiteral.Quote;
        var script = new StringBuilder();
        void Line(string text = "") => script.Append(text).Append("\r\n");
        void Block(string text, string indent = "")
        {
            foreach (var line in text.Split('\n'))
            {
                var content = line.TrimEnd('\r');
                Line(content.Length == 0 ? content : indent + content);
            }
        }

        var namePattern = settings.Pattern;
        var fixedName = settings.NameMode == ComputerNameMode.Fixed ? settings.ComputerName : null;
        Line("# Jonction au domaine après l'installation (NTLike, module Unattend et domaine).");
        Line("$ntlSelf = [string]$MyInvocation.MyCommand.ScriptBlock");
        Block(DomainJoinWait.Functions);
        if (namePattern is not null || settings.CheckAccount)
        {
            Block(ComputerNamePatternScript.Definition);
        }

        var isAsked = settings.NameMode == ComputerNameMode.Prompt;
        if (isAsked)
        {
            Block(ComputerNamePrompt.AnswerFunction);
        }

        Block(JoinFunctions);
        if (settings.CheckAccount)
        {
            Block(DomainAccountGuard.Functions);
        }
        Line();
        Line($"$ntlDomainName = {q(settings.Domain)}");
        Line($"$ntlRetryCount = {Int(settings.RetryCount)}");
        Line($"$ntlRetryDelay = {Int(settings.RetryDelaySeconds)}");
        Line("$ntlComputerSystem = Get-CimInstance -ClassName Win32_ComputerSystem");
        Line("# Joint à la main pendant l'attente, même à un autre domaine : rien à reprendre.");
        Line("if ($ntlComputerSystem.PartOfDomain -and ($NtlikeWaiting -or ($ntlComputerSystem.Domain -eq $ntlDomainName))) {");
        Line("    Write-NtlikeLog -Message \"Le poste est déjà membre du domaine $($ntlComputerSystem.Domain) : jonction ignorée.\"");
        Line("    Complete-NtlikeWait");
        Line("}");
        Line("else {");
        Line($"    if (-not (Wait-NtlikeNetwork -TimeoutSeconds {Int(settings.NetworkTimeoutSeconds)})) {{");
        Line("        Write-NtlikeLog -Message 'Aucune connexion réseau détectée : la jonction est tentée malgré tout.' -Level Warning");
        Line("    }");
        Line();
        Block(DiscoveryBlock, "    ");
        if (fixedName is not null || namePattern is not null || isAsked)
        {
            Line();
            Line("    # Nom de l'ordinateur : fixé avant la jonction, qui le reprend (JoinWithNewName) ; un seul redémarrage.");
            Line("    $ntlActiveName = (Get-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ActiveComputerName' -Name ComputerName).ComputerName");
            Line("    $ntlPendingName = (Get-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ComputerName' -Name ComputerName).ComputerName");
            if (fixedName is not null)
            {
                Line($"    $ntlDesiredName = {q(fixedName)}");
            }
            else if (isAsked)
            {
                Line("    $ntlDesiredName = (Get-NtlikeAskedName -Root $NtlikeRoot).Name");
                Line("    if (-not $ntlDesiredName) { $ntlDesiredName = $ntlPendingName }");
            }
            else
            {
                // Déjà choisi au début de la post-installation (RenameFromPattern) ou avant l'attente (JoinBlock) : un modèle aléatoire
                // donnerait un autre nom.
                Line($"    $ntlNamed = @($script:NtlikeSteps | Where-Object {{ ($_.Name -like {q("*" + DomainPlanner.ComputerNameLabel)}) -and ($_.Status -eq 'Succeeded') }}).Count -gt 0");
                Line("    if ($ntlNameKept -or $ntlNamed -or ($ntlPendingName -ne $ntlActiveName)) {");
                Line("        $ntlDesiredName = $ntlPendingName");
                Line("    }");
                Line("    else {");
                Line($"        $ntlDesiredName = {ComputerNamePatternScript.Invocation(namePattern!)}");
                Line("    }");
            }

            if (settings.ChecksName)
            {
                Block(
                    namePattern switch
                    {
                        { TakesNameOfFog: true } => DomainJoinWait.RandomNameBlock,
                        { IsStrict: true } => DomainJoinWait.StrictNameBlock,
                        _ => DomainJoinWait.OtherNameBlock,
                    },
                    "    ");
            }
        }

        if (settings.ChecksName)
        {
            if (settings.CheckAccount)
            {
                Line();
                Line($"    $ntlJoinUser = {q(settings.Username)}");
                Line($"    $ntlDirectoryPassword = {q(settings.Password)}");
                Block(DomainAccountGuard.Block, "    ");
            }

            Block(DomainJoinWait.WaitBlock, "    ");
        }

        if (fixedName is not null || namePattern is not null || isAsked)
        {
            Block(RenameBlock, "    ");
        }

        Line();
        Line("    # Identifiants du compte de jonction (jamais journalisés).");
        Line($"    $ntlJoinUser = {q(settings.Username)}");
        Line("    $ntlJoinSecret = New-Object System.Net.NetworkCredential");
        Line($"    $ntlJoinSecret.Password = {q(settings.Password)}");
        Line("    $ntlJoinPassword = $ntlJoinSecret.SecurePassword");
        Line("    $ntlCredential = New-Object -TypeName System.Management.Automation.PSCredential -ArgumentList $ntlJoinUser, $ntlJoinPassword");
        Line("    $ntlJoinParameters = @{ DomainName = $ntlDomainName; Credential = $ntlCredential; Options = @('JoinWithNewName', 'AccountCreate'); Force = $true; ErrorAction = 'Stop' }");
        if (!string.IsNullOrWhiteSpace(settings.OrganizationalUnit))
        {
            Line($"    $ntlJoinParameters['OUPath'] = {q(settings.OrganizationalUnit.Trim())}");
        }

        Line();
        Line("    # Erreurs qu'une nouvelle tentative ne corrige pas : explication, puis arrêt.");
        Line("    $ntlFinalErrors = @{}");
        foreach (var (code, explanation) in FinalJoinErrors)
        {
            Line($"    $ntlFinalErrors[{Int(code)}] = {q(explanation)}");
        }

        Block(JoinBlock, "    ");
        if (settings.CheckAccount)
        {
            Block(DomainAccountGuard.MarkBlock, "    ");
        }

        Line("    Complete-NtlikeWait");
        if (settings.LocalAdministrators.Count > 0)
        {
            Line();
            AppendLocalAdministrators(Line, settings.LocalAdministrators, "    ");
        }

        if (settings.Reboot)
        {
            Line("    Request-NtlikeReboot");
        }

        Line("}");
        return script.ToString();
    }

    /// <summary>
    /// Attente des enregistrements SRV du domaine, puis test des ports LDAP et SMB d'un contrôleur (pour le journal : la
    /// jonction, qui choisit elle-même son contrôleur, est tentée dans tous les cas).
    /// </summary>
    private const string DiscoveryBlock = """
        # Contrôleurs de domaine : enregistrements DNS SRV, puis ports TCP 389 (LDAP) et 445 (SMB).
        $ntlControllers = @()
        $ntlReachable = ''
        for ($ntlTry = 1; ($ntlTry -le $ntlRetryCount) -and ($ntlControllers.Count -eq 0); $ntlTry++) {
            $ntlControllers = @(Get-NtlikeDomainController -DomainName $ntlDomainName)
            if (($ntlControllers.Count -eq 0) -and ($ntlTry -lt $ntlRetryCount)) {
                Write-NtlikeLog -Message "Contrôleur de domaine de $ntlDomainName introuvable dans le DNS (tentative $ntlTry sur $ntlRetryCount)." -Level Warning
                Start-Sleep -Seconds $ntlRetryDelay
            }
        }
        if ($ntlControllers.Count -eq 0) {
            Write-NtlikeLog -Message "Aucun contrôleur de domaine de $ntlDomainName n'a été trouvé dans le DNS : la jonction est tentée malgré tout." -Level Warning
        }
        else {
            $ntlReachable = $ntlControllers | Select-Object -First 10 |
                Where-Object { (Test-NtlikeTcpPort -HostName $_ -Port 389) -and (Test-NtlikeTcpPort -HostName $_ -Port 445) } | Select-Object -First 1
            if ($ntlReachable) {
                Write-NtlikeLog -Message "Contrôleur de domaine joignable : $ntlReachable."
            }
            else {
                Write-NtlikeLog -Message "Aucun contrôleur de domaine testé ne répond sur les ports TCP 389 et 445 : la jonction est tentée malgré tout." -Level Warning
            }
        }
        """;

    private const string RenameBlock = """
        if ($ntlDesiredName -eq $ntlPendingName) {
            Write-NtlikeLog -Message "Nom de l'ordinateur : $ntlPendingName."
        }
        elseif ($ntlComputerSystem.PartOfDomain) {
            Write-NtlikeLog -Message "Le poste est membre du domaine $($ntlComputerSystem.Domain) : il n'est pas renommé $ntlDesiredName avant la jonction." -Level Warning
        }
        else {
            try {
                Rename-Computer -NewName $ntlDesiredName -Force -ErrorAction Stop
            }
            catch {
                Write-NtlikeLog -Message "Le poste ne peut pas être renommé $ntlDesiredName : il n'est pas joint au domaine sous un autre nom. $($_.Exception.Message)" -Level Error
                throw
            }
            Write-NtlikeLog -Message "Nom de l'ordinateur : $ntlDesiredName (repris par la jonction, effectif après le redémarrage)."
        }
        """;

    /// <summary>
    /// Jonction avec nouvelles tentatives : arrêt immédiat sur une erreur définitive ; compte existant (2224) : une tentative
    /// supplémentaire sans création de compte ni unité d'organisation (le compte reste où il est), comme les clients FOG. Une erreur qui
    /// n'est ni un refus du domaine ni un accès refusé (5) laisse la jonction en attente (<see cref="DomainJoinWait"/>), sous le même nom.
    /// </summary>
    private const string JoinBlock = """
        $ntlAutoLogon = Get-NtlikeAutoLogon
        $ntlJoinLog = Join-Path $env:SystemRoot 'debug\netsetup.log'
        $ntlJoined = $false
        $ntlStop = $false
        $ntlReuse = $false
        $ntlLastError = ''
        for ($ntlTry = 1; ($ntlTry -le $ntlRetryCount) -and (-not $ntlJoined) -and (-not $ntlStop); $ntlTry++) {
            $ntlJoinLogOffset = 0
            if (Test-Path -LiteralPath $ntlJoinLog -PathType Leaf) { $ntlJoinLogOffset = (Get-Item -LiteralPath $ntlJoinLog -Force).Length }
            try {
                Add-Computer @ntlJoinParameters
                $ntlJoined = $true
            }
            catch {
                $ntlLastError = $_.Exception.Message
                $ntlLastCode = Get-NtlikeJoinErrorCode -Message $ntlLastError -KnownCodes (@($ntlFinalErrors.Keys) + 2224 + 1355 + 5) -LogPath $ntlJoinLog -LogOffset $ntlJoinLogOffset
                Write-NtlikeLog -Message "Échec de la jonction au domaine $ntlDomainName (tentative $ntlTry sur $ntlRetryCount, code $ntlLastCode) : $ntlLastError" -Level Warning
                if ($ntlFinalErrors.ContainsKey($ntlLastCode)) {
                    Write-NtlikeLog -Message $ntlFinalErrors[$ntlLastCode] -Level Error
                    $ntlStop = $true
                }
                elseif (($ntlLastCode -eq 2224) -and (-not $ntlReuse)) {
                    Write-NtlikeLog -Message 'Un compte ordinateur de ce nom existe déjà : nouvelle tentative avec ce compte, sans création ni changement d''unité d''organisation.' -Level Warning
                    $ntlReuse = $true
                    $ntlJoinParameters['Options'] = 'JoinWithNewName'
                    $ntlJoinParameters.Remove('OUPath')
                    $ntlTry--
                }
                elseif ($ntlTry -lt $ntlRetryCount) { Start-Sleep -Seconds $ntlRetryDelay }
            }
        }
        $ntlJoinParameters = $null
        $ntlJoinPassword = $null
        $ntlCredential = $null
        if (-not $ntlJoined) {
            if ((-not $ntlStop) -and ($ntlLastCode -ne 5)) {
                $ntlWait = 'aucun contrôleur de domaine joignable'
                if ($ntlReachable) { $ntlWait = 'erreur de Windows' }
                if ($ntlLastCode) { $ntlWait += " (code $ntlLastCode)" }
                Write-NtlikeLog -Message "Jonction au domaine $ntlDomainName en attente : $ntlWait." -Level Error
                Register-NtlikeWait -Name 'DomainJoin' -Body ('$ntlNameKept = $true' + "`r`n" + $ntlSelf)
                if ($NtlikeWaiting -or (Test-Path -LiteralPath (Join-Path $NtlikeRoot 'State\Waiting\DomainJoin.ps1'))) {
                    Set-NtlikeStepStatus -Status Deferred -Message $ntlWait
                    return
                }
            }
            Complete-NtlikeWait
            Write-NtlikeLog -Message "Le poste n'est pas joint au domaine $ntlDomainName ; détails de Windows : $ntlJoinLog." -Level Error
            throw "Jonction au domaine $ntlDomainName impossible : $ntlLastError"
        }
        Write-NtlikeLog -Message "Poste joint au domaine $ntlDomainName."
        Restore-NtlikeAutoLogon -Previous $ntlAutoLogon
        $ntlAutoLogon = $null
        """;

    /// <summary>Extrait d'ajout de comptes du domaine aux administrateurs locaux (poste déjà joint).</summary>
    public static string LocalAdministrators(IReadOnlyList<string> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var script = new StringBuilder();
        void Line(string text = "") => script.Append(text).Append("\r\n");
        Line("# Administrateurs locaux issus du domaine (NTLike, module Unattend et domaine).");
        Line("if (-not (Get-CimInstance -ClassName Win32_ComputerSystem).PartOfDomain) {");
        Line("    throw 'Le poste n''est pas membre d''un domaine : les administrateurs locaux du domaine ne peuvent pas être ajoutés.'");
        Line("}");
        AppendLocalAdministrators(Line, members, string.Empty);
        return script.ToString();
    }

    /// <summary>
    /// Extrait de renommage selon le modèle de nom (<see cref="ComputerNamePatternScript"/>) d'un poste hors domaine ; un
    /// renommage déjà en attente est conservé et un membre d'un domaine n'est pas renommé (identifiants du domaine requis).
    /// </summary>
    /// <param name="pattern">Modèle de nom.</param>
    /// <param name="reboot">Demande un redémarrage ; faux si la jonction au domaine s'en charge.</param>
    public static string RenameFromPattern(string pattern, bool reboot = true) =>
        RenameFromPattern(new ComputerNameRule(pattern, ComputerNameAddress.BuiltInWiredFirst, [], ComputerNameFallback.OtherIdentifier), reboot);

    /// <inheritdoc cref="RenameFromPattern(string, bool)"/>
    /// <param name="rule">Modèle, carte de référence et repli.</param>
    /// <param name="reboot">Demande un redémarrage ; faux si la jonction au domaine s'en charge.</param>
    public static string RenameFromPattern(ComputerNameRule rule, bool reboot)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentException.ThrowIfNullOrWhiteSpace(rule.Pattern);
        var script = new StringBuilder();
        void Line(string text = "") => script.Append(text).Append("\r\n");
        Line("# Nom de l'ordinateur calculé selon le modèle du preset (NTLike, module Unattend et domaine).");
        // Avec une jonction, c'est elle qui attend et qui renomme.
        var waits = rule.IsStrict && reboot;
        if (waits)
        {
            Line("$ntlSelf = [string]$MyInvocation.MyCommand.ScriptBlock");
        }

        foreach (var line in ((waits ? DomainJoinWait.Functions + "\n" : string.Empty) + ComputerNamePatternScript.Definition).Split('\n'))
        {
            Line(line.TrimEnd('\r'));
        }

        Line("$ntlComputerSystem = Get-CimInstance -ClassName Win32_ComputerSystem");
        Line("$ntlActiveName = (Get-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ActiveComputerName' -Name ComputerName).ComputerName");
        Line("$ntlPendingName = (Get-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ComputerName' -Name ComputerName).ComputerName");
        Line("if ($ntlComputerSystem.PartOfDomain) {");
        Line("    Write-NtlikeLog -Message \"Le poste est membre du domaine $($ntlComputerSystem.Domain) : il n'est pas renommé selon le modèle.\" -Level Warning");
        Line("}");
        Line("elseif ($ntlPendingName -ne $ntlActiveName) {");
        Line("    Write-NtlikeLog -Message \"Un renommage en $ntlPendingName est déjà en attente : le modèle de nom n'est pas appliqué.\"");
        Line("}");
        Line("else {");
        Line($"    $ntlDesiredName = {ComputerNamePatternScript.Invocation(rule with { Pattern = rule.Pattern.Trim() })}");
        if (rule.IsStrict)
        {
            Line("    if (-not $ntlDesiredName) {");
            Line("        Write-NtlikeLog -Message \"L'ordinateur garde le nom $ntlActiveName.\" -Level Warning");
            if (waits)
            {
                Line($"        Register-NtlikeWait -Name '{DomainJoinWait.RenameTask}' -Body $ntlSelf");
            }

            Line("        Set-NtlikeStepStatus -Status Deferred -Message 'aucun identifiant ne donne le nom de l''ordinateur'");
            Line("        return");
            Line("    }");
        }

        Line("    if ($ntlDesiredName -eq $ntlActiveName) {");
        Line("        Write-NtlikeLog -Message \"Le poste porte déjà le nom $ntlDesiredName.\"");
        Line("    }");
        Line("    else {");
        Line("        Rename-Computer -NewName $ntlDesiredName -Force -ErrorAction Stop");
        Line("        Write-NtlikeLog -Message \"Poste renommé $ntlDesiredName (effectif après le redémarrage).\"");
        if (reboot)
        {
            Line("        Request-NtlikeReboot");
        }

        Line("    }");
        if (waits)
        {
            Line("    Complete-NtlikeWait");
        }

        Line("}");
        return script.ToString();
    }

    /// <summary>
    /// Extrait qui compare le nom de l'ordinateur au nom saisi pendant l'installation (<see cref="ComputerNamePrompt"/>), et le renomme s'il
    /// est différent. Une question qui n'a pas pu être posée est un échec de l'étape ; un membre d'un domaine n'est pas renommé.
    /// </summary>
    /// <param name="reboot">Demande un redémarrage ; faux si la jonction au domaine s'en charge.</param>
    /// <param name="joinsDuringSetup">
    /// Windows a joint le domaine pendant l'installation, avec un compte créé d'avance : un autre nom que celui saisi est un échec de l'étape.
    /// </param>
    public static string RenameFromAnswer(bool reboot, bool joinsDuringSetup = false)
    {
        var script = new StringBuilder("# Nom de l'ordinateur saisi pendant l'installation (NTLike, module Unattend et domaine).\n")
            .Append(ComputerNamePrompt.AnswerFunction).Append('\n').Append(AnswerBlock).Append('\n');
        if (joinsDuringSetup)
        {
            script.Replace(KeptName, OtherName);
        }

        return PostSetup.PowerShellLiteral.NormalizeNewLines(reboot ? script.ToString() : script.Replace("    Request-NtlikeReboot\n", string.Empty).ToString());
    }

    private const string KeptName = """
        Write-NtlikeLog -Message "L'ordinateur est membre du domaine $($ntlComputerSystem.Domain) : il n'est pas renommé $($ntlAsked.Name)." -Level Warning
        """;

    private const string OtherName = """
        throw "l'ordinateur est membre du domaine $($ntlComputerSystem.Domain) sous le nom $ntlActiveName : il n'est pas renommé $($ntlAsked.Name)"
        """;

    private const string AnswerBlock = $$"""
        $ntlAsked = Get-NtlikeAskedName -Root $NtlikeRoot
        $ntlComputerSystem = Get-CimInstance -ClassName Win32_ComputerSystem
        $ntlActiveName = (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName' -Name ComputerName).ComputerName
        $ntlPendingName = (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName' -Name ComputerName).ComputerName
        if ($ntlAsked.Error) {
            throw ('nom non demandé, {0} gardé : {1}' -f $ntlActiveName, $ntlAsked.Error)
        }
        elseif (-not $ntlAsked.Name) {
            Write-NtlikeLog -Message "Le nom n'a pas été demandé pendant l'installation : l'ordinateur garde le nom $ntlActiveName." -Level Warning
        }
        elseif ($ntlAsked.Name -eq $ntlActiveName) {
            Write-NtlikeLog -Message "L'ordinateur porte le nom saisi : $ntlActiveName."
        }
        elseif ($ntlComputerSystem.PartOfDomain) {
            {{KeptName}}
        }
        else {
            if ($ntlAsked.Name -ne $ntlPendingName) { Rename-Computer -NewName $ntlAsked.Name -Force -ErrorAction Stop }
            Write-NtlikeLog -Message "Ordinateur renommé $($ntlAsked.Name) (effectif après le redémarrage)."
            Request-NtlikeReboot
        }
        """;

    /// <summary>Extrait de changement de groupe de travail (redémarrage nécessaire).</summary>
    public static string Workgroup(string workgroup)
    {
        ArgumentNullException.ThrowIfNull(workgroup);
        var script = new StringBuilder();
        void Line(string text = "") => script.Append(text).Append("\r\n");
        Line("# Groupe de travail (NTLike, module Unattend et domaine).");
        Line($"$ntlWorkgroup = {PowerShellLiteral.Quote(workgroup)}");
        Line("$ntlComputerSystem = Get-CimInstance -ClassName Win32_ComputerSystem");
        Line("if ($ntlComputerSystem.PartOfDomain) {");
        Line("    Write-NtlikeLog -Message 'Le poste est membre d''un domaine : le groupe de travail n''est pas modifié.' -Level Warning");
        Line("}");
        Line("elseif ($ntlComputerSystem.Workgroup -ne $ntlWorkgroup) {");
        Line("    $ntlAutoLogon = Get-NtlikeAutoLogon");
        Line("    Add-Computer -WorkgroupName $ntlWorkgroup -Force -ErrorAction Stop");
        Line("    Restore-NtlikeAutoLogon -Previous $ntlAutoLogon");
        Line("    Write-NtlikeLog -Message \"Poste placé dans le groupe de travail $ntlWorkgroup.\"");
        Line("    Request-NtlikeReboot");
        Line("}");
        return script.ToString();
    }

    /// <summary>
    /// Ajoute les membres ; ceux que le domaine ne résout pas encore (jonction pas encore suivie du redémarrage, réseau absent)
    /// sont confiés à une tâche du prochain démarrage (<c>Register-NtlikeAdministratorRetry</c>, Maintenance.ps1).
    /// </summary>
    private static void AppendLocalAdministrators(Action<string> line, IReadOnlyList<string> members, string indent)
    {
        line($"{indent}$ntlMissing = @()");
        line($"{indent}foreach ($ntlMember in {PowerShellLiteral.Array(members)}) {{");
        line($"{indent}    try {{");
        line($"{indent}        if (Add-NtlikeAdministrator -Member $ntlMember) {{ Write-NtlikeLog -Message \"$ntlMember ajouté aux administrateurs locaux.\" }}");
        line($"{indent}        else {{ Write-NtlikeLog -Message \"$ntlMember est déjà administrateur local.\" }}");
        line($"{indent}    }}");
        line($"{indent}    catch {{");
        line($"{indent}        $ntlMissing += $ntlMember");
        line($"{indent}        Write-NtlikeLog -Message \"Impossible d'ajouter $ntlMember aux administrateurs locaux : $($_.Exception.Message)\" -Level Warning");
        line($"{indent}    }}");
        line($"{indent}}}");
        line($"{indent}if ($ntlMissing.Count -gt 0) {{");
        line($"{indent}    Register-NtlikeAdministratorRetry -Members $ntlMissing");
        line($"{indent}}}");
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}
