using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Bază comună pentru paginile din shell. Primește contextul companiei active
/// și se reîmprospătează la navigare / după sincronizare.
/// </summary>
public abstract class ViewBase : UserControl
{
    protected ViewBase() { }

    protected ViewBase(string title)
    {
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold
        });
        Content = panel;
    }

    protected CompanyProfile? Profile { get; private set; }
    protected ProfileStore? Store { get; private set; }
    public Action? RequestAuthRedirect { get; set; }
    public Action<string>? ReportStatus { get; set; }

    public virtual void SetContext(CompanyProfile profile, ProfileStore store)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(store);
        Profile = profile;
        Store = store;
    }

    public virtual void RefreshData()
    {
    }

    public virtual System.Threading.Tasks.Task OnNavigatedToAsync() => System.Threading.Tasks.Task.CompletedTask;

    /// <summary>Afișează un text read-only într-o fereastră modală (detalii API, JSON, erori).</summary>
    protected static void ShowTextDialog(string title, string text)
    {
        var window = new Window
        {
            Title = title,
            Width = 820,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow,
            Content = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                AcceptsReturn = true,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(8),
                Background = (Brush)Application.Current.FindResource("Brush.Surface")!,
                Foreground = (Brush)Application.Current.FindResource("Brush.TextPrimary")!,
                BorderBrush = (Brush)Application.Current.FindResource("Brush.Border")!,
                BorderThickness = new Thickness(1)
            }
        };
        window.ShowDialog();
    }
}
