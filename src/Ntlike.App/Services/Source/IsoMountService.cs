using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Source;

/// <summary>ISO attaché à un lecteur virtuel de Windows pour être consulté.</summary>
public sealed record IsoMount
{
    /// <summary>Fichier ISO.</summary>
    public required string IsoPath { get; init; }

    /// <summary>Racine du volume (ex. <c>E:\</c>).</summary>
    public required string RootPath { get; init; }

    /// <summary>Étiquette du volume (ex. <c>CCCOMA_X64FRE_FR-FR_DV9</c>).</summary>
    public string? VolumeLabel { get; init; }

    /// <summary>Vrai si l'ISO était déjà attaché par l'utilisateur ou un autre programme : NTLike ne l'éjecte pas.</summary>
    public bool WasAlreadyAttached { get; init; }

    /// <summary>Lettre attribuée par NTLike (montage automatique désactivé), retirée à l'éjection ; null sinon.</summary>
    public string? AssignedLetter { get; init; }
}

/// <summary>
/// Attache un ISO avec Windows (<c>Mount-DiskImage</c>) pour lire ses éditions, retient ce qui a été attaché par NTLike et
/// l'éjecte ensuite. Un ISO que l'utilisateur avait déjà ouvert est réutilisé et laissé en place.
/// </summary>
/// <remarks>
/// L'éjection à la fermeture est demandée par <see cref="ImageBrowseService"/>, après le démontage de l'image consultée :
/// une édition montée depuis un ISO garde des fichiers ouverts sur son volume.
/// </remarks>
public sealed partial class IsoMountService
{
    private static readonly TimeSpan MountTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan DismountTimeout = TimeSpan.FromMinutes(1);

    private readonly IProcessRunner _runner;
    private readonly IToolLocator _tools;
    private readonly IHostEnvironment _host;
    private readonly ActivityLog _log;
    private readonly List<IsoMount> _active = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IsoMountService(IProcessRunner runner, IToolLocator tools, IHostEnvironment host, ActivityLog log)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>ISO utilisés par NTLike en ce moment (y compris ceux qui étaient déjà attachés).</summary>
    public IReadOnlyList<IsoMount> Active
    {
        get
        {
            lock (_active)
            {
                return _active.ToArray();
            }
        }
    }

