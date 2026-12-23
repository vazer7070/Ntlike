using Ntlike.App.Services.Unattend;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Linux;

/// <summary>Fichiers de réponses d'un preset Linux, tels que la construction les écrira.</summary>
public sealed class LinuxAnswerService(ProjectSession session, BuildService build, IPlanInputs inputs, ISecretResolver secrets, IUiDispatcher dispatcher, IFileSystem files)
{
    /// <summary>Fichiers de toutes les installations, secrets masqués ; aucun secret n'est lu ni demandé.</summary>
    /// <param name="installer">Installeur, si aucune image n'est ouverte.</param>
    /// <exception cref="InvalidOperationException">L'installeur de l'image n'accepte pas de réponses (message en français).</exception>
    public Task<IReadOnlyList<LinuxAnswerFile>> PreviewAsync(LinuxInstaller installer, CancellationToken cancellationToken = default) =>
        GenerateAsync(installer, MaskedSecrets.Instance, cancellationToken);

    /// <summary>Écrit un fichier avec ses vrais secrets ; ceux que le preset ne garde pas sont demandés.</summary>
    /// <param name="index">Installation, dans l'ordre de <see cref="PreviewAsync"/>.</param>
    /// <exception cref="OperationCanceledException">Saisie annulée.</exception>
    public async Task SaveAsync(LinuxInstaller installer, int index, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var written = await GenerateAsync(installer, new AskedSecrets(new DispatchedSecretResolver(secrets, dispatcher)), cancellationToken).ConfigureAwait(true);
        var text = written[index].Text ?? throw new InvalidOperationException("Fichier de réponses introuvable.");
        await Task.Run(() => files.WriteAllText(path, text, TextFileEncoding.Utf8), cancellationToken).ConfigureAwait(true);
    }

    private Task<IReadOnlyList<LinuxAnswerFile>> GenerateAsync(LinuxInstaller installer, ISecretResolver resolver, CancellationToken cancellationToken)
    {
        var preset = NtlikeJson.Clone(session.Preset);
        preset.System = PresetSystem.Linux;
        preset.Linux.Install.Enabled = true;
        var image = session.LinuxImage ?? LinuxAnswerFiles.Sample(installer);
        var layout = build.Layout;
        var request = new BuildRequest
        {
            // Sans image, seul le format des réponses est connu.
            SourcePath = string.IsNullOrWhiteSpace(session.SourcePath) ? layout.MediaDirectory : session.SourcePath,
            WorkspaceRoot = layout.Root,
            LinuxImage = session.LinuxImage,
            PresetDirectory = session.PresetPath is { Length: > 0 } path ? WinPath.GetDirectoryName(path) : null,
        };
        var context = new PlanContext(preset, request, layout, resolver, build.Tools, inputs);
        return Task.Run<IReadOnlyList<LinuxAnswerFile>>(
            () =>
            {
                var result = LinuxAnswerFiles.Generate(context, image);
                return result.Count == 0
                    ? throw new InvalidOperationException("L'installeur de cette image n'accepte pas de réponses de NTLike.")
                    : [.. result.Select(f => f.Text is null ? f with { Text = inputs.TryReadText(f.Source!) } : f)];
            },
            cancellationToken).WaitAsync(cancellationToken);
    }

    /// <summary>Demande chaque secret une seule fois ; une saisie annulée annule tout.</summary>
    private sealed class AskedSecrets(ISecretResolver inner) : ISecretResolver
    {
        private readonly Dictionary<(SecretStorage, string?, string?, string), string> _known = [];

        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is null || secret.IsEmpty)
            {
                return null;
            }

            var key = (secret.Storage, secret.Protector, secret.Data, purpose);
            if (!_known.TryGetValue(key, out var value))
            {
                value = inner.Resolve(secret, purpose) is { Length: > 0 } answer ? answer : throw new OperationCanceledException("Saisie annulée.");
                _known.Add(key, value);
            }

            return value;
        }

        public bool IsPlaceholder(string value) => inner.IsPlaceholder(value);
    }
}
