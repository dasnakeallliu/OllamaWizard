using System.Windows;
using System.Windows.Threading;

namespace OllamaAutoSetup;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"An unexpected error occurred:\n\n{e.Exception.Message}",
            "Ollama Auto Setup Error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
