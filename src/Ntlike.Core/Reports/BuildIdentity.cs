using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Reports;

/// <summary>
/// Identité d'une construction, écrite dans l'image qu'elle produit : <see cref="RegistryKey"/> sous Windows, <see cref="LinuxFile"/> sous
/// Linux. Le rapport de la construction porte le même <see cref="Id"/>, ce qui relie un poste installé à son image.
/// </summary>
/// <param name="Id">Identifiant : date et heure de la construction, puis six caractères (<c>20261228-143012-4F2A9C</c>).</param>
/// <param name="PresetName">Nom du preset.</param>
/// <param name="Date">Début de la construction.</param>
/// <param name="Version">Version de NTLike, commit compris (<see cref="NtlikeVersion.Current"/>).</param>
public sealed record BuildIdentity(string Id, string PresetName, DateTimeOffset Date, string Version)
{
    /// <summary>Clé de l'image Windows.</summary>
    public const string RegistryKey = @"HKLM\SOFTWARE\NTLike\Build";

    /// <summary>Fichier de l'image Linux, au format de <c>/etc/os-release</c>.</summary>
    public const string LinuxFile = "/etc/ntlike-build";

    /// <summary>Valeurs de <see cref="RegistryKey"/>, toutes en REG_SZ ; <see cref="DateValue"/> est au format ISO 8601.</summary>
    public const string IdValue = "Id", PresetValue = "Preset", DateValue = "Date", VersionValue = "Version";

    /// <summary>Identité d'un plan : la même date et le même espace de travail (sans distinguer les majuscules sous Windows) donnent le même identifiant.</summary>
    public static BuildIdentity For(string presetName, DateTimeOffset date, string workspace)
    {
        ArgumentNullException.ThrowIfNull(presetName);
        var seed = string.Create(CultureInfo.InvariantCulture, $"{date.UtcTicks}\n{(WinPath.HasDriveOrShare(workspace) ? workspace.ToUpperInvariant() : workspace)}");
        var stamp = date.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return new BuildIdentity($"{stamp}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..6]}", presetName, date, NtlikeVersion.Current);
    }

    /// <summary>Date et heure écrites dans un identifiant de construction (<c>20261228-143012-7C1F02</c>) ; null s'il n'en porte pas.</summary>
    public static DateTime? DateOf(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id.Length >= 15 && DateTime.TryParseExact(id[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    /// <summary>Date telle que l'image la porte (<c>2026-12-28T14:30:12+01:00</c>).</summary>
    public string DateText => Date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>Lit les valeurs de <see cref="RegistryKey"/> ; null sans identifiant.</summary>
    /// <param name="read">Donnée d'une valeur, ou null.</param>
    public static BuildIdentity? Read(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read(IdValue) is { Length: > 0 } id ? new BuildIdentity(id, read(PresetValue) ?? string.Empty, Parse(read(DateValue)), read(VersionValue) ?? string.Empty) : null;
    }

    /// <summary>Lit le contenu de <see cref="LinuxFile"/> ; null sans identifiant.</summary>
    public static BuildIdentity? ReadLinux(string? content)
    {
        var values = (content ?? string.Empty).Split('\n')
            .Select(l => l.Trim().Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Unquote(g.Last()[1]), StringComparer.Ordinal);
        return Read(name => values.GetValueOrDefault(LinuxName(name)));
    }

    /// <summary>Contenu de <see cref="LinuxFile"/>.</summary>
    internal string ToLinux() => string.Concat(Values.Select(v => $"{LinuxName(v.Name)}={Quote(v.Value)}\n"));

    /// <summary>Opérations « en ligne » qui écrivent <see cref="RegistryKey"/>.</summary>
    internal IReadOnlyList<RegistryOperation> ToRegistry() => [.. Values.Select(v => RegistryOperation.SetString(RegistryKey, v.Name, v.Value))];

    private IEnumerable<(string Name, string Value)> Values => [(IdValue, Id), (PresetValue, PresetName), (DateValue, DateText), (VersionValue, Version)];

    private static DateTimeOffset Parse(string? date) =>
        DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : default;

    private static string LinuxName(string name) => name == IdValue ? "BUILD_ID" : name.ToUpperInvariant();

    /// <summary>Texte entre guillemets doubles, comme le lit un shell.</summary>
    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value.ReplaceLineEndings(" "))
        {
            text.Append(c is '"' or '\\' or '$' or '`' ? $"\\{c}" : c.ToString());
        }

        return text.Append('"').ToString();
    }

    private static string Unquote(string value)
    {
        if (value is not ['"', .., '"'])
        {
            return value;
        }

        var text = new StringBuilder();
        for (var i = 1; i < value.Length - 1; i++)
        {
            text.Append(value[i] == '\\' && i < value.Length - 2 ? value[++i] : value[i]);
        }

        return text.ToString();
    }
}

/// <summary>Étapes qui écrivent la <see cref="BuildIdentity"/> dans l'image.</summary>
internal static class BuildIdentityPlanner
{
    /// <summary>Étape de l'édition montée ; aucune si le preset ne veut pas de trace.</summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        if (context.Target is not { Kind: ImageTargetKind.Install } target || !context.Preset.Build.ImageIdentity)
        {
            return [];
        }

        var translation = OfflineRegistryTranslator.Translate(context.Identity.ToRegistry());
        return
        [
            RegistryPlanner.BuildHiveStep(
                context,
                target,
                "identity",
                "Écrire l'identité de la construction",
                PlanPhase.Registry,
                translation.Hives,
                [new ApplyRegistryAction(translation.OfflineOperations) { Description = $"Identifiant {context.Identity.Id}" }],
                scope: null),
        ];
    }

    /// <summary>
    /// Étapes d'un système Linux, avec celle de l'identité ; inchangées s'il n'y en a aucune (le système n'est pas modifié) ou si le preset ne
    /// veut pas de trace.
    /// </summary>
    public static IReadOnlyList<LinuxStep> AddTo(LinuxPlanContext context, LinuxTarget target, IReadOnlyList<LinuxStep> steps)
    {
        if (steps.Count == 0 || target.Kind != LinuxTargetKind.Installed || !context.Preset.Build.ImageIdentity)
        {
            return steps;
        }

        var identity = context.Common.Identity;
        return
        [
            .. steps.Append(new LinuxStep
            {
                Name = "build-identity",
                Title = "Écrire l'identité de la construction",
                Phase = PlanPhase.Files,
                Moment = steps.All(s => s.Moment == LinuxMoment.Install) ? LinuxMoment.Install : LinuxMoment.Image,
                Stage = LinuxStage.LastRemovals,
                Body = $"ntl_write {BuildIdentity.LinuxFile} 0644 \"$1\"",
                Arguments = [identity.ToLinux()],
                Lines = [$"Identifiant {identity.Id}"],
            }).OrderBy(s => s.Stage),
        ];
    }
}
