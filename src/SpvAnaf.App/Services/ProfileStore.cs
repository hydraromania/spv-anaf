using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

public partial class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string companiesDirectory;

    public ProfileStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SPV_ANAF"))
    {
    }

    public ProfileStore(string rootDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDir);
        RootDir = Path.GetFullPath(rootDir);
        companiesDirectory = Path.Combine(RootDir, "companies");
        Directory.CreateDirectory(companiesDirectory);
    }

    public string RootDir { get; }

    public IReadOnlyList<CompanyProfile> LoadProfiles()
    {
        var profiles = new List<CompanyProfile>();

        foreach (var directory in Directory.EnumerateDirectories(companiesDirectory))
        {
            var profile = ReadJson<CompanyProfile>(Path.Combine(directory, "profile.json"));
            if (profile is null)
                continue;

            DecryptSecrets(profile);
            profiles.Add(profile);
        }

        return profiles.OrderBy(profile => profile.Name).ThenBy(profile => profile.CUI).ToList();
    }

    public CompanyProfile? LoadProfile(string cui, string slug)
    {
        var profile = ReadJson<CompanyProfile>(CompanyFile(cui, slug, "profile.json"));
        if (profile is not null)
            DecryptSecrets(profile);

        return profile;
    }

    public void SaveProfile(CompanyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var json = JsonSerializer.SerializeToNode(profile, JsonOptions)!.AsObject();
        json[nameof(CompanyProfile.ClientSecret)] = TokenProtector.Protect(profile.ClientSecret);
        json[nameof(CompanyProfile.AccessToken)] = TokenProtector.Protect(profile.AccessToken);
        json[nameof(CompanyProfile.RefreshToken)] = TokenProtector.Protect(profile.RefreshToken);

        WriteAtomic(CompanyFile(profile.CUI, profile.Slug, "profile.json"), json.ToJsonString(JsonOptions));
    }

    public void DeleteProfile(string cui, string slug)
    {
        var directory = CompanyDirectory(cui, slug);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
            return;
        }
        if (Directory.Exists(companiesDirectory))
        {
            foreach (var dir in Directory.GetDirectories(companiesDirectory, $"{cui}_*"))
                Directory.Delete(dir, recursive: true);
        }
    }

    public List<SpvMessage> LoadMessages(string cui, string slug) =>
        ReadList<SpvMessage>(CompanyFile(cui, slug, "messages.json"));

    public void SaveMessages(string cui, string slug, IEnumerable<SpvMessage> messages) =>
        SaveJson(CompanyFile(cui, slug, "messages.json"), messages);

    public List<SpvInvoice> LoadReceivedInvoices(string cui, string slug) =>
        ReadList<SpvInvoice>(CompanyFile(cui, slug, "invoices.received.json"));

    public void SaveReceivedInvoices(string cui, string slug, IEnumerable<SpvInvoice> invoices) =>
        SaveJson(CompanyFile(cui, slug, "invoices.received.json"), invoices);

    public List<SpvInvoice> LoadSentInvoices(string cui, string slug) =>
        ReadList<SpvInvoice>(CompanyFile(cui, slug, "invoices.sent.json"));

    public void SaveSentInvoices(string cui, string slug, IEnumerable<SpvInvoice> invoices) =>
        SaveJson(CompanyFile(cui, slug, "invoices.sent.json"), invoices);

    public List<EtransportNotification> LoadEtransportNotifications(string cui, string slug) =>
        ReadList<EtransportNotification>(CompanyFile(cui, slug, "etransport.json"));

    public void SaveEtransportNotifications(string cui, string slug, IEnumerable<EtransportNotification> notifications) =>
        SaveJson(CompanyFile(cui, slug, "etransport.json"), notifications);

    public List<SpvRequestHistory> LoadRequestHistory(string cui, string slug) =>
        ReadList<SpvRequestHistory>(CompanyFile(cui, slug, "requests.history.json"));

    public void SaveRequestHistory(string cui, string slug, IEnumerable<SpvRequestHistory> history) =>
        SaveJson(CompanyFile(cui, slug, "requests.history.json"), history);

    public List<SubmittedDocument> LoadSubmittedDocuments(string cui, string slug) =>
        ReadList<SubmittedDocument>(CompanyFile(cui, slug, "submitted.documents.json"));

    public void SaveSubmittedDocuments(string cui, string slug, IEnumerable<SubmittedDocument> documents) =>
        SaveJson(CompanyFile(cui, slug, "submitted.documents.json"), documents);

    public void AppendSyncLog(string cui, string slug, string message, CompanyProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var logPath = CompanyFile(cui, slug, Path.Combine("log", "sync.log"));
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

        var safeMessage = RedactSecrets(message, profile);
        File.AppendAllText(logPath, $"{DateTimeOffset.Now:O} {safeMessage}{Environment.NewLine}", new UTF8Encoding(false));
    }

    public string ReadSyncLog(string cui, string slug)
    {
        var logPath = CompanyFile(cui, slug, Path.Combine("log", "sync.log"));
        return File.Exists(logPath) ? File.ReadAllText(logPath) : string.Empty;
    }

    private static void DecryptSecrets(CompanyProfile profile)
    {
        profile.ClientSecret = TokenProtector.Unprotect(profile.ClientSecret);
        profile.AccessToken = TokenProtector.Unprotect(profile.AccessToken);
        profile.RefreshToken = TokenProtector.Unprotect(profile.RefreshToken);
    }

    private static string RedactSecrets(string message, CompanyProfile? profile)
    {
        var safeMessage = SecretAssignmentRegex().Replace(message, "$1$2[REDACTED]");
        safeMessage = BearerTokenRegex().Replace(safeMessage, "Bearer [REDACTED]");

        if (profile is not null)
        {
            foreach (var secret in new[] { profile.ClientSecret, profile.AccessToken, profile.RefreshToken })
            {
                if (!string.IsNullOrEmpty(secret))
                    safeMessage = safeMessage.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
            }
        }

        return safeMessage.ReplaceLineEndings(" ");
    }

    private static List<T> ReadList<T>(string path) => ReadJson<List<T>>(path) ?? new List<T>();

    private static T? ReadJson<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions) : null;

    private static void SaveJson<T>(string path, T value) =>
        WriteAtomic(path, JsonSerializer.Serialize(value, JsonOptions));

    private static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, content, new UTF8Encoding(false));
        File.Move(tempPath, path, overwrite: true);
    }

    private string CompanyFile(string cui, string slug, string fileName) =>
        Path.Combine(CompanyDirectory(cui, slug), fileName);

    public string GetDownloadsDirectory(string cui, string slug)
    {
        ValidateSegment(cui, nameof(cui));
        ValidateSegment(slug, nameof(slug));
        return Path.Combine(CompanyDirectory(cui, slug), "downloads");
    }

    private string CompanyDirectory(string cui, string slug)
    {
        ValidateSegment(cui, nameof(cui));
        ValidateSegment(slug, nameof(slug));
        return Path.Combine(companiesDirectory, $"{cui}_{slug}");
    }

    private static void ValidateSegment(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value is "." or ".." || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Valoarea conține caractere invalide pentru numele directorului.", parameterName);
    }

    [GeneratedRegex("(?i)(access_token|refresh_token|client_secret)(\\s*[\"']?\\s*[:=]\\s*[\"']?)([^\\s,\"'};]+)")]
    private static partial Regex SecretAssignmentRegex();

    [GeneratedRegex("(?i)Bearer\\s+[A-Za-z0-9\\-._~+/]+=*")]
    private static partial Regex BearerTokenRegex();
}
