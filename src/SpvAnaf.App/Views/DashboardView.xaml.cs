using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>Dashboard modern cu KPI-uri, grafice scalate relativ, acțiuni rapide și jurnal activitate.</summary>
public sealed partial class DashboardView : ViewBase
{
    private SyncService? _sync;

    public DashboardView() : base()
    {
        InitializeComponent();
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _sync = new SyncService(store, profile, App.HttpClient);
        RefreshData();
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null)
            return;

        var received = Store.LoadReceivedInvoices(Profile.CUI, Profile.Slug);
        var sent = Store.LoadSentInvoices(Profile.CUI, Profile.Slug);
        var messages = Store.LoadMessages(Profile.CUI, Profile.Slug);
        var etransport = Store.LoadEtransportNotifications(Profile.CUI, Profile.Slug);
        var requests = Store.LoadRequestHistory(Profile.CUI, Profile.Slug);

        var now = DateTime.Now;
        var receivedThisMonth = received.Where(i => IsCurrentMonth(i.IssueDate, now)).ToList();
        var sentThisMonth = sent.Where(i => IsCurrentMonth(i.IssueDate, now)).ToList();
        var unreadCount = messages.Count(m => !m.IsRead);
        var alertTypes = new[] { "POPRIRE", "EROARE", "SOMATIE" };
        var alerts = messages.Count(m => alertTypes.Any(t => m.MessageType.Contains(t, StringComparison.OrdinalIgnoreCase)));
        var etransportThisMonth = etransport.Count(e => IsCurrentMonth(e.Data, now));

        CardReceivedTotal.Text = received.Count.ToString(CultureInfo.InvariantCulture);
        CardReceivedMonth.Text = $"luna curentă: {receivedThisMonth.Count}";
        CardReceivedAmount.Text = $"total lună: {receivedThisMonth.Sum(i => i.TotalAmount ?? 0m):N2} RON";

        CardSentTotal.Text = sent.Count.ToString(CultureInfo.InvariantCulture);
        CardSentMonth.Text = $"luna curentă: {sentThisMonth.Count}";
        CardSentAmount.Text = $"total lună: {sentThisMonth.Sum(i => i.TotalAmount ?? 0m):N2} RON";

        CardUnread.Text = unreadCount.ToString(CultureInfo.InvariantCulture);
        CardAlerts.Text = $"alerte: {alerts}";
        CardMessagesTotal.Text = $"total mesaje: {messages.Count}";

        CardEtransport.Text = etransport.Count.ToString(CultureInfo.InvariantCulture);
        CardEtransportMonth.Text = $"luna curentă: {etransportThisMonth}";

        var downloadedReq = requests.Count(r => r.Status == "Descărcată");
        var errorReq = requests.Count(r => r.Status.Contains("Eroare", StringComparison.OrdinalIgnoreCase));
        CardRequestsTotal.Text = requests.Count.ToString(CultureInfo.InvariantCulture);
        CardRequestsDetails.Text = $"descărcate: {downloadedReq} | erori: {errorReq}";

        CardLastSync.Text = DateTimeOffset.TryParse(Profile.TokenLastSyncAt, out var lastSync)
            ? lastSync.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
            : (string.IsNullOrWhiteSpace(Profile.TokenLastSyncAt) ? "Niciodată" : Profile.TokenLastSyncAt);

        var recentMsgCount = messages.Count(m =>
            DateTimeOffset.TryParse(m.CreatedAt, out var dt) && dt > DateTimeOffset.Now.AddDays(-7));
        CardLastSyncDetails.Text = $"{recentMsgCount} mesaje noi în ultimele 7 zile";

        CardTokenStatus.Text = Profile.TokenStatus;
        CardTokenExpires.Text = string.IsNullOrWhiteSpace(Profile.TokenExpiresAt)
            ? "fără expirare salvată"
            : $"Expiră: {(DateTimeOffset.TryParse(Profile.TokenExpiresAt, out var exp) ? exp.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : Profile.TokenExpiresAt)}";

        var downloadsDir = Store.GetDownloadsDirectory(Profile.CUI, Profile.Slug);
        var files = Directory.Exists(downloadsDir)
            ? Directory.EnumerateFiles(downloadsDir, "*", SearchOption.AllDirectories).ToList()
            : new List<string>();
        var totalBytes = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
        CardDownloadsSpace.Text = FormatBytes(totalBytes);
        CardDownloadsCount.Text = $"{files.Count} fișiere";

