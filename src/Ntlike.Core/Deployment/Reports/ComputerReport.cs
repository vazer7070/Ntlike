using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ntlike.Core.Installed;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>Verdict d'un ordinateur.</summary>
public enum ComputerVerdict
{
    /// <summary>Tout est comme le preset le demande.</summary>
    Right,

    /// <summary>À vérifier : différence, pilote manquant, étape en attente.</summary>
    Review,

    /// <summary>Une étape, un logiciel ou la jonction a échoué.</summary>
    Failed,

    /// <summary>Déployé, sans rapport depuis.</summary>
    Missing,
}

/// <summary>Résultat d'un logiciel du preset sur l'ordinateur.</summary>
public enum ReportedSoftwareState
{
    Succeeded,

    /// <summary>Conditions non remplies, ou déjà présent.</summary>
    Skipped,

    /// <summary>Remis à plus tard (réseau, session).</summary>
    Deferred,

    Failed,

    /// <summary>Attendu à la première ouverture de session.</summary>
    Pending,

    /// <summary>Jamais installé.</summary>
    Missing,
}

/// <summary>Image reçue par l'ordinateur.</summary>
public sealed record ReportedImage
{
    /// <summary>Identifiant de la construction (<see cref="Core.Reports.BuildIdentity"/>), le même que dans son rapport ; vide si l'image n'en porte pas.</summary>
    public string Id { get; init; } = string.Empty;

    public string Preset { get; init; } = string.Empty;

    /// <summary>Date de la construction, ISO 8601.</summary>
    public string Date { get; init; } = string.Empty;

    /// <summary>Version de NTLike.</summary>
    public string Tool { get; init; } = string.Empty;

    public string Edition { get; init; } = string.Empty;

    /// <summary>Version commerciale (<c>25H2</c>).</summary>
    public string Release { get; init; } = string.Empty;

    /// <summary>Version et révision, dernière mise à jour comprise (<c>10.0.26200.6584</c>).</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Installation de Windows, UTC.</summary>
    public DateTimeOffset? Installed { get; init; }
}

public sealed record ReportedHardware
{
    public string Manufacturer { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public string Serial { get; init; } = string.Empty;

    /// <summary>Adresses MAC des cartes physiques, douze chiffres.</summary>
    public IReadOnlyList<string> Addresses { get; init; } = [];

    /// <summary>Adresses IP.</summary>
    public IReadOnlyList<string> Networks { get; init; } = [];
}

public sealed record ReportedName
{
    public string Current { get; init; } = string.Empty;

    /// <summary>Nom effectif au prochain redémarrage ; vide s'il ne change pas.</summary>
    public string Next { get; init; } = string.Empty;

    /// <summary>Nom voulu par le preset ; vide s'il ne peut pas être connu.</summary>
    public string Expected { get; init; } = string.Empty;
}

public sealed record ReportedDomain
{
    public bool Joined { get; init; }

    /// <summary>Domaine, ou groupe de travail si <see cref="Joined"/> est faux.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Unité d'organisation ; vide avant la première stratégie de groupe.</summary>
    public string Unit { get; init; } = string.Empty;

    /// <summary>Canal sécurisé établi ; null s'il n'a pas pu être lu.</summary>
    public bool? Channel { get; init; }

    public string Expected { get; init; } = string.Empty;

    public string ExpectedUnit { get; init; } = string.Empty;
}

public sealed record ReportedFogClient
{
    /// <summary>Service : <c>fog-agent</c> ou <c>FOGService</c>.</summary>
    public string Client { get; init; } = string.Empty;

    public bool Running { get; init; }

    public string Version { get; init; } = string.Empty;

    public string Server { get; init; } = string.Empty;

    /// <summary>Accepté par le serveur ; null pour le client historique.</summary>
    public bool? Approved { get; init; }
}

public sealed record ReportedDevice
{
    public string Name { get; init; } = string.Empty;

    /// <summary>Identifiant matériel.</summary>
    public string Id { get; init; } = string.Empty;

    public string? Class { get; init; }

    /// <summary>Code du Gestionnaire de périphériques.</summary>
    public int Code { get; init; }

