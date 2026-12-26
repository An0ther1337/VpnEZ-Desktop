using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VpnEZ.Converters;

public class FlagImageConverter : IValueConverter
{
    private static readonly Dictionary<string, ImageSource?> Cache = new();

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        GetFlag(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public static ImageSource? GetFlag(string? countryCode)
    {
        var name = string.IsNullOrWhiteSpace(countryCode)
            ? "planet"
            : countryCode.Trim().ToLowerInvariant();

        if (Cache.TryGetValue(name, out var cached))
            return cached;

        var image = Load(name) ?? Load("planet");
        Cache[name] = image;
        return image;
    }

    private static ImageSource? Load(string name)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/VpnEZ;component/Assets/Flags/{name}.png", UriKind.Absolute);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {

            return null;
        }
    }
}
