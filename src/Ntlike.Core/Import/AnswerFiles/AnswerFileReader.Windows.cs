using System.Globalization;
using System.Xml.Linq;
using Ntlike.Core.Additions;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Domain;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Import;

/// <summary>Passes generalize, specialize et oobeSystem.</summary>
public static partial class AnswerFileReader
{
    private sealed partial class Reading
    {
        private void ReadOtherPasses()
        {
            var pnp = original.Component(Generalize, "Microsoft-Windows-PnpSysprep");
            if (_scenario == UnattendScenario.Sysprep)
            {
                _options.PersistAllDeviceInstalls = IsTrue(Value(pnp, "PersistAllDeviceInstalls"));
                _options.DoNotCleanUpNonPresentDevices = IsTrue(Value(pnp, "DoNotCleanUpNonPresentDevices"));
                _options.SkipRearm = Value(original.Component(Generalize, "Microsoft-Windows-Security-SPP"), "SkipRearm") == "1";
            }
        }

        /// <summary>
        /// Nom que NTLite calcule pendant l'installation : <c>[Prompt]</c> le demande, <c>%SERIAL%</c> est le numéro de série. Le preset le
        /// dit à sa façon : le programme de NTLite, qui n'est pas dans l'image, fait place à la question de NTLike.
        /// </summary>
        private void ReadNtliteName()
        {
            if (At(original.Component(Specialize, Shell), "ComputerName") is not { HasElements: false } name)
            {
                return;
            }

            var text = name.Value.Trim();
            var pattern = text.Replace("%SERIAL%", "{SERIAL}", StringComparison.OrdinalIgnoreCase);
            if (text.Equals("[Prompt]", StringComparison.OrdinalIgnoreCase))
            {
                _options.ComputerNameMode = ComputerNameMode.Prompt;
            }
            else if (pattern != text && UnattendValidation.CheckComputerNamePattern(pattern) is null)
            {
                (_options.ComputerNameMode, _options.ComputerName) = (ComputerNameMode.Pattern, pattern);
            }
            else
            {
                return;
            }

            // Un fichier pour deux architectures dit la même chose dans chacune.
            const string deployment = "Microsoft-Windows-Deployment";
            foreach (var part in original.Components.Where(c => c.Pass == Specialize))
            {
                if (part.Name.Equals(Shell, StringComparison.OrdinalIgnoreCase) && At(part.Element, "ComputerName") is { HasElements: false } same && same.Value.Trim() == text)
                {
                    same.Value = "*";
                }
                else if (part.Name.Equals(deployment, StringComparison.OrdinalIgnoreCase))
                {
                    At(part.Element, "RunSynchronous")?.Elements(UnattendXml.Ns + "RunSynchronousCommand")
                        .Where(c => Value(c, "Path")?.Contains("NTLCompName.vbs", StringComparison.OrdinalIgnoreCase) == true).Remove();
                }
            }

            if (_options.ComputerNameMode != ComputerNameMode.Prompt)
            {
                return;
            }

            if (original.Component(Specialize, deployment) is not { } component)
            {
                component = UnattendXml.Component(deployment, original.Architecture);
                name.Parent!.AddAfterSelf(component);
                original.Components.Add(new AnswerFileComponent(Specialize, deployment, original.Architecture, component));
            }

            if (At(component, "RunSynchronous") is not { } commands)
            {
                commands = new XElement(UnattendXml.Ns + "RunSynchronous");
                component.Add(commands);
            }

            commands.AddFirst(new XElement(
                UnattendXml.Ns + "RunSynchronousCommand",
                new XElement(UnattendXml.Ns + "Order", -1),
                new XElement(UnattendXml.Ns + "Path", ComputerNamePrompt.Command),
                new XElement(UnattendXml.Ns + "Description", ComputerNamePrompt.CommandDescription)));
        }

