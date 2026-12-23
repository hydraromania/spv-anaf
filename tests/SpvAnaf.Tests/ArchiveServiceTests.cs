using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.Tests;

public class ArchiveServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"spv-test-{Guid.NewGuid():N}");
    private readonly ProfileStore _store;
    private readonly CompanyProfile _profile;

    public ArchiveServiceTests()
    {
        Directory.CreateDirectory(_root);
        _store = new ProfileStore(_root);
        _profile = new CompanyProfile
        {
            CUI = "RO12345678",
            Name = "SRL Test",
            Slug = "srl-test",
            DownloadFolder = Path.Combine(_root, "downloads")
        };
        _store.SaveProfile(_profile);

        var received = new SpvInvoice
        {
            Id = "inv-primita-1",
            ExternalInvoiceId = "EXT-100",
            MessageExternalId = "MSG-100",
            InvoiceSeries = "S1",
            InvoiceNumber = "100",
            InvoiceTypeCode = "90",
            DocumentLabel = "Factură",
            IssueDate = "2026-05-15",
            SupplierCif = "RO98765432",
            SupplierName = "Furnizor SRL",
            BuyerCif = "RO12345678",
            BuyerName = "SRL Test",
            TotalAmount = 1234.56m,
            Currency = "RON",
            Status = "Primită",
            XmlPath = Path.Combine(_root, "factura.xml")
        };
        File.WriteAllText(received.XmlPath, "<factura/>", Encoding.UTF8);

        var sent = new SpvInvoice
        {
            Id = "inv-trimisa-1",
            ExternalInvoiceId = "EXT-200",
            MessageExternalId = "MSG-200",
            InvoiceSeries = "S2",
            InvoiceNumber = "200",
            InvoiceTypeCode = "90",
            DocumentLabel = "Factură",
            IssueDate = "2026-05-20",
            SupplierCif = "RO12345678",
            SupplierName = "SRL Test",
            BuyerCif = "RO98765432",
            BuyerName = "Client SRL",
            TotalAmount = 999.00m,
            Currency = "RON",
            Status = "Trimisă",
            UploadId = "UPLOAD-200"
        };

        _store.SaveReceivedInvoices(_profile.CUI, _profile.Slug, new[] { received });
        _store.SaveSentInvoices(_profile.CUI, _profile.Slug, new[] { sent });

        _store.SaveMessages(_profile.CUI, _profile.Slug, new[]
        {
            new SpvMessage
            {
                Id = "msg-100",
                ExternalMessageId = "MSG-100",
                DownloadId = "MSG-100",
                MessageType = "FACTURA PRIMITĂ",
                Subject = "Factura 100",
                Status = "Citit",
                MessageDate = "202605151030",
                IsRead = true
            },
            new SpvMessage
            {
                Id = "msg-err-200",
                ExternalMessageId = "",
                DownloadId = "UPLOAD-200",
                MessageType = "EROARE FACTURĂ",
                Subject = "Eroare validare factura 200",
                Status = "Eroare",
                MessageDate = "202605201100",
                IsRead = false
            }
        });
    }

    [Fact]
    public void Creaza_arhiva_pentru_perioada_si_manifest()
    {
        var service = new ArchiveService(_store, _profile);

        var result = service.BuildArchive(
            new DateTime(2026, 05, 01),
            new DateTime(2026, 05, 31),
            true,
            true,
            true);

        Assert.True(File.Exists(result.ZipPath));
        Assert.Equal(2, result.InvoiceCount);
        Assert.Equal(2, result.MessageCount);
        Assert.True(result.Bytes > 0);

        using var archive = ZipFile.Open(result.ZipPath, ZipArchiveMode.Read);
        var names = new HashSet<string>(archive.Entries.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        Assert.Contains("manifest.csv", names);

        var manifestEntry = archive.GetEntry("manifest.csv");
        Assert.NotNull(manifestEntry);
        using var reader = new StreamReader(manifestEntry!.Open(), Encoding.UTF8);
        var manifest = reader.ReadToEnd();
        Assert.Contains("S1;100", manifest);
        Assert.Contains("S2;200", manifest);

        var errorsEntry = archive.GetEntry("mesaje/mesaje.json");
        Assert.NotNull(errorsEntry);
        var list = service.ListArchives();
        Assert.Single(list);
        Assert.Equal(result.ZipPath, list[0].FullName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
