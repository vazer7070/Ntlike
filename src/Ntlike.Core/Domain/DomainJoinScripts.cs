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
/// <param name="NameMode">Mode de nommage du fichier de réponses.</param>
/// <param name="FixedName">Nom fixe (mode <see cref="ComputerNameMode.Fixed"/>).</param>
/// <param name="NamePattern">Modèle de nom (mode <see cref="ComputerNameMode.Pattern"/>).</param>
/// <param name="RetryCount">Nombre de tentatives (découverte du contrôleur et jonction).</param>
/// <param name="RetryDelaySeconds">Délai entre deux tentatives.</param>
/// <param name="NetworkTimeoutSeconds">Attente maximale du réseau.</param>
/// <param name="LocalAdministrators">Comptes du domaine ajoutés aux administrateurs locaux après la jonction.</param>
/// <param name="Reboot">Demande un redémarrage après la jonction.</param>
internal sealed record PostSetupJoinSettings(
    string Domain,
    string Username,
    string Password,
    string? OrganizationalUnit,
    ComputerNameMode NameMode,
    string? FixedName,
    string? NamePattern,
    int RetryCount,
    int RetryDelaySeconds,
    int NetworkTimeoutSeconds,
    IReadOnlyList<string> LocalAdministrators,
    bool Reboot)
{
    /// <summary>N'affiche jamais le mot de passe.</summary>
    public override string ToString() => $"Jonction de {Domain} avec {Username}";
}

/// <summary>
/// Extraits PowerShell 5.1 des jonctions exécutées par la post-installation (SetupComplete, compte SYSTEM). Ils utilisent
/// les fonctions du script principal (<c>Write-NtlikeLog</c>, <c>Wait-NtlikeNetwork</c>, <c>Invoke-NtlikeProcess</c>,
/// <c>Request-NtlikeReboot</c>), signalent un échec en levant une exception et ne journalisent jamais de secret.
/// </summary>
internal static class DomainJoinScripts
{
    /// <summary>SID du groupe local Administrateurs (nom localisé selon la langue).</summary>
    public const string AdministratorsSid = "S-1-5-32-544";

