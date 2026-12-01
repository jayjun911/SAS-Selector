using System.Globalization;

namespace SasSelector.Mobile.Converters;

public sealed class EqualIntToColorConverter : IValueConverter
{
    private static readonly Color ActiveColor = Color.FromArgb("#2589FF");
    private static readonly Color InactiveColor = Color.FromArgb("#162231");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int current && parameter is string paramStr && int.TryParse(paramStr, out int target))
            return current == target ? ActiveColor : InactiveColor;

        return InactiveColor;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class EqualEnumToColorConverter : IValueConverter
{
    private static readonly Color ActiveColor = Color.FromArgb("#2589FF");
    private static readonly Color InactiveColor = Color.FromArgb("#162231");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not null && parameter is string targetName &&
            string.Equals(value.ToString(), targetName, StringComparison.OrdinalIgnoreCase))
        {
            return ActiveColor;
        }

        return InactiveColor;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToStatusColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Color.FromArgb("#22C55E") : Color.FromArgb("#EF4444");

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToPowerColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Color.FromArgb("#22C55E") : Color.FromArgb("#64748B");

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
