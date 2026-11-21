using System.Diagnostics;
using System.IO;
using System.Windows;
using VelcoTranslate.Core.Interop;

namespace VelcoTranslate.App;

public partial class App : Application
{
    public ResilienceStatus StartupResilienceStatus { get; private set; } = new(false, false);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Elevate process priority & disable Windows 11 EcoQoS throttling for AAA CPU saturation resilience
        StartupResilienceStatus = ProcessResilienceHelper.ApplyHighResilienceMode();

        // Global unhandled exception guards so transient WPF/async errors never crash or freeze the app
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VelcoTranslate");
                Directory.CreateDirectory(logDir);
                string logPath = Path.Combine(logDir, "crash.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] UNHANDLED: {args.Exception}\n{args.Exception.StackTrace}\n\n");
            }
            catch { }
            Debug.WriteLine($"[VelcoTranslate] Handled Dispatcher exception: {args.Exception.Message}");
            try
            {
                MessageBox.Show($"VelcoTranslate başlatılamadı:\n{args.Exception.Message}", "VelcoTranslate – Hata", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Debug.WriteLine($"[VelcoTranslate] Observed background task exception: {args.Exception.Message}");
            args.SetObserved();
        };
    }
}
