using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace GigabyteLed.Configurator
{
    public partial class MainWindow : Window
    {
        static readonly int[] WatchdogOptions = { 0, 5, 10, 30, 60 };

        readonly string configPath = Config.DefaultPath;
        Config saved, working;
        readonly DeviceCard keyboardCard, lightbarCard;
        readonly BatteryCard batteryCard;
        readonly SensorsCard sensorsCard;
        bool autostartEnabled;
        readonly PreviewSender sender;
        readonly DispatcherTimer statusTimer;
        readonly CheckBox syncSwitch;
        readonly TextBlock syncHint;
        bool syncing;

        public MainWindow()
        {
            InitializeComponent();

            try { saved = Config.Load(configPath); }
            catch (Exception ex)
            {
                MessageBox.Show("Nie udało się odczytać GigabyteLed.ini:\n" + ex.Message + "\n\nUżyję ustawień domyślnych.",
                    "GigabyteLed", MessageBoxButton.OK, MessageBoxImage.Warning);
                saved = new Config();
            }
            if (saved.Keyboard.Effect == "off") { saved.Keyboard.Enabled = false; saved.Keyboard.Effect = "static"; }
            if (saved.Lightbar.Effect == "off") { saved.Lightbar.Enabled = false; saved.Lightbar.Effect = "static"; }
            working = saved.Clone();

            keyboardCard = new DeviceCard("Klawiatura", "3 strefy RGB", true, OnEdited);
            lightbarCard = new DeviceCard("Lightbar", "pasek LED na obudowie", false, OnEdited);
            KeyboardHost.Content = keyboardCard;
            LightbarHost.Content = lightbarCard;
            batteryCard = new BatteryCard(OnEdited);
            BatteryHost.Content = batteryCard;
            sensorsCard = new SensorsCard();
            SensorsHost.Content = sensorsCard;

            // synchronizacja lightbara z klawiaturą (jak Rainbow Wave w RGB Sync GCC)
            syncSwitch = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                Content = new TextBlock { Text = "Synchronizuj z klawiaturą", Foreground = Ui.Res("Text") },
                ToolTip = "Lightbar płynie razem z falą klawiatury – kolory się zgadzają (jak „Rainbow Wave” w RGB Sync w GCC)",
            };
            syncHint = new TextBlock { Foreground = Ui.Res("TextDim"), FontSize = 11, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            var syncRow = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            syncRow.Children.Add(syncSwitch);
            syncRow.Children.Add(syncHint);
            lightbarCard.AddOption(syncRow);
            syncSwitch.Click += (_, _) =>
            {
                working.SyncLightbar = syncSwitch.IsChecked == true;
                if (working.SyncLightbar && !Led.SyncSupported(working.Keyboard.Effect))
                {
                    working.Keyboard.Effect = "wave";   // synchronizacja działa dla fali
                    keyboardCard.Bind(working.Keyboard);
                }
                if (working.SyncLightbar) { working.Keyboard.Enabled = working.Lightbar.Enabled = true; BindCards(); }
                OnEdited();
            };

            foreach (int s in WatchdogOptions)
            {
                var chip = new RadioButton
                {
                    Style = (Style)FindResource("Chip"), GroupName = "wd", Tag = s, Margin = new Thickness(0, 0, 4, 0),
                    Content = s == 0 ? "wył." : s + " s",
                };
                chip.Checked += (_, _) => { if (!syncing) { working.WatchdogSeconds = (int)chip.Tag; OnEdited(); } };
                WatchdogChips.Children.Add(chip);
            }

            sender = new PreviewSender(working);
            sender.DeviceResult += (pid, ok) => Dispatcher.BeginInvoke(() =>
                (pid == LedDevice.KeyboardPid ? keyboardCard : lightbarCard).SetDeviceStatus(ok));

            BindAll();

            statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            statusTimer.Tick += (_, _) => RefreshDaemonStatus();
            statusTimer.Start();
            autostartEnabled = SafeAutostartEnabled();
            RefreshDaemonStatus();

            SourceInitialized += (_, _) => Ui.UseDarkTitleBar(this);
            Height = Math.Min(1080, SystemParameters.WorkArea.Height - 40); // wszystkie karty bez przewijania, jeśli ekran pozwala
        }

        void BindAll()
        {
            syncing = true;
            BindCards();
            batteryCard.Bind(working);
            foreach (RadioButton chip in WatchdogChips.Children)
                chip.IsChecked = (int)chip.Tag == working.WatchdogSeconds;
            syncSwitch.IsChecked = working.SyncLightbar;
            syncing = false;
            UpdateSync();
            UpdateDirty();
        }

        void BindCards()
        {
            keyboardCard.Bind(working.Keyboard);
            lightbarCard.Bind(working.Lightbar);
        }

        void OnEdited()
        {
            UpdateSync();
            sender.Submit(working);
            UpdateDirty();
            RefreshDaemonStatus(); // np. podpowiedź „zostanie ustawiony po zapisaniu” od razu
        }

        void UpdateSync()
        {
            bool active = working.SyncActive;
            keyboardCard.SetSynced(active, false, null);
            lightbarCard.SetSynced(active, true, working.Keyboard);
            syncHint.Text = !working.SyncLightbar ? ""
                : active ? "Ustawiasz efekt na karcie klawiatury; lightbar podąża za nim."
                : !Led.SyncSupported(working.Keyboard.Effect) ? "Synchronizacja działa dla efektu Fala na klawiaturze."
                : "Synchronizacja wymaga włączonej klawiatury i lightbara.";
        }

        bool Dirty => working.Keyboard.Key() != saved.Keyboard.Key()
                   || working.Lightbar.Key() != saved.Lightbar.Key()
                   || working.WatchdogSeconds != saved.WatchdogSeconds
                   || working.SyncLightbar != saved.SyncLightbar
                   || working.ChargeLimit != saved.ChargeLimit;

        void UpdateDirty()
        {
            bool d = Dirty;
            DirtyText.Visibility = d ? Visibility.Visible : Visibility.Collapsed;
            SaveButton.IsEnabled = d || !File.Exists(configPath);
            RevertButton.IsEnabled = d;
        }

        bool Save()
        {
            try
            {
                working.Save(configPath);
                saved = working.Clone();
                UpdateDirty();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Nie udało się zapisać konfiguracji:\n" + ex.Message, "GigabyteLed", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        void Revert()
        {
            working = saved.Clone();
            BindAll();
            sender.Submit(working);
        }

        void Save_Click(object s, RoutedEventArgs e) => Save();
        void Revert_Click(object s, RoutedEventArgs e) => Revert();

        protected override void OnClosing(CancelEventArgs e)
        {
            if (Dirty)
            {
                var r = MessageBox.Show("Zapisać zmiany przed zamknięciem?\n\n„Nie” przywróci poprzednie podświetlenie.",
                    "GigabyteLed", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; }
                if (r == MessageBoxResult.Yes && !Save()) { e.Cancel = true; return; }
                if (r == MessageBoxResult.No) Revert();
            }
            // poczekaj, aż ostatni stan trafi do urządzeń, zanim proces w tle przejmie kontrolę
            sender.Flush(3000);
            sender.Dispose();
            statusTimer.Stop();
            base.OnClosing(e);
        }

        // ------------------------------------------------------------ proces w tle i autostart

        static bool SafeAutostartEnabled()
        {
            try { return Autostart.Enabled; } catch { return false; }
        }

        void RefreshDaemonStatus()
        {
            bool running = Ipc.DaemonRunning();
            bool exists = File.Exists(Autostart.DaemonExe);
            string status = null;
            try { if (running && File.Exists(Ipc.StatusPath)) status = File.ReadAllText(Ipc.StatusPath); } catch { }

            DaemonDot.Fill = Ui.Res(running ? "Good" : "Bad");
            DaemonText.Text = running ? "Proces w tle działa" : "Proces w tle nie działa";
            DaemonHint.Text = running ? "podświetlenie wstrzymane, dopóki to okno jest otwarte"
                            : exists ? "ustawienia nie będą pilnowane po wybudzeniu" : "brak GigabyteLed.exe obok konfiguratora";
            DaemonButton.Content = running ? "Zatrzymaj" : "Uruchom";
            DaemonButton.IsEnabled = running || exists;
            var readings = Readings.Parse(status, running);
            batteryCard.Update(readings, working.ChargeLimit != saved.ChargeLimit);
            sensorsCard.Update(readings);

            syncing = true;
            AutostartSwitch.IsChecked = autostartEnabled;
            syncing = false;
        }

        /// Uruchamia GigabyteLed.exe z uprawnieniami administratora (okno UAC). false = użytkownik odmówił.
        static bool RunElevated(string args, bool wait)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Autostart.DaemonExe, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                if (wait) p?.WaitForExit(30000);
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; } // anulowano UAC
        }

        void DaemonButton_Click(object s, RoutedEventArgs e)
        {
            try
            {
                if (Ipc.DaemonRunning()) Ipc.StopDaemon();
                else
                {
                    if (Dirty && MessageBox.Show("Proces w tle używa zapisanych ustawień. Zapisać teraz bieżące zmiany?", "GigabyteLed",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                        Save();
                    // przez zadanie autostartu (z uprawnieniami, bez pytania), a bez niego przez UAC
                    if (!(autostartEnabled && Autostart.RunTask()))
                        RunElevated("run", false);
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "GigabyteLed", MessageBoxButton.OK, MessageBoxImage.Error); }
            // daj procesowi chwilę na start/zatrzymanie
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            t.Tick += (_, _) => { t.Stop(); RefreshDaemonStatus(); };
            t.Start();
        }

        void AutostartSwitch_Click(object s, RoutedEventArgs e)
        {
            if (syncing) return;
            bool enable = AutostartSwitch.IsChecked == true;
            try
            {
                if (enable && !File.Exists(configPath)) Save(); // proces w tle potrzebuje pliku z ustawieniami
                Cursor = System.Windows.Input.Cursors.Wait;
                // zadanie z najwyższymi uprawnieniami może utworzyć/usunąć tylko administrator
                RunElevated(enable ? "install" : "uninstall", true);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "GigabyteLed", MessageBoxButton.OK, MessageBoxImage.Error); }
            finally { Cursor = null; }
            autostartEnabled = SafeAutostartEnabled();
            if (enable && !autostartEnabled)
                MessageBox.Show("Nie udało się włączyć autostartu (brak zgody na uprawnienia administratora?).", "GigabyteLed",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshDaemonStatus();
        }
    }
}