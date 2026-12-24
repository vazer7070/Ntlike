using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Media;

/// <summary>Ubuntu et dérivées (<c>casper/</c>).</summary>
/// <remarks>
/// Avec un catalogue (<see cref="InstallSources"/>), chaque système modifié reçoit une couche de plus, <c>X.ntlike.squashfs</c>, que le catalogue
/// nomme : les couches de l'image restent telles quelles. Sans catalogue, l'installeur copie un fichier au nom fixe : il est refait.
/// </remarks>
public sealed class CasperMedia : LiveMedia
{
    /// <summary>Fin du nom des couches ajoutées.</summary>
    internal const string Added = ".ntlike";

    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Casper];

    private protected override void Systems(LinuxPlanContext context, LinuxWork work, Arrangement arrangement, bool isRepositoryChanged)
    {
        var builder = new Builder(context, work, arrangement, isRepositoryChanged);
        builder.Installed();
        builder.Live();
        builder.Compact();
        if (arrangement.Jobs.Count > 0 || arrangement.Remove.Count > 0)
        {
            // Sommes signées par Ubuntu : fausses dès qu'une couche change, et rien ne les refait.
            arrangement.Remove.Add(builder.Root + "/SHA256SUMS*");
        }
    }

    /// <summary>Le fichier reste sur le support, modifiable après coup ; une unité posée dans la session live le lance.</summary>
    /// <remarks>Le « preseed/early_command » de casper ne sert pas : debconf n'y répond plus dans les versions récentes.</remarks>
    private protected override void Start(LinuxWork work, Arrangement arrangement, string commands) =>
        arrangement.Files.Add(new LinuxFile { Path = "ntlike/live-start.sh", Content = commands, Mode = "0755" });

    /// <summary>Calcul du nouveau contenu du support.</summary>
    private sealed class Builder(LinuxPlanContext context, LinuxWork work, Arrangement arrangement, bool isRepositoryChanged)
    {
        private readonly LinuxImageInfo _image = context.Image;
        private readonly string _compression = Compression(context.Options.Output.Compression);
        private readonly HashSet<string> _rebuilt = new(StringComparer.Ordinal);
        private InstallSources? _sources;
        private string? _liveTop;

        /// <summary>Dossier des couches sur le support (<c>casper</c>).</summary>
        public string Root { get; } = context.Image.Layers.Select(l => l.Path).OfType<string>().FirstOrDefault(p => p.Contains('/', StringComparison.Ordinal)) is { } path
            ? path[..path.LastIndexOf('/')]
            : "casper";

        public void Installed()
        {
            var installed = work.Targets.Where(t => t.Target.Kind == LinuxTargetKind.Installed).ToList();
            var catalogue = Root + "/install-sources.yaml";
            if (InstallSources.Read(_image.Texts.GetValueOrDefault(catalogue)) is { } sources)
            {
                var before = sources.ToString();
                _sources = sources;
                Catalogue(sources, installed);
                if (sources.ToString() is var after && after != before)
                {
                    arrangement.Files.Add(new LinuxFile { Path = catalogue, Content = after });
                }

                return;
            }

            foreach (var part in installed.Where(p => HasWork(p) || (HasStart(context) && !LinuxTargets.HasLive(_image))))
            {
                Repack(part);
            }
        }

        /// <summary>Ajoute les couches et réécrit le catalogue ; ce que plus rien n'emploie quitte le support.</summary>
        private void Catalogue(InstallSources sources, List<LinuxTargetWork> installed)
        {
            var options = context.Options.Image;
            var known = sources.Items.SelectMany(i => i.Layers()).ToHashSet(StringComparer.Ordinal);
            foreach (var item in sources.Items.ToList())
            {
                var variant = _image.Variants.FirstOrDefault(v => v.Id == item.Id);
                if (variant is null || item.Path is not { } path)
                {
                    continue;
                }

                if (!LinuxTargets.IsChosen(variant, options))
                {
                    if (options.RemoveOthers)
                    {
                        sources.Items.Remove(item);
                        continue;
                    }

                    if (work.Content.InstalledKernel is { } other && sources.Kernel is { } usual && usual != other)
                    {
                        context.Common.Warn("NTL-LMED-005", $"« {variant.Name ?? item.Id} » : l'installeur y mettra aussi le noyau {other}, à la place du sien.", "linux.image.variants",
                            "L'image ne nomme qu'un noyau pour tous ses systèmes ; celui-ci n'est pas modifié, le noyau viendra du support ou du réseau.");
                    }

                    if (isRepositoryChanged)
                    {
                        context.Common.Warn("NTL-LMED-004", $"« {variant.Name ?? item.Id} » : installation sans réseau impossible, le dépôt du support a changé.", "linux.image.variants",
                            "Ce système n'est pas modifié : il ne reçoit pas la clé du nouveau dépôt.");
                    }

                    continue;
                }

                var parts = installed.Where(t => t.Target.Variant?.Id == variant.Id).ToList();
                var languages = parts.Select(p => p.Target.Language).OfType<string>().ToList();
                if (options.RemoveOthers && languages.Count == 1)
                {
                    // Une seule langue : sa couche devient celle du système, sans choix à l'installation.
                    path = $"{path}.{languages[0]}";
                    item.Path = path;
                    item.IsLayered = true;
                    Forget(item, isLanguage: true);
                }
                else if (options.RemoveOthers && languages.Count > 1)
                {
                    item.Languages = item.Languages.Where(l => languages.Contains(l.Length > 0 ? l : LinuxImageModule.NoLanguage)).ToList();
                }

                parts = parts.Where(HasWork).ToList();
                if (parts.Count == 0)
                {
                    continue;
                }

                item["size"] = "ntl-size:" + string.Join(',', parts.Select(p => Folder(p.Target)));
                Forget(item, isLanguage: parts is [{ Target.Language: null }]);
                if (item.Languages.Count > 0)
                {
                    // L'installeur choisit la couche d'après la langue : chacune est refaite sous son nom.
                    foreach (var part in parts)
                    {
                        Add(part, $"{path}.{part.Target.Language}", isReplaced: true);
                    }
                }
                else
                {
                    item.Path = path + Added;
                    item.IsLayered = true;
                    Add(parts[0], path + Added, isReplaced: false);
                }
            }

            if (sources.Items.Count > 0 && !sources.Items.Any(i => i.IsDefault))
            {
                sources.Items[0].IsDefault = true;
            }

            if (work.Content.InstalledKernel is { } kernel && sources.Kernel is not null)
            {
                sources.Kernel = kernel;
            }

            var used = sources.Items.SelectMany(i => i.Layers()).Concat(_image.LiveLayers).ToHashSet(StringComparer.Ordinal);
            foreach (var layer in known.Where(l => !used.Contains(l)).Order(StringComparer.Ordinal))
            {
                arrangement.Remove.AddRange([$"{Root}/{layer}.squashfs", $"{Root}/{layer}.squashfs.gpg", $"{Root}/{layer}.size", $"{Root}/{layer}.manifest", $"{Root}/{layer}.manifest.full"]);
            }

            if (arrangement.Jobs.Count > 0)
            {
                arrangement.Script.Add($"ntl_casper_sizes {LinuxShell.Quote(Root)}");
            }
        }

        /// <summary>Retire d'un système ce qui ferait installer une autre couche que la sienne.</summary>
        private void Forget(InstallSource item, bool isLanguage)
        {
            if (item.Variations.Count > 0)
            {
                item.Remove("variations");
                context.Common.Warn("NTL-LMED-001", $"« {item.Id} » : l'installation avec chiffrement par TPM n'est plus proposée.", "linux.image",
                    "Ce mode installe un autre système de l'image, que les modifications n'atteignent pas.");
            }

            if (isLanguage)
            {
                item.Languages = [];
            }
        }

        private void Add(LinuxTargetWork part, string name, bool isReplaced)
        {
            var id = Folder(part.Target);
            var below = part.Target.Layers.Count > 0 ? part.Target.Layers[^1].Name : name;
            _rebuilt.Add($"{PathOf(name)}.squashfs");
            arrangement.Jobs.Add(new LayerJob(part, $"ntl_pack_layer {id} {_compression}\n{Place(id, below, name)}")
            {
                IsReplaced = isReplaced,
                Lines = [$"/{Root}/{name}.squashfs"],
            });
        }

        /// <summary>L'installeur copie ces fichiers sous leur nom : ils sont refaits.</summary>
        private void Repack(LinuxTargetWork part)
        {
            var id = Folder(part.Target);
            var layers = part.Target.Layers;
            var names = layers.Select(l => l.Name).ToList();
            var body = new List<string>();
            if (layers.Count == 1)
            {
                body.Add($"ntl_pack_root {id} {_compression}");
                body.Add(Place(id, names[0], names[0], "--full"));
            }
            else
            {
                // Installeur qui copie les couches une à une (Lubuntu) : un retrait doit se faire dans la couche même du fichier.
                body.Add($"ntl_casper_split {id} \"$SOURCE\" {_compression} {string.Join(' ', layers.Select(l => LinuxShell.Quote(PathOf(l.Name))))}");
                context.Common.AddIssue(IssueSeverity.Info, "NTL-LMED-002", "Installation minimale : seuls les retraits s'y appliquent.", "linux.image");
            }

            _rebuilt.UnionWith(names.Select(n => PathOf(n) + ".squashfs"));
            arrangement.Remove.AddRange(names.Select(n => PathOf(n) + ".squashfs.gpg"));
            var job = new LayerJob(part, string.Join('\n', body)) { IsReplaced = layers.Count > 1, IsWhole = true, Lines = [.. names.Select(n => $"/{PathOf(n)}.squashfs")] };
            if (!LinuxTargets.HasLive(_image))
            {
                AddStart(job);
                Kernel(context, job);
            }

            arrangement.Jobs.Add(job);
        }

        public void Live()
        {
            var whitelabel = context.Options.Media.Whitelabel is { Length: > 0 } brand ? context.HostPath(brand) : null;
            var part = work.Targets.FirstOrDefault(t => t.Target.Kind == LinuxTargetKind.Live)
                ?? (LinuxTargets.HasLive(_image) ? new LinuxTargetWork(LinuxTargets.Of(_image, new LinuxImageOptions { Variants = [LinuxTargets.None], ModifyLive = true })[^1], []) : null);
            if (part is not { Target: { Kind: LinuxTargetKind.Live, Layers.Count: > 0 } })
            {
                return;
            }

            var kernel = LiveKernel(context);
            // Sans réponses pour le lui dire, l'installeur poserait son noyau à la place de celui du preset, qu'il effacerait.
            var chosen = _sources?.Kernel is null && _image.Installer is LinuxInstaller.Subiquity or LinuxInstaller.DesktopProvision
                && (context.Options.Install.KeepManual || !LinuxAnswers.AreAllWritten(_image, context.Options)) ? work.Content.InstalledKernel : null;
            if (part.Steps.Count == 0 && kernel is null && chosen is null && whitelabel is null && !HasStart(context))
            {
                return;
            }

            var id = Folder(part.Target);
            var top = part.Target.Layers[^1].Name;
            // Sans point dans leur nom, casper empile toutes les couches du dossier par ordre alphabétique.
            var isNamed = top.Contains('.', StringComparison.Ordinal);
            var name = isNamed ? top + Added : "zz-ntlike";
            if (isNamed)
            {
                work.Content.MainKernelParameters.Add($"layerfs-path={name}.squashfs");
                var main = LinuxBootMenus.Main(_image);
                foreach (var entry in LinuxBootMenus.Read(_image).Where(e => e.StartsImage && e.Kernel != main?.Kernel))
                {
                    context.Common.Warn("NTL-LMED-003", $"« {entry.Title} » démarre la session live d'origine.", "linux.image.modifyLive", "Cette entrée emploie un autre noyau et d'autres couches de l'image.");
                }
            }

            _liveTop = $"{PathOf(name)}.squashfs";
            var job = new LayerJob(part, $"ntl_pack_layer {id} {_compression}\n{Place(id, top, name)}") { Rebuilt = _rebuilt, Lines = [$"/{Root}/{name}.squashfs"] };
            if (kernel is not null)
            {
                job.Extra.Add(Inside(context, part.Target, kernel));
            }

            if (chosen is not null)
            {
                job.Extra.Add(Inside(context, part.Target, new LinuxStep { Name = "live-kernel-name", Title = "Noyau de l'installeur", Phase = PlanPhase.Media, Body = $"ntl_media_kernel {LinuxShell.Quote(chosen)}" }));
            }

            if (whitelabel is not null)
            {
                job.Extra.Add(Inside(context, part.Target, new LinuxStep
                {
                    Name = "live-whitelabel",
                    Title = "Présentation de l'installeur",
                    Phase = PlanPhase.Media,
                    Body = "ntl_media_whitelabel whitelabel",
                    Lines = [whitelabel],
                    Inputs = [new LinuxInput("whitelabel", whitelabel)],
                }));
            }

            AddStart(job);
            if (part.Steps.Count > 0)
            {
                job.Extra.Add(Inside(context, part.Target, new LinuxStep { Name = "live-seed", Title = "Snaps de la session live", Phase = PlanPhase.Cleanup, Body = "ntl_media_seed" }));
            }

            Kernel(context, job, isForced: kernel is not null);
            arrangement.Jobs.Add(job);
        }

        /// <summary>Unité qui lance les commandes du support ; sans effet une fois le système installé.</summary>
        private void AddStart(LayerJob job)
        {
            if (HasStart(context))
            {
                job.Extra.Add(Inside(context, job.Work.Target, new LinuxStep { Name = "live-start", Title = "Commandes au démarrage", Phase = PlanPhase.Media, Body = "ntl_media_start" }));
            }
        }

        /// <summary>Refait les couches partagées sans ce que tous les systèmes qui les emploient ont retiré.</summary>
        public void Compact()
        {
            if (!context.Options.Output.Compact || _sources is null || _rebuilt.Count == 0)
            {
                return;
            }

            var layers = _image.Layers.ToDictionary(l => l.Name, StringComparer.Ordinal);
            var stacks = _sources.Items.SelectMany(i => Stacks(i)).ToList();
            var live = _image.LiveLayers.Where(layers.ContainsKey).Select(Part).ToList();
            if (_liveTop is not null)
            {
                live.Add(LinuxShell.Quote("@" + _liveTop));
            }

            foreach (var layer in stacks.SelectMany(s => s).Distinct(StringComparer.Ordinal).Where(l => layers.ContainsKey(l) && !_rebuilt.Contains(PathOf(l) + ".squashfs")).ToList())
            {
                var above = stacks.Where(s => s.Contains(layer)).Select(s => s.SkipWhile(l => l != layer).Skip(1).ToList()).ToList();
                // Un système tel quel montre tout le contenu de sa dernière couche.
                if (above.Any(a => !a.Any(l => _rebuilt.Contains(PathOf(l) + ".squashfs"))))
                {
                    continue;
                }

                var groups = string.Concat(above.Select(a => " -- " + string.Join(' ', a.Select(Part))));
                arrangement.Last.Add(Host(
                    context, null, "compact", $"Allègement de {layer}", PlanPhase.Export,
                    context.HostScript("compact", $"ntl_casper_compact \"$SOURCE\" {_compression} {LinuxShell.Quote(PathOf(layer))} {Part(layer)} {string.Join(' ', live)}{groups}", Source(context)),
                    $"/{PathOf(layer)}.squashfs"));
            }

            string Part(string name) => layers.TryGetValue(name, out var layer) && !_rebuilt.Contains(PathOf(name) + ".squashfs")
                ? LayeredMedia.Part(layer, [])
                : LinuxShell.Quote($"@{PathOf(name)}.squashfs");

            // Toutes les piles que l'installeur peut poser pour ce système.
            static IEnumerable<List<string>> Stacks(InstallSource item)
            {
                foreach (var path in new[] { item.Path ?? string.Empty }.Concat(item.Variations))
                {
                    var stack = item.IsLayered ? InstallSource.Stack(path).ToList() : [path];
                    if (item.Languages.Count == 0)
                    {
                        yield return stack;
                    }

                    foreach (var language in item.Languages)
                    {
                        yield return [.. stack, $"{path}.{(language.Length > 0 ? language : LinuxImageModule.NoLanguage)}"];
                    }
                }
            }
        }

        private string PathOf(string name) => $"{Root}/{name}";

        private string Place(string id, string below, string name, string option = "") =>
            $"ntl_casper_place {id} \"$SOURCE\" {LinuxShell.Quote(PathOf(below))} {LinuxShell.Quote(PathOf(name))} {option}".TrimEnd();

        private bool HasWork(LinuxTargetWork part) => part.Steps.Count > 0 || isRepositoryChanged;
    }
}
