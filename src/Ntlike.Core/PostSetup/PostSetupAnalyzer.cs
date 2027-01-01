using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Analyse pure du preset et des contributions de l'édition courante : éléments retenus, ordre, noms, mécanismes de
/// lancement et problèmes <c>NTL-POST-NNN</c>. Ne lit le disque qu'au travers de <see cref="PlanContext.Inputs"/>.
/// </summary>
internal static partial class PostSetupAnalyzer
{
    private static readonly string[] MsiRedundantSwitches = ["/qn", "/quiet", "/passive", "/norestart", "/i ", "/package", "/qb", "/qr", "/qf"];

    private static readonly string[] BuildTimeTokens = ["{media}", "{mount}", "{temp}", "{output}", "{workspace}"];

    /// <param name="context">Contexte de l'édition courante.</param>
    /// <param name="issues">Reçoit les problèmes.</param>
    /// <param name="withSnapins">Retient aussi les logiciels installés par un snapin seulement, absents de l'image.</param>
    public static PostSetupModel Analyze(PlanContext context, List<ValidationIssue> issues, bool withSnapins = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(issues);
        var options = context.Preset.PostSetup ?? new PostSetupOptions();
        var softwareCandidates = (options.Software ?? []).Concat(Updates.ComponentUpdates.Software(context))
            .Select((item, index) => (item, index))
            .Where(x => x.item is { Enabled: true } && (withSnapins || x.item.Snapin != SoftwareSnapin.Only))
            .OrderBy(x => x.item.Order)
            .ThenBy(x => x.index)
            .ToList();
        var scriptCandidates = (options.Scripts ?? [])
            .Select((item, index) => (item, index))
            .Where(x => x.item is { Enabled: true })
            .OrderBy(x => x.item.Order)
            .ThenBy(x => x.index)
            .ToList();
        var contributions = context.Contributions;
        var hasCandidates = softwareCandidates.Count > 0 || scriptCandidates.Count > 0
            || contributions.SetupCompleteHooks.Count > 0 || contributions.UserFirstLogonHooks.Count > 0;
        var rebootWhenDone = options.RebootWhenDone || contributions.RebootRequired;
        var otherWork = hasCandidates || rebootWhenDone;
        var unattend = context.Preset.Unattend ?? new UnattendOptions();
        var cleanup = options.CleanupAnswerFiles && (unattend.Enabled || otherWork);
        var commands = FirstLogonCommands(context, unattend);
        var sink = new IssueSink(issues);

        var model = new PostSetupModel
        {
            PresetName = string.IsNullOrWhiteSpace(context.Preset.Name) ? "NTLike" : context.Preset.Name.Trim(),
            Timestamp = context.Timestamp,
            LogDirectory = otherWork || cleanup || commands.Count > 0 ? ResolveLogDirectory(options.LogDirectory, sink) : PostSetupPaths.DefaultLogDirectory,
            Launch = Enum.IsDefined(options.Launch) ? options.Launch : PostSetupLaunch.Automatic,
            WaitForNetwork = options.WaitForNetwork,
            NetworkTimeoutSeconds = Math.Clamp(options.NetworkTimeoutSeconds, 0, 86_400),
            CleanupAnswerFiles = cleanup,
            DeletePayload = options.DeletePayloadWhenDone,
            RebootWhenDone = rebootWhenDone,
            MaximumRestarts = Math.Max(0, options.MaximumRestarts),
            AutoLogon = UnattendAccounts.AutomaticAdministrator(unattend) is { } administrator ? (administrator, Math.Max(1, unattend.AutoLogon.LogonCount)) : null,
            CountedLogon = !unattend.Enabled ? false : string.IsNullOrWhiteSpace(unattend.CustomAnswerFile) ? unattend.AutoLogon.Enabled : null,
            WingetUseClientModule = options.WingetUseClientModule,
            ChocolateyBootstrapUrl = (options.ChocolateyBootstrapUrl ?? string.Empty).Trim(),
            Report = ComputerReportScript.IsRequested(context.Preset) ? ComputerReportScript.Generate(context.Preset) : null,
            Installed = InstalledScript.IsRequested(context.Preset) ? InstalledScript.ForImage(context.Preset, context.Inputs) : null,
            RemovesAgain = InstalledScript.ImageRemovesAgain(context.Preset),
            SecureBoot = SecureBootPreparation.Steps(context.Preset).Count > 0 ? SecureBootPreparation.Script() : null,
            HasCandidates = hasCandidates,
        };

        var number = 0;
        foreach (var (item, index) in softwareCandidates)
        {
            number++;
            var planned = AnalyzeSoftware(context, item, index, number, PostSetupNames.Key(number, item.Name, "logiciel"), sink);
            if (planned is not null)
            {
                model.Software.Add(planned);
            }
        }

        number = 0;
        foreach (var (item, index) in scriptCandidates)
        {
            number++;
            var planned = AnalyzeScript(context, item, index, number, sink);
            if (planned is not null)
            {
                model.Scripts.Add(planned);
            }
        }

        model.Commands.AddRange(commands);
        AddHooks(model.SystemHooks, contributions.SetupCompleteHooks, user: false, sink);
        AddHooks(model.UserHooks, contributions.UserFirstLogonHooks, user: true, sink);
        CheckGlobalRules(context, model, unattend, sink);
        model.LaunchedByAnswerFile = IsLaunchedByAnswerFile(context, model, unattend, sink);
        model.LaunchedBySpecialize = model.NeedsPostSetup && model.Launch == PostSetupLaunch.BeforeOobe && HasAnswerFile(context, unattend);
        return model;
    }

