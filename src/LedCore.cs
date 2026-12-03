// LedCore - wspólny kod: sterowanie LED, konfiguracja, IPC i autostart (AORUS 16X 9KG). Używany przez:
//   GigabyteLed.exe        (proces w tle, .NET Framework 4, kompilowany csc.exe - kod musi zostać w C# 5)
//   GigabyteLedConfig.exe  (konfigurator WPF, .NET 8)
//
// Protokół (odczytany z KeyboardModel2023.dll z Gigabyte Control Center):
//   urządzenia ITE: klawiatura 0414:8005, lightbar 0414:8012, interfejs z feature reportem 9 bajtów
//   pakiet: [0x00, cmd, p1..p6, checksum]  checksum = 255 - (suma bajtów 1..7)
//   cmd 0x08 p1=0      -> efekt: [typ, prędkość, jasność, kolor, kierunek]
//   cmd 0x08 p1=3/4/5  -> kolor strefy klawiatury (lewa/środek/prawa): [R, G, B, jasność]
//   cmd 0x08 p1=1 p2=9 -> własny kolor lightbara: [R, G, B]
//   cmd 0x88 p1=n      -> odczyt (SetFeature, potem GetFeature)

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace GigabyteLed
{
    // ------------------------------------------------------------------ HID
    public static class Hid
    {
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
        [DllImport("hid.dll")] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll")] public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref IfData data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref IfData data, IntPtr detail, int size, out int req, IntPtr di);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);

        [StructLayout(LayoutKind.Sequential)] struct IfData { public int cb; public Guid g; public int flags; public IntPtr r; }
        [StructLayout(LayoutKind.Sequential)]
        struct Caps
        {
            public ushort Usage, UsagePage, InLen, OutLen, FeatLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort n1, n2, n3, n4, n5, n6, n7, n8, n9, n10;
        }

        public static Guid HidGuid { get { Guid g; HidD_GetHidGuid(out g); return g; } }

        static List<string> Paths()
        {
            var list = new List<string>();
            Guid g = HidGuid;
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new IfData(); d.cb = Marshal.SizeOf(d);
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                    int req;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    if (req <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero))
                            list.Add(Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        /// Otwiera interfejs sterujący LED (feature report = 9 bajtów) urządzenia 0414:pid.
        public static SafeFileHandle OpenLed(string pid)
        {
            string tag = "vid_0414&pid_" + pid.ToLowerInvariant();
            foreach (string p in Paths())
            {
                if (p.ToLowerInvariant().IndexOf(tag, StringComparison.Ordinal) < 0) continue;
                SafeFileHandle h = CreateFile(p, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) { h.Dispose(); continue; }
                IntPtr pre;
                if (HidD_GetPreparsedData(h, out pre))
                {
                    Caps c; HidP_GetCaps(pre, out c); HidD_FreePreparsedData(pre);
                    if (c.FeatLen == 9) return h;
                }
                h.Dispose();
            }
            return null;
        }
    }

    // ------------------------------------------------------------------ urządzenie
    public class LedDevice : IDisposable
    {
        public const string KeyboardPid = "8005", LightbarPid = "8012";

        readonly SafeFileHandle h;

        LedDevice(SafeFileHandle handle) { h = handle; }

        public static LedDevice Open(string pid)
        {
            SafeFileHandle handle = Hid.OpenLed(pid);
            return handle == null ? null : new LedDevice(handle);
        }

        static byte[] Packet(params byte[] p)
        {
            var b = new byte[9];
            for (int i = 0; i < p.Length && i < 7; i++) b[i + 1] = p[i];
            int sum = 0;
            for (int i = 1; i <= 7; i++) sum += b[i];
            b[8] = (byte)(255 - (sum & 0xFF));
            return b;
        }

        public bool Send(params byte[] p)
        {
            bool ok = Hid.HidD_SetFeature(h, Packet(p), 9);
            Thread.Sleep(65); // GCC odczekuje 65 ms po każdym pakiecie
            return ok;
        }

        public byte[] Read(byte sub)
        {
            if (!Hid.HidD_SetFeature(h, Packet(0x88, sub), 9)) return null;
            var r = new byte[9];
            return Hid.HidD_GetFeature(h, r, 9) ? r : null;
        }

        public void Dispose() { h.Dispose(); }
    }

    // ------------------------------------------------------------------ konfiguracja
    public class Rgb
    {
        public byte R, G, B;
        public Rgb(int r, int g, int b) { R = (byte)r; G = (byte)g; B = (byte)b; }
        public override string ToString() { return "#" + R.ToString("X2") + G.ToString("X2") + B.ToString("X2"); }

        public static Rgb Parse(string s)
        {
            s = s.Trim().TrimStart('#');
            if (s.Length == 6)
                return new Rgb(Convert.ToInt32(s.Substring(0, 2), 16), Convert.ToInt32(s.Substring(2, 2), 16), Convert.ToInt32(s.Substring(4, 2), 16));
            string[] parts = s.Split(',');
            if (parts.Length == 3)
                return new Rgb(Lists.Clamp(Lists.Int(parts[0]), 0, 255), Lists.Clamp(Lists.Int(parts[1]), 0, 255), Lists.Clamp(Lists.Int(parts[2]), 0, 255));
            throw new FormatException("kolor w formacie #RRGGBB albo R,G,B");
        }
    }

    public class ZoneConfig
    {
        public bool Enabled = true;
        public string Effect = "static";
        public int Color = 7, Brightness = 100, Speed = 50, Direction = 4;
        public Rgb[] Zones = { new Rgb(255, 255, 255), new Rgb(255, 255, 255), new Rgb(255, 255, 255) };

        public ZoneConfig Clone()
        {
            var c = (ZoneConfig)MemberwiseClone();
            c.Zones = new Rgb[3];
            for (int i = 0; i < 3; i++) c.Zones[i] = new Rgb(Zones[i].R, Zones[i].G, Zones[i].B);
            return c;
        }

        /// Klucz porównawczy - czy dwie konfiguracje dają ten sam efekt na urządzeniu.
        public string Key()
        {
            return string.Join("|", new[] { Enabled.ToString(), Effect, Color.ToString(), Brightness.ToString(), Speed.ToString(),
                Direction.ToString(), Zones[0].ToString(), Zones[1].ToString(), Zones[2].ToString() });
        }
    }

    public static class Lists
    {
        // Kody efektów (FusionLightEffectZoneRgb). W AORUS 16X klawiatura i lightbar mają ten sam zestaw
        // (GCC: LightbarZoneRgb_16X_Vg_ViewModel / RgbPageViewModel_ZoneRgb_16X_VG). Nazwy w GCC:
        // static=Static, breathing=Pulse, wave=Rainbow Wave, neon=Cycle, sunset=RGB,
        // sunsetbreathing=RGB Pulse, sunsetneon=RGB Wave, custom=Custom.
        public static readonly string[] KeyboardEffectNames = { "off", "static", "breathing", "wave", "neon", "sunset", "sunsetbreathing", "sunsetneon", "custom" };
        public static readonly string[] LightbarEffectNames = KeyboardEffectNames;

        public static readonly Dictionary<string, int> KeyboardEffects = new Dictionary<string, int>
        {
            {"static",1},{"breathing",2},{"wave",3},{"neon",4},{"sunset",5},{"sunsetbreathing",6},{"sunsetneon",7}
        };
        public static readonly Dictionary<string, int> LightbarEffects = KeyboardEffects;

        // limity ładowania baterii znane GCC (0 = program nie zmienia ustawienia firmware)
        public static readonly int[] ChargeLimits = { 0, 100, 80, 60 };

        // indeks = kod koloru w firmware (0 = czarny)
        public static readonly string[] ColorNames = { "black", "red", "green", "yellow", "blue", "orange", "purple", "white", "random" };
        public static readonly string[] DirectionNames = { "none", "up", "down", "left", "right", "clockwise", "anticlockwise" };

        public static int Int(string s) { return int.Parse(s.Trim(), CultureInfo.InvariantCulture); }
        public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        public static int IndexOf(string[] list, string name)
        {
            for (int i = 0; i < list.Length; i++)
                if (string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
    }

    public class Config
    {
        public ZoneConfig Keyboard = new ZoneConfig();
        public ZoneConfig Lightbar = new ZoneConfig();
        public int WatchdogSeconds = 10;
        /// Lightbar powtarza efekt klawiatury w synchronizacji sprzętowej (jak Rainbow Wave w RGB Sync GCC).
        public bool SyncLightbar;
        /// Limit ładowania baterii: 100, 80 albo 60 %; 0 = nie zmieniaj ustawienia firmware.
        public int ChargeLimit;

        /// Czy synchronizacja faktycznie obowiązuje przy obecnych ustawieniach.
        public bool SyncActive { get { return SyncLightbar && Keyboard.Enabled && Lightbar.Enabled && Led.SyncSupported(Keyboard.Effect); } }

        public static string DefaultPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GigabyteLed.ini"); } }

        public Config Clone()
        {
            var c = (Config)MemberwiseClone();
            c.Keyboard = Keyboard.Clone();
            c.Lightbar = Lightbar.Clone();
            return c;
        }

        public static Config Load(string path)
        {
            var cfg = new Config();
            if (!File.Exists(path)) return cfg; // brak pliku = ustawienia domyślne
            string section = "";
            int lineNo = 0;
            foreach (string raw in File.ReadAllLines(path))
            {
                lineNo++;
                string line = raw;
                int c = line.IndexOf(';');
                if (c >= 0) line = line.Substring(0, c);
                line = line.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant(); continue; }
                int eq = line.IndexOf('=');
                if (eq < 0) throw new FormatException(string.Format("Linia {0}: brak '='", lineNo));
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1).Trim();
                try { cfg.Set(section, key, val); }
                catch (Exception ex) { throw new FormatException(string.Format("Linia {0} ({1}): {2}", lineNo, raw.Trim(), ex.Message)); }
            }
            // stare nazwy efektów lightbara (marquee, comet, ...) z wcześniejszej wersji -> statyczny
            int dummy;
            if (Lists.IndexOf(Lists.LightbarEffectNames, cfg.Lightbar.Effect) < 0 && !int.TryParse(cfg.Lightbar.Effect, out dummy))
                cfg.Lightbar.Effect = "static";
            return cfg;
        }

        void Set(string section, string key, string val)
        {
            if (section == "service")
            {
                if (key == "watchdog_seconds") { WatchdogSeconds = Lists.Clamp(Lists.Int(val), 0, 3600); return; }
                throw new FormatException("nieznany klucz");
            }
            if (section == "battery")
            {
                if (key != "charge_limit") throw new FormatException("nieznany klucz");
                int limit = val.Equals("none", StringComparison.OrdinalIgnoreCase) ? 0 : Lists.Int(val.TrimEnd('%'));
                if (Array.IndexOf(Lists.ChargeLimits, limit) < 0) throw new FormatException("charge_limit: none, 100, 80 albo 60");
                ChargeLimit = limit;
                return;
            }
            if (section == "performance") return; // sekcja z wycofanej wersji testowej - ignorowana
            ZoneConfig z;
            if (section == "keyboard") z = Keyboard;
            else if (section == "lightbar") z = Lightbar;
            else throw new FormatException("nieznana sekcja [" + section + "]");

            switch (key)
            {
                case "sync_with_keyboard":
                    SyncLightbar = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase) || val.Equals("yes", StringComparison.OrdinalIgnoreCase);
                    break;
                case "enabled":
                    z.Enabled = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase) || val.Equals("yes", StringComparison.OrdinalIgnoreCase);
                    break;
                case "effect": z.Effect = val.ToLowerInvariant(); break;
                case "color":
                    int col = Lists.IndexOf(Lists.ColorNames, val);
                    z.Color = Lists.Clamp(col >= 0 ? col : Lists.Int(val), 0, 8);
                    break;
                case "brightness": z.Brightness = Lists.Clamp(Lists.Int(val), 0, 100); break;
                case "speed": z.Speed = Lists.Clamp(Lists.Int(val), 0, 100); break;
                case "direction":
                    int dir = Lists.IndexOf(Lists.DirectionNames, val);
                    z.Direction = dir >= 0 ? dir : Lists.Int(val);
                    break;
                case "zone_left": z.Zones[0] = Rgb.Parse(val); break;
                case "zone_center": z.Zones[1] = Rgb.Parse(val); break;
                case "zone_right": z.Zones[2] = Rgb.Parse(val); break;
                case "rgb": z.Zones[0] = Rgb.Parse(val); break;
                default: throw new FormatException("nieznany klucz");
            }
        }

        static string Name(string[] list, int i) { return i >= 0 && i < list.Length ? list[i] : i.ToString(CultureInfo.InvariantCulture); }

        public void Save(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("; ============================================================");
            sb.AppendLine(";  GigabyteLed - podświetlenie i limit ładowania baterii (AORUS 16X)");
            sb.AppendLine(";  Najwygodniej edytować w GigabyteLedConfig.exe.");
            sb.AppendLine(";  Proces w tle wczytuje zmiany automatycznie.");
            sb.AppendLine("; ============================================================");
            sb.AppendLine(";");
            sb.AppendLine("; effect:     " + string.Join(", ", Lists.KeyboardEffectNames));
            sb.AppendLine(";             (w GCC: static=Static, breathing=Pulse, wave=Rainbow Wave, neon=Cycle,");
            sb.AppendLine(";              sunset=RGB, sunsetbreathing=RGB Pulse, sunsetneon=RGB Wave, custom=Custom)");
            sb.AppendLine("; color:      red, green, yellow, blue, orange, purple, white, random");
            sb.AppendLine("; brightness: 0-100      speed: 0-100 (tylko efekty animowane)");
            sb.AppendLine("; direction:  left, right, up, down (kierunek fali)");
            sb.AppendLine("; custom:     klawiatura -> zone_left / zone_center / zone_right  (#RRGGBB)");
            sb.AppendLine(";             lightbar   -> rgb (#RRGGBB)");
            sb.AppendLine("; sync_with_keyboard (lightbar): true = lightbar zsynchronizowany z falą klawiatury");
            sb.AppendLine(";             (jak Rainbow Wave w RGB Sync GCC); działa dla effect = wave");
            WriteSection(sb, "keyboard", Keyboard, true);
            WriteSection(sb, "lightbar", Lightbar, false);
            sb.AppendLine("sync_with_keyboard = " + (SyncLightbar ? "true" : "false"));
            sb.AppendLine();
            sb.AppendLine("[battery]");
            sb.AppendLine("; charge_limit: none (nie zmieniaj), 100 (Standard), 80 albo 60 - jak w GCC.");
            sb.AppendLine("; Ustawia proces w tle uruchomiony z uprawnieniami administratora (autostart).");
            sb.AppendLine("charge_limit = " + (ChargeLimit == 0 ? "none" : ChargeLimit.ToString(CultureInfo.InvariantCulture)));
            sb.AppendLine();
            sb.AppendLine("[service]");
            sb.AppendLine("; co ile sekund sprawdzać, czy coś (np. firmware po wybudzeniu) nie zmieniło");
            sb.AppendLine("; efektu - jeśli tak, ustawienia są wysyłane ponownie. 0 = wyłączone.");
            sb.AppendLine("watchdog_seconds = " + WatchdogSeconds);

            // zapis atomowy, żeby proces w tle nigdy nie przeczytał połowy pliku
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        static void WriteSection(StringBuilder sb, string name, ZoneConfig z, bool keyboard)
        {
            sb.AppendLine();
            sb.AppendLine("[" + name + "]");
            sb.AppendLine("enabled     = " + (z.Enabled ? "true" : "false"));
            sb.AppendLine("effect      = " + z.Effect);
            sb.AppendLine("color       = " + Name(Lists.ColorNames, z.Color));
            sb.AppendLine("brightness  = " + z.Brightness);
            sb.AppendLine("speed       = " + z.Speed);
            sb.AppendLine("direction   = " + Name(Lists.DirectionNames, z.Direction));
            if (keyboard)
            {
                sb.AppendLine("zone_left   = " + z.Zones[0]);
                sb.AppendLine("zone_center = " + z.Zones[1]);
                sb.AppendLine("zone_right  = " + z.Zones[2]);
            }
            else sb.AppendLine("rgb         = " + z.Zones[0]);
        }
    }

    // ------------------------------------------------------------------ logika LED
    public static class Led
    {
        static byte HwBrightness(int pct) { return (byte)(pct / 2); }               // 0..100 -> 0..50
        static byte HwSpeedKb(int pct) { return (byte)(10 - pct / 10 + 1); }        // 0..100 -> 11..1
        static byte HwSpeedBar(int pct) { int s = 10 - pct / 10; return (byte)(s < 1 ? 1 : s); }

        static int EffectCode(Dictionary<string, int> table, string name)
        {
            int code;
            if (table.TryGetValue(name, out code)) return code;
            if (int.TryParse(name, out code)) return code;
            throw new FormatException("nieznany efekt: " + name);
        }

        /// Wysyła konfigurację klawiatury; zwraca odcisk stanu do porównań watchdoga.
        public static string ApplyKeyboard(LedDevice d, ZoneConfig z)
        {
            byte br = HwBrightness(z.Brightness);
            if (!z.Enabled || z.Effect == "off")
                d.Send(0x08, 0, 1, HwSpeedKb(z.Speed), 0, (byte)z.Color, 0);
            else if (z.Effect == "custom")
                for (int i = 0; i < 3; i++)
                    d.Send(0x08, (byte)(3 + i), z.Zones[i].R, z.Zones[i].G, z.Zones[i].B, br, 0);
            else
                d.Send(0x08, 0, (byte)EffectCode(Lists.KeyboardEffects, z.Effect), HwSpeedKb(z.Speed), br, (byte)z.Color, (byte)z.Direction);
            return Fingerprint(d, 2);
        }

        public static string ApplyLightbar(LedDevice d, ZoneConfig z)
        {
            byte br = HwBrightness(z.Brightness);
            if (!z.Enabled || z.Effect == "off")
                d.Send(0x08, 0, 1, HwSpeedBar(z.Speed), 0, (byte)z.Color, 0);
            else if (z.Effect == "custom")
            {
                // jeden kolor RGB (jak GCC); ten pakiet nie ma bajtu jasności, więc skalujemy kolor
                Rgb c = z.Zones[0];
                d.Send(0x08, 1, 9, (byte)(c.R * z.Brightness / 100), (byte)(c.G * z.Brightness / 100), (byte)(c.B * z.Brightness / 100), 0);
            }
            else
                d.Send(0x08, 0, (byte)EffectCode(Lists.LightbarEffects, z.Effect), HwSpeedBar(z.Speed), br, (byte)z.Color, (byte)z.Direction);
            return Fingerprint(d, 0);
        }

        // Porównujemy tylko typ efektu i kolor - zmiana jasności klawiszami Fn nie wywołuje nadpisania.
        public static string Fingerprint(LedDevice d, byte sub)
        {
            byte[] r = d.Read(sub);
            return r == null ? null : r[3].ToString("X2") + ":" + r[6].ToString("X2");
        }

        /// Zwraca null, gdy urządzenia nie ma.
        public static string Apply(string pid, ZoneConfig z)
        {
            using (var d = LedDevice.Open(pid))
            {
                if (d == null) return null;
                return pid == LedDevice.KeyboardPid ? ApplyKeyboard(d, z) : ApplyLightbar(d, z);
            }
        }

        public static bool SyncSupported(string effect) { return effect == "wave"; }

        /// Wysyła całą konfigurację (z obsługą synchronizacji). Odciski = null, gdy brak urządzenia.
        public static void ApplyAll(Config c, out string kbPrint, out string barPrint)
        {
            if (!c.SyncActive)
            {
                kbPrint = Apply(LedDevice.KeyboardPid, c.Keyboard);
                barPrint = Apply(LedDevice.LightbarPid, c.Lightbar);
                return;
            }
            // Sekwencja GCC dla AORUS 16X (RgbPageViewModel_ZoneRgb_16X_VG.UpdateEffectSynchAllWave):
            // klawiatura: fala z bajtem synchronizacji 2 i kierunkiem 1, 500 ms przerwy,
            // lightbar: fala z tą samą prędkością/jasnością/kolorem i kierunkiem 1.
            ZoneConfig k = c.Keyboard;
            byte type = (byte)Lists.KeyboardEffects[k.Effect];
            byte br = HwBrightness(k.Brightness);
            kbPrint = barPrint = null;
            using (var kb = LedDevice.Open(LedDevice.KeyboardPid))
            {
                if (kb != null)
                {
                    kb.Send(0x08, 2, type, HwSpeedKb(k.Speed), br, (byte)k.Color, 1);
                    kbPrint = Fingerprint(kb, 2);
                }
            }
            Thread.Sleep(500);
            using (var bar = LedDevice.Open(LedDevice.LightbarPid))
            {
                if (bar != null)
                {
                    bar.Send(0x08, 0, type, HwSpeedBar(k.Speed), br, (byte)k.Color, 1);
                    barPrint = Fingerprint(bar, 0);
                }
            }
        }
    }

    // ------------------------------------------------------------------ komunikacja i autostart
    public static class Ipc
    {
        public const string StopEvent = "Local\\GigabyteLed.Stop";          // istnieje, gdy działa proces w tle
        public const string ConfiguratorMutex = "Local\\GigabyteLed.Configurator"; // istnieje, gdy otwarty konfigurator

        /// Plik, w którym proces w tle (admin) zostawia odczyty czujników dla otwartego konfiguratora.
        public static string StatusPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GigabyteLed.status"); } }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateEvent(IntPtr sa, bool manualReset, bool initial, string name);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, int rev, out IntPtr sd, IntPtr size);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
        [StructLayout(LayoutKind.Sequential)] struct SecAttr { public int Length; public IntPtr Sd; public bool Inherit; }

        /// Zdarzenie zatrzymania, które może ustawić także konfigurator działający bez uprawnień
        /// administratora (proces w tle działa jako administrator; domyślna etykieta "High" by to blokowała).
        public static EventWaitHandle CreateStopEvent(out bool created)
        {
            IntPtr sd;
            // SYSTEM i Administratorzy: pełny dostęp; zalogowani użytkownicy: ustawianie/czekanie; etykieta Medium
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x1F0003;;;AU)S:(ML;;NW;;;ME)", 1, out sd, IntPtr.Zero))
                return new EventWaitHandle(false, EventResetMode.AutoReset, StopEvent, out created);
            try
            {
                var sa = new SecAttr { Length = Marshal.SizeOf(typeof(SecAttr)), Sd = sd };
                IntPtr pSa = Marshal.AllocHGlobal(sa.Length);
                try
                {
                    Marshal.StructureToPtr(sa, pSa, false);
                    IntPtr h = CreateEvent(pSa, false, false, StopEvent);
                    int err = Marshal.GetLastWin32Error();
                    if (h == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(err);
                    created = err != 183; // ERROR_ALREADY_EXISTS
                    var ev = new EventWaitHandle(false, EventResetMode.AutoReset);
                    ev.SafeWaitHandle.Dispose();
                    ev.SafeWaitHandle = new SafeWaitHandle(h, true);
                    return ev;
                }
                finally { Marshal.FreeHGlobal(pSa); }
            }
            finally { LocalFree(sd); }
        }

        public static bool DaemonRunning()
        {
            EventWaitHandle ev;
            try
            {
                if (!EventWaitHandle.TryOpenExisting(StopEvent, out ev)) return false;
                ev.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; } // istnieje, ale należy do procesu z wyższymi uprawnieniami
        }

        public static bool StopDaemon()
        {
            EventWaitHandle ev;
            if (!EventWaitHandle.TryOpenExisting(StopEvent, out ev)) return false;
            ev.Set(); ev.Dispose();
            return true;
        }

        public static bool ConfiguratorOpen()
        {
            Mutex m;
            try
            {
                if (!Mutex.TryOpenExisting(ConfiguratorMutex, out m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
        }
    }

    /// Autostart przez Harmonogram zadań: zadanie przy logowaniu z najwyższymi uprawnieniami
    /// (limit ładowania i czujniki przez WMI Gigabyte wymagają administratora). Tworzenie/usuwanie wymaga
    /// uprawnień administratora - konfigurator wywołuje "GigabyteLed.exe install/uninstall" przez UAC.
    public static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run"; // stary autostart (bez uprawnień)
        const string ValueName = "GigabyteLed";
        public const string TaskName = "GigabyteLed";

        public static string DaemonExe { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GigabyteLed.exe"); } }

        public static bool IsAdmin
        {
            get
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
        }

        static int Schtasks(string args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        public static bool TaskExists { get { return Schtasks("/Query /TN \"" + TaskName + "\"") == 0; } }

        static bool LegacyEnabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(ValueName) != null;
            }
        }

        public static bool Enabled { get { return TaskExists || LegacyEnabled; } }

        static void RemoveLegacy()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null && k.GetValue(ValueName) != null) k.DeleteValue(ValueName);
        }

        /// Wymaga uprawnień administratora.
        public static void Install()
        {
            string sid;
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) sid = id.User.Value;
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                " <RegistrationInfo><Description>GigabyteLed: podświetlenie i limit ładowania baterii AORUS</Description></RegistrationInfo>\r\n" +
                " <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId></LogonTrigger></Triggers>\r\n" +
                " <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                " <Settings>\r\n" +
                "  <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "  <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "  <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "  <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "  <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "  <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "  <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                "  <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "  <Enabled>true</Enabled>\r\n" +
                "  <Hidden>false</Hidden>\r\n" +
                "  <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "  <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "  <Priority>5</Priority>\r\n" +
                " </Settings>\r\n" +
                " <Actions Context=\"Author\"><Exec><Command>" + E(DaemonExe) + "</Command><Arguments>run</Arguments>" +
                "<WorkingDirectory>" + E(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')) + "</WorkingDirectory></Exec></Actions>\r\n" +
                "</Task>\r\n";
            string tmp = Path.Combine(Path.GetTempPath(), "GigabyteLed.task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            try
            {
                int rc = Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F");
                if (rc != 0) throw new InvalidOperationException("schtasks /Create zwrócił " + rc + (IsAdmin ? "" : " (potrzebne uprawnienia administratora)"));
            }
            finally { try { File.Delete(tmp); } catch { } }
            RemoveLegacy();
        }

        static string E(string s) { return System.Security.SecurityElement.Escape(s); }

        /// Wymaga uprawnień administratora (zadanie); stary wpis w rejestrze usuwa zawsze.
        public static void Uninstall()
        {
            RemoveLegacy();
            if (TaskExists && Schtasks("/Delete /TN \"" + TaskName + "\" /F") != 0)
                throw new InvalidOperationException("nie udało się usunąć zadania" + (IsAdmin ? "" : " (potrzebne uprawnienia administratora)"));
        }

        /// Uruchamia proces w tle przez zadanie (z jego uprawnieniami). false = brak zadania lub odmowa.
        public static bool RunTask() { return Schtasks("/Run /TN \"" + TaskName + "\"") == 0; }
    }
}
