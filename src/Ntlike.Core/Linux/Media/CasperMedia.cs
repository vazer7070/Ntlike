using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Media;

/// <summary>Ubuntu et dérivées (<c>casper/</c>).</summary>
/// <remarks>
/// Avec un catalogue (<see cref="InstallSources"/>), chaque système modifié reçoit une couche de plus, <c>X.ntlike.squashfs</c>, que le catalogue
/// nomme : les couches de l'image restent telles quelles. Sans catalogue, l'installeur copie un fichier au nom fixe : il est refait.
/// </remarks>
public sealed class CasperMedia : LayeredMedia
{
    /// <summary>Fin du nom des couches ajoutées.</summary>
    internal const string Added = ".ntlike";

    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Casper];

    protected override IReadOnlyList<string> Tools => ["mksquashfs", "unsquashfs", "xorriso", "python3"];

    protected override Arrangement Arrange(LinuxPlanContext context, LinuxWork work)
    {
        var arrangement = new Arrangement();
        if (!context.Options.Output.Iso.Enabled)
        {
            // Les systèmes ne sont ouverts que pour les autres sorties.
            arrangement.Jobs.AddRange(work.Targets.Where(t => LinuxRootOutputs.Plan(context, t.Target).Any()).Select(t => new LayerJob(t, ":")));
            return arrangement;
        }

        var builder = new Builder(context, work, arrangement);
        builder.Installed();
        builder.Live();
        if (arrangement.Jobs.Count > 0)
        {
            // Sommes signées par Ubuntu : fausses dès qu'une couche change, et rien ne les refait.
            arrangement.Remove.Add(builder.Root + "/SHA256SUMS*");
        }

        return arrangement;
    }

    protected override IEnumerable<PlanStep> Rebuild(LinuxPlanContext context, LinuxWork work, Arrangement arrangement) => context.Options.Output.Iso.Enabled
        ? RebuildIso(
            context,
            [
                .. arrangement.Files,
                .. LinuxBootMenus.Apply(context.Image, work.Content, context.Options.Media),
                .. work.Install.Count > 0 ? Payload(context, work.Install) : [],
                .. work.Content.Files,
            ],
            [.. arrangement.Remove, .. work.Content.Remove],
            arrangement.Script.Count > 0 ? string.Join('\n', arrangement.Script) : null)
        : [];

    public override IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) =>
    [
        .. context.Options.Output.Iso.Enabled ? new[] { ("ISO", OutputPath(context, context.Options.Output.Iso.Path, ".iso")) } : [],
        .. LinuxRootOutputs.Describe(context),
    ];

    /// <summary>Calcul du nouveau contenu du support.</summary>
    private sealed class Builder(LinuxPlanContext context, LinuxWork work, Arrangement arrangement)
    {
        private readonly LinuxImageInfo _image = context.Image;
        private readonly string _compression = Compression(context.Options.Output.Compression);
        private readonly HashSet<string> _rebuilt = new(StringComparer.Ordinal);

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
                Catalogue(sources, installed);
                if (sources.ToString() is var after && after != before)
                {
                    arrangement.Files.Add(new LinuxFile { Path = catalogue, Content = after });
                }

                return;
            }

            foreach (var part in installed.Where(HasWork))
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
                    item.Languages = item.Languages.Where(languages.Contains).ToList();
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
                context.Common.AddIssue(IssueSeverity.Warning, "NTL-LMED-001", $"« {item.Id} » : l'installation avec chiffrement par TPM n'est plus proposée.", "linux.image",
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
            arrangement.Jobs.Add(new LayerJob(part, string.Join('\n', body)) { IsReplaced = layers.Count > 1, Extra = Kernel(part), Lines = [.. names.Select(n => $"/{PathOf(n)}.squashfs")] });
        }

        public void Live()
        {
            if (work.Targets.FirstOrDefault(t => t.Target.Kind == LinuxTargetKind.Live) is not { } part || !HasWork(part) || part.Target.Layers.Count == 0)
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
                    context.Common.AddIssue(IssueSeverity.Warning, "NTL-LMED-003", $"« {entry.Title} » démarre la session live d'origine.", "linux.image.modifyLive",
                        "Cette entrée emploie un autre noyau et d'autres couches de l'image.");
                }
            }

            arrangement.Jobs.Add(new LayerJob(part, $"ntl_pack_layer {id} {_compression}\n{Place(id, top, name)}")
            {
                Rebuilt = _rebuilt,
                Extra = Kernel(part),
                Lines = [$"/{Root}/{name}.squashfs"],
            });
        }

        /// <summary>Le noyau et l'initrd du support suivent ceux du système qu'il démarre.</summary>
        private IReadOnlyList<PlanStep> Kernel(LinuxTargetWork part)
        {
            if (part.Steps.All(s => s.Stage != LinuxStage.Kernel && s.Name != "kernel-initramfs") || LinuxBootMenus.Main(_image) is not { Kernel: { } kernel, Initrds: [var initrd, ..] })
            {
                return [];
            }

            return
            [
                Host(
                    context, part.Target, "live-kernel", "Noyau du support", PlanPhase.Media,
                    context.HostScript($"live-kernel-{Folder(part.Target)}", $"ntl_casper_kernel {Folder(part.Target)} \"$SOURCE\" {LinuxShell.Quote(kernel)} {LinuxShell.Quote(initrd)}", new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath }),
                    kernel, initrd),
            ];
        }

        private string PathOf(string name) => $"{Root}/{name}";

        private string Place(string id, string below, string name, string option = "") =>
            $"ntl_casper_place {id} \"$SOURCE\" {LinuxShell.Quote(PathOf(below))} {LinuxShell.Quote(PathOf(name))} {option}".TrimEnd();

        private static bool HasWork(LinuxTargetWork part) => part.Steps.Count > 0;
    }
}
