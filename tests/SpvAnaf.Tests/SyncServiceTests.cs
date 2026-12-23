using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;
using Xunit;

namespace SpvAnaf.Tests;

public sealed class SyncServiceTests : IDisposable
{
    private readonly string rootDir = Path.Combine(
        Path.GetTempPath(), "SPV_ANAF_Tests", Guid.NewGuid().ToString("N"));
    private readonly CompanyProfile profile = new()
    {
        CUI = "RO12345678",
        Slug = "test-firma",
        Name = "Test Firma",
        ApiBaseUrl = "http://127.0.0.1:1/FCTEL/rest"
    };
    private readonly ProfileStore store;
    private readonly List<HttpRequestMessage> recorded = new();
    private readonly HttpClient http;

    public SyncServiceTests()
    {
        store = new ProfileStore(rootDir);
        http = new HttpClient(new StubHandler(recorded));
    }

    [Fact]
    public async Task SyncSpv_PrimaSincronizare_DescarcareZipSIfaceFacturi()
    {
        var service = new SyncService(store, profile, http);
        var first = await service.SyncSpvAsync(59);

        Assert.Equal(3, first.MessagesNew);
        Assert.Equal(1, first.InvoicesNew);

        var messages = store.LoadMessages(profile.CUI, profile.Slug);
        Assert.Equal(3, messages.Count);
        Assert.All(messages, m => Assert.False(m.IsRead));
        Assert.Equal(new[] { "FACTURA PRIMITA", "POPRIRE", "SOMATIE" }, messages.Select(m => m.MessageType).ToArray());

        var invoices = store.LoadReceivedInvoices(profile.CUI, profile.Slug);
        Assert.Single(invoices);
        var invoice = invoices[0];
        Assert.Equal("FA-RF-100", invoice.ExternalInvoiceId);
        Assert.Equal("MSG-001", invoice.MessageExternalId);
        Assert.Equal("Factură", invoice.DocumentLabel);
        Assert.Equal("RO10000001", invoice.SupplierCif);
        Assert.Equal("Furnizor SRL", invoice.SupplierName);
        Assert.Contains("Arad", invoice.SupplierAddress);
        Assert.Equal("RO12345678", invoice.BuyerCif);
        Assert.Equal("Client SRL", invoice.BuyerName);
        Assert.Equal("2026-11-20", invoice.IssueDate);
        Assert.Equal("2026-12-05", invoice.DueDate);
        Assert.Equal("RON", invoice.Currency);
        Assert.Equal(900m, invoice.TaxExclusiveAmount);
        Assert.Equal(198m, invoice.TaxAmount);
        Assert.Equal(1098m, invoice.TotalAmount);
        Assert.Single(invoice.Items);
        Assert.Equal("Consultație", invoice.Items[0].Name);
        Assert.Equal(2m, invoice.Items[0].Quantity);
        Assert.Equal("C62", invoice.Items[0].UnitCode);
        Assert.Equal(450m, invoice.Items[0].UnitPrice);
        Assert.Equal(900m, invoice.Items[0].LineTotal);
        Assert.Equal(19m, invoice.Items[0].VatPercent);
        Assert.True(File.Exists(invoice.XmlPath));
        Assert.True(File.Exists(invoice.ZipPath));
        Assert.EndsWith(".zip", invoice.ZipPath);

        var log = store.ReadSyncLog(profile.CUI, profile.Slug);
        Assert.Contains("SPV sincronizat", log);
        Assert.DoesNotContain("access_token", log);
        Assert.DoesNotContain("refresh_token", log);

        var second = await service.SyncSpvAsync(59);
        Assert.Equal(0, second.MessagesNew);
        Assert.Equal(3, store.LoadMessages(profile.CUI, profile.Slug).Count);
        Assert.Single(store.LoadReceivedInvoices(profile.CUI, profile.Slug));
        Assert.Single(recorded, r => r.RequestUri!.ToString().Contains("descarcare"));
    }

    [Fact]
    public void SpvJsonParsesTipuriDeschise()
    {
        var body = File.ReadAllText(FixturePath("spv-messages.json"));
        var messages = AnafSpvClient.ParseMessages(body);

        Assert.Equal(3, messages.Count);
        Assert.Equal("MSG-001", messages[0].ExternalMessageId);
        Assert.Equal("FACTURA PRIMITA", messages[0].MessageType);
        Assert.Equal("DL-001", messages[0].DownloadId);
        Assert.Equal("POPRIRE", messages[1].MessageType);
        Assert.Equal("SOMATIE", messages[2].MessageType);
        Assert.Equal("RO10000001", messages[0].SenderCif);
        Assert.Equal("RO12345678", messages[0].ReceiverCif);
    }

    [Fact]
    public void SpvXmlFallbackParses()
    {
        var body = File.ReadAllText(FixturePath("spv-messages.xml"));
        var messages = AnafSpvClient.ParseMessages(body);

        Assert.Equal(2, messages.Count);
        Assert.Equal("MSG-XML-1", messages[0].ExternalMessageId);
        Assert.Equal("COMUNICARE", messages[0].MessageType);
        Assert.Equal("EROARE FACTURA", messages[1].MessageType);
        Assert.Equal("DL-XML", messages[0].DownloadId);
        Assert.Equal("DL-XML-2", messages[1].DownloadId);
    }

