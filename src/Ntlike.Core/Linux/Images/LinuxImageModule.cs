namespace Ntlike.Core.Linux.Images;

/// <summary>Systèmes de l'image à modifier et à garder (<c>linux.image</c>).</summary>
public sealed class LinuxImageModule : LinuxModule
{
    public override string Section => "image";
}
