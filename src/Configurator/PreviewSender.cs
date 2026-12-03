using System;
using System.Threading;

namespace GigabyteLed.Configurator
{
    /// Wysyła konfigurację do urządzeń w tle. Gdy zmiany przychodzą szybciej, niż urządzenie je przyjmuje
    /// (każdy pakiet to ~65 ms), pośrednie stany są pomijane - liczy się zawsze najnowszy.
    sealed class PreviewSender : IDisposable
    {
        readonly object sync = new object();
        readonly Thread worker;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly ManualResetEvent idle = new ManualResetEvent(true);
        Config pending;
        string sentKb, sentBar;
        volatile bool stopping;

        /// Wywoływane w wątku roboczym: (urządzenie, true = OK / false = nie znaleziono).
        public event Action<string, bool> DeviceResult;

        public PreviewSender(Config current)
        {
            // zakładamy, że urządzenia pokazują teraz zapisaną konfigurację - wysyłamy tylko różnice
            sentKb = current.SyncActive ? "sync|" + current.Keyboard.Key() : current.Keyboard.Key();
            sentBar = current.SyncActive ? "sync" : current.Lightbar.Key();
            worker = new Thread(Run) { IsBackground = true, Name = "LED preview" };
            worker.Start();
        }

        public void Submit(Config cfg, bool force = false)
        {
            lock (sync)
            {
                pending = cfg.Clone();
                if (force) sentKb = sentBar = null;
                idle.Reset();
            }
            wake.Set();
        }

        /// Czeka, aż ostatnia zmiana trafi do urządzeń.
        public bool Flush(int timeoutMs) => idle.WaitOne(timeoutMs);

        void Run()
        {
            while (!stopping)
            {
                wake.WaitOne();
                while (true)
                {
                    Config cfg;
                    lock (sync)
                    {
                        cfg = pending;
                        pending = null;
                        if (cfg == null) { idle.Set(); break; }
                    }
                    if (cfg.SyncActive) SendSynced(cfg);
                    else
                    {
                        Send(LedDevice.KeyboardPid, cfg.Keyboard, ref sentKb);
                        Send(LedDevice.LightbarPid, cfg.Lightbar, ref sentBar);
                    }
                }
            }
        }

        // W synchronizacji oba urządzenia zawsze idą razem, w kolejności GCC.
        void SendSynced(Config cfg)
        {
            string kbKey = "sync|" + cfg.Keyboard.Key(), barKey = "sync";
            if (kbKey == sentKb && barKey == sentBar) return;
            string kb, bar;
            try { Led.ApplyAll(cfg, out kb, out bar); }
            catch { kb = bar = null; }
            sentKb = kb != null ? kbKey : null;
            sentBar = bar != null ? barKey : null;
            DeviceResult?.Invoke(LedDevice.KeyboardPid, kb != null);
            DeviceResult?.Invoke(LedDevice.LightbarPid, bar != null);
        }

        void Send(string pid, ZoneConfig z, ref string sentKey)
        {
            string key = z.Key();
            if (key == sentKey) return;
            bool ok;
            try { ok = Led.Apply(pid, z) != null; }
            catch { ok = false; }
            if (ok) sentKey = key;
            DeviceResult?.Invoke(pid, ok);
        }

        public void Dispose()
        {
            stopping = true;
            wake.Set();
        }
    }
}
