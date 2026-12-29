using Avalonia.Data.Converters;
using System.Globalization;

namespace TexturePlugin.Helpers;

public sealed class OptionLabel : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() switch
        {
            "Point" => "点采样", "Bilinear" => "双线性", "Trilinear" => "三线性",
            "Repeat" => "重复", "Mirror" => "镜像", "MirrorOnce" => "单次镜像", "Clamp" => "钳制",
            "Gamma" => "伽马", "Linear" => "线性", _ => value
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
