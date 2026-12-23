using System.IO;
using System.Text.Json;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

/// <summary>Acces SPVWS2 direct prin certificat, fără OAuth/client_id/client_secret.</summary>
public sealed class SpvCertificateClient(CompanyProfile profile, ProfileStore store)
{
    private const string BaseUrl = "https://webserviced.anaf.ro/SPVWS2/rest";

    public async Task<IReadOnlyList<SpvMessage>> GetMessagesAsync(int days = 59, CancellationToken cancellationToken = default)
    {
        if (days is < 1 or > 59)
            throw new ArgumentOutOfRangeException(nameof(days), "Numărul de zile trebuie să fie între 1 și 59.");
        var body = await GetTextAsync($"listaMesaje?zile={days}", cancellationToken);
        return ParseMessages(body, profile.CUI);
    }

    public async Task<byte[]> DownloadAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var thumbprint = ResolveThumbprint();
        var jar = CertificateAuthService.CookieJarPath(thumbprint);
        var (ok, bytes, error) = await SpvMtlsClient.GetBytesAsync(
            $"{BaseUrl}/descarcare?id={Uri.EscapeDataString(id.Trim())}", thumbprint, jar, cancellationToken);
        if (!ok)
            throw new InvalidDataException(error);
        if (!bytes.AsSpan().StartsWith("PK"u8) && !bytes.AsSpan().StartsWith("%PDF-"u8))
            throw new InvalidDataException(ErrorFromBody(bytes) ?? "Documentul nu este încă disponibil la ANAF.");
        return bytes;
    }

    private async Task<string> GetTextAsync(string path, CancellationToken cancellationToken)
    {
        var thumbprint = ResolveThumbprint();
        var jar = CertificateAuthService.CookieJarPath(thumbprint);
        var (ok, body, error) = await SpvMtlsClient.GetAsync($"{BaseUrl}/{path}", thumbprint, jar, cancellationToken);
        if (!ok)
            throw new InvalidDataException(error);
        return body;
    }

    private string ResolveThumbprint() =>
        CertificateAuthService.TryResolveThumbprint(profile)
        ?? throw new InvalidOperationException(
            $"Nu este configurat certificat digital pentru compania {profile.CUI}. " +
            "Selectați certificatul în Setări companie sau folosiți canalul cu token OAuth2.");

    internal static IReadOnlyList<SpvMessage> ParseMessages(string body, string companyCui)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new InvalidDataException("ANAF a returnat un răspuns gol.");
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("eroare", out var error) && !string.IsNullOrWhiteSpace(error.GetString()))
            throw new InvalidDataException($"ANAF SPV: {error.GetString()}");
        if (!root.TryGetProperty("mesaje", out var messages) || messages.ValueKind != JsonValueKind.Array)
            return Array.Empty<SpvMessage>();

        var result = new List<SpvMessage>();
        foreach (var item in messages.EnumerateArray())
        {
            var cif = Read(item, "cif");
            if (!string.IsNullOrWhiteSpace(companyCui) && !string.IsNullOrWhiteSpace(cif) &&
                !string.Equals(NormalizeCui(cif), NormalizeCui(companyCui), StringComparison.OrdinalIgnoreCase))
                continue;
            var id = Read(item, "id");
            result.Add(new SpvMessage
            {
                Id = id,
                ExternalMessageId = id,
                MessageDate = Read(item, "data_creare"),
                MessageType = Read(item, "tip"),
                Subject = Read(item, "detalii"),
                SenderCif = Read(item, "cif_emitent"),
                ReceiverCif = Read(item, "cif_receptor"),
                DownloadId = Read(item, "id"),
                UploadId = Read(item, "id_solicitare"),
                Status = Read(item, "status"),
                Payload = item.GetRawText()
            });
        }
        return result;
    }

    private static string NormalizeCui(string value) =>
        new(value.Where(char.IsDigit).ToArray());

    private static string Read(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return string.Empty;
        return value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? string.Empty : value.GetRawText().Trim('"');
    }

    private static string? ErrorFromBody(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.TryGetProperty("eroare", out var error) ? error.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
