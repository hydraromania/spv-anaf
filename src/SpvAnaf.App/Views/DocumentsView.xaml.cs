using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Documente SPV (recipise, notificări, somații, răspunsuri solicitări etc.) — toate mesajele non-factură
/// cu filtrare, descărcare atașament ZIP/PDF, deschidere fișier, vizualizare payload și export CSV.
/// </summary>
public sealed partial class DocumentsView : ViewBase
{
    private SyncService? _sync;
    private readonly List<SpvMessage> _all = new();
    private readonly ObservableCollection<DocumentRow> _pageRows = new();

    private int _pageSize = 25;
    private int _page;
    private int _totalPages;

    public DocumentsView() : base("Documente SPV")
    {
        InitializeComponent();
        DocumentsGrid.ItemsSource = _pageRows;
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

        _all.Clear();
        foreach (var message in Store.LoadMessages(Profile.CUI, Profile.Slug))
        {
            if (IsInvoiceMessage(message.MessageType))
                continue;
            _all.Add(message);
        }

        _page = 1;
        PopulateTypeFilter();
        ApplyFilters();
    }

    private static bool IsInvoiceMessage(string messageType)
    {
        if (string.IsNullOrWhiteSpace(messageType))
            return false;
        var upper = messageType.ToUpperInvariant();
        return upper.Contains("FACTURA") || upper.Contains("INVOICE");
    }

    private void PopulateTypeFilter()
    {
        var previous = (TypeFilter.SelectedItem as TypeFilterItem)?.Value;
        TypeFilter.Items.Clear();
        TypeFilter.Items.Add(new TypeFilterItem("Toate tipurile", null));

        foreach (var type in _all
                     .Select(message => message.MessageType)
                     .Where(type => type.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(type => type, StringComparer.OrdinalIgnoreCase))
        {
            TypeFilter.Items.Add(new TypeFilterItem(type, type));
        }

        TypeFilter.SelectedIndex = 0;
        if (previous is not null)
        {
            var match = TypeFilter.Items.OfType<TypeFilterItem>().FirstOrDefault(item =>
                string.Equals(item.Value, previous, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                TypeFilter.SelectedItem = match;
        }
    }

    private void ApplyFilters()
    {
        var typeFilter = (TypeFilter.SelectedItem as TypeFilterItem)?.Value;
        var from = DateFrom.SelectedDate;
        var to = DateTo.SelectedDate;
        var unreadOnly = UnreadOnlyCheck.IsChecked == true;
        var terms = ParseTerms(SearchBox.Text);

        var filtered = _all.Where(message =>
        {
            if (!string.IsNullOrEmpty(typeFilter) &&
                !string.Equals(message.MessageType, typeFilter, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!DateMatches(message.MessageDate, from, to))
                return false;

            if (unreadOnly && message.IsRead)
                return false;

            if (terms.Length > 0)
            {
                var text = $"{message.Id} {message.ExternalMessageId} {message.MessageDate} {message.MessageType} " +
                           $"{message.Subject} {message.SenderCif} {message.ReceiverCif} {message.DownloadId} {message.Status} {message.Payload}";
                foreach (var term in terms)
                {
                    if (CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, term,
                            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) < 0)
                        return false;
                }
            }

            return true;
        })
        .OrderByDescending(message => ParseDateSort(message.MessageDate))
        .ToList();

        _totalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)_pageSize));
        if (_page > _totalPages)
            _page = _totalPages;
        if (_page < 1)
            _page = 1;

        var page = filtered.Skip((_page - 1) * _pageSize).Take(_pageSize).ToList();
        _pageRows.Clear();
        foreach (var message in page)
            _pageRows.Add(new DocumentRow(message, Profile!, Store!));

        PageInfo.Text = filtered.Count == 0
            ? "0 documente"
            : $"Pagina {_page} din {_totalPages} — {filtered.Count} documente";

        PrevButton.IsEnabled = _page > 1;
        NextButton.IsEnabled = _page < _totalPages;
        DocumentsGrid.SelectedItem = null;
        UpdateActionButtons();
    }

    private static DateTime ParseDateSort(string? messageDate)
    {
        if (TryParseAnafDate(messageDate, out var dt))
            return dt;
        return DateTime.MinValue;
    }

