namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Commandes du serveur FOG qui demandent les droits root : le compte SSH les a déjà, ou <c>sudo</c> les donne.</summary>
/// <param name="shell">Accès au serveur.</param>
/// <param name="sudoPassword">Mot de passe de <c>sudo</c>, donné par l'entrée standard ; null = sans mot de passe.</param>
internal sealed class FogServerAdministrator(IFogServerShell shell, string? sudoPassword)
{
    private string? _prefix;
    private bool _isKnown;

    /// <summary>Vrai si le compte peut agir en root.</summary>
    public async Task<bool> IsAllowedAsync(CancellationToken cancellationToken) => await PrefixAsync(cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>
    /// Lance une commande, en root si le compte le peut. <c>$OWNER</c> désigne le compte SSH, qui écrira les fichiers.
    /// </summary>
    /// <param name="command">Commande shell.</param>
    /// <param name="subject">Ce qu'elle concerne, pour le message d'un échec.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Sortie de la commande.</returns>
    /// <exception cref="FogServerShellException">Commande en échec.</exception>
    public async Task<string> RunAsync(string command, string subject, CancellationToken cancellationToken)
    {
        var prefix = await PrefixAsync(cancellationToken).ConfigureAwait(false);
        var input = prefix?.Contains("-S", StringComparison.Ordinal) == true ? sudoPassword : null;
        var result = await shell.RunAsync($"{prefix}env OWNER=\"$(id -u):$(id -g)\" sh -c {FogDriverKit.ShellQuote(command)}", input, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var reason = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            throw new FogServerShellException($"{subject} : {reason ?? "commande refusée"}" + (prefix is null ? " (sudo est refusé)" : string.Empty));
        }

        return result.Output;
    }

    /// <summary>Début d'une commande lancée en root ; vide si le compte l'est déjà, null si sudo refuse.</summary>
    private async Task<string?> PrefixAsync(CancellationToken cancellationToken)
    {
        if (_isKnown)
        {
            return _prefix;
        }

        var probe = await shell.RunAsync("if [ \"$(id -u)\" = 0 ]; then echo root; elif sudo -n true 2>/dev/null; then echo sudo; else echo password; fi", null, cancellationToken).ConfigureAwait(false);
        _prefix = probe.Output switch
        {
            "root" => string.Empty,
            "sudo" => "sudo -n ",
            _ when !string.IsNullOrEmpty(sudoPassword)
                && (await shell.RunAsync("sudo -S -p '' true", sudoPassword, cancellationToken).ConfigureAwait(false)).ExitCode == 0 => "sudo -S -p '' ",
            _ => null,
        };
        _isKnown = true;
        return _prefix;
    }
}
