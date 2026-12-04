using Microsoft.UI.Xaml;
using Serilog;

namespace MediaFileOrganizer.App;

public partial class App : Application
{
    private Window? window;

    public App()
    {
        string logDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaFileOrganizer",
            "logs");
        Directory.CreateDirectory(logDirectory);

        Serilog.Debugging.SelfLog.Enable(message => System.Diagnostics.Trace.WriteLine(message));
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(logDirectory, "app-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: 5 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                shared: true)
            .CreateLogger();

        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Information("Application starting; metadata inspection, folder preview, and verified copy/move operations");
        window = new MainWindow();
        window.Closed += OnWindowClosed;
        window.Activate();
    }

    private static void OnWindowClosed(object sender, WindowEventArgs args)
    {
        Log.Information("Application closing");
        Log.CloseAndFlush();
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        // Exception messages can contain personal file paths; record only the type.
        Log.Fatal("Unhandled UI exception: {ExceptionType}", args.Exception.GetType().FullName);
        Log.CloseAndFlush();
    }
}