    private static bool TryParseAnafDate(string? messageDate, out DateTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(messageDate))
            return false;
        var text = messageDate.Trim();
        return DateTime.TryParseExact(text,
            new[] { "dd.MM.yyyy HH:mm:ss", "yyyyMMddHHmm", "yyyy-MM-dd HH:mm:ss" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out result)
            || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static bool DateMatches(string? messageDate, DateTime? from, DateTime? to)
    {
        if (!TryParseAnafDate(messageDate, out var date))
            return from is null && to is null;

        if (from is not null && date.Date < from.Value.Date)
            return false;
        if (to is not null && date.Date > to.Value.Date)
            return false;
        return true;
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
        _page = 1;
        ApplyFilters();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _page = 1;
        ApplyFilters();
    }

    private void ResetFilters_Click(object sender, RoutedEventArgs e)
    {
        TypeFilter.SelectedIndex = 0;
        DateFrom.SelectedDate = null;
        DateTo.SelectedDate = null;
        UnreadOnlyCheck.IsChecked = false;
        SearchBox.Text = string.Empty;
        _page = 1;
        ApplyFilters();
    }

    private void DocumentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        var row = DocumentsGrid.SelectedItem as DocumentRow;
        PreviewButton.IsEnabled = row is not null && row.HasFile;
        DownloadButton.IsEnabled = row is not null && !string.IsNullOrWhiteSpace(row.DownloadId);
        OpenFileButton.IsEnabled = row is not null && row.HasFile;
        PayloadButton.IsEnabled = row is not null;
    }

