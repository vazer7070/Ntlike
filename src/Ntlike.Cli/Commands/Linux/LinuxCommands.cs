using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Linux;

/// <summary>Options communes aux commandes <c>ntlike linux</c>.</summary>
internal class LinuxCommandSettings : CommandSettings, ILinuxHostOptions
{
    [CommandOption("--linux-host <HOTE>")]
    [Description(LinuxHostTexts.Host)]
    public string? LinuxHost { get; set; }

    [CommandOption("--linux-key <FICHIER>")]
    [Description(LinuxHostTexts.Key)]
    public string? LinuxKey { get; set; }

    [CommandOption("--linux-host-key <EMPREINTE>")]
    [Description(LinuxHostTexts.HostKey)]
    public string? LinuxHostKey { get; set; }
}

/// <summary>Options des commandes qui rendent l'état.</summary>
internal class LinuxStatusSettings : LinuxCommandSettings
{
    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }
}

/// <summary>Options de <c>linux install</c> et <c>linux repair</c>.</summary>
internal sealed class LinuxInstallSettings : LinuxStatusSettings
{
    [CommandOption("--distribution <FICHIER>")]
    [Description("Distribution enregistrée par « ntlike linux export », ou racine Ubuntu ; sans elle, téléchargée.")]
    public string? Distribution { get; set; }

    [CommandOption("--wsl-package <FICHIER>")]
    [Description("Paquet wsl.<version>.x64.msi, pour un ordinateur sans Internet.")]
    public string? WslPackage { get; set; }

    [CommandOption("-y|--yes")]
    [Description("Sans confirmation.")]
    public bool Yes { get; set; }

    public LinuxInstallFiles Files => new()
    {
        Distribution = Distribution is null ? null : Path.GetFullPath(Distribution),
        WslPackage = WslPackage is null ? null : Path.GetFullPath(WslPackage),
    };

    public override ValidationResult Validate() =>
        Distribution is not null && !File.Exists(Distribution) ? ValidationResult.Error($"Fichier introuvable : {Distribution}")
        : WslPackage is not null && !File.Exists(WslPackage) ? ValidationResult.Error($"Fichier introuvable : {WslPackage}")
        : ValidationResult.Success();
}

/// <summary>Services des commandes <c>ntlike linux</c>.</summary>
internal sealed class LinuxCommandContext(IAnsiConsole console, ErrorConsole errors, ILinuxHostManager manager, LinuxHostSelector hosts, LinuxHostTrust trust)
{
    public IAnsiConsole Console { get; } = console;

    public IAnsiConsole Prompts => Errors.ForPrompts(Console);

    public ErrorConsole Errors { get; } = errors;

    public ILinuxHostManager Manager { get; } = manager;

    public LinuxHostSelector Hosts { get; } = hosts;

    /// <summary>Clé de la machine SSH à accepter avant tout.</summary>
    public Task TrustAsync(CancellationToken cancellationToken) => trust.EnsureAsync(Prompts, cancellationToken);

    /// <summary>Refus affiché ; vrai si l'utilisateur accepte.</summary>
    public async Task<bool> ConfirmAsync(string question, bool yes, CancellationToken cancellationToken)
    {
        Confirmation.EnsurePossible(Prompts, yes, "Ajoutez --yes.");
        return yes || await Confirmation.AskAsync(Prompts, question, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Écrit l'état et rend le code de sortie qui lui correspond.</summary>
    public int Write(LinuxHostStatus status, bool json)
    {
        if (json)
        {
            Console.WriteJson(LinuxStatusJson.Of(status));
        }
        else
        {
            Console.WriteFull(LinuxStatusReport.Table(status));
            if (LinuxStatusReport.Advice(status) is { } advice)
            {
                Console.WriteNote(advice);
            }
        }

        return status.State switch
        {
            LinuxHostState.Ready => ExitCodes.Success,
            LinuxHostState.RestartPending => ExitCodes.RestartRequired,
            _ => ExitCodes.Error,
        };
    }
}

/// <summary>Affiche l'état du système Linux des constructions.</summary>
internal sealed class LinuxStatusCommand(LinuxCommandContext linux) : AsyncCommand<LinuxStatusSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, LinuxStatusSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.Json)
        {
            await linux.TrustAsync(cancellationToken).ConfigureAwait(false);
        }

        return linux.Write(await linux.Manager.StatusAsync(cancellationToken).ConfigureAwait(false), settings.Json);
    }
}

