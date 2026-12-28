using System.Net.Http;
using System.Net.Http.Headers;
using System.IO;
using System.Text;
using System.Text.Json;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

public sealed class AnafEtransportClient
{
    public const string ProductionBaseUrl = "https://api.anaf.ro/prod/ETRANSPORT/ws/v1";
    public const string TestBaseUrl = "https://api.anaf.ro/test/ETRANSPORT/ws/v1";
    private readonly HttpClient httpClient;
    private readonly CompanyProfile profile;

    public AnafEtransportClient(HttpClient httpClient, CompanyProfile profile, string? baseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(profile);

        this.httpClient = httpClient;
        this.profile = profile;
        BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? ResolveBaseUrl(profile) : baseUrl.TrimEnd('/');
    }

    public string BaseUrl { get; }

    public async Task<IReadOnlyList<EtransportNotification>> GetMessagesAsync(
        int days = 60,
        string? cif = null,
        CancellationToken cancellationToken = default)
    {
        if (days is < 1 or > 60)
            throw new ArgumentOutOfRangeException(nameof(days), "Numărul de zile trebuie să fie între 1 și 60.");

        var companyCif = string.IsNullOrWhiteSpace(cif) ? profile.CUI : cif.Trim();
        var url = $"{BaseUrl}/lista/{days}/{Uri.EscapeDataString(companyCif)}";
        var body = await GetStringAsync(url, "lista e-Transport", cancellationToken);
        return ParseMessages(body);
    }

