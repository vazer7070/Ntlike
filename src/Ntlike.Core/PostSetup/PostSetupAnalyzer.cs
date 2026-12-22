using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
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

    public static PostSetupModel Analyze(PlanContext context, List<ValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(issues);
        var options = context.Preset.PostSetup ?? new PostSetupOptions();
        var softwareCandidates = (options.Software ?? [])
            .Select((item, index) => (item, index))
            .Where(x => x.item is { Enabled: true })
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
        var sink = new IssueSink(issues);

        var model = new PostSetupModel
        {
            PresetName = string.IsNullOrWhiteSpace(context.Preset.Name) ? "NTLike" : context.Preset.Name.Trim(),
            Timestamp = context.Timestamp,
            LogDirectory = otherWork || cleanup ? ResolveLogDirectory(options.LogDirectory, sink) : PostSetupPaths.DefaultLogDirectory,
            WaitForNetwork = options.WaitForNetwork,
            NetworkTimeoutSeconds = Math.Clamp(options.NetworkTimeoutSeconds, 0, 86_400),
            CleanupAnswerFiles = cleanup,
            DeletePayload = options.DeletePayloadWhenDone,
            RebootWhenDone = rebootWhenDone,
            WingetUseClientModule = options.WingetUseClientModule,
            ChocolateyBootstrapUrl = (options.ChocolateyBootstrapUrl ?? string.Empty).Trim(),
            HasCandidates = hasCandidates,
        };

        var number = 0;
        foreach (var (item, index) in softwareCandidates)
        {
            number++;
            var planned = AnalyzeSoftware(context, model, item, index, number, sink);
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

        AddHooks(model.SystemHooks, contributions.SetupCompleteHooks, user: false, sink);
        AddHooks(model.UserHooks, contributions.UserFirstLogonHooks, user: true, sink);
        CheckGlobalRules(context, model, unattend, sink);
        model.FirstLogonCarrier = ChooseFirstLogonCarrier(context, model, unattend, sink);
        return model;
    }

    private static PlannedSoftware? AnalyzeSoftware(PlanContext context, PostSetupModel model, SoftwareItem item, int index, int number, IssueSink sink)
    {
        var path = $"postSetup.software[{index}]";
        var name = PowerShellLiteral.SingleLine(item.Name, 120);
        if (name.Length == 0)
        {
            name = "Logiciel " + number.ToString(CultureInfo.InvariantCulture);
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.MissingName, $"Logiciel sans nom : « {name} » est utilisé dans les journaux.", path + ".name");
        }

        var key = PostSetupNames.Key(number, item.Name, "logiciel");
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
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.UnlimitedTimeout, $"{label} : délai illimité ; un programme d'installation bloqué (fenêtre invisible en attente) bloquerait toute la post-installation.", path + ".timeoutMinutes");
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
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.InvalidPackageId, $"{label} : identifiant de paquet {manager} invalide « {packageId} » (lettres, chiffres, « . », « _ », « + » et « - » uniquement).", path + ".packageId");
                return null;
            }

            if (item.Kind == SoftwareKind.Winget && MsStoreIdRegex().IsMatch(packageId))
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.MsStoreId, $"{label} : « {packageId} » ressemble à un identifiant de la source msstore, inutilisable en SYSTEM ; NTLike interroge uniquement la source winget.", path + ".packageId");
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
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ArgumentsIgnored, $"{label} : l'empreinte SHA-256 est ignorée pour un paquet {manager} (le gestionnaire vérifie lui-même ses téléchargements).", path + ".sha256");
            }

            if (item.Phase != PostSetupPhase.SetupComplete && !IsPerUserPackage(item))
            {
                var detail = item.Kind == SoftwareKind.Winget
                    ? item.Phase == PostSetupPhase.EveryUserFirstLogon
                        ? "winget installe alors pour l'utilisateur (--scope user) et retarde son ouverture de session"
                        : "winget peut ne pas être encore enregistré pour le premier utilisateur"
                    : "Chocolatey exige des droits d'administrateur";
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.PackageManagerInUserContext, $"{label} : paquet {manager} exécuté dans le contexte de l'utilisateur ({detail}) ; préférez la phase SetupComplete.", path + ".phase");
            }

            return new PlannedSoftware
            {
                Item = item,
                Index = index,
                Key = key,
                DisplayName = name,
                SuccessExitCodes = codes,
                Sha256 = null,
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
                    sink.Add(IssueSeverity.Error, PostSetupIssueCodes.CommandWithoutCommandLine, $"{label} : une commande exige une source (.cmd, .bat, .exe) ou une ligne de commande dans Arguments.", path + ".arguments");
                    return null;
                }

                CheckKindRules(model, item, label, path, arguments, sink);
                CheckSysprep(item.Phase, arguments, label, path + ".arguments", sink);
                return valid
                    ? new PlannedSoftware { Item = item, Index = index, Key = key, DisplayName = name, SuccessExitCodes = codes }
                    : null;
            }

            sink.Add(IssueSeverity.Error, PostSetupIssueCodes.SourceRequired, $"{label} : source obligatoire (fichier local ou URL https) pour le type {item.Kind}.", path + ".source");
            return null;
        }

        string? localSource = null;
        string? url = null;
        string? displayUrl = null;
        string fileName;
        if (LooksLikeUrl(source))
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.SourceNotHttps, $"{label} : seules les URL https sont acceptées.", path + ".source");
                return null;
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.UrlWithCredentials, $"{label} : l'URL contient des identifiants ; ils seraient écrits en clair dans l'image.", path + ".source");
                return null;
            }

            if (item.CopyWholeFolder)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.CopyWholeFolderWithUrl, $"{label} : CopyWholeFolder est ignoré pour une URL (seul le fichier est téléchargé).", path + ".copyWholeFolder");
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
                sink.Add(IssueSeverity.Error, PostSetupIssueCodes.CopyWholeFolderRoot, $"{label} : CopyWholeFolder copierait toute la racine « {WinPath.GetDirectoryName(localSource) ?? localSource} » ; placez l'installateur et ses fichiers dans un dossier dédié.", path + ".copyWholeFolder");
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
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.UnexpectedExtension, $"{label} : extension « {extension} » inattendue pour le type {item.Kind} (attendu : {string.Join(", ", expected)}).", path + ".source");
        }

        CheckKindRules(model, item, label, path, arguments, sink);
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
        };
    }

    /// <summary>Paquet winget que le catalogue dit installable seulement par utilisateur : sa phase utilisateur est la bonne.</summary>
    private static bool IsPerUserPackage(SoftwareItem item) =>
        item is { Kind: SoftwareKind.Winget, Phase: PostSetupPhase.EveryUserFirstLogon }
        && SoftwareCatalog.Find(item.CatalogId) is { PerUser: true } entry
        && string.Equals(entry.WingetId, item.PackageId?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static void CheckKindRules(PostSetupModel model, SoftwareItem item, string label, string path, string? arguments, IssueSink sink)
    {
        switch (item.Kind)
        {
            case SoftwareKind.Exe when arguments is null:
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ExeWithoutArguments, $"{label} : programme d'installation .exe sans arguments silencieux ; sans interface visible, il peut rester bloqué jusqu'au délai maximal.", path + ".arguments");
                break;
            case SoftwareKind.Msi when arguments is not null && MsiRedundantSwitches.Any(s => (arguments + " ").Contains(s, StringComparison.OrdinalIgnoreCase)):
                sink.Add(IssueSeverity.Info, PostSetupIssueCodes.RedundantMsiArguments, $"{label} : NTLike ajoute déjà « /i <fichier> /qn /norestart /l*v <journal> » ; Arguments ne doit contenir que des propriétés MSI (ex. ALLUSERS=1).", path + ".arguments");
                break;
            case SoftwareKind.Msix when arguments is not null:
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ArgumentsIgnored, $"{label} : les arguments sont ignorés pour un paquet MSIX.", path + ".arguments");
                break;
        }

        if (item.Kind == SoftwareKind.Msix && item.Phase != PostSetupPhase.SetupComplete)
        {
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.MsixPerUser, $"{label} : hors SetupComplete, le paquet MSIX est installé pour l'utilisateur courant (provisionné seulement si le script est élevé).", path + ".phase");
        }

        if (item.Phase == PostSetupPhase.EveryUserFirstLogon && item.Kind is SoftwareKind.Msi or SoftwareKind.Exe)
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ElevationRequiredForEveryUser, $"{label} : la phase « chaque utilisateur » s'exécute sans élévation ; seule une installation par utilisateur peut réussir.", path + ".phase");
        }
    }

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
        var extension = item.Kind == ScriptKind.Cmd ? ".cmd" : ".ps1";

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
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SecretForEveryUser, $"{label} : script sensible exécuté pour chaque utilisateur ; il reste sur le poste, lisible par tous les utilisateurs.", path + ".containsSecret");
        }

        var hasContent = !string.IsNullOrEmpty(item.Content);
        var hasPath = !string.IsNullOrWhiteSpace(item.Path);
        if (hasContent)
        {
            if (hasPath)
            {
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ScriptPathAndContent, $"{label} : Path et Content sont renseignés ; le contenu en ligne est utilisé.", path + ".path");
            }

            var content = PowerShellLiteral.NormalizeNewLines(item.Content!);
            CheckSysprep(item.Phase, content, label, path + ".content", sink);
            var encoding = TextFileEncoding.Utf8Bom;
            if (item.Kind == ScriptKind.Cmd)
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
                    sink.Add(IssueSeverity.Info, PostSetupIssueCodes.CmdUtf8, $"{label} : script .cmd non ASCII, écrit en UTF-8 précédé de « chcp 65001 » (comportement de cmd.exe non garanti ; préférez PowerShell pour du texte accentué).", path + ".content");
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
            };
        }

        if (!hasPath)
        {
            sink.Add(IssueSeverity.Error, PostSetupIssueCodes.ScriptWithoutContent, $"{label} : ni chemin (Path) ni contenu (Content).", path);
            return null;
        }

        var source = ResolveLocalPath(context, item.Path!.Trim());
        var sourceExtension = WinPath.GetExtension(source).ToLowerInvariant();
        var expected = item.Kind == ScriptKind.Cmd ? new[] { ".cmd", ".bat" } : [".ps1"];
        if (!expected.Contains(sourceExtension))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ScriptKindMismatch, $"{label} : extension « {sourceExtension} » incohérente avec le type {item.Kind} ; le fichier est exécuté comme {(item.Kind == ScriptKind.Cmd ? "script cmd" : "script PowerShell")}.", path + ".kind");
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
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.ScriptWithoutBom, $"{label} : script non ASCII sans BOM ; Windows PowerShell 5.1 le lira en ANSI (enregistrez-le en UTF-8 avec BOM).", path + ".path");
            }

            if (bytes is not null)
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
                sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SecretForEveryUser, $"L'extrait par utilisateur « {label} » contient un secret : il reste sur le poste, lisible par tous les utilisateurs.");
            }

            var folder = user ? PostSetupPaths.UserHooksFolder : PostSetupPaths.SecretsFolder;
            target.Add(new PlannedHook
            {
                Hook = hook,
                Key = key,
                DisplayName = $"Extrait ({StageLabel(hook.Stage)}) : {label}",
                Code = PowerShellLiteral.NormalizeNewLines(hook.PowerShell).TrimEnd('\r', '\n'),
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
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.NetworkWithoutWait, "Des logiciels dépendent du réseau (winget, Chocolatey ou téléchargement) alors que l'attente du réseau est désactivée : ils peuvent échouer si le réseau n'est pas prêt.", "postSetup.waitForNetwork");
        }

        var winget = model.Software.Where(s => s.Item.Kind == SoftwareKind.Winget).ToList();
        if (winget.Any(s => s.Phase == PostSetupPhase.SetupComplete))
        {
            var method = model.WingetUseClientModule
                ? "le module Microsoft.WinGet.Client (méthode prise en charge), puis winget.exe"
                : "winget.exe lancé depuis son dossier WindowsApps (méthode de terrain, non prise en charge par Microsoft ; activez WingetUseClientModule pour la méthode officielle)";
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.WingetAsSystem, $"winget en SYSTEM : NTLike utilise {method} ; un paquet qui échoue faute de réseau ou d'App Installer prêt est reporté à la tâche planifiée {PostSetupPaths.DeferredTaskFullName}.", "postSetup.software");
        }

        if (winget.Count > 0 && context.Target?.Build is { } build && (build == 20348 || build < 17763))
        {
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.WingetUnsupportedBuild, $"winget n'est pas pris en charge sur la build {build} (Windows Server 2022 ou Windows 10 antérieur à 1809) : les paquets winget échoueront probablement.", "postSetup.software");
        }

        if (model.Software.Any(s => s.Item.Kind == SoftwareKind.Chocolatey)
            && !IsSafeHttpsUrl(model.ChocolateyBootstrapUrl))
        {
            sink.Add(IssueSeverity.Error, PostSetupIssueCodes.ChocolateyBootstrapNotHttps, "L'URL du script d'installation de Chocolatey doit être une URL https sans identifiants.", "postSetup.chocolateyBootstrapUrl");
        }

        if (model.NeedsPostSetup && context.Target?.Info is { } info && !string.IsNullOrWhiteSpace(info.EditionId))
        {
            var edition = info.EditionId.Trim();
            var server = (info.InstallationType ?? string.Empty).StartsWith("Server", StringComparison.OrdinalIgnoreCase)
                || edition.StartsWith("Server", StringComparison.OrdinalIgnoreCase);
            var enterprise = edition.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase)
                || edition.StartsWith("IoTEnterprise", StringComparison.OrdinalIgnoreCase);
            if (!server && !enterprise)
            {
                sink.Add(IssueSeverity.Info, PostSetupIssueCodes.OemKeySkipsSetupComplete, $"Édition {edition} : Windows n'exécute pas SetupComplete.cmd quand la clé de produit utilisée relève du canal OEM (éditions clientes hors Enterprise ; non vérifié pour une clé OEM inscrite dans le microprogramme, MSDM). Les clés de vente au détail, MAK et KMS clientes (GVLK) ne sont pas concernées : installez avec l'une d'elles et appliquez la clé OEM ensuite. « will not run SetupComplete.cmd » dans %WINDIR%\\Panther\\UnattendGC\\setupact.log signale ce cas.");
            }
        }

        if (model.CleanupAnswerFiles
            && (model.NeedsFirstLogon
                || unattend.FirstLogonCommands.Count > 0
                || context.Contributions.FirstLogonCommands.Count > 0
                || (unattend.Enabled && unattend.AutoLogon.Enabled)
                || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)))
        {
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.AnswerFileCleanupDeferred, $"Si le fichier de réponses contient des commandes FirstLogonCommands ou une ouverture de session automatique (AutoLogon), ses copies sont supprimées après la première ouverture de session par la tâche planifiée {PostSetupPaths.DeferredTaskFullName} : une fois FirstLogon.ps1 terminé quand il le lance (au plus {PostSetupPlanner.AnswerFileCleanupGraceHours} heures après l'ouverture de session constatée).", "postSetup.cleanupAnswerFiles");
        }

        if (model.NeedsFirstLogon)
        {
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.FirstLogonContext, "La phase FirstLogon s'exécute avec les droits du premier utilisateur qui ouvre une session : les installations pour la machine exigent un compte administrateur (FirstLogon.ps1 signale l'absence d'élévation dans son journal).", "postSetup");
        }
    }

    private static FirstLogonCarrier ChooseFirstLogonCarrier(PlanContext context, PostSetupModel model, UnattendOptions unattend, IssueSink sink)
    {
        if (!model.NeedsFirstLogon)
        {
            return FirstLogonCarrier.None;
        }

        var generated = unattend.Enabled && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile);
        var embedded = generated && unattend.EmbedInImage;
        var onMedia = generated && unattend.WriteToMedia && context.MediaRoot is not null;
        var deployment = context.Preset.Deployment;
        var directDeployment = deployment is not null && (deployment.Fog.Enabled || deployment.Network.Enabled || deployment.Wds.Enabled);
        var carrier = FirstLogonCarrier.None;
        if (embedded || onMedia)
        {
            carrier |= FirstLogonCarrier.AnswerFile;
        }

        if (!embedded && !(onMedia && !directDeployment))
        {
            carrier |= FirstLogonCarrier.RunOnce;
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

            var both = (carrier & FirstLogonCarrier.AnswerFile) != 0
                ? " La commande FirstLogonCommands est aussi ajoutée ; FirstLogon.ps1 ne s'exécute qu'une fois."
                : string.Empty;
            sink.Add(IssueSeverity.Info, PostSetupIssueCodes.RunOnceFallback, $"FirstLogon.ps1 est lancé par la valeur RunOnce « {PostSetupPaths.RunOnceValueName} » de la machine car {reason} : elle ne s'exécute qu'à l'ouverture de session d'un administrateur.{both}", "postSetup");
        }

        return carrier;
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
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.InvalidLogDirectory, $"Dossier des journaux invalide « {PowerShellLiteral.SingleLine(raw, 120)} » (chemin local absolu, caractères ASCII sans « & | < > ^ \" ! ») : {PostSetupPaths.DefaultLogDirectory} est utilisé.", "postSetup.logDirectory");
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

    /// <summary>URL https sans identifiants (<c>https://utilisateur:mot-de-passe@…</c> serait écrit en clair dans l'image).</summary>
    internal static bool IsSafeHttpsUrl(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.UserInfo);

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
            sink.Add(IssueSeverity.Warning, PostSetupIssueCodes.SysprepAsSystem, $"{label} semble lancer sysprep.exe dans la phase SetupComplete, donc sous le compte SYSTEM. Microsoft ne prend pas en charge Sysprep sous le compte système local (Windows 11 24H2/25H2, Windows Server 2025 : l'inscription de certains paquets AppX est ignorée, explorer.exe et Paramètres peuvent ensuite échouer). Lancez Sysprep depuis une session d'administrateur élevée.", path);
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
        _ => ".exe",
    };

    internal static string[] ExpectedExtensions(SoftwareKind kind) => kind switch
    {
        SoftwareKind.Msi => [".msi", ".msp"],
        SoftwareKind.Exe => [".exe"],
        SoftwareKind.Msix => [".msix", ".msixbundle", ".appx", ".appxbundle"],
        SoftwareKind.PowerShell => [".ps1"],
        SoftwareKind.Command => [".cmd", ".bat", ".exe", ".com"],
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
        public void Add(IssueSeverity severity, string code, string message, string? path = null)
        {
            if (issues.Any(i => i.Severity == severity && i.Code == code && i.Message == message && i.Path == path))
            {
                return;
            }

            issues.Add(new ValidationIssue(severity, code, message) { Path = path });
        }
    }
}
