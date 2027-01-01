using System.Collections;
using System.Reflection;
using System.Text.Json;
using Ntlike.Cli.Reports;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests;

/// <summary>Chaque option du modèle est activée tour à tour : le résumé doit en parler, ou l'option figure dans <see cref="Details"/>.</summary>
public sealed class PresetSummaryTests
{
    /// <summary>Propriétés du modèle résumées pour un système ; les autres décrivent le preset ou l'autre système.</summary>
    private static readonly Dictionary<PresetSystem, Func<string, bool>> Summarized = new()
    {
        [PresetSystem.Windows] = name => name is not (nameof(Preset.SchemaVersion) or nameof(Preset.Name) or nameof(Preset.System) or nameof(Preset.Description) or nameof(Preset.Author)
            or nameof(Preset.CreatedAt) or nameof(Preset.ModifiedAt) or nameof(Preset.Linux)),
        [PresetSystem.Linux] = name => name is nameof(Preset.Linux) or nameof(Preset.Commands) or nameof(Preset.Build),
    };

    /// <summary>Options qui précisent un réglage affiché, ou que seul un autre mode affiche (nom de l'ordinateur, domaine).</summary>
    private static readonly string[] WindowsDetails =
    [
        .. In("features", "featureSource limitAccess capabilitySource"),
        .. In("updates", "autoOrder"),
        .. In("updates.online", "includePreviews folder"),
        .. In("drivers", "skipArchitectureMismatch"),
        .. In("settings.appearance", "enforce"),
        .. In("unattend", "architecture systemLocale userLocale acceptEula autoProductKey diskId wipeDisk efiPartitionSizeMb recoveryPartitionSizeMb systemPartitionSizeMb computerName computerNameAddress computerNameFallback remoteDesktopRequireNla skipAutoActivation disableCeip persistAllDeviceInstalls doNotCleanUpNonPresentDevices skipRearm hideEulaPage hideOemRegistration hideOnlineAccountScreens hideWirelessSetup hideLocalAccountScreen protectYourPc administratorPassword hidePasswords"),
        .. In("unattend.targetDisk", "choice models serialNumbers minSizeGb maxSizeGb allowUsb usedDisk keepOtherPartitions"),
        .. In("unattend.autoLogon", "password domain"),
        .. In("domain", "workgroup username credentialDomain password unsecureJoin machinePassword offlineBlobFile blobMethod retryCount retryDelaySeconds rebootAfterJoin"),
        .. In("postSetup", "waitForNetwork networkTimeoutSeconds cleanupAnswerFiles deletePayloadWhenDone maximumRestarts logDirectory wingetUseClientModule chocolateyBootstrapUrl"),
        .. In("output", "isoBootMode isoNoPrompt isoBootCertificate"),
        .. In("output.virtualDisk", "fixedSize editionIndex recoveryPartition"),
        .. In("deployment.fog", "apiToken userToken ignoreCertificateErrors allowInsecureHttp authMode oAuthClientId oAuthClientSecret oAuthScope caFingerprint caCertificatePath clientMsiPath clientDownloadUrl clientMsiSha256 agentEnrollmentToken clientServerAddress clientHttps clientTray delayClientUntilSetupComplete imagePath osId imageTypeId partitionTypeId storageGroupId imageCompression ipxeFilesBaseUrl ipxeMenuEntryName ipxeMenuDescription"),
        .. In("deployment.fog.publish", "groupKernelArguments groupActiveDirectory userName password"),
        .. In("deployment.fog.publish.targetDisk", "models minSizeGb maxSizeGb allowUsb usedDisk keepOtherPartitions"),
        .. In("deployment.fog.registration", "slug name nextNumber addMenuEntry defaultForUnknownHosts groups useFirmwareProductKey productKey"),
        .. In("deployment.fog.registration.plugin", "images groups enforce"),
        .. In("deployment.fog.menu", "timeoutSeconds hidden hiddenTimeoutSeconds noMenu biosExitType efiExitType defaultEntry"),
        .. In("deployment.fog.capture", "virtualSwitch hostName memoryMb diskSizeGb editionIndex timeoutMinutes removeWhenDone variant fileSystem swapMb"),
        .. In("deployment.fog.capture.ssh", "enabled host port userName password keyFile hostKeyFingerprint"),
        .. In("deployment.fog.modelDrivers", "serverDirectory"),
        .. In("deployment.fog", "linuxHostName"),
        .. In("deployment.fog.ssh", "enabled host port userName password keyFile hostKeyFingerprint"),
        .. In("deployment.wds", "useRemoting installImageName installImageDescription installImageIndex bootImageName allowHandsFreeOverride clientDomain clientUsername clientPassword stagingPath bootImagePath includeBiosClients"),
        .. In("deployment.network", "shareUser sharePassword driversByModel autoReboot imageFileName imageIndex embedSharePassword autoDetectFirmware useBootEx forceBootEx bootCertificate keyboardLayout winPEOptionalComponents kitImageSource stageImage networkTimeoutSeconds"),
        .. In("deployment.pxe", "serverAddress subnet subnetMask rangeStart rangeEnd gateway dnsServers biosBootFile uefiX64BootFile uefiX86BootFile uefiArm64BootFile ipxeBootFile httpBootUrl"),
        .. In("deployment.pxe.wds", "bootFiles menuSeconds defaultEntry windowsEntry diskEntry webFolder"),
        .. In("deployment.pxe.linux", "source url nfsPath publish serverFolder folder entry menuSeconds kernelParameters removeKernelParameters bootFiles fogHostName machines"),
        .. In("trial", "memoryMb processors diskSizeGb secureBoot tpm timeoutMinutes capabilitySource"),
    ];