    public async Task<EtransportMessageStatus> GetMessageStatusAsync(string idIncarcare, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idIncarcare);
        var url = $"{BaseUrl}/stareMesaj/{Uri.EscapeDataString(idIncarcare.Trim())}";
        var body = await GetStringAsync(url, "stare mesaj e-Transport", cancellationToken);
        return ParseMessageStatus(idIncarcare, body);
    }

    public async Task<EtransportInfoResult> GetInfoAsync(
        string cuiOp,
        string? cuiDecl = null,
        string? uit = null,
        string? refDecl = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cuiOp);
        var query = new List<string> { $"cui_op={Uri.EscapeDataString(cuiOp.Trim())}" };
        if (!string.IsNullOrWhiteSpace(cuiDecl))
            query.Add($"cui_decl={Uri.EscapeDataString(cuiDecl.Trim())}");
        if (!string.IsNullOrWhiteSpace(uit))
            query.Add($"uit={Uri.EscapeDataString(uit.Trim())}");
        if (!string.IsNullOrWhiteSpace(refDecl))
            query.Add($"ref_decl={Uri.EscapeDataString(refDecl.Trim())}");

        var url = $"{BaseUrl}/info?{string.Join('&', query)}";
        var body = await GetStringAsync(url, "info e-Transport", cancellationToken);
        return ParseInfo(body);
    }

    /// <summary>
    /// Încarcă o declarație de transport (XML) prin API-ul ANAF.
    /// POST {BaseUrl}/upload/ETRANSPORT/{cif}[/{versiune}] — versiunea opțională e 1 sau 2
    /// (documentație ANAF etransport_29072024.pdf); fără ea se aplică comportamentul v1.
    /// </summary>
    public async Task<(string Id, string RawJson)> UploadNotificationAsync(
        string xmlContent,
        int? version = null,
        string? cif = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xmlContent);
        if (version is not (null or 1 or 2))
            throw new ArgumentOutOfRangeException(nameof(version), "Versiunea poate fi doar 1 sau 2.");

        var companyCif = string.IsNullOrWhiteSpace(cif) ? profile.CUI : cif.Trim();
        if (string.IsNullOrWhiteSpace(companyCif))
            throw new InvalidOperationException("Lipsește CUI-ul pentru upload e-Transport.");

        var url = $"{BaseUrl}/upload/ETRANSPORT/{Uri.EscapeDataString(companyCif)}"
            + (version.HasValue ? $"/{version.Value}" : string.Empty);
        var content = new StringContent(xmlContent, Encoding.UTF8, "application/xml");
        var body = await PostStringAsync(url, content, "upload e-Transport", cancellationToken);
        return AnafUploadParsing.Parse(body);
    }

    private async Task<string> PostStringAsync(string url, HttpContent content, string operation, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(profile.AccessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue(profile.TokenType, profile.AccessToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"ANAF {operation} a eșuat ({(int)response.StatusCode}): {body}", null, response.StatusCode);

        return body;
    }

    public static IReadOnlyList<EtransportNotification> ParseMessages(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
            return ParseMessageArray(root);

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("mesaje", out var messages) && messages.ValueKind == JsonValueKind.Array)
                return ParseMessageArray(messages);

            if (root.TryGetProperty("Mesaje", out var capitalMessages) && capitalMessages.ValueKind == JsonValueKind.Array)
                return ParseMessageArray(capitalMessages);

            if (IsNoMessagesResponse(root))
                return Array.Empty<EtransportNotification>();

            if (root.TryGetProperty("ExecutionStatus", out var executionStatus)
                && executionStatus.TryGetInt32(out var status)
                && status != 0)
            {
                throw new InvalidDataException(BuildApiError(root));
            }
        }

        throw new InvalidDataException("Format e-Transport nerecunoscut.");
    }

    public static EtransportMessageStatus ParseMessageStatus(string idIncarcare, string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Starea mesajului e-Transport este invalidă.");

        var errors = new List<string>();
        if (root.TryGetProperty("Errors", out var errorsElement) && errorsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var error in errorsElement.EnumerateArray())
            {
                errors.Add(error.ValueKind == JsonValueKind.String
                    ? error.GetString() ?? string.Empty
                    : error.ToString());
            }
        }

        return new EtransportMessageStatus
        {
            Id = idIncarcare,
            Stare = ReadString(root, "stare") ?? ReadString(root, "status") ?? string.Empty,
            ExecutionStatus = ReadInt(root, "ExecutionStatus") ?? 0,
            Errors = errors,
            RawJson = body
        };
    }

    public static EtransportInfoResult ParseInfo(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var items = new List<JsonElement>();

        if (root.ValueKind == JsonValueKind.Array)
            items.AddRange(root.EnumerateArray());
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("date", out var date) && date.ValueKind == JsonValueKind.Array)
                items.AddRange(date.EnumerateArray());
            else if (root.TryGetProperty("mesaje", out var messages) && messages.ValueKind == JsonValueKind.Array)
                items.AddRange(messages.EnumerateArray());
            else
                items.Add(root.Clone());
        }

        return new EtransportInfoResult
        {
            Items = items,
            RawJson = body
        };
    }

    private async Task<string> GetStringAsync(string url, string operation, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(profile.AccessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue(profile.TokenType, profile.AccessToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (IsNoMessagesBody(body))
                return body;
            throw new HttpRequestException($"ANAF {operation} a eșuat ({(int)response.StatusCode}): {body}", null, response.StatusCode);
        }

        return body;
    }

    private static bool IsNoMessagesBody(string body)
    {
        var text = body ?? string.Empty;
        return text.Contains("Nu exista mesaje", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Nu există mesaje", StringComparison.OrdinalIgnoreCase)
            || text.Contains("no messages", StringComparison.OrdinalIgnoreCase);
    }

    private static List<EtransportNotification> ParseMessageArray(JsonElement array)
    {
        var notifications = new List<EtransportNotification>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var id = ReadString(item, "id_incarcare")
                ?? ReadString(item, "id")
                ?? ReadString(item, "id_incarcare_etransport")
                ?? string.Empty;
            var data = ReadString(item, "data_creare") ?? ReadString(item, "data") ?? string.Empty;
            var stare = ReadString(item, "stare") ?? ReadString(item, "status") ?? string.Empty;

            notifications.Add(new EtransportNotification
            {
                Id = id,
                MessageId = id,
                MessageType = ReadString(item, "tip") ?? string.Empty,
                Uit = ReadString(item, "uit") ?? string.Empty,
                Status = stare,
                Cui = ReadString(item, "cui") ?? string.Empty,
                Transportator = ReadString(item, "transportator") ?? string.Empty,
                Cif = ReadString(item, "cif") ?? ReadString(item, "cui") ?? string.Empty,
                Data = data,
                Perioada = ReadString(item, "perioada") ?? string.Empty,
                Stare = stare,
                NumarVehicul = ReadString(item, "nr_vehicul") ?? ReadString(item, "numar_vehicul") ?? string.Empty,
                RawJson = item.ToString()
            });
        }

        return notifications;
    }

    private static bool IsNoMessagesResponse(JsonElement root)
    {
        var message = ReadString(root, "eroare")
            ?? ReadString(root, "error")
            ?? ReadString(root, "message")
            ?? ReadString(root, "mesaj")
            ?? string.Empty;
        if (IsNoMessagesBody(message))
            return true;

        if (root.TryGetProperty("Errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in errors.EnumerateArray())
            {
                var itemText = item.ValueKind == JsonValueKind.Object
                    ? ReadString(item, "errorMessage") ?? ReadString(item, "message") ?? item.GetRawText()
                    : item.ToString();
                if (IsNoMessagesBody(itemText))
                    return true;
            }
        }

        return false;
    }

    private static string BuildApiError(JsonElement root)
    {
        var message = ReadString(root, "eroare")
            ?? ReadString(root, "error")
            ?? ReadString(root, "message");
        if (!string.IsNullOrWhiteSpace(message))
            return root.TryGetProperty("Errors", out var errs) && errs.ValueKind == JsonValueKind.Array
                ? $"{message}: {errs.GetRawText()}"
                : message;

        if (root.TryGetProperty("Errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            var parts = errors.EnumerateArray()
                .Select(e => e.ValueKind == JsonValueKind.Object
                    ? ReadString(e, "errorMessage") ?? ReadString(e, "message") ?? e.GetRawText()
                    : e.ToString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToArray();
            if (parts.Length > 0)
                return string.Join("; ", parts);
        }

        return "eroare necunoscută";
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ToString().Trim()
            : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var result)
            ? result
            : null;

    private static string ResolveBaseUrl(CompanyProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.ApiBaseUrl))
        {
            var apiBase = profile.ApiBaseUrl.TrimEnd('/');
            const string fctel = "/FCTEL/rest";
            if (apiBase.EndsWith(fctel, StringComparison.OrdinalIgnoreCase))
                return apiBase[..^fctel.Length] + "/ETRANSPORT/ws/v1";
        }

        return profile.Environment.Contains("test", StringComparison.OrdinalIgnoreCase)
            || profile.Environment.Contains("sandbox", StringComparison.OrdinalIgnoreCase)
            ? TestBaseUrl
            : ProductionBaseUrl;
    }
}

public sealed class EtransportMessageStatus
{
    public string Id { get; init; } = string.Empty;
    public string Stare { get; init; } = string.Empty;
    public int ExecutionStatus { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
    public string RawJson { get; init; } = string.Empty;
}

public sealed class EtransportInfoResult
{
    public IReadOnlyList<JsonElement> Items { get; init; } = Array.Empty<JsonElement>();
    public int Count => Items.Count;
    public string RawJson { get; init; } = string.Empty;
}
