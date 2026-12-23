using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

/// <summary>
/// Credențialele OAuth2 (client_id / client_secret) la nivel de aplicație.
/// Se stochează criptate cu DPAPI în %APPDATA%\SPV_ANAF\anaf-client.json și
/// se aplică automat pe toate profilurile de companie la pornire, astfel
/// că utilizatorul nu trebuie să le scrie de fiecare dată.
/// </summary>
public sealed class AnafClientStore
{
    private const string FileName = "anaf-client.json";
    private const string DefaultClientId = "a528d4701a371e0c4bed1a7435638af16c1f151391f6256b";
    private const string DefaultClientSecret = "b173ff83ad5fd15c73b9fb4a341ec6193e1fdb5680b78af16c1f151391f6256b";
    private const string DefaultRedirectUri = "https://localhost:5000/callback";
    private const string DefaultEnvironment = "Producție";
    private const string DefaultApiBaseUrl = "https://api.anaf.ro/prod/FCTEL/rest";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string filePath;

    public string ClientId { get; set; } = DefaultClientId;
    public string ClientSecret { get; set; } = DefaultClientSecret;
    public string RedirectUri { get; set; } = DefaultRedirectUri;
    public string EnvironmentName { get; set; } = DefaultEnvironment;
    public string ApiBaseUrl { get; set; } = DefaultApiBaseUrl;

    public AnafClientStore() : this(Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        "SPV_ANAF", FileName)) { }

    public AnafClientStore(string filePath) => this.filePath = filePath;

    public void Load()
    {
        if (!File.Exists(filePath)) { Save(); return; }
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(filePath)) as JsonObject;
            if (node is null) return;
            var id = node["clientId"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(id)) ClientId = id.Trim();
            var secret = TokenProtector.Unprotect(node["clientSecret"]?.GetValue<string>() ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(secret)) ClientSecret = secret;
            var redirect = node["redirectUri"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(redirect)) RedirectUri = redirect.Trim();
            var env = node["environment"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(env)) EnvironmentName = env.Trim();
            var api = node["apiBaseUrl"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(api)) ApiBaseUrl = api.Trim();
        }
        catch { /* păstrează valorile implicite */ }
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(dir);
        var json = new JsonObject
        {
            ["clientId"] = ClientId,
            ["clientSecret"] = TokenProtector.Protect(ClientSecret),
            ["redirectUri"] = RedirectUri,
            ["environment"] = EnvironmentName,
            ["apiBaseUrl"] = ApiBaseUrl
        };
        var tmp = filePath + ".tmp";
        File.WriteAllText(tmp, json.ToJsonString(JsonOptions), new UTF8Encoding(false));
        File.Move(tmp, filePath, overwrite: true);
    }

    public void ApplyTo(CompanyProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ClientId)) profile.ClientId = ClientId;
        if (string.IsNullOrWhiteSpace(profile.ClientSecret)) profile.ClientSecret = ClientSecret;
        if (string.IsNullOrWhiteSpace(profile.RedirectUri)) profile.RedirectUri = RedirectUri;
        if (string.IsNullOrWhiteSpace(profile.ApiBaseUrl)) profile.ApiBaseUrl = ApiBaseUrl;
        if (string.IsNullOrWhiteSpace(profile.Environment)) profile.Environment = EnvironmentName;
    }
}
