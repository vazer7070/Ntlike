using Ntlike.App.Services.Conversion;
using Ntlike.Core.Conversion;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Vraies petites images des tests, lues sous des chemins Windows.</summary>
internal static class ConversionFiles
{
    /// <summary><c>D:\Images\install.wim</c>, <c>.esd</c> ou <c>.swm</c> : Famille, Professionnel et Entreprise.</summary>
    public static ConversionSourceRead Read { get; } = path =>
    {
        var name = path[(path.LastIndexOf('\\') + 1)..];
        var file = Path.Combine(AppContext.BaseDirectory, "TestData", "Conversion", Path.GetExtension(name) is ".swm" ? "swm" : string.Empty, "install" + Path.GetExtension(name));
        return !name.StartsWith("absent", StringComparison.Ordinal) && File.Exists(file)
            ? ConversionSourceReader.Read(file) with { Path = path }
            : throw new ConversionSourceException($"Image illisible : {path}");
    };
}
