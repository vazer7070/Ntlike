using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Images;

/// <summary>Systèmes de l'image à modifier et à garder (<c>linux.image</c>).</summary>
public sealed class LinuxImageOptions
{
    /// <summary>Variantes modifiées, par identifiant ou nom ; vide = toutes, <c>none</c> = aucune.</summary>
    public List<string> Variants { get; set; } = new();

    /// <summary>Langues gardées quand l'image les livre en couches séparées ; vide = toutes, dans un seul système.</summary>
    public List<string> Languages { get; set; } = new();

    /// <summary>Retire de l'image les variantes et les langues non choisies.</summary>
    public bool RemoveOthers { get; set; }

    /// <summary>Applique aussi les modifications à la session live.</summary>
    public bool ModifyLive { get; set; }

    /// <summary>Phrase de passe d'une image de disque chiffrée (LUKS).</summary>
    public SecretValue? Passphrase { get; set; }
}
