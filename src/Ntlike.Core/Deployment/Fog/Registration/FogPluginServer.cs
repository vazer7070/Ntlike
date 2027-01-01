using System.Net;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog.ModelDrivers;

namespace Ntlike.Core.Deployment.Fog.Registration;

/// <summary>Ligne de l'extension dans FOG (<c>/plugin</c>).</summary>
public sealed class FogPluginRow : FogEntity
{
    [System.Text.Json.Serialization.JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>1 = activée.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("state")]
    public System.Text.Json.JsonElement? State { get; set; }

    /// <summary>1 = installée ; seule la route d'installation de FOG l'écrit.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("installed")]
    public System.Text.Json.JsonElement? Installed { get; set; }

    /// <summary>Activée et installée : FOG appelle son code.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsActive => IsSet(State) && IsSet(Installed);

    private static bool IsSet(System.Text.Json.JsonElement? value) => value is { } v && v.ToString() is "1" or "True" or "true";
}

/// <summary>Dépose l'extension sur le serveur FOG par SSH, puis l'active par l'API.</summary>
/// <param name="shell">Accès au serveur.</param>
/// <param name="sudoPassword">Mot de passe de sudo ; null = sans mot de passe.</param>
internal sealed class FogPluginServer(IFogServerShell shell, string? sudoPassword)
{
    /// <summary>Réglage général qui fait charger les extensions.</summary>
    public const string SystemSetting = "FOG_PLUGINSYS_ENABLED";

    /// <summary>Dossier du compte SSH qui reçoit le kit.</summary>
    internal string HomeFolder { get; init; } = ".ntlike-fog/plugin";

    /// <summary>Dossier de FOG, lu comme le fait son installateur.</summary>
    private const string FindTarget =
        "root=${NTLIKE_ROOT:-}; p=$(sed -n \"s/^fogprogramdir=[\\\"']\\{0,1\\}\\([^\\\"']*\\).*/\\1/p\" \"$root/opt/fog/.fogsettings\" 2>/dev/null | tail -n 1); "
        + "t=\"$root${p:-/opt/fog}/plugins/" + FogRegistrationPlugin.Name + "\"; ";

    /// <summary>Le compte SSH peut agir en root.</summary>
    public Task<bool> IsAllowedAsync(CancellationToken cancellationToken) => new FogServerAdministrator(shell, sudoPassword).IsAllowedAsync(cancellationToken);

    /// <summary>Fichiers en place, avec leur empreinte ; vide si l'extension est absente. Rien n'est écrit.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(CancellationToken cancellationToken)
    {
        var output = await new FogServerAdministrator(shell, sudoPassword)
            .RunAsync(FindTarget + "[ -d \"$t\" ] || exit 0; cd \"$t\" && find . -type f -name '*.php' -exec sha256sum {} +", "Extension FOG", cancellationToken).ConfigureAwait(false);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // « empreinte  ./chemin »
            var name = line.IndexOf("./", StringComparison.Ordinal);
            if (name >= 64)
            {
                files[line[(name + 2)..]] = line[..64];
            }
        }

