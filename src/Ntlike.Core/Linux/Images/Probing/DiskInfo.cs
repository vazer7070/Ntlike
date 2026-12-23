using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Images.Probing;

/// <summary>Contenu de <c>.disk/info</c> : <c>Ubuntu-Server 26.04.1 LTS "Resolute Raccoon" - Release amd64 (20260826)</c>.</summary>
internal sealed partial record DiskInfo(string? Name, string? Version, string? Codename, string? Architecture, string? Date, string? Distribution, string? Edition)
{
    public static DiskInfo Parse(string? text)
    {
        text = (text ?? string.Empty).Trim().Split('\n')[0].Trim();
        if (text.Length == 0)
        {
            return new DiskInfo(null, null, null, null, null, null, null);
        }

        var quote = text.IndexOf('"');
        var end = quote >= 0 ? text.IndexOf('"', quote + 1) : -1;
        var dash = text.IndexOf(" - ", StringComparison.Ordinal);
        var title = (quote > 0 ? text[..quote] : dash > 0 ? text[..dash] : text).Trim();
        var rest = end > 0 ? text[(end + 1)..] : dash > 0 ? text[dash..] : string.Empty;

        // Le premier nombre est la version : le nom peut avoir plusieurs mots, ou des tirets à la place des espaces.
        var number = VersionNumber().Match(title);
        var product = (number.Success ? title[..number.Index] : title).Trim();
        product = product.StartsWith("Official ", StringComparison.Ordinal) ? product[9..] : product;
        var isDebian = product.Contains("GNU/Linux", StringComparison.Ordinal);
        product = product.Replace("GNU/Linux Live", "GNU/Linux", StringComparison.Ordinal).Replace("Pop_OS", "Pop!_OS", StringComparison.Ordinal).Replace('-', ' ');
        var lower = product.ToLowerInvariant();
        return new DiskInfo(
            // Une image live de Debian ajoute son bureau et sa date.
            (product + " " + (number.Success ? isDebian ? number.Value : title[number.Index..] : string.Empty)).Trim(),
            number.Success ? number.Value : null,
            end > quote + 1 && quote >= 0 ? text[(quote + 1)..end].Split(' ')[0].ToLowerInvariant() : null,
            Architectures().Match(rest) is { Success: true } architecture ? architecture.Value : null,
            Dates().Match(rest.Length > 0 ? rest : title) is { Success: true } date ? date.Value.Replace("-", string.Empty, StringComparison.Ordinal) : null,
            lower switch
            {
                _ when lower.StartsWith("debian", StringComparison.Ordinal) => "debian",
                _ when lower.StartsWith("kali", StringComparison.Ordinal) => "kali",
                _ when lower.StartsWith("linux mint", StringComparison.Ordinal) || lower.StartsWith("lmde", StringComparison.Ordinal) => "linuxmint",
                _ when lower.StartsWith("pop", StringComparison.Ordinal) => "pop",
                _ when lower.StartsWith("elementary", StringComparison.Ordinal) => "elementary",
                _ when lower.StartsWith("zorin", StringComparison.Ordinal) => "zorin",
                _ when lower.Contains("buntu", StringComparison.Ordinal) => "ubuntu",
                _ => null,
            },
            EditionOf(lower, isDebian ? rest : string.Empty));
    }

    /// <summary>Complète une image avec ce que dit le support.</summary>
    public LinuxImageInfo Apply(LinuxImageInfo image) => image with
    {
        Name = Name, Version = Version, Codename = Codename, Architecture = Architecture, Date = Date, Distribution = Distribution, Edition = Edition,
    };

    private static string? EditionOf(string product, string rest) =>
        product.Contains("server", StringComparison.Ordinal) ? "server"
        : product.Contains("minimal", StringComparison.Ordinal) ? "minimal"
        : rest.Contains("NETINST", StringComparison.OrdinalIgnoreCase) ? "netinst"
        : rest.Contains("Live", StringComparison.Ordinal) ? "live"
        : rest.Contains("DVD", StringComparison.Ordinal) ? "dvd"
        : rest.Contains("BD ", StringComparison.Ordinal) ? "bluray"
        : rest.Contains("CD ", StringComparison.Ordinal) ? "cd"
        : null;

    [GeneratedRegex(@"\d[\w.]*", RegexOptions.CultureInvariant)]
    private static partial Regex VersionNumber();

    [GeneratedRegex(@"\b(amd64|arm64|i386|armhf|armel|ppc64el|s390x|riscv64)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Architectures();

    [GeneratedRegex(@"\b20\d{6}\b|\b20\d\d-\d\d-\d\d(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Dates();
}