    /// <summary>Mêmes précisions pour un preset Linux.</summary>
    private static readonly string[] LinuxDetails =
    [
        .. In("linux.kernel.signing", "certificateFile"),
        .. In("linux.domain", "password retryCount retryDelaySeconds keytabFile automountLocation forceJoin"),
        .. In("linux.install", "partitions volumeGroup"),
        .. In("linux.output.archive.wsl", "name user askAccount systemd icon"),

        // Images Windows seulement.
        .. In("build", "inventory resumePoint"),
    ];

    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public void Every_active_option_appears_or_is_a_known_detail(PresetSystem system)
    {
        var silent = Options(system)
            .Where(option => !Changes(system, option, filled: false) && !Changes(system, option, filled: true))
            .Select(Name)
            .ToList();

        var known = system == PresetSystem.Linux ? LinuxDetails : WindowsDetails;
        Assert.True(silent.Order(StringComparer.Ordinal).SequenceEqual(known.Order(StringComparer.Ordinal)),
            $"Absentes du résumé : {string.Join(' ', silent.Except(known))}\nPrésentes, ou inconnues : {string.Join(' ', known.Except(silent))}");
    }

    [Theory]
    [InlineData("rien", false)]
    [InlineData("jonction", true)]
    [InlineData("fog", true)]
    [InlineData("choix", true)]
    public void Launch_appears_when_the_system_phase_has_something_to_do(string reason, bool expected)
    {
        var preset = new Preset();
        preset.Domain.Mode = reason == "jonction" ? DomainJoinMode.PostSetup : preset.Domain.Mode;
        preset.Deployment.Fog.Enabled = reason == "fog";
        preset.Deployment.Fog.InstallClient = true;
        preset.PostSetup.Launch = reason == "choix" ? PostSetupLaunch.AfterOobe : PostSetupLaunch.Automatic;

        var lines = PresetSummary.Describe(preset).SelectMany(s => s.Groups).Select(g => g.Title).ToList();

        Assert.Equal(expected, lines.Any(l => l.StartsWith("Lancement : ", StringComparison.Ordinal)));
    }

