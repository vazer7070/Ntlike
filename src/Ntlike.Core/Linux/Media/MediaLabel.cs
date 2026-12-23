using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Nom du volume, que les menus de Fedora, de Red Hat, d'openSUSE et d'Arch emploient pour retrouver le support.</summary>
internal static class MediaLabel
{
    /// <summary>Nom du volume de l'image refaite. GRUB et udev n'écrivent pas de la même façon les espaces et les signes : ils deviennent « - ».</summary>
    public static string Of(LinuxImageInfo image, LinuxOptions options) =>
        options.Output.Iso.Label?.Trim() is { Length: > 0 } label ? Clean(label) : image.Label ?? string.Empty;

    /// <summary>Écriture du nom par udev, dans un paramètre du noyau (<c>LABEL=</c>).</summary>
    public static string Escape(string label) => string.Concat(label.Select(c => char.IsAsciiLetterOrDigit(c) || "#+-.:=@_".Contains(c, StringComparison.Ordinal) ? c.ToString() : $"\\x{(int)c:x2}"));

    internal static string Clean(string label) => string.Concat(label.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-'));
}