    /// <summary>Un fichier de réponses de NTLike accompagne l'image : il y est intégré, ou il est sur son support.</summary>
    private static bool HasAnswerFile(PlanContext context, UnattendOptions unattend) =>
        unattend.Enabled && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)
        && (unattend.EmbedInImage || (unattend.WriteToMedia && context.MediaRoot is not null));

    /// <summary>
    /// Commandes de première session du preset, quand FirstLogon.ps1 les lance : un redémarrage de la phase système pendant cette session peut
    /// faire perdre à Windows celles d'un fichier de réponses. Ce choix vaut pour toutes les éditions, donc pour tous les fichiers de réponses de
    /// la construction : sinon une commande serait perdue, ou lancée deux fois.
    /// </summary>
    private static List<PlannedCommand> FirstLogonCommands(PlanContext context, UnattendOptions unattend)
    {
        if (context.Request.StandaloneAnswerFiles || !HasAnswerFile(context, unattend)
            || PlanBuilder.ResolveEditions(context.Request).Any(e => e.Info?.Build < PowerShellLiteral.FirstBuild))
        {
            return [];
        }

        return [.. UnattendCommandList.FirstLogon(unattend).Select((command, index) =>
        {
            var name = "Commande " + (index + 1).ToString("00", CultureInfo.InvariantCulture);
            var description = PowerShellLiteral.SingleLine(command.Description, 120);
            return new PlannedCommand(index + 1, command.CommandLine.Trim(), description.Length == 0 ? name : $"{name} : {description}");
        })];
    }

    private static PlannedSoftware? AnalyzeSoftware(PlanContext context, SoftwareItem item, int index, int number, string key, IssueSink sink)
    {
        var path = $"postSetup.software[{index}]";
        var name = PowerShellLiteral.SingleLine(item.Name, 120);
        if (name.Length == 0)
        {
            name = "Logiciel " + number.ToString(CultureInfo.InvariantCulture);
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.MissingName, $"Logiciel sans nom : « {name} » est utilisé dans les journaux.", path + ".name");
        }

        var label = $"« {name} »";
        var valid = true;
        var codes = (item.SuccessExitCodes ?? []).Distinct().ToList();
        if (codes.Count == 0)
        {
            codes = [0];
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.EmptySuccessExitCodes, $"{label} : aucun code de succès ; seul 0 est accepté.", path + ".successExitCodes");
        }

        if (item.TimeoutMinutes <= 0)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.UnlimitedTimeout, $"{label} : délai illimité, une installation bloquée arrêterait toute la post-installation.", path + ".timeoutMinutes");
        }

        string? sha256 = null;
        if (!string.IsNullOrWhiteSpace(item.Sha256))
        {
            var value = item.Sha256.Trim();
            if (IsSha256(value))
            {
                sha256 = value.ToUpperInvariant();
            }
            else
            {
                valid = false;
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.InvalidSha256, $"{label} : empreinte SHA-256 invalide (64 caractères hexadécimaux attendus).", path + ".sha256");
            }
        }

        if (!TryAnalyzeExecution(context, item, name, $"{PostSetupPaths.SoftwareSecretPrefix}{key}.txt", label, path, sink, out var execution)
            || !TryAnalyzeDetection(item.Detection, label, path + ".detection", sink, out var detection))
        {
            return null;
        }

        var source = item.Source?.Trim();
        var arguments = string.IsNullOrWhiteSpace(item.Arguments) ? null : item.Arguments.Trim();
        if (item.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey)
        {
            var manager = item.Kind == SoftwareKind.Winget ? "winget" : "Chocolatey";
            var packageId = item.PackageId?.Trim();
            if (string.IsNullOrEmpty(packageId))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.PackageIdRequired, $"{label} : identifiant de paquet {manager} obligatoire (PackageId).", path + ".packageId");
                return null;
            }

            if (!IsPackageId(packageId))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.InvalidPackageId, $"{label} : identifiant de paquet {manager} invalide « {packageId} ».", path + ".packageId", "Caractères acceptés : lettres, chiffres, « . », « _ », « + » et « - ».");
                return null;
            }

            if (item.Kind == SoftwareKind.Winget && MsStoreIdRegex().IsMatch(packageId))
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.MsStoreId, $"{label} : « {packageId} » est un identifiant du Microsoft Store, inutilisable ici.", path + ".packageId", "NTLike interroge seulement la source winget : le Store ne fonctionne pas sous le compte SYSTEM.");
            }

            if (!string.IsNullOrWhiteSpace(item.Version) && !IsPackageVersion(item.Version))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.InvalidVersion, $"{label} : version invalide « {item.Version.Trim()} ».", path + ".version");
                return null;
            }

            if (!string.IsNullOrEmpty(source))
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SourceIgnored, $"{label} : la source est ignorée pour un paquet {manager}.", path + ".source");
            }

            if (sha256 is not null)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ArgumentsIgnored, $"{label} : l'empreinte SHA-256 est ignorée pour un paquet {manager}.", path + ".sha256", "Le gestionnaire vérifie lui-même ses téléchargements.");
            }

            SoftwareDownload? package = null;
            if (item.Embed && item.Kind == SoftwareKind.Winget)
            {
                package = SoftwareDownloads.ForWinget(context, item, index, name);
                if (WingetArguments.Parse(item.Arguments).Ignored is { Length: > 0 } ignored)
                {
                    sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.EmbeddedWingetArguments, $"{label} : options winget sans effet pour un paquet récupéré à la construction.", path + ".arguments", $"Ignoré : {ignored}. Seuls --custom et --override s'appliquent à l'installateur.");
                }
            }
            else if (execution.SecretFile is not null)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SecretInPackageManagerLog, $"{label} : {manager} peut écrire les arguments secrets dans son propre journal.", path + ".secretArguments", "NTLike ne les journalise pas, mais ne maîtrise pas les journaux du gestionnaire de paquets.");
            }

            if (item.Phase != PostSetupPhase.SetupComplete && !IsPerUserPackage(item))
            {
                var detail = item.Kind == SoftwareKind.Winget
                    ? item.Phase == PostSetupPhase.EveryUserFirstLogon
                        ? "winget installe alors pour l'utilisateur (--scope user) et retarde son ouverture de session."
                        : "winget peut ne pas être encore enregistré pour le premier utilisateur."
                    : "Chocolatey exige des droits d'administrateur.";
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.PackageManagerInUserContext, $"{label} : paquet {manager} installé avec les droits de l'utilisateur ; préférez SetupComplete.", path + ".phase", detail);
            }

            return new PlannedSoftware
            {
                Item = item,
                Index = index,
                Key = key,
                DisplayName = name,
                SuccessExitCodes = codes,
                Sha256 = null,
                Execution = execution,
                Detection = detection,
                Download = package,
            };
        }

        if (!string.IsNullOrWhiteSpace(item.Version))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.VersionIgnored, $"{label} : la version n'est utilisée que pour winget et Chocolatey.", path + ".version");
        }

        if (!string.IsNullOrWhiteSpace(item.PackageId))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ArgumentsIgnored, $"{label} : PackageId n'est utilisé que pour winget et Chocolatey.", path + ".packageId");
        }

        if (string.IsNullOrEmpty(source))
        {
            if (item.Kind == SoftwareKind.Command)
            {
                if (arguments is null)
                {
                    sink.Add(IssueSeverity.Error, PostSetupIssueCodes.CommandWithoutCommandLine, $"{label} : indiquez un fichier (.cmd, .bat, .exe) ou une ligne de commande.", path + ".arguments");
                    return null;
                }

                CheckKindRules(item, label, path, arguments, IsFromUser(context, index), msi: null, sink);
                CheckSysprep(item.Phase, arguments, label, path + ".arguments", sink);
                return valid
                    ? new PlannedSoftware { Item = item, Index = index, Key = key, DisplayName = name, SuccessExitCodes = codes, Execution = execution, Detection = detection }
                    : null;
            }

            sink.Add(IssueSeverity.Error, PostSetupIssueCodes.SourceRequired, $"{label} : indiquez un fichier local ou une URL https.", path + ".source");
            return null;
        }

        string? localSource = null;
        string? url = null;
        string? displayUrl = null;
        string fileName;
        if (LooksLikeUrl(source))
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.SourceNotHttps, $"{label} : adresse https ou fichier local attendu.", path + ".source");
                return null;
            }

            if (uri.Scheme == Uri.UriSchemeHttp && sha256 is null)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SourceNotHttps, $"{label} : adresse http sans empreinte, le fichier peut être modifié en chemin.", path + ".source");
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.UrlWithCredentials, $"{label} : l'URL contient des identifiants, qui seraient en clair dans l'image.", path + ".source");
                return null;
            }

            if (item.CopyWholeFolder)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.CopyWholeFolderWithUrl, $"{label} : copie du dossier ignorée, seul le fichier de l'URL est téléchargé.", path + ".copyWholeFolder");
            }

            url = uri.AbsoluteUri;
            displayUrl = uri.GetLeftPart(UriPartial.Path);
            var segment = Uri.UnescapeDataString(uri.Segments.Length > 0 ? uri.Segments[^1].TrimEnd('/') : string.Empty);
            fileName = PostSetupNames.SafeFileName(segment, "installateur" + DefaultExtension(item.Kind));
            if (WinPath.GetExtension(fileName).Length == 0)
            {
                fileName += DefaultExtension(item.Kind);
            }
        }
        else
        {
            localSource = ResolveLocalPath(context, source);
            fileName = WinPath.GetFileName(localSource);
            if (fileName.Length == 0)
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.SourceRequired, $"{label} : la source doit désigner un fichier (pas un dossier).", path + ".source");
                return null;
            }

            if (item.CopyWholeFolder && IsRootFolder(WinPath.GetDirectoryName(localSource)))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.CopyWholeFolderRoot, $"{label} : la copie du dossier prendrait toute la racine « {WinPath.GetDirectoryName(localSource) ?? localSource} ».", path + ".copyWholeFolder", "Placez l'installateur et ses fichiers dans un dossier dédié.");
                return null;
            }

            if (context.Inputs.IsAvailable && !UsesBuildTimeToken(source))
            {
                var folder = WinPath.GetDirectoryName(localSource);
                if (item.CopyWholeFolder && (folder is null || !context.Inputs.DirectoryExists(folder)))
                {
                    sink.Add(IssueSeverity.Error, PostSetupIssueCodes.SourceNotFound, $"{label} : dossier source introuvable : {folder ?? localSource}.", path + ".source");
                    return null;
                }

                if (!context.Inputs.FileExists(localSource))
                {
                    sink.Add(IssueSeverity.Error, PostSetupIssueCodes.SourceNotFound, $"{label} : fichier source introuvable : {localSource}.", path + ".source");
                    return null;
                }
            }
        }

        var extension = WinPath.GetExtension(fileName).ToLowerInvariant();
        var expected = ExpectedExtensions(item.Kind);
        if (expected.Length > 0 && !expected.Contains(extension))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.UnexpectedExtension, $"{label} : extension « {extension} » inattendue pour le type {item.Kind}.", path + ".source", $"Attendu : {string.Join(", ", expected)}.");
        }

        var msi = item.Kind == SoftwareKind.Msi && extension == ".msi" && localSource is not null && !UsesBuildTimeToken(source) ? context.Inputs.ReadMsi(localSource) : null;
        CheckKindRules(item, label, path, arguments, IsFromUser(context, index), msi, sink);
        if (item.Phase == PostSetupPhase.SetupComplete && msi?.IsOnlyPerUser(arguments) == true)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.PerUserBeforeSession, $"{label} : ce paquet s'installe pour un seul utilisateur, avant toute session.", path + ".phase", "Choisissez la première session de chaque utilisateur.");
        }

        if (item.Kind is SoftwareKind.Command or SoftwareKind.Exe or SoftwareKind.PowerShell)
        {
            var text = fileName + " " + arguments;
            if (localSource is not null && extension is ".cmd" or ".bat" or ".ps1" && context.Inputs.IsAvailable
                && !UsesBuildTimeToken(source) && context.Inputs.TryReadBytes(localSource) is { } bytes)
            {
                text += "\r\n" + DecodeForScan(bytes);
            }

            CheckSysprep(item.Phase, text, label, path, sink);
        }

        if (item.Kind == SoftwareKind.Registry && localSource is not null && context.Inputs.IsAvailable
            && !UsesBuildTimeToken(source) && context.Inputs.TryReadBytes(localSource) is { } registryFile)
        {
            CheckRegistryFile(item.Phase, DecodeForScan(registryFile), requireHeader: true, label, path + ".source", sink);
        }

        if (!valid)
        {
            return null;
        }

        return new PlannedSoftware
        {
            Item = item,
            Index = index,
            Key = key,
            DisplayName = name,
            SuccessExitCodes = codes,
            LocalSource = localSource,
            CopyFolder = localSource is not null && item.CopyWholeFolder,
            Url = url,
            DisplayUrl = displayUrl,
            FileName = fileName,
            Sha256 = sha256,
            Execution = execution,
            Detection = detection,
            Download = item.Embed && url is not null ? SoftwareDownloads.ForUrl(context, item, index, name, url, displayUrl!, fileName, sha256) : null,
        };
    }

    /// <summary>Paquet winget que le catalogue dit installable seulement par utilisateur : sa phase utilisateur est la bonne.</summary>
    private static bool IsPerUserPackage(SoftwareItem item) =>
        item is { Kind: SoftwareKind.Winget, Phase: PostSetupPhase.EveryUserFirstLogon }
        && SoftwareCatalog.Find(item.CatalogId) is { PerUser: true } entry
        && string.Equals(entry.WingetId, item.PackageId?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Faux pour un programme de Microsoft que NTLike ajoute lui-même : lancé tel quel, il ne demande rien.</summary>
    private static bool IsFromUser(PlanContext context, int index) => index < (context.Preset.PostSetup?.Software?.Count ?? 0);

    /// <param name="msi">Ce que le .msi dit de lui-même, s'il se lit.</param>
    private static void CheckKindRules(SoftwareItem item, string label, string path, string? arguments, bool isFromUser, MsiPackage? msi, IssueSink sink)
    {
        switch (item.Kind)
        {
            case SoftwareKind.Exe when arguments is null && isFromUser:
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ExeWithoutArguments, $"{label} : installateur .exe sans argument silencieux, il peut rester bloqué.", path + ".arguments", "Sans interface visible, il attend une réponse jusqu'au délai maximal.");
                break;
            case SoftwareKind.Msi when arguments is not null && MsiRedundantSwitches.Any(s => (arguments + " ").Contains(s, StringComparison.OrdinalIgnoreCase)):
                sink.Add(IssueSeverity.Info, PostSetupIssueCodes.RedundantMsiArguments, $"{label} : NTLike ajoute déjà les options silencieuses de msiexec.", path + ".arguments", "Indiquez seulement des propriétés MSI (ex. ALLUSERS=1).");
                break;
            case SoftwareKind.Msix or SoftwareKind.Registry when arguments is not null:
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ArgumentsIgnored, $"{label} : les arguments sont ignorés pour un {(item.Kind == SoftwareKind.Msix ? "paquet MSIX" : "fichier .reg")}.", path + ".arguments");
                break;
        }

        if (item.Kind == SoftwareKind.Msix && item.Phase != PostSetupPhase.SetupComplete)
        {
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.MsixPerUser, $"{label} : hors SetupComplete, le paquet MSIX est installé pour l'utilisateur seulement.", path + ".phase", "Il est provisionné pour tous si le script est élevé.");
        }

        if (item.Phase == PostSetupPhase.EveryUserFirstLogon && item.Kind is SoftwareKind.Msi or SoftwareKind.Exe && !IsPerUserMsi(item, msi))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ElevationRequiredForEveryUser, $"{label} : cette phase s'exécute sans élévation, seule une installation par utilisateur réussit.", path + ".phase");
        }
    }

    /// <summary>Le paquet s'installe pour le seul utilisateur, sans élévation ; sans <paramref name="package"/>, seuls les arguments le disent.</summary>
    internal static bool IsPerUserMsi(SoftwareItem item, MsiPackage? package = null) =>
        item.Kind == SoftwareKind.Msi && (package ?? MsiPackage.Unknown).IsPerUser(item.Arguments);

    private static PlannedScript? AnalyzeScript(PlanContext context, ScriptItem item, int index, int number, IssueSink sink)
    {
        var path = $"postSetup.scripts[{index}]";
        var name = PowerShellLiteral.SingleLine(item.Name, 120);
        if (name.Length == 0)
        {
            name = "Script " + number.ToString(CultureInfo.InvariantCulture);
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.MissingName, $"Script sans nom : « {name} » est utilisé dans les journaux.", path + ".name");
        }

        var label = $"« {name} »";
        var key = PostSetupNames.Key(number, item.Name, "script");
        var extension = item.Kind switch
        {
            ScriptKind.Cmd => ".cmd",
            ScriptKind.Registry => ".reg",
            _ => ".ps1",
        };
        if (!TryAnalyzeExecution(context, item, name, $"{PostSetupPaths.ScriptSecretPrefix}{key}.txt", label, path, sink, out var execution))
        {
            return null;
        }

        // Un script sensible de la phase SetupComplete va dans le dossier des secrets (accès restreint, toujours supprimé à la
        // fin de PostSetup.ps1) ; dans les autres phases, il doit rester lisible par l'utilisateur qui l'exécute.
        var folder = item.ContainsSecret && item.Phase == PostSetupPhase.SetupComplete
            ? PostSetupPaths.SecretsFolder
            : PostSetupPaths.CustomScriptsFolder;
        var relative = WinPath.Combine(PayloadConventions.ScriptsFolder, folder, key + extension);
        if (item.TimeoutMinutes <= 0)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.UnlimitedTimeout, $"{label} : délai illimité ; un script bloqué bloquerait la post-installation.", path + ".timeoutMinutes");
        }

        if (item.ContainsSecret && item.Phase == PostSetupPhase.EveryUserFirstLogon)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SecretForEveryUser, $"{label} : script sensible lisible par tous les utilisateurs du poste.", path + ".containsSecret");
        }

        var hasContent = !string.IsNullOrEmpty(item.Content);
        var hasPath = !string.IsNullOrWhiteSpace(item.Path);
        if (hasContent)
        {
            if (hasPath)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ScriptPathAndContent, $"{label} : fichier et contenu renseignés, le contenu est utilisé.", path + ".path");
            }

            var content = PowerShellLiteral.NormalizeNewLines(item.Content!);
            CheckSysprep(item.Phase, content, label, path + ".content", sink);
            var encoding = TextFileEncoding.Utf8Bom;
            if (item.Kind == ScriptKind.Registry)
            {
                content = RegistryText(content);
                encoding = TextFileEncoding.Utf16LeBom;
                CheckRegistryFile(item.Phase, content, requireHeader: false, label, path + ".content", sink);
            }
            else if (item.Kind == ScriptKind.Cmd)
            {
                if (!content.EndsWith("\r\n", StringComparison.Ordinal))
                {
                    content += "\r\n";
                }

                if (content.All(c => c < 128) || content.Contains("chcp 65001", StringComparison.OrdinalIgnoreCase))
                {
                    encoding = content.All(c => c < 128) ? TextFileEncoding.Ascii : TextFileEncoding.Utf8;
                }
                else
                {
                    content = "@chcp 65001 >nul\r\n" + content;
                    encoding = TextFileEncoding.Utf8;
                    sink.Add(IssueSeverity.Info, PostSetupIssueCodes.CmdUtf8, $"{label} : accents dans un script .cmd, affichage non garanti.", path + ".content", "Le fichier est écrit en UTF-8 après « chcp 65001 ». Préférez PowerShell pour du texte accentué.");
                }
            }

            return new PlannedScript
            {
                Item = item,
                Index = index,
                Key = key,
                DisplayName = name,
                RelativePath = relative,
                InSecretsFolder = folder == PostSetupPaths.SecretsFolder,
                Content = content,
                Encoding = encoding,
                Execution = execution,
            };
        }

        if (!hasPath)
        {
            sink.Add(IssueSeverity.Error, PostSetupIssueCodes.ScriptWithoutContent, $"{label} : indiquez un fichier ou un contenu.", path);
            return null;
        }

        var source = ResolveLocalPath(context, item.Path!.Trim());
        var sourceExtension = WinPath.GetExtension(source).ToLowerInvariant();
        string[] expected = item.Kind switch
        {
            ScriptKind.Cmd => [".cmd", ".bat"],
            ScriptKind.Registry => [".reg"],
            _ => [".ps1"],
        };
        if (!expected.Contains(sourceExtension))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ScriptKindMismatch, $"{label} : extension « {sourceExtension} » inattendue, exécuté comme {KindLabel(item.Kind)}.", path + ".kind");
        }

        if (context.Inputs.IsAvailable && !UsesBuildTimeToken(item.Path!))
        {
            if (!context.Inputs.FileExists(source))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.ScriptNotFound, $"{label} : fichier de script introuvable : {source}.", path + ".path");
                return null;
            }

            var bytes = context.Inputs.TryReadBytes(source);
            if (item.Kind == ScriptKind.PowerShell && bytes is not null && !HasBom(bytes) && bytes.Any(b => b >= 0x80))
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ScriptWithoutBom, $"{label} : accents mal lus par Windows PowerShell 5.1.", path + ".path", "Enregistrez le script en UTF-8 avec BOM.");
            }

            if (bytes is not null && item.Kind == ScriptKind.Registry)
            {
                CheckRegistryFile(item.Phase, DecodeForScan(bytes), requireHeader: true, label, path + ".path", sink);
            }
            else if (bytes is not null)
            {
                CheckSysprep(item.Phase, DecodeForScan(bytes), label, path + ".path", sink);
            }
        }

        return new PlannedScript
        {
            Item = item,
            Index = index,
            Key = key,
            DisplayName = name,
            RelativePath = relative,
            InSecretsFolder = folder == PostSetupPaths.SecretsFolder,
            LocalSource = source,
            Execution = execution,
        };
    }

    private static void AddHooks(List<PlannedHook> target, IReadOnlyList<PostSetupHook> hooks, bool user, IssueSink sink)
    {
        var ordered = hooks
            .Select((hook, index) => (hook, index))
            .Where(x => x.hook is not null)
            .OrderBy(x => x.hook.Stage)
            .ThenBy(x => x.hook.Order)
            .ThenBy(x => x.index)
            .ToList();
        var number = 0;
        foreach (var (hook, _) in ordered)
        {
            var label = PowerShellLiteral.SingleLine(hook.Label, 120);
            if (string.IsNullOrWhiteSpace(hook.PowerShell))
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.EmptyHook, $"Extrait de post-installation vide ignoré : « {(label.Length == 0 ? "(sans nom)" : label)} ».");
                continue;
            }

            number++;
            var key = PostSetupNames.Key(number, hook.Label, "extrait");
            if (label.Length == 0)
            {
                label = key;
            }

            if (user && hook.ContainsSecret)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SecretForEveryUser, $"« {label} » : secret lisible par tous les utilisateurs du poste.");
            }

            var folder = user ? PostSetupPaths.UserHooksFolder : PostSetupPaths.SecretsFolder;
            var code = PowerShellLiteral.NormalizeNewLines(hook.PowerShell).TrimEnd('\r', '\n');
            var (text, secrets) = hook.ContainsSecret ? HookSecrets.Extract(code, hook.Secrets) : (code, []);
            target.Add(new PlannedHook
            {
                Hook = hook,
                Key = key,
                DisplayName = $"Extrait ({StageLabel(hook.Stage)}) : {label}",
                Code = text,
                Secrets = secrets,
                RelativeFile = hook.ContainsSecret
                    ? WinPath.Combine(PayloadConventions.ScriptsFolder, folder, "Hook-" + key + ".ps1")
                    : null,
            });
        }
    }

    private static void CheckGlobalRules(PlanContext context, PostSetupModel model, UnattendOptions unattend, IssueSink sink)
    {
        if (model.Software.Any(s => s.NeedsNetwork) && !model.WaitForNetwork)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.NetworkWithoutWait, "Des logiciels à télécharger peuvent échouer : l'attente du réseau est désactivée.", "postSetup.waitForNetwork");
        }

        var winget = model.Software.Where(s => s.Item.Kind == SoftwareKind.Winget).ToList();
        if (winget.Any(s => s.Phase == PostSetupPhase.SetupComplete))
        {
            var method = model.WingetUseClientModule
                ? "le module Microsoft.WinGet.Client (méthode prise en charge), puis winget.exe"
                : "winget.exe lancé depuis son dossier WindowsApps (méthode de terrain, non prise en charge par Microsoft ; activez WingetUseClientModule pour la méthode officielle)";
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.WingetAsSystem, "Les paquets winget sont installés sous le compte SYSTEM.", "postSetup.software", $"NTLike utilise {method}. Un paquet qui échoue faute de réseau est repris par la tâche planifiée {PostSetupPaths.DeferredTaskFullName}.");
        }

        if (winget.Count > 0 && context.Target?.Build is { } build
            && (build < 17763 || build == 20348 || (context.Target.Info is { IsServer: true } windowsServer && (build < 26100 || windowsServer.IsServerCore))))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.WingetUnsupportedBuild, $"winget n'est pas pris en charge sur la build {build} : ces paquets échoueront probablement.", "postSetup.software", "Il existe à partir de Windows 10 1809, et de Windows Server 2025 avec bureau.");
        }

        if (model.HasWork && (context.Target?.Build ?? context.Target?.Info?.Build) < PowerShellLiteral.FirstBuild)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.PowerShellTooOld, "PowerShell 4.0 absent avant Windows 8.1 et Server 2012 R2 : la post-installation ne s'exécutera pas.", "postSetup", "Sans objet si l'image contient déjà Windows Management Framework 4.0 ou 5.1.");
        }

        CheckChocolateyAddress(model, sink);
        CheckLaunch(model, sink);
        if (model.NeedsPostSetup && model.Launch == PostSetupLaunch.SetupComplete && context.Target?.Info is { } info && !string.IsNullOrWhiteSpace(info.EditionId))
        {
            var edition = info.EditionId.Trim();
            var server = (info.InstallationType ?? string.Empty).StartsWith("Server", StringComparison.OrdinalIgnoreCase)
                || edition.StartsWith("Server", StringComparison.OrdinalIgnoreCase);
            var enterprise = edition.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase)
                || edition.StartsWith("IoTEnterprise", StringComparison.OrdinalIgnoreCase);
            if (!server && !enterprise)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.OemKeySkipsSetupComplete, $"Édition {edition} : avec une clé OEM, Windows n'exécute pas SetupComplete.cmd et rien n'a lieu.", "postSetup.launch", "Le lancement automatique fonctionne avec toutes les clés. Trace de Windows : « will not run SetupComplete.cmd » dans %WINDIR%\\Panther\\UnattendGC\\setupact.log.");
            }
        }

        if (model.CleanupAnswerFiles
            && (model.NeedsFirstLogon
                || unattend.FirstLogonCommands.Any(c => c.Enabled)
                || context.Contributions.FirstLogonCommands.Count > 0
                || (unattend.Enabled && unattend.AutoLogon.Enabled)
                || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)))
        {
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.AnswerFileCleanupDeferred, "Avec AutoLogon ou FirstLogonCommands, le fichier de réponses est supprimé après la première ouverture de session.", "postSetup.cleanupAnswerFiles", $"La tâche planifiée {PostSetupPaths.DeferredTaskFullName} supprime ses copies une fois FirstLogon.ps1 terminé, au plus {PostSetupPlanner.AnswerFileCleanupGraceHours} heures après l'ouverture de session.");
        }

        if (model.NeedsPostSetup
            && (model.RebootWhenDone || model.SoftwareFor(PostSetupPhase.SetupComplete).Any())
            && unattend.Enabled
            && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)
            && model.Commands.Count == 0
            && unattend.FirstLogonCommands.Any(c => c.Enabled))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.FirstLogonCommandsCut, "Un redémarrage de la post-installation peut couper les commandes de première session.", "unattend.firstLogonCommands", "Intégrez le fichier de réponses à l'image : NTLike les lance alors lui-même, après les redémarrages.");
        }

        if (model.HasPhase(PostSetupPhase.FirstLogon))
        {
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.FirstLogonContext, "La phase FirstLogon a les droits du premier utilisateur qui ouvre une session.", "postSetup", "Une installation pour la machine exige un compte administrateur ; FirstLogon.ps1 note l'absence d'élévation dans son journal.");
        }
    }

    private static void CheckLaunch(PostSetupModel model, IssueSink sink)
    {
        if (!model.NeedsPostSetup)
        {
            return;
        }

        if (model.Launch == PostSetupLaunch.FirstLogon)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.WaitsForLogon, "La post-installation n'aura lieu que lorsqu'une personne ouvrira une session.", "postSetup.launch", "Jonction au domaine, client FOG et suppression des mots de passe attendent aussi cette session.");
        }

        if (model.Launch == PostSetupLaunch.BeforeOobe && (model.Software.Any(s => s.NeedsNetwork) || model.SystemHooks.Any(h => h.Hook.Stage != PostSetupHookStage.Early)))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.BeforeOobeNetwork, "Avant l'OOBE, le réseau peut manquer : téléchargements, jonction au domaine et client FOG peuvent échouer.", "postSetup.launch", "Windows n'a pas encore démarré tous ses services, et les comptes de l'OOBE n'existent pas. Les logiciels à télécharger sont repris plus tard.");
        }
    }

    private static void CheckChocolateyAddress(PostSetupModel model, IssueSink sink)
    {
        if (model.Software.Any(s => s.Item.Kind == SoftwareKind.Chocolatey)
            && ChocolateyAddressSeverity(model.ChocolateyBootstrapUrl) is { } severity)
        {
            sink.Add(
                severity,
                PostSetupIssueCodes.ChocolateyBootstrapNotHttps,
                severity == IssueSeverity.Error ? "Script de Chocolatey : adresse https sans identifiants attendue." : "Script de Chocolatey : adresse http, le script peut être modifié en chemin.",
                "postSetup.chocolateyBootstrapUrl");
        }
    }

    /// <summary>Vrai si un fichier de réponses de NTLike lance FirstLogon.ps1 ; signale les postes où la valeur RunOnce sera seule à le lancer.</summary>
    private static bool IsLaunchedByAnswerFile(PlanContext context, PostSetupModel model, UnattendOptions unattend, IssueSink sink)
    {
        if (!model.NeedsFirstLogon)
        {
            return false;
        }

        var generated = unattend.Enabled && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile);
        var embedded = generated && unattend.EmbedInImage;
        var onMedia = generated && unattend.WriteToMedia && context.MediaRoot is not null;
        var deployment = context.Preset.Deployment;
        var directDeployment = deployment is not null && (deployment.Fog.Enabled || deployment.Network.Enabled || deployment.Wds.Enabled);
        if (!embedded && !(onMedia && !directDeployment))
        {
            string reason;
            if (!unattend.Enabled)
            {
                reason = "le fichier de réponses est désactivé";
            }
            else if (!string.IsNullOrWhiteSpace(unattend.CustomAnswerFile))
            {
                reason = "un fichier de réponses personnalisé est utilisé tel quel";
            }
            else if (onMedia)
            {
                reason = "le fichier de réponses n'est écrit que sur le support alors qu'un déploiement FOG, WDS ou réseau applique l'image sans lui";
            }
            else
            {
                reason = "aucun fichier de réponses n'accompagne l'image (EmbedInImage et WriteToMedia désactivés ou source sans support)";
            }

            var both = onMedia ? " La commande FirstLogonCommands est aussi ajoutée ; FirstLogon.ps1 ne s'exécute qu'une fois." : string.Empty;
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.RunOnceFallback, "FirstLogon.ps1 ne s'exécute qu'à l'ouverture de session d'un administrateur.", "postSetup", $"Il est lancé par la valeur RunOnce « {PostSetupPaths.RunOnceValueName} » de la machine car {reason}.{both}");
        }

        return embedded || onMedia;
    }

    private static string ResolveLogDirectory(string? value, IssueSink sink)
    {
        var raw = (value ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.InvalidLogDirectory, $"Dossier des journaux vide : {PostSetupPaths.DefaultLogDirectory} est utilisé.", "postSetup.logDirectory");
            return PostSetupPaths.DefaultLogDirectory;
        }

        var path = NormalizeLogDirectory(raw);
        if (path is null)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.InvalidLogDirectory, $"Dossier des journaux invalide : {PostSetupPaths.DefaultLogDirectory} est utilisé.", "postSetup.logDirectory", $"Valeur : « {PowerShellLiteral.SingleLine(raw, 120)} ». Attendu : chemin local absolu en ASCII, sans & | < > ^ \" ni !.");
            return PostSetupPaths.DefaultLogDirectory;
        }

        return path;
    }

    /// <summary>
    /// Dossier des journaux utilisable par cmd.exe et PowerShell (dossiers connus remplacés par leur variable) ; null si la
    /// valeur est refusée : le dossier par défaut est alors utilisé.
    /// </summary>
    internal static string? NormalizeLogDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var path = WinPath.TrimTrailingSeparator(WinPath.Normalize(value.Trim()));
        path = MapKnownFolder(path, @"C:\Windows", "%SystemRoot%");
        path = MapKnownFolder(path, @"C:\ProgramData", "%ProgramData%");
        return IsCmdSafeLogDirectory(path) ? path : null;
    }

    private static string MapKnownFolder(string path, string folder, string variable)
    {
        if (path.Equals(folder, StringComparison.OrdinalIgnoreCase))
        {
            return variable;
        }

        return path.StartsWith(folder + @"\", StringComparison.OrdinalIgnoreCase) ? variable + path[folder.Length..] : path;
    }

    private static bool IsCmdSafeLogDirectory(string path)
    {
        if (WinPath.IsUnc(path) || path.Length > 200)
        {
            return false;
        }

        var drive = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';
        var variable = LogVariableRegex().Match(path);
        if (!drive && !(variable.Success && variable.Index == 0))
        {
            return false;
        }

        var withoutVariables = LogVariableRegex().Replace(path, "V");
        return withoutVariables.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '\\' or ':' or '.' or '_' or '-' or '(' or ')' or '+' or ',' or '=' or '#' or '@' or '$' or '~' or '[' or ']' or '{' or '}')
            && !withoutVariables.Contains("..", StringComparison.Ordinal)
            && withoutVariables.IndexOf(':', 2) < 0;
    }

    private static string ResolveLocalPath(PlanContext context, string source)
    {
        var expanded = WinPath.Normalize(ExpandTokens(context, source));

        // Sans image cible (aperçu), « {mount} » reste tel quel et désigne une racine.
        if (WinPath.IsRooted(expanded) || expanded.StartsWith("{mount}", StringComparison.OrdinalIgnoreCase))
        {
            return expanded;
        }

        var presetDirectory = string.IsNullOrWhiteSpace(context.Request.PresetDirectory)
            ? context.Layout.Root
            : WinPath.TrimTrailingSeparator(WinPath.Normalize(context.Request.PresetDirectory));
        return WinPath.Combine(presetDirectory, expanded);
    }

    /// <summary>Empreinte SHA-256 : 64 caractères hexadécimaux.</summary>
    internal static bool IsSha256(string value) => Sha256Regex().IsMatch(value.Trim());

    /// <summary>Identifiant de paquet winget ou Chocolatey accepté sur une ligne de commande.</summary>
    internal static bool IsPackageId(string value) => PackageIdRegex().IsMatch(value.Trim());

    /// <summary>Version de paquet winget ou Chocolatey acceptée sur une ligne de commande.</summary>
    internal static bool IsPackageVersion(string value) => VersionRegex().IsMatch(value.Trim());

    /// <summary>Adresse du script de Chocolatey : null si elle convient, avertissement en http, erreur si elle est inutilisable.</summary>
    internal static IssueSeverity? ChocolateyAddressSeverity(string? value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || uri.UserInfo.Length > 0)
        {
            return IssueSeverity.Error;
        }

        return uri.Scheme == Uri.UriSchemeHttp ? IssueSeverity.Warning : null;
    }

    /// <summary>Racine d'un lecteur ou d'un partage : « copyWholeFolder » en copierait tout le contenu.</summary>
    internal static bool IsRootFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return true;
        }

        // C:\ ou \\serveur\partage : GetDirectoryName renvoie null pour une racine.
        var trimmed = WinPath.TrimTrailingSeparator(folder);
        return trimmed.Length <= 2 || WinPath.GetDirectoryName(trimmed) is null;
    }

    /// <summary>Développe les jetons ; sans image cible (aperçu hors construction), <c>{mount}</c> reste tel quel.</summary>
    private static string ExpandTokens(PlanContext context, string value)
    {
        if (context.Target is not null || !value.Contains("{mount}", StringComparison.OrdinalIgnoreCase))
        {
            return context.ExpandTokens(value);
        }

        return string.Join("{mount}", MountTokenRegex().Split(value).Select(context.ExpandTokens));
    }

    private static bool UsesBuildTimeToken(string source) =>
        BuildTimeTokens.Any(t => source.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeUrl(string source) => source.Contains("://", StringComparison.Ordinal);

    private static bool HasBom(byte[] bytes) =>
        (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        || (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)));

    /// <summary>Indique si un script ou une ligne de commande semble lancer sysprep.exe (heuristique sur le texte).</summary>
    internal static bool LaunchesSysprep(string text) => SysprepRegex().IsMatch(text);

    /// <summary>
    /// Signale un script ou un logiciel de la phase SetupComplete (compte SYSTEM) qui semble lancer sysprep.exe : Microsoft ne
    /// prend pas en charge Sysprep sous le compte système local (Windows 11 24H2/25H2, Windows Server 2025).
    /// </summary>
    private static void CheckSysprep(PostSetupPhase phase, string text, string label, string path, IssueSink sink)
    {
        if (phase == PostSetupPhase.SetupComplete && LaunchesSysprep(text))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SysprepAsSystem, $"{label} : sysprep.exe ne doit pas être lancé sous le compte SYSTEM.", path, "Microsoft ne le prend pas en charge : des paquets AppX ne sont pas inscrits, puis explorer.exe et Paramètres peuvent échouer (Windows 11 24H2 et 25H2, Server 2025). Lancez Sysprep depuis une session d'administrateur.");
        }
    }

    /// <summary>Texte d'un script local pour une recherche de mots ASCII (UTF-16 si BOM, sinon octet par octet).</summary>
    private static string DecodeForScan(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return Encoding.Latin1.GetString(bytes);
    }

    internal static string DefaultExtension(SoftwareKind kind) => kind switch
    {
        SoftwareKind.Msi => ".msi",
        SoftwareKind.Msix => ".msix",
        SoftwareKind.PowerShell => ".ps1",
        SoftwareKind.Command => ".cmd",
        SoftwareKind.Registry => ".reg",
        _ => ".exe",
    };

    internal static string[] ExpectedExtensions(SoftwareKind kind) => kind switch
    {
        SoftwareKind.Msi => [".msi", ".msp"],
        SoftwareKind.Exe => [".exe"],
        SoftwareKind.Msix => [".msix", ".msixbundle", ".appx", ".appxbundle"],
        SoftwareKind.PowerShell => [".ps1"],
        SoftwareKind.Command => [".cmd", ".bat", ".exe", ".com"],
        SoftwareKind.Registry => [".reg"],
        _ => [],
    };

    internal static string StageLabel(PostSetupHookStage stage) => stage switch
    {
        PostSetupHookStage.Early => "début",
        PostSetupHookStage.BeforeSoftware => "avant les logiciels",
        PostSetupHookStage.AfterSoftware => "après les logiciels",
        _ => "fin",
    };

    [GeneratedRegex("^[0-9A-Fa-f]{64}$")]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,127}$")]
    private static partial Regex PackageIdRegex();

    [GeneratedRegex("^(9[A-Z0-9]{11}|XP[A-Z0-9]{10})$")]
    private static partial Regex MsStoreIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_\-]{0,63}$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex("%[A-Za-z_][A-Za-z0-9_()]*%")]
    private static partial Regex LogVariableRegex();

    [GeneratedRegex(@"\{mount\}", RegexOptions.IgnoreCase)]
    private static partial Regex MountTokenRegex();

    [GeneratedRegex(@"\bsysprep\.exe\b|\bsysprep[""']?\s+[/-](?:generalize|oobe|audit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SysprepRegex();

    /// <summary>Collecte des problèmes, sans doublon.</summary>
    private sealed class IssueSink(List<ValidationIssue> issues)
    {
        public void Add(IssueSeverity severity, string code, string message, string? path = null, string? detail = null)
        {
            if (issues.Any(i => i.Severity == severity && i.Code == code && i.Message == message && i.Path == path))
            {
                return;
            }

            issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
        }
    }
}
