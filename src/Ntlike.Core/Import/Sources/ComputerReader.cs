using System.Globalization;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Import;

/// <summary>Lecture d'une clé de registre, d'un Windows démarré ou d'une image ; null si elle n'existe pas ou ne se lit pas.</summary>
/// <param name="key">Clé « en ligne » : <c>HKLM\SYSTEM\CurrentControlSet\…</c>.</param>
/// <param name="cancellationToken">Annulation.</param>
public delegate Task<OfflineRegistryKey?> ComputerRegistryRead(string key, CancellationToken cancellationToken);

/// <summary>
/// Réglages d'un Windows installé, pris comme point de départ. Tout vient du registre, en lecture seule : le même code lit cet
/// ordinateur et une image montée. Les profils Wi-Fi viennent de <see cref="WifiProfileReader"/>.
/// </summary>
public static class ComputerReader
{
    private const string CurrentVersion = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string Control = @"HKLM\SYSTEM\CurrentControlSet\Control";
    private const string ServicesKey = @"HKLM\SYSTEM\CurrentControlSet\Services";
    private const string PortsKey = Control + @"\Print\Monitors\Standard TCP/IP Port\Ports";

    /// <summary>Noms écrits par l'installation de Windows quand personne n'en a donné.</summary>
    private static readonly string[] DefaultOwners = ["Windows User", "Utilisateur Windows", "user name", "Nom d'utilisateur", "org name", "Microsoft"];

    private static readonly string[] UninstallKeys =
    [
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    /// <summary>Lit un ordinateur ou une image.</summary>
    /// <param name="read">Lecture du registre.</param>
    /// <param name="kind"><see cref="PresetImportKind.ThisComputer"/> ou <see cref="PresetImportKind.MountedImage"/>.</param>
    /// <param name="source">Nom de l'ordinateur ou de l'image.</param>
    /// <param name="wifi">Profils Wi-Fi déjà lus.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<PresetImport> ReadAsync(
        ComputerRegistryRead read, PresetImportKind kind, string source, IReadOnlyList<WifiProfileAddition>? wifi = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        var run = new Run(read, cancellationToken);
        await run.IdentityAsync().ConfigureAwait(false);
        await run.PrintersAsync().ConfigureAwait(false);
        await run.NetworkDrivesAsync().ConfigureAwait(false);
        await run.SoftwareAsync().ConfigureAwait(false);
        await run.ServicesAsync().ConfigureAwait(false);
        await run.TweaksAsync().ConfigureAwait(false);
        run.Preset.Additions.WifiProfiles.AddRange(wifi ?? []);
        return new PresetImport(kind, source, run.Preset) { Given = run.Given, NotImported = run.Missing };
    }

    /// <summary>Lecture d'une image montée.</summary>
    public static ComputerRegistryRead FromImage(IImageInventory inventory, string mountDirectory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        return (key, token) => inventory.ReadRegistryKeyAsync(mountDirectory, key, token);
    }

    private sealed class Run(ComputerRegistryRead read, CancellationToken cancellationToken)
    {
        private readonly Dictionary<string, OfflineRegistryKey?> _keys = new(StringComparer.OrdinalIgnoreCase);
        private bool _isServer;
        private WimImageInfo? _edition;

        public Preset Preset { get; } = new();

        public List<NotImportedItem> Missing { get; } = [];

        /// <summary>Langues, clavier et fuseau lus sur l'ordinateur : un choix, même s'ils sont ceux d'un preset neuf.</summary>
        public List<string> Given { get; } = [];