    [Fact]
    public void UblInvoiceParserParsesFactura()
    {
        var parser = new UblInvoiceParser();
        var parsed = parser.Parse(File.ReadAllText(FixturePath("ubl-invoice.xml")));

        Assert.Equal("Invoice", parsed.DocumentType);
        Assert.Equal("380", parsed.InvoiceTypeCode);
        Assert.Equal("FA-RF-100", parsed.Id);
        Assert.Equal("FA-RF", parsed.Series);
        Assert.Equal("100", parsed.Number);
        Assert.Equal(new DateTime(2026, 11, 20), parsed.IssueDate);
        Assert.Equal(new DateTime(2026, 12, 5), parsed.DueDate);
        Assert.Equal("RON", parsed.Currency);
        Assert.Equal("Furnizor SRL", parsed.Supplier.Name);
        Assert.Equal("RO10000001", parsed.Supplier.Cif);
        Assert.Contains("Arad", parsed.Supplier.Address.City);
        Assert.Contains("România", parsed.Supplier.Address.Country);
        Assert.Equal("Client SRL", parsed.Buyer.Name);
        Assert.Equal("RO12345678", parsed.Buyer.Cif);
        Assert.Equal(900m, parsed.TaxExclusiveAmount);
        Assert.Equal(198m, parsed.TaxAmount);
        Assert.Equal(1098m, parsed.PayableAmount);

        var line = Assert.Single(parsed.Items);
        Assert.Equal("1", line.Id);
        Assert.Equal("Consultație", line.Name);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal("C62", line.UnitCode);
        Assert.Equal(450m, line.UnitPrice);
        Assert.Equal(900m, line.LineTotal);
        Assert.Equal(19m, line.VatPercent);
    }

    [Fact]
    public void EtransportListaFaraMesajeEsteListaGoala()
    {
        var empty = AnafEtransportClient.ParseMessages(File.ReadAllText(FixturePath("etransport-empty.json")));
        Assert.Empty(empty);

        var errorsArrayEmpty = AnafEtransportClient.ParseMessages(
            """{"ExecutionStatus":1,"Errors":[{"errorMessage":"Nu exista mesaje in ultimele 60 zile"}]}""");
        Assert.Empty(errorsArrayEmpty);

        var normal = AnafEtransportClient.ParseMessages(File.ReadAllText(FixturePath("etransport-messages.json")));
        Assert.Single(normal);
        Assert.Equal("UIT-RO-001", normal[0].MessageId);
        Assert.Equal("ok", normal[0].Status);
    }

    [Fact]
    public async Task SyncEtransportSalveazaSiDedupeaza()
    {
        var service = new SyncService(store, profile, http);
        var first = await service.SyncEtransportAsync(59);

        Assert.Equal(1, first.EtransportNew);
        var saved = store.LoadEtransportNotifications(profile.CUI, profile.Slug);
        Assert.Single(saved);
        Assert.Equal("UIT-RO-001", saved[0].MessageId);
        Assert.Equal("Transport SRL", saved[0].Transportator);

        var second = await service.SyncEtransportAsync(59);
        Assert.Equal(0, second.EtransportNew);
        Assert.Single(store.LoadEtransportNotifications(profile.CUI, profile.Slug));

        var etDir = Path.Combine(store.GetDownloadsDirectory(profile.CUI, profile.Slug), "etransport");
        Assert.True(Directory.GetFiles(etDir, "etransport-RO12345678-*.json").Any());
        var log = store.ReadSyncLog(profile.CUI, profile.Slug);
        Assert.Contains("e-Transport sincronizat", log);
        Assert.DoesNotContain("access_token", log);
    }

