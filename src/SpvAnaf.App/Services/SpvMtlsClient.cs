using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SpvAnaf.App.Services;

/// <summary>
/// Client mTLS pentru ANAF SPVWS2 (webserviced.anaf.ro).
/// Canalul F5 APM cere certificatul prin renegociere TLS, iar operațiunea cu cheia privată
/// declanșează promptul de parolă/PIN al furnizorului de certificat (ex. AlfaCloud).
/// Se folosește curl.exe nativ din Windows (backend Schannel) care gestionează renegocierea corect,
/// cu cookie-jar pentru sesiunea APM.
/// </summary>
public static class SpvMtlsClient
{
    private const string CurlPath = @"C:\Windows\System32\curl.exe";

    /// <summary>GET mTLS; returnează corpul răspunsului ca text (JSON sau XML).</summary>
    public static async Task<(bool Ok, string Body, string Error)> GetAsync(
        string url,
        string certificateThumbprint,
        string cookieJarPath,
        CancellationToken cancellationToken = default)
    {
        var (ok, bytes, error) = await GetBytesAsync(url, certificateThumbprint, cookieJarPath, cancellationToken)
            .ConfigureAwait(false);
        return (ok, ok ? Encoding.UTF8.GetString(bytes) : string.Empty, error);
    }

    /// <summary>GET mTLS; returnează corpul răspunsului ca bytes (PDF, ZIP, JSON).</summary>
    public static async Task<(bool Ok, byte[] Body, string Error)> GetBytesAsync(
        string url,
        string certificateThumbprint,
        string cookieJarPath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(CurlPath))
            return (false, Array.Empty<byte>(), "curl.exe nu este disponibil în C:\\Windows\\System32.");

        var bodyFile = Path.Combine(Path.GetTempPath(), $"spv_{Guid.NewGuid():N}.bin");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = CurlPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-sS");
            psi.ArgumentList.Add("-L");
            psi.ArgumentList.Add("--max-time");
            psi.ArgumentList.Add("300");
            psi.ArgumentList.Add("--cert");
            psi.ArgumentList.Add($"CurrentUser\\MY\\{certificateThumbprint}");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(cookieJarPath);
            psi.ArgumentList.Add("-b");
            psi.ArgumentList.Add(cookieJarPath);
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(bodyFile);
            psi.ArgumentList.Add("-w");
            psi.ArgumentList.Add("%{http_code}");
            psi.ArgumentList.Add(url);

            using var proc = new Process { StartInfo = psi };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(320));

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* proces deja oprit */ }
                return (false, Array.Empty<byte>(), "Apelul ANAF a depășit timpul limitei de 5 minute.\n\n" +
                    "Verifică dacă fereastra «Aplică semnătura electronică» (AlfaCloud) sau «Windows Security» " +
                    "este deschisă și introdu parola certificatului. Operația cu cheia privată are loc în renegocierea TLS.");
            }

            var status = stdout.ToString().Trim().Split('\n').LastOrDefault()?.Trim() ?? string.Empty;
            var body = File.Exists(bodyFile) ? await File.ReadAllBytesAsync(bodyFile, cancellationToken).ConfigureAwait(false) : Array.Empty<byte>();
            var errorText = stderr.ToString().Trim();
            var bodyText = Encoding.UTF8.GetString(body);

            if (bodyText.Contains("Certificatul nu a fost prezentat", StringComparison.OrdinalIgnoreCase))
                return (false, body, "ANAF nu a primit certificatul. Asigurați-vă că este conectat și că parola a fost introdusă în fereastra furnizorului de certificat.");
            if (bodyText.Contains("Cod 057", StringComparison.OrdinalIgnoreCase) || bodyText.Contains("Eroare transmitere", StringComparison.OrdinalIgnoreCase))
                return (false, body, bodyText);
            if (!string.IsNullOrEmpty(errorText) && body.Length == 0)
                return (false, body, errorText);

            return (true, body, string.Empty);
        }
        finally
        {
            try { if (File.Exists(bodyFile)) File.Delete(bodyFile); } catch { /* cleanup */ }
        }
    }
}
