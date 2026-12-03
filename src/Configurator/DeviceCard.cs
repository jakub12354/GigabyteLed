using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GigabyteLed.Configurator
{
    /// Karta ustawień jednego urządzenia (klawiatura albo lightbar), budowana w kodzie.
    sealed class DeviceCard : Border
    {
        readonly bool keyboard;
        readonly string group = Guid.NewGuid().ToString("N");
        readonly Action changed;
        ZoneConfig cfg;
        bool syncing;
        readonly StackPanel rootPanel;
        // synchronizacja: lightbar podąża za klawiaturą (followKeyboard), klawiatura ma wymuszony kierunek
        bool synced, isFollower;
        ZoneConfig leader;

        readonly CheckBox enabledSwitch;
        readonly TextBlock statusText;
        readonly Grid preview;
        readonly Border[] previewZones;
        readonly TextBlock previewCaption;
        readonly StackPanel body;
        readonly Dictionary<string, RadioButton> effectChips = new();
        readonly Dictionary<int, RadioButton> swatches = new();
        readonly Dictionary<int, RadioButton> directionChips = new();
        readonly StackPanel colorSection, zoneSection, speedSection, directionSection, brightnessSection;
        readonly Slider brightness, speed;
        readonly TextBlock brightnessValue, speedValue;
        readonly Button[] zoneButtons;

        public DeviceCard(string title, string subtitle, bool keyboard, Action changed)
        {
            this.keyboard = keyboard;
            this.changed = changed;

            Background = Ui.Res("CardBg");
            BorderBrush = Ui.Res("CardBorder");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(12);
            Padding = new Thickness(22, 18, 22, 20);

            var root = new StackPanel();
            rootPanel = root;
            Child = root;

            // --- nagłówek
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold });
            var sub = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            sub.Children.Add(new TextBlock { Text = subtitle, Foreground = Ui.Res("TextDim"), FontSize = 12 });
            statusText = new TextBlock { FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
            sub.Children.Add(statusText);
            titles.Children.Add(sub);
            header.Children.Add(titles);
            enabledSwitch = new CheckBox { Style = (Style)Application.Current.Resources["Switch"], Content = "Włączone", VerticalAlignment = VerticalAlignment.Center };
            enabledSwitch.Click += (_, _) => Edit(c => c.Enabled = enabledSwitch.IsChecked == true);
            Grid.SetColumn(enabledSwitch, 1);
            header.Children.Add(enabledSwitch);
            root.Children.Add(header);

            // --- podgląd
            preview = new Grid { Height = keyboard ? 64 : 30, Margin = new Thickness(0, 18, 0, 4) };
            int n = keyboard ? 3 : 1;
            previewZones = new Border[n];
            for (int i = 0; i < n; i++)
            {
                preview.ColumnDefinitions.Add(new ColumnDefinition());
                var z = new Border
                {
                    CornerRadius = new CornerRadius(keyboard ? 8 : 15),
                    Margin = new Thickness(i == 0 ? 0 : 4, 0, i == n - 1 ? 0 : 4, 0),
                    Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 22, Opacity = 0.75 },
                };
                Grid.SetColumn(z, i);
                previewZones[i] = z;
                preview.Children.Add(z);
            }
            root.Children.Add(preview);
            previewCaption = new TextBlock { Foreground = Ui.Res("TextDim"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            root.Children.Add(previewCaption);

            body = new StackPanel();
            root.Children.Add(body);

            // --- efekt
            body.Children.Add(Ui.Label("EFEKT"));
            var effects = new WrapPanel();
            foreach (string e in (keyboard ? Lists.KeyboardEffectNames : Lists.LightbarEffectNames).Where(e => e != "off"))
            {
                var chip = new RadioButton { Style = (Style)Application.Current.Resources["Chip"], GroupName = group + "e", Content = Ui.EffectLabels[e], ToolTip = Ui.EffectTips[e] };
                string name = e;
                chip.Checked += (_, _) => Edit(c => c.Effect = name);
                effectChips[e] = chip;
                effects.Children.Add(chip);
            }
            body.Children.Add(effects);

            // --- kolor z palety
            colorSection = new StackPanel();
            colorSection.Children.Add(Ui.Label("KOLOR"));
            var pal = new WrapPanel();
            foreach (var p in Ui.Palette)
            {
                var sw = new RadioButton
                {
                    Style = (Style)Application.Current.Resources["Swatch"], GroupName = group + "c",
                    Background = Ui.PaletteBrush(p.code), ToolTip = p.label,
                };
                System.Windows.Automation.AutomationProperties.SetName(sw, p.label);
                int code = p.code;
                sw.Checked += (_, _) => Edit(c => c.Color = code);
                swatches[code] = sw;
                pal.Children.Add(sw);
            }
            colorSection.Children.Add(pal);
            body.Children.Add(colorSection);

            // --- własne kolory RGB
            zoneSection = new StackPanel();
            zoneSection.Children.Add(Ui.Label(keyboard ? "KOLORY STREF  (kliknij, aby zmienić)" : "KOLOR  (kliknij, aby zmienić)"));
            var zones = new UniformGrid { Columns = keyboard ? 3 : 1 };
            string[] zoneNames = keyboard ? new[] { "Lewa", "Środek", "Prawa" } : new[] { "Lightbar" };
            zoneButtons = new Button[zoneNames.Length];
            for (int i = 0; i < zoneNames.Length; i++)
            {
                int idx = i;
                var b = new Button { Style = (Style)Application.Current.Resources["Btn"], Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(i == 0 ? 0 : 4, 0, i == zoneNames.Length - 1 ? 0 : 4, 0) };
                System.Windows.Automation.AutomationProperties.SetName(b, "Kolor: " + zoneNames[i]);
                b.Click += (_, _) => PickZoneColor(idx, zoneNames[idx]);
                zoneButtons[i] = b;
                zones.Children.Add(b);
            }
            zoneSection.Children.Add(zones);
            body.Children.Add(zoneSection);

            // --- jasność
            brightnessSection = SliderSection("JASNOŚĆ", 0, 100, 1, out brightness, out brightnessValue, v => Edit(c => c.Brightness = v));
            body.Children.Add(brightnessSection);

            // --- prędkość
            speedSection = SliderSection("PRĘDKOŚĆ", 0, 100, 10, out speed, out speedValue, v => Edit(c => c.Speed = v));
            body.Children.Add(speedSection);

            // --- kierunek
            directionSection = new StackPanel();
            directionSection.Children.Add(Ui.Label("KIERUNEK"));
            var dirs = new WrapPanel();
            foreach (var d in Ui.Directions)
            {
                var chip = new RadioButton { Style = (Style)Application.Current.Resources["Chip"], GroupName = group + "d", Content = d.label };
                int code = d.code;
                chip.Checked += (_, _) => Edit(c => c.Direction = code);
                directionChips[code] = chip;
                dirs.Children.Add(chip);
            }
            directionSection.Children.Add(dirs);
            body.Children.Add(directionSection);
        }

        StackPanel SliderSection(string label, int min, int max, int step, out Slider slider, out TextBlock value, Action<int> onChange)
        {
            var panel = new StackPanel();
            var head = new Grid();
            head.Children.Add(Ui.Label(label));
            var val = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8), FontSize = 12, Foreground = Ui.Res("TextDim") };
            head.Children.Add(val);
            panel.Children.Add(head);
            var s = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 10 };
            s.ValueChanged += (_, e) =>
            {
                val.Text = (int)e.NewValue + " %";
                onChange((int)e.NewValue);
            };
            panel.Children.Add(s);
            slider = s;
            value = val;
            return panel;
        }

        /// Podpina kartę do (nowego) obiektu konfiguracji i odświeża kontrolki.
        public void Bind(ZoneConfig config)
        {
            cfg = config;
            syncing = true;
            try
            {
                enabledSwitch.IsChecked = cfg.Enabled;
                foreach (var chip in effectChips) chip.Value.IsChecked = chip.Key == cfg.Effect;
                foreach (var sw in swatches) sw.Value.IsChecked = sw.Key == cfg.Color;
                foreach (var d in directionChips) d.Value.IsChecked = d.Key == cfg.Direction;
                brightness.Value = cfg.Brightness;
                brightnessValue.Text = cfg.Brightness + " %";
                speed.Value = cfg.Speed;
                speedValue.Text = cfg.Speed + " %";
            }
            finally { syncing = false; }
            Refresh();
        }

        public void SetDeviceStatus(bool found)
        {
            statusText.Text = found ? "" : "• nie znaleziono urządzenia";
            statusText.Foreground = Ui.Res("Bad");
        }

        void Edit(Action<ZoneConfig> apply)
        {
            if (syncing || cfg == null) return;
            apply(cfg);
            Refresh();
            changed();
        }

        void Refresh()
        {
            string e = cfg.Effect;
            bool custom = e == "custom";
            colorSection.Visibility = Ui.UsesColor(e) ? Visibility.Visible : Visibility.Collapsed;
            zoneSection.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            speedSection.Visibility = Ui.UsesSpeed(e) ? Visibility.Visible : Visibility.Collapsed;
            directionSection.Visibility = Ui.UsesDirection(e) && !synced ? Visibility.Visible : Visibility.Collapsed;
            bool editable = cfg.Enabled && !(synced && isFollower);
            body.IsEnabled = editable;
            body.Opacity = editable ? 1 : 0.4;

            for (int i = 0; i < zoneButtons.Length; i++)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Ui.ToColor(cfg.Zones[i])), BorderBrush = Brushes.White, BorderThickness = new Thickness(0.5), Margin = new Thickness(0, 0, 8, 0) });
                row.Children.Add(new TextBlock { Text = cfg.Zones[i].ToString(), FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center });
                zoneButtons[i].Content = row;
            }

            UpdatePreview();
        }

        /// Dodatkowa opcja pod nagłówkiem karty (np. przełącznik synchronizacji).
        public void AddOption(UIElement element) => rootPanel.Children.Insert(1, element);

        /// Włącza/wyłącza tryb synchronizacji. follower = ta karta tylko powtarza efekt lidera.
        public void SetSynced(bool on, bool follower, ZoneConfig leaderConfig)
        {
            synced = on;
            isFollower = follower;
            leader = leaderConfig;
            if (cfg != null) Refresh();
        }

        void UpdatePreview()
        {
            // lightbar w synchronizacji wygląda jak klawiatura
            ZoneConfig view = synced && isFollower && leader != null && cfg.Enabled ? leader : cfg;
            string e = view.Effect;
            double opacity = cfg.Enabled ? 0.25 + 0.75 * view.Brightness / 100.0 : 1;
            for (int i = 0; i < previewZones.Length; i++)
            {
                Brush fill;
                if (!cfg.Enabled) fill = new SolidColorBrush(Color.FromRgb(0x26, 0x27, 0x2B));
                else if (e == "custom") fill = new SolidColorBrush(Ui.ToColor(view.Zones[Math.Min(i, view.Zones.Length - 1)]));
                else if (!Ui.UsesColor(e)) fill = Ui.Rainbow();   // efekty wielokolorowe
                else fill = Ui.PaletteBrush(view.Color);

                // tęcza rozciągnięta na całą szerokość klawiatury: każda strefa pokazuje swój fragment
                if (fill is LinearGradientBrush lg && previewZones.Length > 1)
                {
                    var g = lg.Clone();
                    g.StartPoint = new Point(-i, 0.5);
                    g.EndPoint = new Point(previewZones.Length - i, 0.5);
                    fill = g;
                }

                previewZones[i].Background = fill;
                previewZones[i].Opacity = opacity;
                var glow = (DropShadowEffect)previewZones[i].Effect;
                glow.Opacity = cfg.Enabled ? 0.8 : 0;
                glow.Color = fill is SolidColorBrush sb ? sb.Color : Color.FromRgb(0xFF, 0x7A, 0x1A);
            }
            previewCaption.Text = !cfg.Enabled ? "wyłączone"
                : synced && isFollower ? "zsynchronizowany z klawiaturą – efekt, prędkość i jasność jak na klawiaturze"
                : synced ? "Fala zsynchronizowana z lightbarem"
                : Ui.EffectLabels.TryGetValue(e, out var label) ? label + (Ui.UsesSpeed(e) ? "  (animacja – podgląd uproszczony)" : "") : e;
        }

        void PickZoneColor(int index, string zoneName)
        {
            Rgb original = cfg.Zones[index];
            var picker = new ColorPickerWindow(Ui.ToColor(original), (keyboard ? "Strefa: " : "") + zoneName)
            {
                Owner = Window.GetWindow(this),
            };
            picker.ColorChanged += c => Edit(z => z.Zones[index] = Ui.ToRgb(c));
            if (picker.ShowDialog() != true)
                Edit(z => z.Zones[index] = original);
        }
    }
}
