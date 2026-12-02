using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace Medialux.Core;

/// <summary>Album-art file path (written by XIME's MetadataService) → decoded bitmap, cached per path. Null when there is no art.</summary>
public sealed class AlbumArtConverter : IValueConverter
{
    public static readonly AlbumArtConverter Instance = new();
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path)) return null;
        return Cache.GetOrAdd(path, p =>
        {
            try
            {
                if (!File.Exists(p)) return null;
                using var stream = File.OpenRead(p);
                return Bitmap.DecodeToWidth(stream, 256);
            }
            catch { return null; }
        });
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
