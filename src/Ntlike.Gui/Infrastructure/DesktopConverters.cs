using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Contenu d'un fichier image → miniature (<c>ConverterParameter</c> : largeur en pixels), ou null s'il est illisible.</summary>
[ValueConversion(typeof(byte[]), typeof(BitmapSource))]
public sealed class ThumbnailConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } content)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(content, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = System.Convert.ToInt32(parameter ?? 480, CultureInfo.InvariantCulture);
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fichier endommagé ou d'un autre format : pas de miniature.
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
