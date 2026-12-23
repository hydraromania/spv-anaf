using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>Fișa Rol / Fișa Fiscală — solicitare directă, analiză conturi și generație mesaj compensare.</summary>
public sealed partial class FisaRolView : ViewBase
{
    private SpvRequestService? _requestService;
    private readonly ObservableCollection<AccountSummary> _accounts = new();
    private FisaRolPdfParser.Analysis? _analysis;

    public FisaRolView()
    {
        InitializeComponent();
        AccountsGrid.ItemsSource = _accounts;
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _requestService = new SpvRequestService(profile, store);
        CuiBox.Text = Profile.IsPersoanaFizica && !string.IsNullOrWhiteSpace(Profile.CNP)
            ? Profile.CNP
            : Profile.CUI;
        RequestStatusText.Text = string.Empty;
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null) return;
        AnalyzeLatestFisaRol();
    }

    private void RefreshDocs_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        RequestStatusText.Text = "Se verifică documentele SPV pentru ultima Fișă Rol…";
        AnalyzeLatestFisaRol();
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
                RequestStatusText.Text = $"Fișa Rol solicitată — id_solicitare: {result.RequestId}. Documentul va apărea în SPV.";
                System.Windows.MessageBox.Show($"Cerere Fișa Rol trimisă cu succes!\n\nid_solicitare: {result.RequestId}\n\nDocumentul va apărea în secțiunea Documente SPV și va fi analizat automat de aici.",
                    "Fișa Rol", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                RequestStatusText.Text = $"Eroare ANAF: {result.Error}";
                System.Windows.MessageBox.Show($"Eroare la solicitarea Fișei Rol:\n{result.Error}", "Fișa Rol - Eroare",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex)
        {
            RequestStatusText.Text = $"Eroare: {ex.Message}";
            System.Windows.MessageBox.Show($"Eroare: {ex.Message}", "Fișa Rol - Eroare", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RequestButton.IsEnabled = true;
        }
    }

    private void AnalyzeLatestFisaRol()
    {
        if (Profile is null || Store is null) return;

        _accounts.Clear();
        _analysis = null;
        CompensationHint.Text = string.Empty;
        TotalPlatiText.Text = "0,00 RON";
        TotalDatoriiText.Text = "0,00 RON";
        TotalDisponibilText.Text = "0,00 RON";
        GenerateMessageButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        CompensationMessageBox.Text = string.Empty;

        var messages = Store.LoadMessages(Profile.CUI, Profile.Slug);
        var fisaMessages = messages
            .Where(m =>
                m.MessageType.Contains("FISA ROL", StringComparison.OrdinalIgnoreCase) ||
                m.MessageType.Contains("FIȘĂ FISCALĂ", StringComparison.OrdinalIgnoreCase) ||
                m.MessageType.Contains("FISA FISCALA", StringComparison.OrdinalIgnoreCase) ||
                m.Subject.ContainsIgnoreCase("fisa rol") ||
                m.Subject.ContainsIgnoreCase("fișa rol"))
            .OrderByDescending(m =>
            {
                if (DateTimeOffset.TryParse(m.MessageDate, out var dt)) return dt;
                return DateTimeOffset.MinValue;
            })
            .ToList();

        if (fisaMessages.Count == 0)
        {
            LatestFisaInfo.Text = "Nu s-a găsit nicio Fișă Rol / Fișă Fiscală în documentele SPV. Solicitați una de mai sus sau sincronizați documentele.";
            return;
        }

        var latest = fisaMessages.First();
        var localFile = FindLocalFile(latest, Profile, Store);
        LatestFisaInfo.Text = $"Ultima Fișa Rol: {latest.MessageDate} · {latest.MessageType} · {(string.IsNullOrWhiteSpace(latest.Subject) ? "(fără subiect)" : latest.Subject)}" +
            (localFile is null ? " — fișierul nu este descărcat local (Descarcați-l din Documente SPV)." : $" — fișier: {Path.GetFileName(localFile)}");

        if (localFile is null || !File.Exists(localFile)) return;

        string rawText;
        try
        {
            rawText = FisaRolPdfParser.ExtractText(localFile);
        }
        catch (Exception ex)
        {
            LatestFisaInfo.Text += $" Nu s-a putut citi PDF-ul: {ex.Message}";
            return;
        }

        _analysis = FisaRolPdfParser.Analyze(rawText, localFile, latest.MessageDate);

        foreach (var a in _analysis.Accounts)
            _accounts.Add(new AccountSummary(a));

        var hasCompensation = _analysis.ConturiCreditor > 0 && _analysis.ConturiDebitor > 0;
        TotalPlatiText.Text = $"{_analysis.TotalPlati:N2} RON";
        TotalDatoriiText.Text = $"{_analysis.TotalDatorii:N2} RON";
        TotalDisponibilText.Text = $"{_analysis.TotalDisponibil:N2} RON";

        CompensationHint.Text = hasCompensation
            ? $"Detectate {_analysis.ConturiCreditor} conturi cu plăți în plus ({_analysis.TotalDisponibil:N2} RON) și {_analysis.ConturiDebitor} conturi cu datorii ({_analysis.TotalDatorii:N2} RON). Generați mesajul de compensare pentru Trezorerie."
            : $"S-au identificat {_analysis.Accounts.Count} conturi.{(hasCompensation ? "" : " Nu există diferențe de compensat în acest moment.")}";

        GenerateMessageButton.IsEnabled = hasCompensation;
        CopyButton.IsEnabled = hasCompensation;
    }

    private void GenerateMessage_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || _analysis is null) return;

        var creditors = _analysis.Accounts.Where(a => a.Sold > 0).OrderByDescending(a => a.Sold).ToList();
        var debtors = _analysis.Accounts.Where(a => a.Sold < 0).OrderBy(a => a.Sold).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("Subiect: Compensare plăți — Trezorerie");
        sb.AppendLine();

        sb.AppendLine($"Stimată echipă Trezorerie,");
        sb.AppendLine();
        sb.AppendLine("Prin prezenta vă solicităm aprobarea unei compensații dintre sumele achitate în plus pe anumite conturi bugetare și obligațiile de plată nerezolvate pe alte conturi, conform ultimei Fișe Rol primite de la ANAF SPV.");
        sb.AppendLine();
        sb.AppendLine($"Sursă: Fișa Rol / Fișa Fiscală — {(_analysis.SourceFile is { Length: > 0 } ? Path.GetFileName(_analysis.SourceFile) : "nespecificat")}");
        sb.AppendLine($"Data generării: {DateTime.Now:dd.MM.yyyy}");
        sb.AppendLine();
        sb.AppendLine("SUMAR:");
        sb.AppendLine($"  • Total plăți efectuate (surplus disponibil): {_analysis.TotalDisponibil:N2} RON");
        sb.AppendLine($"  • Total datorii de acoperit: {_analysis.TotalDatorii:N2} RON");
        sb.AppendLine();

        if (creditors.Count > 0)
        {
            sb.AppendLine("Conturi cu plăți în plus (surplus):");
            foreach (var c in creditors)
                sb.AppendLine($"  - {c.Code} — {c.Name}: {c.Sold:N2} RON");
            sb.AppendLine();
        }

        if (debtors.Count > 0)
        {
            sb.AppendLine("Conturi cu datorii:");
            foreach (var d in debtors)
                sb.AppendLine($"  - {d.Code} — {d.Name}: {(-d.Sold):N2} RON");
            sb.AppendLine();
        }

        sb.AppendLine("Propunere de compensare (rămâne de aprobat de către Trezorerie):");
        var remainingCreditors = creditors.Select(c => new CreditorRemain(c.Code, c.Name, c.Sold)).ToList();
        foreach (var debtor in debtors)
        {
            var need = -debtor.Sold;
            foreach (var cred in remainingCreditors.Where(c => c.Remain > 0).ToList())
            {
                if (need <= 0) break;
                var take = Math.Min(need, cred.Remain);
                if (take > 0)
                {
                    sb.AppendLine($"  - Mutați {take:N2} RON din contul {cred.Code} ({cred.Name}) către contul {debtor.Code} ({debtor.Name}).");
                    need -= take;
                    cred.Remain -= take;
                }
            }
        }

        sb.AppendLine();
        sb.AppendLine("Anexe: ultima Fișa Rol / Fișă Fiscală emise de ANAF SPV (PDF).");
        sb.AppendLine();
        sb.AppendLine("Vă mulțumim,");
        sb.AppendLine($"Departament Contabilitate — {Profile.Name} (CUI {Profile.CUI})");
        sb.AppendLine($"{DateTime.Now:dd.MM.yyyy}");

        CompensationMessageBox.Text = sb.ToString();

        try { Clipboard.SetText(sb.ToString()); } catch { }

        GenerateMessageButton.IsEnabled = true;
        CopyButton.IsEnabled = true;
        RequestStatusText.Text = $"Mesaj de compensare generat (total datorii {_analysis.TotalDatorii:N2} RON) și copiat în clipboard.";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(CompensationMessageBox.Text);
            RequestStatusText.Text = "Text copiat în clipboard.";
        }
        catch { }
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
            ?? files.FirstOrDefault(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static string ParseMonthFolder(string messageDate)
    {
        if (DateTime.TryParse(messageDate, out var dt)) return dt.ToString("yyyy-MM");
        var m = Regex.Match(messageDate, @"(\d{4})[-/](\d{2})");
        return m.Success ? $"{m.Groups[1]}-{m.Groups[2]}" : "nesortat";
    }

    private sealed class AccountSummary
    {
        public AccountSummary(FisaRolPdfParser.Account a)
        {
            Account = a.Code;
            Details = a.Name.Length > 60 ? a.Name.Substring(0, 60) + "…" : a.Name;
            Plati = a.Plati;
            Datorii = a.Datorii;
            Sold = a.Sold;
            Tip = a.Tip;
        }

        public string Account { get; set; } = "";
        public string Details { get; set; } = "";
        public decimal Plati { get; set; }
        public decimal Datorii { get; set; }
        public decimal Sold { get; set; }
        public string Currency { get; set; } = "RON";
        public string Tip { get; set; } = "";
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
