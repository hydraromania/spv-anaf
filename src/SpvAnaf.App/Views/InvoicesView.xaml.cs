using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Logica de interacție pentru InvoicesView.xaml.
/// Primește bool sent: false = facturi primite, true = facturi trimise.
/// Afișează per rând: dată, număr, tip (cod factură), direcție, partener, total, stare,
/// număr mesaje și erori, cu descărcare XML/PDF, previzualizare PDF și vizualizare mesajelor legate.
/// </summary>
public sealed partial class InvoicesView : ViewBase
{
    private readonly bool _sent;
    private SyncService? _sync;
    private AnafSpvClient? _spvClient;

    private readonly List<InvoiceRow> _all = new();
    private readonly ObservableCollection<InvoiceRow> _pageRows = new();
    private readonly List<SpvMessage> _allMessages = new();

    private int _pageSize = 25;
    private int _page;
    private int _totalPages;
    private bool _ready;
    private bool _autoSyncing;
    private DateTimeOffset _lastAutoSync = DateTimeOffset.MinValue;

    public InvoicesView(bool sent)
    {
        _sent = sent;
        InitializeComponent();

        ViewTitle.Text = _sent ? "Facturi trimise" : "Facturi primite";
        ViewTitle.SetResourceReference(TextBlock.ForegroundProperty, _sent ? "Brush.Info" : "Brush.Success");
        InvoicesGrid.ItemsSource = _pageRows;
        InvoicesGrid.CanUserAddRows = false;
        PageSizeBox.SelectedIndex = 0;
        _ready = true;
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _sync = new SyncService(store, profile, App.HttpClient);
        _spvClient = new AnafSpvClient(App.HttpClient, profile, store);
        RefreshData();
    }

    public override async Task OnNavigatedToAsync()
    {
        if (_sync is null || _autoSyncing)
            return;

        // Evităm spamul la ANAF dacă utilizatorul schimbă rapid între Primite/Trimise.
        if (DateTimeOffset.UtcNow - _lastAutoSync < TimeSpan.FromSeconds(15))
            return;

        _autoSyncing = true;
        try
        {
            StatusText.Text = "Sincronizare automată e-Factura în curs…";
            ReportStatus?.Invoke("Sincronizare automată e-Factura în curs…");
            var result = await _sync.SyncEfacturaAsync(cancellationToken: default);
            _lastAutoSync = DateTimeOffset.UtcNow;
            RefreshData();
            StatusText.Text = $"e-Factura sincronizat: {result.InvoicesNew} facturi noi ({result.MessagesFetched} citite).";
            ReportStatus?.Invoke(StatusText.Text);
        }
        catch (Exception ex) when (SyncService.IsAuthError(ex))
        {
            StatusText.Text = $"Eroare token OAuth2: {ex.Message}";
            RequestAuthRedirect?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare sincronizare e-Factura: {ex.Message}";
        }
        finally
        {
            _autoSyncing = false;
        }
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null)
            return;

        _all.Clear();
        var source = _sent
            ? Store.LoadSentInvoices(Profile.CUI, Profile.Slug)
            : Store.LoadReceivedInvoices(Profile.CUI, Profile.Slug);
        foreach (var invoice in source)
        {
            _all.Add(new InvoiceRow(this, invoice));
        }

        _allMessages.Clear();
        foreach (var message in Store.LoadMessages(Profile.CUI, Profile.Slug))
            _allMessages.Add(message);

