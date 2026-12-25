using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>Solicitări către ANAF SPV (fișa fiscală, declarații, date de identificare, etc.) prin cerere mTLS.
/// Afișează și istoricul cererilor trimise cu status și posibilitate de redescărcare.
/// Doar pentru persoane juridice (PJ). Include funcție de generare mesaj compensare pentru obligații de plată.</summary>
public sealed partial class RequestsView : ViewBase
{
    private SpvRequestService? _requestService;
    private SpvRequestResult? _lastResult;
    private SpvRequestType? _lastType;
    private int? _lastYear, _lastMonth, _lastStartMonth, _lastEndMonth;
    private string? _lastMotiv, _lastRegistrationNumber, _lastBranchCui;

    private readonly List<SpvRequestHistory> _history = new();
    private readonly ObservableCollection<RequestHistoryRow> _historyRows = new();

    public RequestsView()
    {
        InitializeComponent();
        for (var month = 1; month <= 12; month++)
            MonthBox.Items.Add(month.ToString("D2", CultureInfo.InvariantCulture));
        HistoryGrid.ItemsSource = _historyRows;
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _requestService = new SpvRequestService(profile, store);

        CuiBox.Text = profile.CUI;
        YearBox.Text = DateTime.Now.ToString("yyyy", CultureInfo.InvariantCulture);
        
        // Toate tipurile permise pentru profilul curent (PJ și PF/CNP)
        var allTypes = SpvRequestService.GetTypesForProfile(profile)
            .ToList();
        TypeBox.ItemsSource = allTypes;
        TypeBox.SelectedIndex = 0;

        CertificateText.Text = $"Certificat: {(string.IsNullOrWhiteSpace(profile.CertificateSubject) ? "(nu e selectat — se cere la trimitere)" : profile.CertificateSubject)}";
        RefreshButtons();
        LoadHistory();
    }

    public override void RefreshData()
    {
        LoadHistory();
        RefreshButtons();
    }

    private void LoadHistory()
    {
        if (Profile is null || Store is null)
            return;

        _requestService ??= new SpvRequestService(Profile, Store);
        var reconciled = _requestService.ReconcileHistoryWithMessages();

        _history.Clear();
        foreach (var h in reconciled)
            _history.Add(h);

        _historyRows.Clear();
        foreach (var h in _history)
            _historyRows.Add(new RequestHistoryRow(h));

        HistoryCountText.Text = $"({_historyRows.Count})";
    }

    private void RefreshHistory_Click(object sender, RoutedEventArgs e)
    {
        LoadHistory();
        StatusText.Text = $"Istoric reîmprospătat ({_historyRows.Count} cereri).";
    }

