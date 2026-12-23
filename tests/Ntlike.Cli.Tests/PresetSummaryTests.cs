using System.Collections;
using System.Reflection;
using System.Text.Json;
using Ntlike.Cli.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests;

/// <summary>Chaque option du modèle est activée tour à tour : le résumé doit en parler, ou l'option figure dans <see cref="Details"/>.</summary>
public sealed class PresetSummaryTests
{
    /// <summary>Le système d'une image Linux a son propre résumé.</summary>
    private static readonly string[] NotSummarized =
        [nameof(Preset.SchemaVersion), nameof(Preset.Name), nameof(Preset.System), nameof(Preset.Description), nameof(Preset.Author), nameof(Preset.CreatedAt), nameof(Preset.ModifiedAt), nameof(Preset.Linux)];

    /// <summary>Options qui précisent un réglage affiché, ou que seul un autre mode affiche (nom de l'ordinateur, domaine).</summary>
    private static readonly string[] Details =
    [
        .. In("features", "featureSource limitAccess capabilitySource"),
        .. In("updates", "autoOrder"),
        .. In("updates.online", "includePreviews folder"),
        .. In("drivers", "skipArchitectureMismatch"),
        .. In("settings.appearance", "enforce"),
        .. In("unattend", "architecture systemLocale userLocale acceptEula autoProductKey diskId wipeDisk efiPartitionSizeMb recoveryPartitionSizeMb systemPartitionSizeMb computerName remoteDesktopRequireNla skipAutoActivation disableCeip persistAllDeviceInstalls doNotCleanUpNonPresentDevices skipRearm hideEulaPage hideOemRegistration hideOnlineAccountScreens hideWirelessSetup hideLocalAccountScreen protectYourPc administratorPassword hidePasswords"),
        .. In("unattend.autoLogon", "password domain"),
        .. In("domain", "workgroup username credentialDomain password unsecureJoin machinePassword offlineBlobFile blobMethod retryCount retryDelaySeconds rebootAfterJoin"),
        .. In("postSetup", "waitForNetwork networkTimeoutSeconds cleanupAnswerFiles deletePayloadWhenDone maximumRestarts logDirectory wingetUseClientModule chocolateyBootstrapUrl"),
        .. In("output", "isoBootMode isoNoPrompt isoBootCertificate"),
        .. In("output.virtualDisk", "fixedSize editionIndex recoveryPartition"),
        .. In("deployment.fog", "apiToken userToken ignoreCertificateErrors allowInsecureHttp authMode oAuthClientId oAuthClientSecret oAuthScope caFingerprint caCertificatePath clientMsiPath clientDownloadUrl clientMsiSha256 agentEnrollmentToken clientServerAddress clientHttps clientTray delayClientUntilSetupComplete imagePath osId imageTypeId partitionTypeId storageGroupId imageCompression ipxeFilesBaseUrl ipxeMenuEntryName ipxeMenuDescription"),
        .. In("deployment.fog.publish", "groupKernelArguments groupActiveDirectory userName password"),
        .. In("deployment.fog.registration", "slug name nextNumber addMenuEntry defaultForUnknownHosts groups useFirmwareProductKey productKey"),
        .. In("deployment.fog.menu", "timeoutSeconds hidden hiddenTimeoutSeconds noMenu biosExitType efiExitType defaultEntry"),
        .. In("deployment.fog.capture", "virtualSwitch hostName memoryMb diskSizeGb editionIndex timeoutMinutes removeWhenDone variant fileSystem swapMb"),
        .. In("deployment.fog.capture.ssh", "enabled host port userName password keyFile hostKeyFingerprint"),
        .. In("deployment.fog.modelDrivers", "serverDirectory"),
        .. In("deployment.fog", "linuxHostName"),
        .. In("deployment.fog.ssh", "enabled host port userName password keyFile hostKeyFingerprint"),
        .. In("deployment.wds", "useRemoting installImageName installImageDescription installImageIndex bootImageName allowHandsFreeOverride clientDomain clientUsername clientPassword stagingPath bootImagePath includeBiosClients"),
        .. In("deployment.network", "shareUser sharePassword driversByModel autoReboot imageFileName imageIndex embedSharePassword autoDetectFirmware useBootEx keyboardLayout winPEOptionalComponents kitImageSource stageImage networkTimeoutSeconds"),
        .. In("deployment.pxe", "serverAddress subnet subnetMask rangeStart rangeEnd gateway dnsServers biosBootFile uefiX64BootFile uefiX86BootFile uefiArm64BootFile ipxeBootFile httpBootUrl"),
        .. In("deployment.pxe.linux", "source url nfsPath publish serverFolder folder entry menuSeconds kernelParameters removeKernelParameters bootFiles fogHostName machines"),
    ];

    [Fact]
    public void Every_active_option_appears_or_is_a_known_detail()
    {
        var silent = Options(typeof(Preset), [])
            .Where(option => !Changes(option, filled: false) && !Changes(option, filled: true))
            .Select(Name)
            .ToList();

        Assert.Equal(Details.Order(StringComparer.Ordinal), silent.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_section_appears_when_everything_is_active()
    {
        var preset = new Preset();
        foreach (var option in Options(typeof(Preset), []))
        {
            Set(preset, option, Active(option[^1], new Preset(), option));
        }

        var expected = typeof(Preset).GetProperties().Where(p => p.CanWrite && !NotSummarized.Contains(p.Name)).SelectMany(p =>
            p.Name == nameof(Preset.Deployment) ? typeof(DeploymentOptions).GetProperties().Select(d => "deployment." + Camel(d.Name)) : [Camel(p.Name)]);

        Assert.Equal(expected.Order(StringComparer.Ordinal), PresetSummary.Describe(preset).Select(s => s.Id).Order(StringComparer.Ordinal));
    }

    /// <summary>Le résumé change avec cette seule option : dans un preset vide dont les sections parentes sont actives, ou parmi toutes les autres.</summary>
    private static bool Changes(PropertyInfo[] option, bool filled)
    {
        Preset without = new(), with = new();
        foreach (var other in filled ? Options(typeof(Preset), []) : [])
        {
            Set(without, other, Active(other[^1], new Preset(), other));
            Set(with, other, Active(other[^1], new Preset(), other));
        }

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

    /// <summary>Chemins des options du modèle, sans entrer dans les éléments des listes.</summary>
    private static IEnumerable<PropertyInfo[]> Options(Type type, PropertyInfo[] parents)
    {
        foreach (var property in type.GetProperties().Where(p => p.CanWrite && p.SetMethod!.IsPublic && (parents.Length > 0 || !NotSummarized.Contains(p.Name))))
        {
            PropertyInfo[] path = [.. parents, property];
            if (IsGroup(property))
            {
                foreach (var option in Options(property.PropertyType, path))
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
