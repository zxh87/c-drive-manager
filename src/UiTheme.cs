using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace DiskDesk {
    public sealed class ProgressCornerRadius : IMultiValueConverter {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) {
            if (!(values[0] is double) || !(values[1] is double)) return new CornerRadius();
            return new CornerRadius(Math.Min((double)values[0], (double)values[1]) / 2);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) {
            throw new NotSupportedException();
        }
    }

    public sealed class CapacityDisplay : IValueConverter {
        const double AmberStart = 80;
        const double BerryStart = 90;
        static readonly Color Blue = Color.FromRgb(44, 105, 220);
        static readonly LinearGradientBrush Amber = Gradient(Color.FromRgb(228, 105, 13), Color.FromRgb(247, 174, 34));
        static readonly LinearGradientBrush Berry = Gradient(Color.FromRgb(185, 39, 81), Color.FromRgb(242, 83, 100));
        static readonly Brush BlueText = Solid(28, 103, 141);
        static readonly Brush AmberText = Solid(167, 80, 20);
        static readonly Brush BerryText = Solid(164, 41, 74);
        static readonly Brush BlueTint = Solid(229, 244, 251);
        static readonly Brush AmberTint = Solid(255, 242, 226);
        static readonly Brush BerryTint = Solid(252, 233, 239);

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
            if (!(value is double)) return DependencyProperty.UnsetValue;
            double percent = (double)value;
            bool berry = percent >= BerryStart;
            bool amber = percent >= AmberStart;
            switch (parameter as string) {
                case "Text":
                    return berry ? BerryText : amber ? AmberText : BlueText;
                case "Tint":
                    return berry ? BerryTint : amber ? AmberTint : BlueTint;
                case "Percentage":
                    // Keep a value just below a threshold from displaying the next band.
                    return (Math.Truncate(percent * 10) / 10).ToString("0.#", culture) + "%";
            }

            if (berry) return Berry;
            if (amber) return Amber;

            double cyan = Math.Max(0, Math.Min(1, (percent - 20) / 60));
            var end = Color.FromRgb(
                (byte)Math.Round(60 - 48 * cyan),
                (byte)Math.Round(144 + 25 * cyan),
                (byte)Math.Round(237 - 35 * cyan));
            return Gradient(Blue, end);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
            throw new NotSupportedException();
        }

        static LinearGradientBrush Gradient(Color start, Color end) {
            var brush = new LinearGradientBrush(start, end, new Point(0, .5), new Point(1, .5));
            brush.Freeze();
            return brush;
        }

        static SolidColorBrush Solid(byte red, byte green, byte blue) {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }
    }

    public sealed class ThemeResources : ResourceDictionary {
        public ThemeResources() {
            using (var stream = typeof(ThemeResources).Assembly.GetManifestResourceStream("Theme.xaml"))
                MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
        }
    }

    internal static class UiTheme {
        internal static Window ReadWindow(string resource) {
            using (var stream = typeof(UiTheme).Assembly.GetManifestResourceStream(resource))
                return (Window)XamlReader.Load(stream);
        }

        internal static void WireChrome(Window window) {
            ((Button)window.FindName("CloseWindow")).Click += delegate { window.Close(); };
            var minimize = (Button)window.FindName("MinimizeWindow");
            if (minimize == null) return;

            var maximize = (Button)window.FindName("MaximizeWindow");
            var icon = (System.Windows.Shapes.Path)window.FindName("MaximizeIcon");
            minimize.Click += delegate { SystemCommands.MinimizeWindow(window); };
            maximize.Click += delegate {
                if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
                else SystemCommands.MaximizeWindow(window);
            };
            window.StateChanged += delegate {
                bool maximized = window.WindowState == WindowState.Maximized;
                string name = maximized ? "向下还原" : "最大化";
                maximize.ToolTip = name;
                AutomationProperties.SetName(maximize, name);
                icon.Data = (Geometry)window.FindResource(maximized ? "RestoreGlyph" : "MaximizeGlyph");
            };
        }

        internal static void InitializeMain(Window window) {
            WireChrome(window);
            var workArea = SystemParameters.WorkArea;
            window.Width = Math.Max(window.MinWidth, Math.Min(window.Width, workArea.Width));
            window.Height = Math.Max(window.MinHeight, Math.Min(window.Height, workArea.Height));
            AdaptMain(window, window.Width, window.Height);
            window.SizeChanged += (sender, e) => AdaptMain(window, e.NewSize.Width, e.NewSize.Height);
        }

        internal static void AdaptMain(Window window, double width, double height) {
            bool compact = height < 665;
            bool narrow = width < 1050;
            double inset = narrow ? 18 : 32;
            ((FrameworkElement)window.FindName("WorkspaceBody")).Margin = new Thickness(inset, compact ? 10 : 24, inset, compact ? 9 : 22);
            ((FrameworkElement)window.FindName("PageHeading")).Margin = new Thickness(0, 0, 0, compact ? 10 : 24);
            ((TextBlock)window.FindName("Heading")).FontSize = compact ? 23 : 32;
            ((ComboBox)window.FindName("RankMode")).Width = narrow ? 165 : 197;
            ((Button)window.FindName("Refresh")).MinWidth = narrow ? 75 : 96;
            var capacity = (Border)window.FindName("CapacityCard");
            capacity.Padding = compact ? new Thickness(16, 8, 16, 7) : new Thickness(20, 18, 20, 19);
            capacity.Margin = new Thickness(0, 0, 0, compact ? 9 : 19);
            ((ProgressBar)window.FindName("DriveBar")).Margin = compact ? new Thickness(0, 7, 0, 5) : new Thickness(0, 17, 0, 11);
        }

        internal static bool? ShowModal(Window owner, Window dialog) {
            dialog.Owner = owner;
            var workArea = SystemParameters.WorkArea;
            dialog.Width = Math.Max(dialog.MinWidth, Math.Min(dialog.Width, workArea.Width));
            dialog.Height = Math.Max(dialog.MinHeight, Math.Min(dialog.Height, workArea.Height));
            var shade = (FrameworkElement)owner.FindName("ModalShade");
            if (shade != null) shade.Visibility = Visibility.Visible;
            try { return dialog.ShowDialog(); }
            finally { if (shade != null) shade.Visibility = Visibility.Collapsed; }
        }
    }
}
