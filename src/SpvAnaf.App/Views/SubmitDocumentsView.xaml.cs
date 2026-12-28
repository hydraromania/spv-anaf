using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// View pentru scanarea documentelor PDF (declarații ANAF), verificare validitate/semnătură
/// și urmărirea transmiterii / recipiselor SPV.
/// </summary>
public sealed partial class SubmitDocumentsView : ViewBase
{
    private const string PortalUrl = "https://www.e-guvernare.ro/";

    private readonly ObservableCollection<SubmittedDocumentRow> _rows = new();
    private List<SubmittedDocument> _documents = new();
    private SyncService? _sync;
    private SpvRequestService? _requestService;

    public SubmitDocumentsView() : base()
    {
        InitializeComponent();
        DocumentsGrid.ItemsSource = _rows;
        UpdateButtons();
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _sync = new SyncService(store, profile, App.HttpClient);
        _requestService = new SpvRequestService(profile, store);
        FolderPathBox.Text = profile.SubmitDocumentsFolder;
        _documents = store.LoadSubmittedDocuments(profile.CUI, profile.Slug);

        if (!string.IsNullOrWhiteSpace(profile.SubmitDocumentsFolder) && Directory.Exists(profile.SubmitDocumentsFolder))
            ScanCurrentFolder(save: false);
        else
            BindRows();
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null) return;
        FolderPathBox.Text = Profile.SubmitDocumentsFolder;
        var messages = Store.LoadMessages(Profile.CUI, Profile.Slug);
        var updated = DocumentSubmissionScanner.ReconcileReceipts(_documents, messages);
        if (updated > 0)
            Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);
        BindRows();
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        var dialog = new OpenFolderDialog
        {
            Title = "Selectează folderul cu documente PDF pentru transmitere",
            InitialDirectory = Directory.Exists(Profile.SubmitDocumentsFolder)
                ? Profile.SubmitDocumentsFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog() != true) return;

        Profile.SubmitDocumentsFolder = dialog.FolderName;
        FolderPathBox.Text = dialog.FolderName;
        Store.SaveProfile(Profile);
        ScanCurrentFolder(save: true);
    }

    private void ScanFolder_Click(object sender, RoutedEventArgs e) => ScanCurrentFolder(save: true);

    private void ScanCurrentFolder(bool save)
    {
        if (Profile is null || Store is null) return;
        var folder = Profile.SubmitDocumentsFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = "Alege mai întâi un folder valid pentru scanarea fișierelor PDF.";
            return;
        }

        _documents = DocumentSubmissionScanner.ScanFolder(folder, _documents, Profile.CUI);
        var messages = Store.LoadMessages(Profile.CUI, Profile.Slug);
        DocumentSubmissionScanner.ReconcileReceipts(_documents, messages);

        if (save)
            Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);

        BindRows();
        var validCount = _documents.Count(d => d.IsValid);
        var signedCount = _documents.Count(d => d.IsSigned);
        var okCount = _documents.Count(d => d.Status == "Recipisă OK");
        StatusText.Text = $"Scanate (inclusiv subfoldere) pentru CUI {Profile.CUI}: {_documents.Count} PDF-uri ({validCount} valide, {signedCount} semnate, {okCount} cu recipisă OK).";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderPathBox.Text;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = "Folderul nu există sau nu a fost configurat.";
            return;
        }
        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
    }

    private void OpenPdf_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentsGrid.SelectedItem is not SubmittedDocumentRow row) return;
        if (!File.Exists(row.Doc.FilePath))
        {
            StatusText.Text = "Fișierul PDF nu mai există pe disc.";
            return;
        }
        Process.Start(new ProcessStartInfo { FileName = row.Doc.FilePath, UseShellExecute = true });
    }

    private void OpenPortal_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = PortalUrl, UseShellExecute = true });
        StatusText.Text = "Portalul e-guvernare.ro a fost deschis în browser. După încărcare, apasă „Marchează ca trimis”.";
    }

    private async void SendDocument_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        if (DocumentsGrid.SelectedItem is not SubmittedDocumentRow row) return;

        if (!row.Doc.IsValid || !row.Doc.IsSigned)
        {
            var warn = MessageBox.Show(
                $"Documentul „{row.FileName}” este marcat ca {(row.Doc.IsValid ? "nesemnat" : "invalid")}.\nVrei să continui totuși?",
                "Confirmare", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (warn != MessageBoxResult.Yes) return;
        }

        var thumbprint = CertificateAuthService.ResolveThumbprint(Profile, Store);
        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            StatusText.Text = "Selectează un certificat valid pentru ANAF.";
            return;
        }

        try
        {
            SendDocButton.IsEnabled = false;
            StatusText.Text = $"Se trimite „{row.FileName}” către ANAF (decl.anaf.mfinante.gov.ro)…";

            var client = new AnafDeclsClient(thumbprint);
            var login = await client.LoginAsync();
            if (!login.Ok)
            {
                row.Doc.Status = "Eroare";
                row.Doc.ErrorReason = login.Error;
                Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);
                BindRows();
                StatusText.Text = "Autentificare ANAF eșuată: " + login.Error;
                return;
            }

            var (ok, recipisaId, message) = await client.SubmitAsync(row.Doc.FilePath);
            if (!ok)
            {
                row.Doc.Status = "Eroare";
                row.Doc.ErrorReason = message;
                Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);
                BindRows();
                StatusText.Text = "Trimitere eșuată: " + message;
                MessageBox.Show(message, "Trimite documentul", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            row.Doc.Status = "Trimis";
            row.Doc.SentAt = DateTimeOffset.Now.ToString("O");
            row.Doc.ReceiptId = recipisaId;
            row.Doc.ErrorReason = string.Empty;
            Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);
            BindRows();
            StatusText.Text = $"Trimis către ANAF. ID recipisă: {recipisaId}. Apasă „Verifică recipise SPV” sau „Deschide recipisa”.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare trimitere: {ex.Message}";
            MessageBox.Show(ex.Message, "Trimite documentul", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateButtons();
        }
    }

    private void MarkSent_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null) return;
        if (DocumentsGrid.SelectedItem is not SubmittedDocumentRow row) return;

        if (!row.Doc.IsValid || !row.Doc.IsSigned)
        {
            var confirm = MessageBox.Show(
                $"Documentul „{row.FileName}” este marcat ca {(row.Doc.IsValid ? "nesemnat" : "invalid")}.\nVrei să îl marchezi totuși ca trimis?",
                "Confirmare", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
        }

        row.Doc.Status = "Trimis";
        row.Doc.SentAt = DateTimeOffset.Now.ToString("O");
        row.Doc.ErrorReason = string.Empty;
        Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);
        BindRows();
        StatusText.Text = $"Marcat ca trimis: {row.FileName}. După procesare ANAF apasă „Verifică recipise SPV”.";
    }

    private async void CheckReceipts_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null || _sync is null) return;
        try
        {
            CheckReceiptsButton.IsEnabled = false;
            StatusText.Text = "Se sincronizează mesajele SPV pentru verificarea recipiselor…";
            await _sync.SyncSpvMessagesOnlyAsync(cancellationToken: default);
            var messages = Store.LoadMessages(Profile.CUI, Profile.Slug);
            var updated = DocumentSubmissionScanner.ReconcileReceipts(_documents, messages);
            Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);
            BindRows();
            StatusText.Text = updated > 0
                ? $"Actualizate {updated} documente cu recipise / erori din SPV."
                : "Sincronizare finalizată. Nicio recipisă nouă potrivită încă.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare verificare recipise: {ex.Message}";
            MessageBox.Show(ex.Message, "Verificare recipise SPV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            CheckReceiptsButton.IsEnabled = true;
        }
    }

    private async void OpenReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (Profile is null || Store is null || _requestService is null) return;
        if (DocumentsGrid.SelectedItem is not SubmittedDocumentRow row) return;

        var doc = row.Doc;
        if (!string.IsNullOrWhiteSpace(doc.ReceiptFilePath) && File.Exists(doc.ReceiptFilePath))
        {
            Process.Start(new ProcessStartInfo { FileName = doc.ReceiptFilePath, UseShellExecute = true });
            return;
        }

        if (string.IsNullOrWhiteSpace(doc.ReceiptId))
        {
            StatusText.Text = "Acest document nu are încă o recipisă asociată în SPV.";
            return;
        }

        try
        {
            OpenReceiptButton.IsEnabled = false;
            StatusText.Text = $"Se descarcă recipisa {doc.ReceiptId}…";
            var path = await _requestService.DownloadDocumentAsync(doc.ReceiptId);
            doc.ReceiptFilePath = path;
            Store.SaveSubmittedDocuments(Profile.CUI, Profile.Slug, _documents);
            BindRows();
            StatusText.Text = $"Recipisă salvată: {path}";
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare descărcare recipisă: {ex.Message}";
        }
        finally
        {
            UpdateButtons();
        }
    }

    private void DocumentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        var row = DocumentsGrid.SelectedItem as SubmittedDocumentRow;
        var hasSelection = row is not null;
        OpenPdfButton.IsEnabled = hasSelection;
        SendDocButton.IsEnabled = hasSelection;
        MarkSentButton.IsEnabled = hasSelection;
        OpenReceiptButton.IsEnabled = row is not null && (!string.IsNullOrWhiteSpace(row.Doc.ReceiptId) || File.Exists(row.Doc.ReceiptFilePath));
    }

    private void BindRows()
    {
        _rows.Clear();
        foreach (var d in _documents)
            _rows.Add(new SubmittedDocumentRow(d));
        UpdateButtons();
    }

    private sealed class SubmittedDocumentRow(SubmittedDocument doc)
    {
        public SubmittedDocument Doc { get; } = doc;
        public string FileName => Doc.FileName;
        public string DocumentType => Doc.DocumentType;
        public string DocumentDate => Doc.DocumentDate;
        public string ValidDisplay => Doc.IsValid ? "Da" : "Nu";
        public string SignedDisplay => Doc.IsSigned ? "Da" : "Nu";
        public string Status => Doc.Status;
        public string SentAtDisplay =>
            DateTimeOffset.TryParse(Doc.SentAt, out var dt)
                ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : Doc.SentAt;
        public string ReceiptDisplay =>
            !string.IsNullOrWhiteSpace(Doc.ReceiptText) ? Doc.ReceiptText
            : !string.IsNullOrWhiteSpace(Doc.ReceiptId) ? $"ID {Doc.ReceiptId}"
            : string.Empty;
        public string ErrorReason => Doc.ErrorReason;
        public string DetailsSummary =>
            string.IsNullOrEmpty(Doc.Cui)
                ? $"{Doc.ValidationDetails} • {Doc.SignatureDetails}"
                : $"CUI {Doc.Cui} • {Doc.ValidationDetails} • {Doc.SignatureDetails}";
    }
}
