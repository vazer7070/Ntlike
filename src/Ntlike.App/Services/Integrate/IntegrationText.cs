using Ntlike.Core.Imaging;

namespace Ntlike.App.Services.Integrate;

/// <summary>Mises en forme communes aux pages « Intégrer ».</summary>
internal static class IntegrationText
{
    /// <summary>« 1 paquet », « 3 paquets ».</summary>
    public static string Count(int count, string singular, string? plural = null) =>
        $"{count} {(count > 1 ? plural ?? singular + "s" : singular)}";

    public static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>Libellé d'architecture (x64, ARM64…), ou null si elle est inconnue.</summary>
    public static string? Architecture(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Amd64 => "x64",
        ImageArchitecture.Arm64 => "ARM64",
        _ => null,
    };

    /// <summary>Liste tronquée : « a, b … et 3 autres ».</summary>
    public static string Join(IReadOnlyList<string> items, int max = 5)
    {
        if (items.Count <= max)
        {
            return string.Join(", ", items);
        }

        var rest = items.Count - max;
        return string.Join(", ", items.Take(max)) + $" … et {rest} autre{(rest > 1 ? "s" : string.Empty)}";
    }
}
