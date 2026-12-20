using System;
using System.Globalization;
using System.Windows.Data;

namespace UnFreezer.Core;

/// <summary>Binds an enum property to a RadioButton: ConverterParameter is the enum member name.</summary>
public sealed class EnumEqConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value?.ToString() == parameter?.ToString();

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Enum.Parse(targetType, parameter.ToString()!) : Binding.DoNothing;
}
