using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Fișa Rol / Fișa Sintetică Simplificată — sincronizare SPV, selecție istoric documente,
/// interpretare exactă după structura oficială ANAF (restanțe, plăți în plus, accesorii, mișcări)
/// și generare email de compensare către Trezorerie.
/// </summary>
public sealed partial class FisaRolView : ViewBase
{
    private SpvRequestService? _requestService;
    private SyncService? _syncService;
    private readonly ObservableCollection<AccountSummary> _accounts = new();
    private readonly ObservableCollection<FisaRolPdfParser.Movement> _movements = new();
    private readonly ObservableCollection<FisaDocumentItem> _documents = new();
    private FisaRolPdfParser.Analysis? _analysis;
    private string? _selectedPdfPath;
    private bool _suppressSelection;

    private static readonly string[] AnafDateFormats =
    {
        "dd.MM.yyyy HH:mm:ss",
        "dd.MM.yyyy HH:mm",
        "dd.MM.yyyy",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd",
        "yyyyMMddHHmm",
        "yyyyMMddHHmmss"
    };

    public FisaRolView() : base("Fișa Rol")
    {
        InitializeComponent();
        AccountsGrid.ItemsSource = _accounts;
        MovementsGrid.ItemsSource = _movements;
        DocumentSelector.ItemsSource = _documents;
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _requestService = new SpvRequestService(profile, store);
        _syncService = new SyncService(store, profile, App.HttpClient);
        CuiBox.Text = profile.IsPersoanaFizica && !string.IsNullOrWhiteSpace(profile.CNP)
            ? profile.CNP
            : profile.CUI;
        RequestStatusText.Text = string.Empty;
        RefreshData();
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null) return;
        ReloadDocumentList();
    }

    private void RefreshDocs_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        ReloadDocumentList();
        RequestStatusText.Text = _documents.Count == 0
            ? "Nu există încă Fișe Rol locale. Folosiți „Sincronizează SPV” sau „Solicită Fișa Rol”."
            : $"Listă actualizată: {_documents.Count} documente Fișa Rol găsite (afișat cel mai recent).";
    }

    private async void SyncDocs_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null || Profile is null || Store is null) return;
        SyncDocsButton.IsEnabled = false;
        RefreshDocsButton.IsEnabled = false;
        RequestStatusText.Text = "Se sincronizează documentele din SPV (certificat digital)…";

        try
        {
            var result = await _syncService.SyncSpvMessagesOnlyAsync(cancellationToken: default);
            ReloadDocumentList();

            // Dacă cea mai nouă Fișă Rol nu are încă PDF local, o descărcăm acum.
            var latest = _documents.FirstOrDefault();
            if (latest is not null && latest.LocalPath is null && latest.Message is not null)
            {
                RequestStatusText.Text = $"Se descarcă ultima Fișă Rol ({latest.DisplayDate})…";
                var path = await DownloadFisaPdfAsync(latest.Message);
                if (path is not null)
                    ReloadDocumentList();
            }

            RequestStatusText.Text = $"SPV actualizat: {result.MessagesNew} documente noi ({result.MessagesFetched} citite). Fișe Rol disponibile: {_documents.Count}.";
            ReportStatus?.Invoke(RequestStatusText.Text);
        }
        catch (Exception ex)
        {
            RequestStatusText.Text = $"Eroare sincronizare SPV: {ex.Message}";
            MessageBox.Show(ex.Message, "Fișa Rol — Sincronizare SPV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SyncDocsButton.IsEnabled = true;
            RefreshDocsButton.IsEnabled = true;
        }
    }

    private async void Request_Click(object sender, RoutedEventArgs e)
    {
        if (_requestService is null || Profile is null || Store is null) return;

        var cui = CuiBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(cui))
        {
            RequestStatusText.Text = "Introduceți CUI-ul / CNP-ul.";
            return;
        }

        RequestButton.IsEnabled = false;
        RequestStatusText.Text = "Se solicită Fișa Rol de la ANAF…";

        try
        {
            var type = SpvRequestService.Types.First(t => t.Tip == "Fisa Rol");
            var identifier = Profile.IsPersoanaFizica && !string.IsNullOrWhiteSpace(Profile.CNP)
                ? Profile.CNP
                : cui;

            var result = await _requestService.SendRequestAsync(type, identifier, null, null, null, null, null, null, null);

            if (result.Ok)
            {
                RequestStatusText.Text = $"Fișa Rol solicitată (id_solicitare: {result.RequestId}). După câteva secunde apăsați „Sincronizează SPV”.";
                MessageBox.Show(
                    $"Cerere Fișa Rol trimisă cu succes!\n\nid_solicitare: {result.RequestId}\n\nApăsați „Sincronizează SPV” pentru a descărca automat documentul imediat ce este emis de ANAF.",
                    "Fișa Rol", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                RequestStatusText.Text = $"Eroare ANAF: {result.Error}";
                MessageBox.Show($"Eroare la solicitarea Fișei Rol:\n{result.Error}", "Fișa Rol — Eroare",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex)
        {
            RequestStatusText.Text = $"Eroare: {ex.Message}";
            MessageBox.Show($"Eroare: {ex.Message}", "Fișa Rol — Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RequestButton.IsEnabled = true;
        }
    }

    private void OpenPdf_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPdfPath) || !File.Exists(_selectedPdfPath)) return;
        var preview = new PdfPreviewWindow(_selectedPdfPath) { Owner = Application.Current.MainWindow };
        preview.Show();
    }

    private void ReloadDocumentList()
    {
        if (Profile is null || Store is null) return;

        var previousId = (DocumentSelector.SelectedItem as FisaDocumentItem)?.Message?.ExternalMessageId;
        var items = new List<FisaDocumentItem>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        var messages = Store.LoadMessages(Profile.CUI, Profile.Slug);
        foreach (var m in messages.Where(IsFisaRolMessage))
        {
            if (!string.IsNullOrWhiteSpace(m.ExternalMessageId) && !seenIds.Add(m.ExternalMessageId))
                continue;

            var dt = ParseAnafDate(m.MessageDate);
            var localPath = FindLocalFile(m, Profile, Store);
            var isSintetica = m.Subject.Contains("Situatie Sintetica", StringComparison.OrdinalIgnoreCase);

            items.Add(new FisaDocumentItem
            {
                Message = m,
                Date = dt,
                LocalPath = localPath,
                Kind = isSintetica ? "Situație Sintetică" : "Fișă Rol",
                DisplayDate = dt > DateTime.MinValue ? dt.ToString("dd.MM.yyyy HH:mm") : m.MessageDate
            });
        }

        // Prioritate: Fișele Rol simplificate (care au toate coloanele și Total impozit), ordonate descrescător după dată reală.
        var sorted = items
            .OrderByDescending(i => i.Date)
            .ThenByDescending(i => i.Kind == "Fișă Rol")
            .ThenByDescending(i => i.Message?.ExternalMessageId ?? "", StringComparer.Ordinal)
            .ToList();

        _suppressSelection = true;
        _documents.Clear();
        foreach (var item in sorted)
            _documents.Add(item);

        if (_documents.Count > 0)
        {
            // Implicit selectăm întotdeauna cel mai nou document cu PDF disponibil (sau primul dacă niciunul nu e descărcat).
            var target = (previousId is not null ? _documents.FirstOrDefault(d => d.Message?.ExternalMessageId == previousId) : null)
                ?? _documents.FirstOrDefault(d => d.Kind == "Fișă Rol" && d.LocalPath is not null)
                ?? _documents.FirstOrDefault(d => d.LocalPath is not null)
                ?? _documents.First();
            DocumentSelector.SelectedItem = target;
            _suppressSelection = false;
            AnalyzeDocument(target);
        }
        else
        {
            _suppressSelection = false;
            ClearAnalysis("Nu s-a găsit nicio Fișă Rol în documentele SPV. Apăsați „Sincronizează SPV” sau „Solicită Fișa Rol”.");
        }
    }

    private async void DocumentSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (DocumentSelector.SelectedItem is not FisaDocumentItem item) return;

        if (item.LocalPath is null && item.Message is not null && _syncService is not null)
        {
            RequestStatusText.Text = $"Fișierul {item.DisplayDate} lipsește local — se descarcă din SPV…";
            var path = await DownloadFisaPdfAsync(item.Message);
            if (path is not null)
            {
                item.LocalPath = path;
                DocumentSelector.Items.Refresh();
            }
        }
        AnalyzeDocument(item);
    }

    private void AnalyzeDocument(FisaDocumentItem item)
    {
        ClearAnalysis(string.Empty);
        _selectedPdfPath = item.LocalPath;
        OpenPdfButton.IsEnabled = !string.IsNullOrWhiteSpace(_selectedPdfPath) && File.Exists(_selectedPdfPath);

        if (item.LocalPath is null || !File.Exists(item.LocalPath))
        {
            ConclusionTitle.Text = "Document nedescărcat local";
            CompensationHint.Text = $"Fișa din {item.DisplayDate} există în SPV, dar PDF-ul nu este salvat local. Apăsați „Sincronizează SPV” sau descărcați-o din Documente SPV.";
            return;
        }

        FisaRolPdfParser.Analysis analysis;
        try
        {
            analysis = FisaRolPdfParser.ParseFile(item.LocalPath, item.DisplayDate);
        }
        catch (Exception ex)
        {
            ConclusionTitle.Text = "Eroare la citirea PDF-ului";
            CompensationHint.Text = ex.Message;
            return;
        }

        _analysis = analysis;
        if (!analysis.IsSimplifiedFormat || analysis.Accounts.Count == 0)
        {
            SubtitleText.Text = $"Document: {Path.GetFileName(item.LocalPath)} · {item.DisplayDate}";
            ConclusionTitle.Text = item.Kind == "Situație Sintetică"
                ? "Acest document este „Situație Sintetică” (duplicat/sumar lunar)"
                : "Format PDF nerecunoscut ca Fișă Sintetică Simplificată";
            CompensationHint.Text = "Pentru calculul exact al restanțelor, plăților în plus și al cererii de compensare, selectați un document „Fișă Rol” din lista de mai sus sau deschideți PDF-ul direct cu butonul „Deschide PDF”.";
            return;
        }

        SubtitleText.Text =
            $"CUI {analysis.CUI} · Editat de ANAF la {analysis.EditatLa} · {analysis.PageCount} pag. · {Path.GetFileName(item.LocalPath)}";

        foreach (var a in analysis.Accounts)
            _accounts.Add(new AccountSummary(a));

        // Filtrul de mișcări pe cont
        MovementAccountFilter.Items.Clear();
        MovementAccountFilter.Items.Add("Toate conturile");
        foreach (var a in analysis.Accounts)
            MovementAccountFilter.Items.Add($"{a.Code} — {Shorten(a.Name, 45)}");
        MovementAccountFilter.SelectedIndex = 0;
        RefreshMovementsGrid();

        // KPI Carduri
        TotalDatoriiText.Text = $"{analysis.TotalDatorii:N2} RON";
        DatoriiSubText.Text = analysis.ConturiDebitor > 0
            ? $"{analysis.ConturiDebitor} cont(uri) cu restanță (col. 7)"
            : "Nicio obligație neachitată";

        TotalDisponibilText.Text = $"{analysis.TotalDisponibil:N2} RON";
        DisponibilSubText.Text = analysis.ConturiCreditor > 0
            ? $"{analysis.ConturiCreditor} cont(uri) cu surplus (col. 12–13)"
            : "Niciun surplus disponibil";

        TotalAccesoriiText.Text = $"{analysis.TotalAccesorii:N2} RON";
        AccesoriiSubText.Text = $"Dobândă: {analysis.TotalDobanda:N0} · Pen.: {analysis.TotalPenalitati:N0} RON (neinstituite)";

        TotalIncasariText.Text = $"{analysis.TotalPlati:N2} RON";
        IncasariSubText.Text = $"Din {analysis.TotalObligatii:N2} RON obligații totale";

        // Concluzie clară pe înțelesul tuturor
        var canCompensate = analysis.TotalDatorii > 0 && analysis.TotalDisponibil > 0;
        if (analysis.TotalDatorii == 0 && analysis.TotalDisponibil == 0)
        {
            SetConclusionStyle("Brush.SuccessSurface", "Brush.Success");
            ConclusionTitle.Text = "Ești la zi — fără datorii la ANAF";
            CompensationHint.Text = "Nu există obligații restante și nici plăți în plus nealocate în această Fișă Rol.";
        }
        else if (canCompensate)
        {
            SetConclusionStyle("Brush.WarningSurface", "Brush.Warning");
            var afterComp = analysis.TotalDatorii - Math.Min(analysis.TotalDatorii, analysis.TotalDisponibil);
            var surplusAfter = analysis.TotalDisponibil - Math.Min(analysis.TotalDatorii, analysis.TotalDisponibil);
            ConclusionTitle.Text = "Ai atât restanțe, cât și bani plătiți în plus — compensarea NU se face automat!";
            CompensationHint.Text =
                $"Datorezi {analysis.TotalDatorii:N2} RON (plus {analysis.TotalAccesorii:N2} RON accesorii estimate/neinstituite), dar ai deja {analysis.TotalDisponibil:N2} RON plătiți în plus pe alte conturi. " +
                (afterComp > 0
                    ? $"După compensare ar mai rămâne de plată doar {afterComp:N2} RON."
                    : $"Surplusul acoperă integral datoria și îți mai rămân {surplusAfter:N2} RON în plus.");
        }
        else if (analysis.TotalDatorii > 0)
        {
            SetConclusionStyle("Brush.AlertSurface", "Brush.Alert");
            ConclusionTitle.Text = $"Atenție: ai restanțe de plată de {analysis.TotalDatorii:N2} RON";
            CompensationHint.Text =
                $"Pe baza coloanei 7 din Fișa Rol, trebuie achitată suma de {analysis.TotalDatorii:N2} RON. Nu există sume plătite în plus pentru compensare.";
        }
        else
        {
            SetConclusionStyle("Brush.SuccessSurface", "Brush.Success");
            ConclusionTitle.Text = $"Nu ai datorii — ai {analysis.TotalDisponibil:N2} RON plătiți în plus";
            CompensationHint.Text = "Nu figurează restanțe de plată. Sumele în plus pot fi păstrate pentru compensarea obligațiilor viitoare sau solicitate la restituire.";
        }

        GenerateMessageButton.IsEnabled = canCompensate;
        CopyButton.IsEnabled = false;
    }

    private void SetConclusionStyle(string bgKey, string fgKey)
    {
        if (TryFindResource(bgKey) is Brush bg) ConclusionCard.Background = bg;
        if (TryFindResource(fgKey) is Brush fg)
        {
            ConclusionCard.BorderBrush = fg;
            ConclusionTitle.Foreground = fg;
        }
    }

    private void ClearAnalysis(string hint)
    {
        _accounts.Clear();
        _movements.Clear();
        _analysis = null;
        _selectedPdfPath = null;
        OpenPdfButton.IsEnabled = false;
        TotalDatoriiText.Text = "0,00 RON";
        TotalDisponibilText.Text = "0,00 RON";
        TotalAccesoriiText.Text = "0,00 RON";
        TotalIncasariText.Text = "0,00 RON";
        DatoriiSubText.Text = "Obligații neachitate (col. 7)";
        DisponibilSubText.Text = "Disponibil pt. compensare (col. 12–13)";
        AccesoriiSubText.Text = "Dobânzi + penalități estimate (col. 8–9)";
        IncasariSubText.Text = "Din total obligații declarate (col. 6)";
        MovementAccountFilter.Items.Clear();
        MovementsCountText.Text = string.Empty;
        GenerateMessageButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        CompensationMessageBox.Text = string.Empty;
        if (!string.IsNullOrEmpty(hint))
        {
            ConclusionTitle.Text = "Situație fiscală";
            CompensationHint.Text = hint;
            SetConclusionStyle("Brush.InfoSurface", "Brush.Info");
        }
    }

    private void MovementAccountFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshMovementsGrid();
    }

    private void RefreshMovementsGrid()
    {
        _movements.Clear();
        if (_analysis is null) return;

        var selected = MovementAccountFilter.SelectedItem as string;
        var rows = _analysis.AllMovements.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(selected) && selected != "Toate conturile")
        {
            var code = selected.Split(' ')[0];
            rows = rows.Where(m => m.AccountCode == code);
        }

        foreach (var mv in rows)
            _movements.Add(mv);

        MovementsCountText.Text = $"{_movements.Count} înregistrări";
    }

    private void GenerateMessage_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || _analysis is null) return;

        var creditors = _analysis.Accounts.Where(a => a.TotalDeCompensat > 0).OrderByDescending(a => a.TotalDeCompensat).ToList();
        var debtors = _analysis.Accounts.Where(a => a.Neachitata > 0).OrderByDescending(a => a.Neachitata).ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"Subiect: Cerere de compensare obligații fiscale — {Profile.Name} (CUI {Profile.CUI})");
        sb.AppendLine();
        sb.AppendLine("Stimată echipă,");
        sb.AppendLine();
        sb.AppendLine($"Vă rugăm să ne sprijiniți cu efectuarea compensării sumelor achitate în plus cu obligațiile fiscale restante evidențiate în Fișa Rol a societății {Profile.Name} (CUI {Profile.CUI}), editată la data de {(_analysis.EditatLa.Length > 0 ? _analysis.EditatLa : _analysis.SourceDate)}.");
        sb.AppendLine();
        sb.AppendLine("Situația actuală:");
        sb.AppendLine($"  - Total obligații neachitate (restanțe): {_analysis.TotalDatorii:N2} RON");
        sb.AppendLine($"  - Total sume plătite în plus (disponibile): {_analysis.TotalDisponibil:N2} RON");
        if (_analysis.TotalAccesorii > 0)
            sb.AppendLine($"  - Accesorii calculate și neinstituite: {_analysis.TotalAccesorii:N2} RON (dobândă {_analysis.TotalDobanda:N0} RON + penalități {_analysis.TotalPenalitati:N0} RON)");
        sb.AppendLine();

        if (creditors.Count > 0)
        {
            sb.AppendLine("Conturi cu sume plătite în plus (sursă compensare):");
            foreach (var c in creditors)
                sb.AppendLine($"  - Cont {c.Code} ({Shorten(c.Name, 80)}): {c.TotalDeCompensat:N2} RON");
            sb.AppendLine();
        }

        if (debtors.Count > 0)
        {
            sb.AppendLine("Conturi cu obligații neachitate:");
            foreach (var d in debtors)
                sb.AppendLine($"  - Cont {d.Code} ({Shorten(d.Name, 80)}): {d.Neachitata:N2} RON");
            sb.AppendLine();
        }

        sb.AppendLine("Propunere de compensare:");
        var remaining = creditors.Select(c => new CreditorRemain(c.Code, Shorten(c.Name, 60), c.TotalDeCompensat)).ToList();
        decimal totalComp = 0;
        foreach (var d in debtors)
        {
            var need = d.Neachitata;
            foreach (var c in remaining.Where(x => x.Remain > 0))
            {
                if (need <= 0) break;
                var take = Math.Min(need, c.Remain);
                sb.AppendLine($"  - Compensarea sumei de {take:N2} RON din contul {c.Code} ({c.Name}) în contul {d.Code} ({Shorten(d.Name, 60)}).");
                need -= take;
                c.Remain -= take;
                totalComp += take;
            }
        }

        var leftToPay = Math.Max(0, _analysis.TotalDatorii - totalComp);
        if (leftToPay > 0)
            sb.AppendLine($"  - Diferență rămasă de achitat după compensare: {leftToPay:N2} RON.");
        sb.AppendLine();
        sb.AppendLine("Atașăm ultima Fișă Rol primită din SPV.");
        sb.AppendLine();
        sb.AppendLine("Vă mulțumim,");
        sb.AppendLine($"{Profile.Name}");
        sb.AppendLine($"CUI: {Profile.CUI}");

        var text = sb.ToString();
        CompensationMessageBox.Text = text;
        try { Clipboard.SetText(text); } catch { }

        CopyButton.IsEnabled = true;
        RequestStatusText.Text = $"Mesaj generat (compensare propusă: {totalComp:N2} RON) și copiat în clipboard.";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(CompensationMessageBox.Text)) return;
        try
        {
            Clipboard.SetText(CompensationMessageBox.Text);
            RequestStatusText.Text = "Text copiat în clipboard.";
        }
        catch { }
    }

    private async Task<string?> DownloadFisaPdfAsync(SpvMessage message)
    {
        if (_syncService is null || Profile is null || Store is null) return null;
        var downloadId = !string.IsNullOrWhiteSpace(message.DownloadId) ? message.DownloadId : message.ExternalMessageId;
        if (string.IsNullOrWhiteSpace(downloadId)) return null;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var uploadId = string.Equals(message.UploadId, "null", StringComparison.OrdinalIgnoreCase) ? null : message.UploadId;
            var archive = await _syncService.DownloadAsync(downloadId, uploadId, cts.Token);

            var downloadsRoot = Store.GetDownloadsDirectory(Profile.CUI, Profile.Slug);
            var monthFolder = ParseMonthFolder(message.MessageDate);
            var targetDir = Path.Combine(downloadsRoot, monthFolder, SanitizeFileName(message.ExternalMessageId));
            Directory.CreateDirectory(targetDir);

            if (archive.AsSpan().StartsWith("%PDF-"u8))
            {
                var pdfPath = Path.Combine(targetDir, $"{SanitizeFileName(downloadId)}.pdf");
                File.WriteAllBytes(pdfPath, archive);
                return pdfPath;
            }
            if (archive.AsSpan().StartsWith("PK"u8))
            {
                var zipPath = Path.Combine(targetDir, $"{SanitizeFileName(downloadId)}.zip");
                File.WriteAllBytes(zipPath, archive);
                string? pdfPath = null;
                using var zip = new ZipArchive(new MemoryStream(archive));
                foreach (var entry in zip.Entries)
                {
                    if (entry.Length == 0 || string.IsNullOrEmpty(entry.Name)) continue;
                    var outPath = Path.Combine(targetDir, SanitizeFileName(entry.Name));
                    using var os = File.Create(outPath);
                    using var es = entry.Open();
                    es.CopyTo(os);
                    if (entry.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && pdfPath is null)
                        pdfPath = outPath;
                }
                return pdfPath;
            }
            return null;
        }
        catch (Exception ex)
        {
            RequestStatusText.Text = $"Nu s-a putut descărca PDF-ul: {ex.Message}";
            return null;
        }
    }

    private static bool IsFisaRolMessage(SpvMessage m)
    {
        var type = m.MessageType ?? "";
        var subject = m.Subject ?? "";
        return type.Contains("FISA ROL", StringComparison.OrdinalIgnoreCase) ||
               type.Contains("FISA FISCALA", StringComparison.OrdinalIgnoreCase) ||
               type.Contains("FIȘĂ FISCALĂ", StringComparison.OrdinalIgnoreCase) ||
               subject.ContainsIgnoreCase("fisa rol") ||
               subject.ContainsIgnoreCase("fișa rol") ||
               subject.ContainsIgnoreCase("fisa sintetica") ||
               subject.ContainsIgnoreCase("fișa sintetică") ||
               subject.ContainsIgnoreCase("situatie sintetica");
    }

    private static DateTime ParseAnafDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DateTime.MinValue;
        var text = raw.Trim();
        if (DateTime.TryParseExact(text, AnafDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;
        if (DateTime.TryParse(text, CultureInfo.GetCultureInfo("ro-RO"), DateTimeStyles.None, out dt))
            return dt;
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return dt;
        return DateTime.MinValue;
    }

    private static string? FindLocalFile(SpvMessage message, CompanyProfile profile, ProfileStore store)
    {
        if (string.IsNullOrWhiteSpace(message.ExternalMessageId)) return null;
        var downloadsRoot = store.GetDownloadsDirectory(profile.CUI, profile.Slug);
        if (!Directory.Exists(downloadsRoot)) return null;

        var sanitizedId = SanitizeFileName(message.ExternalMessageId);
        var monthFolder = ParseMonthFolder(message.MessageDate);
        var messageDir = Path.Combine(downloadsRoot, monthFolder, sanitizedId);
        if (!Directory.Exists(messageDir))
        {
            var found = Directory.GetDirectories(downloadsRoot, sanitizedId, SearchOption.AllDirectories).FirstOrDefault();
            if (found is null) return null;
            messageDir = found;
        }

        var files = Directory.GetFiles(messageDir, "*.*", SearchOption.TopDirectoryOnly);
        return files.FirstOrDefault(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static string ParseMonthFolder(string messageDate)
    {
        var dt = ParseAnafDate(messageDate);
        if (dt > DateTime.MinValue) return dt.ToString("yyyy-MM");
        var m = Regex.Match(messageDate ?? "", @"(\d{4})[-/](\d{2})");
        return m.Success ? $"{m.Groups[1]}-{m.Groups[2]}" : "nesortat";
    }

    private static string Shorten(string s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = Regex.Replace(s.Trim(), @"\s+", " ");
        return s.Length <= max ? s : s[..max] + "…";
    }

    private sealed class FisaDocumentItem
    {
        public SpvMessage? Message { get; init; }
        public DateTime Date { get; init; }
        public string DisplayDate { get; init; } = "";
        public string Kind { get; init; } = "Fișă Rol";
        public string? LocalPath { get; set; }
        public string DisplayText =>
            $"{DisplayDate} — {Kind} #{Message?.ExternalMessageId}" +
            (LocalPath is not null ? "  [descărcat]" : "  [lipsește local — se descarcă]");
    }

    private sealed class AccountSummary
    {
        public AccountSummary(FisaRolPdfParser.Account a)
        {
            Code = a.Code;
            Details = Shorten(a.Name, 72);
            ObligatieTotala = a.ObligatieTotala;
            Incasari = a.Incasari;
            Neachitata = a.Neachitata;
            Accesorii = a.AccesoriiNeinstituite;
            Diferenta = a.TotalDeCompensat;
            Status = a.Status;
        }

        public string Code { get; }
        public string Details { get; }
        public decimal ObligatieTotala { get; }
        public decimal Incasari { get; }
        public decimal Neachitata { get; }
        public decimal Accesorii { get; }
        public decimal Diferenta { get; }
        public string Status { get; }
    }

    private sealed class CreditorRemain(string code, string name, decimal remain)
    {
        public string Code { get; } = code;
        public string Name { get; } = name;
        public decimal Remain { get; set; } = remain;
    }
}

public static class StringExtensions
{
    public static bool ContainsIgnoreCase(this string? s, string value) =>
        !string.IsNullOrEmpty(s) && s.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
}
