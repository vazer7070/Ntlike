using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>
/// Installation du client FOG dans l'image d'installation : copie du MSI (et du certificat de l'autorité de FOG) dans la
/// charge utile <c>Windows\Setup\NTLike\Deploy\FOG</c>, puis extrait de post-installation (SetupComplete, SYSTEM) qui
/// lance <c>msiexec</c> avec les propriétés documentées du client choisi.
/// </summary>
internal static class FogClientPlanner
{
    /// <summary>Sous-dossier de la charge utile de déploiement réservé au client FOG.</summary>
    public const string PayloadFolder = "FOG";

    /// <summary>Service de l'agent FOG.</summary>
    public const string AgentServiceName = "fog-agent";

    /// <summary>Service du client historique.</summary>
    public const string LegacyServiceName = "FOGService";

    /// <summary>Ordre de l'extrait lorsque le client est installé à la toute fin de la post-installation.</summary>
    public const int DelayedHookOrder = 900;

    /// <summary>Ordre de l'extrait lorsque le client est installé avant les logiciels.</summary>
    public const int EarlyHookOrder = 100;

    /// <summary>Étapes et extrait de post-installation pour l'édition courante (cible Install uniquement).</summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        var target = context.Target;
        var fog = context.Preset.Deployment.Fog;
        if (!fog.Enabled || !fog.InstallClient || target is null || target.Kind != ImageTargetKind.Install)
        {
            return [];
        }

        var setup = Prepare(context, fog);
        if (setup is null)
        {
            return [];
        }

