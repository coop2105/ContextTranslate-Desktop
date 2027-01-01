using System;
using System.Linq;
using System.Windows;

namespace ContextTranslateDesktop
{
    public partial class App : System.Windows.Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            bool startInBackground = e.Args.Any(a =>
                a.Equals("--background", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("-b", StringComparison.OrdinalIgnoreCase));

            var mainWindow = new MainWindow(startInBackground);
            MainWindow = mainWindow;
            mainWindow.EnsureHandleAndRegisterHotkey();

            if (!startInBackground)
            {
                mainWindow.Show();
                mainWindow.Activate();
            }
        }
    }
}
