using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace SpvAnaf.Tests;

internal static class WpfTestHost
{
    private static readonly Dispatcher Dispatcher = CreateDispatcher();

    private static Dispatcher CreateDispatcher()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            EnsureApplication();
            ready.Set();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    private static void EnsureApplication()
    {
        if (Application.Current is null)
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        var app = Application.Current!;
        if (!app.Resources.MergedDictionaries.Any(d => d.Source?.OriginalString.Contains("Themes.xaml", StringComparison.OrdinalIgnoreCase) == true))
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/SPV_ANAF;component/Resources/Themes.xaml", UriKind.Absolute)
            });
        }

        if (!app.Resources.MergedDictionaries.Any(d => d.Source?.OriginalString.Contains("Icons.xaml", StringComparison.OrdinalIgnoreCase) == true))
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/SPV_ANAF;component/Resources/Icons.xaml", UriKind.Absolute)
            });
        }
    }

    public static void RunSta(Action action)
    {
        Exception? failure = null;
        Dispatcher.Invoke(() =>
        {
            try
            {
                EnsureApplication();
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        if (failure is not null)
            throw failure;
    }
}
