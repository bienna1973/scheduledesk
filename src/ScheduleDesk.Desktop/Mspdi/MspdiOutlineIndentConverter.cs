using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ScheduleDesk.Desktop.Mspdi;

public sealed class MspdiOutlineIndentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        int level = int.TryParse(value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, 0, 24) : 0;
        return new Thickness(level * 16, 0, 0, 0);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
