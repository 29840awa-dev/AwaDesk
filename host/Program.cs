using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using AwaDesk.Core;

namespace AwaDesk;

public static class Program
{
    private const string MutexName = "AwaDesk_SingleInstance_v1";

    [STAThread]
    public static void Main(string[] args)
    {
        using var mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            return;
        }

        var app = new System.Windows.Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        AppController? controller = null;

        app.DispatcherUnhandledException += (_, e) =>
        {
            LogCrash("DispatcherUnhandledException", e.Exception);
            e.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                LogCrash("AppDomainUnhandledException", ex);
            }
        };

        app.Startup += async (_, _) =>
        {
            try
            {
                controller = new AppController(app.Dispatcher, args);
                await controller.StartAsync();
            }
            catch (Exception ex)
            {
                LogCrash("StartupException", ex);
                app.Shutdown(1);
            }
        };

        app.Exit += (_, _) =>
        {
            try { controller?.Dispose(); } catch { }
        };

        app.Run();
    }

    private static void LogCrash(string source, Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AwaDesk",
                "logs");
            Directory.CreateDirectory(dir);
            string logPath = Path.Combine(dir, "crash.log");
            string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {source}: {ex}\r\n\r\n";
            File.AppendAllText(logPath, entry, new UTF8Encoding(false));
        }
        catch { }
    }
}