        private void ReadSpecialize()
        {
            ReadNtliteName();
            var shell = original.Component(Specialize, Shell);
            switch (Value(shell, "ComputerName"))
            {
                // Windows choisit un nom au hasard ; un nom demandé se reconnaît à la commande qui pose la question.
                case null or "*":
                    break;
                case var name when ComputerNameRules.Check(name) is null:
                    _options.ComputerNameMode = ComputerNameMode.Fixed;
                    _options.ComputerName = name;
                    break;
            }

            _options.CopyProfile = _scenario == UnattendScenario.Sysprep && IsTrue(Value(shell, "CopyProfile"));
            if (_scenario is UnattendScenario.ImageEmbedded or UnattendScenario.Sysprep && Value(shell, "ProductKey") is { } key && UnattendValidation.CheckProductKey(key) is null)
            {
                _options.ProductKey = key;
            }

            var user = At(original.Component(WindowsPE, Setup), "UserData");
            var oobe = original.Component(OobeSystem, Shell);
            string? Name(string setupName, string shellName) =>
                (Value(oobe, shellName) ?? Value(shell, shellName) ?? Value(user, setupName)) is { Length: <= 256 } value ? value : null;
            _options.RegisteredOwner = Name("FullName", "RegisteredOwner");
            _options.RegisteredOrganization = Name("Organization", "RegisteredOrganization");
            _options.SkipAutoActivation = IsTrue(Value(original.Component(Specialize, "Microsoft-Windows-Security-SPP-UX"), "SkipAutoActivation"));
            _options.DisableCeip = Value(original.Component(Specialize, "Microsoft-Windows-SQMApi"), "CEIPEnabled") == "0";
            ReadRemoteDesktop();
            ReadDomain(At(original.Component(Specialize, Join), "Identification"));
            ReadSpecializeCommands();
            MoveJoin();
        }

        /// <summary>
        /// Nom demandé, ou calculé d'après l'ordinateur : la jonction est faite après l'installation, sous ce nom. Celle du fichier, et les
        /// comptes du domaine qu'elle permet d'ajouter, ne sont donc pas gardés en XML : ils s'appliqueraient avant, avec le mot de passe en clair.
        /// </summary>
        private void MoveJoin()
        {
            var mode = _options.ComputerNameMode;
            if (!DomainPlanner.IsMovedToPostSetup(_options, _domain) && !(mode == ComputerNameMode.Pattern && _domain is { Mode: DomainJoinMode.Unattend, UnsecureJoin: false }))
            {
                return;
            }

            var joins = original.Components.Where(c => c.Pass == Specialize && c.Name.Equals(Join, StringComparison.OrdinalIgnoreCase)).ToList();
            var main = original.Component(Specialize, Join);
            foreach (var other in joins.Where(j => j.Element != main && At(j.Element, "Identification") is { } same && AnswerFileCanon.Same(same, At(main, "Identification")!)))
            {
                Remove(other);
            }

            var accounts = original.Components.Where(c => c.Pass == OobeSystem && c.Name.Equals(Shell, StringComparison.OrdinalIgnoreCase) && Accounts(c.Element) is not null).ToList();
            if (Accounts(original.Component(OobeSystem, Shell)) is { } kept)
            {
                accounts.Where(c => Accounts(c.Element) is { } same && same != kept && AnswerFileCanon.Same(same, kept)).ToList().ForEach(RemoveAccounts);
            }

            // Ce que le preset n'a pas pu prendre se voit sur la jonction que NTLike écrirait dans le fichier de réponses.
            _options.ComputerNameMode = ComputerNameMode.Random;
            var written = Generate();
            _options.ComputerNameMode = mode;
            _lost.AddRange(AnswerFileComparer.Compare(original, written).Where(d => d.Kind != AnswerFileDifferenceKind.Added
                && (d.Path.Contains("/DomainAccounts/", StringComparison.Ordinal)
                    || (d.Path.StartsWith($"{Specialize}/{Join}", StringComparison.OrdinalIgnoreCase) && !SetupJoinOnly.Any(n => d.Path.Contains(n, StringComparison.Ordinal))))));

            _domain.Mode = DomainJoinMode.PostSetup;
            foreach (var join in joins)
            {
                Remove(join);
            }

            accounts.ForEach(RemoveAccounts);

            static XElement? Accounts(XElement? shell) => At(shell, "UserAccounts", "DomainAccounts");

            void RemoveAccounts(AnswerFileComponent component)
            {
                Accounts(component.Element)?.Remove();
                if (At(component.Element, "UserAccounts") is { HasElements: false } empty)
                {
                    empty.Remove();
                }

                if (!component.Element.HasElements)
                {
                    Remove(component);
                }
            }

            void Remove(AnswerFileComponent component)
            {
                if (original.Components.Remove(component))
                {
                    component.Element.Remove();
                }
            }
        }

        /// <summary>Réglages de la jonction que fait le programme d'installation ; le domaine du compte est toujours lu.</summary>
        private static readonly string[] SetupJoinOnly = ["/DebugJoin", "/TimeoutPeriodInSeconds", "/Credentials/Domain"];

        /// <summary>Partie de la jonction déplacée que le preset n'a pas.</summary>
        private readonly List<AnswerFileDifference> _lost = [];

