using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Interaction logic for CompanySettingsView.xaml
/// Ecran de configurare SPV/OAuth2: formular în stânga, procedura de autorizare în dreapta.
/// </summary>
public sealed partial class CompanySettingsView : ViewBase
{
    public CompanySettingsView()
    {
        InitializeComponent();
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);

        if (Profile is null) return;

        // Credențialele aplicației completează automat valorile lipsă.
        var clientStore = new AnafClientStore();
        clientStore.Load();
        clientStore.ApplyTo(Profile);

        CuiBox.Text = Profile.CUI;
        CuiBox.IsReadOnly = !string.IsNullOrWhiteSpace(Profile.CUI);
        NameBox.Text = Profile.Name;

        var env = string.IsNullOrWhiteSpace(Profile.Environment) ? "Producție" : Profile.Environment;
        EnvBox.SelectedIndex = env.Contains("test", StringComparison.OrdinalIgnoreCase)
            || env.Contains("sandbox", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        ApiBaseUrlBox.Text = string.IsNullOrWhiteSpace(Profile.ApiBaseUrl)
            ? "https://api.anaf.ro/prod/FCTEL/rest"
            : Profile.ApiBaseUrl;
        RedirectUriBox.Text = string.IsNullOrWhiteSpace(Profile.RedirectUri)
            ? AnafOAuthService.DefaultRedirectUri
            : Profile.RedirectUri;
        DownloadFolderBox.Text = Profile.DownloadFolder;

        UpdateTokenBox();
        UpdateTokenStatus();
        TestResultText.Text = string.Empty;
    }

    public override void RefreshData()
    {
        // Setările se citesc/salvă explicit; nu este necesară reîncărcare automată.
    }

    private void UpdateTokenBox()
    {
        var token = Profile?.AccessToken ?? string.Empty;
        TokenBox.Text = string.IsNullOrWhiteSpace(token)
            ? "Niciun token. Folosiți butonul „Inițiază autentificare OAuth2”."
            : token;
    }

    private void UpdateTokenStatus()
    {
        if (Profile is null) return;
        var status = Profile.TokenStatus;
        var expires = string.IsNullOrWhiteSpace(Profile.TokenExpiresAt)
            ? string.Empty
            : $" — expiră la {Profile.TokenExpiresAt}";
        TokenStatusText.Text = $"Stare token: {status}{expires}";
        TokenStatusText.Foreground = status == "Valid"
            ? (Brush)FindResource("Brush.Success")
            : status == "Lipsă"
                ? (Brush)FindResource("Brush.TextSecondary")
                : (Brush)FindResource("Brush.Alert");
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Alege folderul de descărcări",
            InitialDirectory = string.IsNullOrWhiteSpace(DownloadFolderBox.Text)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : DownloadFolderBox.Text
        };
        if (dialog.ShowDialog() == true)
            DownloadFolderBox.Text = dialog.FolderName;
    }

    private async void Authorize_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        ApplyToProfile(Profile);

        if (string.IsNullOrWhiteSpace(Profile.ClientId) || string.IsNullOrWhiteSpace(Profile.ClientSecret))
        {
            SetStatus("Client ID și Client Secret sunt necesari pentru autentificarea OAuth2.", false);
            return;
        }

        AuthorizeButton.IsEnabled = false;
        SetStatus("Se așteaptă autorizarea în browser…", null);
        try
        {
            var oauth = new AnafOAuthService(App.HttpClient);
            var ok = await oauth.AuthorizeInteractiveAsync(Profile, Store, RedirectUriBox.Text);
            if (ok)
            {
                SetStatus("Autentificare OAuth2 finalizată cu succes.", true);
                UpdateTokenBox();
                UpdateTokenStatus();
                if (Window.GetWindow(this) is MainWindow main) main.RefreshHeader();
            }
            else
            {
                SetStatus("Autentificarea a fost anulată.", false);
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Eroare la autentificare: {ex.Message}", false);
        }
        finally
        {
            AuthorizeButton.IsEnabled = true;
        }
    }

    private async void RefreshToken_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        ApplyToProfile(Profile);

        if (string.IsNullOrWhiteSpace(Profile.RefreshToken))
        {
            SetStatus("Nu există refresh token — folosiți mai întâi „Inițiază autentificare OAuth2”.", false);
            return;
        }

        RefreshTokenButton.IsEnabled = false;
        SetStatus("Se reînnoiește tokenul…", null);
        try
        {
            await new AnafOAuthService(App.HttpClient).RefreshAsync(Profile, Store);
            SetStatus("Token reîmprospătat cu succes.", true);
            UpdateTokenBox();
            UpdateTokenStatus();
            if (Window.GetWindow(this) is MainWindow main) main.RefreshHeader();
        }
        catch (Exception ex)
        {
            SetStatus($"Eroare la reînnoirea tokenului: {ex.Message}", false);
        }
        finally
        {
            RefreshTokenButton.IsEnabled = true;
        }
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        ApplyToProfile(Profile);

        TestButton.IsEnabled = false;
        SetStatus("Se testează conexiunea cu ANAF SPV…", null);
        try
        {
            var client = new AnafSpvClient(App.HttpClient, Profile, Store);
            var ok = await client.TestConnectionAsync();
            SetStatus(ok
                ? "Conexiune ANAF SPV: OK — tokenul este valid."
                : "Conexiune ANAF SPV: eșuată. Verificați mediul, Client ID / Secret și tokenurile.",
                ok);
        }
        catch (Exception ex)
        {
            SetStatus($"Eroare: {ex.Message}", false);
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        ApplyToProfile(Profile);

        if (string.IsNullOrWhiteSpace(Profile.CUI))
        {
            SetStatus("CUI-ul este obligatoriu.", false);
            return;
        }
        if (string.IsNullOrWhiteSpace(Profile.Name))
        {
            SetStatus("Numele companiei este obligatoriu.", false);
            return;
        }

        Store.SaveProfile(Profile);
        SetStatus("Profil salvat cu succes.", true);

        if (Window.GetWindow(this) is MainWindow main)
            main.RefreshHeader();
    }

    private void ApplyToProfile(CompanyProfile p)
    {
        p.Name = NameBox.Text ?? string.Empty;
        p.Environment = (EnvBox.SelectedItem as ComboBoxItem)?.Content as string ?? "Producție";
        p.ApiBaseUrl = ApiBaseUrlBox.Text ?? string.Empty;
        p.RedirectUri = RedirectUriBox.Text ?? string.Empty;
        p.DownloadFolder = DownloadFolderBox.Text ?? string.Empty;
    }

    private void SetStatus(string message, bool? ok)
    {
        TestResultText.Text = message;
        TestResultText.Foreground = ok switch
        {
            true => (Brush)FindResource("Brush.Success"),
            false => (Brush)FindResource("Brush.Alert"),
            _ => (Brush)FindResource("Brush.TextSecondary"),
        };
    }
}
