using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.Core.SecureBoot;

namespace Ntlike.App.Services.SecureBoot;

/// <summary>Lecture des fichiers de démarrage d'une source.</summary>
public interface IBootAudits
{
    /// <param name="source">Fichier, dossier, clé ou adresse <c>tftp://</c>, <c>http://</c>.</param>
    /// <param name="certificates">Certificats du site.</param>
    /// <param name="revocations">Fichier dbx appliqué en plus, ou null.</param>
    /// <param name="cancellationToken">Annulation.</param>
    Task<BootAudit> ReadAsync(string source, IReadOnlyList<string> certificates, string? revocations, CancellationToken cancellationToken = default);
}

/// <summary>Lecture réelle.</summary>
public sealed class BootAudits : IBootAudits
{
    public async Task<BootAudit> ReadAsync(string source, IReadOnlyList<string> certificates, string? revocations, CancellationToken cancellationToken = default)
    {
        var auditor = await Task.Run(() => BootAuditor.Create(certificates, revocations), cancellationToken).ConfigureAwait(false);
        return await auditor.ReadAsync(source, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Services de la page « Secure Boot ».</summary>
[AppServiceModule]
public static class SecureBootServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IBootAudits, BootAudits>();
    }
}
