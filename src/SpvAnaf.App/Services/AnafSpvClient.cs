using System.Net;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

public sealed class AnafSpvClient
{
    public const string DefaultTokenEndpoint = "https://logincert.anaf.ro/anaf-oauth2/v1/token";
    private const string ProductionBaseUrl = "https://api.anaf.ro/prod/FCTEL/rest";
    private const string TestBaseUrl = "https://api.anaf.ro/test/FCTEL/rest";

    private readonly HttpClient httpClient;
    private readonly CompanyProfile profile;
    private readonly ProfileStore profileStore;
    private readonly string tokenEndpoint;

    public AnafSpvClient(HttpClient httpClient, CompanyProfile profile, ProfileStore profileStore, string? tokenEndpoint = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(profileStore);

        this.httpClient = httpClient;
        this.profile = profile;
        this.profileStore = profileStore;
        this.tokenEndpoint = string.IsNullOrWhiteSpace(tokenEndpoint) ? DefaultTokenEndpoint : tokenEndpoint;
        BaseUrl = ResolveBaseUrl(profile);
    }

    public string BaseUrl { get; }

    public async Task<IReadOnlyList<SpvMessage>> GetMessagesAsync(int days = 59, string? cif = null, CancellationToken cancellationToken = default)
    {
        if (days is < 1 or > 59)
            throw new ArgumentOutOfRangeException(nameof(days), "Numărul de zile trebuie să fie între 1 și 59.");

        var companyCif = string.IsNullOrWhiteSpace(cif) ? profile.CUI : cif.Trim();
        var url = $"{BaseUrl}/listaMesajeFactura?zile={days}&cif={Uri.EscapeDataString(companyCif)}";
        var raw = await SendAsync(HttpMethod.Get, url, null, "listaMesajeFactura", cancellationToken);
        return ParseMessages(Encoding.UTF8.GetString(raw.Body));
    }

    public async Task<IReadOnlyList<SpvMessage>> GetAllMessagesPagedAsync(
        int days = 59,
        string? cif = null,
        CancellationToken cancellationToken = default)
    {
        if (days is < 1 or > 59)
            throw new ArgumentOutOfRangeException(nameof(days), "Numărul de zile trebuie să fie între 1 și 59.");

        var endMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60_000L;
        var startMs = endMs - ((long)days * 86_400_000L) + 300_000L;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var all = new List<SpvMessage>();

        int page = 1;
        int totalPages = 1;
        do
        {
            var result = await GetMessagesPagedAsync(startMs, endMs, page, cif, cancellationToken);
            totalPages = Math.Max(1, result.TotalPages);
            foreach (var message in result.Messages)
            {
                if (string.IsNullOrWhiteSpace(message.ExternalMessageId) || seen.Add(message.ExternalMessageId))
                    all.Add(message);
            }
            page++;
        }
        while (page <= totalPages && page <= 100);

        return all;
    }

    public async Task<SpvMessagePage> GetMessagesPagedAsync(
        long startTimeMilliseconds,
        long endTimeMilliseconds,
        int page = 1,
        string? cif = null,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
            throw new ArgumentOutOfRangeException(nameof(page));
        if (endTimeMilliseconds < startTimeMilliseconds)
            throw new ArgumentException("Intervalul de timp este invalid.", nameof(endTimeMilliseconds));

        var companyCif = string.IsNullOrWhiteSpace(cif) ? profile.CUI : cif.Trim();
        var url = $"{BaseUrl}/listaMesajePaginatieFactura?startTime={startTimeMilliseconds}&endTime={endTimeMilliseconds}&cif={Uri.EscapeDataString(companyCif)}&pagina={page}";
        var raw = await SendAsync(HttpMethod.Get, url, null, "listaMesajePaginatieFactura", cancellationToken);
        return ParseMessagePage(Encoding.UTF8.GetString(raw.Body));
    }

    public async Task<byte[]> DownloadArchiveAsync(string downloadId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadId);
        var url = $"{BaseUrl}/descarcare?id={Uri.EscapeDataString(downloadId.Trim())}";
        var raw = await SendAsync(HttpMethod.Get, url, null, "descarcare", cancellationToken);
        if (!LooksLikeArchive(raw.Body))
        {
            throw new InvalidDataException("Răspunsul ANAF pentru descărcare nu este ZIP sau PDF.");
        }