    /// <summary>Sans nom de repli, la jonction du fichier de réponses se fait après l'installation, sauf avec un compte créé à l'avance.</summary>
    [Theory]
    [InlineData(ComputerNameFallback.None, false, "Jonction après l'installation : corp.contoso.local", "Sans nom calculé, le poste n'est ni renommé ni joint au domaine")]
    [InlineData(ComputerNameFallback.None, true, "Jonction par le fichier de réponses : corp.contoso.local", "Sans nom calculé, le poste n'est pas renommé")]
    [InlineData(ComputerNameFallback.OtherIdentifier, false, "Jonction par le fichier de réponses : corp.contoso.local", null)]
    public void The_join_is_the_one_that_is_made(ComputerNameFallback fallback, bool unsecure, string join, string? without)
    {
        var preset = new Preset();
        (preset.Unattend.Enabled, preset.Unattend.ComputerNameMode, preset.Unattend.ComputerName) = (true, ComputerNameMode.Pattern, "UC{MAC:12}");
        preset.Unattend.ComputerNameFallback = fallback;
        (preset.Domain.Mode, preset.Domain.Domain, preset.Domain.UnsecureJoin) = (DomainJoinMode.Unattend, "corp.contoso.local", unsecure);

        var lines = PresetSummary.Describe(preset).SelectMany(s => s.Groups).Select(g => g.Title).ToList();

        Assert.Contains(join, lines);
        Assert.Equal(without, lines.SingleOrDefault(l => l.StartsWith("Sans nom calculé", StringComparison.Ordinal)));
        Assert.Equal(join.Contains("après", StringComparison.Ordinal), lines.Any(l => l.StartsWith("Lancement : ", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_proposed_name_is_shown()
    {
        var preset = new Preset();
        (preset.Unattend.Enabled, preset.Unattend.ComputerNameMode, preset.Unattend.ComputerName) = (true, ComputerNameMode.Prompt, "PC-{MAC:6}");
        preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;

        var lines = PresetSummary.Describe(preset).SelectMany(s => s.Groups).Select(g => g.Title).ToList();

        Assert.Contains("Nom de l'ordinateur demandé pendant l'installation ; nom proposé : PC-{MAC:6}", lines);
        Assert.Contains("Sans nom calculé, aucun nom n'est proposé", lines);
    }

    [Fact]
    public void Every_section_appears_when_everything_is_active()
    {
        var expected = typeof(Preset).GetProperties().Where(p => p.CanWrite && Summarized[PresetSystem.Windows](p.Name)).SelectMany(p =>
            p.Name == nameof(Preset.Deployment) ? typeof(DeploymentOptions).GetProperties().Select(d => "deployment." + Camel(d.Name)) : [Camel(p.Name)]);

        Assert.Equal(expected.Order(StringComparer.Ordinal), Sections(Filled(PresetSystem.Windows)));
    }

    [Fact]
    public void Every_section_of_a_Linux_preset_appears_and_no_section_of_Windows()
    {
        var preset = Filled(PresetSystem.Linux);
        foreach (var option in Options(PresetSystem.Windows))
        {
            Set(preset, option, Active(option[^1], new Preset(), option));
        }

        var expected = typeof(LinuxOptions).GetProperties().Select(p => "linux." + Camel(p.Name)).Concat(["commands", "build", "deployment.fog", "deployment.pxe", "trial"]);

        Assert.Equal(expected.Order(StringComparer.Ordinal), Sections(preset));
    }

    /// <summary>Preset vierge, puis avec un contenu réel : rien de ce qui peut porter un secret n'est repris.</summary>
    [Fact]
    public void Linux_addresses_and_values_never_show_a_password()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        Assert.Equal(["ISO"], PresetSummary.Describe(preset).SelectMany(s => s.Groups).Select(g => g.Title));

        preset.Linux.Network.Proxy.Url = "http://alice:MotDePasse@proxy.exemple.local:3128";
        preset.Linux.Repositories.Mirror = "https://alice:MotDePasse@miroir.exemple.local/ubuntu?a=b@c";
        preset.Linux.Repositories.Add.Add(new LinuxRepository { Name = "interne", Url = "https://alice:Mot@DePasse@depot.exemple.local/deb" });
        preset.Linux.Shares.Add(new LinuxShareOptions { Source = "smb://alice:MotDePasse@srv/commun", Opening = LinuxShareOpening.Bookmark });
        preset.Linux.Printers.Add(new LinuxPrinterOptions { Name = "Accueil", Address = "smb://alice:MotDePasse@srv/accueil" });
        preset.Linux.Settings.Values.Add(new LinuxConfigValue { File = "/etc/outil.conf", Key = "password", Value = "MotDePasse" });
        preset.Linux.Install.Enabled = true;
        preset.Linux.Install.CommandsAfter.Add("echo MotDePasse");
        preset.Linux.Scripts.Items.Add(new LinuxScriptItem { Name = "Fin", Content = "echo MotDePasse", Arguments = "MotDePasse" });

        var text = JsonSerializer.Serialize(PresetSummary.Describe(preset), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        Assert.DoesNotContain("MotDePasse", text, StringComparison.Ordinal);
        Assert.DoesNotContain("DePasse", text, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", text, StringComparison.Ordinal);
        Assert.Contains("http://proxy.exemple.local:3128", text, StringComparison.Ordinal);
        Assert.Contains("https://miroir.exemple.local/ubuntu?a=b@c", text, StringComparison.Ordinal);
    }

    /// <summary>FreeIPA et LDAP ne montrent que leurs réglages.</summary>
    [Theory]
    [InlineData(LinuxDirectory.FreeIpa, "realm certificateAuthority sudoRules sshKeys automountLocation forceJoin server when")]
    [InlineData(LinuxDirectory.Ldap, "certificateAuthority sudoRules sshKeys account ldap.servers ldap.searchBase ldap.schema ldap.startTls ldap.verifyCertificate ldap.signIn ldap.accessFilter")]
    public void Every_option_of_a_directory_appears(LinuxDirectory directory, string shown)
    {
        var silent = Options(PresetSystem.Linux).Where(o => Name(o).StartsWith("linux.domain.", StringComparison.Ordinal)).Where(o => !Changes(o)).Select(o => Name(o)["linux.domain.".Length..]).ToList();

        Assert.Empty(shown.Split(' ').Intersect(silent));
        Assert.Contains("groupPolicyAccess", silent);
        Assert.Contains("netbiosDomain", silent);

        bool Changes(PropertyInfo[] option)
        {
            Preset without = Create(), with = Create();
            Set(with, option, Active(option[^1], new Preset(), option));
            return JsonSerializer.Serialize(PresetSummary.Describe(without)) != JsonSerializer.Serialize(PresetSummary.Describe(with));
        }

        Preset Create()
        {
            var preset = new Preset { System = PresetSystem.Linux };
            (preset.Linux.Domain.Enabled, preset.Linux.Domain.Directory, preset.Linux.Domain.Domain) = (true, directory, "exemple.lan");
            return preset;
        }
    }

    [Fact]
    public void A_directory_is_described_in_a_few_lines()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        var domain = preset.Linux.Domain;
        (domain.Enabled, domain.Directory, domain.Ldap.SearchBase) = (true, LinuxDirectory.Ldap, "dc=exemple,dc=lan");
        (domain.Ldap.SignIn, domain.Ldap.KerberosServer, domain.Realm) = (LinuxLdapSignIn.Kerberos, "kdc.exemple.lan", "EXEMPLE.LAN");
        Assert.Contains("Comptes de l'annuaire LDAP exemple.lan", Titles());
        Assert.Contains("Serveur Kerberos", string.Join('\n', Titles()), StringComparison.Ordinal);

        (domain.Directory, domain.Domain) = (LinuxDirectory.FreeIpa, "exemple.lan");
        Assert.Contains("Jonction au domaine FreeIPA exemple.lan au premier démarrage", Titles());

        List<string> Titles() => [.. PresetSummary.Describe(preset).SelectMany(s => s.Groups).Select(g => g.Title)];
    }

    private static IEnumerable<string> Sections(Preset preset) => PresetSummary.Describe(preset).Select(s => s.Id).Order(StringComparer.Ordinal);

    /// <summary>Preset dont chaque option du système est activée.</summary>
    private static Preset Filled(PresetSystem system)
    {
        var preset = new Preset { System = system };
        foreach (var option in Options(system))
        {
            Set(preset, option, Active(option[^1], new Preset(), option));
        }

        return preset;
    }

    /// <summary>Le résumé change avec cette seule option : dans un preset vide dont les sections parentes sont actives, ou parmi toutes les autres.</summary>
    private static bool Changes(PresetSystem system, PropertyInfo[] option, bool filled)
    {
        Preset without = filled ? Filled(system) : new() { System = system }, with = filled ? Filled(system) : new() { System = system };
        if (filled)
        {
            Set(without, option, Get(new Preset(), option));
        }
        else
        {
            Enable(without, option);
            Enable(with, option);
            Set(with, option, Active(option[^1], new Preset(), option));
        }

        return Text(without) != Text(with);

        static string Text(Preset preset) => JsonSerializer.Serialize(PresetSummary.Describe(preset));
    }

    private static IEnumerable<PropertyInfo[]> Options(PresetSystem system) => Options(typeof(Preset), [], Summarized[system]);

    /// <summary>Chemins des options du modèle, sans entrer dans les éléments des listes.</summary>
    private static IEnumerable<PropertyInfo[]> Options(Type type, PropertyInfo[] parents, Func<string, bool> isSummarized)
    {
        foreach (var property in type.GetProperties().Where(p => p.CanWrite && p.SetMethod!.IsPublic && (parents.Length > 0 || isSummarized(p.Name))))
        {
            PropertyInfo[] path = [.. parents, property];
            if (IsGroup(property))
            {
                foreach (var option in Options(property.PropertyType, path, isSummarized))
                {
                    yield return option;
                }
            }
            else
            {
                yield return path;
            }
        }
    }

    /// <summary>Groupe d'options toujours présent (<c>preset.Output.VirtualDisk</c>).</summary>
    private static bool IsGroup(PropertyInfo property) =>
        property.PropertyType.IsClass && property.PropertyType != typeof(string) && property.PropertyType != typeof(SecretValue)
        && !typeof(IEnumerable).IsAssignableFrom(property.PropertyType) && !IsNullable(property);

    private static bool IsNullable(PropertyInfo property) => new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable;

    private static void Enable(Preset preset, PropertyInfo[] option)
    {
        object target = preset;
        foreach (var parent in option[..^1])
        {
            target = parent.GetValue(target)!;
            if (option[^1].Name != "Enabled" || parent != option[^2])
            {
                target.GetType().GetProperty("Enabled")?.SetValue(target, true);
            }
        }
    }

    private static object? Get(Preset preset, PropertyInfo[] option) => option.Aggregate((object?)preset, (target, property) => property.GetValue(target));

    private static void Set(Preset preset, PropertyInfo[] option, object? value) => option[^1].SetValue(Get(preset, option[..^1]), value);

    /// <summary>Valeur différente de celle d'un preset vide.</summary>
    private static object? Active(PropertyInfo property, Preset empty, PropertyInfo[] option) => Another(property.PropertyType, Get(empty, option));

    private static object? Another(Type type, object? current)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(bool))
        {
            return current is not true;
        }

        if (type == typeof(string))
        {
            return "x-" + current;
        }

        if (type == typeof(int))
        {
            return (current as int? ?? 0) + 1;
        }

        if (type.IsEnum)
        {
            return Enum.GetValues(type).Cast<object>().Last(v => !v.Equals(current));
        }

        if (type == typeof(SecretValue))
        {
            return SecretValue.FromEnvironment("X");
        }

        if (typeof(IList).IsAssignableFrom(type))
        {
            var list = (IList)Activator.CreateInstance(type)!;
            list.Add(Another(type.GetGenericArguments()[0], null));
            return list;
        }

        var item = Activator.CreateInstance(type)!;
        foreach (var property in type.GetProperties().Where(p => p.CanWrite))
        {
            property.SetValue(item, property.Name == "Enabled" ? true : Another(property.PropertyType, property.GetValue(item)));
        }

        return item;
    }

    private static IEnumerable<string> In(string parent, string names) => names.Split(' ').Select(n => parent + "." + n);

    private static string Name(PropertyInfo[] option) => string.Join('.', option.Select(p => Camel(p.Name)));

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