        context.Contributions.SetupCompleteHooks.Add(setup.Hook);
        return setup.Steps;
    }

    private sealed record ClientSetup(IReadOnlyList<PlanStep> Steps, PostSetupHook Hook);

    private static ClientSetup? Prepare(PlanContext context, FogOptions fog)
    {
        var target = context.RequireTarget();
        var failed = false;
        void Error(string code, string message, string path)
        {
            failed = true;
            DeploymentSupport.IssueOnce(context, IssueSeverity.Error, code, message, path);
        }

        void Warning(string code, string message, string path) => DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, code, message, path);
        void Info(string code, string message, string path) => DeploymentSupport.IssueOnce(context, IssueSeverity.Info, code, message, path);

        // Adresse que le client contacte.
        var overrideHost = string.IsNullOrWhiteSpace(fog.ClientServerAddress) ? null : fog.ClientServerAddress.Trim();
        if (overrideHost is not null && (overrideHost.Contains("://", StringComparison.Ordinal) || overrideHost.Any(c => c is '/' or '\\' or '"' || char.IsWhiteSpace(c))))
        {
            Error("NTL-FOG-002", $"Adresse du serveur pour le client FOG invalide : « {overrideHost} » (nom d'hôte ou adresse IP attendu, sans schéma ni chemin).", "Deployment.Fog.ClientServerAddress");
            return null;
        }

        if (!FogServerAddress.TryParse(fog.ServerUrl, out var server, overrideHost))
        {
            Error("NTL-FOG-001", $"URL du serveur FOG invalide : « {fog.ServerUrl} ».", "Deployment.Fog.ServerUrl");
            return null;
        }

        var useHttps = server.IsHttps || fog.ClientHttps;
        if (!useHttps)
        {
            Warning("NTL-FOG-014", "Le client FOG communiquera en HTTP (non chiffré) : préférez https:// pour ServerUrl ou activez ClientHttps.", "Deployment.Fog.ServerUrl");
        }

        // Source du MSI.
        string? localMsi = null;
        string? downloadUrl = null;
        if (!string.IsNullOrWhiteSpace(fog.ClientMsiPath))
        {
            localMsi = WinPath.Normalize(context.ExpandTokens(fog.ClientMsiPath.Trim()));
            if (!string.Equals(WinPath.GetExtension(localMsi), ".msi", StringComparison.OrdinalIgnoreCase))
            {
                Error("NTL-FOG-004", $"Le client FOG doit être un paquet .msi : {localMsi}.", "Deployment.Fog.ClientMsiPath");
            }
            else if (context.Inputs.IsAvailable && !context.Inputs.FileExists(localMsi))
            {
                Error("NTL-FOG-004", $"MSI du client FOG introuvable : {localMsi}.", "Deployment.Fog.ClientMsiPath");
            }
        }
        else if (!string.IsNullOrWhiteSpace(fog.ClientDownloadUrl))
        {
            downloadUrl = fog.ClientDownloadUrl.Trim();
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                Error("NTL-FOG-005", $"URL de téléchargement du client FOG invalide : « {downloadUrl} ».", "Deployment.Fog.ClientDownloadUrl");
            }
            else if (uri.Scheme == Uri.UriSchemeHttp && string.IsNullOrWhiteSpace(fog.ClientMsiSha256))
            {
                Error("NTL-FOG-005", "Téléchargement du client FOG en HTTP sans empreinte : renseignez ClientMsiSha256 ou utilisez HTTPS.", "Deployment.Fog.ClientMsiSha256");
            }
            else if (string.IsNullOrWhiteSpace(fog.ClientMsiSha256))
            {
                Warning("NTL-FOG-006", "Le MSI du client FOG téléchargé ne sera pas vérifié : renseignez ClientMsiSha256.", "Deployment.Fog.ClientMsiSha256");
            }
        }
        else
        {
            Error("NTL-FOG-003", "Installation du client FOG demandée sans source : renseignez ClientMsiPath (MSI local) ou ClientDownloadUrl.", "Deployment.Fog.ClientMsiPath");
        }

        string? expectedHash = null;
        if (!string.IsNullOrWhiteSpace(fog.ClientMsiSha256))
        {
            expectedHash = NormalizeSha256(fog.ClientMsiSha256);
            if (expectedHash is null)
            {
                Error("NTL-FOG-007", "Empreinte SHA-256 du MSI du client FOG invalide (64 caractères hexadécimaux attendus).", "Deployment.Fog.ClientMsiSha256");
            }
        }

        // Propriétés propres au client.
        var agent = fog.ClientKind == FogClientKind.Agent;
        string? caSource = null;
        string? fingerprint = null;
        string? token = null;
        if (agent)
        {
            if (!string.IsNullOrWhiteSpace(fog.CaFingerprint))
            {
                fingerprint = fog.CaFingerprint.Trim();
                if (!FogCertificatePinning.TryNormalizeFingerprint(fingerprint, out _) || !ScriptText.IsBatchSafe(fingerprint))
                {
                    Error("NTL-FOG-008", "Empreinte SHA-256 de l'autorité de FOG (CaFingerprint) invalide.", "Deployment.Fog.CaFingerprint");
                }
            }

            if (!string.IsNullOrWhiteSpace(fog.CaCertificatePath))
            {
                caSource = WinPath.Normalize(context.ExpandTokens(fog.CaCertificatePath.Trim()));
                if (context.Inputs.IsAvailable && !context.Inputs.FileExists(caSource))
                {
                    Error("NTL-FOG-009", $"Certificat de l'autorité de FOG introuvable : {caSource}.", "Deployment.Fog.CaCertificatePath");
                }
            }

            if (fingerprint is null && caSource is null)
            {
                Warning("NTL-FOG-010", "Agent FOG sans CaFingerprint ni CaCertificatePath : l'autorité du serveur n'est pas vérifiée à l'installation (renseignez l'empreinte de la ligne Root de FOG Configuration > Certificates).", "Deployment.Fog.CaFingerprint");
            }

            if (DeploymentSupport.HasSecret(fog.AgentEnrollmentToken))
            {
                const string tokenPath = "Deployment.Fog.AgentEnrollmentToken";
                if (!DeploymentSupport.TryResolveSecret(context, fog.AgentEnrollmentToken, "Jeton d'inscription de l'agent FOG", tokenPath, out var resolved))
                {
                    failed = true;
                }
                else if (string.IsNullOrWhiteSpace(resolved) || !resolved.Trim().All(c => c is > ' ' and <= '~' && c is not '"' and not '\''))
                {
                    Error("NTL-FOG-011", "Jeton d'inscription de l'agent FOG vide ou invalide (caractères ASCII imprimables, sans espace ni guillemet, attendus).", tokenPath);
                }
                else
                {
                    token = resolved.Trim();
                    Info("NTL-FOG-015", "Le jeton d'inscription de l'agent FOG est intégré au script de post-installation (fichier sensible, supprimé en fin d'installation) : préférez un jeton à durée et à nombre d'usages limités.", tokenPath);
                }
            }

            switch (target.Architecture)
            {
                case Imaging.ImageArchitecture.X86:
                    Error("NTL-FOG-012", "L'agent FOG est un MSI x64 : il ne s'installe pas sur une édition 32 bits (utilisez le client historique).", "Deployment.Fog.ClientKind");
                    break;
                case Imaging.ImageArchitecture.Arm64:
                    Warning("NTL-FOG-012", "L'agent FOG est un MSI x64 : sur ARM64, il s'exécutera en émulation (non vérifié).", "Deployment.Fog.ClientKind");
                    break;
            }
        }
        else if (!string.IsNullOrWhiteSpace(fog.CaFingerprint) || !string.IsNullOrWhiteSpace(fog.CaCertificatePath) || DeploymentSupport.HasSecret(fog.AgentEnrollmentToken))
        {
            Info("NTL-FOG-013", "CaFingerprint, CaCertificatePath et AgentEnrollmentToken ne concernent que l'agent FOG : ignorés pour le client historique (qui télécharge l'autorité de FOG à l'installation).", "Deployment.Fog.ClientKind");
        }

        if (failed)
        {
            return null;
        }

        // Étape de copie dans l'image.
        var steps = new List<PlanStep>();
        var payloadDirectory = context.InImage(PayloadConventions.InImage(PayloadConventions.DeploymentFolder, PayloadFolder));
        string? msiName = null;
        string? caName = null;
        var actions = new List<PlanAction>();
        if (localMsi is not null)
        {
            msiName = WinPath.GetFileName(localMsi);
            actions.Add(new CopyAction(localMsi, WinPath.Combine(payloadDirectory, msiName)) { Recurse = false, Description = $"Copie du MSI du client FOG ({msiName})" });
        }

        if (caSource is not null)
        {
            caName = WinPath.GetFileName(caSource);
            actions.Add(new CopyAction(caSource, WinPath.Combine(payloadDirectory, caName)) { Recurse = false, Description = $"Copie du certificat de l'autorité de FOG ({caName})" });
        }

        if (actions.Count > 0)
        {
            actions.Insert(0, new CreateDirectoryAction(payloadDirectory) { Description = "Dossier du client FOG dans la charge utile" });
            steps.Add(new PlanStep
            {
                Id = context.StepId("fog-client"),
                Title = agent ? "Client FOG : copie de l'agent FOG dans l'image" : "Client FOG : copie du client historique dans l'image",
                Phase = PlanPhase.Deployment,
                TargetLabel = target.Label,
                Actions = actions,
            });
        }

        var script = BuildHookScript(new HookSettings(
            agent,
            server,
            useHttps,
            msiName,
            downloadUrl,
            expectedHash,
            caName,
            fingerprint,
            token,
            fog.ClientTray,
            Math.Clamp(context.Preset.PostSetup.NetworkTimeoutSeconds, 30, 3600)));

        var hook = new PostSetupHook
        {
            Label = agent ? "Client FOG (agent FOG)" : "Client FOG (client historique FOGService)",
            PowerShell = script,
            Stage = fog.DelayClientUntilSetupComplete ? PostSetupHookStage.Final : PostSetupHookStage.BeforeSoftware,
            Order = fog.DelayClientUntilSetupComplete ? DelayedHookOrder : EarlyHookOrder,
            ContinueOnError = true,
            ContainsSecret = token is not null,
        };

        return new ClientSetup(steps, hook);
    }

    /// <summary>Paramètres de l'extrait d'installation.</summary>
    internal sealed record HookSettings(
        bool Agent,
        FogServerAddress Server,
        bool UseHttps,
        string? PayloadMsiName,
        string? DownloadUrl,
        string? ExpectedSha256,
        string? PayloadCaName,
        string? CaFingerprint,
        string? Token,
        bool Tray,
        int NetworkTimeoutSeconds);

    /// <summary>Extrait PowerShell 5.1 (contrat <see cref="PayloadConventions"/>) qui installe le client FOG.</summary>
    internal static string BuildHookScript(HookSettings settings)
    {
        var q = ScriptText.PsQuote;
        var payload = PayloadConventions.DeploymentFolder + "\\" + PayloadFolder + "\\";
        var secret = settings.Token is not null;
        var s = new StringBuilder();
        void Line(string text = "") => s.Append(text).Append('\n');

        Line(settings.Agent
            ? "# NTLike : installation de l'agent FOG (service fog-agent), propriétés MSI SERVER, CA, CAFINGERPRINT et TOKEN."
            : "# NTLike : installation du client historique FOG (service FOGService), propriétés MSI WEBADDRESS, WEBROOT, HTTPS et USETRAY.");
        Line("$fogDownloaded = $false");
        Line("$fogMsi = " + (settings.PayloadMsiName is not null
            ? "Join-Path $NtlikeRoot " + q(payload + settings.PayloadMsiName)
            : "Join-Path $env:TEMP 'ntlike-fog-client.msi'"));
        Line("try {");
        if (settings.PayloadMsiName is null)
        {
            Line($"    if (-not (Wait-NtlikeNetwork -TimeoutSeconds {ScriptText.Int(settings.NetworkTimeoutSeconds)})) {{ throw 'Réseau indisponible : téléchargement du client FOG impossible.' }}");
            Line("    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12");
            Line("    Write-NtlikeLog -Message ('Téléchargement du client FOG : ' + " + q(settings.DownloadUrl) + ")");
            Line("    $fogDownloaded = $true");
            Line("    Invoke-WebRequest -Uri " + q(settings.DownloadUrl) + " -OutFile $fogMsi -UseBasicParsing");
        }

        Line("    if (-not (Test-Path -LiteralPath $fogMsi)) { throw ('MSI du client FOG introuvable : ' + $fogMsi) }");
        if (settings.ExpectedSha256 is not null)
        {
            Line("    $fogHash = (Get-FileHash -LiteralPath $fogMsi -Algorithm SHA256).Hash");
            Line("    if ($fogHash -ne " + q(settings.ExpectedSha256) + ") { throw ('Empreinte SHA-256 inattendue pour le MSI du client FOG : ' + $fogHash) }");
        }

        // Le client historique télécharge l'autorité de FOG à l'installation ; l'agent sans fichier CA interroge le serveur.
        if (!settings.Agent || settings.PayloadCaName is null)
        {
            Line($"    if (-not (Wait-NtlikeNetwork -TimeoutSeconds {ScriptText.Int(settings.NetworkTimeoutSeconds)})) {{");
            Line("        Write-NtlikeLog -Message 'Réseau indisponible : l''installation du client FOG, qui doit joindre le serveur, risque d''échouer.' -Level Warning");
            Line("    }");
        }

        Line("    $fogLog = Join-Path $NtlikeLogDir 'fog-client-install.log'");
        string properties;
        if (settings.Agent)
        {
            var scheme = settings.UseHttps ? "https" : "http";
            var serverUrl = scheme + "://" + settings.Server.Authority + settings.Server.WebRootPath;
            if (settings.PayloadCaName is not null)
            {
                Line("    $fogCa = Join-Path $NtlikeRoot " + q(payload + settings.PayloadCaName));
            }

            if (settings.Token is not null)
            {
                // Le journal MSI détaillé reprend la ligne de commande : le jeton n'est jamais écrit dans le dossier des journaux.
                Line("    $fogToken = " + q(settings.Token));
                Line("    $fogSecrets = Join-Path $NtlikeRoot " + q(PayloadConventions.ScriptsFolder + "\\" + PostSetupPaths.SecretsFolder));
                Line("    $null = New-Item -ItemType Directory -Path $fogSecrets -Force");
                Line("    $fogRawLog = Join-Path $fogSecrets 'fog-client-install.log'");
            }

            var parts = new List<string> { q(" SERVER=\"" + serverUrl + "\"") };
            if (settings.PayloadCaName is not null)
            {
                parts.Add("' CA=\"' + $fogCa + '\"'");
            }

            if (settings.CaFingerprint is not null)
            {
                parts.Add(q(" CAFINGERPRINT=\"" + settings.CaFingerprint + "\""));
            }

            if (settings.Token is not null)
            {
                parts.Add("' TOKEN=\"' + $fogToken + '\"'");
            }

            properties = string.Join(" + ", parts);
        }
        else
        {
            var webRoot = settings.Server.WebRootPath;
            properties = q(
                " WEBADDRESS=\"" + settings.Server.Authority + "\" WEBROOT=\"" + webRoot + "\" HTTPS=\"" + (settings.UseHttps ? "1" : "0")
                + "\" USETRAY=\"" + (settings.Tray ? "1" : "0") + "\"");
        }

        Line("    $fogArguments = '/i \"' + $fogMsi + '\" /qn' + " + properties + " + ' /l*v \"' + " + (secret ? "$fogRawLog" : "$fogLog") + " + '\"'");
        var install = "$fogExit = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\\msiexec.exe') -ArgumentList $fogArguments -SuccessExitCodes @(0, 3010, 1641) -TimeoutMinutes 20"
            + (secret ? " -SensitiveArguments" : string.Empty);
        const string Reboot = "if ($fogExit -eq 3010 -or $fogExit -eq 1641) { Request-NtlikeReboot }";
        if (secret)
        {
            Line("    try {");
            Line("        " + install);
            Line("        " + Reboot);
            Line("    }");
            Line("    finally {");
            Line("        # Le journal MSI détaillé reprend la ligne de commande : sa copie lisible est écrite sans le jeton.");
            Line("        if (Test-Path -LiteralPath $fogRawLog) {");
            Line("            [System.IO.File]::WriteAllText($fogLog, [System.IO.File]::ReadAllText($fogRawLog).Replace($fogToken, '********'), [System.Text.Encoding]::Unicode)");
            Line("            Remove-Item -LiteralPath $fogRawLog -Force");
            Line("        }");
            Line("    }");
        }
        else
        {
            Line("    " + install);
            Line("    " + Reboot);
        }

        if (settings.Agent)
        {
            Line($"    if (-not (Get-Service -Name '{AgentServiceName}' -ErrorAction SilentlyContinue)) {{ throw 'Service fog-agent absent après l''installation de l''agent FOG.' }}");
            Line("    Write-NtlikeLog -Message 'Agent FOG installé (service fog-agent ; journal C:\\ProgramData\\FOG\\fog-agent.log).'");
        }
        else
        {
            Line("    # Le MSI du client historique installe le service en démarrage automatique différé, sans le démarrer.");
            Line($"    $null = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\\sc.exe') -ArgumentList 'config {LegacyServiceName} start= delayed-auto' -SuccessExitCodes @(0) -TimeoutMinutes 2");
            Line($"    Start-Service -Name '{LegacyServiceName}'");
            Line("    Write-NtlikeLog -Message 'Client historique FOG installé et démarré (service FOGService).'");
        }

        Line("}");
        if (secret)
        {
            Line("catch {");
            Line("    # Étape sensible : NTLike ne journalise pas le message de l'exception. Il est écrit ici, sans le jeton.");
            Line("    $fogMessage = $_.Exception.Message");
            Line("    if ($fogToken) { $fogMessage = $fogMessage.Replace($fogToken, '********') }");
            Line("    Write-NtlikeLog -Message ('Client FOG : ' + $fogMessage) -Level Error");
            Line("    throw");
            Line("}");
        }

        Line("finally {");
        Line("    Remove-Variable -Name " + (secret ? "fogToken, fogArguments" : "fogArguments") + " -ErrorAction SilentlyContinue");
        Line("    if ($fogDownloaded) { Remove-Item -LiteralPath $fogMsi -Force -ErrorAction SilentlyContinue }");
        Line("}");
        return s.ToString();
    }

    /// <summary>Empreinte SHA-256 en hexadécimal majuscule (séparateurs <c>:</c>, <c>-</c> et espaces tolérés), ou null.</summary>
    internal static string? NormalizeSha256(string value)
    {
        var hex = new string(value.Where(c => c is not (':' or '-' or ' ')).ToArray());
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex.ToUpperInvariant() : null;
    }
}
