using System.Windows;
using SweepX.Core;

namespace SweepX;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length > 0 && e.Args[0] == "--selftest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string output = e.Args.Length > 1 && !e.Args[1].StartsWith("--") ? e.Args[1] : "selftest-report.txt";
            bool wu = e.Args.Contains("--wu");
            int failures = SelfTest.Run(output, wu);
            Shutdown(failures == 0 ? 0 : 1);
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("خطأ غير متوقع: " + ex.Exception);
            MessageBox.Show("صار خطأ غير متوقع وتم تسجيله:\n" + ex.Exception.Message, "SweepX",
                MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            ex.Handled = true;
        };

        var settings = AppSettings.Load();
        Theme.Apply(settings.Theme);

        void ShowMain()
        {
            var w = new MainWindow();
            MainWindow = w;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            w.Show();
            w.Activate();
        }

        if (settings.ShowIntro)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown; // the splash must not end the app
            var splash = new SplashWindow();
            splash.Closed += (_, _) => ShowMain();
            splash.Show();
        }
        else ShowMain();
    }
}