        private void ReadRemoteDesktop()
        {
            var level = Value(original.Component(Specialize, "Microsoft-Windows-TerminalServices-RDP-WinStationExtensions"), "UserAuthentication");
            var groups = At(original.Component(Specialize, "Networking-MPSSVC-Svc"), "FirewallGroups")?.Elements().ToList() ?? [];
            _options.EnableRemoteDesktop = Value(original.Component(Specialize, "Microsoft-Windows-TerminalServices-LocalSessionManager"), "fDenyTSConnections") is { } denied && !IsTrue(denied)
                && level is "0" or "1"
                && groups.Any(g => Value(g, "Group") is "Remote Desktop" or "@FirewallAPI.dll,-28752" && IsTrue(Value(g, "Active")) && "all".Equals(Value(g, "Profile"), StringComparison.OrdinalIgnoreCase));
            _options.RemoteDesktopRequireNla = !_options.EnableRemoteDesktop || level == "1";
        }

        private void ReadDomain(XElement? identification)
        {
            if (Value(identification, "JoinWorkgroup") is { } workgroup && UnattendValidation.CheckWorkgroupName(workgroup) is null)
            {
                _hasDomain = true;
                _domain.Mode = DomainJoinMode.Workgroup;
                _domain.Workgroup = workgroup;
                return;
            }

            if (Value(identification, "JoinDomain") is not { } name || UnattendValidation.CheckDomainName(name) is not null)
            {
                return;
            }

            _hasDomain = true;
            _domain.Mode = DomainJoinMode.Unattend;
            _domain.Domain = name;
            if (Value(identification, "MachineObjectOU") is { } unit && UnattendValidation.CheckOrganizationalUnit(unit) is null)
            {
                _domain.OrganizationalUnit = unit;
            }

            if (IsTrue(Value(identification, "UnsecureJoin")))
            {
                _domain.UnsecureJoin = true;
                _domain.MachinePassword = Value(identification, "MachinePassword") is { } machine ? SecretValue.FromPlain(machine) : null;
            }
            else if (At(identification, "Credentials") is { } credentials && Value(credentials, "Username") is { } user && UnattendValidation.CheckJoinUsername(user) is null
                && At(credentials, "Password") is { HasElements: false, Value.Length: > 0 } password)
            {
                _domain.Username = user;
                _domain.Password = SecretValue.FromPlain(password.Value);
                _domain.CredentialDomain = Value(credentials, "Domain") is { } domain && !domain.Equals(name, StringComparison.OrdinalIgnoreCase) ? domain : null;
            }

            foreach (var list in At(original.Component(OobeSystem, Shell), "UserAccounts", "DomainAccounts")?.Elements(UnattendXml.Ns + "DomainAccountList") ?? [])
            {
                foreach (var account in list.Elements(UnattendXml.Ns + "DomainAccount").Where(a => Value(a, "Group") == "Administrators" && Value(a, "Name") is not null))
                {
                    if (Value(list, "Domain") is { } domain)
                    {
                        _domain.LocalAdministrators.Add($@"{domain}\{Value(account, "Name")}");
                    }
                }
            }
        }

        private void ReadSpecializeCommands()
        {
            if (Commands(At(original.Component(Specialize, "Microsoft-Windows-Deployment"), "RunSynchronous"), "RunSynchronousCommand", "Path") is not { } commands)
            {
                return;
            }

            // Commandes que NTLike écrit en tête pour certains réglages, dans cet ordre.
            bool TakeFirst(string line)
            {
                if (commands.Count == 0 || AnswerFileCanon.Command(commands[0].CommandLine) != AnswerFileCanon.Command(line))
                {
                    return false;
                }

                commands.RemoveAt(0);
                return true;
            }

            if (TakeFirst(ComputerNamePrompt.Command))
            {
                _options.ComputerNameMode = ComputerNameMode.Prompt;
            }

            _options.EnableBuiltInAdministrator = TakeFirst(UnattendGenerator.EnableAdministratorCommand);
            _options.BypassNetworkRequirement = TakeFirst(UnattendGenerator.BypassNroCommand);
            if (_scenario == UnattendScenario.MediaInstall && !_hasRule
                && original.Component(WindowsPE, Setup)?.Descendants(UnattendXml.Ns + "TypeID").Any(t => t.Value.Trim().Equals(UnattendDiskLayout.RecoveryGptTypeId, StringComparison.OrdinalIgnoreCase)) == true)
            {
                TakeFirst(UnattendGenerator.RecoveryAttributesCommand);
            }

            if (_scenario != UnattendScenario.MediaInstall)
            {
                _options.DisableUac = TakeFirst(UnattendGenerator.DisableLuaCommand);
            }

            TakeOwn(
                commands, _ownSpecialize, PostSetupTriggers.SpecializeCommandLine, NetworkAdapters.Command, FogModelDriversPlanner.AnswerFileCommand,
                FogModelDriversPlanner.FormerAnswerFileCommand);
            _options.SpecializeCommands = commands;
        }

