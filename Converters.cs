using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TodoApp;

/// <summary>层级 → 子任务树行缩进（根任务为 0，子任务紧凑左缩进）</summary>
public class LevelIndentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (!TryToInt(value, out var level) || level <= 0)
            return new Thickness(0);
        var left = level <= 3 ? 12 + 2 * level : 8;
        return new Thickness(left, 2, 0, 0);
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

/// <summary>层级 → 字号/布局缩放（Fluent 去套娃树恒为 1.0，保持全层级清晰易读）</summary>
public class LevelScaleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => 1.0;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>层级 &gt; 0 → true（供 TodoCard 切换根卡片 / 扁平子任务树行样式）</summary>
public class IsSubtaskConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        LevelIndentConverter.TryToInt(value, out var level) && level > 0;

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
