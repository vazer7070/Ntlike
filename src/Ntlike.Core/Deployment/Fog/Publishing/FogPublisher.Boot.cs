using System.Globalization;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <content>WinPE du kit réseau et inscription des postes inconnus.</content>
public sealed partial class FogPublisher
{
    private sealed partial class Run
    {
        private int? _winpeId;
        private bool _winpeFailed;

        /// <summary>Entrée par défaut choisie par cette publication.</summary>
        private string? _defaultEntry;

        /// <summary>Entrées que cette publication ne laisse plus par défaut.</summary>
        private readonly HashSet<int> _formerDefaults = [];

        /// <summary>Entrée qui enchaîne le script iPXE de l'image Linux ; null si le preset n'en demande pas.</summary>
        private FogPxeMenuEntryDefinition? LinuxNetworkEntry()
        {
            if (Preset.System != PresetSystem.Linux || !Fog.GenerateIpxeMenu || LinuxNetworkSettings.FromPreset(Preset, string.Empty, p => p) is not { } settings)
            {
                return null;
            }

            var (name, description) = LinuxNetworkSettings.FogEntry(Preset);
            return new FogPxeMenuEntryDefinition { Name = name, Description = description, Params = LinuxNetworkScript.FogEntry(settings.Url) };
        }

        // ----- WinPE -----

        /// <summary>
        /// Avec un compte de l'interface web, les fichiers sont envoyés et l'entrée de menu désigne ce média. Sans compte, seule
        /// l'entrée est créée, quand le preset dit où les fichiers sont servis.
        /// </summary>
        private void AddWinPE(List<(FogPublishKind Kind, string Name, Func<Draft, Task> Do)> work)
        {
            var name = Fog.IpxeMenuEntryName?.Trim() ?? string.Empty;
            var hasAccount = FogWebSession.HasAccount(Fog.Publish);
            if (hasAccount || string.IsNullOrWhiteSpace(Fog.IpxeFilesBaseUrl))
            {
                work.Add((FogPublishKind.WinPE, name, WinPEAsync));
            }

            if (hasAccount || !string.IsNullOrWhiteSpace(Fog.IpxeFilesBaseUrl))
            {
                work.Add((FogPublishKind.MenuEntry, name, d => WinPEEntryAsync(d, hasAccount)));
            }
        }