        public async Task IdentityAsync()
        {
            var unattend = Preset.Unattend;
            unattend.RegisteredOwner = NotDefault(await TextAsync(CurrentVersion, "RegisteredOwner").ConfigureAwait(false));
            unattend.RegisteredOrganization = NotDefault(await TextAsync(CurrentVersion, "RegisteredOrganization").ConfigureAwait(false));
            var type = await TextAsync(CurrentVersion, "InstallationType").ConfigureAwait(false);
            var edition = await TextAsync(CurrentVersion, "EditionID").ConfigureAwait(false);
            _isServer = type is not null && type.StartsWith("Server", StringComparison.OrdinalIgnoreCase);
            _edition = new WimImageInfo { Index = 1, EditionId = edition, InstallationType = type };
            if (edition is { Length: > 0 } && WindowsEditions.IsValidToken(edition) && !_isServer)
            {
                Preset.Media.EditionConfig = new EditionConfigOptions { EditionId = edition };
            }

            var zone = await FlagAsync(Control + @"\TimeZoneInformation", "DynamicDaylightTimeDisabled").ConfigureAwait(false) ? null : await TextAsync(Control + @"\TimeZoneInformation", "TimeZoneKeyName").ConfigureAwait(false);
            unattend.TimeZone = Read("timeZone", zone, unattend.TimeZone);
            unattend.UserLocale = Read("userLocale", await TextAsync(@"HKCU\Control Panel\International", "LocaleName").ConfigureAwait(false), unattend.UserLocale);
            unattend.SystemLocale = Read("systemLocale", CultureOf(await TextAsync(Control + @"\Nls\Locale", null).ConfigureAwait(false)), unattend.SystemLocale);
            var preferred = await TextAsync(@"HKCU\Control Panel\Desktop", "PreferredUILanguages").ConfigureAwait(false);
            unattend.UILanguage = Read(
                "uiLanguage",
                preferred is { Length: > 0 } ? RegistryValueEncoder.SplitMultiString(preferred)[0] : CultureOf(await TextAsync(Control + @"\Nls\Language", "InstallLanguage").ConfigureAwait(false)),
                unattend.UILanguage);
            unattend.InputLocale = Read("inputLocale", await KeyboardsAsync().ConfigureAwait(false), unattend.InputLocale);
            unattend.Enabled = PresetParts.Filled(Preset, Given).Any(p => p.Id == "unattend");

            string Read(string name, string? value, string initial)
            {
                if (string.IsNullOrEmpty(value))
                {
                    return initial;
                }

                Given.Add("unattend." + name);
                return value;
            }
        }

        public async Task PrintersAsync()
        {
            const string printers = Control + @"\Print\Printers";
            foreach (var name in (await KeyAsync(printers).ConfigureAwait(false))?.SubKeys ?? [])
            {
                var key = $@"{printers}\{name}";
                var port = await TextAsync(key, "Port").ConfigureAwait(false) ?? string.Empty;
                var driver = await TextAsync(key, "Printer Driver").ConfigureAwait(false);
                if (port.EndsWith(':') && !port.StartsWith("USB", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // Imprimante virtuelle : fichier, télécopie.
                }

                var host = await TextAsync($@"{PortsKey}\{port}", "HostName").ConfigureAwait(false);
                host = string.IsNullOrWhiteSpace(host) ? await TextAsync($@"{PortsKey}\{port}", "IPAddress").ConfigureAwait(false) : host;
                if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(driver))
                {
                    Missing.Add(new NotImportedItem("Imprimante " + name, port, "Pas une imprimante réseau : Windows la trouvera au branchement."));
                    continue;
                }

                Preset.Additions.Printers.Add(new PrinterAddition { Name = name, Host = host, DriverName = driver });
            }

            // Imprimantes partagées de l'utilisateur : « ,,serveur,imprimante ».
            foreach (var name in (await KeyAsync(@"HKCU\Printers\Connections").ConfigureAwait(false))?.SubKeys ?? [])
            {
                if (name.StartsWith(",,", StringComparison.Ordinal) && name[2..].Split(',') is [{ Length: > 0 } server, { Length: > 0 } share])
                {
                    Preset.Additions.Printers.Add(new PrinterAddition { Name = $@"\\{server}\{share}" });
                }
            }
        }

