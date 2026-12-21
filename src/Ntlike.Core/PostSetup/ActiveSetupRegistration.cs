using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Registry;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Enregistrement Active Setup de UserFirstLogon.ps1 : la clé
/// <c>HKLM\SOFTWARE\Microsoft\Active Setup\Installed Components\{GUID}</c> fait exécuter <c>StubPath</c>, sans élévation,
/// à l'ouverture de session de chaque utilisateur dont la copie HKCU a une <c>Version</c> inférieure (donc une fois par
/// utilisateur), avant l'affichage du bureau.
/// </summary>
public static class ActiveSetupRegistration
{
    /// <summary>Espace de noms (UUID version 5) des identifiants Active Setup de NTLike.</summary>
    public static readonly Guid Namespace = new("da8a2fee-407b-4e4d-8fe8-935099494628");

    /// <summary>Chemin « en ligne » des composants Active Setup.</summary>
    public const string InstalledComponentsKey = @"HKLM\SOFTWARE\Microsoft\Active Setup\Installed Components";

    /// <summary>
    /// Identifiant <c>{GUID}</c> (majuscules, accolades) dérivé du nom du preset : UUID version 5 (SHA-1, RFC 4122) du
    /// nom normalisé (espaces de début et de fin retirés, forme NFC, majuscules). Un même preset garde donc le même
    /// composant d'une construction à l'autre.
    /// </summary>
    public static string ComponentId(string? presetName)
    {
        var name = NormalizeName(presetName);
        var namespaceBytes = ToNetworkOrder(Namespace);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var hash = SHA1.HashData([.. namespaceBytes, .. nameBytes]);
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        var hex = Convert.ToHexString(bytes);
        return "{" + hex[..8] + "-" + hex[8..12] + "-" + hex[12..16] + "-" + hex[16..20] + "-" + hex[20..] + "}";
    }

    /// <summary>
    /// Valeur <c>Version</c> (quatre nombres séparés par des virgules, aucun de plus de 8 chiffres) tirée de l'horodatage
    /// de construction en UTC : <c>aaaa,MMjj,HHmm,0</c>. Une nouvelle construction relance donc le script pour chaque
    /// utilisateur d'un poste qui la reçoit en mise à niveau du même composant.
    /// </summary>
    public static string VersionFor(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{utc.Year},{utc.Month * 100 + utc.Day},{utc.Hour * 100 + utc.Minute},0");
    }

    /// <summary>Libellé (valeur par défaut de la clé) affiché par Windows pendant l'exécution.</summary>
    public static string DisplayName(string? presetName) => "NTLike - " + NormalizeName(presetName, keepCase: true);

    /// <summary>Ligne de commande <c>StubPath</c> (REG_EXPAND_SZ) qui lance UserFirstLogon.ps1, fenêtre masquée.</summary>
    public static string StubPath() =>
        "\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \""
        + PostSetupPaths.ScriptOnTarget(PostSetupPaths.UserFirstLogonScriptName) + "\"";

    /// <summary>
    /// Opérations de registre à appliquer dans la ruche SOFTWARE hors ligne montée sous <paramref name="softwareMountRoot"/>
    /// (ex. <c>HKLM\NTLIKE_SOFTWARE</c>).
    /// </summary>
    public static IReadOnlyList<RegistryOperation> Operations(string softwareMountRoot, string? presetName, DateTimeOffset timestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(softwareMountRoot);
        var key = softwareMountRoot.TrimEnd('\\') + @"\Microsoft\Active Setup\Installed Components\" + ComponentId(presetName);
        const string comment = "Active Setup NTLike : UserFirstLogon.ps1 une fois par utilisateur";
        return
        [
            Annotate(RegistryOperation.SetString(key, null, DisplayName(presetName)), comment),
            Annotate(RegistryOperation.SetString(key, "StubPath", StubPath(), RegistryValueType.ExpandString), comment),
            Annotate(RegistryOperation.SetString(key, "Version", VersionFor(timestamp)), comment),
            Annotate(RegistryOperation.SetDword(key, "IsInstalled", 1), comment),
        ];
    }

    private static RegistryOperation Annotate(RegistryOperation operation, string comment)
    {
        operation.Comment = comment;
        return operation;
    }

    private static string NormalizeName(string? presetName, bool keepCase = false)
    {
        var name = (presetName ?? string.Empty).Trim().Normalize(NormalizationForm.FormC);
        if (name.Length == 0)
        {
            name = "NTLike";
        }

        return keepCase ? PowerShellLiteral.SingleLine(name, 100) : name.ToUpperInvariant();
    }

    private static byte[] ToNetworkOrder(Guid guid)
    {
        var bytes = guid.ToByteArray();
        Array.Reverse(bytes, 0, 4);
        Array.Reverse(bytes, 4, 2);
        Array.Reverse(bytes, 6, 2);
        return bytes;
    }
}
