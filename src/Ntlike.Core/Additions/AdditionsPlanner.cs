using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Files;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Additions;

/// <summary>
/// Ajouts à l'édition montée (<c>additions</c>, <c>settings.appearance</c>) : écrits hors ligne quand Windows le permet, sinon
/// confiés à la post-installation (<see cref="PlanContributions.SetupCompleteHooks"/>).
/// </summary>
public static partial class AdditionsPlanner
{
    /// <summary>Sous-dossier de la charge utile (<c>Windows\Setup\NTLike\Additions</c>), vidé par les extraits de post-installation.</summary>
    public const string PayloadFolder = "Additions";

    /// <summary>Dossier des images utilisées par les réglages d'apparence, dans l'image et sur le poste.</summary>
    public const string PicturesInImage = @"Windows\Web\NTLike";

    private const string PublicDesktop = @"Users\Public\Desktop";
    private const string StartMenu = @"ProgramData\Microsoft\Windows\Start Menu\Programs";

    /// <summary>Étapes de l'édition courante, après les fichiers du preset et avant le domaine.</summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Target is { Kind: ImageTargetKind.Install } target ? new Builder(context, target).Build() : [];
    }

    private sealed partial class Builder(PlanContext context, ImageTarget target)
    {
        private readonly RegistryPlanner.OperationBatch _registry = new(context);
        private readonly List<PlanAction> _registryActions = [];
        private readonly List<PlanAction> _files = [];

        /// <summary>Mots de passe des certificats, écrits dans leur extrait.</summary>
        private readonly List<string> _hookSecrets = [];
        private readonly List<object?> _binaries = [];
        private readonly SortedSet<string> _restricted = new(StringComparer.Ordinal);

        public IReadOnlyList<PlanStep> Build()
        {
            if (context.Preset.Additions is { } additions)
            {
                AddCertificates(additions.Certificates ?? []);
                AddWifi(additions.WifiProfiles ?? []);
                AddNetworkAdapters(additions.NetworkAdapters ?? []);
                AddProxy(additions.Proxy);
                AddNetworkDrives(additions.NetworkDrives ?? []);
                AddHosts(additions.Hosts ?? []);
                foreach (var (rule, path) in Valid(additions.FirewallRules, "firewallRules", r => r.Enabled, AdditionChecks.Firewall))
                {
                    _registry.Add([FirewallRules.ToOperation(rule)], path, comment: "Pare-feu : " + ShortText.Cut(rule.Name));
                }

                AddVariables(additions.EnvironmentVariables ?? []);
                foreach (var (service, path) in Valid(additions.Services, "services", s => s.Enabled, AdditionChecks.Service))
                {
                    _registry.Add(ServiceOperations(service), path, forwardSlashIsSeparator: false, comment: "Service " + service.Name);
                }

                AddTasks(additions.Tasks ?? []);
                AddShortcuts(additions.Shortcuts ?? []);
                AddFonts(additions.Fonts ?? []);
                AddPrinters(additions.Printers ?? []);
                AddPolicies(additions.Policies ?? []);
                AddPower(additions.Power);
            }

            AddAppearance(context.Preset.Settings?.Appearance);
            return Steps();
        }

        private List<PlanStep> Steps()
        {
            var steps = new List<PlanStep>();
            if (_binaries.Count > 0)
            {
                _files.Add(ImageScripts.Create("Écrire les raccourcis", "Additions/WriteFiles.ps1", ("NtlFiles", _binaries)));
            }

            if (_files.Count > 0)
            {
                foreach (var folder in _restricted.Reverse())
                {
                    _files.InsertRange(0, RestrictedFolder(context.InImage(PayloadConventions.InImage(PayloadFolder, folder))));
                }

                steps.Add(new PlanStep
                {
                    Id = context.StepId("additions.files"),
                    Title = "Ajouts à Windows : fichiers",
                    Phase = PlanPhase.Files,
                    TargetLabel = target.Label,
                    Actions = _files,
                });
            }

            if (_registry.UserClasses.Count > 0)
            {
                context.Contributions.UserFirstLogonHooks.Add(UserClassesHookBuilder.CreateHook(_registry.UserClasses, order: 10));
            }

            var hives = new SortedSet<OfflineHiveKind>(_registry.Hives);
            var body = new List<PlanAction>();
            if (_registry.Offline.Count > 0)
            {
                body.Add(new ApplyRegistryAction(_registry.Offline) { Description = $"Écrire {_registry.Offline.Count.ToString(CultureInfo.InvariantCulture)} opération(s) de registre" });
            }

            if (_registryActions.Count > 0)
            {
                hives.Add(OfflineHiveKind.System);
                body.AddRange(_registryActions);
            }

            if (body.Count > 0)
            {
                steps.Add(RegistryPlanner.BuildHiveStep(context, target, "additions.registry", "Ajouts à Windows : registre", PlanPhase.Registry, hives, body, scope: null));
            }

            return steps;
        }

        private void AddCertificates(IReadOnlyList<CertificateAddition> items)
        {
            var deferred = new List<object?>();
            var secret = false;
            foreach (var (item, path) in Valid(items, "certificates", c => c.Enabled, AdditionChecks.Certificate))
            {
                if (Source(item.Path, path + ".path") is not { } source)
                {
                    continue;
                }

                var name = WinPath.GetFileName(source);
                var pfx = AdditionChecks.IsPfx(source);
                var content = context.Inputs.TryReadBytes(source);
                if (!pfx && content is not null)
                {
                    try
                    {
                        _registry.Add(CertificateFiles.Read(content).Select(der => CertificateFiles.ToOperation(der, item.Store)), path, comment: "Certificat " + name);
                    }
                    catch (CryptographicException)
                    {
                        Report(IssueSeverity.Error, AdditionIssues.FileInvalid, $"Certificat illisible : {ShortText.Path(name)}", path + ".path");
                    }

                    continue;
                }

                string? password = null;
                if (pfx && item.Password is { IsEmpty: false })
                {
                    password = context.ResolveSecret(item.Password, "Mot de passe de " + name, path + ".password");
                    if (password is null)
                    {
                        continue;
                    }
                }

                if (pfx && content is not null && !IsPlaceholder(password) && !CertificateFiles.CanOpenPfx(content, password))
                {
                    Report(IssueSeverity.Warning, AdditionIssues.SecretInvalid, $"{ShortText.Path(name, 60)} ne s'ouvre pas avec ce mot de passe.", path + ".password");
                }

                var file = Payload("Certificates", deferred.Count, WinPath.GetExtension(source));
                _files.Add(new CopyAction(source, context.InImage(file.InImage)) { Description = "Certificat " + name, Sensitive = pfx });
                Restrict("Certificates", pfx);
                deferred.Add(new PsObject(
                    ("Label", name),
                    ("File", file.Name),
                    ("Store", item.Store == CertificateStoreKind.IntermediateAuthority ? "CA" : item.Store == CertificateStoreKind.Personal ? "My" : item.Store.ToString()),
                    ("Pfx", pfx),
                    ("Password", password)));
                secret |= password is not null;
                _hookSecrets.AddRange(new[] { password }.OfType<string>());
            }

            Hook("Certificats", "Certificates", order: 10, secret, ("ntlCertificates", deferred));
        }

        private void AddWifi(IReadOnlyList<WifiProfileAddition> items)
        {
            var profiles = new List<object?>();
            foreach (var (item, path) in Valid(items, "wifiProfiles", w => w.Enabled, AdditionChecks.Wifi))
            {
                var file = Payload("Wifi", profiles.Count, ".xml");
                string label;
                if (!string.IsNullOrWhiteSpace(item.ProfileFile))
                {
                    if (Source(item.ProfileFile, path + ".profileFile") is not { } source)
                    {
                        continue;
                    }

                    label = WinPath.GetFileName(source);
                    var text = context.Inputs.TryReadText(source);
                    if (text is not null && WifiProfiles.CheckXml(text) is { } problem)
                    {
                        Report(IssueSeverity.Error, AdditionIssues.FileInvalid, $"{ShortText.Path(label)} : {problem}.", path + ".profileFile");
                        continue;
                    }

                    if (text is not null && WifiProfiles.HasUnreadableKey(text))
                    {
                        context.AddOnce(new ValidationIssue(IssueSeverity.Warning, AdditionIssues.WifiKeyUnreadable, $"Clé Wi-Fi illisible sur un autre poste : {ShortText.Path(label, 60)}")
                        {
                            Path = path + ".profileFile",
                            Detail = "Le poste d'origine a chiffré la clé. Exportez le profil avec « netsh wlan export profile key=clear ».",
                        });
                    }

                    var secret = text is null || WifiProfiles.ContainsKey(text);
                    _files.Add(new CopyAction(source, context.InImage(file.InImage)) { Description = "Profil Wi-Fi " + label, Sensitive = secret });
                    Restrict("Wifi", secret);
                }
                else
                {
                    label = item.Ssid;
                    string? key = null;
                    if (item.Security != WifiSecurity.Open)
                    {
                        key = context.ResolveSecret(item.Key, "Clé du réseau Wi-Fi " + item.Ssid, path + ".key");
                        if (key is null)
                        {
                            continue;
                        }

                        if (!IsPlaceholder(key) && !WifiProfiles.IsKey(key, item.Security))
                        {
                            Report(IssueSeverity.Error, AdditionIssues.SecretInvalid, $"Clé Wi-Fi de {ShortText.Quote(item.Ssid)} : 8 à 63 caractères ASCII attendus.", path + ".key");
                            continue;
                        }
                    }

                    _files.Add(new WriteTextFileAction(context.InImage(file.InImage), WifiProfiles.BuildXml(item, key))
                    {
                        Description = "Profil Wi-Fi " + label,
                        Encoding = TextFileEncoding.Utf8,
                        Sensitive = key is not null,
                    });
                    Restrict("Wifi", key is not null);
                }

                profiles.Add(new PsObject(("Label", label), ("File", file.Name)));
            }

            Hook("Profils Wi-Fi", "Wifi", order: 20, secret: false, ("ntlProfiles", profiles));
        }

        private void AddHosts(IReadOnlyList<HostsEntry> items)
        {
            var pairs = HostsFile.Pairs(Valid(items, "hosts", h => h.Enabled, AdditionChecks.Hosts).Select(v => v.Item));
            if (pairs.Count > 0)
            {
                _files.Add(ImageScripts.Create(
                    "Compléter le fichier hosts",
                    "Additions/Hosts.ps1",
                    ("NtlMount", target.MountDirectory),
                    ("NtlHosts", pairs.Select(p => new PsObject(("Address", p.Address), ("Name", p.Name))).ToList())));
            }
        }

        private void AddVariables(IReadOnlyList<EnvironmentVariableAddition> items)
        {
            const string Key = @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
            var appended = new List<object?>();
            foreach (var (item, path) in Valid(items, "environmentVariables", v => v.Enabled, AdditionChecks.Variable))
            {
                var name = item.Name.Trim();
                var value = item.Value ?? string.Empty;
                switch (item.Mode)
                {
                    case EnvironmentVariableMode.Append:
                        appended.Add(new PsObject(("Name", name), ("Value", value.Trim())));
                        break;
                    case EnvironmentVariableMode.Remove:
                        _registry.Add([RegistryOperation.DeleteValue(Key, name)], path, comment: "Variable d'environnement");
                        break;
                    default:
                        var type = value.Contains('%', StringComparison.Ordinal) || name.Equals("Path", StringComparison.OrdinalIgnoreCase) ? RegistryValueType.ExpandString : RegistryValueType.String;
                        _registry.Add([RegistryOperation.SetString(Key, name, value, type)], path, comment: "Variable d'environnement");
                        break;
                }
            }

            if (appended.Count > 0)
            {
                _registryActions.Add(ImageScripts.Create(
                    "Compléter les variables d'environnement",
                    "Additions/AppendVariables.ps1",
                    ("NtlSystemHive", OfflineHives.MountKeyName(OfflineHiveKind.System)),
                    ("NtlVariables", appended)));
            }
        }

        private static List<RegistryOperation> ServiceOperations(ServiceAddition item)
        {
            var key = @"HKLM\SYSTEM\CurrentControlSet\Services\" + item.Name;
            var driver = AdditionChecks.IsDriver(item);
            var command = driver ? AdditionChecks.DriverPath(item.CommandLine) : item.CommandLine.Trim();
            var operations = new List<RegistryOperation>
            {
                RegistryOperation.SetDword(key, "Type", driver ? 1u : 0x10u),
                RegistryOperation.SetDword(key, "Start", item.StartMode == ServiceStartMode.AutomaticDelayed ? 2u : (uint)item.StartMode),
                RegistryOperation.SetDword(key, "ErrorControl", 1),
                RegistryOperation.SetString(key, "ImagePath", command, RegistryValueType.ExpandString),
                RegistryOperation.SetString(key, "DisplayName", string.IsNullOrWhiteSpace(item.DisplayName) ? item.Name : item.DisplayName.Trim()),
            };
            if (item.StartMode == ServiceStartMode.AutomaticDelayed)
            {
                operations.Add(RegistryOperation.SetDword(key, "DelayedAutostart", 1));
            }

            if (!driver)
            {
                operations.Add(RegistryOperation.SetString(key, "ObjectName", item.Account switch
                {
                    ServiceAccount.LocalService => @"NT AUTHORITY\LocalService",
                    ServiceAccount.NetworkService => @"NT AUTHORITY\NetworkService",
                    _ => "LocalSystem",
                }));
            }

            if (!string.IsNullOrWhiteSpace(item.Description))
            {
                operations.Add(RegistryOperation.SetString(key, "Description", item.Description.Trim()));
            }

            if (item.DependsOn is { Count: > 0 })
            {
                operations.Add(RegistryOperation.SetString(key, "DependOnService", string.Join('\n', item.DependsOn), RegistryValueType.MultiString));
            }

            return operations;
        }

        private void AddTasks(IReadOnlyList<ScheduledTaskAddition> items)
        {
            var tasks = new List<object?>();
            foreach (var (item, path) in Valid(items, "tasks", t => t.Enabled, AdditionChecks.Task))
            {
                var (folder, name) = ScheduledTasks.SplitName(item.Name)!.Value;
                var file = Payload("Tasks", tasks.Count, ".xml");
                if (string.IsNullOrWhiteSpace(item.XmlFile))
                {
                    _files.Add(new WriteTextFileAction(context.InImage(file.InImage), ScheduledTasks.BuildXml(item)) { Description = "Tâche " + name, Encoding = TextFileEncoding.Utf8 });
                }
                else
                {
                    if (Source(item.XmlFile, path + ".xmlFile") is not { } source)
                    {
                        continue;
                    }

                    if (context.Inputs.TryReadText(source) is { } text && ScheduledTasks.CheckXml(text) is { } problem)
                    {
                        Report(IssueSeverity.Error, AdditionIssues.FileInvalid, $"{ShortText.Path(WinPath.GetFileName(source))} : {problem}.", path + ".xmlFile");
                        continue;
                    }

                    _files.Add(new CopyAction(source, context.InImage(file.InImage)) { Description = "Tâche " + name });
                }

                tasks.Add(new PsObject(("Folder", folder), ("Name", name), ("File", file.Name)));
            }

            Hook("Tâches planifiées", "Tasks", order: 40, secret: false, ("ntlTasks", tasks));
        }

        private void AddShortcuts(IReadOnlyList<ShortcutAddition> items)
        {
            foreach (var (item, _) in Valid(items, "shortcuts", s => s.Enabled, AdditionChecks.Shortcut))
            {
                var folder = item.Location switch
                {
                    ShortcutLocation.StartMenu => StartMenu,
                    ShortcutLocation.Startup => StartMenu + @"\Startup",
                    _ => PublicDesktop,
                };
                var url = ShortcutFiles.IsUrl(item.Target);
                var path = context.InImage(WinPath.Combine(folder, WinPath.Normalize(item.Name.Trim()) + (url ? ".url" : ".lnk")));
                if (url)
                {
                    var text = ShortcutFiles.BuildUrl(item);
                    _files.Add(new WriteTextFileAction(path, text)
                    {
                        Description = "Raccourci " + item.Name.Trim(),
                        Encoding = text.All(char.IsAscii) ? TextFileEncoding.Ascii : TextFileEncoding.Utf16LeBom,
                    });
                }
                else
                {
                    _binaries.Add(new PsObject(("Path", path), ("Data", Convert.ToBase64String(ShortcutFiles.BuildLink(item)))));
                }
            }
        }

        private void AddFonts(IReadOnlyList<string> items)
        {
            var copies = new List<CopyAction>();
            foreach (var (item, path) in Valid(items, "fonts", _ => true, AdditionChecks.Font))
            {
                if (Source(item, path) is not { } source)
                {
                    continue;
                }

                IReadOnlyList<string> files = [source];
                if (context.Inputs.DirectoryExists(source))
                {
                    files = context.Inputs.EnumerateFiles(source, "*", recurse: true).Where(f => FontFiles.Extensions.Contains(WinPath.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
                    if (files.Count == 0)
                    {
                        Report(IssueSeverity.Warning, AdditionIssues.NothingFound, $"Aucune police dans {ShortText.Path(source, 80)}", path);
                    }
                }

                foreach (var file in files)
                {
                    var name = WinPath.GetFileName(file);
                    if (context.Inputs.TryReadBytes(file) is not { } content)
                    {
                        Report(IssueSeverity.Warning, AdditionIssues.FileNotRead, $"Police non lue, donc non ajoutée : {ShortText.Path(file, 70)}", path);
                    }
                    else if (FontFiles.RegistryName(content) is not { } registered)
                    {
                        Report(IssueSeverity.Error, AdditionIssues.FileInvalid, $"Ce fichier n'est pas une police : {ShortText.Path(file, 70)}", path);
                    }
                    else
                    {
                        copies.Add(new CopyAction(file, context.InImage(@"Windows\Fonts\" + name)) { Description = "Police " + name });
                        _registry.Add([RegistryOperation.SetString(FontFiles.Key, registered, name)], path, comment: "Police");
                    }
                }
            }

            if (copies.Count > 0)
            {
                _files.Add(ImageScripts.Create("Autoriser le remplacement des polices", FilesPlanner.AllowOverwriteTemplate, ("NtlCopies", copies.Select(c => new PsObject(("Source", c.Source), ("Destination", c.Destination))).ToList())));
                _files.AddRange(copies);
            }
        }

        private void AddPrinters(IReadOnlyList<PrinterAddition> items)
        {
            var printers = new List<object?>();
            foreach (var (item, path) in Valid(items, "printers", p => p.Enabled, AdditionChecks.Printer))
            {
                var shared = AdditionChecks.IsSharedPrinter(item);
                string? inf = null;
                if (!shared && !string.IsNullOrWhiteSpace(item.DriverInf))
                {
                    if (Source(item.DriverInf, path + ".driverInf") is not { } source)
                    {
                        continue;
                    }

                    var folder = Payload("Printers", printers.Count, string.Empty);
                    _files.Add(new CopyAction(WinPath.GetDirectoryName(source)!, context.InImage(folder.InImage)) { Description = "Pilote d'imprimante " + item.DriverName, Recurse = true });
                    inf = folder.Name + @"\" + WinPath.GetFileName(source);
                }

                printers.Add(new PsObject(("Name", item.Name.Trim()), ("Shared", shared), ("Address", item.Host?.Trim()), ("Driver", item.DriverName?.Trim()), ("Inf", inf)));
            }

            Hook("Imprimantes", "Printers", order: 50, secret: false, PostSetupHookStage.BeforeSoftware, ("ntlPrinters", printers));
        }

        private void AddPolicies(IReadOnlyList<GroupPolicyAddition> items)
        {
            var records = new Dictionary<GroupPolicyScope, List<PolicyRecord>> { [GroupPolicyScope.Computer] = [], [GroupPolicyScope.User] = [] };
            var deferred = new List<object?>();
            var scripts = new List<(string Source, string Relative)>();
            foreach (var (item, path) in Valid(items, "policies", p => p.Enabled, AdditionChecks.Policy))
            {
                if (Source(item.Path, path + ".path") is not { } source)
                {
                    continue;
                }

                var found = false;
                foreach (var (file, scope) in PolicyFiles(source, item.Scope))
                {
                    found = true;
                    if (context.Inputs.TryReadBytes(file) is not { } content)
                    {
                        Report(IssueSeverity.Warning, AdditionIssues.FileNotRead, $"Stratégie non lue, donc non ajoutée : {ShortText.Path(file, 66)}", path + ".path");
                        continue;
                    }

                    try
                    {
                        var parsed = PolicyFile.Parse(content);
                        records[scope].AddRange(parsed);
                        _registry.Add(PolicyFile.ToOperations(parsed, scope), path, forwardSlashIsSeparator: false, comment: "Stratégie de groupe");
                    }
                    catch (InvalidDataException ex)
                    {
                        Report(IssueSeverity.Error, AdditionIssues.FileInvalid, $"{ShortText.Path(file)} : {ex.Message}.", path + ".path");
                    }
                }

                if (context.Inputs.DirectoryExists(source))
                {
                    foreach (var (kind, relative) in new[] { ("Security", @"Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf"), ("Audit", @"Machine\Microsoft\Windows NT\Audit\audit.csv") })
                    {
                        foreach (var file in PolicyRoots(source).Select(r => WinPath.Combine(r, relative)).Where(context.Inputs.FileExists))
                        {
                            found = true;
                            var payload = Payload("Policies", deferred.Count, WinPath.GetExtension(file));
                            _files.Add(new CopyAction(file, context.InImage(payload.InImage)) { Description = "Stratégie " + WinPath.GetFileName(file) });
                            deferred.Add(new PsObject(("Label", WinPath.GetFileName(file)), ("File", payload.Name), ("Kind", kind)));
                        }
                    }

                    var (copied, ignored) = OtherPolicyFiles(source);
                    foreach (var script in copied)
                    {
                        found = true;
                        var isList = IsScriptList(script.Relative);
                        if (!isList && scripts.RemoveAll(s => s.Relative.Equals(script.Relative, StringComparison.OrdinalIgnoreCase) && !s.Source.Equals(script.Source, StringComparison.OrdinalIgnoreCase)) > 0)
                        {
                            Report(IssueSeverity.Warning, AdditionIssues.PolicyPartlyImported, $"Script de même nom dans deux stratégies, le dernier est gardé : {ShortText.Path(script.Relative, 50)}", path + ".path");
                        }

                        scripts.Add(script);
                    }

                    if (ignored.Count > 0)
                    {
                        context.AddOnce(new ValidationIssue(IssueSeverity.Warning, AdditionIssues.PolicyPartlyImported, ShortText.Cut("Non repris de la stratégie : " + string.Join(", ", ignored), 110))
                        {
                            Path = path + ".path",
                            Detail = $"La stratégie locale ne prend pas en charge ces éléments de {source} : {string.Join(", ", ignored)}.",
                        });
                    }

                    if (!found)
                    {
                        Report(IssueSeverity.Warning, AdditionIssues.NothingFound, $"Aucune stratégie dans {ShortText.Path(source, 80)}", path + ".path");
                    }
                }
            }

            foreach (var (file, relative) in scripts.Where(s => !IsScriptList(s.Relative)))
            {
                _files.Add(new CopyAction(file, context.InImage(@"Windows\System32\GroupPolicy\" + relative)) { Description = "Script de stratégie " + WinPath.GetFileName(file) });
            }

            var written = new List<object?>();
            var scriptLists = new List<object?>();
            foreach (var (scope, folder, tool, scriptTool) in new[]
            {
                (GroupPolicyScope.Computer, "Machine", "{D02B1F72-3407-48AE-BA88-E8213C6761F1}", "{40B6664F-4972-11D1-A7CA-0000F87571E3}"),
                (GroupPolicyScope.User, "User", "{D02B1F73-3407-48AE-BA88-E8213C6761F1}", "{40B66650-4972-11D1-A7CA-0000F87571E3}"),
            })
            {
                if (records[scope].Count > 0)
                {
                    written.Add(new PsObject(
                        ("Scope", folder),
                        ("Extension", "[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}" + tool + "]"),
                        ("Records", Convert.ToBase64String(PolicyFile.Write(records[scope])[8..]))));
                }

                // Lues à la construction : leurs paramètres peuvent contenir un mot de passe.
                foreach (var (file, relative) in scripts.Where(s => IsScriptList(s.Relative) && s.Relative.StartsWith(folder + @"\", StringComparison.OrdinalIgnoreCase)))
                {
                    scriptLists.Add(new PsObject(
                        ("Scope", folder),
                        ("Extension", "[{42B5FAAE-6536-11D2-AE5A-0000F87571E3}" + scriptTool + "]"),
                        ("Name", WinPath.GetFileName(relative).ToLowerInvariant()),
                        ("Source", file)));
                }
            }

            if (written.Count + scriptLists.Count > 0)
            {
                _files.Add(ImageScripts.Create("Écrire la stratégie locale", "Additions/LocalPolicy.ps1", ("NtlMount", target.MountDirectory), ("NtlPolicies", written), ("NtlScripts", scriptLists)));
            }

            Hook("Stratégies de sécurité", "Policies", order: 30, secret: false, ("ntlFiles", deferred));
        }

        /// <summary>Fichiers Registry.pol d'un fichier seul, d'un dossier <c>GroupPolicy</c> ou d'une sauvegarde de GPO.</summary>
        private IEnumerable<(string File, GroupPolicyScope Scope)> PolicyFiles(string source, GroupPolicyScope scope)
        {
            if (!context.Inputs.DirectoryExists(source))
            {
                return [(source, scope)];
            }

            return PolicyRoots(source)
                .SelectMany(root => new[] { (File: WinPath.Combine(root, "Machine", "Registry.pol"), Scope: GroupPolicyScope.Computer), (File: WinPath.Combine(root, "User", "Registry.pol"), Scope: GroupPolicyScope.User) })
                .Where(f => context.Inputs.FileExists(f.File));
        }

        /// <summary>Listes des scripts d'une stratégie : celles de plusieurs sources s'ajoutent.</summary>
        private static bool IsScriptList(string relative) =>
            relative.Count(c => c == '\\') == 2 && WinPath.GetFileName(relative).ToLowerInvariant() is "scripts.ini" or "psscripts.ini";

        /// <summary>
        /// Fichiers d'une stratégie autres que ceux de <see cref="PolicyFiles"/>, de la sécurité et de l'audit : ceux des scripts, à
        /// copier, et les noms des éléments que la stratégie locale ne prend pas en charge.
        /// </summary>
        private (List<(string Source, string Relative)> Scripts, IReadOnlyCollection<string> Ignored) OtherPolicyFiles(string source)
        {
            var scripts = new List<(string, string)>();
            var ignored = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in PolicyRoots(source))
            {
                foreach (var folder in new[] { "Machine", "User" })
                {
                    var start = WinPath.Combine(root, folder);
                    foreach (var file in context.Inputs.EnumerateFiles(start, "*", recurse: true))
                    {
                        var parts = file[start.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
                        var name = string.Join('\\', parts);
                        if (parts.Length > 1 && parts[0].Equals("Scripts", StringComparison.OrdinalIgnoreCase))
                        {
                            scripts.Add((file, folder + @"\" + name));
                        }
                        else if (parts.Length > 1 && parts[0].Equals("Preferences", StringComparison.OrdinalIgnoreCase))
                        {
                            ignored.Add($"Préférences {parts[1]}");
                        }
                        else if (name.ToUpperInvariant() is not ("REGISTRY.POL" or "COMMENT.CMTX")
                            && !(folder == "Machine" && name.ToUpperInvariant() is @"MICROSOFT\WINDOWS NT\SECEDIT\GPTTMPL.INF" or @"MICROSOFT\WINDOWS NT\AUDIT\AUDIT.CSV"))
                        {
                            ignored.Add(folder + @"\" + name);
                        }
                    }
                }
            }

            return (scripts, ignored);
        }

        /// <summary>Dossiers contenant <c>Machine</c> et <c>User</c> : la source, la sauvegarde qu'elle désigne ou celles qu'elle contient.</summary>
        private List<string> PolicyRoots(string source)
        {
            const string InBackup = @"\DomainSysvol\GPO";
            var roots = new List<string> { source, source + InBackup };
            roots.AddRange(context.Inputs.EnumerateFiles(source, "*", recurse: true)
                .Select(f => f.IndexOf(InBackup + @"\", source.Length, StringComparison.OrdinalIgnoreCase) is var i and > 0 ? f[..(i + InBackup.Length)] : null)
                .OfType<string>());
            return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private void AddPower(PowerOptions? power)
        {
            if (power is null || Failed(AdditionChecks.Power(power, "additions.power")))
            {
                return;
            }

            // Mode créé d'après un modèle ou importé : identifiant fixe, propre à NTLike.
            const string Own = "5a6d1f1c-0c5e-4b0e-9a53-7d2f6c1e4b10";
            string? scheme = power.Plan switch
            {
                PowerPlanKind.Balanced => "381b4222-f694-41f0-9685-ff5bb260df2e",
                PowerPlanKind.HighPerformance => "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
                PowerPlanKind.PowerSaver => "a1841308-3541-4fab-bc81-f71556f20b4a",
                PowerPlanKind.Ultimate => "e9a42b02-d5df-448d-aa00-03f14749eb61",
                _ => null,
            };
            string? file = null;
            if (!string.IsNullOrWhiteSpace(power.PlanFile) && Source(power.PlanFile, "additions.power.planFile") is { } source)
            {
                file = "power.pow";
                scheme = Own;
                _files.Add(new CopyAction(source, context.InImage(PayloadConventions.InImage(PayloadFolder, file))) { Description = "Mode d'alimentation" });
            }

            var changes = new List<object?>();
            foreach (var (name, minutes) in new[]
            {
                ("monitor-timeout-ac", power.DisplayTimeoutAc), ("monitor-timeout-dc", power.DisplayTimeoutDc),
                ("standby-timeout-ac", power.SleepTimeoutAc), ("standby-timeout-dc", power.SleepTimeoutDc),
            })
            {
                if (minutes is { } value)
                {
                    changes.Add(name + " " + value.ToString(CultureInfo.InvariantCulture));
                }
            }

            if (scheme is not null || changes.Count > 0 || power.Hibernate is not null)
            {
                AddHook("Alimentation", "Power", 60, secret: false, PostSetupHookStage.Early, ("ntlPower", new PsObject(
                    ("File", file), ("Scheme", scheme), ("Copy", Own), ("Changes", changes), ("Hibernate", power.Hibernate is { } hibernate ? (hibernate ? "on" : "off") : null))));
            }
        }

        private void AddAppearance(AppearanceOptions? appearance)
        {
            if (appearance is null)
            {
                return;
            }

            var issues = AdditionChecks.Appearance(appearance, "settings.appearance").ToList();
            issues.ForEach(context.AddOnce);
            string? Picture(string? file, string property)
            {
                var path = "settings.appearance." + property;
                if (string.IsNullOrWhiteSpace(file) || issues.Any(i => i.Path == path) || Source(file, path) is not { } source)
                {
                    return null;
                }

                if (context.Inputs.TryReadBytes(source) is not { } content || AdditionChecks.IsPicture(content))
                {
                    return source;
                }

                Report(IssueSeverity.Error, AdditionPresetIssues.AppearanceImage, $"Image illisible : {ShortText.Path(source, 90)}", path);
                return null;
            }

            var wallpaper = Picture(appearance.Wallpaper, "wallpaper");
            var lockScreen = Picture(appearance.LockScreen, "lockScreen");
            var userPicture = Picture(appearance.UserPicture, "userPicture");
            if (wallpaper is null && lockScreen is null && userPicture is null)
            {
                return;
            }

            _files.Add(ImageScripts.Create(
                "Remplacer les images de Windows",
                "Additions/Appearance.ps1",
                ("NtlMount", target.MountDirectory),
                ("NtlWallpaper", wallpaper),
                ("NtlLockScreen", lockScreen),
                ("NtlUserPicture", userPicture)) with { Reads = [.. new[] { wallpaper, lockScreen, userPicture }.OfType<string>()] });
            _registry.Add(AppearanceOperations(wallpaper is not null, lockScreen is not null, userPicture is not null, appearance.Enforce), "settings.appearance", comment: "Apparence");
        }

        private static List<RegistryOperation> AppearanceOperations(bool wallpaper, bool lockScreen, bool userPicture, bool enforce)
        {
            const string PersonalizationCsp = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP";
            const string UserPolicies = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Policies";
            const string LockPolicy = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization";
            var operations = new List<RegistryOperation>();

            // Lu par toutes les éditions, contrairement aux stratégies de groupe équivalentes (Entreprise, Éducation, Server).
            void Csp(string name, string file)
            {
                operations.Add(RegistryOperation.SetString(PersonalizationCsp, name + "Path", file));
                operations.Add(RegistryOperation.SetString(PersonalizationCsp, name + "Url", file));
                operations.Add(RegistryOperation.SetDword(PersonalizationCsp, name + "Status", 1));
            }

            if (wallpaper)
            {
                const string File = @"C:\" + PicturesInImage + @"\wallpaper.jpg";
                operations.Add(RegistryOperation.SetString(@"HKCU\Control Panel\Desktop", "WallPaper", File));
                operations.Add(RegistryOperation.SetString(@"HKCU\Control Panel\Desktop", "WallpaperStyle", "10"));
                operations.Add(RegistryOperation.SetString(@"HKCU\Control Panel\Desktop", "TileWallpaper", "0"));
                operations.Add(RegistryOperation.SetDword(@"HKCU\Software\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings", "EnabledState", 0));
                if (enforce)
                {
                    Csp("DesktopImage", File);
                    operations.Add(RegistryOperation.SetString(UserPolicies + @"\System", "Wallpaper", File));
                    operations.Add(RegistryOperation.SetString(UserPolicies + @"\System", "WallpaperStyle", "10"));
                    operations.Add(RegistryOperation.SetDword(UserPolicies + @"\ActiveDesktop", "NoChangingWallPaper", 1));
                }
            }

            if (lockScreen)
            {
                const string File = @"C:\" + PicturesInImage + @"\lockscreen.jpg";
                const string Content = @"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
                operations.Add(RegistryOperation.SetDword(Content, "RotatingLockScreenEnabled", 0));
                operations.Add(RegistryOperation.SetDword(Content, "RotatingLockScreenOverlayEnabled", 0));
                if (enforce)
                {
                    Csp("LockScreenImage", File);
                    operations.Add(RegistryOperation.SetString(LockPolicy, "LockScreenImage", File));
                    operations.Add(RegistryOperation.SetDword(LockPolicy, "NoChangingLockScreen", 1));
                }
            }

            if (userPicture && enforce)
            {
                operations.Add(RegistryOperation.SetDword(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "UseDefaultTile", 1));
            }

            return operations;
        }

        /// <summary>Éléments activés et sans erreur, avec leur chemin dans le preset ; les problèmes sont consignés.</summary>
        private List<(T Item, string Path)> Valid<T>(IReadOnlyList<T>? items, string property, Func<T, bool> enabled, Func<T, string, IEnumerable<ValidationIssue>> check)
        {
            var valid = new List<(T, string)>();
            for (var i = 0; i < (items?.Count ?? 0); i++)
            {
                var path = $"additions.{property}[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (items![i] is { } item && enabled(item) && !Failed(check(item, path)))
                {
                    valid.Add((item, path));
                }
            }

            return valid;
        }

        private bool Failed(IEnumerable<ValidationIssue> issues)
        {
            var list = issues.ToList();
            list.ForEach(context.AddOnce);
            return AdditionChecks.HasError(list);
        }

        /// <summary>Chemin absolu sur l'ordinateur de construction, ou null (erreur consignée) si le fichier manque.</summary>
        private string? Source(string path, string presetPath)
        {
            var source = FilesPlanner.ResolveInputPath(context, path);
            if (!HostInputs.IsMissing(context, source))
            {
                return source;
            }

            Report(IssueSeverity.Error, AdditionIssues.FileNotFound, $"Introuvable : {ShortText.Path(source, 90)}", presetPath);
            return null;
        }

        private void Report(IssueSeverity severity, string code, string message, string path) => context.AddOnce(severity, code, message, path);

        private bool IsPlaceholder(string? secret) => secret is not null && context.Secrets.IsPlaceholder(secret);

        /// <summary>Un dossier qui contient un secret n'est lisible que par SYSTEM et les administrateurs.</summary>
        private void Restrict(string folder, bool secret)
        {
            if (secret)
            {
                _restricted.Add(folder);
            }
        }

        private IEnumerable<PlanAction> RestrictedFolder(string path) =>
        [
            new CreateDirectoryAction(path),
            new RunProcessAction(
                context.Tools.IcaclsPath,
                CommandLine.QuoteAlways(path) + " /inheritance:r /grant:r " + CommandLine.QuoteAlways("*S-1-5-18:(OI)(CI)F") + " " + CommandLine.QuoteAlways("*S-1-5-32-544:(OI)(CI)F"))
            {
                Description = "Réserver le dossier à SYSTEM et aux administrateurs",
                AllowFailure = true,
            },
        ];

        private static (string Name, string InImage) Payload(string folder, int index, string extension)
        {
            var name = (index + 1).ToString("D2", CultureInfo.InvariantCulture) + extension.ToLowerInvariant();
            return (name, PayloadConventions.InImage(PayloadFolder, folder, name));
        }

        private void Hook(string label, string template, int order, bool secret, params (string Name, List<object?> Items)[] variables) =>
            Hook(label, template, order, secret, PostSetupHookStage.Early, variables);

        private void Hook(string label, string template, int order, bool secret, PostSetupHookStage stage, params (string Name, List<object?> Items)[] variables)
        {
            if (variables.Any(v => v.Items.Count > 0))
            {
                AddHook(label, template, order, secret, stage, variables.Select(v => (v.Name, (object?)v.Items)).ToArray());
            }
        }

        private void AddHook(string label, string template, int order, bool secret, PostSetupHookStage stage, params (string Name, object? Value)[] variables)
        {
            var script = new StringBuilder();
            foreach (var (name, value) in variables)
            {
                script.Append('$').Append(name).Append(" = ").Append(MediaScripts.Value(value)).Append('\n');
            }

            script.Append(EmbeddedTemplates.ReadText($"Additions/Hooks/{template}.ps1").ReplaceLineEndings("\n").TrimEnd()).Append('\n');
            context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
            {
                Label = label,
                PowerShell = MediaScripts.ToCrLf(script.ToString()),
                Stage = stage,
                Order = order,
                ContinueOnError = true,
                ContainsSecret = secret,
                Secrets = secret ? _hookSecrets.ToList() : [],
            });
        }
    }
}