        /// <summary>Commandes ajoutées par d'autres parties du preset : elles y sont remises à la construction.</summary>
        private static void TakeOwn(List<UnattendCommand> commands, List<UnattendCommand> own, params string[] lines)
        {
            // Elles suivent toutes les autres : à une autre place, ce sont des commandes comme les autres.
            while (commands.Count > 0 && lines.Contains(commands[^1].CommandLine))
            {
                commands[^1].Order = 0;
                own.Insert(0, commands[^1]);
                commands.RemoveAt(commands.Count - 1);
            }
        }

        private void ReadOobe()
        {
            var shell = original.Component(OobeSystem, Shell);
            var accounts = At(shell, "UserAccounts");
            var administrator = At(accounts, "AdministratorPassword");
            if (administrator is not null && Password(administrator) is { Length: > 0 } password)
            {
                _options.AdministratorPassword = SecretValue.FromPlain(password);
            }

            foreach (var item in At(accounts, "LocalAccounts")?.Elements(UnattendXml.Ns + "LocalAccount") ?? [])
            {
                if (Value(item, "Name") is { } name && UnattendValidation.CheckAccountName(name) is null && Password(At(item, "Password")) is { } secret
                    && _options.LocalAccounts.All(a => !a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    _options.LocalAccounts.Add(new LocalAccount
                    {
                        Name = name,
                        DisplayName = Value(item, "DisplayName"),
                        Description = Value(item, "Description"),
                        IsAdministrator = Value(item, "Group")?.Split(';', StringSplitOptions.TrimEntries).Contains("Administrators", StringComparer.OrdinalIgnoreCase) == true,
                        Password = secret.Length == 0 ? null : SecretValue.FromPlain(secret),
                    });
                }
            }

            var first = Commands(At(shell, "FirstLogonCommands"), "SynchronousCommand", "CommandLine");
            ReadAutoLogon(At(shell, "AutoLogon"), first);
            if (first is not null)
            {
                TakeOwn(first, _ownFirstLogon, PostSetupPlanner.FirstLogonCommandLine);
                _options.FirstLogonCommands = first;
            }

            _options.HidePasswords = _hidden > 0 || _plain == 0;
            var pages = At(shell, "OOBE");
            var provided = UnattendAccounts.AreProvided(_options, _domain, isServer: false);
            _options.HideEulaPage = IsTrue(Value(pages, "HideEULAPage"));
            _options.HideOemRegistration = IsTrue(Value(pages, "HideOEMRegistrationScreen"));
            _options.HideOnlineAccountScreens = IsTrue(Value(pages, "HideOnlineAccountScreens"));

            // Sans compte, NTLike laisse de lui-même la page de création : le choix par défaut dit la même chose.
            _options.HideLocalAccountScreen = IsTrue(Value(pages, "HideLocalAccountScreen")) || !provided;
            var wireless = IsTrue(Value(pages, "HideWirelessSetupInOOBE"));
            _options.HideWirelessSetup = wireless == provided ? null : wireless;
            if (int.TryParse(Value(pages, "ProtectYourPC"), NumberStyles.None, CultureInfo.InvariantCulture, out var protect) && protect is >= 1 and <= 3)
            {
                _options.ProtectYourPc = (ProtectYourPcLevel)protect;
            }
        }

        private void ReadAutoLogon(XElement? element, List<UnattendCommand>? first)
        {
            if (!IsTrue(Value(element, "Enabled")) || Value(element, "Username") is not { } user || Password(At(element, "Password")) is not { } password)
            {
                return;
            }

            var logon = _options.AutoLogon;
            logon.Enabled = true;
            logon.Username = user;
            logon.Domain = Value(element, "Domain");

            // Windows ouvre une session de plus que ce nombre ; pour une seule, NTLike remet le compteur à zéro à la première.
            var count = int.TryParse(Value(element, "LogonCount"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : 1;
            var isOnce = count == 1 && first is [{ CommandLine: var line }, ..] && AnswerFileCanon.Command(line) == AnswerFileCanon.Command(UnattendGenerator.ResetAutoLogonCountCommand);
            if (isOnce)
            {
                first!.RemoveAt(0);
            }

            logon.LogonCount = isOnce ? 1 : (int)Math.Min(int.MaxValue, count + 1L);

            // Le mot de passe du compte sert déjà à la connexion automatique.
            var known = logon.Domain is not null ? null
                : _options.LocalAccounts.FirstOrDefault(a => a.Name.Equals(user, StringComparison.OrdinalIgnoreCase)) is { } account ? account.Password?.Data
                : user.Equals(UnattendAccounts.BuiltInAdministrator, StringComparison.OrdinalIgnoreCase) ? _options.AdministratorPassword?.Data : null;
            logon.Password = password.Length == 0 || password == known ? null : SecretValue.FromPlain(password);
        }
    }
}