        return files;
    }

    /// <summary>Autres règles de la même image publiée, laissées par un ancien identifiant : l'installation les retire. Rien n'est écrit.</summary>
    public async Task<IReadOnlyList<string>> ReplacedAsync(FogRegistrationPlugin plugin, CancellationToken cancellationToken)
    {
        if (plugin.Image.Length == 0)
        {
            return [];
        }

        var output = await new FogServerAdministrator(shell, sudoPassword)
            .RunAsync(FindTarget + $"cd \"$t/config/rules\" 2>/dev/null || exit 0; for f in *.php; do grep -qiF -- {FogDriverKit.ShellQuote(plugin.ImageMark)} \"$f\" 2>/dev/null && echo \"$f\"; done; exit 0", "Extension FOG", cancellationToken).ConfigureAwait(false);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(f => Path.GetFileNameWithoutExtension(f)).Where(s => s != plugin.Slug).ToList();
    }

    /// <summary>Installe ou met à jour l'extension et la règle du preset ; les règles de <see cref="ReplacedAsync"/> sont retirées.</summary>
    public async Task InstallAsync(FogRegistrationPlugin plugin, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (name, content) in plugin.Kit())
        {
            await FogServerScripts.SendAsync(shell, $"{HomeFolder}/{name}", content, cancellationToken).ConfigureAwait(false);
        }

        await RunInstallerAsync(string.Empty, cancellationToken).ConfigureAwait(false);
        var installed = await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (plugin.Hashes().FirstOrDefault(h => !installed.TryGetValue(h.Key, out var hash) || hash != h.Value) is { Key: { } missing })
        {
            throw new FogServerShellException($"Extension FOG : {missing} n'a pas été enregistré.");
        }
    }

    /// <summary>Retire la règle d'un preset, et l'extension si aucune règle ne reste.</summary>
    /// <returns>Vrai si l'extension n'est plus sur le serveur.</returns>
    public async Task<bool> RemoveAsync(string slug, CancellationToken cancellationToken)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        await FogServerScripts.SendAsync(shell, $"{HomeFolder}/{FogRegistrationPlugin.InstallFileName}", FogRegistrationPlugin.InstallScript(slug), cancellationToken).ConfigureAwait(false);
        await RunInstallerAsync("--remove", cancellationToken).ConfigureAwait(false);
        return (await ReadAsync(cancellationToken).ConfigureAwait(false)).Count == 0;
    }

    /// <summary>Extension telle que FOG la connaît ; null s'il ne l'a pas encore vue.</summary>
    public static async Task<FogPluginRow?> FindAsync(FogApiClient client, CancellationToken cancellationToken) =>
        (await client.ListAllAsync<FogPluginRow>(FogClasses.Plugin, new FogQuery { Length = 500 }, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(p => string.Equals(p.Name, FogRegistrationPlugin.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Demande l'activation d'une extension que FOG connaît, sans effet si elle est déjà active. FOG garde la ligne d'une extension dont les
    /// fichiers ont été effacés, et la dit encore active : il ne le voit qu'à ce moment.
    /// </summary>
    /// <returns>Raison du refus de FOG ; null si l'extension est active.</returns>
    public static async Task<string?> RefusalAsync(FogApiClient client, FogPluginRow row, CancellationToken cancellationToken)
    {
        try
        {
            await client.SendAsync(HttpMethod.Post, FogClasses.Plugin, row.Id!.Value, new JsonObject(), "install", cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (FogApiException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            return ex.Detail ?? ex.Title ?? ex.Message;
        }
        catch (FogApiException ex) when (row.IsActive && (ex.IsForbidden || ex.IsNotFound || ex.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
        {
            // Compte sans ce droit, ou FOG sans cette demande : il ne reste que ce que dit la ligne.
            return null;
        }
    }

    /// <summary>Active l'extension : FOG la découvre à la requête qui suit l'activation de ses extensions.</summary>
    public static async Task ActivateAsync(FogApiClient client, CancellationToken cancellationToken)
    {
        FogPluginRow? row = null;
        for (var attempt = 0; attempt < 5 && row is null; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }

            row = await FindAsync(client, cancellationToken).ConfigureAwait(false);
        }

        if (row?.Id is not { } id)
        {
            throw new InvalidOperationException("FOG ne voit pas l'extension installée. Vérifiez son dossier d'extensions.");
        }

        if (!row.IsActive)
        {
            await client.SendAsync(HttpMethod.Post, FogClasses.Plugin, id, new JsonObject(), "install", cancellationToken).ConfigureAwait(false);
            if ((await FindAsync(client, cancellationToken).ConfigureAwait(false))?.IsActive != true)
            {
                throw new InvalidOperationException("FOG n'a pas activé l'extension.");
            }
        }
    }

    /// <summary>Désactive l'extension retirée : FOG garde sa ligne.</summary>
    public static async Task DeactivateAsync(FogApiClient client, CancellationToken cancellationToken)
    {
        if (await FindAsync(client, cancellationToken).ConfigureAwait(false) is { Id: { } id, IsActive: true })
        {
            await client.SendAsync(HttpMethod.Put, FogClasses.Plugin, id, new JsonObject { ["state"] = 0 }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PrepareAsync(CancellationToken cancellationToken)
    {
        await shell.CreateDirectoryAsync(HomeFolder, cancellationToken).ConfigureAwait(false);
        await shell.RunAsync($"chmod 700 {FogDriverKit.ShellQuote(HomeFolder)}", null, cancellationToken).ConfigureAwait(false);
    }

    private async Task RunInstallerAsync(string arguments, CancellationToken cancellationToken)
    {
        var result = await FogServerScripts.RunAsRootAsync(shell, $"{HomeFolder}/{FogRegistrationPlugin.InstallFileName}", arguments, sudoPassword, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new FogServerShellException("Extension FOG : " + FogServerScripts.LastLine(result.Output));
        }
    }
}

/// <summary>État de l'extension sur le serveur FOG.</summary>
/// <param name="IsActive">Installée et activée dans FOG.</param>
/// <param name="IsUpToDate">Même contenu que celui du preset.</param>
/// <param name="Rules">Règles en place, une par preset publié (identifiant de son inscription).</param>
public sealed record FogPluginStatus(bool IsActive, bool IsUpToDate, IReadOnlyList<string> Rules)
{
    /// <summary>État lu par SSH et par l'API, sans rien écrire.</summary>
    /// <exception cref="FogServerShellException">Accès SSH refusé, ou compte sans droit root.</exception>
    public static async Task<FogPluginStatus> ReadAsync(FogApiClient client, IFogServerShell shell, string? sudoPassword, FogRegistrationPlugin plugin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var installed = await new FogPluginServer(shell, sudoPassword).ReadAsync(cancellationToken).ConfigureAwait(false);
        const string Folder = "config/rules/";
        return new FogPluginStatus(
            installed.Count > 0 && (await FogPluginServer.FindAsync(client, cancellationToken).ConfigureAwait(false))?.IsActive == true,
            plugin.Hashes().All(h => installed.TryGetValue(h.Key, out var hash) && hash == h.Value),
            [.. installed.Keys.Where(k => k.StartsWith(Folder, StringComparison.Ordinal)).Select(k => Path.GetFileNameWithoutExtension(k)).Order(StringComparer.Ordinal)]);
    }

    /// <summary>Retire la règle du preset ; l'extension part, désactivée, avec la dernière règle.</summary>
    /// <returns>Vrai si l'extension n'est plus sur le serveur.</returns>
    public static async Task<bool> RemoveAsync(FogApiClient client, IFogServerShell shell, string? sudoPassword, string slug, CancellationToken cancellationToken = default)
    {
        var isGone = await new FogPluginServer(shell, sudoPassword).RemoveAsync(slug, cancellationToken).ConfigureAwait(false);
        if (isGone)
        {
            await FogPluginServer.DeactivateAsync(client, cancellationToken).ConfigureAwait(false);
        }

        return isGone;
    }
}
