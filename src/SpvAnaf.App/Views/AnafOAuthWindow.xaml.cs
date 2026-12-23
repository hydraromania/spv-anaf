using System;
using System.Linq;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace SpvAnaf.App.Views;

public partial class AnafOAuthWindow : Window
{
    public string? AuthCode { get; private set; }
    private readonly string redirectUri;
    private bool _handled;
    private string? _lastLoggedUrl;

    public AnafOAuthWindow(string url, string redirectUri)
    {
        InitializeComponent();
        this.redirectUri = redirectUri.TrimEnd('/');
        Loaded += async (_, _) => await InitializeBrowserAsync(url);
    }

    private async System.Threading.Tasks.Task InitializeBrowserAsync(string url)
    {
        try
        {
            await Browser.EnsureCoreWebView2Async();
            Browser.Visibility = Visibility.Visible;
            StatusText.Visibility = Visibility.Collapsed;

            // Folosim NavigationStarting pentru a prinde redirect-ul ÎNAINTE să apară eroarea de "Connection Refused"
            Browser.CoreWebView2.NavigationStarting += CoreWebView2_NavigationStarting;
            Browser.CoreWebView2.SourceChanged += CoreWebView2_SourceChanged;
            Browser.CoreWebView2.NavigationCompleted += (_, _) => Progress.Visibility = Visibility.Collapsed;

            Browser.Source = new Uri(url);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Eroare la inițializarea browserului: {ex.Message}", "Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        Progress.Visibility = Visibility.Visible;
        if (CheckUrl(e.Uri))
            e.Cancel = true;
    }

    private void CoreWebView2_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (Browser.Source is not null)
            CheckUrl(Browser.Source.ToString());
    }

    private bool CheckUrl(string url)
    {
        if (_handled || string.IsNullOrWhiteSpace(url)) return false;

        if (!string.Equals(url, _lastLoggedUrl, StringComparison.Ordinal))
        {
            _lastLoggedUrl = url;
            try
            {
                var logPath = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SPV_ANAF", "oauth_debug.log");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(logPath)!);
                System.IO.File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] URL: {url}\n");
            }
            catch { }
        }

        if (!IsRedirectCallback(url))
            return false;

        if (url.Contains("code=", StringComparison.OrdinalIgnoreCase))
        {
            var code = ExtractQueryParam(url, "code");
            if (!string.IsNullOrWhiteSpace(code))
            {
                _handled = true;
                AuthCode = code;
                DialogResult = true;
                Close();
                return true;
            }
        }
        else if (url.Contains("error=", StringComparison.OrdinalIgnoreCase))
        {
            _handled = true;
            var error = ExtractQueryParam(url, "error") ?? "unknown";
            var desc = ExtractQueryParam(url, "error_description");
            var msg = string.Equals(error, "access_denied", StringComparison.OrdinalIgnoreCase)
                ? "ANAF a refuzat autorizarea (error=access_denied).\n\n" +
                  "Verificați:\n" +
                  "1. Certificatul digital selectat este asociat acestui client_id în portalul ANAF (logincert.anaf.ro).\n" +
                  $"2. Redirect URI configurat în aplicația ANAF este exact: {redirectUri}"
                : $"ANAF a returnat eroarea OAuth: {error}" + (string.IsNullOrWhiteSpace(desc) ? string.Empty : $"\n{desc}");
            MessageBox.Show(msg, "Eroare autorizare OAuth2 ANAF", MessageBoxButton.OK, MessageBoxImage.Warning);
            DialogResult = false;
            Close();
            return true;
        }
        return false;
    }

    private bool IsRedirectCallback(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var current) &&
            Uri.TryCreate(redirectUri, UriKind.Absolute, out var expected))
        {
            return string.Equals(current.Scheme, expected.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.Host, expected.Host, StringComparison.OrdinalIgnoreCase)
                && current.Port == expected.Port
                && string.Equals(current.AbsolutePath.TrimEnd('/'), expected.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }
        return url.Contains("code=", StringComparison.OrdinalIgnoreCase)
            || url.Contains("error=", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractQueryParam(string url, string name)
    {
        try
        {
            var uri = new Uri(url);
            var query = uri.Query.TrimStart('?');
            if (string.IsNullOrWhiteSpace(query)) return null;

            return query.Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .Where(p => p.Length == 2 && Uri.UnescapeDataString(p[0]).Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(p => Uri.UnescapeDataString(p[1]))
                .FirstOrDefault();
        }
        catch { return null; }
    }
}
