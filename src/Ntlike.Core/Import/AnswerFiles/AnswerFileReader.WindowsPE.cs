using System.Globalization;
using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Import;

/// <summary>Langue, disque, édition, clé, pilotes et commandes de l'installation.</summary>
public static partial class AnswerFileReader
{
    private sealed partial class Reading
    {
        private void ReadLocale()
        {
            // La valeur retenue est celle de l'ordinateur installé ; une autre langue pendant l'installation reste un fragment.
            string? Read(params string[] names) => new[] { OobeSystem, Specialize }
                .Select(p => Value(original.Component(p, International), names[0]))
                .Append(Value(original.Component(WindowsPE, International + "-WinPE"), names[0]))
                .FirstOrDefault(v => v is not null);

            _options.UILanguage = Read("UILanguage") ?? Value(original.Component(WindowsPE, International + "-WinPE"), "SetupUILanguage", "UILanguage") ?? string.Empty;
            _options.InputLocale = Read("InputLocale") ?? string.Empty;
            _options.SystemLocale = Read("SystemLocale") ?? string.Empty;
            _options.UserLocale = Read("UserLocale") ?? string.Empty;
            _options.TimeZone = Value(original.Component(OobeSystem, Shell), "TimeZone") ?? Value(original.Component(Specialize, Shell), "TimeZone") ?? string.Empty;
        }

        private void ReadWindowsPE()
        {
            var setup = original.Component(WindowsPE, Setup);
            var user = At(setup, "UserData");
            _options.AcceptEula = IsTrue(Value(user, "AcceptEula"));
            if (_scenario is not (UnattendScenario.MediaInstall or UnattendScenario.WdsClient))
            {
                _options.AcceptEula = true;
                return;
            }

            if (Value(user, "ProductKey", "Key") is { } key && UnattendValidation.CheckProductKey(key) is null)
            {
                _options.ProductKey = key;
            }

            // Une clé que le fichier ne donne pas ne doit pas apparaître à la construction.
            _options.AutoProductKey = false;
            ReadDrivers();
            ReadEdition(At(setup, "ImageInstall", "OSImage", "InstallFrom"));
            if (_scenario == UnattendScenario.WdsClient)
            {
                ReadWds(At(setup, "WindowsDeploymentServices"));
            }

            if (Value(setup, "DynamicUpdate", "Enable") is { } dynamic && !IsTrue(dynamic) && Value(setup, "DynamicUpdate", "WillShowUI") == "Never")
            {
                _options.DisableDynamicUpdate = true;
            }

            ReadSetupCommands(setup);
            if (!_hasRule)
            {
                ReadDisk(setup);
            }

            if (Value(original.Component(OfflineServicing, "Microsoft-Windows-LUA-Settings"), "EnableLUA") is { } lua && !IsTrue(lua))
            {
                _options.DisableUac = true;
            }
        }

