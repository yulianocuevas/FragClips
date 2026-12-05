using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace FragClips.App;

/// <summary>
/// Decodes local thumbnail images with CacheOption.OnLoad, DecodePixelWidth=320, Freeze(),
/// and a bounded LRU cache so 1000-clip libraries never leak file handles or VRAM.
/// </summary>
internal sealed class ThumbnailImageConverter : IValueConverter
{
    private const int MaxCacheEntries = 256;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Image)>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, BitmapImage Image)> Order = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path)) return null;
        lock (Gate)
        {
            if (Cache.TryGetValue(path, out var existing))
            {
                Order.Remove(existing);
                Order.AddFirst(existing);
                return existing.Value.Image;
            }
        }
        if (!File.Exists(path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = 320;
            bitmap.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();

            lock (Gate)
            {
                if (!Cache.ContainsKey(path))
                {
                    var node = Order.AddFirst((path, bitmap));
                    Cache[path] = node;
                    while (Order.Count > MaxCacheEntries && Order.Last is { } oldest)
                    {
                        Cache.Remove(oldest.Value.Key);
                        Order.RemoveLast();
                    }
                }
            }
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

internal sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is not null;
        if (Invert) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