/// <summary>Installe ce qui manque au système Linux des constructions.</summary>
internal sealed class LinuxInstallCommand(LinuxCommandContext linux) : AsyncCommand<LinuxInstallSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, LinuxInstallSettings settings, CancellationToken cancellationToken)
    {
        await linux.TrustAsync(cancellationToken).ConfigureAwait(false);
        var status = await linux.Manager.StatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.IsReady)
        {
            return linux.Write(status, settings.Json);
        }

        if (!await linux.ConfirmAsync(Question(status), settings.Yes, cancellationToken).ConfigureAwait(false))
        {
            linux.Errors.Console.WriteWarning("rien n'a été installé.");
            return ExitCodes.Cancelled;
        }

        status = await LinuxProgressView.RunAsync(
            settings.Json ? linux.Errors.Console : linux.Console,
            progress => linux.Manager.InstallAsync(settings.Files, progress, cancellationToken)).ConfigureAwait(false);
        return linux.Write(status, settings.Json);
    }

    private static string Question(LinuxHostStatus status) => status.State == LinuxHostState.ToolsMissing
        ? $"{status.Name} : installer {string.Join(", ", LinuxTools.PackagesOf(status.MissingPrograms))} ?"
        : status.State == LinuxHostState.DistributionOutdated ? "Mettre à jour la distribution NTLike ?"
        : status.State is LinuxHostState.WslMissing or LinuxHostState.PlatformOff ? "Installer WSL et la distribution NTLike ?"
        : "Installer la distribution NTLike ?";
}

/// <summary>Refait la distribution, ou réinstalle les programmes.</summary>
internal sealed class LinuxRepairCommand(LinuxCommandContext linux) : AsyncCommand<LinuxInstallSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, LinuxInstallSettings settings, CancellationToken cancellationToken)
    {
        await linux.TrustAsync(cancellationToken).ConfigureAwait(false);
        var question = linux.Hosts.Kind == LinuxHostKind.Wsl ? "Refaire la distribution NTLike ?" : $"{linux.Hosts.Name} : réinstaller les programmes ?";
        if (!await linux.ConfirmAsync(question, settings.Yes, cancellationToken).ConfigureAwait(false))
        {
            linux.Errors.Console.WriteWarning("rien n'a changé.");
            return ExitCodes.Cancelled;
        }

        var status = await LinuxProgressView.RunAsync(
            settings.Json ? linux.Errors.Console : linux.Console,
            progress => linux.Manager.RepairAsync(settings.Files, progress, cancellationToken)).ConfigureAwait(false);
        return linux.Write(status, settings.Json);
    }
}

/// <summary>Retire la distribution ; sur une autre machine, le dossier de travail.</summary>
internal sealed class LinuxRemoveCommand(LinuxCommandContext linux) : AsyncCommand<LinuxRemoveCommand.Settings>
{
    internal sealed class Settings : LinuxCommandSettings
    {
        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        await linux.TrustAsync(cancellationToken).ConfigureAwait(false);
        var question = linux.Hosts.Kind == LinuxHostKind.Wsl
            ? "Retirer la distribution NTLike et son disque ?"
            : $"{linux.Hosts.Name} : retirer {LinuxHostSettings.WorkFolder(linux.Hosts.Settings.WorkDirectory)} ?";
        if (!await linux.ConfirmAsync(question, settings.Yes, cancellationToken).ConfigureAwait(false))
        {
            linux.Errors.Console.WriteWarning("rien n'a été retiré.");
            return ExitCodes.Cancelled;
        }

        await linux.Manager.RemoveAsync(null, cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }
}

/// <summary>Vide le cache et les restes des constructions tuées.</summary>
internal sealed class LinuxCleanCommand(LinuxCommandContext linux) : AsyncCommand<LinuxStatusSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, LinuxStatusSettings settings, CancellationToken cancellationToken)
    {
        await linux.TrustAsync(cancellationToken).ConfigureAwait(false);
        var freed = await linux.Manager.CleanAsync(cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            linux.Console.WriteJson(new LinuxCleanJson(freed));
        }
        else
        {
            linux.Console.WriteRawLine($"Place libérée : {DownloadText.Size(freed)}");
        }

        return ExitCodes.Success;
    }
}

