using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace TerracottaClient
{
    public sealed class PageVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string page = value as string ?? "";
            string target = parameter as string ?? "";
            bool visible = string.Equals(page, target, StringComparison.OrdinalIgnoreCase);
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    public sealed class BoolVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool b = value is bool && (bool)value;
            bool invert = string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
            if (invert) b = !b;
            return b ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    public sealed class StringVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string s = value as string;
            bool has = !string.IsNullOrWhiteSpace(s);
            bool invert = string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
            if (invert) has = !has;
            return has ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    /// <summary>把主题中的画刷键名解析为实际画刷（支持运行时主题切换）。</summary>
    public sealed class BrushKeyConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value as string;
            if (string.IsNullOrEmpty(key)) key = parameter as string;
            var app = Application.Current;
            if (app != null && !string.IsNullOrEmpty(key))
            {
                object res = app.TryFindResource(key);
                var brush = res as Brush;
                if (brush != null) return brush;
            }
            return Brushes.Gray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    /// <summary>把主题键名解析为「柔和背景」画刷（用于徽标底色）。</summary>
    public sealed class SoftBrushKeyConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value as string;
            if (string.IsNullOrEmpty(key)) key = parameter as string;
            var app = Application.Current;
            if (app != null && !string.IsNullOrEmpty(key))
            {
                var soft = app.TryFindResource(key + "Soft") as Brush;
                if (soft != null) return soft;

                var solid = app.TryFindResource(key) as SolidColorBrush;
                if (solid != null)
                {
                    var clone = new SolidColorBrush(solid.Color) { Opacity = 0.16 };
                    clone.Freeze();
                    return clone;
                }
            }
            return Brushes.Transparent;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    public sealed class EqualityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string a = value as string ?? "";
            string b = parameter as string ?? "";
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool && (bool)value) return parameter as string;
            return Binding.DoNothing;
        }
    }

    /// <summary>把资源键名解析为任意资源（几何图形、画刷等）。</summary>
    public sealed class ResourceKeyConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value as string ?? parameter as string;
            var app = Application.Current;
            if (app != null && !string.IsNullOrEmpty(key))
            {
                object res = app.TryFindResource(key);
                if (res != null) return res;
            }
            return null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    public sealed class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return !(value is bool && (bool)value);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return !(value is bool && (bool)value);
        }
    }
}
