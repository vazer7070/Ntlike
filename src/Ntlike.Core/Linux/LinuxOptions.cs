using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.Core.Linux;

/// <summary>Section <c>linux</c> d'un preset : une propriété par module, dans l'ordre d'application.</summary>
public sealed class LinuxOptions
{
    /// <summary>Paquets retirés, ajoutés, mis à jour ; dépôts.</summary>
    public LinuxPackageOptions Packages { get; set; } = new();

    /// <summary>Fichiers ajoutés, retirés, modifiés.</summary>
    public LinuxFileOptions Files { get; set; } = new();

    /// <summary>ISO, disques et archives produits.</summary>
    public LinuxOutputOptions Output { get; set; } = new();
}
