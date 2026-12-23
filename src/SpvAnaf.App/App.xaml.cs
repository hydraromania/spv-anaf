using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Windows;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    public static AppSettingsStore SettingsStore { get; private set; } = null!;
    public static ProfileStore ProfileStore { get; private set; } = null!;
    public static HttpClient HttpClient { get; } = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Handler global pentru excepții neîndreptate pe UI thread (previne "Not Responding" și crash-uri silențioase).
        DispatcherUnhandledException += (s, args) =>
        {
            LogException(args.Exception, "DispatcherUnhandledException");
            MessageBox.Show($"Eroare neașteptată: {args.Exception.Message}\n\nDetaliile au fost salvate în jurnal.", "Eroare aplicație", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogException(ex, "AppDomain.UnhandledException");
        };

        // Tema persistență (citită din %APPDATA%\SPV_ANAF\app.json de ThemeService).
        _ = ThemeService.Current;

        SettingsStore = new AppSettingsStore();
        ProfileStore = new ProfileStore();
        var settings = SettingsStore.Load();

        // Credențialele OAuth2 (client_id / client_secret) sunt setate automat la nivel
        // de aplicație și propagate pe toate profilurile de companie.
        var clientStore = new AnafClientStore();
        clientStore.Load();
        foreach (var existing in ProfileStore.LoadProfiles())
        {
            clientStore.ApplyTo(existing);
            ProfileStore.SaveProfile(existing);
        }

        // Prima pornire: cerem semnătura electronică și preluăm companiile direct din SPV.
        if (ProfileStore.LoadProfiles().Count == 0)
        {
            var cert = CertificateAuthService.SelectCertificate();
            if (cert is not null)
            {
                var discovered = await CertificateAuthService.DiscoverCompaniesFromCertificateAsync(cert);
                foreach (var comp in discovered)
                {
                    ProfileStore.SaveProfile(comp);
                }
            }
        }

        if (!settings.AskAtStartup &&
            !string.IsNullOrWhiteSpace(settings.LastCompanyCUI))
        {
            var profile = ProfileStore.LoadProfiles()
                .FirstOrDefault(p => p.CUI == settings.LastCompanyCUI);
            if (profile is not null)
            {
                OpenMainWindow(profile);
                return;
            }
        }

        var picker = new CompanyPickerWindow();
        if (picker.ShowDialog() == true && picker.SelectedProfile is { } selected)
        {
            OpenMainWindow(selected);
        }
        else
        {
            Shutdown();
        }
    }

    private static void LogException(Exception ex, string source)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SPV_ANAF", "app_errors.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath, $"{DateTimeOffset.Now:O} [{source}] {ex}\n\n");
        }
        catch { /* best effort */ }
    }

    private void OpenMainWindow(CompanyProfile profile)
    {
        var window = new MainWindow(profile, ProfileStore, HttpClient, SettingsStore);
        window.Closed += (_, _) => Shutdown();
        window.Show();
    }
}