        return raw.Body;
    }

    public async Task<byte[]> TransformXmlToPdfAsync(string ublXml, string standard = "FACT1", CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ublXml);
        if (standard is not ("FACT1" or "FCN"))
            throw new ArgumentException("Standardul UBL trebuie să fie FACT1 sau FCN.", nameof(standard));

        var url = $"{BaseUrl}/transformare/{standard}/DA";
        var content = new StringContent(ublXml, Encoding.UTF8, "text/plain");
        var response = await SendAsync(HttpMethod.Post, url, content, "transformare PDF", cancellationToken);

        if (!response.Body.AsSpan().StartsWith("%PDF-"u8))
            throw new InvalidDataException("Răspunsul ANAF pentru transformare nu este PDF.");

        return response.Body;
    }

    /// <summary>
    /// Încarcă o factură XML (UBL/CII, semnată) în sistemul RO e-Factura.
    /// POST {BaseUrl}/upload?standard={UBL|CII}&amp;cif={cif} — standard și CIF ca query params
    /// (formatul API-ului vechi webserviceapl); token-ul OAuth2 identifică declarantul.
    /// </summary>
    public async Task<(string Id, string RawJson)> UploadInvoiceAsync(
        string xmlContent,
        string standard = "UBL",
        string? cif = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xmlContent);
        if (standard is not ("UBL" or "CII"))
            throw new ArgumentException("Standardul trebuie să fie UBL sau CII.", nameof(standard));

        var companyCif = string.IsNullOrWhiteSpace(cif) ? profile.CUI : cif.Trim();
        if (string.IsNullOrWhiteSpace(companyCif))
            throw new InvalidOperationException("Lipsește CUI-ul pentru upload e-Factura.");

        var url = $"{BaseUrl}/upload?standard={Uri.EscapeDataString(standard)}&cif={Uri.EscapeDataString(companyCif)}";
        var content = new StringContent(xmlContent, Encoding.UTF8, "application/xml");
        var raw = await SendAsync(HttpMethod.Post, url, content, "upload factură", cancellationToken);
        var body = Encoding.UTF8.GetString(raw.Body);
        return AnafUploadParsing.Parse(body);
    }

    public async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var end = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var start = end - (24L * 60 * 60 * 1000);
            await GetMessagesPagedAsync(start, end, 1, profile.CUI, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or JsonException)
        {
            Log($"Test conexiune eșuat: {exception.Message}");
            return false;
        }
    }

    /// <summary>Construiește URL-ul de autorizare OAuth2 ANAF pentru fluxul authorization_code.</summary>
    public string BuildAuthorizeUrl(string? redirectUri = null)
    {
        var @base = "https://logincert.anaf.ro/anaf-oauth2/v1/authorize";
        var uri = redirectUri ?? "https://localhost:5000/callback";
        var qs = $"?client_id={Uri.EscapeDataString(profile.ClientId)}&redirect_uri={Uri.EscapeDataString(uri)}&response_type=code&token_content_type=jwt";
        return @base + qs;
    }

    public async Task RefreshTokenAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profile.RefreshToken))
            throw new InvalidOperationException("Refresh token lipsă. Este necesară reconectarea SPV.");

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = profile.ClientId,
                ["client_secret"] = profile.ClientSecret,
                ["refresh_token"] = profile.RefreshToken
            })
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            profile.TokenLastError = $"Eroare la reîmprospătarea token-ului ({(int)response.StatusCode}).";
            profileStore.SaveProfile(profile);
            Log(profile.TokenLastError);
            throw new HttpRequestException($"ANAF token refresh a eșuat cu status {(int)response.StatusCode}.", null, response.StatusCode);
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(body);
        }
        catch (JsonException exception)
        {
            profile.TokenLastError = "Răspuns invalid la reîmprospătarea token-ului.";
            profileStore.SaveProfile(profile);
            Log($"{profile.TokenLastError} {exception.Message}");
            throw;
        }

        var accessToken = node?["access_token"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            profile.TokenLastError = "Răspunsul de refresh nu conține access_token.";
            profileStore.SaveProfile(profile);
            Log(profile.TokenLastError);
            throw new InvalidDataException(profile.TokenLastError);
        }

        profile.AccessToken = accessToken;
        var newRefreshToken = node?["refresh_token"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(newRefreshToken))
            profile.RefreshToken = newRefreshToken;
        profile.TokenType = node?["token_type"]?.GetValue<string>() ?? "Bearer";
        var expiresIn = node?["expires_in"]?.GetValue<long>();
        profile.TokenExpiresAt = expiresIn.HasValue
            ? DateTimeOffset.UtcNow.AddSeconds(expiresIn.Value).ToString("O")
            : DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        profile.TokenLastError = string.Empty;
        profile.TokenLastSyncAt = DateTimeOffset.UtcNow.ToString("O");
        profileStore.SaveProfile(profile);
        Log("Token SPV reîmprospătat cu succes.");
    }

    internal static IReadOnlyList<SpvMessage> ParseMessages(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var trimmed = body.TrimStart();
        return trimmed.StartsWith('<')
            ? ParseMessagesXml(trimmed)
            : ParseMessagesJson(trimmed);
    }

    internal static SpvMessagePage ParseMessagePage(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('<'))
        {
            var xmlMessages = ParseMessagesXml(trimmed);
            return new SpvMessagePage
            {
                Messages = xmlMessages,
                TotalPages = 1,
                TotalRecords = xmlMessages.Count
            };
        }

        var node = JsonNode.Parse(trimmed) as JsonObject
            ?? throw new InvalidDataException("Răspunsul ANAF nu este un obiect JSON valid.");
        ThrowIfApiError(node);
        var messages = ParseMessages(node);
        return new SpvMessagePage
        {
            Messages = messages,
            TotalPages = ReadInt(node, "numar_total_pagini") ?? 1,
            TotalRecords = ReadInt(node, "numar_total_inregistrari") ?? messages.Count
        };
    }

    private async Task<RawResponse> SendAsync(
        HttpMethod method,
        string url,
        HttpContent? content,
        string operation,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        if (!string.IsNullOrWhiteSpace(profile.AccessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue(profile.TokenType, profile.AccessToken);
        if (content is not null)
            request.Content = content;

        using var firstResponse = await httpClient.SendAsync(request, cancellationToken);
        var body = await firstResponse.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!ShouldRetry(firstResponse.StatusCode, body) || string.IsNullOrWhiteSpace(profile.RefreshToken))
        {
            if (!firstResponse.IsSuccessStatusCode)
                HandleFailure(firstResponse, body);
            return new RawResponse(body);
        }

        await RefreshTokenAsync(cancellationToken);
        using var retryRequest = new HttpRequestMessage(method, url);
        retryRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        if (!string.IsNullOrWhiteSpace(profile.AccessToken))
            retryRequest.Headers.Authorization = new AuthenticationHeaderValue(profile.TokenType, profile.AccessToken);
        if (content is not null)
            retryRequest.Content = content;

        using var retryResponse = await httpClient.SendAsync(retryRequest, cancellationToken);
        body = await retryResponse.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!retryResponse.IsSuccessStatusCode)
            HandleFailure(retryResponse, body);
        return new RawResponse(body);

        void HandleFailure(HttpResponseMessage resp, byte[] bodyBytes)
        {
            var detail = ExtractErrorMessage(bodyBytes);
            var message = $"ANAF {operation} a eșuat ({(int)resp.StatusCode}): {detail}";
            if (IsUnauthorized(resp.StatusCode))
            {
                profile.TokenLastError = message;
                profileStore.SaveProfile(profile);
            }
            Log(message);
            throw new HttpRequestException(message, null, resp.StatusCode);
        }
    }

    private static bool ShouldRetry(HttpStatusCode statusCode, byte[] body) =>
        IsUnauthorized(statusCode) || AuthErrorInBody(body);

    private static bool AuthErrorInBody(byte[] body)
    {
        try
        {
            var text = Encoding.UTF8.GetString(body).Trim();
            if (text.Length == 0 || !text.StartsWith('{'))
                return false;
            var node = JsonNode.Parse(text) as JsonObject;
            if (node is null)
                return false;
            if (node["status"] is JsonNode statusNode && statusNode.GetValue<int>() is 401 or 403)
                return true;
            var error = node["error"]?.GetValue<string>()
                ?? node["message"]?.GetValue<string>()
                ?? node["eroare"]?.GetValue<string>()
                ?? string.Empty;
            return error.Contains("401", StringComparison.OrdinalIgnoreCase)
                || error.Contains("403", StringComparison.OrdinalIgnoreCase)
                || error.Contains("forbidden", StringComparison.OrdinalIgnoreCase)
                || error.Contains("expired", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnauthorized(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    private static bool LooksLikeArchive(byte[] body) =>
        body.AsSpan().StartsWith("PK"u8) || body.AsSpan().StartsWith("%PDF-"u8);

    private static string ExtractErrorMessage(byte[] body)
    {
        var text = Encoding.UTF8.GetString(body).Trim();
        if (text.Length == 0)
            return "răspuns gol";

        if (text.StartsWith('{'))
        {
            try
            {
                var node = JsonNode.Parse(text) as JsonObject;
                return node?["message"]?.GetValue<string>()
                    ?? node?["error"]?.GetValue<string>()
                    ?? node?["eroare"]?.GetValue<string>()
                    ?? text;
            }
            catch (JsonException)
            {
                // Răspunsul poate fi JSON invalid; folosim textul brut.
            }
        }

        return text.Length > 500 ? text[..500] : text;
    }

    private static IReadOnlyList<SpvMessage> ParseMessagesJson(string body)
    {
        var node = JsonNode.Parse(body);
        if (node is JsonObject root)
        {
            ThrowIfApiError(root);
            return ParseMessages(root);
        }

        if (node is JsonArray array)
            return ParseMessageArray(array);

        throw new InvalidDataException("Format de mesaje ANAF nerecunoscut.");
    }

    private static IReadOnlyList<SpvMessage> ParseMessages(JsonObject root)
    {
        if (root["mesaje"] is JsonArray array)
            return ParseMessageArray(array);

        if (root["Mesaje"] is JsonArray messagesArray)
            return ParseMessageArray(messagesArray);

        return Array.Empty<SpvMessage>();
    }

    private static List<SpvMessage> ParseMessageArray(JsonArray array)
    {
        var messages = new List<SpvMessage>();
        foreach (var item in array.OfType<JsonObject>())
        {
            var id = ReadString(item, "id");
            var type = ReadString(item, "tip");
            messages.Add(new SpvMessage
            {
                Id = id,
                ExternalMessageId = id,
                MessageDate = ReadString(item, "data_creare"),
                MessageType = string.IsNullOrWhiteSpace(type) ? "MESAJ" : type,
                Subject = ReadString(item, "detalii"),
                SenderCif = ReadString(item, "cif_emitent"),
                ReceiverCif = ReadString(item, "cif_receptor"),
                DownloadId = ReadString(item, "id_solicitare"),
                UploadId = ReadString(item, "id_solicitare"),
                Status = ReadString(item, "status"),
                Payload = item.ToJsonString()
            });
        }

        return messages;
    }

    private static IReadOnlyList<SpvMessage> ParseMessagesXml(string body)
    {
        var document = XDocument.Parse(body);
        var error = document.Root?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "eroare")?.Value;
        if (!string.IsNullOrWhiteSpace(error))
            throw new InvalidDataException($"ANAF a răspuns cu eroare: {error}");

        var messages = new List<SpvMessage>();
        foreach (var element in document.Descendants().Where(node => node.Name.LocalName == "mesaj"))
        {
            var id = Attribute(element, "id");
            var type = Attribute(element, "tip");
            messages.Add(new SpvMessage
            {
                Id = id,
                ExternalMessageId = id,
                MessageDate = Attribute(element, "data_creare"),
                MessageType = string.IsNullOrWhiteSpace(type) ? "MESAJ" : type,
                Subject = Attribute(element, "detalii"),
                SenderCif = Attribute(element, "cif_emitent"),
                ReceiverCif = Attribute(element, "cif_receptor"),
                DownloadId = Attribute(element, "id_solicitare"),
                UploadId = Attribute(element, "id_solicitare"),
                Status = Attribute(element, "status"),
                Payload = element.ToString(SaveOptions.DisableFormatting)
            });
        }

        return messages;
    }

    private static void ThrowIfApiError(JsonObject root)
    {
        var error = root["eroare"]?.GetValue<string>() ?? root["error"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(error))
            return;
        if (error.Contains("Nu exista mesaje", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Nu există mesaje", StringComparison.OrdinalIgnoreCase)
            || error.Contains("no messages", StringComparison.OrdinalIgnoreCase))
            return;
        throw new InvalidDataException($"ANAF a răspuns cu eroare: {error}");
    }

    private static string ReadString(JsonObject item, string name) =>
        item.TryGetPropertyValue(name, out var value) && value is not null
            ? value.ToString().Trim()
            : string.Empty;

    private static int? ReadInt(JsonObject item, string name) =>
        item.TryGetPropertyValue(name, out var value) && value is not null && int.TryParse(value.ToString(), out var result)
            ? result
            : null;

    private static string Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value.Trim() ?? string.Empty;

    private static string ResolveBaseUrl(CompanyProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.ApiBaseUrl))
            return profile.ApiBaseUrl.TrimEnd('/');

        return profile.Environment.Contains("test", StringComparison.OrdinalIgnoreCase)
            || profile.Environment.Contains("sandbox", StringComparison.OrdinalIgnoreCase)
            ? TestBaseUrl
            : ProductionBaseUrl;
    }

    private void Log(string message) =>
        profileStore.AppendSyncLog(profile.CUI, profile.Slug, message, profile);

    private sealed record RawResponse(byte[] Body);

    private sealed record RawHttpResponse(HttpResponseMessage Response);
}

public sealed class SpvMessagePage
{
    public IReadOnlyList<SpvMessage> Messages { get; init; } = Array.Empty<SpvMessage>();
    public int TotalPages { get; init; }
    public int TotalRecords { get; init; }
}
