using System.Globalization;
using System.Text.Json.Serialization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.SecureBoot;

/// <summary>Certificat d'une variable du micrologiciel.</summary>
public sealed record FirmwareCertificate
{
    /// <summary>Nom commun.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Seize premiers chiffres de l'empreinte SHA-256.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Autorité de Microsoft ; <see cref="BootAuthority.Other"/> pour celle du constructeur ou du site.</summary>
    [JsonIgnore]
    public BootAuthority Authority =>
        BootAuthorities.Certificates.FirstOrDefault(c => Id.Length == 16 && BootAuthorities.Fingerprint(c.Value).StartsWith(Id, StringComparison.OrdinalIgnoreCase)) is { Value: not null } known ? known.Key : BootAuthority.Other;

    [JsonIgnore]
    public string DisplayName => Authority == BootAuthority.Other ? Name : BootAuthorities.Name(Authority);
}

/// <summary>Événement TPM-WMI de la mise à jour de Secure Boot : le dernier de chaque numéro.</summary>
public sealed record SecureBootEvent
{
    public int Id { get; init; }

    public DateTimeOffset? Date { get; init; }

    /// <summary>Sens du numéro (KB5016061).</summary>
    [JsonIgnore]
    public string Text => Id switch
    {
        1032 => "non appliqué : BitLocker passerait en récupération",
        1033 => "gestionnaire de démarrage révoqué présent dans la partition EFI",
        1034 => "liste des révocations mise à jour",
        1036 => "Windows UEFI CA 2023 ajouté",
        1037 => "PCA 2011 révoqué",
        1042 => "SVN appliqué",
        1043 => "KEK 2023 ajouté",
        1044 => "Microsoft Option ROM UEFI CA 2023 ajouté",
        1045 => "Microsoft UEFI CA 2023 ajouté",
        1795 => "le micrologiciel a refusé la mise à jour",
        1796 => "erreur, nouvel essai au prochain démarrage",
        1797 => "Windows UEFI CA 2023 absent : PCA 2011 non révoqué",
        1798 => "gestionnaire de démarrage 2023 absent : PCA 2011 non révoqué",
        1799 => "gestionnaire de démarrage 2023 installé",
        1800 => "redémarrage nécessaire",
        1801 => "certificats de 2023 pas encore appliqués",
        1802 => "bloqué : problème connu de ce micrologiciel",
        1803 => "KEK 2023 non signé par le constructeur",
        1808 => "certificats et gestionnaire de démarrage de 2023 en place",
        _ => string.Empty,
    };

    /// <summary>L'événement bloque la mise à jour.</summary>
    [JsonIgnore]
    public bool IsFailure => Id is 1032 or 1033 or 1795 or 1796 or 1797 or 1798 or 1802 or 1803;
}

/// <summary>
/// Secure Boot d'un ordinateur, lu par <c>Templates/SecureBoot/State.ps1</c> : partie du rapport d'un ordinateur déployé, et réponse de
/// <c>ntlike secureboot host</c>.
/// </summary>
public sealed record ComputerSecureBoot
{
    /// <summary>Actif ; null s'il n'a pas pu être lu.</summary>
    public bool? Enabled { get; init; }

    /// <summary>Mode configuration : aucune clé de plateforme, le micrologiciel accepte tout.</summary>
    public bool SetupMode { get; init; }

    /// <summary>Version et date du micrologiciel.</summary>
    public string Firmware { get; init; } = string.Empty;

    /// <summary>Les variables ont été lues ; il faut être administrateur.</summary>
    public bool Read { get; init; }

    /// <summary>PK.</summary>
    public IReadOnlyList<FirmwareCertificate> PlatformKey { get; init; } = [];

    /// <summary>KEK.</summary>
    public IReadOnlyList<FirmwareCertificate> KeyExchange { get; init; } = [];

    /// <summary>db.</summary>
    public IReadOnlyList<FirmwareCertificate> Trusted { get; init; } = [];

