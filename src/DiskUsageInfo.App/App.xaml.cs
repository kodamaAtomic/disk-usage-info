using System.Windows;

namespace DiskUsageInfo.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.ToString(), "予期しないエラー", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
    }
}