    private void DocumentsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DocumentsGrid.SelectedItem is not DocumentRow row)
            return;
        if (row.HasFile)
            PreviewFile_Click(sender, e);
        else
            ShowPayload_Click(sender, e);
    }

    private void MarkAsRead(SpvMessage message)
    {
        if (message.IsRead || Store is null || Profile is null)
            return;

        message.IsRead = true;
        var messages = Store.LoadMessages(Profile.CUI, Profile.Slug);
        var existing = messages.FirstOrDefault(m => m.Id == message.Id);
        if (existing is not null)
        {
            existing.IsRead = true;
            Store.SaveMessages(Profile.CUI, Profile.Slug, messages);
        }
    }

    private void PreviewFile_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentsGrid.SelectedItem is not DocumentRow row)
            return;

        MarkAsRead(row.Message);
        if (!File.Exists(row.LocalFilePath))
        {
            DownloadDocument_Click(sender, e);
            UpdateActionButtons();
            return;
        }

        var ext = Path.GetExtension(row.LocalFilePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            var preview = new PdfPreviewWindow(row.LocalFilePath) { Owner = Application.Current.MainWindow };
            preview.Show();
        }
        else if (ext is ".xml" or ".txt" or ".json")
        {
            ShowTextDialog($"Previzualizare — {Path.GetFileName(row.LocalFilePath)}", File.ReadAllText(row.LocalFilePath));
        }
        else
        {
            OpenFile_Click(sender, e);
        }
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_page > 1)
        {
            _page--;
            ApplyFilters();
        }
    }

    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (_page < _totalPages)
        {
            _page++;
            ApplyFilters();
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshData();
        StatusText.Text = $"Listă reîmprospătată: {_pageRows.Count} documente afișate.";
    }

    private async void SyncSpvDocs_Click(object sender, RoutedEventArgs e)
    {
        if (_sync is null) return;
        SyncSpvDocsButton.IsEnabled = false;
        StatusText.Text = "Descărcare documente din SPV (certificat digital) în curs...";
        try
        {
            var result = await _sync.SyncSpvMessagesOnlyAsync(cancellationToken: default);
            RefreshData();
            StatusText.Text = $"SPV actualizat: {result.MessagesNew} documente noi ({result.MessagesFetched} citite de la ANAF).";
            ReportStatus?.Invoke(StatusText.Text);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare documente SPV: {ex.Message}";
            MessageBox.Show(ex.Message, "Documente SPV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SyncSpvDocsButton.IsEnabled = true;
        }
    }

    private async void DownloadDocument_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentsGrid.SelectedItem is not DocumentRow row || _sync is null || Profile is null || Store is null)
            return;

        var message = row.Message;
        var downloadId = !string.IsNullOrWhiteSpace(message.DownloadId) ? message.DownloadId : message.ExternalMessageId;
        if (string.IsNullOrWhiteSpace(downloadId))
        {
            StatusText.Text = "Nu există ID de descărcare pentru acest document.";
            return;
        }

        DownloadButton.IsEnabled = false;
        StatusText.Text = "Descărcare atașament ANAF în curs (certificat digital / token)...";
        try
        {
            var archive = await Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var uploadId = string.Equals(message.UploadId, "null", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : message.UploadId;
                return await _sync.DownloadAsync(downloadId, uploadId, cts.Token);
            });

            var monthFolder = ParseMonthFolder(message.MessageDate);
            var downloadsRoot = Store.GetDownloadsDirectory(Profile.CUI, Profile.Slug);
            var targetDir = Path.Combine(downloadsRoot, monthFolder, SanitizeFileName(message.ExternalMessageId));
            Directory.CreateDirectory(targetDir);

            var extension = archive.AsSpan().StartsWith("%PDF-"u8) ? ".pdf"
                : archive.AsSpan().StartsWith("PK"u8) ? ".zip"
                : ".xml";
            var archivePath = Path.Combine(targetDir, $"{SanitizeFileName(downloadId)}{extension}");
            File.WriteAllBytes(archivePath, archive);

            if (archive.AsSpan().StartsWith("PK"u8))
            {
                using var zip = new ZipArchive(new MemoryStream(archive));
                foreach (var entry in zip.Entries)
                {
                    if (entry.Length == 0 || string.IsNullOrEmpty(entry.Name))
                        continue;
                    var entryPath = Path.Combine(targetDir, SanitizeFileName(entry.Name));
                    using var outStream = File.Create(entryPath);
                    using var entryStream = entry.Open();
                    entryStream.CopyTo(outStream);
                }
            }

            StatusText.Text = $"Descărcat cu succes: {Path.GetFileName(archivePath)} ({archive.Length:N0} bytes).";
            MarkAsRead(message);
            ApplyFilters();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Descărcarea a expirat (120 secunde). Verificați promptul de PIN / conexiunea.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare: {ex.Message}";
            MessageBox.Show(ex.Message, "Descărcare document SPV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateActionButtons();
        }
    }

    private void ShowPayload_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentsGrid.SelectedItem is not DocumentRow row)
            return;

        var message = row.Message;
        var sb = new StringBuilder();
        sb.AppendLine($"ID: {message.Id}");
        sb.AppendLine($"ID extern: {message.ExternalMessageId}");
        sb.AppendLine($"Tip: {message.MessageType}");
        sb.AppendLine($"Dată: {message.MessageDate}");
        sb.AppendLine($"Subiect / Detalii: {message.Subject}");
        sb.AppendLine($"Emitent CIF: {message.SenderCif}");
        sb.AppendLine($"Receptor CIF: {message.ReceiverCif}");
        sb.AppendLine($"ID descărcare: {message.DownloadId}");
        // Înlocuim și `UploadId` literar "null" în datele vechi deja salvate
        var displayUploadId = string.Equals(message.UploadId, "null", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : message.UploadId;
        sb.AppendLine($"ID solicitare / încărcare: {displayUploadId}");
        sb.AppendLine($"Stare: {message.Status}");
        sb.AppendLine($"Citit: {message.IsRead}");
        sb.AppendLine($"Fișier local: {(row.HasFile ? row.LocalFilePath : "(nedescărcat)")}");
        sb.AppendLine();
        sb.AppendLine("Payload:");
        sb.AppendLine(string.IsNullOrEmpty(message.Payload) ? "(gol)" : message.Payload);

        var window = new Window
        {
            Title = $"Detalii document — {message.Id}",
            Width = 820,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow,
            Content = new TextBox
            {
                Text = sb.ToString(),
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

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentsGrid.SelectedItem is not DocumentRow row)
            return;

        if (!File.Exists(row.LocalFilePath))
        {
            StatusText.Text = "Fișierul nu mai există pe disc.";
            UpdateActionButtons();
            return;
        }

        try
        {
            MarkAsRead(row.Message);
            Process.Start(new ProcessStartInfo { FileName = row.LocalFilePath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare deschidere fișier: {ex.Message}";
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Store is null || Profile is null) return;
        var folder = Store.GetDownloadsDirectory(Profile.CUI, Profile.Slug);
        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

        try
        {
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare deschidere folder: {ex.Message}";
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null || _pageRows.Count == 0)
        {
            StatusText.Text = "Nu există documente de exportat.";
            return;
        }

        try
        {
            var directory = Path.Combine(
                Store.GetDownloadsDirectory(Profile.CUI, Profile.Slug),
                "exports");
            Directory.CreateDirectory(directory);

            var path = Path.Combine(directory, $"documente-spv-{Profile.CUI}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            var sb = new StringBuilder();
            sb.AppendLine("Data;Tip;Subiect;Emitent;Receptor;ID mesaj;ID descărcare;Stare;Citit;Fișier local");
            foreach (var row in _pageRows)
            {
                sb.AppendLine(string.Join(';', new[]
                {
                    Csv(row.MessageDate),
                    Csv(row.MessageType),
                    Csv(row.Subject),
                    Csv(row.SenderCif),
                    Csv(row.ReceiverCif),
                    Csv(row.ExternalMessageId),
                    Csv(row.DownloadId),
                    Csv(row.Status),
                    Csv(row.IsRead ? "Da" : "Nu"),
                    Csv(row.HasFile ? row.LocalFilePath : string.Empty)
                }));
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            StatusText.Text = $"Export CSV salvat: {path}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare export CSV: {ex.Message}";
            MessageBox.Show(ex.Message, "Export listă CSV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Contains(';') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
            return '"' + text.Replace("\"", "\"\"") + '"';
        return text;
    }

    private static string ParseMonthFolder(string? messageDate)
    {
        if (TryParseAnafDate(messageDate, out var date))
            return date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    private static string SanitizeFileName(string value)
    {
        var sanitized = string.Join("_", value.Split(Path.GetInvalidFileNameChars()));
        return sanitized.Length > 0 ? sanitized : "fisier";
    }

    private sealed class TypeFilterItem(string label, string? value)
    {
        public string Label { get; } = label;
        public string? Value { get; } = value;
        public override string ToString() => Label;
    }

    private sealed class DocumentRow
    {
        public DocumentRow(SpvMessage message, CompanyProfile profile, ProfileStore store)
        {
            Message = message;
            MessageDate = message.MessageDate;
            MessageType = message.MessageType;
            Subject = message.Subject;
            SenderCif = message.SenderCif;
            ReceiverCif = message.ReceiverCif;
            ExternalMessageId = message.ExternalMessageId;
            DownloadId = message.DownloadId;
            Status = message.Status;
            IsRead = message.IsRead;

            LocalFilePath = FindLocalFile(message, profile, store);
            HasFile = !string.IsNullOrEmpty(LocalFilePath) && File.Exists(LocalFilePath);
        }

        private static string? FindLocalFile(SpvMessage message, CompanyProfile profile, ProfileStore store)
        {
            if (string.IsNullOrWhiteSpace(message.ExternalMessageId))
                return null;

            var downloadsRoot = store.GetDownloadsDirectory(profile.CUI, profile.Slug);
            if (!Directory.Exists(downloadsRoot))
                return null;

            var sanitizedId = SanitizeFileName(message.ExternalMessageId);
            var monthFolder = ParseMonthFolder(message.MessageDate);
            var messageDir = Path.Combine(downloadsRoot, monthFolder, sanitizedId);
            if (!Directory.Exists(messageDir))
            {
                // Fallback: caută folderul mesajului în orice subdirector yyyy-MM
                var found = Directory.GetDirectories(downloadsRoot, sanitizedId, SearchOption.AllDirectories).FirstOrDefault();
                if (found is null)
                    return null;
                messageDir = found;
            }

            var files = Directory.GetFiles(messageDir, "*.*", SearchOption.TopDirectoryOnly);
            var pdf = files.FirstOrDefault(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
            var zip = files.FirstOrDefault(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            return pdf ?? zip ?? files.FirstOrDefault();
        }

        public SpvMessage Message { get; }
        public string MessageDate { get; }
        public string MessageType { get; }
        public string Subject { get; }
        public string SenderCif { get; }
        public string ReceiverCif { get; }
        public string ExternalMessageId { get; }
        public string DownloadId { get; }
        public string Status { get; }
        public bool IsRead { get; }
        public string? LocalFilePath { get; }
        public bool HasFile { get; }
    }
}
