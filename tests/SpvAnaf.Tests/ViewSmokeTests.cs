using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;
using SpvAnaf.App.Views;
using Xunit;

namespace SpvAnaf.Tests;

[Collection("WpfUi")]
public sealed class ViewSmokeTests
{
    [Fact]
    public void DocumentsView_LoadsXaml_AndListsNonInvoiceDocuments()
    {
        RunSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "spv_docs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "51822847", Name = "Test PFA", Slug = "test-pfa" };
                store.SaveProfile(profile);

                var dlDir = Path.Combine(store.GetDownloadsDirectory(profile.CUI, profile.Slug), "2026-12", "957917559");
                Directory.CreateDirectory(dlDir);
                File.WriteAllBytes(Path.Combine(dlDir, "957917559.pdf"), "%PDF-1.4\n"u8.ToArray());

                store.SaveMessages(profile.CUI, profile.Slug, new[]
                {
                    new SpvMessage
                    {
                        Id = "944072159", ExternalMessageId = "944072159", DownloadId = "944072159",
                        UploadId = "null", MessageType = "RECIPISA",
                        Subject = "recipisa pentru CIF 51822847, tip D100",
                        MessageDate = "29.10.2026 09:39:10",
                        Payload = "{\"id\":\"944072159\",\"id_solicitare\":null,\"tip\":\"RECIPISA\"}"
                    },
                    new SpvMessage
                    {
                        Id = "957917559", ExternalMessageId = "957917559", DownloadId = "957917559",
                        UploadId = "null", MessageType = "SOMATII",
                        Subject = "Somatii si Titluri executorii",
                        MessageDate = "02.12.2026 06:50:15",
                        Payload = "{\"id\":\"957917559\",\"id_solicitare\":null,\"tip\":\"SOMATII\"}"
                    },
                    new SpvMessage
                    {
                        Id = "INV-1", ExternalMessageId = "INV-1", DownloadId = "INV-1",
                        MessageType = "FACTURA PRIMITA", Subject = "Factura", MessageDate = "01.12.2026 10:00:00"
                    }
                });

                var view = new DocumentsView();
                view.SetContext(profile, store);

                var grid = (DataGrid)view.FindName("DocumentsGrid")!;
                var rows = ((System.Collections.ICollection)grid.ItemsSource).Cast<object>().ToList();
                Assert.Equal(2, rows.Count);
                Assert.NotNull(view.FindName("PreviewButton"));
                Assert.NotNull(view.FindName("DownloadButton"));
                Assert.NotNull(view.FindName("PayloadButton"));

                var hasFileProp = rows[0].GetType().GetProperty("HasFile")!;
                var idProp = rows[0].GetType().GetProperty("ExternalMessageId")!;
                Assert.Equal("957917559", idProp.GetValue(rows[0]));
                Assert.True((bool)hasFileProp.GetValue(rows[0])!);
                Assert.Equal("944072159", idProp.GetValue(rows[1]));
                Assert.False((bool)hasFileProp.GetValue(rows[1])!);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void EtransportView_LoadsXaml_AndListsNotifications()
    {
        RunSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "spv_et_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "12345678", Name = "Test", Slug = "test" };
                store.SaveProfile(profile);
                store.SaveEtransportNotifications(profile.CUI, profile.Slug, new[]
                {
                    new EtransportNotification
                    {
                        Id = "1", MessageId = "1", Uit = "RO123", MessageType = "ITL",
                        Stare = "ok", Transportator = "Trans SRL", Cif = "87654321",
                        NumarVehicul = "ABC123", Perioada = "01-05", Data = "202412151030"
                    }
                });

                var view = new EtransportView();
                view.SetContext(profile, store);

                var grid = (DataGrid)view.FindName("EtransportGrid")!;
                var rows = ((System.Collections.ICollection)grid.ItemsSource).Cast<object>().ToList();

                Assert.Single(rows);
                Assert.Equal(8, grid.Columns.Count);
                Assert.Equal(
                    new[] { "UIT", "Dată", "Tip", "Stare", "Transportator", "CUI / CIF", "Nr. Vehicul", "Perioadă" },
                    grid.Columns.Select(column => column.Header?.ToString()));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void DownloadsView_LoadsXaml_AndListsFiles()
    {
        RunSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "spv_dl_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "12345678", Name = "Test", Slug = "test" };
                store.SaveProfile(profile);

                var downloads = store.GetDownloadsDirectory(profile.CUI, profile.Slug);
                Directory.CreateDirectory(Path.Combine(downloads, "2024-12"));
                File.WriteAllText(Path.Combine(downloads, "2024-12", "factura.xml"), "<x/>");

                var view = new DownloadsView();
                view.SetContext(profile, store);

                var grid = (DataGrid)view.FindName("FilesGrid")!;
                var rows = ((System.Collections.ICollection)grid.ItemsSource).Cast<object>().ToList();

                Assert.Single(rows);
                Assert.Equal(8, grid.Columns.Count);
                Assert.Equal(
                    new[] { "Nume", "Tip mesaj", "Emitent", "Subiect / Detalii", "Extensie", "Dimensiune", "Dată", "Cale relativă" },
                    grid.Columns.Select(column => column.Header?.ToString()));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void RequestsView_LoadsXaml_And_ListsRequestTypes()
    {
        RunSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "spv_req_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "12345678", Name = "Test", Slug = "test" };
                store.SaveProfile(profile);

                var view = new RequestsView();
                view.SetContext(profile, store);

                var combo = (ComboBox)view.FindName("TypeBox")!;
                Assert.True(combo.Items.Count >= 30);

                Assert.True(((System.Windows.Controls.TextBox)view.FindName("CuiBox")!).Text == "12345678");

                var historyGrid = (DataGrid)view.FindName("HistoryGrid")!;
                Assert.Equal(13, historyGrid.Columns.Count);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void SubmitDocumentsView_LoadsXaml_And_ScansPdfMetadata()
    {
        RunSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "spv_sub_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var pdfDir = Path.Combine(root, "declaratii");
                var subDir = Path.Combine(pdfDir, "Decembrie-2026");
                Directory.CreateDirectory(subDir);
                var pdfPath = Path.Combine(subDir, "D300_2026-12-01.pdf");
                File.WriteAllText(pdfPath, "%PDF-1.7\n/CreationDate (D:20261201120000)\n<declaratie300 cui=\"12345678\">\n/Type /Sig /ByteRange [0 10 20 30] /SubFilter /adbe.pkcs7.detached\n" + new string(' ', 220) + "\n%%EOF");
                // Alt CUI în XML, chiar dacă numele fișierului conține CUI-ul curent (caz real D301/D390 PFA).
                var otherPdfPath = Path.Combine(subDir, "D301_12345678_2026_11.pdf");
                File.WriteAllText(otherPdfPath, "%PDF-1.7\n/CreationDate (D:20261201120000)\n<declaratie301 cif=\"99999999\">\n/Type /Sig /ByteRange [0 10 20 30] /SubFilter /adbe.pkcs7.detached\n" + new string(' ', 220) + "\n%%EOF");
                // Fișier fără CUI detectabil — trebuie exclus la filtrarea pe CUI.
                File.WriteAllText(Path.Combine(subDir, "ghid.pdf"), "%PDF-1.7\n" + new string(' ', 220) + "\n%%EOF");

                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "12345678", Name = "Test", Slug = "test", SubmitDocumentsFolder = pdfDir };
                store.SaveProfile(profile);

                var view = new SubmitDocumentsView();
                view.SetContext(profile, store);

                var grid = (DataGrid)view.FindName("DocumentsGrid")!;
                var rows = ((System.Collections.ICollection)grid.ItemsSource).Cast<object>().ToList();
                Assert.Single(rows);
                Assert.Equal(10, grid.Columns.Count);

                var scanned = DocumentSubmissionScanner.InspectPdf(pdfPath);
                Assert.Equal("D300", scanned.DocumentType);
                Assert.Equal("2026-12-01", scanned.DocumentDate);
                Assert.Equal("12345678", scanned.Cui);
                Assert.True(scanned.IsValid);
                Assert.True(scanned.IsSigned);
                Assert.Equal("Pregătit", scanned.Status);

                var otherScanned = DocumentSubmissionScanner.ScanFolder(pdfDir, new(), "RO99999999");
                Assert.Single(otherScanned);
                Assert.Equal("D301_12345678_2026_11.pdf", otherScanned[0].FileName);
                Assert.Equal("99999999", otherScanned[0].Cui);
                // Doar documentele trimise (Status == "Trimis") pot primi recipisă
                // — aici D301 nu este trimis, deci nu are ReceiptId.
                Assert.True(string.IsNullOrWhiteSpace(otherScanned[0].ReceiptId));
                Assert.NotEqual("Recipisă OK", otherScanned[0].Status);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void DashboardView_LoadsXaml_WithoutErrors()
    {
        RunSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "spv_dash_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "12345678", Name = "Test SRL", Slug = "test" };
                store.SaveProfile(profile);

                var view = new DashboardView();
                view.SetContext(profile, store);

                Assert.Equal("Test SRL", ((TextBlock)view.FindName("CompanyBadge")!).Text);
                Assert.Equal("CUI: 12345678", ((TextBlock)view.FindName("CompanyCuiText")!).Text);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void InvoicesView_ShowsDirection_AndMessageColumns()
    {
        RunSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "spv_inv_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "12345678", Name = "Test", Slug = "test" };
                store.SaveProfile(profile);
                store.SaveReceivedInvoices(profile.CUI, profile.Slug, new[]
                {
                    new SpvInvoice
                    {
                        Id = "1",
                        ExternalInvoiceId = "EXT-1",
                        InvoiceSeries = "F1",
                        InvoiceNumber = "42",
                        InvoiceTypeCode = "90",
                        IssueDate = "2026-06-10",
                        SupplierName = "Furnizor SRL",
                        SupplierCif = "99",
                        BuyerCif = "12345678",
                        BuyerName = "Test",
                        Status = "Primită",
                        Currency = "RON",
                        MessageExternalId = "MSG-1"
                    }
                });

                foreach (var sent in new[] { true, false })
                {
                    InvoicesView view;
                    try
                    {
                        view = new InvoicesView(sent);
                        view.SetContext(profile, store);
                    }
                    catch (Exception ex)
                    {
                        Assert.Fail($"InvoicesView({sent}) a aruncat: {ex}");
                        throw;
                    }

                    var grid = (DataGrid)view.FindName("InvoicesGrid")!;
                    Assert.NotNull(grid);
                    var headers = grid.Columns.Select(c => c.Header?.ToString()).ToList();
                    Assert.Contains("Direcție", headers);
                    Assert.Contains("Tip (cod factură)", headers);
                    Assert.Contains("Mesaje", headers);
                    Assert.Contains("Erori", headers);
                }
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void Genereaza_capturi_pentru_noile_vizualizari()
    {
        const string outDir = @"C:\Users\Burghardt Norbert\Desktop\SPV_ANAF\_ui-preview";
        RunSta(() =>
        {
            Directory.CreateDirectory(outDir);
            var root = Path.Combine(Path.GetTempPath(), "spv_preview_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new ProfileStore(root);
                var profile = new CompanyProfile { CUI = "RO12345678", Name = "SRL Exemplu", Slug = "srl-exemplu" };
                store.SaveProfile(profile);

                store.SaveReceivedInvoices(profile.CUI, profile.Slug, new[]
                {
                    new SpvInvoice
                    {
                        Id = "1", ExternalInvoiceId = "EXT-1001", MessageExternalId = "MSG-1001",
                        InvoiceSeries = "F2026", InvoiceNumber = "1042", InvoiceTypeCode = "90",
                        DocumentLabel = "Factură", IssueDate = "2026-12-02",
                        SupplierCif = "RO98765432", SupplierName = "Furnizor Logistic SRL",
                        BuyerCif = profile.CUI, BuyerName = profile.Name,
                        TotalAmount = 12500.50m, Currency = "RON", Status = "Primită"
                    },
                    new SpvInvoice
                    {
                        Id = "2", ExternalInvoiceId = "EXT-1002", MessageExternalId = "MSG-1002",
                        InvoiceSeries = "F2026", InvoiceNumber = "1043", InvoiceTypeCode = "91",
                        DocumentLabel = "Factură", IssueDate = "2026-12-05",
                        SupplierCif = "RO98765432", SupplierName = "Furnizor Logistic SRL",
                        BuyerCif = profile.CUI, BuyerName = profile.Name,
                        TotalAmount = 830.00m, Currency = "RON", Status = "Primită"
                    }
                });

                store.SaveMessages(profile.CUI, profile.Slug, new[]
                {
                    new SpvMessage
                    {
                        Id = "MSG-1001", ExternalMessageId = "MSG-1001", DownloadId = "MSG-1001",
                        MessageType = "FACTURA PRIMITĂ", Subject = "Factura 1042", Status = "Citit",
                        MessageDate = "202612021030", IsRead = true, SenderCif = "RO98765432"
                    },
                    new SpvMessage
                    {
                        Id = "ERR-200", ExternalMessageId = "", DownloadId = "UPLOAD-200",
                        MessageType = "EROARE FACTURĂ", Subject = "Eroare validare factura 1043", Status = "Eroare",
                        MessageDate = "202612051115", IsRead = false
                    }
                });

                CaptureToFile(new SpvAnaf.App.Views.RequestsView(), profile, store, Path.Combine(outDir, "solicitari-spv.png"));
                CaptureToFile(new DownloadsView(), profile, store, Path.Combine(outDir, "arhiva-perioada.png"));
                CaptureToFile(new InvoicesView(false), profile, store, Path.Combine(outDir, "facturi-primite.png"));
                CaptureToFile(new AboutView(), profile, store, Path.Combine(outDir, "despre.png"));
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        });
    }

    private static void CaptureToFile(SpvAnaf.App.Views.ViewBase view, CompanyProfile profile, ProfileStore store, string path)
    {
        view.SetContext(profile, store);
        view.Measure(new System.Windows.Size(1500, 1000));
        view.Arrange(new System.Windows.Rect(0, 0, 1500, 1000));
        view.UpdateLayout();

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(1500, 1000, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(view);

        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void RunSta(Action action) => WpfTestHost.RunSta(action);
}
