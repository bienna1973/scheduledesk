using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ScheduleDesk.Desktop;

/// <summary>Provides compact native WPF vector marks for the five fixed workspaces.</summary>
public sealed class WorkspaceIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value as string;
        var geometry = key switch
        {
            "dashboard" => Geometry.Parse("M2,2 H10 V10 H2 Z M14,2 H22 V7 H14 Z M14,11 H22 V22 H14 Z M2,14 H10 V22 H2 Z"),
            "schedule" => Geometry.Parse("M2,2 H8 V8 H2 Z M11,3 H22 M11,7 H19 M2,11 H8 V17 H2 Z M11,12 H22 M11,16 H19 M2,20 H8 V26 H2 Z M11,21 H22"),
            "lookahead" => Geometry.Parse("M3,5 H21 V22 H3 Z M3,10 H21 M8,2 V7 M16,2 V7 M7,14 H10 V17 H7 Z M14,14 H17 V17 H14 Z"),
            "forecast" => Geometry.Parse("M3,3 V22 H22 M5,17 L10,12 L14,15 L21,7 M17,7 H21 V11"),
            "field" => CameraGeometry(),
            _ => Geometry.Empty
        };
        if (geometry.CanFreeze) geometry.Freeze();
        return geometry;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    private static Geometry CameraGeometry()
    {
        var group = new GeometryGroup();
        group.Children.Add(Geometry.Parse("M2,7 H8 L10,4 H16 L18,7 H22 V22 H2 Z"));
        group.Children.Add(new EllipseGeometry(new System.Windows.Point(12, 14), 3.5, 3.5));
        return group;
    }
}
