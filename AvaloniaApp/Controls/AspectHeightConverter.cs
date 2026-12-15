using System.Globalization;
using Avalonia.Data.Converters;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>Turns a width into the height that keeps a fixed aspect ratio (e.g. 4:3 course images).</summary>
public sealed class AspectHeightConverter(double widthToHeight) : IValueConverter
{
    public static readonly AspectHeightConverter FourThree = new(3.0 / 4.0);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double width && width > 0 ? Math.Round(width * widthToHeight) : double.NaN;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
