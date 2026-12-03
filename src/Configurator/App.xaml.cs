using System.Threading;
using System.Windows;

namespace GigabyteLed.Configurator
{
    public partial class App : Application
    {
        Mutex instance;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Mutex pełni dwie role: jedna instancja konfiguratora + sygnał dla procesu w tle,
            // żeby wstrzymał się na czas podglądu na żywo.
            instance = new Mutex(true, Ipc.ConfiguratorMutex, out bool created);
            if (!created)
            {
                MessageBox.Show("Konfigurator jest już otwarty.", "GigabyteLed", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            new MainWindow().Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            instance?.Dispose();
            base.OnExit(e);
        }
    }
}
