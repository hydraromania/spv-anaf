using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App;

public sealed partial class CompanyPickerWindow : Window
{
    private readonly ProfileStore _store = new();
    private readonly AppSettingsStore _settingsStore = new();
    private readonly ObservableCollection<CompanyProfile> _items = new();
    private IReadOnlyList<CompanyProfile> _all = new List<CompanyProfile>();

    public CompanyProfile? SelectedProfile { get; private set; }

    public CompanyPickerWindow()
    {
        InitializeComponent();
        CompaniesGrid.ItemsSource = _items;
        LoadProfiles();
        AutoOpenCheckBox.IsChecked = !_settingsStore.Load().AskAtStartup;
    }

    private void LoadProfiles()
    {
        _all = _store.LoadProfiles();
        ApplyFilter(SearchBox.Text);
    }

    private void ApplyFilter(string? text)
    {
        var term = (text ?? string.Empty).Trim();
        _items.Clear();
        var filtered = term.Length == 0
            ? _all
            : _all.Where(p => p.CUI.Contains(term, System.StringComparison.OrdinalIgnoreCase)
                           || p.Name.Contains(term, System.StringComparison.OrdinalIgnoreCase));
        foreach (var p in filtered)
            _items.Add(p);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        ApplyFilter(SearchBox.Text);

    private async void CertAuth_Click(object sender, RoutedEventArgs e)
    {
        var cert = CertificateAuthService.SelectCertificate();
        if (cert is null)
            return;
        var discovered = await CertificateAuthService.DiscoverCompaniesFromCertificateAsync(cert);
        foreach (var comp in discovered)
        {
            _store.SaveProfile(comp);
        }
        LoadProfiles();
        if (discovered.Count > 0)
        {
            MessageBox.Show($"Semnătură electronică prezentată cu succes: {discovered.Count} companii preluate din SPV.",
                "Semnătură electronică SPV", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private CompanyProfile? SelectedItem() => CompaniesGrid.SelectedItem as CompanyProfile;

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new CompanyProfileEditor(null, _store);
        if (dlg.ShowDialog() == true)
        {
            _store.SaveProfile(dlg.Profile);
            LoadProfiles();
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        var item = (sender as FrameworkElement)?.DataContext as CompanyProfile ?? SelectedItem();
        if (item is null)
            return;
        var originalCui = item.CUI;
        var originalSlug = item.Slug;
        var copy = new CompanyProfile
        {
            CUI = item.CUI,
            CNP = item.CNP,
            Name = item.Name,
            Slug = item.Slug,
            Environment = item.Environment,
            ClientId = item.ClientId,
            ClientSecret = item.ClientSecret,
            AccessToken = item.AccessToken,
            RefreshToken = item.RefreshToken,
            TokenExpiresAt = item.TokenExpiresAt,
            TokenType = item.TokenType,
            TokenLastSyncAt = item.TokenLastSyncAt,
            TokenLastError = item.TokenLastError,
            ApiBaseUrl = item.ApiBaseUrl,
            RedirectUri = item.RedirectUri,
            DownloadFolder = item.DownloadFolder,
            SubmitDocumentsFolder = item.SubmitDocumentsFolder,
            CertificateThumbprint = item.CertificateThumbprint,
            CertificateSubject = item.CertificateSubject
        };
        var dlg = new CompanyProfileEditor(copy, _store);
        if (dlg.ShowDialog() == true)
        {
            if (dlg.Profile.CUI != originalCui || dlg.Profile.Slug != originalSlug)
                _store.DeleteProfile(originalCui, originalSlug);
            _store.SaveProfile(dlg.Profile);
            LoadProfiles();
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var item = (sender as FrameworkElement)?.DataContext as CompanyProfile ?? SelectedItem();
        if (item is null)
            return;
        if (MessageBox.Show($"Ștergeți compania \"{item.Name}\" ({item.CUI})?",
                "Confirmare ștergere", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            _store.DeleteProfile(item.CUI, item.Slug);
            LoadProfiles();
        }
        catch (System.Exception ex)
        {
            MessageBox.Show($"Nu s-a putut șterge compania:\n{ex.Message}",
                "Eroare ștergere", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenSelected();

    private void CompaniesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void OpenSelected()
    {
        SelectedProfile = SelectedItem();
        if (SelectedProfile is null)
        {
            MessageBox.Show("Selectați o companie din listă.", "Alege compania",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var settings = _settingsStore.Load();
        settings.LastCompanyCUI = SelectedProfile.CUI;
        settings.AskAtStartup = !(AutoOpenCheckBox.IsChecked == true);
        _settingsStore.Save(settings);
        DialogResult = true;
    }
}

public sealed class CompanyProfileEditor : Window
{
    public CompanyProfile Profile { get; } = new();
    private readonly TextBox _cuiBox = new();
    private readonly TextBox _cnpBox = new();
    private readonly TextBox _nameBox = new();
    private readonly TextBox _slugBox = new() { IsReadOnly = true, Background = System.Windows.Media.Brushes.LightGray };
    private readonly ComboBox _envBox = new();
    private readonly TextBox _clientIdBox = new();
    private readonly TextBox _clientSecretBox = new();
    private readonly TextBox _accessTokenBox = new();
    private readonly TextBox _refreshTokenBox = new();
    private readonly TextBox _apiBaseUrlBox = new();
    private readonly TextBlock _tokenStatusText = new();
    private readonly ProfileStore? _store;

    public CompanyProfileEditor(CompanyProfile? profile, ProfileStore? store = null)
    {
        _store = store;
        Title = profile is null ? "Adaugă companie" : "Editează companie";
        Width = 580;
        Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;

        if (profile is not null)
        {
            Profile.CUI = profile.CUI;
            Profile.CNP = profile.CNP;
            Profile.Name = profile.Name;
            Profile.Slug = profile.Slug;
            Profile.Environment = profile.Environment;
            Profile.ClientId = profile.ClientId;
            Profile.ClientSecret = profile.ClientSecret;
            Profile.AccessToken = profile.AccessToken;
            Profile.RefreshToken = profile.RefreshToken;
            Profile.TokenExpiresAt = profile.TokenExpiresAt;
            Profile.TokenType = profile.TokenType;
            Profile.TokenLastSyncAt = profile.TokenLastSyncAt;
            Profile.TokenLastError = profile.TokenLastError;
            Profile.ApiBaseUrl = profile.ApiBaseUrl;
            Profile.RedirectUri = profile.RedirectUri;
            Profile.DownloadFolder = profile.DownloadFolder;
            Profile.SubmitDocumentsFolder = profile.SubmitDocumentsFolder;
            Profile.CertificateThumbprint = profile.CertificateThumbprint;
            Profile.CertificateSubject = profile.CertificateSubject;
        }
        else
        {
            Profile.Environment = "Producție";
        }

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110, GridUnitType.Pixel) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var row = 0;
        _cuiBox.Text = Profile.CUI;
        _cnpBox.Text = Profile.CNP;
        _nameBox.Text = Profile.Name;
        _slugBox.Text = Profile.Slug;
        _envBox.Items.Add("Producție");
        _envBox.Items.Add("Sandbox");
        _envBox.SelectedItem = Profile.Environment is "Producție" or "Sandbox" ? Profile.Environment : "Producție";
        _clientIdBox.Text = Profile.ClientId;
        _clientSecretBox.Text = Profile.ClientSecret;
        _accessTokenBox.Text = Profile.AccessToken;
        _refreshTokenBox.Text = Profile.RefreshToken;
        _apiBaseUrlBox.Text = Profile.ApiBaseUrl;

        root.Children.Add(Label("CUI:", row)); Grid.SetColumn(_cuiBox, 1); root.Children.Add(_cuiBox); Grid.SetRow(_cuiBox, row++);
        root.Children.Add(Label("CNP (PF):", row)); Grid.SetColumn(_cnpBox, 1); root.Children.Add(_cnpBox); Grid.SetRow(_cnpBox, row++);
        root.Children.Add(Label("Nume:", row)); Grid.SetColumn(_nameBox, 1); root.Children.Add(_nameBox); Grid.SetRow(_nameBox, row++);
        root.Children.Add(Label("Slug:", row)); Grid.SetColumn(_slugBox, 1); root.Children.Add(_slugBox); Grid.SetRow(_slugBox, row++);
        root.Children.Add(Label("Mediu:", row)); Grid.SetColumn(_envBox, 1); root.Children.Add(_envBox); Grid.SetRow(_envBox, row++);
        root.Children.Add(Label("ClientId:", row)); Grid.SetColumn(_clientIdBox, 1); root.Children.Add(_clientIdBox); Grid.SetRow(_clientIdBox, row++);
        root.Children.Add(Label("ClientSecret:", row)); Grid.SetColumn(_clientSecretBox, 1); root.Children.Add(_clientSecretBox); Grid.SetRow(_clientSecretBox, row++);
        root.Children.Add(Label("AccessToken:", row)); Grid.SetColumn(_accessTokenBox, 1); root.Children.Add(_accessTokenBox); Grid.SetRow(_accessTokenBox, row++);
        root.Children.Add(Label("RefreshToken:", row)); Grid.SetColumn(_refreshTokenBox, 1); root.Children.Add(_refreshTokenBox); Grid.SetRow(_refreshTokenBox, row++);
        root.Children.Add(Label("ApiBaseUrl (opțional):", row)); Grid.SetColumn(_apiBaseUrlBox, 1); root.Children.Add(_apiBaseUrlBox); Grid.SetRow(_apiBaseUrlBox, row++);

        var tokenRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 4) };
        var generateTokenBtn = new Button
        {
            Content = "Generează token",
            MinWidth = 140,
            Padding = new Thickness(12, 6, 12, 6),
            Style = (Style)Application.Current.FindResource("Button.Primary")
        };
        _tokenStatusText.VerticalAlignment = VerticalAlignment.Center;
        _tokenStatusText.Margin = new Thickness(10, 0, 0, 0);
        _tokenStatusText.TextWrapping = TextWrapping.Wrap;
        _tokenStatusText.FontSize = 11;
        _tokenStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
        _tokenStatusText.Text = $"Status: {Profile.TokenStatus}";

        generateTokenBtn.Click += async (_, _) =>
        {
            Profile.CUI = _cuiBox.Text.Trim();
            Profile.CNP = _cnpBox.Text.Trim();
            Profile.Name = _nameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(Profile.CUI) || string.IsNullOrWhiteSpace(Profile.Name))
            {
                MessageBox.Show("Completați CUI și Nume înainte de a genera tokenul.", "Validare",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Profile.Slug = _slugBox.Text;
            Profile.Environment = (string)_envBox.SelectedItem!;
            Profile.ClientId = _clientIdBox.Text.Trim();
            Profile.ClientSecret = _clientSecretBox.Text.Trim();
            Profile.ApiBaseUrl = _apiBaseUrlBox.Text.Trim();

            var clientStore = new AnafClientStore();
            clientStore.Load();
            clientStore.ApplyTo(Profile);

            var redirect = string.IsNullOrWhiteSpace(Profile.RedirectUri)
                ? AnafOAuthService.DefaultRedirectUri
                : Profile.RedirectUri;

            generateTokenBtn.IsEnabled = false;
            _tokenStatusText.Text = "Se deschide autorizarea OAuth2 ANAF…";
            try
            {
                var oauth = new AnafOAuthService(App.HttpClient);
                var store = _store ?? new ProfileStore();
                var ok = await oauth.AuthorizeInteractiveAsync(Profile, store, redirect);
                if (ok)
                {
                    _clientIdBox.Text = Profile.ClientId;
                    _clientSecretBox.Text = Profile.ClientSecret;
                    _accessTokenBox.Text = Profile.AccessToken;
                    _refreshTokenBox.Text = Profile.RefreshToken;
                    _tokenStatusText.Text = $"Token generat ({Profile.TokenStatus}).";
                }
                else
                {
                    _tokenStatusText.Text = "Generare token anulată.";
                }
            }
            catch (System.Exception ex)
            {
                _tokenStatusText.Text = $"Eroare: {ex.Message}";
                MessageBox.Show($"Nu s-a putut genera tokenul:\n{ex.Message}",
                    "Generează token", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                generateTokenBtn.IsEnabled = true;
            }
        };

        tokenRow.Children.Add(generateTokenBtn);
        tokenRow.Children.Add(_tokenStatusText);
        Grid.SetColumnSpan(tokenRow, 2);
        Grid.SetRow(tokenRow, row++);
        root.Children.Add(tokenRow);

        _cuiBox.TextChanged += (_, _) => RecomputeSlug();
        _nameBox.TextChanged += (_, _) => RecomputeSlug();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Salvează", MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Anulează", MinWidth = 90, IsCancel = true };
        save.Click += (_, _) =>
        {
            Profile.CUI = _cuiBox.Text.Trim();
            Profile.CNP = _cnpBox.Text.Trim();
            Profile.Name = _nameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(Profile.CUI) || string.IsNullOrWhiteSpace(Profile.Name))
            {
                MessageBox.Show("CUI și Nume sunt obligatorii.", "Validare", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Profile.Slug = _slugBox.Text;
            Profile.Environment = (string)_envBox.SelectedItem!;
            Profile.ClientId = _clientIdBox.Text.Trim();
            Profile.ClientSecret = _clientSecretBox.Text.Trim();
            Profile.AccessToken = _accessTokenBox.Text.Trim();
            Profile.RefreshToken = _refreshTokenBox.Text.Trim();
            Profile.ApiBaseUrl = _apiBaseUrlBox.Text.Trim();
            DialogResult = true;
            Close();
        };
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Grid.SetColumnSpan(buttons, 2);
        Grid.SetRow(buttons, row + 2);

        RecomputeSlug();
        Content = root;
    }

    private static System.Windows.Controls.Label Label(string text, int row)
    {
        var label = new System.Windows.Controls.Label { Content = text, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(label, row);
        return label;
    }

    private void RecomputeSlug()
    {
        var cui = _cuiBox.Text.Trim();
        var name = _nameBox.Text.Trim();
        var clean = string.Join("-", name.Split(new[] { ' ', '\t', '\r', '\n' }, System.StringSplitOptions.RemoveEmptyEntries)
            .Select(p => new string(p.Where(char.IsLetterOrDigit).ToArray())))
            .ToLowerInvariant();
        if (clean.Length > 40)
            clean = clean[..40];
        _slugBox.Text = string.IsNullOrEmpty(clean) ? cui : $"{clean}-{cui}";
    }
}
