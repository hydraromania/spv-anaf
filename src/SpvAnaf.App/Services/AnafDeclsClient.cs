using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SpvAnaf.App.Services;

/// <summary>
/// Transmitere declarații ANAF prin portalul decl.anaf.mfinante.gov.ro (F5 APM, autentificare cu certificat),
/// exact ca în DeclaratiiANAF: sesiune APM (/my.policy, vhost=standard) + POST multipart WAS6DUS/displayFile.do (linkdoc).
/// Răspunsul ANAF conține ID-ul recipisei în &lt;b style="color: #000000"&gt;ID&lt;/b&gt;, sau eroarea în text roșu (red"&gt;).
/// </summary>
public sealed class AnafDeclsClient
{
    public const string PortalBase = "https://decl.anaf.mfinante.gov.ro";
    public const string StareBase = "https://stare.anaf.ro/StareD112";
    private const string SubmitFirefoxAgent = "Mozilla/5.0 (Windows NT 5.1; rv:5.0) Gecko/20100101 Firefox/5.0";

    private readonly string _thumbprint;
    private readonly string _cookieJar;

    public AnafDeclsClient(string certificateThumbprint)
    {
        _thumbprint = certificateThumbprint;
        _cookieJar = CertificateAuthService.CookieJarPath(certificateThumbprint);
    }

    /// <summary>
    /// Deschide sesiunea F5 APM: GET portal; dacă răspunsul nu conține încă displayFile.do (session nou),
    /// autentifică cu POST /my.policy vhost=standard (certificate-based, fără parolă).
    /// </summary>
    public async Task<(bool Ok, string Error)> LoginAsync(CancellationToken cancellationToken = default)
    {
        var (ok, body, error) = await SpvMtlsClient.GetAsync(PortalBase, _thumbprint, _cookieJar, cancellationToken).ConfigureAwait(false);
        if (!ok) return (false, error);
        if (body.Contains("displayFile.do", StringComparison.OrdinalIgnoreCase))
            return (true, string.Empty);

        var login = Encoding.UTF8.GetBytes("vhost=standard");
        var (ok2, _, error2) = await SpvMtlsClient.PostBytesAsync(
            PortalBase + "/my.policy", _thumbprint, _cookieJar, login,
            "application/x-www-form-urlencoded", cancellationToken: cancellationToken).ConfigureAwait(false);
        return ok2 ? (true, string.Empty) : (false, error2);
    }

    /// <summary>Trimite PDF-ul semnat; returnează ID-ul recipisei (REC_ID) sau mesajul de eroare ANAF.</summary>
    public async Task<(bool Ok, string RecipisaId, string Message)> SubmitAsync(string pdfPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(pdfPath))
            return (false, string.Empty, "Fișierul PDF nu există pe disc.");

        var pdfBytes = await File.ReadAllBytesAsync(pdfPath, cancellationToken).ConfigureAwait(false);
        var boundary = "---" + DateTime.UtcNow.Ticks.ToString("x");

        // Multipart identic cu DeclaratiiANAF: name="linkdoc", filename=calea completă, UTF-8.
        var header = Encoding.UTF8.GetBytes(
            $"--{boundary}\r\n" +
            $"Content-Disposition: form-data; name=\"linkdoc\"; filename=\"{pdfPath}\"\r\n" +
            "Content-Type: application/pdf\r\n\r\n");
        var footer = Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n");

        var body = new byte[header.Length + pdfBytes.Length + footer.Length];
        Buffer.BlockCopy(header, 0, body, 0, header.Length);
        Buffer.BlockCopy(pdfBytes, 0, body, header.Length, pdfBytes.Length);
        Buffer.BlockCopy(footer, 0, body, header.Length + pdfBytes.Length, footer.Length);

        var (ok, resp, error) = await SpvMtlsClient.PostBytesAsync(
            PortalBase + "/WAS6DUS/displayFile.do", _thumbprint, _cookieJar, body,
            $"multipart/form-data; boundary={boundary}", SubmitFirefoxAgent, cancellationToken).ConfigureAwait(false);
        if (!ok) return (false, string.Empty, error);

        var text = Encoding.UTF8.GetString(resp);

        // Eroare ANAF: text roșu ... red">MESAJ ...<
        var redIdx = text.IndexOf("red\">", StringComparison.OrdinalIgnoreCase);
        if (redIdx >= 0)
        {
            var start = redIdx + "red\">".Length;
            var end = text.IndexOf('<', start);
            var msg = end > start ? text[start..end] : text[start..];
            return (false, string.Empty, "Server ANAF: " + msg.Trim());
        }

        var recipisaId = ParseRecipisaId(text);
        if (string.IsNullOrEmpty(recipisaId))
            return (false, string.Empty, "ANAF nu a returnat un ID de recipisă. Răspuns: " + Truncate(text, 400));

        return (true, recipisaId, string.Empty);
    }

    /// <summary>Extrage REC_ID din răspunsul displayFile.do: &lt;b style="color: #000000"&gt;ID&lt;/b&gt;. Funcție pură, testabilă.</summary>
    public static string? ParseRecipisaId(string? response)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        const string marker = "<b style=\"color: #000000\">";
        var idx = response.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var start = idx + marker.Length;
        var end = response.IndexOf('<', start);
        var id = (end > start ? response[start..end] : response[start..]).Trim();
        return id.Length == 0 ? null : id;
    }

    /// <summary>Descarcă recipisa din stare.anaf.ro (ObtineRecipisa?numefisier=&lt;ID&gt;.pdf).</summary>
    public async Task<(bool Ok, string Error)> DownloadReceiptAsync(string recipisaId, string destPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(recipisaId)) return (false, "ID recipisă gol.");
        var url = $"{StareBase}/ObtineRecipisa?numefisier={Uri.EscapeDataString(recipisaId + ".pdf")}";
        var (ok, bytes, error) = await SpvMtlsClient.GetBytesAsync(url, _thumbprint, _cookieJar, cancellationToken).ConfigureAwait(false);
        if (!ok) return (false, error);
        await File.WriteAllBytesAsync(destPath, bytes, cancellationToken).ConfigureAwait(false);
        return (true, string.Empty);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}