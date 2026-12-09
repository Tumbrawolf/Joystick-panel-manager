using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace ClaudFlight.App;

public partial class App : Application
{
    private static readonly string CrashLogPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudFlight", "crash.log");

    private const long MaxCrashLogBytes = 1024 * 1024;

    private bool _crashing;

    protected override void OnStartup(StartupEventArgs e)
    {
        // If anything goes wrong that nothing else caught, let go of every key and vJoy button the
        // app is holding before it closes: Windows doesn't release simulated keys by itself, so
        // they'd stay held down in every program.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            Crash(args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Crash(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // A background task's error that nobody waited for: note it and carry on.
            args.SetObserved();
            Log(args.Exception);
        };
        base.OnStartup(e);
    }

    private void Crash(Exception? exception)
    {
        if (_crashing) return;
        _crashing = true;
        Log(exception);
        if (!Dispatcher.CheckAccess())
        {
            // From a background thread the process is about to end: release what we can from here.
            try { Dispatcher.Invoke(() => (MainWindow as MainWindow)?.ReleaseAllOutputs(), DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2)); }
            catch (Exception) { }
            return;
        }
        (MainWindow as MainWindow)?.ReleaseAllOutputs();
        MessageBox.Show($"Something went wrong and ClaudFlight has to close. Every key and vJoy button it was holding has been let go.\n\n{exception?.Message}\n\nDetails are saved in {CrashLogPath}",
            "ClaudFlight", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }

    private static void Log(Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            // Keep the log from growing forever: past 1 MB the old entries move to crash.old.log.
            var log = new FileInfo(CrashLogPath);
            if (log.Exists && log.Length > MaxCrashLogBytes) log.MoveTo(Path.ChangeExtension(CrashLogPath, ".old.log"), overwrite: true);
            File.AppendAllText(CrashLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception) { /* nowhere left to report it */ }
    }
}