    /// <summary>
    /// Attache l'ISO et renvoie la racine de son volume. L'opération n'est pas interrompue une fois lancée (un ISO attaché
    /// à moitié ne serait pas suivi) : si l'annulation est demandée entre-temps, l'ISO est éjecté avant de sortir.
    /// </summary>
    /// <exception cref="SourceOperationException">Windows refuse d'attacher l'ISO (message et explication en français).</exception>
    public async Task<IsoMount> MountAsync(string isoPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        if (!_host.IsWindows)
        {
            throw new SourceOperationException("Impossible d'ouvrir l'ISO.", HostRequirements.ExplainMissing(_host));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await RunAsync(IsoScripts.Mount(isoPath), MountTimeout, isoPath).ConfigureAwait(false);
            var known = Find(isoPath);
            var mount = new IsoMount
            {
                IsoPath = isoPath,
                RootPath = result.Root is { Length: > 0 } root
                    ? root
                    : throw new SourceOperationException($"Windows n'a pas indiqué le lecteur de l'ISO « {isoPath} »."),
                VolumeLabel = string.IsNullOrWhiteSpace(result.Label) ? null : result.Label.Trim(),

                // « Déjà attaché » par une ouverture précédente de NTLike : il reste à notre charge.
                WasAlreadyAttached = result.AlreadyAttached && known is not { WasAlreadyAttached: false },
                AssignedLetter = string.IsNullOrWhiteSpace(result.AssignedLetter) ? known?.AssignedLetter : result.AssignedLetter,
            };

            Replace(known, mount);
            if (cancellationToken.IsCancellationRequested && known is null)
            {
                await DismountCoreAsync(mount).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return mount;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Éjecte l'ISO s'il a été attaché par NTLike ; sinon, cesse seulement de le suivre. Sans effet si l'ISO n'est pas connu.
    /// Un échec est journalisé (l'ISO reste visible dans l'Explorateur, où il peut être éjecté) et n'est pas levé.
    /// </summary>
    /// <returns>Faux si Windows a refusé d'éjecter l'ISO.</returns>
    public async Task<bool> DismountAsync(string isoPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return Find(isoPath) is not { } mount || await DismountCoreAsync(mount).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Éjecte tous les ISO attachés par NTLike (fermeture de l'application).</summary>
    public async Task DismountAllAsync(CancellationToken cancellationToken = default)
    {
        foreach (var mount in Active)
        {
            await DismountAsync(mount.IsoPath, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> DismountCoreAsync(IsoMount mount)
    {
        Replace(mount, null);
        if (mount.WasAlreadyAttached && mount.AssignedLetter is null)
        {
            return true;
        }

        try
        {
            var script = IsoScripts.Dismount(mount.IsoPath, mount.AssignedLetter, eject: !mount.WasAlreadyAttached);
            await RunAsync(script, DismountTimeout, mount.IsoPath).ConfigureAwait(false);
            return true;
        }
        catch (SourceOperationException ex)
        {
            _log.Warning(
                $"L'ISO « {mount.IsoPath} » n'a pas pu être éjecté ({mount.RootPath}) : {SourceErrors.DescribeForLog(ex)} "
                + "Éjectez-le depuis l'Explorateur.");
            return false;
        }
    }

    private async Task<ScriptResult> RunAsync(string script, TimeSpan timeout, string isoPath)
    {
        var request = new ProcessRequest(_tools.PowerShellPath, IsoScripts.BuildArguments(script)) { Timeout = timeout };
        ProcessResult process;
        try
        {
            process = await _runner.RunAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            throw new SourceOperationException(
                "Windows PowerShell n'a pas pu être lancé : " + ex.Message,
                "Windows PowerShell 5.1 (powershell.exe) est nécessaire pour ouvrir un ISO. Vous pouvez aussi extraire l'ISO et choisir le dossier obtenu.",
                ex);
        }

        if (process.TimedOut)
        {
            throw new SourceOperationException(
                $"Windows n'a pas répondu dans le délai prévu ({timeout.TotalMinutes.ToString("0", CultureInfo.CurrentCulture)} min) pour l'ISO « {isoPath} ».",
                "Copiez l'ISO sur un disque local s'il se trouve sur le réseau ou sur un support lent, puis réessayez.");
        }

        var result = ParseResult(process.StandardOutput)
            ?? throw new SourceOperationException(
                $"PowerShell n'a pas renvoyé de résultat pour l'ISO « {isoPath} » (code de sortie {process.ExitCode}).",
                FirstMeaningfulLine(process.StandardError)
                    ?? "Une stratégie de sécurité bloque peut-être Windows PowerShell. Extrayez l'ISO et choisissez le dossier obtenu.");
        return result.IsSuccess ? result : throw CreateFailure(result, isoPath);
    }

    /// <summary>Dernière ligne de résultat de la sortie, ou null si elle est absente ou illisible.</summary>
    internal static ScriptResult? ParseResult(string? output)
    {
        foreach (var line in (output ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            var start = line.IndexOf(IsoScripts.ResultPrefix, StringComparison.Ordinal);
            if (start < 0)
            {
                continue;
            }

            try
            {
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(line[(start + IsoScripts.ResultPrefix.Length)..].Trim()));
                return JsonSerializer.Deserialize<ScriptResult>(json, JsonSerializerOptions.Web);
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return null;
            }
        }

        return null;
    }

    private static SourceOperationException CreateFailure(ScriptResult result, string isoPath)
    {
        var message = result.Message?.Trim() ?? string.Empty;
        switch (message)
        {
            case IsoScripts.NotFound:
                return new SourceOperationException($"Fichier ISO introuvable : {isoPath}", MissingFileAdvice(isoPath));
            case IsoScripts.NoVolume:
                return new SourceOperationException(
                    $"L'ISO « {isoPath} » a été attaché, mais Windows n'affiche pas son volume.",
                    "Le fichier est peut-être incomplet ou n'est pas une image de disque Windows : vérifiez son empreinte (SHA-256) puis téléchargez-le de nouveau.");
            case IsoScripts.NoLetter:
                return new SourceOperationException(
                    $"Aucune lettre de lecteur n'a pu être attribuée à l'ISO « {isoPath} ».",
                    "Libérez une lettre de lecteur (gestion des disques), ou extrayez l'ISO et choisissez le dossier obtenu.");
        }

        var code = HResultPattern().Match(result.ErrorId ?? string.Empty) is { Success: true } match
            ? "0x" + match.Groups[1].Value.ToUpperInvariant()
            : result.Code;
        var text = message.Length == 0 ? "raison inconnue" : message.TrimEnd('.');
        return new SourceOperationException(
            $"Windows n'a pas pu ouvrir l'ISO « {isoPath} » : {text}{(IsMeaningfulCode(code) ? $" ({code})" : string.Empty)}.",
            ExplainCode(code));
    }

    /// <summary>Piste pour un fichier invisible : les lecteurs réseau mappés n'existent pas dans une session élevée.</summary>
    internal static string MissingFileAdvice(string path) =>
        !WinPath.IsUnc(path) && WinPath.IsRooted(path)
            ? "Vérifiez le chemin. Si ce lecteur est un lecteur réseau, indiquez plutôt le chemin réseau (\\\\serveur\\partage\\…) : "
                + "un programme lancé en administrateur ne voit pas les lecteurs réseau de la session."
            : "Vérifiez le chemin et vos droits d'accès au partage.";

    private static bool IsMeaningfulCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) && !code.StartsWith("0x80131", StringComparison.OrdinalIgnoreCase) && code != "0x00000000";

    private static string ExplainCode(string? code) => code?.ToUpperInvariant() switch
    {
        "0X80070005" =>
            "Accès refusé : lancez NTLike en tant qu'administrateur, vérifiez vos droits sur le fichier et qu'aucune stratégie n'interdit le montage d'images disque.",
        "0XC03A001A" =>
            "Le fichier est compressé, chiffré ou fragmenté (fichier clairsemé) : copiez-le sur un disque NTFS local sans compression, puis réessayez.",
        "0X80070020" =>
            "Le fichier est utilisé par un autre programme (copie, téléchargement ou antivirus) : attendez la fin de l'opération, puis réessayez.",
        "0X80070570" or "0X8007000D" or "0XC03A0002" or "0XC03A0003" or "0XC03A0004" =>
            "Le fichier est endommagé ou incomplet : vérifiez son empreinte (SHA-256) et téléchargez-le de nouveau.",
        _ =>
            "Copiez l'ISO sur un disque local et réessayez, ou extrayez-le et choisissez le dossier obtenu.",
    };

    private static string? FirstMeaningfulLine(string? standardError)
    {
        var line = (standardError ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => !l.StartsWith("#< CLIXML", StringComparison.Ordinal) && !l.StartsWith("<Objs", StringComparison.Ordinal));
        return line is null ? null : "Message de PowerShell : " + line;
    }

    private IsoMount? Find(string isoPath)
    {
        lock (_active)
        {
            return _active.FirstOrDefault(m => WinPath.EqualsPath(m.IsoPath, isoPath));
        }
    }

    private void Replace(IsoMount? previous, IsoMount? current)
    {
        lock (_active)
        {
            if (previous is not null)
            {
                _active.Remove(previous);
            }

            if (current is not null)
            {
                _active.Add(current);
            }
        }
    }

    [GeneratedRegex(@"HRESULT 0x([0-9A-Fa-f]{8})")]
    private static partial Regex HResultPattern();

    /// <summary>Résultat JSON des scripts de <see cref="IsoScripts"/>.</summary>
    internal sealed record ScriptResult(
        string? Status,
        string? Root = null,
        string? Label = null,
        bool AlreadyAttached = false,
        string? AssignedLetter = null,
        string? Message = null,
        string? Code = null,
        string? ErrorId = null)
    {
        public bool IsSuccess => string.Equals(Status, "ok", StringComparison.Ordinal);
    }
}
