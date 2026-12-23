using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>Dashboard modern cu KPI-uri, grafice vizuale, acțiuni rapide și jurnal activitate.</summary>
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

        var now = DateTime.Now;
        var receivedTotal = received.Count;
        var receivedThisMonth = received.Count(i =>
        {
            if (!DateTime.TryParse(i.IssueDate, out var d)) return false;
            return d.Year == now.Year && d.Month == now.Month;
        });
        var sentTotal = sent.Count;
        var sentThisMonth = sent.Count(i =>
        {
            if (!DateTime.TryParse(i.IssueDate, out var d)) return false;
            return d.Year == now.Year && d.Month == now.Month;
        });
        var unreadCount = messages.Count(m => !m.IsRead);
        var alertTypes = new[] { "POPRIRE", "EROARE", "SOMATIE" };
        var alerts = messages.Count(m => alertTypes.Any(t => m.MessageType.Contains(t, StringComparison.OrdinalIgnoreCase)));
        var etransportTotal = etransport.Count;
        var etransportThisMonth = etransport.Count(e =>
        {
            if (!DateTime.TryParse(e.Data, out var d)) return false;
            return d.Year == now.Year && d.Month == now.Month;
        });

        CardReceivedTotal.Text = receivedTotal.ToString();
        CardReceivedMonth.Text = $"luna curentă: {receivedThisMonth}";
        CardSentTotal.Text = sentTotal.ToString();
        CardSentMonth.Text = $"luna curentă: {sentThisMonth}";
        CardUnread.Text = unreadCount.ToString();
        CardAlerts.Text = $"alerte: {alerts}";
        CardUnreadCount.Text = $"necitite: {unreadCount}";
        CardEtransport.Text = etransportTotal.ToString();
        CardEtransportMonth.Text = $"luna curentă: {etransportThisMonth}";
        CardLastSync.Text = string.IsNullOrWhiteSpace(Profile.TokenLastSyncAt)
            ? "Niciodată"
            : Profile.TokenLastSyncAt;
        
        // Detalii ultima sincronizare
        var lastSyncMsgCount = messages.Count(m => 
            DateTimeOffset.TryParse(m.CreatedAt, out var dt) && dt > DateTimeOffset.Now.AddDays(-7));
        CardLastSyncDetails.Text = $"{lastSyncMsgCount} mesaje noi în ultimele 7 zile";

        CardTokenStatus.Text = Profile.TokenStatus;
        CardTokenExpires.Text = string.IsNullOrWhiteSpace(Profile.TokenExpiresAt)
            ? ""
            : $"Expiră: {(DateTimeOffset.TryParse(Profile.TokenExpiresAt, out var exp) ? exp.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : Profile.TokenExpiresAt)}";

        var downloadsDir = Store.GetDownloadsDirectory(Profile.CUI, Profile.Slug);
        var files = Directory.Exists(downloadsDir)
            ? Directory.EnumerateFiles(downloadsDir, "*", SearchOption.AllDirectories).ToList()
            : new List<string>();
        var totalBytes = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
        CardDownloadsSpace.Text = FormatBytes(totalBytes);
        CardDownloadsCount.Text = $"{files.Count} fișiere";

        // Company status
        CompanyBadge.Text = $"{Profile.Name} ({Profile.CUI})";
        CompanyCuiText.Text = Profile.CUI;
        CompanyTypeText.Text = Profile.IsPersoanaFizica ? "Persoană Fizică (PF)" : "Persoană Juridică (PJ)";
        CompanyEnvText.Text = Profile.Environment;

        // Monthly chart data (last 6 months)
        LoadMonthlyChart(received, sent);
        
        // Message types chart
        LoadMessageTypesChart(messages);

        var log = Store.ReadSyncLog(Profile.CUI, Profile.Slug);
        var lines = log.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var recent = lines.Reverse().Take(15).Reverse();
        JournalText.Text = string.Join(Environment.NewLine, recent);

        // Valori facturi pe zile (ultimele 30 de zile)
        LoadDailyTotals(received, sent);
    }

    private void LoadMonthlyChart(List<SpvInvoice> received, List<SpvInvoice> sent)
    {
        var now = DateTime.Now;
        var chartData = new ObservableCollection<MonthlyChartItem>();
        
        for (int i = 5; i >= 0; i--)
        {
            var monthDate = now.AddMonths(-i);
            var monthKey = monthDate.ToString("yyyy-MM");
            var monthLabel = monthDate.ToString("MMM yyyy", new System.Globalization.CultureInfo("ro-RO"));
            
            var receivedCount = received.Count(inv =>
            {
                if (!DateTime.TryParse(inv.IssueDate, out var d)) return false;
                return d.Year == monthDate.Year && d.Month == monthDate.Month;
            });
            var sentCount = sent.Count(inv =>
            {
                if (!DateTime.TryParse(inv.IssueDate, out var d)) return false;
                return d.Year == monthDate.Year && d.Month == monthDate.Month;
            });
            var total = receivedCount + sentCount;
            var maxCount = Math.Max(1, Math.Max(receivedCount, sentCount));
            
            chartData.Add(new MonthlyChartItem
            {
                Month = monthLabel,
                ReceivedCount = receivedCount,
                SentCount = sentCount,
                Total = total,
                ReceivedWidth = new GridLength(maxCount > 0 ? (double)receivedCount / maxCount * 200 : 0, GridUnitType.Pixel),
                SentWidth = new GridLength(maxCount > 0 ? (double)sentCount / maxCount * 200 : 0, GridUnitType.Pixel),
                ReceivedTooltip = $"Primite: {receivedCount}",
                SentTooltip = $"Trimise: {sentCount}"
            });
        }
        
        MonthlyChartPanel.ItemsSource = chartData;
    }

    private void LoadMessageTypesChart(List<SpvMessage> messages)
    {
        var typeGroups = messages
            .GroupBy(m => m.MessageType)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .ToList();
        
        var maxCount = typeGroups.Count > 0 ? typeGroups.Max(g => g.Count()) : 1;
        
        var chartData = new ObservableCollection<MessageTypeChartItem>();
        foreach (var group in typeGroups)
        {
            chartData.Add(new MessageTypeChartItem
            {
                Type = group.Key,
                Count = group.Count(),
                BarWidth = maxCount > 0 ? (double)group.Count() / maxCount * 250 : 0,
                Tooltip = $"{group.Key}: {group.Count()} mesaje"
            });
        }
        
        MessageTypesChart.ItemsSource = chartData;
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

    // Navigation handlers
    private void GoToReceivedInvoices_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Facturi primite");

    private void GoToSentInvoices_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Facturi trimise");

    private void GoToDocuments_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Documente SPV");

    private void GoToRequests_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Solicitări SPV");

    private void GoToEtransport_Click(object sender, RoutedEventArgs e)
        => NavigateTo("e-Transport");

    private void GoToBackup_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Backup");

    private void GoToAppSettings_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Setări aplicație");

    private void GoToAbout_Click(object sender, RoutedEventArgs e)
        => NavigateTo("Despre");

    private void NavigateTo(string sectionTitle)
    {
        if (Application.Current.MainWindow is MainWindow main)
        {
            main.NavigateToSection(sectionTitle);
        }
    }

    public sealed class MonthlyChartItem
    {
        public string Month { get; set; } = "";
        public int ReceivedCount { get; set; }
        public int SentCount { get; set; }
        public int Total { get; set; }
        public GridLength ReceivedWidth { get; set; }
        public GridLength SentWidth { get; set; }
        public string ReceivedTooltip { get; set; } = "";
        public string SentTooltip { get; set; } = "";
    }

    public sealed class MessageTypeChartItem
    {
        public string Type { get; set; } = "";
        public int Count { get; set; }
        public double BarWidth { get; set; }
        public string Tooltip { get; set; } = "";
    }

    private void LoadDailyTotals(List<SpvInvoice> received, List<SpvInvoice> sent)
    {
        var now = DateTime.Now;
        var chartData = new ObservableCollection<DailyTotalsItem>();
        var grandReceived = 0m;
        var grandSent = 0m;

        for (int i = 29; i >= 0; i--)
        {
            var day = now.AddDays(-i).Date;
            var dayLabel = day.ToString("dd.MM", new System.Globalization.CultureInfo("ro-RO"));

            var receivedSum = received
                .Where(inv =>
                {
                    if (!DateTime.TryParse(inv.IssueDate, out var d)) return false;
                    return d.Date == day;
                })
                .Sum(inv => inv.TotalAmount ?? 0);

            var sentSum = sent
                .Where(inv =>
                {
                    if (!DateTime.TryParse(inv.IssueDate, out var d)) return false;
                    return d.Date == day;
                })
                .Sum(inv => inv.TotalAmount ?? 0);

            grandReceived += receivedSum;
            grandSent += sentSum;

            var maxVal = Math.Max(1, Math.Max((double)receivedSum, (double)sentSum));
            chartData.Add(new DailyTotalsItem
            {
                Day = dayLabel,
                ReceivedTotal = receivedSum.ToString("N2") + " RON",
                SentTotal = sentSum.ToString("N2") + " RON",
                ReceivedWidth = new GridLength(maxVal > 0 ? (double)receivedSum / maxVal * 200 : 0, GridUnitType.Pixel),
                SentWidth = new GridLength(maxVal > 0 ? (double)sentSum / maxVal * 200 : 0, GridUnitType.Pixel),
                ReceivedTooltip = $"Primite: {receivedSum:N2} RON",
                SentTooltip = $"Trimise: {sentSum:N2} RON"
            });
        }

        DailyTotalsPanel.ItemsSource = chartData;
        DailyTotalsGrandTotal.Text = $"Total 30 de zile: primite {grandReceived:N2} RON | trimise {grandSent:N2} RON";
    }

    public sealed class DailyTotalsItem
    {
        public string Day { get; set; } = "";
        public string ReceivedTotal { get; set; } = "";
        public string SentTotal { get; set; } = "";
        public GridLength ReceivedWidth { get; set; }
        public GridLength SentWidth { get; set; }
        public string ReceivedTooltip { get; set; } = "";
        public string SentTooltip { get; set; } = "";
    }
}
