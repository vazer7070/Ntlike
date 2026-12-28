using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Linux;

/// <summary>Contrôle des sections Linux d'un preset pour leurs pages : celui de la construction, plus les fichiers absents de l'ordinateur.</summary>
public sealed class LinuxSectionChecker(IPlanInputs inputs, LinuxPackageIndexStore packages)
{
    /// <summary>Remarques, sans les simples informations ; le preset est copié, les fichiers sont cherchés hors du fil de l'interface.</summary>
    public async Task<IReadOnlyList<ValidationIssue>> CheckAsync(ProjectSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var request = AnalysisRequest.FromSession(session, session.Preset);
        var image = session.LinuxImage;
        return await Task.Run<IReadOnlyList<ValidationIssue>>(
            () =>
            [
                .. PresetValidator.Validate(request.Preset, new PresetValidationContext { LinuxImage = image, LinuxPackages = image is null ? null : packages.Find(image, request.Preset) }).Where(i => i.Severity != IssueSeverity.Info && i.Path?.StartsWith("linux.", StringComparison.Ordinal) == true),
                .. Missing(request.Preset.Linux, request.Paths, cancellationToken),
            ],
            cancellationToken).WaitAsync(cancellationToken);
    }

    /// <summary>Remarque d'une propriété d'une ligne : le fichier qu'elle nomme est absent ; null s'il existe, ou si rien n'est indiqué.</summary>
    internal static ValidationIssue? FindMissing(IPlanInputs inputs, Func<string, string?> resolve, string? path, string property)
    {
        if (!inputs.IsAvailable || string.IsNullOrWhiteSpace(path) || resolve(path) is not { } file)
        {
            return null;
        }

        return inputs.FileExists(file) ? null : new ValidationIssue(IssueSeverity.Warning, string.Empty, DesktopText.FileNotFound) { Path = property, Detail = file };
    }

    private IEnumerable<ValidationIssue> Missing(LinuxOptions options, IntegrationPaths paths, CancellationToken cancellationToken)
    {
        var files = options.Network.Connections.Select((p, i) => (p, $"linux.network.connections[{i}]"))
            .Concat(options.Security.Authorities.Select((p, i) => (p, $"linux.security.authorities[{i}]")))
            .Concat(options.Software.Items.Select((s, i) => (LinuxSoftwareFiles.IsFile(s) ? s.Source : string.Empty, $"linux.software.items[{i}].source")))
            .Append((options.Domain is { Enabled: true, Method: LinuxDomainMethod.Keytab, Directory: not LinuxDirectory.Ldap } domain ? domain.KeytabFile ?? string.Empty : string.Empty, "linux.domain.keytabFile"))
            .Append((options.Domain is { Enabled: true, Directory: not LinuxDirectory.ActiveDirectory } directory ? directory.CertificateAuthority ?? string.Empty : string.Empty, "linux.domain.certificateAuthority"))
            .Concat(options.Scripts.Items.Select((s, i) => (string.IsNullOrWhiteSpace(s.Content) ? s.Path ?? string.Empty : string.Empty, $"linux.scripts.items[{i}].path")));
        foreach (var (path, property) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FindMissing(inputs, p => paths.Resolve(p), path, property) is { } issue)
            {
                yield return issue;
            }
        }
    }
}
