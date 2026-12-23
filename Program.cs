using System.Windows;
using Application = System.Windows.Application;

namespace Keyzx;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose
        };

        app.Run(new MainWindow());
    }
}
