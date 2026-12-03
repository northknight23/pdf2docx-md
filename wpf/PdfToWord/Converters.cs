using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PdfToWord;

/// <summary>RadioButton ↔ giá trị chuỗi: IsChecked="{Binding Engine, Converter={StaticResource Eq}, ConverterParameter=reflow}"</summary>
public class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) =>
        Equals(value?.ToString(), parameter?.ToString());

    public object ConvertBack(object? value, Type t, object? parameter, CultureInfo c) =>
        value is true ? parameter! : Binding.DoNothing;
}

/// <summary>true/khác null/khác rỗng → Visible. ConverterParameter=not để đảo.</summary>
public class VisibleConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c)
    {
        var on = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            _ => true,
        };
        if (parameter as string == "not") on = !on;
        return on ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type t, object? parameter, CultureInfo c) => throw new NotSupportedException();
}

public class NotConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => value is not true;
    public object ConvertBack(object? value, Type t, object? parameter, CultureInfo c) => value is not true;
}
