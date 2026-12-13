using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace WinPulseOptimizer.Converters;

public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly BrushConverter Converter = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                if (Converter.ConvertFromString(hex) is SolidColorBrush brush)
                    return brush;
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
