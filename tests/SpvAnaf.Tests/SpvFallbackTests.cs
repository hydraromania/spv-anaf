using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.IO.Compression;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;
using Xunit;

namespace SpvAnaf.Tests;

/// <summary>
/// Verifică două cerințe: (1) Client ID/Secret se completează automat la nivel de aplicație,
/// (2) canalul cu certificat digital cade automat pe token OAuth2 când certificatul lipsește.
/// </summary>
public sealed class SpvFallbackTests : IDisposable
{
    private readonly string rootDir = Path.Combine(
        Path.GetTempPath(), "SPV_ANAF_FallbackTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void AnafClientStore_SalveazaSiReincarcaCredentialeleCriptat()
    {
        var path = Path.Combine(rootDir, "anaf-client.json");
        var store = new AnafClientStore(path) { ClientSecret = "secret-test-123" };
        store.Save();

        var raw = File.ReadAllText(path);
        Assert.Contains("dpapi:", raw);
        Assert.DoesNotContain("secret-test-123", raw);

        var reloaded = new AnafClientStore(path);
        reloaded.Load();
        Assert.Equal("secret-test-123", reloaded.ClientSecret);
        Assert.False(string.IsNullOrWhiteSpace(reloaded.ClientId));
    }

    [Fact]
    public void AnafClientStore_CompleteazaAutomatProfilulFaraASuprascrieValoriExistente()
    {
        var path = Path.Combine(rootDir, "anaf-client.json");
        var store = new AnafClientStore(path) { ClientSecret = "secret-test-123" };
        store.Save();
        store.Load();

        var emptyProfile = new CompanyProfile();
        store.ApplyTo(emptyProfile);
        Assert.Equal(store.ClientId, emptyProfile.ClientId);
        Assert.Equal("secret-test-123", emptyProfile.ClientSecret);
        Assert.False(string.IsNullOrWhiteSpace(emptyProfile.ApiBaseUrl));
        Assert.False(string.IsNullOrWhiteSpace(emptyProfile.RedirectUri));

        var existing = new CompanyProfile { ClientId = "custom-id", ClientSecret = "custom-secret" };
        store.ApplyTo(existing);
        Assert.Equal("custom-id", existing.ClientId);
        Assert.Equal("custom-secret", existing.ClientSecret);
    }

    [Fact]
    public async Task SyncSpv_FaraCertificatDisponibil_TreceAutomatPeCanalulCuToken()
    {
        var store = new ProfileStore(rootDir);
        var profile = new CompanyProfile
        {
            CUI = "RO12345678",
            Slug = "test-firma",
            Name = "Test Firma",
            ApiBaseUrl = "http://127.0.0.1:1/FCTEL/rest",
            // Thumbprint inexistent în magazinul Windows => canalul cu certificat nu e disponibil.
            CertificateThumbprint = "0000000000000000000000000000000000000000"
        };
        using var http = new HttpClient(new TokenStubHandler());
        var service = new SyncService(store, profile, http);

        var result = await service.SyncSpvAsync(59);

        Assert.Equal(3, result.MessagesNew);
        Assert.Equal(1, result.InvoicesNew);
        Assert.Equal(3, store.LoadMessages(profile.CUI, profile.Slug).Count);
        var log = store.ReadSyncLog(profile.CUI, profile.Slug);
        Assert.Contains("SPV sincronizat", log);
    }

    public void Dispose()
    {
        if (Directory.Exists(rootDir))
            Directory.Delete(rootDir, recursive: true);
    }

    private sealed class TokenStubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            var url = request.RequestUri!.ToString();
            if (url.Contains("descarcare", StringComparison.OrdinalIgnoreCase))
                response.Content = new ByteArrayContent(BuildZip());
            else
                response.Content = new StringContent(MessagesJson(), Encoding.UTF8, "application/json");
            return Task.FromResult(response);
        }

        private static byte[] BuildZip()
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                var entry = zip.CreateEntry("factura.xml");
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(UblXml());
            }
            return stream.ToArray();
        }

        private static string MessagesJson() => """
            { "mesaje": [
              { "id": "MSG-001", "data_creare": "202612011030", "tip": "FACTURA PRIMITA", "detalii": "F1", "cif_emitent": "RO1", "cif_receptor": "RO12345678", "id_solicitare": "DL-001", "status": "nou" },
              { "id": "MSG-002", "data_creare": "202612011029", "tip": "POPRIRE", "detalii": "P", "cif_emitent": "RO1", "cif_receptor": "RO12345678", "id_solicitare": "", "status": "nou" },
              { "id": "MSG-003", "data_creare": "202612011028", "tip": "SOMATIE", "detalii": "S", "cif_emitent": "RO1", "cif_receptor": "RO12345678", "id_solicitare": "", "status": "nou" }
            ], "numar_total_pagini": 1, "numar_total_inregistrari": 3 }
            """;

        private static string UblXml() => """
            <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                     xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                     xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:ID>FA-100</cbc:ID><cbc:IssueDate>2026-11-20</cbc:IssueDate>
              <cac:AccountingSupplierParty><cac:Party><cac:PartyName><cbc:Name>Furnizor SRL</cbc:Name></cac:PartyName></cac:Party></cac:AccountingSupplierParty>
              <cac:AccountingCustomerParty><cac:Party><cac:PartyName><cbc:Name>Client SRL</cbc:Name></cac:PartyName></cac:Party></cac:AccountingCustomerParty>
              <cac:LegalMonetaryTotal><cbc:PayableAmount currencyID="RON">119</cbc:PayableAmount></cac:LegalMonetaryTotal>
            </Invoice>
            """;
    }
}
