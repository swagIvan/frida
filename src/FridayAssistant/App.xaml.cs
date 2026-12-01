using System.Windows;

namespace FridayAssistant
{
    public partial class App : Application
    {
        private Mutex? _instance;
        private EventWaitHandle? _showWindow;
        private RegisteredWaitHandle? _showRegistration;
        private bool _ownsInstance;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (PortableProfile.Enabled) System.IO.Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            if (OnDemandRecognition.TryRun(e.Args, out int exitCode))
            {
                Shutdown(exitCode);
                return;
            }
            _showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, PortableProfile.InstanceName + ".Show");
            _instance = new Mutex(true, PortableProfile.InstanceName, out _ownsInstance);
            if (!_ownsInstance)
            {
                _showWindow.Set();
                Shutdown();
                return;
            }

            var window = new MainWindow();
            MainWindow = window;
            _showRegistration = ThreadPool.RegisterWaitForSingleObject(_showWindow, (_, _) =>
            {
                Dispatcher.InvokeAsync(window.ShowFromTray);
            }, null, Timeout.Infinite, executeOnlyOnce: false);
            window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _showRegistration?.Unregister(null);
            _showWindow?.Dispose();
            if (_ownsInstance) _instance?.ReleaseMutex();
            _instance?.Dispose();
            base.OnExit(e);
        }
    }
}
