using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Interacțiune pentru EtransportView.xaml: lista notificărilor e-Transport (UIT, dată, tip,
/// stare, transportator, CUI/CIF, nr. vehicul, perioadă), sincronizare cu ANAF (lista),
/// interogare organizator (info), verificare stareMesaj și export JSON/CSV în
/// downloads\etransport\YYYY-MM\.
/// </summary>
public sealed partial class EtransportView : ViewBase
{
    private SyncService? _sync;
    private AnafEtransportClient? _client;

    private readonly List<EtransportRow> _all = new();
    private readonly ObservableCollection<EtransportRow> _rows = new();

    public EtransportView() : base()
    {
        InitializeComponent();
        EtransportGrid.ItemsSource = _rows;
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _sync = new SyncService(store, profile, App.HttpClient);
        _client = new AnafEtransportClient(App.HttpClient, profile);
        CuiOpBox.Text = profile.CUI;
        RefreshData();
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null)
            return;

        _all.Clear();
        foreach (var notification in Store.LoadEtransportNotifications(Profile.CUI, Profile.Slug))
            _all.Add(new EtransportRow(notification));

        PopulateStareFilter();
        ApplyFilters();
    }

    private void PopulateStareFilter()
    {
        var previous = (StareFilter.SelectedItem as StareFilterItem)?.Value;
        StareFilter.Items.Clear();
        StareFilter.Items.Add(new StareFilterItem("Toate stările", null));

        foreach (var stare in _all
                 .Select(row => row.Stare)
                 .Where(value => value.Length > 0)
                 .Distinct(StringComparer.OrdinalIgnoreCase)
                 .OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
        {
            StareFilter.Items.Add(new StareFilterItem(stare, stare));
        }

        StareFilter.SelectedIndex = 0;
        if (previous is not null)
        {
            var match = StareFilter.Items.OfType<StareFilterItem>()
                .FirstOrDefault(item => string.Equals(item.Value, previous, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                StareFilter.SelectedItem = match;
        }
    }

    private void ApplyFilters()
    {
        var stareFilter = (StareFilter.SelectedItem as StareFilterItem)?.Value;
        var terms = ParseTerms(SearchBox.Text);

        var filtered = _all.Where(row =>
        {
            if (!string.IsNullOrEmpty(stareFilter) &&
                !string.Equals(row.Stare, stareFilter, StringComparison.OrdinalIgnoreCase))
                return false;

            if (terms.Length > 0)
            {
                var text = row.SearchableText;
                foreach (var term in terms)
                {
                    if (CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, term,
                            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) < 0)
                        return false;
                }
            }

            return true;
        }).ToList();

        _rows.Clear();
        foreach (var row in filtered)
            _rows.Add(row);

        StatusText.Text = $"{filtered.Count} notificări e-Transport (din {_all.Count}).";
        EtransportGrid.SelectedItem = null;
        UpdateActionButtons();
    }

    private static string[] ParseTerms(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return Array.Empty<string>();
        return search.Split(new[] { ' ', '\t' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        ApplyFilters();
    }

    private void ResetFilters_Click(object sender, RoutedEventArgs e)
    {
        StareFilter.SelectedIndex = 0;
        SearchBox.Text = string.Empty;
        ApplyFilters();
    }

    private void EtransportGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        var row = EtransportGrid.SelectedItem as EtransportRow;
        StatusButton.IsEnabled = row is not null && row.Id.Length > 0;
    }

    private async void UploadXml_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
            return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Alege fișierul XML al declarației de transport",
            Filter = "XML e-Transport (*.xml)|*.xml|Toate fișierele (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            UploadXmlButton.IsEnabled = false;
            StatusText.Text = "Upload notificare e-Transport în curs...";
            var xml = await File.ReadAllTextAsync(dialog.FileName);
            var version = VersionBox.SelectedIndex switch
            {
                1 => 1,
                2 => 2,
                _ => (int?)null
            };
            var (id, raw) = await _client.UploadNotificationAsync(xml, version);

            StatusText.Text = id.Length > 0
                ? $"Notificare trimisă. index_incarcare: {id} — verifică starea cu „Verifică stareMesaj”."
                : "Notificare trimisă (ANAF nu a returnat index_incarcare).";
            ShowTextDialog("e-Transport — răspuns upload",
                string.IsNullOrWhiteSpace(raw) ? "(răspuns gol)" : raw);
            ReportStatus?.Invoke(StatusText.Text);
        }
        catch (Exception ex) when (SyncService.IsAuthError(ex))
        {
            StatusText.Text = $"Eroare token OAuth2: {ex.Message}";
            RequestAuthRedirect?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare upload e-Transport: {ex.Message}";
            MessageBox.Show(ex.Message, "Upload e-Transport", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UploadXmlButton.IsEnabled = true;
        }
    }

        private async void SyncList_Click(object sender, RoutedEventArgs e)
    {
        if (_sync is null)
            return;

        SyncButton.IsEnabled = false;
        try
        {
            StatusText.Text = "Sincronizare e-Transport (lista) în curs...";
            var result = await _sync.SyncEtransportAsync();
            if (result.AuthFailed)
            {
                StatusText.Text = "Token OAuth2 invalid/expirat — se redirecționează către Setări SPV / OAuth.";
                RequestAuthRedirect?.Invoke();
                return;
            }
            RefreshData();
            StatusText.Text = $"e-Transport sincronizat: {result.EtransportNew} notificări noi.";
            ReportStatus?.Invoke(StatusText.Text);
        }
        catch (Exception ex) when (SyncService.IsAuthError(ex))
        {
            StatusText.Text = $"Eroare token OAuth2: {ex.Message}";
            RequestAuthRedirect?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare sincronizare e-Transport: {ex.Message}";
            MessageBox.Show(ex.Message, "Sincronizare e-Transport", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SyncButton.IsEnabled = true;
        }
    }

    private async void QueryInfo_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
            return;

        var cuiOp = CuiOpBox.Text.Trim();
        if (cuiOp.Length == 0)
        {
            StatusText.Text = "Introdu CUI-ul organizatorului (cui_op).";
            return;
        }

        try
        {
            StatusText.Text = "Interogare organizator (info) în curs...";
            var result = await _client.GetInfoAsync(
                cuiOp,
                CuiDeclBox.Text.Trim(),
                UitBox.Text.Trim(),
                RefDeclBox.Text.Trim());

            StatusText.Text = $"Info organizator: {result.Count} înregistrări.";
            ShowTextDialog("e-Transport — info organizator", result.RawJson);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare interogare info: {ex.Message}";
            MessageBox.Show(ex.Message, "Interogare organizator (info)", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void CheckStatus_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null || EtransportGrid.SelectedItem is not EtransportRow row)
            return;

        if (row.Id.Length == 0)
        {
            StatusText.Text = "Notificarea selectată nu are id_incarcare.";
            return;
        }

        try
        {
            StatusText.Text = "Verificare stareMesaj în curs...";
            var status = await _client.GetMessageStatusAsync(row.Id);

            if (status.Stare.Length > 0 && !string.Equals(status.Stare, row.Stare, StringComparison.OrdinalIgnoreCase))
            {
                row.Notification.Stare = status.Stare;
                row.Notification.Status = status.Stare;
                if (Profile is not null && Store is not null)
                    Store.SaveEtransportNotifications(Profile.CUI, Profile.Slug,
                        _all.Select(item => item.Notification).ToList());
                ApplyFilters();
            }

            var sb = new StringBuilder();
            sb.AppendLine($"ID încarcare: {status.Id}");
            sb.AppendLine($"Stare: {status.Stare}");
            sb.AppendLine($"ExecutionStatus: {status.ExecutionStatus}");
            if (status.Errors.Count > 0)
            {
                sb.AppendLine("Erori:");
                foreach (var error in status.Errors)
                    sb.AppendLine($"- {error}");
            }

            sb.AppendLine();
            sb.AppendLine(status.RawJson);

            StatusText.Text = $"Stare mesaj: {status.Stare}";
            ShowTextDialog($"e-Transport — stareMesaj {status.Id}", sb.ToString());
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare verificare stareMesaj: {ex.Message}";
            MessageBox.Show(ex.Message, "Verifică stareMesaj", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null || _rows.Count == 0)
        {
            StatusText.Text = "Nu există notificări de exportat.";
            return;
        }

        try
        {
            var directory = GetEtransportExportDirectory();
            var path = Path.Combine(directory, $"etransport-{Profile.CUI}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            var payload = _rows.Select(row => row.Notification).ToList();
            File.WriteAllText(path,
                JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));

            StatusText.Text = $"Export JSON salvat: {path}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare export JSON: {ex.Message}";
            MessageBox.Show(ex.Message, "Export JSON", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null || _rows.Count == 0)
        {
            StatusText.Text = "Nu există notificări de exportat.";
            return;
        }

        try
        {
            var directory = GetEtransportExportDirectory();
            var path = Path.Combine(directory, $"etransport-{Profile.CUI}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

            var sb = new StringBuilder();
            sb.AppendLine("UIT;Data;Tip;Stare;Transportator;CUI;NrVehicul;Perioada;IdIncarcare");
            foreach (var row in _rows)
            {
                sb.AppendLine(string.Join(';', new[]
                {
                    Csv(row.Uit),
                    Csv(row.DataDisplay),
                    Csv(row.MessageType),
                    Csv(row.Stare),
                    Csv(row.Transportator),
                    Csv(row.Cif),
                    Csv(row.NumarVehicul),
                    Csv(row.Perioada),
                    Csv(row.Id)
                }));
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            StatusText.Text = $"Export CSV salvat: {path}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare export CSV: {ex.Message}";
            MessageBox.Show(ex.Message, "Export CSV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string GetEtransportExportDirectory()
    {
        var downloadsRoot = Store!.GetDownloadsDirectory(Profile!.CUI, Profile.Slug);
        var directory = Path.Combine(downloadsRoot, "etransport", DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Contains(';') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
            return '"' + text.Replace("\"", "\"\"") + '"';
        return text;
    }

    private sealed class StareFilterItem(string label, string? value)
    {
        public string Label { get; } = label;
        public string? Value { get; } = value;
        public override string ToString() => Label;
    }

    private sealed class EtransportRow
    {
        public EtransportRow(EtransportNotification notification)
        {
            Notification = notification;
        }

        public EtransportNotification Notification { get; }
        public string Id => string.IsNullOrWhiteSpace(Notification.Id)
            ? Notification.MessageId
            : Notification.Id;
        public string Uit => Notification.Uit;
        public string MessageType => Notification.MessageType;
        public string Stare => string.IsNullOrWhiteSpace(Notification.Stare)
            ? Notification.Status
            : Notification.Stare;
        public string Transportator => Notification.Transportator;
        public string Cif => string.IsNullOrWhiteSpace(Notification.Cif)
            ? Notification.Cui
            : Notification.Cif;
        public string NumarVehicul => Notification.NumarVehicul;
        public string Perioada => Notification.Perioada;
        public string DataDisplay => FormatData(Notification.Data);

        public string SearchableText =>
            $"{Id} {Uit} {DataDisplay} {MessageType} {Stare} {Transportator} {Cif} {NumarVehicul} {Perioada}";

        private static string FormatData(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            var value = raw.Trim();
            if (DateTime.TryParseExact(value, "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed))
                return parsed.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            return value;
        }
    }
}
