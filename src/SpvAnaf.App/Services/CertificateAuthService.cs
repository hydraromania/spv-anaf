using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

public static class CertificateAuthService
{
    private const string SpvListUrl = "https://webserviced.anaf.ro/SPVWS2/rest/listaMesaje?zile=60";
    private const string ClientAuthEku = "1.3.6.1.5.5.7.3.2";

    public static X509Certificate2? SelectCertificate()
    {
        try
        {
            var validCerts = new X509Certificate2Collection();
            foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                using var store = new X509Store(StoreName.My, location);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                foreach (var cert in store.Certificates.Find(X509FindType.FindByTimeValid, DateTime.Now, false))
                {
                    // Doar certificate cu cheie privată, cu EKU Client Authentication și emise de o CA (nu self-signed de sistem).
                    if (!cert.HasPrivateKey || cert.Subject == cert.Issuer)
                        continue;
                    var hasClientAuth = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>()
                        .Any(e => e.EnhancedKeyUsages.OfType<System.Security.Cryptography.Oid>()
                            .Any(o => o.Value == ClientAuthEku));
                    if (hasClientAuth && !validCerts.Contains(cert))
                        validCerts.Add(cert);
                }
            }

            if (validCerts.Count == 0)
            {
                MessageBox.Show(
                    "Nu s-a găsit niciun certificat digital calificat pentru autentificare.\n\n" +
                    "Verificați în certmgr.msc > Personal că certificatul apare cu cheie privată și că tokenul USB este conectat.",
                    "Certificat digital", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            if (validCerts.Count == 1)
                return validCerts[0];

            var win = new CertificateSelectWindow(validCerts);
            return win.ShowDialog() == true ? win.SelectedCertificate : null;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Eroare la accesarea certificatelor: {ex.Message}", "Certificat digital", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    /// <summary>
    /// Autentificare mTLS la ANAF SPVWS2. Lista CUI-urilor vine exclusiv din răspunsul ANAF —
    /// nu se inventează nimic local. La prima folosire a cheii private apare promptul de parolă
    /// al furnizorului de certificat (ex. AlfaCloud), apoi cookie-jar-ul APM este salvat
    /// și reutilizat, deci semnătura nu mai e cerută la fiecare pornire.
    /// </summary>
    public static async Task<List<CompanyProfile>> DiscoverCompaniesFromCertificateAsync(X509Certificate2 cert)
    {
        var cuis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? error = null;

        try
        {
            var cookieJar = CookieJarPath(cert.Thumbprint ?? "");
            var (ok, body, err) = await SpvMtlsClient.GetAsync(SpvListUrl, cert.Thumbprint ?? "", cookieJar).ConfigureAwait(false);

            if (!ok)
            {
                error = err;
            }
            else
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("cui", out var cuiProp))
                    {
                        var raw = cuiProp.ValueKind == JsonValueKind.String ? cuiProp.GetString() : cuiProp.GetRawText();
                        foreach (var part in (raw ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
                            AddNormalizedCui(cuis, part);
                    }
                    if (root.TryGetProperty("cnp", out var cnpProp))
                    {
                        var rawCnp = cnpProp.ValueKind == JsonValueKind.String ? cnpProp.GetString() : cnpProp.GetRawText();
                        foreach (var part in (rawCnp ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
                            AddNormalizedCui(cuis, part);
                    }
                    if (root.TryGetProperty("mesaje", out var mesaje) && mesaje.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var msg in mesaje.EnumerateArray())
                        {
                            if (msg.TryGetProperty("cif", out var cif))
                                AddNormalizedCui(cuis, cif.ValueKind == JsonValueKind.Number ? cif.GetRawText() : cif.GetString());
                        }
                    }
                    if (cuis.Count == 0 && root.TryGetProperty("eroare", out var errProp))
                        error = $"ANAF SPV: {errProp.GetString()}\n\nNu există mesaje recente din care să rezulte lista de CUI-uri.";
                }
                catch (JsonException)
                {
                    error = "Răspuns neașteptat de la ANAF SPV (nu este JSON). Autentificarea cu certificatul nu a reușit.";
                }
            }
        }
        catch (Exception ex)
        {
            error = $"Conectarea la ANAF SPV a eșuat:\n{ex.Message}";
        }

        if (cuis.Count == 0)
        {
            MessageBox.Show(error ?? "ANAF nu a returnat niciun CUI pentru acest certificat.",
                "Autentificare SPV ANAF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return new List<CompanyProfile>();
        }

        var names = await LookupCompanyNamesAsync(cuis).ConfigureAwait(false);
        var list = new List<CompanyProfile>();
        foreach (var cui in cuis.OrderBy(c => c))
        {
            var name = names.TryGetValue(cui, out var n) && !string.IsNullOrWhiteSpace(n) ? n : $"Companie CUI {cui}";
            var slug = new string($"{name.ToLowerInvariant().Replace(' ', '-')}-{cui}"
                .Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
            var isPf = cui.Length == 13;
            list.Add(new CompanyProfile
            {
                CUI = cui,
                CNP = isPf ? cui : string.Empty,
                Name = name,
                Slug = string.IsNullOrWhiteSpace(slug) ? cui : slug,
                Environment = "Producție",
                CertificateThumbprint = cert.Thumbprint ?? string.Empty,
                CertificateSubject = cert.Subject
            });
        }
        return list;
    }

    /// <summary>Cookie-jar-ul APM reutilizat pentru toate apelurile mTLS ale unui certificat.</summary>
    public static string CookieJarPath(string thumbprint)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SPV_ANAF", "mtls");
        Directory.CreateDirectory(dir);
        var safe = string.IsNullOrWhiteSpace(thumbprint) ? "default" : thumbprint;
        return Path.Combine(dir, $"{safe}.cookies.txt");
    }

    /// <summary>Rezolvă thumbprint-ul fără interacțiune utilizator (nu deschide selecția de certificate). Folosit la sincronizare/fallback.</summary>
    public static string? TryResolveThumbprint(CompanyProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.CertificateThumbprint)) return null;
        return FindCertificate(profile.CertificateThumbprint)?.Thumbprint;
    }

    public static string? ResolveThumbprint(CompanyProfile profile, ProfileStore store)
    {
        if (!string.IsNullOrWhiteSpace(profile.CertificateThumbprint))
        {
            var stored = FindCertificate(profile.CertificateThumbprint);
            if (stored is not null)
                return stored.Thumbprint;
        }

        var cert = SelectCertificate();
        if (cert is null)
            return null;

        profile.CertificateThumbprint = cert.Thumbprint ?? string.Empty;
        profile.CertificateSubject = cert.Subject;
        store.SaveProfile(profile);
        return cert.Thumbprint;
    }

    private static X509Certificate2? FindCertificate(string thumbprint)
    {
        foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            using var store = new X509Store(StoreName.My, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
            foreach (var cert in matches)
            {
                if (cert.HasPrivateKey)
                    return cert;
            }
        }
        return null;
    }

    private static void AddNormalizedCui(HashSet<string> target, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        // Companii: CUI numeric; CNP-urile (13 cifre) nu sunt companii.
        if (digits.Length is >= 2 and <= 10)
            target.Add(digits);
    }

    private static async Task<Dictionary<string, string>> LookupCompanyNamesAsync(IEnumerable<string> cuis)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var payload = cuis.Where(c => long.TryParse(c, out _)).Take(100)
                .Select(c => new { cui = long.Parse(c), data = today }).ToArray();
            if (payload.Length == 0)
                return result;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var resp = await http.PostAsJsonAsync("https://webservicesp.anaf.ro/api/PlatitorTvaRest/v9/tva", payload).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return result;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("found", out var found) && found.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in found.EnumerateArray())
                {
                    if (!item.TryGetProperty("date_generale", out var dg))
                        continue;
                    var cuiStr = dg.TryGetProperty("cui", out var c)
                        ? (c.ValueKind == JsonValueKind.Number ? c.GetRawText() : c.GetString()) : null;
                    var denumire = dg.TryGetProperty("denumire", out var d) ? d.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(cuiStr) && !string.IsNullOrWhiteSpace(denumire))
                        result[cuiStr.Trim()] = denumire.Trim();
                }
            }
        }
        catch
        {
            // Denumirile sunt opționale; rămâne "Companie CUI ...".
        }
        return result;
    }
}