    [Fact]
    public async Task GetAllMessagesPagedAsyncReadsMultiplePagesAndDeduplicates()
    {
        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            Assert.Contains("listaMesajePaginatieFactura", url);
            if (url.Contains("pagina=1"))
                return JsonResponse("""{"numar_total_pagini":2,"mesaje":[{"id":"M1","data_creare":"202612011000","cif":"51822847","tip":"FACTURA TRIMISA","detalii":"d1","id_solicitare":"S1"},{"id":"M2","data_creare":"202612011001","cif":"51822847","tip":"FACTURA PRIMITA","detalii":"d2","id_solicitare":"S2"}]}""");
            if (url.Contains("pagina=2"))
                return JsonResponse("""{"numar_total_pagini":2,"mesaje":[{"id":"M2","data_creare":"202612011001","cif":"51822847","tip":"FACTURA PRIMITA","detalii":"d2","id_solicitare":"S2"},{"id":"M3","data_creare":"202612011002","cif":"51822847","tip":"FACTURA TRIMISA","detalii":"d3","id_solicitare":"S3"}]}""");
            return JsonResponse("""{"eroare":"pagina invalida"}""", System.Net.HttpStatusCode.BadRequest);
        });

        using var http = new HttpClient(handler);
        var store = new ProfileStore(Path.Combine(Path.GetTempPath(), $"spv-paged-{Guid.NewGuid():N}"));
        var profile = new CompanyProfile { CUI = "51822847", AccessToken = "tok", TokenExpiresAt = DateTimeOffset.UtcNow.AddHours(1).ToString("o") };
        var client = new AnafSpvClient(http, profile, store);

        var messages = await client.GetAllMessagesPagedAsync(59, profile.CUI);
        Assert.Equal(3, messages.Count);
        Assert.Equal(new[] { "M1", "M2", "M3" }, messages.Select(m => m.ExternalMessageId).ToArray());
    }

    [Fact]
    public async Task SyncEfacturaAsyncThrowsUnauthorizedWhenTokenMissing()
    {
        var store = new ProfileStore(Path.Combine(Path.GetTempPath(), $"spv-auth-{Guid.NewGuid():N}"));
        var profile = new CompanyProfile { CUI = "51822847", AccessToken = string.Empty, RefreshToken = string.Empty };
        using var http = new HttpClient(new StubHandler(_ => JsonResponse("{}")));
        var service = new SyncService(store, profile, http);

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SyncEfacturaAsync());
        Assert.True(SyncService.IsAuthError(ex));
    }

    [Fact]
    public async Task SyncEtransportAsyncMarksAuthFailedWhenTokenMissing()
    {
        var store = new ProfileStore(Path.Combine(Path.GetTempPath(), $"spv-etauth-{Guid.NewGuid():N}"));
        var profile = new CompanyProfile { CUI = "51822847", AccessToken = string.Empty, RefreshToken = string.Empty };
        using var http = new HttpClient(new StubHandler(_ => JsonResponse("{}", HttpStatusCode.Unauthorized)));
        var service = new SyncService(store, profile, http);

        var result = await service.SyncEtransportAsync();
        Assert.True(result.AuthFailed);
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    public void Dispose()
    {
        if (Directory.Exists(rootDir))
            Directory.Delete(rootDir, recursive: true);
        http.Dispose();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage>? stubFunc;
        private readonly List<HttpRequestMessage> recorded;
        private readonly byte[] zipBytes;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> stubFunc)
        {
            this.stubFunc = stubFunc;
            this.recorded = new List<HttpRequestMessage>();
            this.zipBytes = Array.Empty<byte>();
        }

        public StubHandler(List<HttpRequestMessage> recorded)
        {
            this.recorded = recorded;
            var ubl = File.ReadAllText(FixturePath("ubl-invoice.xml"));
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                var invoice = zip.CreateEntry("Factura.xml");
                using (var writer = new StreamWriter(invoice.Open(), Encoding.UTF8))
                    writer.Write(ubl);
                var signature = zip.CreateEntry("semnatura.semn");
                using (var sigWriter = new StreamWriter(signature.Open()))
                    sigWriter.Write("<semn/>");
                var pdf = zip.CreateEntry("factura.pdf");
                using (var pdfWriter = new StreamWriter(pdf.Open()))
                    pdfWriter.Write("%PDF-1.4");
            }
            zipBytes = stream.ToArray();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (stubFunc is not null)
                return Task.FromResult(stubFunc(request));

            recorded.Add(request);
            var url = request.RequestUri!.ToString();
            var response = new HttpResponseMessage(HttpStatusCode.OK);

            if (url.Contains("descarcare", StringComparison.OrdinalIgnoreCase))
            {
                response.Content = new ByteArrayContent(zipBytes);
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
            }
            else if (url.Contains("transformare", StringComparison.OrdinalIgnoreCase))
            {
                response.Content = new StringContent("%PDF-1.4", Encoding.UTF8, "application/pdf");
            }
            else if (url.Contains("ETRANSPORT", StringComparison.OrdinalIgnoreCase))
            {
                response.Content = new StringContent(File.ReadAllText(FixturePath("etransport-messages.json")), Encoding.UTF8, "application/json");
            }
            else
            {
                response.Content = new StringContent(PagedJson(), Encoding.UTF8, "application/json");
            }

            return Task.FromResult(response);
        }

        private static HttpResponseMessage JsonResponse(string json, HttpStatusCode code = HttpStatusCode.OK) =>
            new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private static string PagedJson() =>
            """
            { "mesaje": [
              { "id": "MSG-001", "data_creare": "202612011030", "tip": "FACTURA PRIMITA", "detalii": "Factura RO-F-100", "cif_emitent": "RO10000001", "cif_receptor": "RO12345678", "id_solicitare": "DL-001", "status": "nou" },
              { "id": "MSG-002", "data_creare": "202612011029", "tip": "POPRIRE", "detalii": "Poprire", "cif_emitent": "RO10000001", "cif_receptor": "RO12345678", "id_solicitare": "", "status": "nou" },
              { "id": "MSG-003", "data_creare": "202612011028", "tip": "SOMATIE", "detalii": "Somatie", "cif_emitent": "RO10000001", "cif_receptor": "RO12345678", "id_solicitare": "", "status": "nou" }
            ], "titlu": "Mesaje", "cui": "RO12345678", "numar_total_pagini": 1, "numar_total_inregistrari": 3 }
            """;
    }
}
