using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GigabyteLed.Configurator
{
    /// Odczyty przekazywane przez proces w tle (GigabyteLed.status, linie "klucz=wartość").
    sealed class Readings
    {
        public bool DaemonRunning, Admin;
        public int? Cpu, Gpu, Fan1, Fan2, Cycles, ChargeLimit;
        public readonly List<(string name, int temp)> Ssd = new();

        public bool HasSensors => Cpu.HasValue;

        public static Readings Parse(string text, bool daemonRunning)
        {
            var r = new Readings { DaemonRunning = daemonRunning };
            if (string.IsNullOrEmpty(text)) return r;
            foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string key = raw[..eq], val = raw[(eq + 1)..];
                int? num = int.TryParse(val, out int n) ? n : null;
                switch (key)
                {
                    case "admin": r.Admin = val == "1"; break;
                    case "cpu": r.Cpu = num; break;
                    case "gpu": r.Gpu = num; break;
                    case "fan1": r.Fan1 = num; break;
                    case "fan2": r.Fan2 = num; break;
                    case "cycles": r.Cycles = num; break;
                    case "charge_limit": r.ChargeLimit = num; break;
                    case "ssd":
                        int bar = val.LastIndexOf('|');
                        if (bar > 0 && int.TryParse(val[(bar + 1)..], out int t)) r.Ssd.Add((val[..bar], t));
                        break;
                }
            }
            return r;
        }

        /// Dlaczego nie ma odczytów (null = są albo zaraz będą).
        public string MissingReason =>
            !DaemonRunning ? "Proces w tle nie działa – uruchom go przyciskiem u góry."
            : !Admin ? "Proces w tle działa bez uprawnień administratora. Włącz „Uruchamiaj przy logowaniu” (zapyta o zgodę raz)."
            : null;
    }

    /// Wspólny wygląd kart z nagłówkiem (tytuł, podtytuł, pole po prawej).
    abstract class InfoCard : Border
    {
        protected readonly StackPanel Body = new();
        protected readonly TextBlock HeaderRight;

        protected InfoCard(string title, string subtitle)
        {
            Background = Ui.Res("CardBg");
            BorderBrush = Ui.Res("CardBorder");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(12);
            Padding = new Thickness(22, 18, 22, 20);
            Child = Body;

            var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold });
            titles.Children.Add(new TextBlock { Text = subtitle, Foreground = Ui.Res("TextDim"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
            header.Children.Add(titles);
            HeaderRight = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Top, TextAlignment = TextAlignment.Right };
            Grid.SetColumn(HeaderRight, 1);
            header.Children.Add(HeaderRight);
            Body.Children.Add(header);
        }

        protected static TextBlock Hint() =>
            new() { Foreground = Ui.Res("TextDim"), FontSize = 11, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap };
    }

    /// Limit ładowania baterii - te same trzy warianty co w GCC. Ustawia go proces w tle po zapisaniu.
    sealed class BatteryCard : InfoCard
    {
        static readonly (int limit, string label, string tip)[] Options =
        {
            (0, "Bez zmian", "Program nie zmienia ustawienia zapisanego w laptopie"),
            (100, "Pełne", "GCC: Standard – ładowanie do 100 %"),
            (80, "80 %", "GCC: ładowanie zatrzymuje się na 80 %"),
            (60, "60 %", "GCC: ładowanie zatrzymuje się na 60 % – najlepsze dla baterii, gdy laptop prawie zawsze stoi na zasilaczu"),
        };

        [StructLayout(LayoutKind.Sequential)]
        struct PowerStatus { public byte AcLine, Flag, Percent, SystemStatus; public int LifeTime, FullLifeTime; }
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus s);

        readonly Action changed;
        readonly Dictionary<int, RadioButton> chips = new();
        readonly TextBlock firmware, hint;
        Config cfg;
        bool binding;

        public BatteryCard(Action changed) : base("Bateria", "limit ładowania – jak w GCC")
        {
            this.changed = changed;
            Body.Children.Add(Ui.Label("ŁADUJ DO"));
            var wrap = new WrapPanel();
            foreach (var o in Options)
            {
                var chip = new RadioButton
                {
                    Style = (Style)Application.Current.Resources["Chip"], GroupName = "charge",
                    Content = o.label, ToolTip = o.tip, Margin = new Thickness(0, 0, 6, 6),
                };
                int limit = o.limit;
                chip.Checked += (_, _) => { if (!binding && cfg != null) { cfg.ChargeLimit = limit; changed(); } };
                chips[limit] = chip;
                wrap.Children.Add(chip);
            }
            Body.Children.Add(wrap);
            firmware = new TextBlock { Foreground = Ui.Res("Text"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
            Body.Children.Add(firmware);
            hint = Hint();
            Body.Children.Add(hint);
        }

        public void Bind(Config c)
        {
            cfg = c;
            binding = true;
            foreach (var kv in chips) kv.Value.IsChecked = kv.Key == c.ChargeLimit;
            binding = false;
        }

        public void Update(Readings r, bool dirty)
        {
            // stan baterii z Windows - działa bez uprawnień administratora
            if (GetSystemPowerStatus(out var s) && s.Percent <= 100)
            {
                bool ac = s.AcLine == 1, charging = (s.Flag & 8) != 0;
                HeaderRight.Text = $"{s.Percent} %\n" + (charging ? "ładowanie" : ac ? "zasilacz, bez ładowania" : "na baterii");
                HeaderRight.Foreground = Ui.Res(charging ? "Good" : "TextDim");
            }

            var parts = new List<string>();
            if (r.ChargeLimit is int l) parts.Add("w laptopie teraz: " + (l >= 100 ? "pełne ładowanie" : $"do {l} %"));
            if (r.Cycles is int c) parts.Add($"cykle ładowania: {c}");
            firmware.Text = string.Join("   ·   ", parts);
            firmware.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            hint.Text = r.MissingReason is string why && cfg?.ChargeLimit != 0 ? "Limit ustawia proces w tle. " + why
                      : dirty ? "Limit zostanie ustawiony po kliknięciu Zapisz."
                      : "Ustawienie zostaje w laptopie także po wyłączeniu programu. Proces w tle przywraca je, jeśli coś je zmieni.";
        }
    }

    /// Temperatury i obroty wentylatorów (tylko odczyt).
    sealed class SensorsCard : InfoCard
    {
        readonly WrapPanel tiles = new() { Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock fans, hint;

        public SensorsCard() : base("Temperatury", "odczyty z laptopa i dysków, odświeżane na bieżąco")
        {
            Body.Children.Add(tiles);
            fans = new TextBlock { Foreground = Ui.Res("TextDim"), FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
            Body.Children.Add(fans);
            hint = Hint();
            Body.Children.Add(hint);
        }

        public void Update(Readings r)
        {
            tiles.Children.Clear();
            if (r.HasSensors)
            {
                tiles.Children.Add(Tile("Procesor", r.Cpu, 70, 90));
                tiles.Children.Add(Tile("Karta graficzna", r.Gpu, 70, 85));
                foreach (var (name, temp) in r.Ssd) tiles.Children.Add(Tile("SSD " + ShortName(name), temp, 55, 70, name));
            }
            fans.Text = r.Fan1.HasValue ? $"Wentylatory: {r.Fan1} / {r.Fan2} obr./min" : "";
            fans.Visibility = r.Fan1.HasValue ? Visibility.Visible : Visibility.Collapsed;

            hint.Text = r.MissingReason ?? (r.HasSensors ? "Kolor: zielony – w normie, żółty – ciepło, czerwony – gorąco (pod pełnym obciążeniem to normalne)." : "Czekam na pierwszy odczyt…");
        }

        static Border Tile(string label, int? temp, int warm, int hot, string tooltip = null)
        {
            string color = temp is null ? "TextDim" : temp >= hot ? "Bad" : temp >= warm ? "Warn" : "Good";
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = label, Foreground = Ui.Res("TextDim"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(new TextBlock { Text = temp is null ? "–" : $"{temp} °C", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res(color) });
            return new Border
            {
                Child = panel, Width = 138, Padding = new Thickness(12, 8, 12, 10), Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(8), Background = Ui.Res("ControlBg"), ToolTip = tooltip,
            };
        }

        // "Samsung SSD 990 EVO 1TB" -> "Samsung", "GIGABYTE AG450E1024-SI" -> "GIGABYTE"
        static string ShortName(string name)
        {
            string first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } p ? p[0] : name;
            return first.Length > 12 ? first[..12] : first;
        }
    }
}