        private void ReadDrivers()
        {
            var items = At(original.Component(WindowsPE, "Microsoft-Windows-PnpCustomizationsWinPE"), "DriverPaths")?.Elements().ToList() ?? [];

            // Un dossier avec des identifiants reste en XML, et avec lui toute la liste : son ordre compte.
            if (items.All(i => i.Name.LocalName == "PathAndCredentials" && i.Elements().All(e => e.Name.LocalName == "Path") && Value(i, "Path") is { } path
                && path.Length <= UnattendValidation.MaxCommandPathLength && !path.Any(char.IsControl)))
            {
                _options.WinPEDriverPaths = items.Select(i => Value(i, "Path")!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        private void ReadEdition(XElement? from)
        {
            foreach (var item in from?.Elements(UnattendXml.Ns + "MetaData") ?? [])
            {
                var value = Value(item, "Value");
                switch (Value(item, "Key")?.ToUpperInvariant())
                {
                    case "/IMAGE/INDEX" when _options.EditionName is null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index > 0:
                        _options.EditionIndex ??= index;
                        break;
                    case "/IMAGE/NAME" when _options.EditionIndex is null && value is not null:
                        _options.EditionName ??= value;
                        break;
                }
            }
        }

        private void ReadWds(XElement? services)
        {
            _wds = new WdsOptions { Enabled = true, ConfigureClientUnattend = true, ImageGroup = string.Empty };
            if (At(services, "Login", "Credentials") is { } login && Value(login, "Username") is { } user)
            {
                _wds.ClientUsername = user;
                _wds.ClientDomain = Value(login, "Domain");
                _wds.ClientPassword = At(login, "Password") is { HasElements: false, Value.Length: > 0 } password ? SecretValue.FromPlain(password.Value) : null;
            }

            var image = At(services, "ImageSelection", "InstallImage");
            _wds.InstallImageName = Value(image, "ImageName");
            _wds.ImageGroup = Value(image, "ImageGroup") ?? string.Empty;
        }

        private void ReadSetupCommands(XElement? setup)
        {
            if (Commands(At(setup, "RunSynchronous"), "RunSynchronousCommand", "Path") is not { } commands)
            {
                return;
            }

            // Installation sur le disque choisi par NTLike : ses commandes ferment la liste, ses scripts sont dans le fichier.
            var own = SetupDiskScript.Commands;
            if (readRule && _scenario == UnattendScenario.MediaInstall && commands.Count >= own.Count
                && commands.Skip(commands.Count - own.Count).Select(c => c.CommandLine).SequenceEqual(own.Select(c => c.CommandLine))
                && DiskRuleReader.TryRead(original, _options, out var edition))
            {
                _hasRule = true;
                _media = edition is null ? null : new MediaOptions { EditionConfig = new EditionConfigOptions { EditionId = edition } };
                commands.RemoveRange(commands.Count - own.Count, own.Count);
            }

            var bypass = RegistryPlanner.LabConfigValues.Select(v => AnswerFileCanon.Command($"reg.exe add \"{RegistryPlanner.LabConfigKey}\" /v {v.Name} /t REG_DWORD /d 1 /f")).ToList();
            if (_scenario == UnattendScenario.MediaInstall && commands.Take(bypass.Count).Select(c => AnswerFileCanon.Command(c.CommandLine)).ToHashSet().SetEquals(bypass) && commands.Count >= bypass.Count)
            {
                _options.BypassHardwareRequirements = true;
                commands.RemoveRange(0, bypass.Count);
            }

            _options.WinPECommands = commands;
        }

        /// <summary>Disposition automatique si elle donne exactement ces partitions ; sinon elles restent un fragment, modifiable à la page des partitions.</summary>
        private void ReadDisk(XElement? setup)
        {
            if (At(setup, "DiskConfiguration") is not { } configuration || configuration.Elements(UnattendXml.Ns + "Disk").ToList() is not [var disk]
                || !int.TryParse(Value(disk, "DiskID"), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return;
            }

            int? Size(Func<XElement, bool> match) => At(disk, "CreatePartitions")?.Elements().Where(match).Select(p => Value(p, "Size"))
                .Select(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : (int?)null).FirstOrDefault(v => v is > 0);
            int Rank(XElement partition) => int.TryParse(Value(partition, "Order"), NumberStyles.None, CultureInfo.InvariantCulture, out var order) ? order : 0;
            bool IsEfi(XElement partition) => "EFI".Equals(Value(partition, "Type"), StringComparison.OrdinalIgnoreCase);

            var trial = new UnattendOptions
            {
                DiskId = number,
                WipeDisk = IsTrue(Value(disk, "WillWipeDisk")),
                EfiPartitionSizeMb = Size(IsEfi) ?? _options.EfiPartitionSizeMb,
            };
            foreach (var layout in Enum.GetValues<DiskLayoutKind>().Where(l => l != DiskLayoutKind.None))
            {
                trial.DiskLayout = layout;
                var recovery = layout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;
                trial.RecoveryPartitionSizeMb = (recovery ? Size(p => Rank(p) == 1) : null) ?? _options.RecoveryPartitionSizeMb;
                trial.SystemPartitionSizeMb = (layout switch
                {
                    DiskLayoutKind.BiosMbr => Size(p => Rank(p) == 1),
                    DiskLayoutKind.BiosMbrWithRecovery => Size(p => Rank(p) == 2),
                    _ => null,
                }) ?? _options.SystemPartitionSizeMb;
                if (UnattendDiskLayout.Resolve(trial, new IssueSink(), null) is not { } spec
                    || !AnswerFileCanon.Same(configuration, UnattendDiskLayout.ToDiskConfiguration(spec, trial))
                    || Target(setup) != (number, spec.WindowsPartitionId))
                {
                    continue;
                }

                _options.DiskLayout = layout;
                _options.DiskId = number;
                _options.WipeDisk = trial.WipeDisk;
                _options.EfiPartitionSizeMb = trial.EfiPartitionSizeMb;
                _options.RecoveryPartitionSizeMb = trial.RecoveryPartitionSizeMb;
                _options.SystemPartitionSizeMb = trial.SystemPartitionSizeMb;
                return;
            }
        }

        /// <summary>Partition qui reçoit Windows.</summary>
        private (int Disk, int Partition)? Target(XElement? setup)
        {
            var target = _scenario == UnattendScenario.WdsClient ? At(setup, "WindowsDeploymentServices", "ImageSelection", "InstallTo") : At(setup, "ImageInstall", "OSImage", "InstallTo");
            return int.TryParse(Value(target, "DiskID"), NumberStyles.None, CultureInfo.InvariantCulture, out var disk)
                && int.TryParse(Value(target, "PartitionID"), NumberStyles.None, CultureInfo.InvariantCulture, out var partition)
                    ? (disk, partition)
                    : null;
        }

        /// <summary>
        /// Commandes d'une liste, dans leur ordre ; null si l'une d'elles porte ce que le preset ne sait pas dire (identifiants, texte trop
        /// long) : la liste entière reste alors en XML, car son ordre compte.
        /// </summary>
        private static List<UnattendCommand>? Commands(XElement? list, string item, string line)
        {
            var result = new List<UnattendCommand>();
            var isFirstLogon = item == "SynchronousCommand";
            foreach (var element in (list?.Elements() ?? []).Select((e, i) => (Element: e, Position: i))
                .OrderBy(e => int.TryParse(Value(e.Element, "Order"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : int.MaxValue)
                .ThenBy(e => e.Position).Select(e => e.Element))
            {
                var command = Value(element, line);
                var reboot = Value(element, "WillReboot");
                if (element.Name.LocalName != item || command is null || command.Length > UnattendValidation.MaxCommandPathLength || command.Any(c => char.IsControl(c) && c != '\t')
                    || element.Elements().Any(e => e.Name.LocalName != line && e.Name.LocalName is not ("Order" or "Description") && e.Name.LocalName != (isFirstLogon ? "RequiresUserInput" : "WillReboot"))
                    || (reboot is not null and not ("Always" or "Never" or "OnRequest"))
                    || Value(element, "Description")?.Any(char.IsControl) == true)
                {
                    return null;
                }

                result.Add(new UnattendCommand
                {
                    CommandLine = command,
                    Description = Value(element, "Description"),
                    WillReboot = isFirstLogon ? null : reboot,
                    RequiresUserInput = isFirstLogon && IsTrue(Value(element, "RequiresUserInput")),
                });
            }

            return result.Count <= UnattendValidation.MaxCommandCount ? result : null;
        }
    }
}