        CompanyBadge.Text = Profile.Name;
        CompanyCuiText.Text = $"CUI: {Profile.CUI}";
        CompanyTypeText.Text = Profile.IsPersoanaFizica ? "Persoană Fizică (PF)" : "Persoană Juridică (PJ)";
        CompanyEnvText.Text = Profile.Environment;
        CompanyCertText.Text = string.IsNullOrWhiteSpace(Profile.CertificateSubject)
            ? "Certificat: neselectat"
            : $"Certificat: {Profile.CertificateSubject}";

        LoadMonthlyChart(received, sent);
        LoadMessageTypesChart(messages);
        LoadDailyTotals(received, sent);

        var log = Store.ReadSyncLog(Profile.CUI, Profile.Slug);
        var lines = log.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var recent = lines.Reverse().Take(18).Reverse();
        JournalText.Text = lines.Length == 0 ? "Nu există încă înregistrări în jurnalul de sincronizare." : string.Join(Environment.NewLine, recent);
    }

    private static bool IsCurrentMonth(string? dateText, DateTime now) =>
        DateTime.TryParse(dateText, out var d) && d.Year == now.Year && d.Month == now.Month;

    private void LoadMonthlyChart(List<SpvInvoice> received, List<SpvInvoice> sent)
    {
        var now = DateTime.Now;
        var raw = new List<(string Label, int Rec, int Sent)>();
        for (int i = 5; i >= 0; i--)
        {
            var monthDate = now.AddMonths(-i);
            var monthLabel = monthDate.ToString("MMM yyyy", new CultureInfo("ro-RO"));
            var rec = received.Count(inv => DateTime.TryParse(inv.IssueDate, out var d) && d.Year == monthDate.Year && d.Month == monthDate.Month);
            var snt = sent.Count(inv => DateTime.TryParse(inv.IssueDate, out var d) && d.Year == monthDate.Year && d.Month == monthDate.Month);
            raw.Add((monthLabel, rec, snt));
        }

        var maxTotal = Math.Max(1, raw.Max(x => x.Rec + x.Sent));
        var chartData = new ObservableCollection<MonthlyChartItem>();
        foreach (var (label, rec, snt) in raw)
        {
            var total = rec + snt;
            chartData.Add(new MonthlyChartItem
            {
                Month = label,
                ReceivedCount = rec,
                SentCount = snt,
                Total = total,
                ReceivedWidth = new GridLength(rec, GridUnitType.Star),
                SentWidth = new GridLength(snt, GridUnitType.Star),
                RemainingWidth = new GridLength(Math.Max(0, maxTotal - total), GridUnitType.Star),
                ReceivedTooltip = $"Primite: {rec}",
                SentTooltip = $"Trimise: {snt}"
            });
        }
        MonthlyChartPanel.ItemsSource = chartData;
    }

    private void LoadMessageTypesChart(List<SpvMessage> messages)
    {
        var typeGroups = messages
            .GroupBy(m => string.IsNullOrWhiteSpace(m.MessageType) ? "(fără tip)" : m.MessageType)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .ToList();

        var maxCount = typeGroups.Count > 0 ? typeGroups.Max(g => g.Count()) : 1;
        var chartData = new ObservableCollection<MessageTypeChartItem>();
        foreach (var group in typeGroups)
        {
            var count = group.Count();
            chartData.Add(new MessageTypeChartItem
            {
                Type = group.Key,
                Count = count,
                BarLength = new GridLength(count, GridUnitType.Star),
                RemainderLength = new GridLength(Math.Max(0, maxCount - count), GridUnitType.Star),
                Tooltip = $"{group.Key}: {count} mesaje"
            });
        }
        MessageTypesChart.ItemsSource = chartData;
    }

    private void LoadDailyTotals(List<SpvInvoice> received, List<SpvInvoice> sent)
    {
        var now = DateTime.Now;
        var raw = new List<(string Label, decimal Rec, decimal Sent)>();
        var grandReceived = 0m;
        var grandSent = 0m;

        for (int i = 29; i >= 0; i--)
        {
            var day = now.AddDays(-i).Date;
            var rec = received.Where(inv => DateTime.TryParse(inv.IssueDate, out var d) && d.Date == day).Sum(inv => inv.TotalAmount ?? 0m);
            var snt = sent.Where(inv => DateTime.TryParse(inv.IssueDate, out var d) && d.Date == day).Sum(inv => inv.TotalAmount ?? 0m);
            grandReceived += rec;
            grandSent += snt;
            raw.Add((day.ToString("dd.MM", new CultureInfo("ro-RO")), rec, snt));
        }

        var maxTotal = Math.Max(1m, raw.Max(x => x.Rec + x.Sent));
        var chartData = new ObservableCollection<DailyTotalsItem>();
        foreach (var (label, rec, snt) in raw)
        {
            var total = rec + snt;
            chartData.Add(new DailyTotalsItem
            {
                Day = label,
                ReceivedTotal = $"{rec:N2} RON",
                SentTotal = $"{snt:N2} RON",
                ReceivedWidth = new GridLength((double)rec, GridUnitType.Star),
                SentWidth = new GridLength((double)snt, GridUnitType.Star),
                RemainingWidth = new GridLength((double)Math.Max(0m, maxTotal - total), GridUnitType.Star),
                ReceivedTooltip = $"Primite: {rec:N2} RON",
                SentTooltip = $"Trimise: {snt:N2} RON"
            });
        }

        DailyTotalsPanel.ItemsSource = chartData;
        DailyTotalsGrandTotal.Text = $"Total 30 de zile: primite {grandReceived:N2} RON | trimise {grandSent:N2} RON";
    }

    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < sizes.Length - 1)
        {
            size /= 1024;
            order++;
        }
        return $"{size:0.##} {sizes[order]}";
    }

    private async void SyncMessagesSpv_Click(object sender, RoutedEventArgs e)
    {
        if (_sync is null) return;
        try
        {
            SetSyncButtonsEnabled(false);
            StatusText.Text = "Sincronizare Mesaje SPV (certificat) în curs…";
            var result = await _sync.SyncSpvMessagesOnlyAsync(cancellationToken: default);
            StatusText.Text = $"Mesaje SPV sincronizate: {result.MessagesNew} noi din {result.MessagesFetched} citite.";
            ReportStatus?.Invoke(StatusText.Text);
            RefreshData();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare Mesaje SPV: {ex.Message}";
            MessageBox.Show(ex.Message, "Mesaje SPV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetSyncButtonsEnabled(true);
        }
    }

    private async void SyncEfactura_Click(object sender, RoutedEventArgs e)
    {
        if (_sync is null) return;
        try
        {
            SetSyncButtonsEnabled(false);
            StatusText.Text = "Sincronizare e-Factura în curs…";
            var result = await _sync.SyncEfacturaAsync(cancellationToken: default);
            StatusText.Text = $"e-Factura sincronizat: {result.InvoicesNew} facturi noi ({result.MessagesFetched} citite).";
            ReportStatus?.Invoke(StatusText.Text);
            RefreshData();
        }
        catch (Exception ex) when (SyncService.IsAuthError(ex))
        {
            StatusText.Text = $"Eroare token OAuth2: {ex.Message}";
            RequestAuthRedirect?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare e-Factura: {ex.Message}";
            MessageBox.Show(ex.Message, "e-Factura", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetSyncButtonsEnabled(true);
        }
    }

    private async void SyncEtransport_Click(object sender, RoutedEventArgs e)
    {
        if (_sync is null) return;
        try
        {
            SetSyncButtonsEnabled(false);
            StatusText.Text = "Sincronizare e-Transport în curs…";
            var result = await _sync.SyncEtransportAsync(cancellationToken: default);
            if (result.AuthFailed)
            {
                StatusText.Text = "Token OAuth2 invalid/expirat — se redirecționează către Setări SPV / OAuth.";
                RequestAuthRedirect?.Invoke();
                return;
            }
            StatusText.Text = $"e-Transport sincronizat: {result.EtransportNew} notificări noi.";
            ReportStatus?.Invoke(StatusText.Text);
            RefreshData();
        }
        catch (Exception ex) when (SyncService.IsAuthError(ex))
        {
            StatusText.Text = $"Eroare token OAuth2: {ex.Message}";
            RequestAuthRedirect?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare e-Transport: {ex.Message}";
            MessageBox.Show(ex.Message, "e-Transport", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetSyncButtonsEnabled(true);
        }
    }

    private void SetSyncButtonsEnabled(bool enabled)
    {
        SyncButtonMessages.IsEnabled = enabled;
        SyncButtonEfactura.IsEnabled = enabled;
        SyncButtonEtransport.IsEnabled = enabled;
        RefreshAllButton.IsEnabled = enabled;
    }

    private void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        if (_sync is null) return;
        _ = RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        if (_sync is null) return;
        try
        {
            SetSyncButtonsEnabled(false);
            StatusText.Text = "Reîmprospătare completă în curs…";

            await _sync.SyncSpvMessagesOnlyAsync(cancellationToken: default);
            await _sync.SyncEfacturaAsync(cancellationToken: default);
            await _sync.SyncEtransportAsync(cancellationToken: default);

            RefreshData();
            StatusText.Text = "Reîmprospătare completă finalizată.";
            ReportStatus?.Invoke(StatusText.Text);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare reîmprospătare: {ex.Message}";
        }
        finally
        {
            SetSyncButtonsEnabled(true);
        }
    }

    private void ViewFullLog_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        var log = Store.ReadSyncLog(Profile.CUI, Profile.Slug);
        var window = new Window
        {
            Title = "Log complet sincronizare",
            Width = 900,
            Height = 600,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow,
            Content = new TextBox
            {
                Text = log,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Padding = new Thickness(8),
                Background = (Brush)Application.Current.FindResource("Brush.Surface")!,
                Foreground = (Brush)Application.Current.FindResource("Brush.TextPrimary")!,
                BorderBrush = (Brush)Application.Current.FindResource("Brush.Border")!,
                BorderThickness = new Thickness(1)
            }
        };
        window.ShowDialog();
    }

    private void GoToReceivedInvoices_Click(object sender, RoutedEventArgs e) => NavigateTo("Facturi primite");
    private void GoToSentInvoices_Click(object sender, RoutedEventArgs e) => NavigateTo("Facturi trimise");
    private void GoToDocuments_Click(object sender, RoutedEventArgs e) => NavigateTo("Documente SPV");
    private void GoToFisaRol_Click(object sender, RoutedEventArgs e) => NavigateTo("FIȘA ROL");
    private void GoToSubmitDocuments_Click(object sender, RoutedEventArgs e) => NavigateTo("Trimite Documente");
    private void GoToRequests_Click(object sender, RoutedEventArgs e) => NavigateTo("Solicitări SPV");
    private void GoToEtransport_Click(object sender, RoutedEventArgs e) => NavigateTo("e-Transport");
    private void GoToMessages_Click(object sender, RoutedEventArgs e) => NavigateTo("Mesaje SPV");
    private void GoToBackup_Click(object sender, RoutedEventArgs e) => NavigateTo("Backup");
    private void GoToAppSettings_Click(object sender, RoutedEventArgs e) => NavigateTo("Setări aplicație");

    private void NavigateTo(string sectionTitle)
    {
        if (Application.Current.MainWindow is MainWindow main)
            main.NavigateToSection(sectionTitle);
    }

    public sealed class MonthlyChartItem
    {
        public string Month { get; set; } = "";
        public int ReceivedCount { get; set; }
        public int SentCount { get; set; }
        public int Total { get; set; }
        public GridLength ReceivedWidth { get; set; }
        public GridLength SentWidth { get; set; }
        public GridLength RemainingWidth { get; set; }
        public string ReceivedTooltip { get; set; } = "";
        public string SentTooltip { get; set; } = "";
    }

    public sealed class MessageTypeChartItem
    {
        public string Type { get; set; } = "";
        public int Count { get; set; }
        public GridLength BarLength { get; set; }
        public GridLength RemainderLength { get; set; }
        public string Tooltip { get; set; } = "";
    }

    public sealed class DailyTotalsItem
    {
        public string Day { get; set; } = "";
        public string ReceivedTotal { get; set; } = "";
        public string SentTotal { get; set; } = "";
        public GridLength ReceivedWidth { get; set; }
        public GridLength SentWidth { get; set; }
        public GridLength RemainingWidth { get; set; }
        public string ReceivedTooltip { get; set; } = "";
        public string SentTooltip { get; set; } = "";
    }
}
