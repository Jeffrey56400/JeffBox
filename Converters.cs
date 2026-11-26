using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TodoApp;

/// <summary>层级 → 卡片缩进（子级层层右移）</summary>
public class LevelIndentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (!TryToInt(value, out var level) || level <= 0)
            return new Thickness(0);
        var left = 6 + 12 * Math.Min(level, 3);
        return new Thickness(left, 0, 0, 8);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    internal static bool TryToInt(object? value, out int result)
    {
        if (value == null || value == DependencyProperty.UnsetValue)
        {
            result = 0;
            return false;
        }
        if (value is int i)
        {
            result = i;
            return true;
        }
        if (value is IConvertible)
        {
            try
            {
                result = System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                // 忽略不可转换值
            }
        }
        result = 0;
        return false;
    }
}

/// <summary>层级 → 卡片缩放（越深略小，3 层封底）</summary>
public class LevelScaleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (!LevelIndentConverter.TryToInt(value, out var level))
            return 1.0;
        return 1.0 - 0.05 * Math.Min(level, 3);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>null / UnsetValue → Collapsed（悬停弹窗无图时折叠白色衬底）</summary>
public class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value == null || value == DependencyProperty.UnsetValue
            ? Visibility.Collapsed
            : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
