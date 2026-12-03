// GigabyteLed.exe - proces w tle: utrzymuje podświetlenie i limit ładowania baterii,
// a przy otwartym konfiguratorze udostępnia mu odczyty czujników (plik GigabyteLed.status).
// Bez okna. Ustawienia czyta z GigabyteLed.ini (edytowanego przez GigabyteLedConfig.exe).
// Kompilacja: build.cmd (csc.exe z .NET Framework 4, wbudowany w Windows).

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace GigabyteLed
{
    class Daemon : NativeWindow, IDisposable
    {
        const int WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x12, PBT_APMRESUMESUSPEND = 0x7, PBT_APMPOWERSTATUSCHANGE = 0xA;
        const int WM_DEVICECHANGE = 0x0219, DBT_DEVICEARRIVAL = 0x8000;
        const int WM_WTSSESSION_CHANGE = 0x02B1, WTS_SESSION_UNLOCK = 0x8, WTS_SESSION_LOGON = 0x5;
        const int TickMs = 2000; // co tyle: zmiana konfiguracji, stan konfiguratora, odczyty czujników

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr RegisterDeviceNotification(IntPtr h, ref DevBroadcast f, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterDeviceNotification(IntPtr h);
        [DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
        [DllImport("wtsapi32.dll")] static extern bool WTSUnRegisterSessionNotification(IntPtr h);
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr process);

        [StructLayout(LayoutKind.Sequential)]
        struct DevBroadcast { public int Size, DeviceType, Reserved; public Guid ClassGuid; public short Name; }

        readonly string configPath;
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
        readonly bool admin = Autostart.IsAdmin;
        IntPtr devNotify;
        Config cfg;
        string kbPrint, barPrint;
        int appliedChargeLimit;      // limit wysłany do firmware (0 = nie pilnujemy)
        DateTime configStamp, nextDriftCheck;
        bool pendingWhilePaused, wasPaused;
        int readingBusy;             // odczyt czujników w tle (0/1)

        public Daemon(string configPath)
        {
            this.configPath = configPath;
            CreateHandle(new CreateParams { Caption = "GigabyteLedDaemon" }); // ukryte okno tylko na komunikaty

            var f = new DevBroadcast { DeviceType = 5, ClassGuid = Hid.HidGuid }; // DBT_DEVTYP_DEVICEINTERFACE
            f.Size = Marshal.SizeOf(f);
            devNotify = RegisterDeviceNotification(Handle, ref f, 0);
            WTSRegisterSessionNotification(Handle, 0);

            debounce.Interval = 1500;
            debounce.Tick += delegate { debounce.Stop(); ApplyAll("zdarzenie systemowe", true); };
            tick.Interval = TickMs;
            tick.Tick += delegate { OnTick(); };
            tick.Start();

            Log.Write("uprawnienia administratora: " + (admin ? "tak" : "nie (bez limitu ładowania i odczytów czujników)"));
            ApplyAll("start", true);
        }

        static bool Paused { get { return Ipc.ConfiguratorOpen(); } }

        void ScheduleApply() { debounce.Stop(); debounce.Start(); }

        DateTime Stamp() { return File.Exists(configPath) ? File.GetLastWriteTimeUtc(configPath) : DateTime.MinValue; }

        /// forceBattery: wyślij limit ładowania nawet bez zmiany konfiguracji (start, wybudzenie, zmiana zasilania).
        void ApplyAll(string reason, bool forceBattery)
        {
            try
            {
                DateTime stamp = Stamp();
                if (cfg == null || stamp != configStamp)
                {
                    cfg = Config.Load(configPath);
                    configStamp = stamp;
                    Log.Write("wczytano konfigurację");
                }
            }
            catch (Exception ex) { Log.Write("błąd konfiguracji (" + reason + "): " + ex.Message); TrimMemory(); return; }

            // limit baterii stosujemy także przy otwartym konfiguratorze - on sam go nie wysyła (brak uprawnień)
            ApplyBattery(reason, forceBattery);

            if (Paused) { pendingWhilePaused = true; TrimMemory(); return; } // konfigurator sam steruje LED-ami
            try
            {
                Led.ApplyAll(cfg, out kbPrint, out barPrint);
                nextDriftCheck = DateTime.UtcNow.AddSeconds(cfg.WatchdogSeconds);
                Log.Write("zastosowano (" + reason + ") klawiatura=" + (kbPrint ?? "brak") + " lightbar=" + (barPrint ?? "brak"));
            }
            catch (Exception ex) { Log.Write("błąd (" + reason + "): " + ex.Message); }
            TrimMemory();
        }

        void ApplyBattery(string reason, bool force)
        {
            int limit = cfg.ChargeLimit;
            if (limit == 0) { appliedChargeLimit = 0; return; }
            if (!force && appliedChargeLimit == limit) return;
            appliedChargeLimit = limit;
            if (!admin) { Log.Write("limit ładowania: brak uprawnień administratora - włącz autostart w konfiguratorze"); return; }
            try
            {
                Hardware.ApplyChargeLimit(limit);
                Log.Write("limit ładowania (" + reason + "): " + limit + " %, odczyt " + Hardware.ReadChargeLimit() + " %");
            }
            catch (Exception ex) { Log.Write("limit ładowania (" + reason + "): " + ex.Message.Trim()); }
        }

        // Proces prawie cały czas śpi - oddajemy systemowi pamięć roboczą po każdej akcji.
        static void TrimMemory()
        {
            GC.Collect();
            EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
        }

        void OnTick()
        {
            bool paused = Paused;
            if (paused) PublishReadings();
            else if (wasPaused) { try { File.Delete(Ipc.StatusPath); } catch { } TrimMemory(); }
            wasPaused = paused;

            if (Stamp() != configStamp) { ApplyAll("zmiana konfiguracji", false); return; }
            if (paused) return;
            if (pendingWhilePaused) { pendingWhilePaused = false; ApplyAll("po zamknięciu konfiguratora", false); return; }
            if (cfg == null || cfg.WatchdogSeconds <= 0 || DateTime.UtcNow < nextDriftCheck) return;
            nextDriftCheck = DateTime.UtcNow.AddSeconds(cfg.WatchdogSeconds);
            try
            {
                if (Drifted(LedDevice.KeyboardPid, 2, kbPrint) || Drifted(LedDevice.LightbarPid, 0, barPrint))
                    ApplyAll("watchdog: podświetlenie się zmieniło", false);
                else if (admin && appliedChargeLimit != 0 && Hardware.ReadChargeLimit() != appliedChargeLimit)
                {
                    ApplyBattery("watchdog: limit ładowania się zmienił", true);
                    TrimMemory();
                }
            }
            catch (Exception ex) { Log.Write("watchdog: " + ex.Message); }
        }

        /// Odczyty czujników dla konfiguratora - w osobnym wątku (zapytanie o dyski trwa kilka sekund).
        void PublishReadings()
        {
            if (Interlocked.CompareExchange(ref readingBusy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string text = "admin=" + (admin ? 1 : 0) + "\n";
                try { if (admin) text += Hardware.Readings(); }
                catch (Exception ex) { text += "error=" + ex.Message.Replace('\r', ' ').Replace('\n', ' ').Trim() + "\n"; }
                try
                {
                    string tmp = Ipc.StatusPath + ".tmp";
                    File.WriteAllText(tmp, text);
                    if (File.Exists(Ipc.StatusPath)) File.Replace(tmp, Ipc.StatusPath, null);
                    else File.Move(tmp, Ipc.StatusPath);
                }
                catch { }
                Interlocked.Exchange(ref readingBusy, 0);
            });
        }

        static bool Drifted(string pid, byte sub, string expected)
        {
            if (expected == null) return false;
            using (var d = LedDevice.Open(pid))
                return d != null && Led.Fingerprint(d, sub) != expected;
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_POWERBROADCAST:
                    int ev = m.WParam.ToInt32();
                    if (ev == PBT_APMRESUMEAUTOMATIC || ev == PBT_APMRESUMESUSPEND || ev == PBT_APMPOWERSTATUSCHANGE) ScheduleApply();
                    break;
                case WM_DEVICECHANGE:
                    if (m.WParam.ToInt32() == DBT_DEVICEARRIVAL) ScheduleApply();
                    break;
                case WM_WTSSESSION_CHANGE:
                    int s = m.WParam.ToInt32();
                    if (s == WTS_SESSION_UNLOCK || s == WTS_SESSION_LOGON) ScheduleApply();
                    break;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            tick.Dispose(); debounce.Dispose();
            if (devNotify != IntPtr.Zero) UnregisterDeviceNotification(devNotify);
            WTSUnRegisterSessionNotification(Handle);
            DestroyHandle();
            try { File.Delete(Ipc.StatusPath); } catch { }
        }
    }

    static class Log
    {
        public static string PathName;
        public static bool Console;
        static readonly object sync = new object();

        public static void Write(string msg)
        {
            if (Console) System.Console.WriteLine(msg);
            lock (sync)
            {
                try
                {
                    if (PathName == null) return;
                    var fi = new FileInfo(PathName);
                    if (fi.Exists && fi.Length > 256 * 1024) File.Delete(PathName); // prosty limit rozmiaru
                    File.AppendAllText(PathName, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
                catch { }
            }
        }
    }

    static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        const string Usage =
            "Użycie: GigabyteLed.exe [polecenie]\n" +
            "  run        proces w tle (domyślnie)\n" +
            "  apply      jednorazowo zastosuj GigabyteLed.ini\n" +
            "  status     stan urządzeń i czujników (do GigabyteLed.log)\n" +
            "  stop       zatrzymaj proces w tle\n" +
            "  install    autostart z uprawnieniami administratora (wymaga administratora)\n" +
            "  uninstall  usuń autostart i zatrzymaj proces w tle";

        [STAThread]
        static int Main(string[] args)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string configPath = Config.DefaultPath;
            Log.PathName = Path.Combine(dir, "GigabyteLed.log");
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant().TrimStart('-', '/') : "run";

            if (cmd != "run") { Log.Console = AttachConsole(-1); if (Log.Console) System.Console.WriteLine(); }

            try
            {
                switch (cmd)
                {
                    case "run": return RunDaemon(configPath);
                    case "apply": return Apply(configPath);
                    case "status": return Status();
                    case "stop": Log.Write(Ipc.StopDaemon() ? "wysłano polecenie zatrzymania" : "proces w tle nie działa"); return 0;
                    case "install": // konfigurator uruchamia to przez UAC
                        Autostart.Install();
                        Log.Write("autostart włączony (zadanie \"" + Autostart.TaskName + "\" z najwyższymi uprawnieniami)");
                        // zastąp ewentualny proces bez uprawnień procesem uruchomionym przez zadanie
                        if (Ipc.StopDaemon()) for (int i = 0; i < 30 && Ipc.DaemonRunning(); i++) Thread.Sleep(100);
                        if (!Autostart.RunTask()) System.Diagnostics.Process.Start(Autostart.DaemonExe, "run");
                        return 0;
                    case "uninstall":
                        Ipc.StopDaemon();
                        Autostart.Uninstall();
                        Log.Write("autostart wyłączony, proces w tle zatrzymany");
                        return 0;
                    case "help": case "?": case "h":
                        Log.Write(Usage); return 0;
                    default:
                        Log.Write(Usage); return 2;
                }
            }
            catch (Exception ex) { Log.Write("błąd: " + ex.Message); return 1; }
        }

        static int RunDaemon(string configPath)
        {
            bool created;
            using (var stop = Ipc.CreateStopEvent(out created))
            {
                if (!created) { Log.Write("już działa inna instancja"); return 0; }
                using (new Daemon(configPath))
                {
                    var ctx = new WindowsFormsSynchronizationContext();
                    SynchronizationContext.SetSynchronizationContext(ctx);
                    ThreadPool.RegisterWaitForSingleObject(stop, delegate { ctx.Post(delegate { Application.ExitThread(); }, null); }, null, -1, true);
                    Log.Write("proces w tle uruchomiony");
                    Application.Run();
                    Log.Write("proces w tle zatrzymany");
                }
            }
            return 0;
        }

        static int Apply(string configPath)
        {
            string kb, bar;
            Config c = Config.Load(configPath);
            Led.ApplyAll(c, out kb, out bar);
            Log.Write("zastosowano: klawiatura=" + (kb ?? "brak") + " lightbar=" + (bar ?? "brak"));
            if (c.ChargeLimit != 0)
            {
                try { Hardware.ApplyChargeLimit(c.ChargeLimit); Log.Write("limit ładowania: " + Hardware.ReadChargeLimit() + " %"); }
                catch (Exception ex) { Log.Write("limit ładowania: " + ex.Message.Trim() + (Autostart.IsAdmin ? "" : " (potrzebne uprawnienia administratora)")); }
            }
            return 0;
        }

        static int Status()
        {
            Log.Write("proces w tle: " + (Ipc.DaemonRunning() ? "działa" : "nie działa") + ", autostart: " + (Autostart.Enabled ? "tak" : "nie"));
            using (var d = LedDevice.Open(LedDevice.KeyboardPid))
            {
                if (d == null) Log.Write("klawiatura: nie znaleziono");
                else
                {
                    Log.Write("klawiatura efekt: " + Hex(d.Read(2)));
                    for (byte z = 3; z <= 5; z++) Log.Write("klawiatura strefa " + z + ": " + Hex(d.Read(z)));
                }
            }
            using (var d = LedDevice.Open(LedDevice.LightbarPid))
                Log.Write("lightbar efekt:   " + (d == null ? "nie znaleziono" : Hex(d.Read(0))));
            try { Log.Write("czujniki: " + Hardware.Readings().Trim().Replace('\n', ' ')); }
            catch (Exception ex) { Log.Write("czujniki: brak odczytu (" + ex.Message.Trim() + ")" + (Autostart.IsAdmin ? "" : " - potrzebne uprawnienia administratora")); }
            return 0;
        }

        static string Hex(byte[] b) { return b == null ? "(błąd odczytu)" : BitConverter.ToString(b).Replace('-', ' '); }
    }
}
