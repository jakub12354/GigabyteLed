using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace GigabyteLed.Configurator
{
    /// Prosty próbnik koloru HSV z podglądem na żywo (zdarzenie ColorChanged).
    sealed class ColorPickerWindow : Window
    {
        const double SvW = 260, SvH = 190;

        double hue, sat, val;
        bool updating;
        readonly Rectangle hueLayer;
        readonly Ellipse svMarker;
        readonly Border hueMarker;
        readonly Border swatch;
        readonly TextBox hex;
        readonly Canvas svCanvas, hueCanvas;

        public Color SelectedColor { get; private set; }
        public event Action<Color> ColorChanged;

        static readonly (string label, string hex)[] Presets =
        {
            ("Biały", "#FFFFFF"), ("Ciepły biały", "#FFE6C8"), ("Bardzo ciepły biały", "#FFD8A0"), ("Czerwony", "#FF0000"),
            ("Pomarańczowy AORUS", "#FF5A00"), ("Żółty", "#FFD000"), ("Zielony", "#00FF40"), ("Turkus", "#00E0FF"),
            ("Niebieski", "#0040FF"), ("Fioletowy", "#8000FF"), ("Różowy", "#FF2090"),
        };

        public ColorPickerWindow(Color initial, string title)
        {
            Title = "Wybór koloru – " + title;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = Ui.Res("WindowBg");
            Foreground = Ui.Res("Text");
            UseLayoutRounding = true;
            SourceInitialized += (_, _) => Ui.UseDarkTitleBar(this);

            var root = new StackPanel { Margin = new Thickness(20) };
            Content = root;

            var top = new StackPanel { Orientation = Orientation.Horizontal };
            root.Children.Add(top);

            // --- pole nasycenie / jasność
            svCanvas = new Canvas { Width = SvW, Height = SvH, ClipToBounds = true, Cursor = Cursors.Cross };
            hueLayer = new Rectangle { Width = SvW, Height = SvH };
            svCanvas.Children.Add(hueLayer);
            svCanvas.Children.Add(new Rectangle { Width = SvW, Height = SvH, Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) });
            svCanvas.Children.Add(new Rectangle { Width = SvW, Height = SvH, Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
            svMarker = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
            svCanvas.Children.Add(svMarker);
            svCanvas.MouseLeftButtonDown += (_, e) => { svCanvas.CaptureMouse(); PickSv(e.GetPosition(svCanvas)); };
            svCanvas.MouseMove += (_, e) => { if (svCanvas.IsMouseCaptured) PickSv(e.GetPosition(svCanvas)); };
            svCanvas.MouseLeftButtonUp += (_, _) => svCanvas.ReleaseMouseCapture();
            top.Children.Add(new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = svCanvas });

            // --- pasek odcienia
            hueCanvas = new Canvas { Width = 22, Height = SvH, Margin = new Thickness(14, 0, 0, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var hueGrad = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            for (int i = 0; i <= 6; i++) hueGrad.GradientStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
            hueCanvas.Children.Add(new Rectangle { Width = 22, Height = SvH, Fill = hueGrad, RadiusX = 4, RadiusY = 4 });
            hueMarker = new Border { Width = 28, Height = 6, BorderBrush = Brushes.White, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(3), IsHitTestVisible = false };
            hueCanvas.Children.Add(hueMarker);
            hueCanvas.MouseLeftButtonDown += (_, e) => { hueCanvas.CaptureMouse(); PickHue(e.GetPosition(hueCanvas).Y); };
            hueCanvas.MouseMove += (_, e) => { if (hueCanvas.IsMouseCaptured) PickHue(e.GetPosition(hueCanvas).Y); };
            hueCanvas.MouseLeftButtonUp += (_, _) => hueCanvas.ReleaseMouseCapture();
            top.Children.Add(hueCanvas);

            // --- podgląd + HEX
            var side = new StackPanel { Margin = new Thickness(18, 0, 0, 0), Width = 120 };
            swatch = new Border { Height = 70, CornerRadius = new CornerRadius(8), BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(1) };
            side.Children.Add(swatch);
            side.Children.Add(Ui.Label("HEX"));
            hex = new TextBox { FontSize = 14 };
            hex.TextChanged += (_, _) => OnHexTyped();
            side.Children.Add(hex);
            top.Children.Add(side);

            // --- gotowe kolory
            root.Children.Add(Ui.Label("GOTOWE"));
            var presets = new WrapPanel { MaxWidth = SvW + 36 + 138 };
            foreach (var p in Presets)
            {
                var c = (Color)ColorConverter.ConvertFromString(p.hex);
                var b = new Button
                {
                    Width = 30, Height = 30, Margin = new Thickness(0, 0, 8, 8), ToolTip = p.label + "  " + p.hex, Cursor = Cursors.Hand,
                    Template = SwatchTemplate(), Background = new SolidColorBrush(c),
                };
                System.Windows.Automation.AutomationProperties.SetName(b, p.label);
                b.Click += (_, _) => SetColor(c, true);
                presets.Children.Add(b);
            }
            root.Children.Add(presets);
            root.Children.Add(new TextBlock
            {
                Text = "Wskazówka: jeśli biały wydaje się niebieskawy, wybierz „Ciepły biały”.",
                Foreground = Ui.Res("TextDim"), FontSize = 11, Margin = new Thickness(0, 4, 0, 0),
            });

            // --- przyciski
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var cancel = new Button { Content = "Anuluj", Style = (Style)Application.Current.Resources["Btn"], IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
            var ok = new Button { Content = "OK", Style = (Style)Application.Current.Resources["BtnPrimary"], IsDefault = true, MinWidth = 80 };
            ok.Click += (_, _) => DialogResult = true;
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            SetColor(initial, false);
        }

        static ControlTemplate SwatchTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            var e = new FrameworkElementFactory(typeof(Ellipse));
            e.SetValue(Shape.StrokeProperty, new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)));
            e.SetValue(Shape.StrokeThicknessProperty, 1.0);
            e.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            t.VisualTree = e;
            return t;
        }

        void PickSv(Point p)
        {
            sat = Math.Clamp(p.X / SvW, 0, 1);
            val = 1 - Math.Clamp(p.Y / SvH, 0, 1);
            Update(true, true);
        }

        void PickHue(double y)
        {
            hue = Math.Clamp(y / SvH, 0, 1) * 359.9;
            Update(true, true);
        }

        void OnHexTyped()
        {
            if (updating) return;
            string s = hex.Text.Trim().TrimStart('#');
            if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return;
            SetColor(Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v), true, updateHex: false);
        }

        void SetColor(Color c, bool notify, bool updateHex = true)
        {
            ToHsv(c, out double h, out sat, out val);
            if (sat > 0 && val > 0) hue = h; // szarości: zachowaj poprzedni odcień
            Update(notify, updateHex, c);
        }

        void Update(bool notify, bool updateHex, Color? exact = null)
        {
            Color c = exact ?? FromHsv(hue, sat, val);
            SelectedColor = c;
            hueLayer.Fill = new SolidColorBrush(FromHsv(hue, 1, 1));
            Canvas.SetLeft(svMarker, sat * SvW - 7);
            Canvas.SetTop(svMarker, (1 - val) * SvH - 7);
            svMarker.Stroke = val > 0.5 && sat < 0.4 ? Brushes.Black : Brushes.White;
            Canvas.SetLeft(hueMarker, -3);
            Canvas.SetTop(hueMarker, hue / 360 * SvH - 3);
            swatch.Background = new SolidColorBrush(c);
            if (updateHex)
            {
                updating = true;
                hex.Text = string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
                updating = false;
            }
            if (notify) ColorChanged?.Invoke(c);
        }

        static Color FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            (double r, double g, double b) = h switch
            {
                < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
                < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
            };
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        static void ToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
            s = max == 0 ? 0 : d / max;
            v = max;
        }
    }
}
