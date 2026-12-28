using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Image dont les dépôts sont lus.</summary>
/// <param name="Preset">Preset, dont seuls servent <c>linux.repositories</c>, <c>linux.image</c> et la source de <c>linux.install</c> ; le premier système qu'il modifie est lu.</param>
/// <param name="Source">Image, sur l'ordinateur.</param>
/// <param name="Image">Description de l'image.</param>
/// <param name="Request">Dossier de travail et jetons du preset (<c>{preset}</c>).</param>
public sealed record LinuxPackageIndexRequest(Preset Preset, string Source, LinuxImageInfo Image, BuildRequest Request)
{
    /// <summary>Nom de la liste dans <see cref="LinuxPackageIndexStore"/>.</summary>
    public string Key => LinuxPackageIndexStore.Key(Image, Preset.Linux);
}

/// <summary>Lit les paquets que proposent les dépôts d'une image, tels que le preset les change, avec le gestionnaire de paquets de l'image.</summary>
/// <remarks>
/// Les étapes qui ouvrent l'image et règlent ses dépôts sont celles d'une construction, dans une session du système Linux : rien n'est écrit
/// dans l'image, et tout disparaît avec la session.
/// </remarks>
public sealed class LinuxPackageIndexReader(ILinuxHost host, LinuxPackageIndexStore store)
{
    private const string Reading = "packages-index";

    public LinuxPackageIndexStore Store { get; } = store;