        private async Task WinPEAsync(Draft draft)
        {
            _winpeFailed = true;
            if (await SessionAsync().ConfigureAwait(false) is not { } session)
            {
                draft.Skipped = true;
                draft.Warnings.Add("l'envoi demande un compte de l'interface web de FOG");
                return;
            }

            if (BeforeBuild)
            {
                var known = await FindMediaAsync(session, draft.Name).ConfigureAwait(false);
                draft.Created = known is null;
                draft.Id = _winpeId = known?.Id;
                _winpeFailed = false;
                return;
            }

            var media = owner._inputs.WinPEMediaDirectory;
            var files = new (string Name, string Path)[]
            {
                ("BCD", Path.Combine(media ?? string.Empty, "Boot", "BCD")),
                ("boot.sdi", Path.Combine(media ?? string.Empty, "Boot", "boot.sdi")),
                ("boot.wim", Path.Combine(media ?? string.Empty, "sources", "boot.wim")),
            };
            if (media is null || files.FirstOrDefault(f => !File.Exists(f.Path)) is { Name: not null } missing)
            {
                throw new FileNotFoundException("le WinPE du kit réseau n'est pas construit");
            }

            var existing = await FindMediaAsync(session, draft.Name).ConfigureAwait(false);
            var stored = existing is null ? null : await session.ReadWinPEHashesAsync(existing.Id, cancellationToken).ConfigureAwait(false);
            draft.Created = existing is null;
            draft.Id = _winpeId = existing?.Id;
            var send = new FogWinPEFile?[3];
            long total = 0;
            for (var i = 0; i < files.Length; i++)
            {
                var (name, path) = files[i];
                var hash = stored is null ? null : i switch { 0 => stored.Bcd, 1 => stored.BootSdi, _ => stored.BootWim };
                if (hash is not null && hash == await Sha256Async(path, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                send[i] = new FogWinPEFile(name, () => File.OpenRead(path));
                total += new FileInfo(path).Length;
                draft.Changes.Add(new FogPublishChange(name));
            }

            if (apply && draft.Changes.Count > 0)
            {
                long previous = 0, sent = 0;
                var counter = new Counter(read =>
                {
                    // Chaque fichier recommence à zéro.
                    sent += read >= previous ? read - previous : read;
                    previous = read;
                    Report(total == 0 ? 1 : (double)sent / total);
                });
                await session.SaveWinPEAsync(existing?.Id, draft.Name, Fog.IpxeMenuDescription, send[0], send[1], send[2], counter, cancellationToken).ConfigureAwait(false);
                draft.Id = _winpeId = (await FindMediaAsync(session, draft.Name).ConfigureAwait(false))?.Id
                    ?? throw new InvalidOperationException("FOG n'a pas enregistré le WinPE");
            }

            _winpeFailed = false;
        }

        private async Task<FogWinPEMedia?> FindMediaAsync(FogWebSession session, string name) =>
            (await session.ListWinPEAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

        private async Task WinPEEntryAsync(Draft draft, bool useMedia)
        {
            if (useMedia && _winpeFailed)
            {
                draft.Skipped = true;
                draft.Warnings.Add("le WinPE n'est pas sur le serveur");
                return;
            }

            var definition = new FogPxeMenuEntryDefinition
            {
                Name = draft.Name,
                Description = Fog.IpxeMenuDescription,
                WinpeId = useMedia ? _winpeId : null,
                Params = useMedia && _winpeId is not null ? null : FogIpxe.WimbootScript(Fog.IpxeFilesBaseUrl),
            };
            await EntryAsync(draft, definition, useMedia).ConfigureAwait(false);
        }

        /// <summary>
        /// Crée l'entrée de menu ou met à jour ce que NTLike y écrit ; sa visibilité et son rang restent ceux du serveur, sauf si
        /// <paramref name="show"/> fait reparaître une entrée que NTLike a masquée.
        /// </summary>
        private async Task<int?> EntryAsync(Draft draft, FogPxeMenuEntryDefinition definition, bool useMedia = false, bool show = false)
        {
            if (definition.Validate() is { Count: > 0 } errors)
            {
                throw new ArgumentException(string.Join(" ", errors));
            }

            var existing = await Client.FindPxeMenuEntryAsync(definition.Name, cancellationToken).ConfigureAwait(false);
            if (existing?.Id is not { } id)
            {
                if (draft.Kind == FogPublishKind.MenuEntry)
                {
                    draft.Created = true;
                }
                else
                {
                    draft.Changes.Add(new FogPublishChange("entrée de menu", null, definition.Name));
                }

                Needs(FogClasses.PxeMenu, FogRight.Create);
                var created = apply ? (await Client.CreatePxeMenuEntryAsync(definition, cancellationToken).ConfigureAwait(false)).Id : null;
                if (draft.Kind == FogPublishKind.MenuEntry)
                {
                    draft.Id = created;
                }

                return created;
            }

            if (draft.Kind == FogPublishKind.MenuEntry)
            {
                draft.Id = id;
            }

            var changes = new JsonObject();
            if (draft.Compare("libellé", existing.Description, definition.Description))
            {
                changes["description"] = definition.Description;
            }

            if (useMedia)
            {
                if (definition.WinpeId is { } winpe)
                {
                    if (draft.Compare("WinPE", existing.WinpeId, winpe))
                    {
                        changes["winpeID"] = winpe;
                    }
                }
                else
                {
                    draft.Changes.Add(new FogPublishChange("WinPE"));
                }
            }
            else if (definition.Params is { } script && existing.WinpeId is not > 0 && existing.Params?.ReplaceLineEndings("\n").Trim() != script.Trim())
            {
                draft.Changes.Add(new FogPublishChange("script"));
                changes["params"] = script;
            }

            if (definition.Args is { } args && draft.Compare("paramètres", existing.Args, args))
            {
                changes["args"] = args;
            }

            if (show && existing.RegMenu == FogPxeMenuVisibility.DoNotList)
            {
                draft.Changes.Add(new FogPublishChange("entrée de menu", "masquée", "visible"));
                changes["regMenu"] = definition.RegMenu;
                _showsEntry = true;
            }

            if (changes.Count > 0 || (useMedia && definition.WinpeId is null))
            {
                Needs(FogClasses.PxeMenu, FogRight.Edit);
            }

            if (apply && changes.Count > 0)
            {
                await Client.SendAsync(HttpMethod.Put, FogClasses.PxeMenu, id, changes, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return id;
        }

        // ----- Inscription -----

        private async Task ProfileAsync(Draft draft)
        {
            var options = Fog.Registration;
            var slug = draft.Name;
            var name = string.IsNullOrWhiteSpace(options.Name) ? Preset.Name : options.Name.Trim();
            var mask = options.NameMask.Trim();
            CheckRegistration(draft);

            var profiles = await Client.ListRegistrationProfilesAsync(cancellationToken).ConfigureAwait(false);
            var existing = profiles.FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.OrdinalIgnoreCase));
            var profileId = existing?.Id;

            // Lus avant toute écriture : un compte web refusé ne laisse pas un profil actif sans ses groupes.
            var groups = await MissingProfileGroupsAsync(draft, profileId).ConfigureAwait(false);
            var known = draft.Changes.Count;
            await RetireQuickRegistrationAsync(draft).ConfigureAwait(false);
            if (existing is null)
            {
                // Les différences d'un élément créé ne sont pas montrées ; celles-ci touchent une autre entrée du serveur.
                draft.Notes.AddRange(draft.Changes.Skip(known).Select(c => c.ToString()));
                draft.Changes.RemoveRange(known, draft.Changes.Count - known);
                draft.Created = true;
                _showsEntry = true;
                Needs(FogClasses.RegistrationProfile, FogRight.Create);
                if (groups.Count > 0)
                {
                    Needs(FogClasses.RegistrationProfile, FogRight.Edit);
                }

                if (apply)
                {
                    var created = await Client.CreateAsync(
                        FogClasses.RegistrationProfile,
                        new FogRegistrationProfile
                        {
                            Name = name,
                            Slug = slug,
                            Description = FogSnapinPlanner.GeneratedDescription(Preset),
                            Mask = mask,
                            NextNumber = options.NextNumber,
                            ImageId = _imageId,
                            ProductKey = options.UseFirmwareProductKey,
                            Deploy = options.DeployImmediately,
                            Enabled = groups.Count == 0,
                            ManageMenu = options.AddMenuEntry || options.DefaultForUnknownHosts,
                        },
                        cancellationToken).ConfigureAwait(false);
                    profileId = created.Id;
                    if (groups.Count > 0)
                    {
                        // Actif seulement avec ses groupes : un poste inscrit entre-temps serait déployé sans leurs snapins.
                        var id = profileId ?? throw new InvalidOperationException("FOG n'a pas donné l'identifiant du profil créé.");
                        await AddProfileGroupsAsync(id, groups).ConfigureAwait(false);
                        await Client.UpdateAsync(FogClasses.RegistrationProfile, id, new FogRegistrationProfile { Enabled = true }, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                draft.Notes.Add(existing.NextNumber is { } next
                    ? $"Compteur conservé sur le serveur à {Text(next)}. FOG saute les noms déjà utilisés."
                    : "FOG conserve son compteur. Sa valeur n’est pas disponible.");
                var before = draft.Changes.Count;
                var changes = new FogRegistrationProfile();
                if (draft.Compare("nom", existing.Name, name))
                {
                    changes.Name = name;
                }

                if (draft.Compare("modèle de nom", existing.Mask, mask))
                {
                    changes.Mask = mask;
                }

                if (_imageId is not null || _imageExpected)
                {
                    if (_imageId is null || existing.ImageId != _imageId)
                    {
                        draft.Changes.Add(new FogPublishChange("image", null, _imageName));
                        changes.ImageId = _imageId;
                    }
                }

                changes.Deploy = Flag(draft, "déploiement immédiat", existing.Deploy, options.DeployImmediately);
                changes.ProductKey = Flag(draft, "clé du firmware", existing.ProductKey, options.UseFirmwareProductKey);
                changes.Enabled = Flag(draft, "actif", existing.Enabled, true);
                _showsEntry = changes.Enabled is not null;
                changes.ManageMenu = Flag(draft, "entrée de menu", existing.ManageMenu, options.AddMenuEntry || options.DefaultForUnknownHosts);
                var hasChanges = draft.Changes.Count > before;
                if (hasChanges)
                {
                    Needs(FogClasses.RegistrationProfile, FogRight.Edit);
                }

                if (apply && groups.Count > 0)
                {
                    await AddProfileGroupsAsync(existing.Id!.Value, groups).ConfigureAwait(false);
                }

                if (apply && hasChanges)
                {
                    await Client.UpdateAsync(FogClasses.RegistrationProfile, existing.Id!.Value, changes, cancellationToken).ConfigureAwait(false);
                }
            }

            draft.Id = profileId;
            await SwitchAsync(draft, "FOG_REGISTRATION_ENABLED", "inscription par le réseau", true).ConfigureAwait(false);

            // L'entrée est créée et nommée par FOG.
            var menuId = apply && profileId is { } saved
                ? (await Client.GetAsync<FogRegistrationProfile>(FogClasses.RegistrationProfile, saved, cancellationToken).ConfigureAwait(false))?.MenuId
                : existing?.MenuId;
            await DefaultEntryAsync(draft, RegistrationEntryName(options), menuId).ConfigureAwait(false);
        }

        private static bool? Flag(Draft draft, string label, bool? before, bool after) =>
            draft.Compare(label, before == true ? "oui" : "non", after ? "oui" : "non") ? after : null;

        /// <summary>Groupes demandés que le profil n'a pas encore : l'API de FOG ne les accepte pas, l'interface web si.</summary>
        private async Task<IReadOnlyList<string>> MissingProfileGroupsAsync(Draft draft, int? profileId)
        {
            var names = Names(Fog.Registration.Groups);
            if (names.Count == 0)
            {
                return [];
            }

            if (await SessionAsync().ConfigureAwait(false) is not { } session)
            {
                draft.Warnings.Add("Les groupes du profil demandent un compte de l'interface web de FOG : ils n'ont pas été donnés.");
                return [];
            }

            var current = profileId is { } id ? await session.ListProfileGroupIdsAsync(id, cancellationToken).ConfigureAwait(false) : [];
            var missing = names.Where(n => !_groups.TryGetValue(n, out var group) || !current.Contains(group)).ToList();
            if (missing.Count > 0)
            {
                draft.Changes.Add(new FogPublishChange("groupes", null, string.Join(", ", missing)));
            }

            return missing;
        }

        private async Task AddProfileGroupsAsync(int profileId, IReadOnlyList<string> names)
        {
            var session = await SessionAsync().ConfigureAwait(false) ?? throw new InvalidOperationException("Le compte de l'interface web de FOG n'est plus disponible.");
            await session.AddProfileGroupsAsync(profileId, names.Select(n => _groups[n]), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Inscription rapide : FOG n'accepte dans un profil qu'un nom numéroté. Un nom tiré du numéro de série ou de l'adresse MAC
        /// passe par ses réglages généraux.
        /// </summary>
        private async Task QuickRegistrationAsync(Draft draft)
        {
            var options = Fog.Registration;
            CheckRegistration(draft);
            var settings = await SettingsAsync().ConfigureAwait(false);
            var groups = Names(options.Groups);
            if (groups.Count > 0)
            {
                RequireSetting("FOG_QUICKREG_GROUP_ASSOC");
            }

            RequireSetting("FOG_QUICKREG_IMG_WHEN_REG");
            RequireSetting("FOG_QUICKREG_SYS_NAME");
            if (options.DeployImmediately)
            {
                RequireSetting("FOG_QUICKREG_IMG_ID");
            }

            var hadProfile = await RetireProfileAsync(draft).ConfigureAwait(false);
            if (!options.DeployImmediately)
            {
                await SwitchAsync(draft, "FOG_QUICKREG_IMG_WHEN_REG", "déploiement immédiat", false).ConfigureAwait(false);
            }

            // FOG écrit chaque réglage séparément. Affecter l'image avant d'activer le déploiement.
            if (_imageId is { } image)
            {
                await SettingAsync(draft, "FOG_QUICKREG_IMG_ID", "image", Text(image), string.Empty, _imageName).ConfigureAwait(false);
            }
            else if (_imageExpected)
            {
                draft.Changes.Add(new FogPublishChange("image", null, _imageName));
            }

            await SettingAsync(draft, "FOG_QUICKREG_SYS_NAME", "modèle de nom", FogRegistrationPlugin.ServerMask(options)).ConfigureAwait(false);
            await SwitchAsync(draft, "FOG_QUICKREG_PROD_KEY_BIOS", "clé du firmware", options.UseFirmwareProductKey).ConfigureAwait(false);
            if (groups.Count > 1)
            {
                draft.Warnings.Add($"L'inscription rapide de FOG n'accepte qu'un groupe : seul « {groups[0]} » est donné.");
            }

            if (groups.Count > 0)
            {
                if (_groups.TryGetValue(groups[0], out var group))
                {
                    await SettingAsync(draft, "FOG_QUICKREG_GROUP_ASSOC", "groupe", Text(group), string.Empty, groups[0]).ConfigureAwait(false);
                }
                else
                {
                    draft.Changes.Add(new FogPublishChange("groupe", null, groups[0]));
                }
            }

            if (options.DeployImmediately)
            {
                await SwitchAsync(draft, "FOG_QUICKREG_IMG_WHEN_REG", "déploiement immédiat", true).ConfigureAwait(false);
            }

            await SwitchAsync(draft, "FOG_QUICKREG_AUTOPOP", "inscription sans question", true).ConfigureAwait(false);
            await SwitchAsync(draft, "FOG_REGISTRATION_ENABLED", "inscription par le réseau", true).ConfigureAwait(false);
            var name = RegistrationEntryName(options);
            int? entryId;
            if (options.AddMenuEntry || options.DefaultForUnknownHosts)
            {
                entryId = await EntryAsync(
                    draft,
                    new FogPxeMenuEntryDefinition
                    {
                        Name = name,
                        Description = string.IsNullOrWhiteSpace(options.Name) ? Preset.Name : options.Name.Trim(),
                        Args = "mode=autoreg",
                        RegMenu = FogPxeMenuVisibility.NotRegistered,
                    },
                    show: hadProfile).ConfigureAwait(false);
            }
            else
            {
                entryId = (await Client.FindPxeMenuEntryAsync(name, cancellationToken).ConfigureAwait(false))?.Id;
            }

            await DefaultEntryAsync(draft, name, entryId).ConfigureAwait(false);

            void RequireSetting(string key)
            {
                if (!settings.TryGetValue(key, out var setting) || setting.Id is not > 0)
                {
                    throw new InvalidOperationException($"Inscription rapide refusée. Le réglage FOG {key} est indisponible.");
                }
            }
        }

        /// <summary>
        /// Le modèle de nom n'a plus de numéro : le profil du même identifiant est désactivé, sinon son entrée effacerait encore des
        /// postes. Vrai si ce profil existe.
        /// </summary>
        private async Task<bool> RetireProfileAsync(Draft draft)
        {
            var slug = draft.Name;
            var entry = await RetireEntryAsync(draft).ConfigureAwait(false);
            FogRegistrationProfile? profile = null;
            try
            {
                profile = (await Client.ListRegistrationProfilesAsync(cancellationToken).ConfigureAwait(false))
                    .FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.OrdinalIgnoreCase));
            }
            catch (FogApiException) when (entry is null)
            {
                // L'inscription rapide n'a pas besoin du droit de lire les profils.
            }

            if (profile is { Id: { } id } && profile.Enabled != false)
            {
                draft.Changes.Add(new FogPublishChange("ancien profil", "actif", "désactivé"));
                Needs(FogClasses.RegistrationProfile, FogRight.Edit);
                if (apply)
                {
                    await Client.UpdateAsync(FogClasses.RegistrationProfile, id, new FogRegistrationProfile { Enabled = false }, cancellationToken).ConfigureAwait(false);
                }
            }

            return profile is not null;
        }

        /// <summary>
        /// Le modèle de nom a maintenant un numéro : l'inscription rapide du même identifiant ne déploie plus, sauf si l'entrée d'un
        /// autre preset l'emploie.
        /// </summary>
        private async Task RetireQuickRegistrationAsync(Draft draft)
        {
            var name = FormerRegistrationEntryName(Fog.Registration);
            var entries = await MenuEntriesAsync().ConfigureAwait(false);
            var isUsed = entries.Any(e => Same(e.Name, name) && IsActive(e));
            var isShared = entries.Any(e => e.Name?.StartsWith("ntlike.reg.", StringComparison.OrdinalIgnoreCase) == true && !Same(e.Name, name) && IsActive(e));
            if (isUsed && !isShared)
            {
                await SwitchAsync(draft, "FOG_QUICKREG_IMG_WHEN_REG", "déploiement de l'inscription rapide", false).ConfigureAwait(false);
            }

            await RetireEntryAsync(draft).ConfigureAwait(false);

            static bool IsActive(FogPxeMenuEntry entry) => entry.Default == true || entry.RegMenu != FogPxeMenuVisibility.DoNotList;
        }

        /// <summary>Masque l'entrée de l'ancien modèle de nom, qui n'est plus l'entrée par défaut ; rend cette entrée si elle existe.</summary>
        private async Task<FogPxeMenuEntry?> RetireEntryAsync(Draft draft)
        {
            var name = FormerRegistrationEntryName(Fog.Registration);
            if (await Client.FindPxeMenuEntryAsync(name, cancellationToken).ConfigureAwait(false) is not { Id: { } id } entry)
            {
                return null;
            }

            var states = new List<string>();
            if (entry.RegMenu != FogPxeMenuVisibility.DoNotList)
            {
                states.Add("masquée");
            }

            if (entry.Default == true)
            {
                states.Add("plus par défaut");
                _formerDefaults.Add(id);
            }

            if (states.Count > 0)
            {
                draft.Changes.Add(new FogPublishChange($"entrée « {entry.Name} »", null, string.Join(", ", states)));
                Needs(FogClasses.PxeMenu, FogRight.Edit);
                if (apply)
                {
                    var changes = new JsonObject { ["default"] = false, ["regMenu"] = FogPxeMenuVisibility.DoNotList };
                    await Client.SendAsync(HttpMethod.Put, FogClasses.PxeMenu, id, changes, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }

            return entry;
        }

        private Task<IReadOnlyList<FogPxeMenuEntry>> MenuEntriesAsync() =>
            Client.ListAllAsync<FogPxeMenuEntry>(FogClasses.PxeMenu, new FogQuery { Length = 500 }, cancellationToken);

        private void CheckRegistration(Draft draft)
        {
            if (_imageId is null && !_imageExpected)
            {
                if (Fog.Registration.DeployImmediately)
                {
                    throw new InvalidOperationException($"Inscription avec déploiement immédiat refusée. L'image « {_imageName} » est indisponible. Vérifiez sa publication dans FOG.");
                }

                draft.Warnings.Add($"L'image « {_imageName} » est indisponible. Une image précédemment affectée peut rester sélectionnée dans FOG.");
            }

            // Le groupe peut avoir un identifiant mais avoir échoué pendant sa mise à jour.
            var groups = Names(Fog.Registration.Groups);
            foreach (var name in UsesProfile(Fog.Registration) ? groups : groups.Take(1))
            {
                var group = _items.FirstOrDefault(i => i.Kind == FogPublishKind.Group && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
                if (group is null || group.Outcome == FogPublishOutcome.Failed || (apply && !_groups.ContainsKey(name)))
                {
                    throw new InvalidOperationException($"Inscription refusée. Le groupe « {name} » est indisponible. Vérifiez sa publication dans FOG.");
                }
            }

            if (!string.IsNullOrWhiteSpace(Fog.Registration.ProductKey))
            {
                draft.Warnings.Add("FOG n'enregistre à l'inscription que la clé du firmware : celle du preset est laissée de côté.");
            }
        }

        /// <summary>Entrée de l'inscription choisie par défaut, ou plus par défaut si le preset ne le demande pas.</summary>
        private async Task DefaultEntryAsync(Draft draft, string name, int? entryId)
        {
            if (Fog.Registration.DefaultForUnknownHosts)
            {
                await MakeDefaultAsync(draft, name, entryId).ConfigureAwait(false);
                return;
            }

            if (entryId is not { } id || (Fog.Menu.Enabled && string.Equals(Fog.Menu.DefaultEntry?.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var entry = await Client.GetAsync<FogPxeMenuEntry>(FogClasses.PxeMenu, id, cancellationToken).ConfigureAwait(false);
            if (entry?.Default == true)
            {
                draft.Changes.Add(new FogPublishChange("entrée par défaut", name, "aucune inscription automatique"));
                _formerDefaults.Add(id);
                Needs(FogClasses.PxeMenu, FogRight.Edit);
                if (apply)
                {
                    await Client.SendAsync(HttpMethod.Put, FogClasses.PxeMenu, id, new JsonObject { ["default"] = false }, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Cette publication fait reparaître l'entrée de l'inscription, ou la crée avec son profil.</summary>
        private bool _showsEntry;

        /// <summary>
        /// Avertissements de <see cref="PresetValidator"/> sur l'élément, que personne d'autre ne dit à qui publie sans construire.
        /// </summary>
        private void AddPresetWarnings(Draft draft, string path)
        {
            // Dits ici autrement, d'après l'état du serveur : groupes sans compte, groupes en trop, clé de produit, entrée par défaut.
            string[] own = ["NTL-FOG-216", "NTL-FOG-217", "NTL-FOG-218", "NTL-FOG-219"];
            if (!draft.Skipped && !owner._inputs.IsValidated)
            {
                draft.Warnings.AddRange(PresetValidator.Validate(Preset)
                    .Where(i => i.Severity == IssueSeverity.Warning && i.Path?.StartsWith(path, StringComparison.Ordinal) == true && !own.Contains(i.Code))
                    .Select(i => i.Message));
            }
        }

        /// <summary>Une inscription refusée laisse en place celle du serveur : un poste inconnu reçoit encore l'image d'avant.</summary>
        private async Task WarnStillDeployedAsync(Draft draft)
        {
            try
            {
                if (await DeployedImageAsync().ConfigureAwait(false) is { } image && !Same(image, _imageName))
                {
                    draft.Warnings.Add($"L'inscription en place déploie encore « {image} ».");
                }
            }
            catch (FogApiException)
            {
                // Le refus, lui, est dit.
            }
        }

        /// <summary>Image que l'inscription de ce preset, telle que le serveur la garde, déploie sans attendre ; null s'il n'y en a pas.</summary>
        private async Task<string?> DeployedImageAsync()
        {
            var options = Fog.Registration;
            var settings = await SettingsAsync().ConfigureAwait(false);
            if (!IsOn(Value("FOG_REGISTRATION_ENABLED")))
            {
                return null;
            }

            var profiles = await Client.ListRegistrationProfilesAsync(cancellationToken).ConfigureAwait(false);
            var id = profiles.FirstOrDefault(p => Same(p.Slug, options.Slug) && p is { Enabled: not false, Deploy: true, ImageId: > 0 })?.ImageId;
            if (id is null && IsOn(Value("FOG_QUICKREG_AUTOPOP")) && IsOn(Value("FOG_QUICKREG_IMG_WHEN_REG"))
                && int.TryParse(Value("FOG_QUICKREG_IMG_ID"), NumberStyles.None, CultureInfo.InvariantCulture, out var quick) && quick > 0
                && (!UsesProfile(options) || (await MenuEntriesAsync().ConfigureAwait(false)).Any(e => Same(e.Name, QuickRegistrationEntryName(options)) && e.RegMenu != FogPxeMenuVisibility.DoNotList)))
            {
                id = quick;
            }

            return id is { } known ? (await Client.GetAsync<FogImage>(FogClasses.Image, known, cancellationToken).ConfigureAwait(false))?.Name : null;

            // Un aperçu a déjà remplacé les réglages lus par ceux qu'il annonce.
            string? Value(string key) => (apply ? null : _formerSettings.GetValueOrDefault(key)) ?? settings.GetValueOrDefault(key)?.Value?.Trim();
        }

        /// <summary>
        /// Juge l'entrée par défaut en vigueur après la publication, celle de FOG ou d'un autre preset comprise : inscrit-elle et
        /// déploie-t-elle sans question les postes inconnus ? Celle de ce preset est déjà signalée quand il vient d'être contrôlé.
        /// </summary>
        private async Task WarnDefaultRegistrationAsync(Draft draft)
        {
            var options = Fog.Registration;
            if (draft.Skipped || (!options.Enabled && string.IsNullOrWhiteSpace(Fog.Menu.DefaultEntry) && !StartsTheMenu))
            {
                return;
            }

            // Même règle que FOG ; l'aperçu tient compte de ce qui n'est pas encore écrit.
            string? name = null;
            try
            {
                var entries = await MenuEntriesAsync().ConfigureAwait(false);
                var entry = _defaultEntry is { } chosen
                    ? entries.FirstOrDefault(e => Same(e.Name, chosen))
                    : entries.Where(e => e.Default == true && !_formerDefaults.Contains(e.Id ?? 0)).MaxBy(e => e.Id ?? 0) is { Parent: null or 0 } current ? current : null;
                if (options.Enabled && Same(_defaultEntry ?? entry?.Name, RegistrationEntryName(options)))
                {
                    if (owner._inputs.IsValidated)
                    {
                        return;
                    }

                    if (!apply)
                    {
                        entry = PlannedEntry(entry);
                    }
                }

                if (entry is not { RegMenu: null or FogPxeMenuVisibility.NotRegistered or FogPxeMenuVisibility.AllHosts })
                {
                    return;
                }

                const string profile = "regprofile=";
                var arguments = entry.Args?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
                name = entry.Name;
                if (arguments.Contains("mode=autoreg", StringComparer.Ordinal)
                    && await DeploysUnknownHostsAsync(arguments.LastOrDefault(a => a.StartsWith(profile, StringComparison.Ordinal))?[profile.Length..]).ConfigureAwait(false))
                {
                    draft.Warnings.Add($"{WipesUnknownHosts} Entrée par défaut : « {name} ».");
                }
            }
            catch (FogApiException ex)
            {
                // Une lecture refusée ne change rien à ce qui est publié.
                draft.Warnings.Add($"L'effet de l'entrée par défaut{(name is null ? string.Empty : $" « {name} »")} sur un poste inconnu n'a pas pu être vérifié. {ex.Message}");
            }
        }

        /// <summary>Entrée de l'inscription telle que cette publication la laissera.</summary>
        private FogPxeMenuEntry PlannedEntry(FogPxeMenuEntry? current) => new()
        {
            Name = RegistrationEntryName(Fog.Registration),
            Args = "mode=autoreg" + (UsesProfile(Fog.Registration) ? " regprofile=" + Fog.Registration.Slug.Trim() : string.Empty),
            RegMenu = current is null || _showsEntry ? FogPxeMenuVisibility.NotRegistered : current.RegMenu,
        };

        /// <summary>Cette publication montre le menu, ou lui donne une durée : l'entrée par défaut du serveur, que rien ne démarrait, part maintenant seule.</summary>
        private bool StartsTheMenu => IsOn(_formerSettings.GetValueOrDefault("FOG_PXE_MENU_HIDDEN")) || _formerSettings.GetValueOrDefault("FOG_PXE_MENU_TIMEOUT") == "0";

        /// <summary>FOG tient une case pour décochée quand elle est vide ou à zéro.</summary>
        private static bool IsOn(string? value) => value?.Trim() is { Length: > 0 } text && text != "0";

        /// <summary>
        /// L'inscription automatique de FOG déploie un poste inconnu : selon le profil nommé, sinon selon les réglages généraux. Un menu
        /// masqué démarre le disque, et un menu sans durée attend quelqu'un : l'entrée par défaut ne part pas seule.
        /// </summary>
        private async Task<bool> DeploysUnknownHostsAsync(string? slug)
        {
            var settings = await SettingsAsync().ConfigureAwait(false);
            if (!IsSet("FOG_REGISTRATION_ENABLED") || IsSet("FOG_PXE_MENU_HIDDEN") || Value("FOG_PXE_MENU_TIMEOUT") == "0")
            {
                return false;
            }

            var options = Fog.Registration;
            if (string.IsNullOrEmpty(slug))
            {
                return IsSet("FOG_QUICKREG_AUTOPOP") && IsSet("FOG_QUICKREG_IMG_WHEN_REG")
                    && (IsSet("FOG_QUICKREG_IMG_ID") || (options.Enabled && !UsesProfile(options) && _imageExpected));
            }

            if (options.Enabled && Same(slug, options.Slug))
            {
                // Le profil que cette publication écrit, ou désactive avec l'ancien modèle de nom.
                return UsesProfile(options) && options.DeployImmediately;
            }

            var profiles = await Client.ListRegistrationProfilesAsync(cancellationToken).ConfigureAwait(false);
            return profiles.Any(p => Same(p.Slug, slug) && p is { Enabled: not false, Deploy: true, ImageId: > 0 });

            bool IsSet(string key) => IsOn(Value(key));

            string? Value(string key) => settings.GetValueOrDefault(key)?.Value?.Trim();
        }

        private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Compteur appelé dans le fil d'envoi, sans passer par le contexte de synchronisation.</summary>
    private sealed class Counter(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