/// <summary>Enregistre la distribution pour un ordinateur sans Internet.</summary>
internal sealed class LinuxExportCommand(LinuxCommandContext linux) : AsyncCommand<LinuxExportCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Archive à écrire (.tar ou .tar.gz).")]
        public string? Output { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("Indiquez l'archive : -o <FICHIER>.") : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var file = Path.GetFullPath(settings.Output!);
        await LinuxProgressView.RunAsync(linux.Console, async progress =>
        {
            await linux.Manager.ExportAsync(file, progress, cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        linux.Console.WriteRawLine(file);
        return ExitCodes.Success;
    }
}

/// <summary>Affiche ou change les réglages gardés du système Linux.</summary>
internal sealed class LinuxSetCommand(LinuxCommandContext linux, LinuxHostChoice choice) : AsyncCommand<LinuxSetCommand.Settings>
{
    internal sealed class Settings : LinuxStatusSettings
    {
        [CommandOption("--linux-password-env <VARIABLE>")]
        [Description("Variable d'environnement qui contient le mot de passe SSH ; sans elle, il est demandé.")]
        public string? PasswordVariable { get; set; }

        [CommandOption("--work-dir <DOSSIER>")]
        [Description("Dossier de travail sur le système Linux. Par défaut : /var/tmp/ntlike.")]
        public string? WorkDirectory { get; set; }

        [CommandOption("--cache-limit <GO>")]
        [Description("Taille maximale du cache ; 0 : aucune limite.")]
        public int? CacheLimit { get; set; }

        [CommandOption("--wsl-dir <DOSSIER>")]
        [Description("Dossier Windows du disque de la distribution.")]
        public string? WslDirectory { get; set; }

        [CommandOption("--mirror <ADRESSE>")]
        [Description("Dépôt Ubuntu des programmes de la distribution.")]
        public string? Mirror { get; set; }

        /// <summary>Au moins une option de réglage.</summary>
        public bool HasChange => LinuxHost is not null || LinuxKey is not null || LinuxHostKey is not null || PasswordVariable is not null
            || WorkDirectory is not null || CacheLimit is not null || WslDirectory is not null || Mirror is not null;

        public override ValidationResult Validate() =>
            WorkDirectory is not null && LinuxHostSettings.CheckWorkDirectory(WorkDirectory) is { } problem ? ValidationResult.Error(problem)
            : CacheLimit is < 0 ? ValidationResult.Error("--cache-limit attend une taille en gigaoctets, 0 au moins.")
            : Mirror is { Length: > 0 } && !LinuxHostSettings.IsMirror(Mirror) ? ValidationResult.Error("--mirror attend une adresse http ou https.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var kept = choice.Settings;
        if (settings.HasChange)
        {
            kept.Ssh.Password = settings.PasswordVariable is null ? kept.Ssh.Password : Optional(settings.PasswordVariable) is { } name ? SecretValue.FromEnvironment(name) : null;
            kept.WorkDirectory = LinuxHostSettings.WorkFolder(settings.WorkDirectory ?? kept.WorkDirectory);
            kept.CacheLimit = settings.CacheLimit ?? kept.CacheLimit;
            kept.WslDirectory = settings.WslDirectory is null ? kept.WslDirectory : Optional(settings.WslDirectory);
            kept.Mirror = settings.Mirror is null ? kept.Mirror : Optional(settings.Mirror);
            if (settings.LinuxHost is not null && kept.Host == LinuxHostKind.Ssh)
            {
                await linux.TrustAsync(cancellationToken).ConfigureAwait(false);
            }

            choice.Save();
        }

        var json = LinuxSettingsJson.Of(kept);
        if (settings.Json)
        {
            linux.Console.WriteJson(json);
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Système", kept.Host switch
        {
            LinuxHostKind.Auto => "Automatique",
            LinuxHostKind.Wsl => "WSL 2",
            LinuxHostKind.Local => "Cet ordinateur",
            _ => "SSH",
        });
        if (json.Ssh is { } ssh)
        {
            table.AddTextRow("SSH", ssh);
            table.AddTextRow("Clé privée", kept.Ssh.KeyFile ?? "aucune");
            table.AddTextRow("Empreinte", kept.Ssh.HostKeyFingerprint ?? "à accepter");
        }

        table.AddTextRow("Dossier de travail", LinuxHostSettings.WorkFolder(kept.WorkDirectory));
        table.AddTextRow("Cache", kept.CacheLimit > 0 ? kept.CacheLimit.ToString(CultureInfo.InvariantCulture) + " Go au plus" : "sans limite");
        if (OperatingSystem.IsWindows() || kept.WslDirectory is not null)
        {
            table.AddTextRow("Disque de la distribution", kept.WslDirectoryOrDefault);
        }

        if (kept.Mirror is { } mirror)
        {
            table.AddTextRow("Dépôt", mirror);
        }

        linux.Console.WriteFull(table);
        return ExitCodes.Success;
    }

    private static string? Optional(string value) => value.Trim() is { Length: > 0 } text ? text : null;
}
