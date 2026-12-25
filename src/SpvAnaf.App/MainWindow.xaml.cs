using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;
using SpvAnaf.App.Views;
using ViewBase = SpvAnaf.App.Views.ViewBase;

namespace SpvAnaf.App;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly CompanyProfile _profile;
    private readonly ProfileStore _store;
    private readonly HttpClient _httpClient;
    private readonly AppSettingsStore _settingsStore;
    private SyncService? _sync;
    private CancellationTokenSource? _syncCts;
    private readonly DispatcherTimer? _autoSyncTimer;
    private readonly Dictionary<string, ViewBase> _views = new();
    private ViewBase? _currentView;

    private static readonly (string Title, string Icon, string ColorKey, Func<ViewBase> Factory)[] Sections =
    {
        ("Dashboard", "Icon.Dashboard", "Brush.Brand", () => new DashboardView()),
        ("Facturi primite", "Icon.Download", "Brush.Success", () => new InvoicesView(false)),
        ("Facturi trimise", "Icon.Upload", "Brush.Info", () => new InvoicesView(true)),
        ("Documente SPV", "Icon.File", "Brush.Purple", () => new DocumentsView()),
        ("e-Transport", "Icon.Truck", "Brush.Orange", () => new EtransportView()),
        ("FIȘA ROL", "Icon.FisaRol", "Brush.Purple", () => new FisaRolView()),
        ("Trimite Documente", "Icon.Upload", "Brush.Teal", () => new SubmitDocumentsView()),
        ("Solicitări SPV", "Icon.List", "Brush.Info", () => new RequestsView()),
        ("Mesaje SPV", "Icon.Message", "Brush.Purple", () => new MessagesView()),
        ("Backup", "Icon.Archive", "Brush.Teal", () => new DownloadsView()),
        ("Setări aplicație", "Icon.Settings", "Brush.TextSecondary", () => new AppSettingsView()),
        ("Despre", "Icon.Info", "Brush.Brand", () => new AboutView()),
    };

    /// <summary>Element vizual pentru meniul lateral: pictogramă colorată + text.</summary>
    private static FrameworkElement BuildSidebarItem(string iconKey, string colorKey, string title)
    {
        var icon = new System.Windows.Shapes.Path
        {
            Data = (Geometry)Application.Current.FindResource(iconKey),
            StrokeThickness = 1.6,
            Stretch = Stretch.Uniform,
            Width = 18,
            Height = 18,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        icon.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, colorKey);
        var text = new TextBlock
        {
            Text = title,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        text.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(icon);
        panel.Children.Add(text);
        return panel;
    }

    public MainWindow(CompanyProfile profile, ProfileStore store, HttpClient httpClient, AppSettingsStore settingsStore)
    {
        _profile = profile;
        _store = store;
        _httpClient = httpClient;
        _settingsStore = settingsStore;

        InitializeComponent();

        Title = $"SPV_ANAF — {_profile.Name} ({_profile.CUI})";
        CompanyNameText.Text = $"{_profile.Name} ({_profile.CUI})";
        EnvironmentText.Text = _profile.Environment;
        SetTokenBadge(_profile.TokenStatus);

        _sync = new SyncService(_store, _profile, _httpClient);

        foreach (var (title, icon, colorKey, factory) in Sections)
        {
            var btn = new Button
            {
                Content = BuildSidebarItem(icon, colorKey, title),
                Tag = title,
                Style = (Style)FindResource("Sidebar.Button")
            };
            btn.Click += (_, _) => Navigate(title, factory);
            Sidebar.Children.Add(btn);
        }

        var settings = _settingsStore.Load();
        if (settings.AutoSyncMinutes > 0)
        {
            _autoSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(settings.AutoSyncMinutes) };
            _autoSyncTimer.Tick += async (_, _) => await SyncSilentlyAsync();
            _autoSyncTimer.Start();
        }

        Navigate("Dashboard", () => new DashboardView());

        // Reînnoire automată a tokenului expirat (fără browser) la pornire.
        // Prima autentificare se face manual din Setări SPV / OAuth.
        if (_profile.NeedsTokenRenewal && !string.IsNullOrWhiteSpace(_profile.RefreshToken))
        {
            _ = EnsureTokenAsync();
        }
    }

    private async Task EnsureTokenAsync()
    {
        try
        {
            var oauth = new AnafOAuthService(_httpClient);
            if (!string.IsNullOrWhiteSpace(_profile.RefreshToken))
            {
                await oauth.RefreshAsync(_profile, _store);
                SetTokenBadge(_profile.TokenStatus);
                return;
            }

            // Prima autentificare: browser + captură cod pe localhost (sau cod introdus manual).
            var redirect = string.IsNullOrWhiteSpace(_profile.RedirectUri)
                ? AnafOAuthService.DefaultRedirectUri
                : _profile.RedirectUri;
            if (await oauth.AuthorizeInteractiveAsync(_profile, _store, redirect))
                SetTokenBadge(_profile.TokenStatus);
        }
        catch (Exception ex)
        {
            _profile.TokenLastError = ex.Message;
            // Butonul „Inițiază autentificare OAuth2” din setări rămâne disponibil.
        }
    }

    private void Navigate(string title, Func<ViewBase> factory)
    {
        if (!_views.TryGetValue(title, out var view))
        {
            view = factory();
            view.SetContext(_profile, _store);
            view.RequestAuthRedirect = () => Dispatcher.Invoke(() =>
            {
                StatusText.Text = "Token OAuth2 invalid/lipsă — redirecționat către Setări SPV / OAuth.";
                Navigate("Setări SPV / OAuth", () => new CompanySettingsView());
            });
            view.ReportStatus = msg => Dispatcher.Invoke(() => StatusText.Text = msg);
            _views[title] = view;
        }
        view.RefreshData();
        ViewHost.Content = view;
        _currentView = view;
        foreach (Button btn in Sidebar.Children.OfType<Button>())
        {
            var isActive = (string?)btn.Tag == title;
            btn.Style = isActive
                ? (Style)FindResource("Sidebar.Button.Active")
                : (Style)FindResource("Sidebar.Button");
            var accent = btn.Template.FindName("Accent", btn) as Border;
            if (accent is not null)
            {
                var sectionColor = Sections.FirstOrDefault(s => s.Title == title).ColorKey ?? "Brush.Accent";
                accent.Background = isActive
                    ? (Brush)FindResource(sectionColor)
                    : Brushes.Transparent;
            }
        }
        _ = view.OnNavigatedToAsync();
    }

    private void SetTokenBadge(string status)
    {
        var key = status switch
        {
            "Valid" => "Brush.Success",
            "Expirat" or "Expiră în 10 zile" => "Brush.Alert",
            _ => "Brush.Border",
        };
        TokenBadge.Background = (Brush)FindResource(key);
        TokenBadgeText.Text = status;
    }

    /// <summary>Reîmprospătează antetul după modificarea profilului (setări companie).</summary>
    public void RefreshHeader()
    {
        Title = $"SPV_ANAF — {_profile.Name} ({_profile.CUI})";
        CompanyNameText.Text = $"{_profile.Name} ({_profile.CUI})";
        EnvironmentText.Text = _profile.Environment;
        SetTokenBadge(_profile.TokenStatus);
        StatusText.Text = string.Empty;
    }

    /// <summary>Navighează programatic la o secțiune (folosit de Dashboard quick links).</summary>
    public void NavigateToSection(string sectionTitle)
    {
        var section = Sections.FirstOrDefault(s => s.Title == sectionTitle);
        if (section.Factory != null)
        {
            Navigate(sectionTitle, section.Factory);
        }
    }

    private async Task SyncSilentlyAsync()
    {
        if (_sync is null) return;
        _syncCts?.Cancel();
        _syncCts = new CancellationTokenSource();
        try
        {
            var token = _syncCts.Token;
            await Task.Run(() => _sync.SyncSpvAsync(cancellationToken: token), token);
            await Task.Run(() => _sync.SyncEtransportAsync(cancellationToken: token), token);
            _currentView?.RefreshData();
            StatusText.Text = "Sincronizare automată finalizată.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare sincronizare automată: {ex.Message}";
        }
        finally
        {
            if (_syncCts is not null) _syncCts = null;
        }
    }

    private void ChangeCompany_Click(object sender, RoutedEventArgs e)
    {
        _autoSyncTimer?.Stop();
        var picker = new CompanyPickerWindow();
        if (picker.ShowDialog() == true && picker.SelectedProfile is { } selected)
        {
            var fresh = _store.LoadProfile(selected.CUI, selected.Slug);
            if (fresh is not null)
            {
                SwitchTo(fresh);
            }
        }
        else
        {
            _autoSyncTimer?.Start();
        }
    }

    public void ReloadAfterRestore()
    {
        var reloaded = _store.LoadProfile(_profile.CUI, _profile.Slug)
            ?? _store.LoadProfiles().FirstOrDefault();
        if (reloaded is not null)
            SwitchTo(reloaded);
    }

    private void SwitchTo(CompanyProfile profile)
    {
        _profile.CUI = profile.CUI;
        _profile.Name = profile.Name;
        _profile.Slug = profile.Slug;
        _profile.Environment = profile.Environment;
        _profile.ClientId = profile.ClientId;
        _profile.ClientSecret = profile.ClientSecret;
        _profile.AccessToken = profile.AccessToken;
        _profile.RefreshToken = profile.RefreshToken;
        _profile.TokenExpiresAt = profile.TokenExpiresAt;
        _profile.TokenType = profile.TokenType;
        _profile.TokenLastSyncAt = profile.TokenLastSyncAt;
        _profile.TokenLastError = profile.TokenLastError;
        _profile.ApiBaseUrl = profile.ApiBaseUrl;
        _profile.RedirectUri = profile.RedirectUri;
        _profile.DownloadFolder = profile.DownloadFolder;

        new AnafClientStore().ApplyTo(_profile);

        _sync = new SyncService(_store, _profile, _httpClient);

        Title = $"SPV_ANAF — {_profile.Name} ({_profile.CUI})";
        CompanyNameText.Text = $"{_profile.Name} ({_profile.CUI})";
        EnvironmentText.Text = _profile.Environment;
        SetTokenBadge(_profile.TokenStatus);

        foreach (var view in _views.Values)
        {
            view.SetContext(_profile, _store);
        }
        _currentView?.RefreshData();

        var settings = _settingsStore.Load();
        if (settings.AutoSyncMinutes > 0)
        {
            _autoSyncTimer?.Start();
        }
    }
}
