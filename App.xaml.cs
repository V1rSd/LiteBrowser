using System;
using System.IO;
using System.Windows;

namespace LiteBrowser
{
    public partial class App : Application
    {
        public App()
        {
            // Если браузер падает при запуске — покажем причину и запишем в crash.log
            DispatcherUnhandledException += (_, e) =>
            {
                Report(e.Exception);
                e.Handled = true;
                Shutdown(1);
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Report(e.ExceptionObject as Exception);
        }

        static void Report(Exception? ex)
        {
            string text = ex?.ToString() ?? "Неизвестная ошибка";
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiteBrowser");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "crash.log"), text);
            }
            catch { }
            MessageBox.Show(text, "Lite Browser — ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