    /// <summary>Lit les dépôts, sans regarder si la liste existe déjà.</summary>
    /// <param name="request">Image et preset.</param>
    /// <param name="secrets">Secrets des dépôts et du disque chiffré.</param>
    /// <param name="output">Reçoit les lignes du gestionnaire de paquets.</param>
    /// <param name="warn">Reçoit les avertissements : dépôt illisible, étape facultative en échec.</param>
    /// <param name="cancellationToken">Annulation : la session se ferme.</param>
    /// <exception cref="LinuxHostException">Système Linux absent, image illisible ou dépôts sans aucun paquet.</exception>
    public async Task<LinuxPackageIndex> ReadAsync(LinuxPackageIndexRequest request, ISecretResolver secrets, Action<string>? output = null, Action<string>? warn = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(secrets);
        var scripts = Scripts(request, secrets).ToList();
        Directory.CreateDirectory(Store.Folder);
        var file = Path.Combine(Store.Folder, $"lecture-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var session = await host.OpenAsync(warn, cancellationToken).ConfigureAwait(false))
            {
                foreach (var (script, isOptional) in scripts.Append((List(request, file, secrets), false)))
                {
                    try
                    {
                        await RunAsync(session, script, output, warn, cancellationToken).ConfigureAwait(false);
                    }
                    catch (LinuxHostException ex) when (isOptional)
                    {
                        warn?.Invoke(ex.Message);
                    }
                }
            }

            return Store.Add(request.Key, file);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new LinuxHostException("Dépôts non lus : " + ex.Message, ex);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Étapes de la construction jusqu'à la lecture des dépôts : ouverture de l'image, puis modifications du preset.</summary>
    /// <exception cref="LinuxHostException">Type d'image inconnu, ou secret manquant.</exception>
    internal static IReadOnlyList<(LinuxScript Script, bool IsOptional)> Scripts(LinuxPackageIndexRequest request, ISecretResolver secrets)
    {
        if (!request.Image.HasRoot)
        {
            return [];
        }

        var preset = new Preset { Name = Reading, System = PresetSystem.Linux };
        preset.Linux.Repositories = request.Preset.Linux.Repositories;
        preset.Linux.Image.Passphrase = request.Preset.Linux.Image.Passphrase;
        var target = LinuxTargets.Of(request.Image, request.Preset.Linux.Image).FirstOrDefault();
        if (target?.Kind == LinuxTargetKind.Live)
        {
            preset.Linux.Image.Variants.Add(LinuxTargets.None);
            preset.Linux.Image.ModifyLive = true;
        }
        else if (target?.Variant is { } variant)
        {
            preset.Linux.Image.Variants.Add(variant.Id);
            preset.Linux.Image.Languages.AddRange(target.Language is { } language ? [language] : Array.Empty<string>());
        }

        var context = Context(request, preset, secrets);
        var media = LinuxMedia.For(request.Image.Kind) ?? throw new LinuxHostException($"Type d'image non pris en charge : {request.Image.Kind}.");
        var scripts = media.Plan(context, LinuxPlanBuilder.Collect(context, [new LinuxRepositoryModule(), new ReadingModule()]))
            .SelectMany(s => s.Actions.OfType<LinuxScriptAction>().Select(a => (a.Script, IsOptional: s.OnFailure == FailurePolicy.Continue)))
            .ToList();
        scripts = scripts[..(scripts.FindIndex(s => s.Script.Name.EndsWith(Reading, StringComparison.Ordinal)) + 1)];
        return context.Common.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error) is { } error ? throw new LinuxHostException(error.Message) : scripts;
    }

    private static LinuxPlanContext Context(LinuxPackageIndexRequest request, Preset preset, ISecretResolver secrets)
    {
        var build = new BuildRequest
        {
            SourcePath = request.Source,
            LinuxImage = request.Image,
            WorkspaceRoot = request.Request.WorkspaceRoot,
            PresetDirectory = request.Request.PresetDirectory,
            Timestamp = request.Request.Timestamp,
        };
        return new LinuxPlanContext(new PlanContext(preset, build, new WorkspaceLayout(build.WorkspaceRoot), secrets, DefaultToolLocator.Instance, NoPlanInputs.Instance), request.Image);
    }

    private static LinuxScript List(LinuxPackageIndexRequest request, string file, ISecretResolver secrets)
    {
        if (request.Image.HasRoot)
        {
            return new LinuxScript { Name = "packages-list", Place = LinuxPlace.Host, Body = "ntl_index \"$OUTPUT\"", HostPaths = new Dictionary<string, string> { ["OUTPUT"] = file } };
        }

        var inputs = new List<LinuxInput>();
        var arguments = LinuxPackageIndexSources.Arguments(Context(request, request.Preset, secrets), inputs);
        return new LinuxScript
        {
            Name = "packages-list",
            Place = LinuxPlace.Host,
            Body = "ntl_index_media \"$SOURCE\" \"$OUTPUT\" \"$@\"",
            Arguments = arguments,
            Inputs = inputs,
            HostPaths = new Dictionary<string, string> { ["SOURCE"] = request.Source, ["OUTPUT"] = file },
        };
    }

    private static async Task RunAsync(ILinuxSession session, LinuxScript script, Action<string>? output, Action<string>? warn, CancellationToken cancellationToken)
    {
        const string warning = "##ntlike warning ";
        var failure = new LinuxFailure();
        var code = await session.RunAsync(
            script,
            line =>
            {
                var isShown = !line.StartsWith("##ntlike ", StringComparison.Ordinal);
                failure.Add(line, isShown);
                if (line.StartsWith(warning, StringComparison.Ordinal))
                {
                    warn?.Invoke(line[warning.Length..]);
                }
                else if (isShown)
                {
                    output?.Invoke(line);
                }
            },
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (code != 0)
        {
            throw new LinuxHostException("Dépôts non lus : " + failure.Explain(code));
        }
    }

    /// <summary>Lit les dépôts une fois réglés ; le système s'ouvre même sans dépôt changé.</summary>
    private sealed class ReadingModule : LinuxModule
    {
        public override string Section => "repositories";

        public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context) =>
            [new LinuxStep { Name = Reading, Title = "Lecture des dépôts", Stage = LinuxStage.Repositories, Body = "ntl_packages_index", NeedsNetwork = true }];
    }
}
