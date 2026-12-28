using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Fog.Registration;

/// <summary>Conduite de FOG quand plusieurs ordinateurs démarrent par la même carte réseau (dock, adaptateur USB).</summary>
public static class FogDocks
{
    /// <summary>Réglage de FOG : usage de l'identité SMBIOS.</summary>
    public const string IdentitySetting = "FOG_HOST_IDENTIFY_SMBIOS";

    /// <summary>Valeur du réglage pour un choix du preset.</summary>
    public static string Value(FogSmbiosIdentity identity) => identity switch
    {
        FogSmbiosIdentity.Off => "off",
        FogSmbiosIdentity.Enforce => "enforce",
        FogSmbiosIdentity.Register => "register",
        _ => "log",
    };

    /// <summary>Choix correspondant à la valeur du serveur ; null pour une valeur inconnue. Vide = <see cref="FogSmbiosIdentity.Off"/>.</summary>
    public static FogSmbiosIdentity? Parse(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "REGISTER" => FogSmbiosIdentity.Register,
        "ENFORCE" => FogSmbiosIdentity.Enforce,
        "LOG" => FogSmbiosIdentity.Log,
        "OFF" or "" or null => FogSmbiosIdentity.Off,
        _ => null,
    };

    /// <summary>Ce qui arrive à un ordinateur neuf branché sur un dock que FOG connaît déjà.</summary>
    public static string Describe(FogSmbiosIdentity identity) => identity switch
    {
        FogSmbiosIdentity.Register => "un ordinateur neuf sur un dock connu s'inscrit à part.",
        FogSmbiosIdentity.Enforce => "un ordinateur connu est reconnu sur tout dock ; un neuf est pris pour l'hôte du dock.",
        _ => "un ordinateur neuf sur un dock connu est pris pour l'hôte de ce dock.",
    };
}