    /// <summary>Aucun pilote (code 28).</summary>
    [JsonIgnore]
    public bool IsDriverMissing => Code == 28;
}

public sealed record ReportedSoftware
{
    public string Name { get; init; } = string.Empty;

    public ReportedSoftwareState State { get; init; }

    public string? Message { get; init; }

    public int Seconds { get; init; }
}

public sealed record ReportedPhase
{
    public string Name { get; init; } = string.Empty;

    public DateTimeOffset? Started { get; init; }

    public int Seconds { get; init; }

    public int ExitCode { get; init; }

    public int Restarts { get; init; }

    /// <summary>Faite sur la machine de référence d'une image capturée, pas sur cet ordinateur.</summary>
    public bool Reference { get; init; }
}

public sealed record ReportedStart
{
    /// <summary>Démarrage en UEFI ; null s'il est inconnu.</summary>
    public bool? Uefi { get; init; }

    public bool? SecureBoot { get; init; }

    /// <summary>Version du module ; vide sans TPM.</summary>
    public string Tpm { get; init; } = string.Empty;

    /// <summary><c>on</c>, <c>off</c>, <c>locked</c> ou vide.</summary>
    public string BitLocker { get; init; } = string.Empty;
}

public sealed record ReportedDisk
{
    public long Size { get; init; }

    public long Free { get; init; }
}

/// <summary>
/// Rapport d'un ordinateur déployé, écrit par <c>Report.ps1</c> dans le dossier des journaux (<c>Report.json</c>). Le même format sert au
/// dossier partagé et, compressé, au snapin FOG.
/// </summary>
public sealed partial record ComputerReport
{
    public const int CurrentFormat = 1;

    private const string FormatName = "ntlike-computer";

    /// <summary>Taille maximale d'un rapport lu : au-delà, ce n'en est pas un.</summary>
    private const int MaximumLength = 4 << 20;

    public int Format { get; init; }

    public string Kind { get; init; } = string.Empty;

    /// <summary>Date du rapport.</summary>
    public DateTimeOffset Written { get; init; }

    /// <summary>Ce qui l'a demandé : <c>PostSetup</c>, <c>Task</c>, <c>Snapin</c> ou <c>Request</c>.</summary>
    public string Trigger { get; init; } = string.Empty;

    /// <summary>Repère du matériel : identifiant du firmware, sinon une adresse.</summary>
    public string Key { get; init; } = string.Empty;

    public ComputerVerdict Verdict { get; init; }

    /// <summary>Raisons du verdict, une ligne chacune.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    /// <summary>Étapes en attente (jonction, nom, logiciel, redémarrage) : le rapport est refait après elles.</summary>
    public IReadOnlyList<string> Waiting { get; init; } = [];

    /// <summary>Précisions sans effet sur le verdict.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public ReportedImage Image { get; init; } = new();

    public ReportedHardware Computer { get; init; } = new();

    public ReportedName Name { get; init; } = new();

    public ReportedDomain Domain { get; init; } = new();

    public ReportedFogClient? Fog { get; init; }

    /// <summary>Périphériques en erreur.</summary>
    public IReadOnlyList<ReportedDevice> Devices { get; init; } = [];

    /// <summary>Différences avec le preset (<c>postSetup.report.compare</c>).</summary>
    public IReadOnlyList<InstalledDifference> Differences { get; init; } = [];

    public IReadOnlyList<ReportedSoftware> Software { get; init; } = [];

    public IReadOnlyList<ReportedPhase> Phases { get; init; } = [];

    public ReportedStart Start { get; init; } = new();

    /// <summary>Certificats et mises à jour de Secure Boot ; null sur un ordinateur sans UEFI, ou dans un rapport plus ancien.</summary>
    public ComputerSecureBoot? SecureBoot { get; init; }

    public ReportedDisk Disk { get; init; } = new();

    /// <summary>Dernières erreurs des journaux ; vide pour un ordinateur conforme.</summary>
    public IReadOnlyList<string> Journal { get; init; } = [];

    /// <summary>Le rapport reçu par FOG a été raccourci : plus le nombre est grand, plus il manque de détails.</summary>
    public int Cut { get; init; }