    /// <summary>Extrait de jonction au domaine (contient le mot de passe du compte de jonction).</summary>
    public static string PostSetupJoin(PostSetupJoinSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var q = PowerShellLiteral.Quote;
        var script = new StringBuilder();
        void Line(string text = "") => script.Append(text).Append("\r\n");

        Line("# Jonction au domaine après l'installation (NTLike, module Unattend et domaine).");
        if (settings.NameMode == ComputerNameMode.Pattern)
        {
            foreach (var line in ComputerNamePatternScript.Definition.Split('\n'))
            {
                Line(line.TrimEnd('\r'));
            }
        }

        Line($"$ntlDomainName = {q(settings.Domain)}");
        Line($"$ntlRetryCount = {Int(settings.RetryCount)}");
        Line($"$ntlRetryDelay = {Int(settings.RetryDelaySeconds)}");
        Line("$ntlComputerSystem = Get-CimInstance -ClassName Win32_ComputerSystem");
        Line("if ($ntlComputerSystem.PartOfDomain -and ($ntlComputerSystem.Domain -eq $ntlDomainName)) {");
        Line("    Write-NtlikeLog -Message \"Le poste est déjà membre du domaine $ntlDomainName : jonction ignorée.\"");
        Line("}");
        Line("else {");
        Line($"    if (-not (Wait-NtlikeNetwork -TimeoutSeconds {Int(settings.NetworkTimeoutSeconds)})) {{");
        Line("        Write-NtlikeLog -Message 'Aucune connexion réseau détectée : la jonction est tentée malgré tout.' -Level Warning");
        Line("    }");
        Line();
        Line("    # Découverte d'un contrôleur de domaine : enregistrement DNS SRV, puis nltest.");
        Line("    $ntlDcFound = $false");
        Line("    for ($ntlTry = 1; ($ntlTry -le $ntlRetryCount) -and (-not $ntlDcFound); $ntlTry++) {");
        Line("        try {");
        Line("            $ntlSrv = @(Resolve-DnsName -Name \"_ldap._tcp.dc._msdcs.$ntlDomainName\" -Type SRV -DnsOnly -ErrorAction Stop | Where-Object { $_.Type -eq 'SRV' })");
        Line("            if ($ntlSrv.Count -gt 0) { $ntlDcFound = $true }");
        Line("        }");
        Line("        catch {");
        Line("            $ntlDcFound = $false");
        Line("        }");
        Line("        if (-not $ntlDcFound) {");
        Line("            try {");
        Line("                $null = Invoke-NtlikeProcess -FilePath 'nltest.exe' -ArgumentList \"/dsgetdc:$ntlDomainName\" -SuccessExitCodes @(0)");
        Line("                $ntlDcFound = $true");
        Line("            }");
        Line("            catch {");
        Line("                $ntlDcFound = $false");
        Line("            }");
        Line("        }");
        Line("        if ((-not $ntlDcFound) -and ($ntlTry -lt $ntlRetryCount)) {");
        Line("            Write-NtlikeLog -Message \"Contrôleur de domaine de $ntlDomainName introuvable (tentative $ntlTry sur $ntlRetryCount).\" -Level Warning");
        Line("            Start-Sleep -Seconds $ntlRetryDelay");
        Line("        }");
        Line("    }");
        Line("    if (-not $ntlDcFound) {");
        Line("        Write-NtlikeLog -Message \"Aucun contrôleur de domaine de $ntlDomainName n'a été trouvé : la jonction est tentée malgré tout.\" -Level Warning");
        Line("    }");
        Line();
        Line("    # Nom de l'ordinateur : un renommage en attente (ou le nom voulu) est appliqué par la jonction elle-même.");
        Line("    $ntlActiveName = (Get-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ActiveComputerName' -Name ComputerName).ComputerName");
        Line("    $ntlPendingName = (Get-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ComputerName' -Name ComputerName).ComputerName");
        switch (settings.NameMode)
        {
            case ComputerNameMode.Fixed when !string.IsNullOrWhiteSpace(settings.FixedName):
                Line($"    $ntlDesiredName = {q(settings.FixedName.Trim())}");
                break;

            case ComputerNameMode.Pattern when !string.IsNullOrWhiteSpace(settings.NamePattern):
                Line("    if ($ntlPendingName -ne $ntlActiveName) {");
                Line("        $ntlDesiredName = $ntlPendingName");
                Line("    }");
                Line("    else {");
                Line($"        $ntlDesiredName = {ComputerNamePatternScript.Invocation(settings.NamePattern.Trim())}");
                Line("    }");
                break;

            default:
                Line("    $ntlDesiredName = $ntlPendingName");
                break;
        }

        Line();
        Line("    # Identifiants du compte de jonction (jamais journalisés).");
        Line($"    $ntlJoinUser = {q(settings.Username)}");
        Line($"    $ntlJoinPassword = ConvertTo-SecureString -String {q(settings.Password)} -AsPlainText -Force");
        Line("    $ntlCredential = New-Object -TypeName System.Management.Automation.PSCredential -ArgumentList $ntlJoinUser, $ntlJoinPassword");
        Line("    $ntlJoinParameters = @{ DomainName = $ntlDomainName; Credential = $ntlCredential; Force = $true; ErrorAction = 'Stop' }");
        if (!string.IsNullOrWhiteSpace(settings.OrganizationalUnit))
        {
            Line($"    $ntlJoinParameters['OUPath'] = {q(settings.OrganizationalUnit.Trim())}");
        }

        Line("    if ($ntlDesiredName -and ($ntlDesiredName -ne $ntlActiveName)) {");
        Line("        $ntlJoinParameters['NewName'] = $ntlDesiredName");
        Line("        Write-NtlikeLog -Message \"Le poste est renommé $ntlDesiredName lors de la jonction.\"");
        Line("    }");
        Line();
        Line("    $ntlJoined = $false");
        Line("    $ntlLastError = ''");
        Line("    for ($ntlTry = 1; ($ntlTry -le $ntlRetryCount) -and (-not $ntlJoined); $ntlTry++) {");
        Line("        try {");
        Line("            Add-Computer @ntlJoinParameters");
        Line("            $ntlJoined = $true");
        Line("        }");
        Line("        catch {");
        Line("            $ntlLastError = $_.Exception.Message");
        Line("            Write-NtlikeLog -Message \"Échec de la jonction au domaine $ntlDomainName (tentative $ntlTry sur $ntlRetryCount) : $ntlLastError\" -Level Warning");
        Line("            if ($ntlTry -lt $ntlRetryCount) { Start-Sleep -Seconds $ntlRetryDelay }");
        Line("        }");
        Line("    }");
        Line("    $ntlJoinPassword = $null");
        Line("    $ntlCredential = $null");
        Line("    if (-not $ntlJoined) {");
        Line("        throw \"Jonction au domaine $ntlDomainName impossible après $ntlRetryCount tentatives : $ntlLastError\"");
        Line("    }");
        Line("    Write-NtlikeLog -Message \"Poste joint au domaine $ntlDomainName.\"");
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
    public static string RenameFromPattern(string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var script = new StringBuilder();
        void Line(string text = "") => script.Append(text).Append("\r\n");
        Line("# Nom de l'ordinateur calculé selon le modèle du preset (NTLike, module Unattend et domaine).");
        foreach (var line in ComputerNamePatternScript.Definition.Split('\n'))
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
        Line($"    $ntlDesiredName = {ComputerNamePatternScript.Invocation(pattern.Trim())}");
        Line("    if ($ntlDesiredName -eq $ntlActiveName) {");
        Line("        Write-NtlikeLog -Message \"Le poste porte déjà le nom $ntlDesiredName.\"");
        Line("    }");
        Line("    else {");
        Line("        Rename-Computer -NewName $ntlDesiredName -Force -ErrorAction Stop");
        Line("        Write-NtlikeLog -Message \"Poste renommé $ntlDesiredName (effectif après le redémarrage).\"");
        Line("        Request-NtlikeReboot");
        Line("    }");
        Line("}");
        return script.ToString();
    }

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
        Line("    Add-Computer -WorkgroupName $ntlWorkgroup -Force -ErrorAction Stop");
        Line("    Write-NtlikeLog -Message \"Poste placé dans le groupe de travail $ntlWorkgroup.\"");
        Line("    Request-NtlikeReboot");
        Line("}");
        return script.ToString();
    }

    private static void AppendLocalAdministrators(Action<string> line, IReadOnlyList<string> members, string indent)
    {
        line($"{indent}foreach ($ntlMember in {PowerShellLiteral.Array(members)}) {{");
        line($"{indent}    try {{");
        line($"{indent}        Add-LocalGroupMember -SID '{AdministratorsSid}' -Member $ntlMember -ErrorAction Stop");
        line($"{indent}        Write-NtlikeLog -Message \"$ntlMember ajouté aux administrateurs locaux.\"");
        line($"{indent}    }}");
        line($"{indent}    catch {{");
        line($"{indent}        if ($_.FullyQualifiedErrorId -like 'MemberExists*') {{");
        line($"{indent}            Write-NtlikeLog -Message \"$ntlMember est déjà administrateur local.\"");
        line($"{indent}        }}");
        line($"{indent}        else {{");
        line($"{indent}            Write-NtlikeLog -Message \"Impossible d'ajouter $ntlMember aux administrateurs locaux : $($_.Exception.Message)\" -Level Warning");
        line($"{indent}        }}");
        line($"{indent}    }}");
        line($"{indent}}}");
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}
