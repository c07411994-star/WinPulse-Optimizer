using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace WinPulseOptimizer.Converters;

public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            var key = hex.Trim();
            if (BrushCache.TryGetValue(key, out var cached))
                return cached;

            try
            {
                if (ColorConverter.ConvertFromString(key) is Color color)
                {
                    var brush = new SolidColorBrush(color);
                    brush.Freeze();
                    return BrushCache.GetOrAdd(key, brush);
                }
            }
            catch
            {
                // fallback
            }
        }
        return Brushes.SlateGray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