    /// <summary>Redémarrages faits pendant l'installation des logiciels, sur cet ordinateur.</summary>
    [JsonIgnore]
    public int Restarts => Phases.Where(p => !p.Reference).Sum(p => p.Restarts);

    /// <summary>Lit un rapport complet ; null si ce n'en est pas un, ou s'il vient d'un format plus récent.</summary>
    public static ComputerReport? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumLength)
        {
            return null;
        }

        try
        {
            return NtlikeJson.Deserialize<ComputerReport>(json) is { Format: >= 1 and <= CurrentFormat, Kind: FormatName, Verdict: not ComputerVerdict.Missing } report ? report.Normalized() : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Lit la sortie d'un snapin, où le rapport est compressé sur une ligne ; null si elle n'en contient pas un complet.</summary>
    public static ComputerReport? ParseOutput(string? output)
    {
        if (Code().Matches(output ?? string.Empty).LastOrDefault() is not { } match)
        {
            return null;
        }

        try
        {
            using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(match.Groups[1].Value)), CompressionMode.Decompress);
            using var content = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = gzip.Read(buffer)) > 0)
            {
                if (content.Length + read > MaximumLength)
                {
                    return null;
                }

                content.Write(buffer, 0, read);
            }

            return Parse(Encoding.UTF8.GetString(content.GetBuffer(), 0, (int)content.Length));
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            return null;
        }
    }

    public string ToJson() => NtlikeJson.Serialize(this);

    /// <summary>Un fichier modifié à la main peut contenir des null.</summary>
    private ComputerReport Normalized() => this with
    {
        Trigger = Trigger ?? string.Empty,
        Key = Key ?? string.Empty,
        Reasons = Texts(Reasons),
        Waiting = Texts(Waiting),
        Notes = Texts(Notes),
        Image = Image is null ? new() : Image with { Id = Image.Id ?? string.Empty, Preset = Image.Preset ?? string.Empty, Date = Image.Date ?? string.Empty, Tool = Image.Tool ?? string.Empty, Edition = Image.Edition ?? string.Empty, Release = Image.Release ?? string.Empty, Version = Image.Version ?? string.Empty },
        Computer = Computer is null ? new() : Computer with { Manufacturer = Computer.Manufacturer ?? string.Empty, Model = Computer.Model ?? string.Empty, Serial = Computer.Serial ?? string.Empty, Addresses = Texts(Computer.Addresses), Networks = Texts(Computer.Networks) },
        Name = Name is null ? new() : new ReportedName { Current = Name.Current ?? string.Empty, Next = Name.Next ?? string.Empty, Expected = Name.Expected ?? string.Empty },
        Domain = Domain is null ? new() : Domain with { Name = Domain.Name ?? string.Empty, Unit = Domain.Unit ?? string.Empty, Expected = Domain.Expected ?? string.Empty, ExpectedUnit = Domain.ExpectedUnit ?? string.Empty },
        Devices = Items(Devices).Select(d => d with { Name = d.Name ?? string.Empty, Id = d.Id ?? string.Empty }).ToList(),
        Differences = Items(Differences).Select(d => d with { Section = d.Section ?? string.Empty, Name = d.Name ?? string.Empty, Expected = d.Expected ?? string.Empty, Actual = d.Actual ?? string.Empty }).ToList(),
        Software = Items(Software).Select(s => s with { Name = s.Name ?? string.Empty }).ToList(),
        Phases = Items(Phases).Select(p => p with { Name = p.Name ?? string.Empty }).ToList(),
        Start = Start is null ? new() : Start with { Tpm = Start.Tpm ?? string.Empty, BitLocker = Start.BitLocker ?? string.Empty },
        SecureBoot = SecureBoot?.Normalized(),
        Disk = Disk ?? new(),
        Journal = Texts(Journal),
    };

    private static List<string> Texts(IReadOnlyList<string>? values) => Items(values).Where(v => v.Length > 0).ToList();

    private static IEnumerable<T> Items<T>(IReadOnlyList<T>? values)
        where T : class => (values ?? []).Where(v => v is not null);

    [GeneratedRegex("NTLIKE-RAPPORT:1:([A-Za-z0-9+/=]+):FIN", RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}