    /// <summary>Certificats de dbx.</summary>
    public IReadOnlyList<FirmwareCertificate> Revoked { get; init; } = [];

    /// <summary>Empreintes de fichiers de dbx.</summary>
    public int RevokedFiles { get; init; }

    /// <summary>SVN minimaux de dbx : <c>bootmgr</c>, <c>cdboot</c>, <c>wdsmgfw</c>.</summary>
    public IReadOnlyDictionary<string, string> Svn { get; init; } = new Dictionary<string, string>();

    /// <summary>Autorité qui a signé le gestionnaire de démarrage de la partition EFI ; vide s'il n'a pas pu être lu.</summary>
    public string BootManager { get; init; } = string.Empty;

    /// <summary><c>UEFICA2023Status</c> : NotStarted, InProgress ou Updated.</summary>
    public string Status { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;

    public string ErrorEvent { get; init; } = string.Empty;

    /// <summary><c>WindowsUEFICA2023Capable</c> : 0 absent, 1 certificat dans db, 2 et démarrage par lui.</summary>
    public string Capable { get; init; } = string.Empty;

    /// <summary>Confiance de Microsoft dans la mise à jour de ce modèle.</summary>
    public string Confidence { get; init; } = string.Empty;

    /// <summary><c>AvailableUpdates</c> : ce que la tâche doit encore faire.</summary>
    public int Pending { get; init; }

    /// <summary>État de la tâche Secure-Boot-Update ; vide si elle n'existe pas.</summary>
    public string Task { get; init; } = string.Empty;

    public IReadOnlyList<SecureBootEvent> Events { get; init; } = [];

    /// <summary>Script qui lit cet état ; <c>Get-NtlikeSecureBoot</c> rend l'objet, ou rien sur un ordinateur sans UEFI.</summary>
    internal static string Script => EmbeddedTemplates.ReadText("SecureBoot/State.ps1").TrimStart('\uFEFF');

    /// <summary>Ce que ce micrologiciel accepte ; null si ses variables n'ont pas été lues.</summary>
    [JsonIgnore]
    public FirmwareTrust? Trust => !Read ? null : new FirmwareTrust
    {
        Name = "cet ordinateur",
        Trusted = [.. Trusted.Select(c => c.Authority).Where(a => a != BootAuthority.Other)],
        Revoked = [.. Revoked.Select(c => c.Authority).Where(a => a != BootAuthority.Other)],
        MinimumVersions = [.. Svn.Select(s => Version.TryParse(s.Value, out var v) && Kind(s.Key) is { } kind ? new RequiredSecurityVersion(kind, new SecurityVersion((ushort)v.Major, (ushort)v.Minor)) : null).OfType<RequiredSecurityVersion>()],
    };

    [JsonIgnore]
    public bool Trusts2023 => Trusted.Any(c => c.Authority == BootAuthority.WindowsUefiCa2023);

    [JsonIgnore]
    public bool Trusts2011 => Trusted.Any(c => c.Authority == BootAuthority.WindowsPca2011);

    [JsonIgnore]
    public bool Revokes2011 => Revoked.Any(c => c.Authority == BootAuthority.WindowsPca2011);

    /// <summary>Famille de <see cref="FirmwareTrust.Families"/> à laquelle il appartient, ou <see cref="FirmwareTrust.Only2023"/> ; null s'il est inconnu, inactif ou en mode configuration.</summary>
    [JsonIgnore]
    public FirmwareTrust? Family =>
        !Read || Enabled == false || SetupMode ? null
        : Revokes2011 ? FirmwareTrust.Revoked2011
        : (Trusts2023, Trusts2011) switch
        {
            (true, true) => FirmwareTrust.Both,
            (true, false) => FirmwareTrust.Only2023,
            (false, true) => FirmwareTrust.Only2011,
            _ => null,
        };

    /// <summary>« Actif, 2011 et 2023 ».</summary>
    [JsonIgnore]
    public string Summary => Enabled switch
    {
        _ when SetupMode => "mode configuration",
        false => "désactivé",
        null => "inconnu",
        _ => Family is { } family ? "actif, " + family.Name : Read ? "actif, clés du site" : "actif",
    };

    /// <summary>Lignes affichées, vides comprises.</summary>
    public IReadOnlyList<(string Label, string Value, bool IsProblem)> Lines()
    {
        var hasError = Error is not ("" or "0");
        var failure = Events.FirstOrDefault(e => e.IsFailure && (Status != "Updated" || hasError));
        return
        [
            ("Secure Boot", Summary, false),
            ("Micrologiciel", Firmware, false),
            ("Certificats acceptés (db)", Names(Trusted), false),
            ("Certificats révoqués (dbx)", Names(Revoked), false),
            ("Fichiers révoqués", RevokedFiles == 0 ? string.Empty : RevokedFiles.ToString(CultureInfo.InvariantCulture), false),
            ("SVN minimal", string.Join(", ", Svn.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key} {s.Value}")), false),
            ("KEK", Names(KeyExchange), false),
            ("PK", Names(PlatformKey), false),
            ("Gestionnaire de démarrage", BootManager, Revokes2011 && BootManager.Contains("PCA 2011", StringComparison.OrdinalIgnoreCase)),
            ("Certificats de 2023", Status switch { "Updated" => "en place", "InProgress" => "en cours", "NotStarted" => "pas commencé", _ => Status }, false),
            ("Erreur", !hasError ? string.Empty : ErrorEvent is "" or "0" ? $"code {Error}" : $"code {Error}, événement {ErrorEvent}", true),
            ("Confiance de Microsoft", Confidence, false),
            ("Tâche Secure-Boot-Update", Task switch { "Ready" => string.Empty, "Disabled" => "désactivée", "Running" => "en cours", _ => Task }, Task == "Disabled"),
            ("Dernier blocage", failure is null ? string.Empty : $"{failure.Id.ToString(CultureInfo.InvariantCulture)}, {failure.Text}", true),
        ];
    }

    /// <summary>Lit l'objet du script ; null s'il n'a rien rendu.</summary>
    public static ComputerSecureBoot? Parse(string? json) =>
        string.IsNullOrWhiteSpace(json) || json.Trim() is "null" ? null : NtlikeJson.Deserialize<ComputerSecureBoot>(json)?.Normalized();

    /// <summary>Un fichier modifié à la main peut contenir des null.</summary>
    internal ComputerSecureBoot Normalized() => this with
    {
        Firmware = Firmware ?? string.Empty,
        PlatformKey = Certificates(PlatformKey),
        KeyExchange = Certificates(KeyExchange),
        Trusted = Certificates(Trusted),
        Revoked = Certificates(Revoked),
        Svn = (Svn ?? new Dictionary<string, string>()).Where(s => s.Value is not null).ToDictionary(s => s.Key, s => s.Value),
        BootManager = BootManager ?? string.Empty,
        Status = Status ?? string.Empty,
        Error = Error ?? string.Empty,
        ErrorEvent = ErrorEvent ?? string.Empty,
        Capable = Capable ?? string.Empty,
        Confidence = Confidence ?? string.Empty,
        Task = Task ?? string.Empty,
        Events = [.. (Events ?? []).Where(e => e is not null)],
    };

    private static List<FirmwareCertificate> Certificates(IReadOnlyList<FirmwareCertificate>? values) =>
        [.. (values ?? []).Where(c => c is not null).Select(c => c with { Name = c.Name ?? string.Empty, Id = c.Id ?? string.Empty })];

    private static string Names(IReadOnlyList<FirmwareCertificate> certificates) => string.Join(", ", certificates.Select(c => c.DisplayName).Distinct(StringComparer.Ordinal));

    private static BootManagerKind? Kind(string name) => name switch
    {
        "bootmgr" => BootManagerKind.BootManager,
        "cdboot" => BootManagerKind.Media,
        "wdsmgfw" => BootManagerKind.Wds,
        _ => null,
    };
}