        _page = 1;
        ApplyFilters();
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        _page = 1;
        ApplyFilters();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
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
        DateFrom.SelectedDate = null;
        DateTo.SelectedDate = null;
        SearchBox.Text = string.Empty;
        PageSizeBox.SelectedIndex = 0;
        _page = 1;
        ApplyFilters();
    }

    private void InvoicesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtons();
        ShowRelatedMessages();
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

    private async void UploadInvoice_Click(object sender, RoutedEventArgs e)
    {
        if (_spvClient is null)
            return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Alege fișierul XML al facturii de trimis în e-Factura",
            Filter = "XML factură (*.xml)|*.xml|Toate fișierele (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            UploadInvoiceButton.IsEnabled = false;
            StatusText.Text = "Upload factură e-Factura în curs...";
            var xml = await File.ReadAllTextAsync(dialog.FileName);
            var (id, raw) = await _spvClient.UploadInvoiceAsync(xml);

            StatusText.Text = id.Length > 0
                ? $"Factură trimisă. id_incarcare: {id} — verifică starea cu „Stare facturi”."
                : "Factură trimisă (ANAF nu a returnat id_incarcare).";
            ShowTextDialog("e-Factura — răspuns upload",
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
            StatusText.Text = $"Eroare upload factură: {ex.Message}";
            MessageBox.Show(ex.Message, "Upload e-Factura", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UploadInvoiceButton.IsEnabled = true;
        }
    }

    private async void DownloadArchive_Click(object sender, RoutedEventArgs e)
    {
        if (InvoicesGrid.SelectedItem is not InvoiceRow row)
            return;

        var invoice = row.Invoice;
        if (string.IsNullOrWhiteSpace(invoice.DownloadId))
        {
            StatusText.Text = "Nu există ID de descărcare pentru această factură.";
            return;
        }

        try
        {
            StatusText.Text = "Descărcare arhivă ANAF în curs...";
            await DownloadAndExtractAsync(invoice);
            StatusText.Text = "Arhivă descărcată.";
            UpdateActionButtons();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare arhivă: {ex.Message}";
            MessageBox.Show(ex.Message, "Descărcare arhivă", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void DownloadXml_Click(object sender, RoutedEventArgs e)
    {
        if (InvoicesGrid.SelectedItem is not InvoiceRow row)
            return;

        var invoice = row.Invoice;
        try
        {
            if (!FileExists(invoice.XmlPath) && !string.IsNullOrWhiteSpace(invoice.DownloadId))
                await DownloadAndExtractAsync(invoice);

            if (!FileExists(invoice.XmlPath))
            {
                StatusText.Text = "Nu există XML local pentru această factură.";
                return;
            }

            var target = SaveAsDialog($"xml-{invoice.InvoiceNumber}_{invoice.ExternalInvoiceId}", ".xml");
            if (target is not null)
            {
                File.Copy(invoice.XmlPath, target, overwrite: true);
                StatusText.Text = "XML salvat.";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare XML: {ex.Message}";
            MessageBox.Show(ex.Message, "Descărcare XML", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void DownloadPdf_Click(object sender, RoutedEventArgs e)
    {
        if (InvoicesGrid.SelectedItem is not InvoiceRow row)
            return;

        var invoice = row.Invoice;
        try
        {
            if (!FileExists(invoice.PdfPath) && !string.IsNullOrEmpty(invoice.XmlPath) && File.Exists(invoice.XmlPath))
            {
                var xml = File.ReadAllText(invoice.XmlPath, Encoding.UTF8);
                var pdf = await _spvClient!.TransformXmlToPdfAsync(xml, invoice.InvoiceTypeCode == "381" ? "FCN" : "FACT1");
                invoice.PdfPath = Path.ChangeExtension(invoice.XmlPath, ".pdf");
                File.WriteAllBytes(invoice.PdfPath, pdf);
                invoice.HasPdf = true;
                invoice.Archived = true;
                if (string.IsNullOrWhiteSpace(invoice.ArchivedAt))
                    invoice.ArchivedAt = DateTimeOffset.UtcNow.ToString("O");
                SaveInvoiceList(invoice, true);
            }
            else if (!FileExists(invoice.PdfPath) && !string.IsNullOrWhiteSpace(invoice.DownloadId))
            {
                await DownloadAndExtractAsync(invoice);
            }

            if (!FileExists(invoice.PdfPath))
            {
                StatusText.Text = "Nu există PDF pentru această factură.";
                return;
            }

            var target = SaveAsDialog($"pdf-{invoice.InvoiceNumber}_{invoice.ExternalInvoiceId}", ".pdf");
            if (target is not null)
            {
                File.Copy(invoice.PdfPath, target, overwrite: true);
                StatusText.Text = "PDF salvat.";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare PDF: {ex.Message}";
            MessageBox.Show(ex.Message, "Descărcare PDF", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Pdf_Click(object sender, RoutedEventArgs e)
    {
        if (InvoicesGrid.SelectedItem is not InvoiceRow row)
            return;

        var invoice = row.Invoice;
        // 1. Dacă PDF-ul există deja local, îl deschidem direct offline.
        if (FileExists(invoice.PdfPath))
        {
            new PdfPreviewWindow(invoice.PdfPath)
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            }.Show();
            return;
        }

        // 2. Dacă există XML local, încercăm o dată să generăm & salvăm PDF-ul local prin ANAF.
        if (FileExists(invoice.XmlPath) && _spvClient is not null)
        {
            try
            {
                StatusText.Text = "Generare PDF local din XML...";
                var xml = File.ReadAllText(invoice.XmlPath, Encoding.UTF8);
                var standard = invoice.InvoiceTypeCode == "381" ? "FCN" : "FACT1";
                var pdf = await _spvClient.TransformXmlToPdfAsync(xml, standard);
                invoice.PdfPath = Path.ChangeExtension(invoice.XmlPath, ".pdf");
                File.WriteAllBytes(invoice.PdfPath, pdf);
                invoice.HasPdf = true;
                invoice.Archived = true;
                if (string.IsNullOrWhiteSpace(invoice.ArchivedAt))
                    invoice.ArchivedAt = DateTimeOffset.UtcNow.ToString("O");
                SaveInvoiceList(invoice, true);
                StatusText.Text = "PDF salvat local în arhivă.";
                new PdfPreviewWindow(invoice.PdfPath)
                {
                    Owner = Application.Current.MainWindow,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                }.Show();
                return;
            }
            catch
            {
                // Offline / token expirat: mergem pe previzualizarea HTML locală din datele salvate în DB.
            }
        }

        // 3. Fallback offline garantat (funcționează și peste X luni fără ANAF/internet).
        var html = BuildOfflineInvoiceHtml(invoice, _sent);
        StatusText.Text = "Previzualizare offline din baza de date locală (fără PDF salvat).";
        PdfPreviewWindow.FromHtml($"Factură {row.DocumentNumber} (offline)", html).Show();
    }

    private static string BuildOfflineInvoiceHtml(SpvInvoice inv, bool sent)
    {
        static string E(string? s) => System.Net.WebUtility.HtmlEncode(s ?? string.Empty);
        var rowsHtml = new StringBuilder();
        foreach (var line in inv.Items)
        {
            rowsHtml.Append($"<tr><td>{E(line.Name)}</td><td style='text-align:right'>{line.Quantity:0.##} {E(line.UnitCode)}</td>" +
                            $"<td style='text-align:right'>{line.UnitPrice:F2}</td><td style='text-align:right'>{line.VatPercent:0.##}%</td>" +
                            $"<td style='text-align:right'><b>{line.LineTotal:F2}</b></td></tr>");
        }
        return $"<!DOCTYPE html><html lang='ro'><head><meta charset='utf-8'><style>" +
               $"body{{font-family:Segoe UI,Arial,sans-serif;margin:28px;color:#0f172a;background:#f8fafc}}" +
               $".card{{background:#fff;border:1px solid #cbd5e1;border-radius:10px;padding:24px;max-width:900px;margin:auto}}" +
               $"h1{{margin:0 0 4px;color:#1e40af;font-size:22px}}.badge{{display:inline-block;padding:3px 10px;border-radius:99px;background:#dbeafe;color:#1e40af;font-size:12px;font-weight:600}}" +
               $".cols{{display:flex;gap:24px;margin:20px 0}}.box{{flex:1;background:#f1f5f9;padding:12px;border-radius:8px;font-size:13px}}" +
               $"table{{width:100%;border-collapse:collapse;margin-top:16px;font-size:13px}}th,td{{padding:8px;border-bottom:1px solid #e2e8f0;text-align:left}}th{{background:#eff6ff;color:#1e40af}}" +
               $".tot{{text-align:right;margin-top:16px;font-size:15px}}.note{{margin-top:18px;font-size:11px;color:#64748b}}</style></head><body><div class='card'>" +
               $"<h1>{E(inv.DocumentLabel)} {E(inv.InvoiceSeries)} {E(inv.InvoiceNumber)}</h1>" +
               $"<span class='badge'>{(sent ? "Trimisă" : "Primită")} • Arhivată local</span>" +
               $"<p style='font-size:13px;color:#475569'>Emitere: <b>{E(inv.IssueDate)}</b> &nbsp;|&nbsp; Scadență: <b>{E(inv.DueDate)}</b> &nbsp;|&nbsp; Monedă: <b>{E(inv.Currency)}</b> &nbsp;|&nbsp; ID: {E(inv.ExternalInvoiceId)}</p>" +
               $"<div class='cols'><div class='box'><b>Furnizor</b><br>{E(inv.SupplierName)}<br>CUI: {E(inv.SupplierCif)}<br>{E(inv.SupplierAddress)}</div>" +
               $"<div class='box'><b>Client</b><br>{E(inv.BuyerName)}<br>CUI: {E(inv.BuyerCif)}<br>{E(inv.BuyerAddress)}</div></div>" +
               $"<table><thead><tr><th>Produs / Serviciu</th><th style='text-align:right'>Cant.</th><th style='text-align:right'>Preț unit.</th><th style='text-align:right'>TVA</th><th style='text-align:right'>Total</th></tr></thead>" +
               $"<tbody>{rowsHtml}</tbody></table>" +
               $"<div class='tot'>Bază impozabilă: {inv.TaxExclusiveAmount:F2} {E(inv.Currency)}<br>TVA: {inv.TaxAmount:F2} {E(inv.Currency)}<br>" +
               $"<b style='font-size:18px;color:#059669'>TOTAL DE PLATĂ: {inv.TotalAmount:F2} {E(inv.Currency)}</b></div>" +
               $"<div class='note'>Previzualizare generată offline din baza de date locală SPV_ANAF (XML arhivat: {E(Path.GetFileName(inv.XmlPath))}).</div></div></body></html>";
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

    private void ShowDetails_Click(object sender, RoutedEventArgs e)
    {
        if (InvoicesGrid.SelectedItem is not InvoiceRow row)
            return;

        var invoice = row.Invoice;
        var sb = new StringBuilder();
        sb.AppendLine($"Tip: {row.TypeLabel} ({row.InvoiceTypeCode})");
        sb.AppendLine($"Dată emitere: {row.IssueDate}");
        sb.AppendLine($"Partener: {row.PartnerName} ({row.PartnerCif})");
        sb.AppendLine($"Total: {row.TotalDisplay}");
        sb.AppendLine($"Stare: {row.StatusDisplay}");
        sb.AppendLine($"ID extern factură: {invoice.ExternalInvoiceId}");
        sb.AppendLine($"ID mesaj: {invoice.MessageExternalId}");
        sb.AppendLine($"ID descărcare: {invoice.DownloadId}");
        sb.AppendLine($"ID încărcare: {invoice.UploadId}");
        sb.AppendLine();
        sb.AppendLine("Linii:");

        if (invoice.Items.Count == 0)
        {
            sb.AppendLine("—");
        }
        else
        {
            foreach (var line in invoice.Items)
            {
                sb.AppendLine(
                    $"{line.Name} | {line.Quantity} {line.UnitCode} × {line.UnitPrice} = {line.LineTotal} | TVA {line.VatPercent}%");
            }
        }

        ShowTextDialog("Detalii factură", sb.ToString());
    }

    private void ShowMessages_Click(object sender, RoutedEventArgs e)
    {
        if (InvoicesGrid.SelectedItem is not InvoiceRow row)
            return;

        ShowTextDialog($"Mesaje factură {row.DocumentNumber}", BuildRelatedMessagesText(row.Invoice));
    }

    private async Task DownloadAndExtractAsync(SpvInvoice invoice)
    {
        var idToDownload = !string.IsNullOrWhiteSpace(invoice.MessageExternalId)
            ? invoice.MessageExternalId
            : invoice.DownloadId!;
        var archive = await _sync!.DownloadAsync(idToDownload, invoice.UploadId);

        var downloadsRoot = Store!.GetDownloadsDirectory(Profile!.CUI, Profile.Slug);
        var monthFolder = MonthFolderFromIssueDate(invoice.IssueDate);
        var targetDir = Path.Combine(
            downloadsRoot,
            monthFolder,
            SanitizeFileName(string.IsNullOrWhiteSpace(invoice.ExternalInvoiceId)
                ? invoice.DownloadId
                : invoice.ExternalInvoiceId));
        Directory.CreateDirectory(targetDir);

        var zipPath = Path.Combine(targetDir, $"{SanitizeFileName(invoice.DownloadId)}.zip");
        File.WriteAllBytes(zipPath, archive);

        bool changed = false;
        if (archive.AsSpan().StartsWith("%PDF-"u8))
        {
            if (invoice.PdfPath != zipPath)
            {
                invoice.PdfPath = zipPath;
                changed = true;
            }
        }
        else if (archive.AsSpan().StartsWith("PK"u8))
        {
            if (invoice.ZipPath != zipPath)
            {
                invoice.ZipPath = zipPath;
                changed = true;
            }

            using var zip = new ZipArchive(new MemoryStream(archive));
            foreach (var entry in zip.Entries)
            {
                if (entry.Length == 0 || string.IsNullOrEmpty(entry.Name))
                    continue;

                var entryPath = Path.Combine(targetDir, SanitizeFileName(entry.Name));
                using var outStream = File.Create(entryPath);
                using var entryStream = entry.Open();
                entryStream.CopyTo(outStream);

                if (entry.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(invoice.PdfPath))
                {
                    invoice.PdfPath = entryPath;
                    changed = true;
                }
                else if (entry.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(invoice.XmlPath))
                {
                    invoice.XmlPath = entryPath;
                    changed = true;
                }
            }
        }

        SaveInvoiceList(invoice, changed);
    }

    private void ApplyFilters()
    {
        if (!_ready)
            return;

        var from = DateFrom.SelectedDate;
        var to = DateTo.SelectedDate;
        var terms = ParseTerms(SearchBox.Text);

        var filtered = _all.Where(row =>
        {
            var invoice = row.Invoice;
            if (!DateMatches(invoice.IssueDate, from, to))
                return false;

            if (terms.Length > 0)
            {
                var text = $"{row.DocumentNumber} {row.TypeLabel} {row.InvoiceTypeCode} {row.IssueDate} {row.PartnerName} {row.PartnerCif} {row.TotalDisplay} {row.StatusDisplay}";
                foreach (var term in terms)
                {
                    if (CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, term,
                            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) < 0)
                        return false;
                }
            }

            return true;
        })
        .OrderByDescending(row => row.Invoice.IssueDate, StringComparer.Ordinal)
        .ToList();

        _totalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)_pageSize));
        if (_page > _totalPages)
            _page = _totalPages;
        if (_page < 1)
            _page = 1;

        var page = filtered
            .Skip((_page - 1) * _pageSize)
            .Take(_pageSize)
            .ToList();

        _pageRows.Clear();
        foreach (var row in page)
            _pageRows.Add(row);

        PageInfo.Text = filtered.Count == 0
            ? "0 facturi"
            : $"Pagina {_page} din {_totalPages} — {filtered.Count} facturi";

        PrevButton.IsEnabled = _page > 1;
        NextButton.IsEnabled = _page < _totalPages;
        InvoicesGrid.SelectedItem = null;
        UpdateActionButtons();
        ShowRelatedMessages();
    }

    private static bool DateMatches(string? issueDate, DateTime? from, DateTime? to)
    {
        if (string.IsNullOrWhiteSpace(issueDate))
            return from is null && to is null;

        if (!DateTime.TryParse(issueDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return from is null && to is null;

        if (from is not null && date < from.Value.Date)
            return false;
        if (to is not null && date > to.Value.Date)
            return false;
        return true;
    }

    private void UpdateActionButtons()
    {
        var row = InvoicesGrid.SelectedItem as InvoiceRow;
        var invoice = row?.Invoice;

        var hasDownloadId = invoice is not null && !string.IsNullOrWhiteSpace(invoice.DownloadId);
        var hasLocalFiles = invoice is not null &&
            (!string.IsNullOrEmpty(invoice.PdfPath) && File.Exists(invoice.PdfPath) ||
             !string.IsNullOrEmpty(invoice.XmlPath) && File.Exists(invoice.XmlPath) ||
             !string.IsNullOrEmpty(invoice.ZipPath) && File.Exists(invoice.ZipPath));
        var hasXml = invoice is not null && !string.IsNullOrEmpty(invoice.XmlPath) && File.Exists(invoice.XmlPath);
        var hasPdf = invoice is not null && !string.IsNullOrEmpty(invoice.PdfPath) && File.Exists(invoice.PdfPath);

        DownloadArchiveButton.IsEnabled = row is not null && hasDownloadId;
        DownloadXmlButton.IsEnabled = row is not null && hasDownloadId;
        DownloadPdfButton.IsEnabled = row is not null && (hasXml || FileExists(invoice?.PdfPath));
        PdfButton.IsEnabled = row is not null && (hasPdf || hasXml || (invoice?.Items.Count ?? 0) > 0);
        OpenFolderButton.IsEnabled = row is not null && (hasLocalFiles || Store is not null);
        DetailsButton.IsEnabled = row is not null;
        MessagesButton.IsEnabled = row is not null;
    }

    private static string? DirectoryExistsFirst(params string?[] paths)
    {
        foreach (var path in paths.Where(p => !string.IsNullOrEmpty(p)))
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                return directory;
        }
        return null;
    }

    private static string MonthFolderFromIssueDate(string? issueDate)
    {
        if (!string.IsNullOrWhiteSpace(issueDate) &&
            DateTime.TryParse(issueDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        return DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    private static string SanitizeFileName(string value)
    {
        var sanitized = string.Join("_", value.Split(Path.GetInvalidFileNameChars()));
        return sanitized.Length > 0 ? sanitized : "fisier";
    }

    private static string[] ParseTerms(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return Array.Empty<string>();
        return search.Split(new[] { ' ', '\t' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool FileExists(string? path) => !string.IsNullOrEmpty(path) && File.Exists(path);

    private static string? SaveAsDialog(string defaultFileName, string extension)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Salvează fișierul",
            FileName = $"{SanitizeFileName(defaultFileName)}{extension}",
            DefaultExt = extension,
            Filter = $"{extension.ToUpperInvariant()} fișier (*{extension})|*{extension}"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void SaveInvoiceList(SpvInvoice updated, bool changed)
    {
        if (!changed || Profile is null || Store is null)
            return;

        var list = _sent
            ? Store.LoadSentInvoices(Profile.CUI, Profile.Slug)
            : Store.LoadReceivedInvoices(Profile.CUI, Profile.Slug);

        var existing = list.FirstOrDefault(invoice =>
            string.Equals(invoice.Id, updated.Id, StringComparison.Ordinal) ||
            string.Equals(invoice.ExternalInvoiceId, updated.ExternalInvoiceId, StringComparison.Ordinal));

        if (existing is null)
            return;

        existing.PdfPath = updated.PdfPath;
        existing.XmlPath = updated.XmlPath;
        existing.ZipPath = updated.ZipPath;

        if (_sent)
            Store.SaveSentInvoices(Profile.CUI, Profile.Slug, list);
        else
            Store.SaveReceivedInvoices(Profile.CUI, Profile.Slug, list);
    }

    private void ShowRelatedMessages()
    {
        if (InvoicesGrid.SelectedItem is not InvoiceRow row)
        {
            MessagesHeader.Text = "Mesaje legate de factura selectată";
            MessagesBox.Text = string.Empty;
            return;
        }

        MessagesHeader.Text = $"Mesaje legate de factura {row.DocumentNumber}";
        MessagesBox.Text = BuildRelatedMessagesText(row.Invoice);
    }

    private string BuildRelatedMessagesText(SpvInvoice invoice)
    {
        var related = _allMessages
            .Where(m =>
                !string.IsNullOrEmpty(m.DownloadId) && m.DownloadId == invoice.DownloadId ||
                m.ExternalMessageId == invoice.MessageExternalId ||
                (!string.IsNullOrEmpty(invoice.UploadId) && m.DownloadId == invoice.UploadId))
            .OrderByDescending(m => m.MessageDate, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder();
        var documentNumber = string.IsNullOrWhiteSpace(invoice.InvoiceSeries)
            ? invoice.InvoiceNumber
            : $"{invoice.InvoiceSeries} / {invoice.InvoiceNumber}";
        sb.AppendLine($"Factură: {documentNumber} ({invoice.InvoiceTypeCode})");
        sb.AppendLine($"Mesaje găsite: {related.Count}");
        sb.AppendLine();

        if (related.Count == 0)
        {
            sb.AppendLine("Niciun mesaj SPV asociat acestei facturi.");
        }
        else
        {
            foreach (var message in related)
            {
                var isError = message.MessageType.Contains("EROARE", StringComparison.OrdinalIgnoreCase);
                sb.AppendLine($"[{message.MessageDate}] {message.MessageType} — {(isError ? "EROARE" : "mesaj")}");
                sb.AppendLine($"  ID: {message.Id}");
                sb.AppendLine($"  Detalii: {message.Subject}");
                sb.AppendLine($"  Stare: {message.Status} | Citit: {(message.IsRead ? "da" : "nu")}");
                if (!string.IsNullOrEmpty(message.SenderCif))
                    sb.AppendLine($"  Emitent CIF: {message.SenderCif}");
                if (!string.IsNullOrEmpty(message.ReceiverCif))
                    sb.AppendLine($"  Receptor CIF: {message.ReceiverCif}");
                sb.AppendLine();
            }
        }

        var errors = related.Count(m => m.MessageType.Contains("EROARE", StringComparison.OrdinalIgnoreCase));
        if (errors > 0)
            sb.AppendLine($"ATENȚIE: {errors} mesaj(e) de eroare asociat acestei facturi.");

        return sb.ToString();
    }

    private static string inLine(string label, string value) => $"{label}: {value}";

    private sealed class InvoiceRow
    {
        private readonly InvoicesView _view;

        public InvoiceRow(InvoicesView view, SpvInvoice invoice)
        {
            _view = view;
            Invoice = invoice;
        }

        public SpvInvoice Invoice { get; }
        public string IssueDate => Invoice.IssueDate;
        public string DocumentNumber =>
            string.IsNullOrWhiteSpace(Invoice.InvoiceSeries)
                ? Invoice.InvoiceNumber
                : $"{Invoice.InvoiceSeries} / {Invoice.InvoiceNumber}";
        public string InvoiceTypeCode => Invoice.InvoiceTypeCode;
        public string TypeLabel =>
            string.IsNullOrWhiteSpace(Invoice.DocumentLabel)
                ? Invoice.InvoiceTypeCode
                : Invoice.DocumentLabel;
        public string Direction => _view._sent ? "Trimis" : "Primit";
        public string PartnerName => _view._sent ? Invoice.BuyerName : Invoice.SupplierName;
        public string PartnerCif => _view._sent ? Invoice.BuyerCif : Invoice.SupplierCif;
        public string TotalDisplay =>
            Invoice.TotalAmount.HasValue
                ? $"{Invoice.TotalAmount.Value:F2} {Invoice.Currency}"
                : "-";
        public string StatusDisplay => Invoice.Status;
        public string Currency => Invoice.Currency;
        public string FilesDisplay
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(Invoice.PdfPath) && File.Exists(Invoice.PdfPath))
                    parts.Add("PDF");
                if (!string.IsNullOrEmpty(Invoice.XmlPath) && File.Exists(Invoice.XmlPath))
                    parts.Add("XML");
                if (!string.IsNullOrEmpty(Invoice.ZipPath) && File.Exists(Invoice.ZipPath))
                    parts.Add("ZIP");
                return parts.Count == 0 ? "-" : string.Join(" • ", parts);
            }
        }

        public int MessageCount
        {
            get
            {
                var invoice = Invoice;
                return _view._allMessages.Count(m =>
                    (!string.IsNullOrEmpty(m.DownloadId) && m.DownloadId == invoice.DownloadId) ||
                    m.ExternalMessageId == invoice.MessageExternalId ||
                    (!string.IsNullOrEmpty(invoice.UploadId) && m.DownloadId == invoice.UploadId));
            }
        }

        public int ErrorCount
        {
            get
            {
                var invoice = Invoice;
                return _view._allMessages.Count(m =>
                    m.MessageType.Contains("EROARE", StringComparison.OrdinalIgnoreCase) &&
                    ((!string.IsNullOrEmpty(m.DownloadId) && m.DownloadId == invoice.DownloadId) ||
                    m.ExternalMessageId == invoice.MessageExternalId ||
                    (!string.IsNullOrEmpty(invoice.UploadId) && m.DownloadId == invoice.UploadId)));
            }
        }
    }
}