    private void HistoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is RequestHistoryRow row)
        {
            var h = row.History;
            var details = new StringBuilder();
            details.AppendLine($"Tip: {h.TipCerere} | ID solicitare: {(string.IsNullOrWhiteSpace(h.Id) ? "—" : h.Id)} | Status: {h.Status}");
            if (!string.IsNullOrWhiteSpace(h.MessageId))
                details.AppendLine($"ID mesaj SPV: {h.MessageId} | Data răspuns: {row.DataRaspunsDisplay}");
            if (!string.IsNullOrWhiteSpace(h.LocalFilePath))
                details.AppendLine($"Fișier local: {h.LocalFilePath}");
            if (!string.IsNullOrWhiteSpace(h.Error))
                details.AppendLine($"Eroare: {h.Error}");
            if (!string.IsNullOrWhiteSpace(h.RawResponse))
            {
                details.AppendLine();
                details.Append(h.RawResponse);
            }
            ResponseBox.Text = details.ToString();
        }
        RefreshButtons();
    }

    private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var type = TypeBox.SelectedItem as SpvRequestType;
        if (type is null)
            return;

        PeriodPanel.Visibility = type.RequiresPeriodMonths ? Visibility.Visible : Visibility.Collapsed;
        MotivPanel.Visibility = type.RequiresMotiv ? Visibility.Visible : Visibility.Collapsed;
        RegistrationPanel.Visibility = type.RequiresRegistrationNumber ? Visibility.Visible : Visibility.Collapsed;
        BranchPanel.Visibility = type.SupportsBranchCui ? Visibility.Visible : Visibility.Collapsed;
        YearBox.IsEnabled = type.RequiresYear;
        MonthBox.IsEnabled = type.RequiresMonth;
        StartMonthBox.IsEnabled = type.RequiresPeriodMonths;
        EndMonthBox.IsEnabled = type.RequiresPeriodMonths;

        // Afișează butonul de compensare doar pentru tipurile relevante
        var isPaymentType = type.Tip == "Obligatii de plata" || type.Tip == "Nota obligatiilor de plata";
        CompensareButton.IsEnabled = isPaymentType;
        CompensarePanel.Visibility = isPaymentType ? Visibility.Visible : Visibility.Collapsed;
        
        if (isPaymentType)
        {
            // Pre-populează analiza de compensare
            UpdateCompensareAnalysis();
        }
    }

    private void RefreshButtons()
    {
        var row = HistoryGrid.SelectedItem as RequestHistoryRow;
        var hasRowId = row is not null && (!string.IsNullOrWhiteSpace(row.Id) || !string.IsNullOrWhiteSpace(row.MessageId));
        var hasFile = row is not null && row.HasFile;

        DownloadButton.IsEnabled = _lastResult is { Ok: true } || hasFile || hasRowId;
        OpenFolderButton.IsEnabled = Profile is not null && Store is not null &&
            Directory.Exists(Path.Combine(Store!.GetDownloadsDirectory(Profile!.CUI, Profile!.Slug), "cereri"));
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_requestService is null || TypeBox.SelectedItem is not SpvRequestType type)
            return;

        if (string.IsNullOrWhiteSpace(CuiBox.Text))
        {
            StatusText.Text = "Introduceți CUI-ul.";
            return;
        }

        SendButton.IsEnabled = false;
        ResponseBox.Text = "Se trimite cererea…";
        StatusText.Text = "";

        try
        {
            var year = type.RequiresYear ? ParseNullableInt(YearBox.Text) : null;
            var month = ParseNullableInt(MonthBox.Text);
            var startMonth = ParseNullableInt(StartMonthBox.Text);
            var endMonth = ParseNullableInt(EndMonthBox.Text);

            var result = await _requestService.SendRequestAsync(
                type,
                CuiBox.Text.Trim(),
                year,
                month,
                MotivBox.Text,
                RegistrationBox.Text,
                BranchCuiBox.Text,
                startMonth,
                endMonth);

            _lastResult = result;
            _lastType = type;
            _lastYear = year;
            _lastMonth = month;
            _lastStartMonth = startMonth;
            _lastEndMonth = endMonth;
            _lastMotiv = MotivBox.Text;
            _lastRegistrationNumber = RegistrationBox.Text;
            _lastBranchCui = BranchCuiBox.Text;

            ResponseBox.Text = result.Ok
                ? $"Cerere trimisă cu succes.\nid_solicitare: {result.RequestId}\n\n{result.RawResponse}"
                : $"Eroare ANAF: {result.Error}\n\n{result.RawResponse}";

            if (result.Ok)
            {
                StatusText.Text = $"Cerere trimisă — {result.RequestId}. Documentul apare în SPV și se poate descărca.";
            }
            else
            {
                StatusText.Text = "Cerere eșuată — vezi răspunsul de mai sus.";
            }

            LoadHistory();
            RefreshButtons();
        }
        catch (Exception ex)
        {
            ResponseBox.Text = $"Eroare la trimitere: {ex.Message}";
            StatusText.Text = "Verifică certificatele și conexiunea la ANAF.";
        }
        finally
        {
            SendButton.IsEnabled = true;
        }
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_requestService is null)
            return;

        string? requestId = null;
        string? localPath = null;

        if (HistoryGrid.SelectedItem is RequestHistoryRow historyRow && historyRow.HasFile)
        {
            // Deschidem fișierul existent din cache local
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = historyRow.History.LocalFilePath,
                    UseShellExecute = true
                });
                StatusText.Text = "Fișier deschis din cache local.";
                return;
            }
            catch { /* ignorăm și încercăm să descărcăm din nou */ }
        }
        else if (HistoryGrid.SelectedItem is RequestHistoryRow histRow)
        {
            requestId = !string.IsNullOrWhiteSpace(histRow.MessageId) ? histRow.MessageId : histRow.Id;
        }
        else if (_lastResult is { Ok: true } result)
        {
            requestId = result.RequestId;
        }

        if (string.IsNullOrWhiteSpace(requestId))
        {
            StatusText.Text = "Selectați o cerere din istoric sau trimiteți una nouă.";
            return;
        }

        StatusText.Text = "Se descarcă documentul…";
        try
        {
            localPath = await _requestService.DownloadDocumentAsync(requestId);
            StatusText.Text = $"Document salvat: {localPath}";
            _requestService.UpdateRequestStatus(requestId, "Descărcată", localPath, string.Empty);
            LoadHistory();
            RefreshButtons();

            var psi = new System.Diagnostics.ProcessStartInfo { FileName = localPath, UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare: {ex.Message}";
            _requestService.UpdateRequestStatus(requestId ?? string.Empty, "Eroare descărcare", error: ex.Message);
            LoadHistory();
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null)
            return;
        var dir = Path.Combine(Store.GetDownloadsDirectory(Profile.CUI, Profile.Slug), "cereri");
        Directory.CreateDirectory(dir);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = dir, UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = $"Eroare: {ex.Message}"; }
    }

    private async void Compensare_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null)
        {
            StatusText.Text = "Nu există profil activ.";
            return;
        }

        try
        {
            StatusText.Text = "Analiză obligații de plată și notă de plată pentru compensare...";
            CompensareButton.IsEnabled = false;

            var requestService = new SpvRequestService(Profile, Store);
            
            // 1. Solicită și descarcă "Obligatii de plata"
            var obligatiiType = SpvRequestService.Types.First(t => t.Tip == "Obligatii de plata");
            var identifier = Profile.IsPersoanaFizica && !string.IsNullOrWhiteSpace(Profile.CNP)
                ? Profile.CNP
                : Profile.CUI;

            var obligatiiResult = await requestService.SendRequestAsync(
                obligatiiType, identifier, null, null, null, null, null, null, null);

            if (!obligatiiResult.Ok)
            {
                CompensareText.Text = $"Eroare la obținerea Obligațiilor de plată: {obligatiiResult.Error}";
                StatusText.Text = "Eroare la Obligații de plată.";
                return;
            }

            // Așteaptăm puțin ca documentul să fie disponibil
            await Task.Delay(2000);

            var obligatiiPath = await requestService.DownloadDocumentAsync(obligatiiResult.RequestId);
            
            // 2. Solicită și descarcă "Nota obligatiilor de plata"
            var notaType = SpvRequestService.Types.First(t => t.Tip == "Nota obligatiilor de plata");
            var notaResult = await requestService.SendRequestAsync(
                notaType, identifier, null, null, null, null, null, null, null);

            if (!notaResult.Ok)
            {
                CompensareText.Text = $"Eroare la obținerea Notei obligațiilor de plată: {notaResult.Error}";
                StatusText.Text = "Eroare la Notă obligațiilor de plată.";
                return;
            }

            await Task.Delay(2000);
            var notaPath = await requestService.DownloadDocumentAsync(notaResult.RequestId);

            // 3. Parsează ambele documente și generează mesajul de compensare
            var analysis = AnalyzePaymentCompensation(obligatiiPath, notaPath);
            CompensareText.Text = analysis;
            
            // Copiază în clipboard
            try { Clipboard.SetText(analysis); } catch { }

            StatusText.Text = "Analiză compensare generată și copiată în clipboard.";
            MessageBox.Show("Analiza de compensare a fost generată și copiată în clipboard.\nPoți lipi textul într-un e-mail sau document pentru Trezorerie.", 
                "Compensare Plăți", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            CompensareText.Text = $"Eroare la generarea analizei: {ex.Message}";
            StatusText.Text = $"Eroare: {ex.Message}";
        }
        finally
        {
            CompensareButton.IsEnabled = true;
        }
    }

    private string AnalyzePaymentCompensation(string obligatiiPath, string notaPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== ANALIZĂ COMPENSARE PLĂȚI ===");
        sb.AppendLine($"Generată: {DateTime.Now:dd.MM.yyyy HH:mm}");
        sb.AppendLine($"CUI: {Profile?.CUI}");
        sb.AppendLine($"Firmă: {Profile?.Name}");
        sb.AppendLine();
        sb.AppendLine("Sursă date:");
        sb.AppendLine($"  - Obligații de plată: {Path.GetFileName(obligatiiPath)}");
        sb.AppendLine($"  - Notă obligații de plată: {Path.GetFileName(notaPath)}");
        sb.AppendLine();

        // Parse PDF/XML content - simplified approach: read as text if possible
        var obligatiiContent = ReadDocumentText(obligatiiPath);
        var notaContent = ReadDocumentText(notaPath);

        sb.AppendLine("--- OBLIGAȚII DE PLATĂ (extras) ---");
        sb.AppendLine(Truncate(obligatiiContent, 3000));
        sb.AppendLine();
        sb.AppendLine("--- NOTĂ OBLIGAȚII DE PLATĂ (extras) ---");
        sb.AppendLine(Truncate(notaContent, 3000));
        sb.AppendLine();

        // Analiză simplificată: cautăm sumele și conturile
        var creditorAccounts = ExtractCreditorAccounts(obligatiiContent, notaContent);
        var debtorAccounts = ExtractDebtorAccounts(obligatiiContent, notaContent);

        sb.AppendLine("=== REZULTAT ANALIZĂ ===");
        if (creditorAccounts.Count > 0)
        {
            sb.AppendLine("CONTURI CU PLĂȚI ÎN PLUS (SOLD CREDITOR) - se pot compensa:");
            foreach (var acc in creditorAccounts)
                sb.AppendLine($"  • Cont: {acc.Account} | Sumă: {acc.Amount:N2} {acc.Currency} | Detalii: {acc.Details}");
        }
        else
        {
            sb.AppendLine("Nu s-au detectat conturi cu sold creditor (plăți în plus).");
        }
        sb.AppendLine();

        if (debtorAccounts.Count > 0)
        {
            sb.AppendLine("CONTURI CU DATORII (SOLD DEBITOR) - trebuie plătite:");
            foreach (var acc in debtorAccounts)
                sb.AppendLine($"  • Cont: {acc.Account} | Sumă: {acc.Amount:N2} {acc.Currency} | Detalii: {acc.Details}");
        }
        else
        {
            sb.AppendLine("Nu s-au detectat conturi cu sold debitor (datorii).");
        }
        sb.AppendLine();

        // Generează mesajul de compensare
        if (creditorAccounts.Count > 0 && debtorAccounts.Count > 0)
        {
            sb.AppendLine("=== MESAJ GENERAT PENTRU TREZORERIE (COMPENSARE) ===");
            sb.AppendLine();
            sb.AppendLine("DOMNUL DIRECTOR AL TREZORERIEI");
            sb.AppendLine();
            sb.AppendLine($"Subiect: Cerere compensare plăți - {Profile?.Name} (CUI {Profile?.CUI})");
            sb.AppendLine();
            sb.AppendLine("Prin prezenta, vă rugăm să efectuați compensarea între sumele achitate în plus și obligațiile de plată nerezolvate, conform art. 156 din Codul Fiscal, după cum urmează:");
            sb.AppendLine();

            foreach (var creditor in creditorAccounts)
            {
                var remaining = creditor.Amount;
                foreach (var debtor in debtorAccounts.Where(d => d.Amount > 0).OrderBy(d => d.Amount))
                {
                    if (remaining <= 0) break;
                    var toCompensate = Math.Min(remaining, debtor.Amount);
                    if (toCompensate > 0)
                    {
                        sb.AppendLine($"  → Compensare: {toCompensate:N2} {creditor.Currency} din contul {creditor.Account} (plată în plus) către contul {debtor.Account} (datorie)");
                        remaining -= toCompensate;
                        debtor.Amount -= toCompensate;
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine("Anexe: Obligații de plată și Notă obligații de plată emise de ANAF SPV.");
            sb.AppendLine($"Data: {DateTime.Now:dd.MM.yyyy}");
            sb.AppendLine($"Semnătură: ___________________");
        }
        else
        {
            sb.AppendLine("Nu se poate genera mesaj de compensare — nu există atât plăți în plus, cât și datorii de compensat.");
        }

        return sb.ToString();
    }

    private static string ReadDocumentText(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".txt" || ext == ".xml" || ext == ".json" || ext == ".csv")
                return File.ReadAllText(path);
            if (ext == ".pdf")
            {
                // Pentru PDF, returnăm un mesaj că nu putem parsa direct
                return $"[Fișier PDF: {Path.GetFileName(path)} - conținutul nu poate fi citit direct. Descărcați și verificați manual.]";
            }
            // ZIP - încercăm să extragem
            if (ext == ".zip")
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                var texts = new List<string>();
                foreach (var entry in zip.Entries)
                {
                    if (entry.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                        entry.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        using var stream = entry.Open();
                        using var reader = new StreamReader(stream);
                        texts.Add($"--- {entry.Name} ---");
                        texts.Add(reader.ReadToEnd());
                    }
                }
                return string.Join("\n", texts);
            }
        }
        catch (Exception ex)
        {
            return $"[Eroare citire fișier: {ex.Message}]";
        }
        return $"[Fișier necunoscut: {Path.GetFileName(path)}]";
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text ?? "";
        return text.Substring(0, maxLen) + "... [trunchiat]";
    }

    private sealed class AccountInfo
    {
        public string Account { get; set; } = "";
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "RON";
        public string Details { get; set; } = "";
    }

    private static List<AccountInfo> ExtractCreditorAccounts(string obligatiiContent, string notaContent)
    {
        var accounts = new List<AccountInfo>();
        var combined = obligatiiContent + "\n" + notaContent;
        
        // Căutăm pattern-uri pentru sold creditor / plăți în plus
        // Acesta este un parser simplificat - în producție ar trebui un parser PDF/XML complet
        var lines = combined.Split('\n');
        foreach (var line in lines)
        {
            var lower = line.ToLowerInvariant();
            if (lower.Contains("creditor") || lower.Contains("plata in plus") || lower.Contains("plată în plus") || 
                lower.Contains("sold creditor") || lower.Contains("suprapłată") || lower.Contains("suprapłata"))
            {
                // Încercăm să extragem contul și suma
                var acc = TryExtractAccountAndAmount(line);
                if (acc != null) accounts.Add(acc);
            }
        }
        return accounts.DistinctBy(a => a.Account).ToList();
    }

    private static List<AccountInfo> ExtractDebtorAccounts(string obligatiiContent, string notaContent)
    {
        var accounts = new List<AccountInfo>();
        var combined = obligatiiContent + "\n" + notaContent;
        
        var lines = combined.Split('\n');
        foreach (var line in lines)
        {
            var lower = line.ToLowerInvariant();
            if (lower.Contains("debitor") || lower.Contains("datorie") || lower.Contains("rest de plată") || 
                lower.Contains("rest de plata") || lower.Contains("sold debitor") || lower.Contains("neachitat"))
            {
                var acc = TryExtractAccountAndAmount(line);
                if (acc != null) accounts.Add(acc);
            }
        }
        return accounts.DistinctBy(a => a.Account).ToList();
    }

    private static AccountInfo? TryExtractAccountAndAmount(string line)
    {
        // Regex simplificat pentru conturi bancare RO + sume
        var accountMatch = System.Text.RegularExpressions.Regex.Match(line, @"RO\d{2}[A-Z]{4}\d{16}");
        var amountMatch = System.Text.RegularExpressions.Regex.Match(line, @"(\d+[.,]\d{2})\s*(RON|LEI|EUR|USD)?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        
        if (accountMatch.Success || amountMatch.Success)
        {
            return new AccountInfo
            {
                Account = accountMatch.Success ? accountMatch.Value : "Necunoscut",
                Amount = amountMatch.Success ? decimal.Parse(amountMatch.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : 0,
                Currency = amountMatch.Groups[2].Success ? amountMatch.Groups[2].Value.ToUpperInvariant() : "RON",
                Details = line.Trim().Length > 100 ? line.Trim().Substring(0, 100) + "..." : line.Trim()
            };
        }
        return null;
    }

    private void UpdateCompensareAnalysis()
    {
        // Poate fi extins pentru a afișa o analiză rapidă din istoricul local
        CompensareInfo.Text = "Selectați ultimele cereri de tip 'Obligatii de plata' și 'Nota obligatiilor de plata' din istoric, apoi apăsați 'Generează mesaj compensare'. Se vor descărca documentele, se vor analiza conturile și sumele, și se va genera textul pentru Trezorerie.";
    }

    private static int? ParseNullableInt(string? text) =>
        int.TryParse(text?.Trim(), out var v) && v > 0 ? v : (int?)null;

    private sealed class RequestHistoryRow
    {
        public RequestHistoryRow(SpvRequestHistory history)
        {
            History = history;
        }

        public SpvRequestHistory History { get; }
        public string Id => History.Id;
        public string TipCerere => History.TipCerere;
        public string CuiSauCnp => History.CuiSauCnp;
        public string CuiPui => History.CuiPui;
        public string An => History.An;
        public string NumarInregistrare => History.NumarInregistrare;
        public string Motiv => History.Motiv;
        public string MessageId => History.MessageId;
        public string Status => History.Status;
        public string Error => History.Error;
        public string DataTrimitereDisplay =>
            DateTimeOffset.TryParse(History.DataTrimitere, out var dt)
                ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : History.DataTrimitere;
        public string DataRaspunsDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(History.DataRaspuns))
                    return string.Empty;
                if (DateTime.TryParseExact(History.DataRaspuns.Trim(), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var exact))
                    return exact.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                return DateTimeOffset.TryParse(History.DataRaspuns, out var dt)
                    ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    : History.DataRaspuns;
            }
        }
        public string PeriodDisplay
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(History.LunaInceput) || !string.IsNullOrWhiteSpace(History.LunaSfarsit))
                {
                    var range = $"{History.LunaInceput.PadLeft(2, '0')}-{History.LunaSfarsit.PadLeft(2, '0')}";
                    return string.IsNullOrWhiteSpace(History.An) ? range : $"{History.An} ({range})";
                }
                return string.IsNullOrWhiteSpace(History.Luna)
                    ? (string.IsNullOrWhiteSpace(History.An) ? "" : History.An)
                    : (string.IsNullOrWhiteSpace(History.An) ? History.Luna : $"{History.An}-{History.Luna.PadLeft(2, '0')}");
            }
        }
        public string FileDisplay => HasFile ? Path.GetFileName(History.LocalFilePath) : "Nu";
        public string HasFileDisplay => HasFile ? "Da" : "Nu";
        public bool HasFile => !string.IsNullOrWhiteSpace(History.LocalFilePath) && File.Exists(History.LocalFilePath);
    }
}
