using Ntlike.Core.Planning;

namespace Ntlike.Core.PostSetup;

/// <summary>Fichier texte généré par le module Post-installation (aperçu pour l'interface et la ligne de commande).</summary>
/// <param name="PathInImage">Chemin relatif à la racine de l'image (ex. <c>Windows\Setup\NTLike\Scripts\PostSetup.ps1</c>).</param>
/// <param name="Content">Contenu exact écrit dans l'image (fins de ligne CRLF), ou texte de remplacement si le fichier est sensible et masqué.</param>
/// <param name="Encoding">Encodage d'écriture (<see cref="TextFileEncoding.Ascii"/> pour SetupComplete.cmd, UTF-8 avec BOM pour les .ps1).</param>
/// <param name="Sensitive">Contient un secret : écrit avec <c>WriteTextFileAction.Sensitive = true</c>.</param>
/// <param name="Description">Rôle du fichier, en français.</param>
public sealed record PostSetupGeneratedFile(
    string PathInImage,
    string Content,
    TextFileEncoding Encoding,
    bool Sensitive,
    string Description)
{
    /// <summary>Texte affiché à la place du contenu d'un fichier sensible dans un aperçu.</summary>
    public const string MaskedContent = "(contenu sensible masqué)";

    /// <summary>Nom du fichier (ex. <c>PostSetup.ps1</c>).</summary>
    public string FileName => Utilities.WinPath.GetFileName(PathInImage);
}
