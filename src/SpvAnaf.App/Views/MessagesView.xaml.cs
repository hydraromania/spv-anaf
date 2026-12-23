using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
/// Logica de interacție pentru MessagesView.xaml.
/// Afișează toate mesajele ANAF SPV (set deschis de tipuri: POPRIRE, ERORI FACTURA,
/// SOMATIE, COMUNICARE, NOTIFICARE, FACTURA PRIMITA, FACTURA TRIMISA și orice alt tip)
/// cu filtre, marcare ca citit, descărcare atașament și vizualizare payload.
/// </summary>
public sealed partial class MessagesView : ViewBase
{
    private SyncService? _sync;
    private AnafSpvClient? _spvClient;

    private readonly List<SpvMessage> _all = new();
    private readonly ObservableCollection<MessageRow> _pageRows = new();
    private bool _initialized;

    private int _pageSize = 25;
    private int _page;
    private int _totalPages;

    public MessagesView() : base("Mesaje SPV")
    {
        InitializeComponent();
        MessagesGrid.ItemsSource = _pageRows;
        PageSizeBox.SelectedIndex = 0;
        _initialized = true;
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _sync = new SyncService(store, profile, App.HttpClient);
        _spvClient = new AnafSpvClient(App.HttpClient, profile, store);
        RefreshData();
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null)
            return;

        _all.Clear();
        foreach (var message in Store.LoadMessages(Profile.CUI, Profile.Slug))
            _all.Add(message);

        _page = 1;
        PopulateTypeFilter();
        ApplyFilters();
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
        if (!_initialized)
            return;

        var typeFilter = (TypeFilter.SelectedItem as TypeFilterItem)?.Value;
        var unreadOnly = UnreadOnlyCheck.IsChecked == true;
        var includeInvoices = IncludeInvoicesCheck.IsChecked == true;
        var terms = ParseTerms(SearchBox.Text);

        var filtered = _all.Where(message =>
        {
            if (!string.IsNullOrEmpty(typeFilter) &&
                !string.Equals(message.MessageType, typeFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (unreadOnly && message.IsRead)
                return false;
            if (!includeInvoices && message.MessageType.Contains("FACTURA", StringComparison.OrdinalIgnoreCase))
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
        .OrderByDescending(message => message.MessageDate, StringComparer.Ordinal)
        .ToList();

        _totalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)_pageSize));
        if (_page > _totalPages)
            _page = _totalPages;
        if (_page < 1)
            _page = 1;

        var page = filtered.Skip((_page - 1) * _pageSize).Take(_pageSize).ToList();
        _pageRows.Clear();
        foreach (var message in page)
            _pageRows.Add(new MessageRow(message));

        PageInfo.Text = filtered.Count == 0
            ? "0 mesaje"
            : $"Pagina {_page} din {_totalPages} — {filtered.Count} mesaje";

        PrevButton.IsEnabled = _page > 1;
        NextButton.IsEnabled = _page < _totalPages;
        MessagesGrid.SelectedItem = null;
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
        _page = 1;
        ApplyFilters();
    }

