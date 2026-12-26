using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace Fanzi.FanControl.Converters;

/// <summary>v15.3.0: booleans to a small chevron glyph for collapsible dropdown headers (true = expanded "▾", false = closed "▸").</summary>
public sealed class ChevronConverter : IValueConverter
{
    public static readonly ChevronConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? "▾" : "▸";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
