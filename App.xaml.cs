using System;
using System.Windows;
using System.Windows.Threading;

namespace VectorStudioLite
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += App_DispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        }

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            MessageBox.Show(
                $"An unexpected interface error occurred, but Vector Studio Lite recovered safely.\n\nDetails: {e.Exception.Message}",
                "Safe Recovery Guard",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            e.Handled = true;
        }

        private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
            {
                MessageBox.Show(
                    $"A background engine error occurred.\n\nDetails: {ex.Message}",
                    "Engine Guard",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }
}
