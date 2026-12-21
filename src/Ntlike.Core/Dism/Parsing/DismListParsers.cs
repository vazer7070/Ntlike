using Ntlike.Core.Imaging;

namespace Ntlike.Core.Dism.Parsing;

/// <summary>Analyse de <c>dism /Get-MountedImageInfo</c> (« No mounted images found. » → liste vide).</summary>
public static class MountedImageParser
{
    /// <summary>Images montées décrites par la sortie ; les blocs sans <c>Mount Dir</c> sont ignorés.</summary>
    public static IReadOnlyList<MountedImageInfo> Parse(string? text)
    {
        var result = new List<MountedImageInfo>();
        foreach (var record in DismRecordReader.Read(text))
        {
            var mountDir = record.GetAny("Mount Dir", "Mount Directory");
            if (string.IsNullOrWhiteSpace(mountDir))
            {
                continue;
            }

            result.Add(new MountedImageInfo
            {
                MountDir = mountDir,
                ImageFile = record.GetAny("Image File", "Image Path") ?? string.Empty,
                Index = ImageInfoParser.ParseInt(record.GetAny("Image Index", "Index")) ?? 0,
                ReadWrite = DismStates.ParseYesNo(record.GetAny("Mounted Read/Write", "Mounted ReadWrite", "Read/Write")) ?? false,
                Status = record.Get("Status") ?? string.Empty,
            });
        }

        return result;
    }
}

/// <summary>Analyse de <c>dism /Get-ProvisionedAppxPackages</c>.</summary>
public static class AppxPackageParser
{
    /// <summary>
    /// Applications provisionnées. Un bloc doit porter <c>PackageName</c> ou <c>DisplayName</c> ; si <c>DisplayName</c>
    /// manque, il est déduit du nom complet (partie avant le premier <c>_</c>).
    /// </summary>
    public static IReadOnlyList<AppxPackageInfo> Parse(string? text)
    {
        var result = new List<AppxPackageInfo>();
        foreach (var record in DismRecordReader.Read(text))
        {
            var packageName = record.Get("PackageName")?.Trim() ?? string.Empty;
            var displayName = record.Get("DisplayName")?.Trim() ?? string.Empty;
            if (packageName.Length == 0 && displayName.Length == 0)
            {
                continue;
            }

            if (displayName.Length == 0)
            {
                var underscore = packageName.IndexOf('_', StringComparison.Ordinal);
                displayName = underscore > 0 ? packageName[..underscore] : packageName;
            }

            result.Add(new AppxPackageInfo
            {
                DisplayName = displayName,
                Version = Optional(record.Get("Version")),
                Architecture = Optional(record.Get("Architecture")),
                ResourceId = Optional(record.Get("ResourceId")),
                PackageName = packageName,
                Regions = Optional(record.Get("Regions")),
            });
        }

        return result;
    }

    internal static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Analyse de <c>dism /Get-Capabilities</c> (liste ou <c>/Format:Table</c>).</summary>
public static class CapabilityParser
{
    /// <summary>Capacités ; les blocs sans <c>Capability Identity</c> sont ignorés. L'état brut est conservé.</summary>
    public static IReadOnlyList<CapabilityInfo> Parse(string? text)
    {
        var result = new List<CapabilityInfo>();
        foreach (var record in DismRecordReader.Read(text))
        {
            var name = record.GetAny("Capability Identity", "Capability Name", "Identity");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var raw = record.Get("State")?.Trim() ?? string.Empty;
            result.Add(new CapabilityInfo { Name = name.Trim(), RawState = raw, State = DismStates.ParseInstallState(raw) });
        }

        return result;
    }
}

/// <summary>Analyse de <c>dism /Get-Features</c> (liste ou <c>/Format:Table</c>).</summary>
public static class FeatureParser
{
    /// <summary>Fonctionnalités ; les blocs sans <c>Feature Name</c> sont ignorés. L'état brut est conservé.</summary>
    public static IReadOnlyList<FeatureInfo> Parse(string? text)
    {
        var result = new List<FeatureInfo>();
        foreach (var record in DismRecordReader.Read(text))
        {
            var name = record.Get("Feature Name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var raw = record.Get("State")?.Trim() ?? string.Empty;
            result.Add(new FeatureInfo { Name = name.Trim(), RawState = raw, State = DismStates.ParseFeatureState(raw) });
        }

        return result;
    }
}

/// <summary>Analyse de <c>dism /Get-Packages</c> (liste ou <c>/Format:Table</c>).</summary>
public static class PackageParser
{
    /// <summary>Paquets ; les blocs sans <c>Package Identity</c> sont ignorés. <c>Install Time</c> reste textuel (format variable).</summary>
    public static IReadOnlyList<PackageInfo> Parse(string? text)
    {
        var result = new List<PackageInfo>();
        foreach (var record in DismRecordReader.Read(text))
        {
            var identity = record.Get("Package Identity");
            if (string.IsNullOrWhiteSpace(identity))
            {
                continue;
            }

            var raw = record.Get("State")?.Trim() ?? string.Empty;
            result.Add(new PackageInfo
            {
                Identity = identity.Trim(),
                RawState = raw,
                State = DismStates.ParseInstallState(raw),
                ReleaseType = AppxPackageParser.Optional(record.Get("Release Type")),
                InstallTime = AppxPackageParser.Optional(record.Get("Install Time")),
            });
        }

        return result;
    }
}

/// <summary>Analyse de <c>dism /Get-Drivers</c> (liste ou <c>/Format:Table</c>).</summary>
public static class DriverParser
{
    /// <summary>Pilotes ; les blocs sans <c>Published Name</c> sont ignorés. La date reste textuelle (format de l'hôte).</summary>
    public static IReadOnlyList<DriverInfo> Parse(string? text)
    {
        var result = new List<DriverInfo>();
        foreach (var record in DismRecordReader.Read(text))
        {
            var published = record.Get("Published Name");
            if (string.IsNullOrWhiteSpace(published))
            {
                continue;
            }

            result.Add(new DriverInfo
            {
                PublishedName = published.Trim(),
                OriginalFileName = AppxPackageParser.Optional(record.Get("Original File Name")),
                Inbox = DismStates.ParseYesNo(record.Get("Inbox")) ?? false,
                ClassName = AppxPackageParser.Optional(record.Get("Class Name")),
                ProviderName = AppxPackageParser.Optional(record.Get("Provider Name")),
                Date = AppxPackageParser.Optional(record.Get("Date")),
                Version = AppxPackageParser.Optional(record.Get("Version")),
                BootCritical = DismStates.ParseYesNo(record.Get("Boot Critical")),
            });
        }

        return result;
    }
}