        public async Task NetworkDrivesAsync()
        {
            foreach (var letter in (await KeyAsync(@"HKCU\Network").ConfigureAwait(false))?.SubKeys ?? [])
            {
                if (letter.Length == 1 && await TextAsync(@"HKCU\Network\" + letter, "RemotePath").ConfigureAwait(false) is { Length: > 0 } path)
                {
                    var account = await TextAsync(@"HKCU\Network\" + letter, "UserName").ConfigureAwait(false);
                    Preset.Additions.NetworkDrives.Add(new NetworkDriveAddition { Letter = letter.ToUpperInvariant(), Path = path, Account = account is null or "" or "0" ? null : account });
                }
            }
        }

        public async Task SoftwareAsync()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in UninstallKeys)
            {
                foreach (var name in (await KeyAsync(root).ConfigureAwait(false))?.SubKeys ?? [])
                {
                    var key = $@"{root}\{name}";
                    if (await TextAsync(key, "DisplayName").ConfigureAwait(false) is not { Length: > 0 } title
                        || await FlagAsync(key, "SystemComponent").ConfigureAwait(false)
                        || await TextAsync(key, "ParentKeyName").ConfigureAwait(false) is { Length: > 0 })
                    {
                        continue;
                    }

                    if (Find(title) is not { } entry)
                    {
                        if (seen.Add(title))
                        {
                            Missing.Add(new NotImportedItem("Logiciel " + title, await TextAsync(key, "DisplayVersion").ConfigureAwait(false), "Absent du catalogue."));
                        }
                    }
                    else if (seen.Add(entry.Id))
                    {
                        Preset.PostSetup.Software.Add(SoftwareCatalog.CreateItem(entry, entry.Supports(SoftwareInstallMethod.Winget) ? SoftwareInstallMethod.Winget : SoftwareInstallMethod.Chocolatey));
                    }
                }
            }
        }

        public async Task ServicesAsync()
        {
            foreach (var entry in ServiceCatalog.Default.Entries.Where(e => !e.IsUserServiceTemplate))
            {
                var key = $@"{ServicesKey}\{entry.ServiceName}";
                if (entry.DefaultStartMode(_isServer) is not { } initial || await NumberAsync(key, "Start").ConfigureAwait(false) is not (>= 0 and <= 4 and var start))
                {
                    continue;
                }

                var current = (ServiceStartMode)start;
                if (current == ServiceStartMode.Automatic && await FlagAsync(key, "DelayedAutostart").ConfigureAwait(false))
                {
                    current = ServiceStartMode.AutomaticDelayed;
                }

                if (current != initial)
                {
                    Preset.Services.Changes.Add(new ServiceChange { Name = entry.ServiceName, StartMode = current });
                }
            }
        }

        /// <summary>Réglages du catalogue déjà en place, valeur par valeur.</summary>
        public async Task TweaksAsync()
        {
            foreach (var tweak in TweakCatalog.Default.Entries)
            {
                // Ce que le réglage écrit sur cette édition : un serveur reçoit « 0 » là où un poste reçoit « 1 ».
                var operations = tweak.Resolve(build: null, _edition) is { IsApplicable: true } resolved ? resolved.Operations : tweak.Operations;
                if (!operations.Any(o => o.Kind == RegistryOperationKind.SetValue))
                {
                    continue;
                }

                var applied = true;
                foreach (var operation in operations)
                {
                    applied = applied && IsInPlace(operation, await KeyAsync(operation.Key).ConfigureAwait(false));
                }

                if (applied)
                {
                    Preset.Registry.Tweaks.Add(tweak.Id);
                }
            }
        }

        /// <summary><c>Preload</c> donne l'ordre des claviers, <c>Substitutes</c> la disposition réelle : <c>0000040c</c> donne <c>040c:0000040c</c>.</summary>
        private async Task<string?> KeyboardsAsync()
        {
            var preload = await KeyAsync(@"HKCU\Keyboard Layout\Preload").ConfigureAwait(false);
            var substitutes = await KeyAsync(@"HKCU\Keyboard Layout\Substitutes").ConfigureAwait(false);
            var keyboards = (preload?.Values ?? [])
                .Where(v => v is { Name: not null, Data.Length: 8 })
                .OrderBy(v => int.TryParse(v.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue)
                .Select(v => $"{v.Data[4..]}:{substitutes?.Values.FirstOrDefault(s => v.Data.Equals(s.Name, StringComparison.OrdinalIgnoreCase))?.Data ?? "0000" + v.Data[4..]}".ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return keyboards.Count == 0 ? null : string.Join(';', keyboards);
        }

        private async Task<OfflineRegistryKey?> KeyAsync(string key)
        {
            if (!_keys.TryGetValue(key, out var value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                _keys[key] = value = await read(key, cancellationToken).ConfigureAwait(false);
            }

            return value;
        }

        private async Task<OfflineRegistryValue?> ValueAsync(string key, string? name) =>
            (await KeyAsync(key).ConfigureAwait(false))?.Values.FirstOrDefault(v => string.Equals(v.Name ?? string.Empty, name ?? string.Empty, StringComparison.OrdinalIgnoreCase));

        /// <summary>Texte d'une valeur, jusqu'à son premier caractère nul : Windows écrit <c>TimeZoneKeyName</c> avec tout son tampon.</summary>
        private async Task<string?> TextAsync(string key, string? name) => (await ValueAsync(key, name).ConfigureAwait(false))?.Data.Split('\0')[0].Trim();

        private async Task<long?> NumberAsync(string key, string name) =>
            long.TryParse((await ValueAsync(key, name).ConfigureAwait(false))?.Data, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

        private async Task<bool> FlagAsync(string key, string name) => await NumberAsync(key, name).ConfigureAwait(false) is > 0;
    }

    /// <summary>Entrée du catalogue dont le nom ouvre celui du logiciel ; la plus longue l'emporte (« Microsoft Edge WebView2 »).</summary>
    internal static SoftwareCatalogEntry? Find(string title) => SoftwareCatalog.Entries
        .Where(e => (e.Supports(SoftwareInstallMethod.Winget) || e.Supports(SoftwareInstallMethod.Chocolatey))
            && title.StartsWith(e.Name, StringComparison.OrdinalIgnoreCase)
            && (title.Length == e.Name.Length || (title[e.Name.Length] == ' ' && VersionOrEdition(title[(e.Name.Length + 1)..]))))
        .MaxBy(e => e.Name.Length);

    /// <summary>« 24.08 (x64) » est une version ; « Tools » un autre logiciel.</summary>
    private static bool VersionOrEdition(string rest) => rest.Length == 0 || rest[0] is '(' or '-' or 'v' || char.IsAsciiDigit(rest[0]);

    private static bool IsInPlace(RegistryOperation operation, OfflineRegistryKey? key)
    {
        var value = key?.Values.FirstOrDefault(v => string.Equals(v.Name ?? string.Empty, operation.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        try
        {
            return operation.Kind switch
            {
                RegistryOperationKind.DeleteValue => value is null,
                RegistryOperationKind.DeleteKey => key is null,
                RegistryOperationKind.CreateKey => key is not null,
                _ when value is null || value.Type != operation.Type => false,
                _ => operation.Type switch
                {
                    RegistryValueType.DWord => RegFileWriter.ParseDword(operation.Data ?? string.Empty) == RegFileWriter.ParseDword(value.Data),
                    RegistryValueType.QWord => RegFileWriter.ParseQword(operation.Data ?? string.Empty) == RegFileWriter.ParseQword(value.Data),
                    RegistryValueType.Binary or RegistryValueType.None => RegFileWriter.ParseBinary(operation.Data ?? string.Empty).SequenceEqual(RegFileWriter.ParseBinary(value.Data)),
                    _ => string.Equals(operation.Data ?? string.Empty, value.Data, StringComparison.Ordinal),
                },
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return false;
        }
    }

    private static string? NotDefault(string? text) => string.IsNullOrWhiteSpace(text) || DefaultOwners.Contains(text.Trim(), StringComparer.OrdinalIgnoreCase) ? null : text.Trim();

    /// <summary><c>0000040c</c> ou <c>040c</c> donne <c>fr-FR</c>.</summary>
    private static string? CultureOf(string? identifier)
    {
        if (!int.TryParse(identifier, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) || number is 0 or 0x1000)
        {
            return null;
        }

        try
        {
            return CultureInfo.GetCultureInfo(number).Name is { Length: > 0 } name ? name : null;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
