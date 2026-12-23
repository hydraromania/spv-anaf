using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Interaction logic for AppSettingsView.xaml
/// </summary>
public sealed partial class AppSettingsView : ViewBase
{
    private const int MinSyncIntervalDays = 1;
    private const int MaxSyncIntervalDays = 60;

    public AppSettingsStore? SettingsStore { get; set; }

    public AppSettingsView()
    {
        InitializeComponent();
        LoadSettings();
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        UpdateTokenStatus();
    }

    private AppSettingsStore ResolveStore() => SettingsStore ?? App.SettingsStore;

    private void LoadSettings()
    {
        AppSettings settings;
        try
        {
            settings = ResolveStore().Load();
        }
        catch
        {
            settings = new AppSettings();
        }

        ThemeBox.SelectedIndex = settings.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        AskAtStartupBox.IsChecked = settings.AskAtStartup;
        SyncIntervalDaysBox.Text = settings.SyncIntervalDays.ToString(CultureInfo.InvariantCulture);
        AutoSyncMinutesBox.Text = settings.AutoSyncMinutes.ToString(CultureInfo.InvariantCulture);
        var asmVer = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
        VersionText.Text = $"Versiune {asmVer ?? settings.Version ?? "1.0.1"}";
        StatusText.Text = string.Empty;
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedItem is not ComboBoxItem item) return;
        var mode = (item.Content as string) == "Dark"
            ? SpvAnaf.App.Services.ThemeMode.Dark
            : SpvAnaf.App.Services.ThemeMode.Light;
        ThemeService.Apply(mode); // aplică instant (DynamicResource) și persistă în app.json
    }

    private void DigitsOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !int.TryParse(e.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
    }

    private void SyncIntervalDaysBox_LostFocus(object sender, RoutedEventArgs e) =>
        Clamp(SyncIntervalDaysBox, MinSyncIntervalDays, MaxSyncIntervalDays);

    private void AutoSyncMinutesBox_LostFocus(object sender, RoutedEventArgs e) =>
        Clamp(AutoSyncMinutesBox, 0, null);

    private static void Clamp(TextBox box, int? min, int? max)
    {
        if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return;
        if (min is { } lo && value < lo) { value = lo; box.Text = value.ToString(CultureInfo.InvariantCulture); }
        if (max is { } hi && value > hi) { value = hi; box.Text = value.ToString(CultureInfo.InvariantCulture); }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var store = ResolveStore();
        var settings = store.Load();

        settings.AskAtStartup = AskAtStartupBox.IsChecked == true;
        settings.SyncIntervalDays = ParseClamped(SyncIntervalDaysBox.Text, MinSyncIntervalDays, MaxSyncIntervalDays, settings.SyncIntervalDays);
        settings.AutoSyncMinutes = ParseClamped(AutoSyncMinutesBox.Text, 0, null, settings.AutoSyncMinutes);
        settings.Theme = ThemeService.Current.ToString();

        try
        {
            store.Save(settings);
            StatusText.Text = "Setările au fost salvate.";
            StatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Brand")!;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare la salvare: {ex.Message}";
            StatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Alert")!;
        }
    }

    private static int ParseClamped(string? text, int? min, int? max, int fallback)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return fallback;
        if (min is { } lo && value < lo) value = lo;
        if (max is { } hi && value > hi) value = hi;
        return value;
    }

    private void BackupDb_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Salvează backup bază de date SPV_ANAF",
            Filter = "Arhivă ZIP (*.zip)|*.zip",
            FileName = $"SPV_ANAF_backup_{DateTime.Now:yyyyMMdd_HHmm}.zip",
            DefaultExt = ".zip"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            DatabaseBackupService.CreateBackup(dialog.FileName);
            StatusText.Text = $"Backup creat cu succes: {dialog.FileName}";
            StatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Success")!;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare la backup: {ex.Message}";
            StatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Alert")!;
        }
    }

    private void RestoreDb_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Selectează backup SPV_ANAF pentru restaurare",
            Filter = "Arhivă ZIP (*.zip)|*.zip"
        };
        if (dialog.ShowDialog() != true) return;

        var confirm = MessageBox.Show(
            "Restaurarea va suprascrie companiile, mesajele, facturile și setările curente cu cele din arhivă. Continui?",
            "Confirmare Restore DB",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            DatabaseBackupService.RestoreBackup(dialog.FileName);
            LoadSettings();
            if (Window.GetWindow(this) is MainWindow main)
                main.ReloadAfterRestore();

            StatusText.Text = "Baza de date a fost restaurată și reîncărcată.";
            StatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Success")!;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare la restaurare: {ex.Message}";
            StatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Alert")!;
        }
    }

    // ============ AUTENTIFICARE OAUTH2 (întegrotă din Setări SPV / OAuth) ============
    private async void Authorize_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null) return;
        try
        {
            AuthorizeButton.IsEnabled = false;
            var oauth = new AnafOAuthService(App.HttpClient);
            var redirect = string.IsNullOrWhiteSpace(Profile.RedirectUri)
                ? AnafOAuthService.DefaultRedirectUri
                : Profile.RedirectUri;
            if (await oauth.AuthorizeInteractiveAsync(Profile, Store!, redirect))
            {
                TokenStatusText.Text = $"Token OAuth2 activ — {Profile.TokenStatus}";
                TokenStatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Success")!;
                StatusText.Text = "Autentificare OAuth2 finalizată cu succes.";
                if (Window.GetWindow(this) is MainWindow main)
                    main.RefreshHeader();
            }
            else
            {
                TokenStatusText.Text = "Autentificare OAuth2 anulată sau eșuată.";
                TokenStatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Alert")!;
            }
        }
        catch (Exception ex)
        {
            TokenStatusText.Text = $"Eroare autentificare: {ex.Message}";
            TokenStatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Alert")!;
        }
        finally
        {
            AuthorizeButton.IsEnabled = true;
        }
    }

    private async void RefreshToken_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        try
        {
            RefreshTokenButton.IsEnabled = false;
            var oauth = new AnafOAuthService(App.HttpClient);
            if (!string.IsNullOrWhiteSpace(Profile.RefreshToken))
            {
                await oauth.RefreshAsync(Profile, Store);
                TokenStatusText.Text = $"Token reîmprospătāt — {Profile.TokenStatus}";
                TokenStatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Success")!;
                StatusText.Text = "Token OAuth2 reîmprospătāt.";
                if (Window.GetWindow(this) is MainWindow main)
                    main.RefreshHeader();
            }
            else
            {
                TokenStatusText.Text = "Nu există refresh token salvat. Folosiți „Inițiează autentificare OAuth2”.";
                TokenStatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Alert")!;
            }
        }
        catch (Exception ex)
        {
            TokenStatusText.Text = $"Eroare refresh token: {ex.Message}";
            TokenStatusText.Foreground = (Brush)Application.Current.FindResource("Brush.Alert")!;
        }
        finally
        {
            RefreshTokenButton.IsEnabled = true;
        }
    }

    private void UpdateTokenStatus()
    {
        if (Profile is null) return;
        TokenStatusText.Text = $"Token OAuth2: {Profile.TokenStatus}";
        TokenStatusText.Foreground = Profile.TokenStatus == "Valid"
            ? (Brush)Application.Current.FindResource("Brush.Success")!
            : (Brush)Application.Current.FindResource("Brush.Alert")!;
    }
}