    private void PageSizeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageSizeBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Content?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) &&
            size > 0)
        {
            _pageSize = size;
        }
        _page = 1;
        ApplyFilters();
    }

    private void ResetFilters_Click(object sender, RoutedEventArgs e)
    {
        TypeFilter.SelectedIndex = 0;
        UnreadOnlyCheck.IsChecked = false;
        IncludeInvoicesCheck.IsChecked = true;
        SearchBox.Text = string.Empty;
        _page = 1;
        ApplyFilters();
    }

    private void MessagesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtons();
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

    private void UpdateActionButtons()
    {
        var row = MessagesGrid.SelectedItem as MessageRow;
        var hasUnread = _pageRows.Any(messageRow => !messageRow.IsRead);
        var hasDownloadId = row is not null && !string.IsNullOrWhiteSpace(row.DownloadId);

        MarkReadButton.IsEnabled = row is not null && !row.IsRead;
        MarkAllReadButton.IsEnabled = hasUnread;
        DownloadAttachmentButton.IsEnabled = hasDownloadId;
        DetailsButton.IsEnabled = row is not null;
    }

    private void SetBusy(bool busy, string message)
    {
        MessagesGrid.IsEnabled = !busy;
        DownloadAttachmentButton.IsEnabled = !busy && MessagesGrid.SelectedItem is MessageRow row && !string.IsNullOrWhiteSpace(row.DownloadId);
        MarkReadButton.IsEnabled = !busy;
        MarkAllReadButton.IsEnabled = !busy;
        StatusText.Text = message;
    }

    private async void MarkRead_Click(object sender, RoutedEventArgs e)
    {
        if (MessagesGrid.SelectedItem is not MessageRow row || row.IsRead)
            return;

        row.Message.IsRead = true;
        SaveMessages();
        ApplyFilters();
        UpdateActionButtons();
        StatusText.Text = "Mesaj marcat ca citit.";
    }

    private void MarkAllRead_Click(object sender, RoutedEventArgs e)
    {
        var unread = _all.Where(message => !message.IsRead).ToList();
        if (unread.Count == 0)
        {
            StatusText.Text = "Nu există mesaje necitite.";
            return;
        }

        foreach (var message in unread)
            message.IsRead = true;

        SaveMessages();
        ApplyFilters();
        UpdateActionButtons();
        StatusText.Text = $"{unread.Count} mesaje marcate ca citite.";
    }

    private async void DownloadAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (MessagesGrid.SelectedItem is not MessageRow row)
            return;

        var message = row.Message;
        if (string.IsNullOrWhiteSpace(message.DownloadId))
        {
            StatusText.Text = "Nu există ID de descărcare pentru acest mesaj.";
            return;
        }

        try
        {
            SetBusy(true, "Descărcare atașament ANAF în curs (poate dura dacă furnizorul de semnătură cere PIN-ul)...");
            var archive = await Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                return await _sync!.DownloadAsync(message.DownloadId, message.UploadId, cts.Token);
            });

            var monthFolder = ParseMonthFolder(message.MessageDate);
            var downloadsRoot = Store!.GetDownloadsDirectory(Profile!.CUI, Profile.Slug);
            var targetDir = Path.Combine(downloadsRoot, monthFolder, SanitizeFileName(message.ExternalMessageId));
            Directory.CreateDirectory(targetDir);

            var extension = archive.AsSpan().StartsWith("%PDF-"u8) ? ".pdf" : ".zip";
            var archivePath = Path.Combine(targetDir, $"{SanitizeFileName(message.DownloadId)}{extension}");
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

            StatusText.Text = $"Atașament descărcat cu succes: {archive.Length:N0} bytes în folderul {targetDir}.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Descărcarea a expirat (60 secunde) sau a fost anulată. Verificați promptul de PIN.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare atașament: {ex.Message}";
            MessageBox.Show(ex.Message, "Descărcare atașament", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, StatusText.Text);
            UpdateActionButtons();
        }
    }

    private void ShowDetails_Click(object sender, RoutedEventArgs e)
    {
        if (MessagesGrid.SelectedItem is not MessageRow row)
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
        sb.AppendLine($"ID încarcare: {message.UploadId}");
        sb.AppendLine($"Stare: {message.Status}");
        sb.AppendLine($"Citit: {message.IsRead}");
        sb.AppendLine($"Creat: {message.CreatedAt}");
        sb.AppendLine($"Actualizat: {message.UpdatedAt}");
        sb.AppendLine($"Hash normalizat: {message.NormalizedHash}");
        sb.AppendLine($"Diferență detectată: {message.DifferenceDetected}");
        if (message.DifferenceDetails.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Detalii diferență:");
            sb.AppendLine(message.DifferenceDetails);
        }
        sb.AppendLine();
        sb.AppendLine("Payload:");
        sb.AppendLine(string.IsNullOrEmpty(message.Payload) ? "(gol)" : message.Payload);

        ShowTextDialog($"Detalii mesaj — {message.Id}", sb.ToString());
    }

    private static void ShowTextDialog(string title, string text)
    {
        var window = new Window
        {
            Title = title,
            Width = 820,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow,
            Content = new TextBox
            {
                Text = text,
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

    private void SaveMessages()
    {
        if (Profile is null || Store is null)
            return;
        Store.SaveMessages(Profile.CUI, Profile.Slug, _all);
    }

    private static string ParseMonthFolder(string messageDate)
    {
        var text = messageDate.Trim();
        if (DateTime.TryParseExact(text,
                new[] { "dd.MM.yyyy HH:mm:ss", "yyyyMMddHHmm", "yyyy-MM-dd HH:mm:ss" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            return value.ToString("yyyy-MM", CultureInfo.InvariantCulture);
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

    private sealed class MessageRow
    {
        public MessageRow(SpvMessage message)
        {
            Message = message;
        }

        public SpvMessage Message { get; }
        public string MessageDate => Message.MessageDate;
        public string MessageType => Message.MessageType;
        public string Subject => Message.Subject;
        public string SenderCif => Message.SenderCif;
        public string ReceiverCif => Message.ReceiverCif;
        public string Status => Message.Status;
        public string ReadDisplay => Message.IsRead ? "Citit" : "Necitit";
        public string DownloadId => Message.DownloadId;
        public bool IsRead => Message.IsRead;
        public bool IsAlert => IsAlertType(MessageType);

        private static bool IsAlertType(string type) =>
            type.Contains("POPRIRE", StringComparison.OrdinalIgnoreCase)
            || type.Contains("EROARE", StringComparison.OrdinalIgnoreCase)
            || type.Contains("SOMATIE", StringComparison.OrdinalIgnoreCase);
    }
}
