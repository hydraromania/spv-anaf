using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

/// <summary>
/// Tip de cerere SPVWS2 (/rest/cerere). Lista provine din documentația oficială ANAF
/// (github.com/MfpAnaf/ClientSPV). Parametrii obligatorii sunt marcați pe fiecare tip.
/// </summary>
public sealed class SpvRequestType
{
    public string Tip { get; }
    public string Label { get; }
    public bool RequiresYear { get; }
    public bool RequiresMonth { get; }
    public bool RequiresMotiv { get; }
    public bool RequiresRegistrationNumber { get; }
    public bool SupportsBranchCui { get; }
    public bool RequiresPeriodMonths { get; }
    public bool AllowedForPf { get; }
    public bool AllowedForPj { get; }

    public SpvRequestType(string tip, string label, bool year = false, bool month = false,
        bool motiv = false, bool registrationNumber = false, bool branchCui = false, bool periodMonths = false,
        bool allowedPf = true, bool allowedPj = true)
    {
        Tip = tip;
        Label = label;
        RequiresYear = year;
        RequiresMonth = month;
        RequiresMotiv = motiv;
        RequiresRegistrationNumber = registrationNumber;
        SupportsBranchCui = branchCui;
        RequiresPeriodMonths = periodMonths;
        AllowedForPf = allowedPf;
        AllowedForPj = allowedPj;
    }

    public override string ToString() => Label;
}

public sealed class SpvRequestResult
{
    public string RequestId { get; init; } = string.Empty;
    public string RawResponse { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;
    public bool Ok => string.IsNullOrEmpty(Error) && !string.IsNullOrEmpty(RequestId);
}

/// <summary>
/// Solicitări către ANAF SPV: fișa fiscală (Fisa Rol), date de identificare, vector fiscal,
/// obligații de plată, declarații (D112, D300, D394 etc.), adeverințe, duplicat recipisă.
/// Apelurile sunt mTLS cu certificatul calificat, prin SpvMtlsClient.
/// </summary>
public sealed class SpvRequestService
{
    private const string RequestUrl = "https://webserviced.anaf.ro/SPVWS2/rest/cerere";
    private const string DownloadUrl = "https://webserviced.anaf.ro/SPVWS2/rest/descarcare";

    private readonly CompanyProfile _profile;
    private readonly ProfileStore _store;

    public SpvRequestService(CompanyProfile profile, ProfileStore store)
    {
        _profile = profile;
        _store = store;
    }

    public static IReadOnlyList<SpvRequestType> GetTypesForProfile(CompanyProfile profile)
    {
        var isPf = profile.IsPersoanaFizica;
        return Types.Where(t => isPf ? t.AllowedForPf : t.AllowedForPj).ToList();
    }

    public static IReadOnlyList<SpvRequestType> Types { get; } = new List<SpvRequestType>
    {
        new("Fisa Rol", "Fișa fiscală / fișa rol (platitor)", branchCui: true, allowedPf: false, allowedPj: true),
        new("DATE IDENTIFICARE", "Date de identificare ale persoanei juridice", allowedPf: false, allowedPj: true),
        new("VECTOR FISCAL", "Vector fiscal", allowedPf: false, allowedPj: true),
        new("Situatie Sintetica", "Situație sintetică a debitelor", allowedPf: false, allowedPj: true),
        new("Obligatii de plata", "Obligații de plată neachitate", allowedPf: false, allowedPj: true),
        new("Nota obligatiilor de plata", "Notă obligațiilor de plată (pentru trezorerie)", allowedPf: false, allowedPj: true),
        new("Istoric Spatiu Virtual", "Istoric activități în SPV", allowedPf: true, allowedPj: true),
        new("Registru intrari-iesiri", "Registru intrări-ieșiri documente SPV", allowedPf: true, allowedPj: true),
        new("D112Contrib", "Contribuții sociale declarate de angajatori (D112)", allowedPf: false, allowedPj: true),
        new("InterogariBanci", "Interogări efectuate de bănci la ANAF", allowedPf: false, allowedPj: true),
        new("Bilant anual", "Bilanț anual (situații financiare)", year: true, allowedPf: false, allowedPj: true),
        new("Bilant semestrial", "Bilanț semestrial", year: true, allowedPf: false, allowedPj: true),
        new("Istoric declaratii", "Istoric declarații depuse", year: true, allowedPf: false, allowedPj: true),
        new("D300", "Declarația 300 — decont TVA", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D390", "Declarația 390 — recapitulativă intracomunitară", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D100", "Declarația 100 — obligații de plată la buget", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D112", "Declarația 112 — contribuții sociale", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D208", "Declarația 208 — venituri din transfer imobiliar", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D394", "Declarația 394 — livrări/achiziții interne", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D301", "Declarația 301 — decont special TVA", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D180", "Nota de certificare (D180)", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D311", "Declarația 311 — TVA colectată", year: true, month: true, allowedPf: false, allowedPj: true),
        new("D205", "Declarația 205 — impozit reținut la sursă", year: true, allowedPf: false, allowedPj: true),
        new("D120", "Decont accize (D120)", year: true, allowedPf: false, allowedPj: true),
        new("D130", "Decont țiței (D130)", year: true, allowedPf: false, allowedPj: true),
        new("D101", "Declarația 101 — impozit pe profit", year: true, allowedPf: false, allowedPj: true),
        new("D392", "Declarația 392 — vânzări/prestări", year: true, allowedPf: false, allowedPj: true),
        new("D393", "Declarația 393 — bilete transport internațional", year: true, allowedPf: false, allowedPj: true),
        new("D106", "Declarația 106 — dividende", year: true, allowedPf: false, allowedPj: true),
        new("D212", "Duplicat după ultima declarație unică (D212)", year: true, allowedPf: false, allowedPj: true),
        new("Duplicat Recipisa", "Duplicat recipisă declarații", registrationNumber: true, allowedPf: false, allowedPj: true),
        new("Adeverinte Venit", "Adeverință de venit (persoană fizică)", year: true, motiv: true, allowedPf: true, allowedPj: false),
        new("NeconcordanteD112CNP", "Neconcordanțe D112 (REVISAL)", allowedPf: true, allowedPj: false),
        new("NeconcordanteD394", "Neconcordanțe D394 pe perioadă", year: true, periodMonths: true, allowedPf: false, allowedPj: true),
    };

    public async Task<SpvRequestResult> SendRequestAsync(
        SpvRequestType type,
        string cui,
        int? year,
        int? month,
        string? motiv,
        string? registrationNumber,
        string? branchCui,
        int? startMonth,
        int? endMonth,
        CancellationToken cancellationToken = default)
    {
        // Pentru persoane fizice (PF), ANAF așteaptă CNP în parametrul cui
        var identifier = _profile.IsPersoanaFizica && !string.IsNullOrWhiteSpace(_profile.CNP)
            ? _profile.CNP
            : cui.Trim();

        var query = new StringBuilder();
        query.Append("tip=").Append(Uri.EscapeDataString(type.Tip));
        query.Append("&cui=").Append(Uri.EscapeDataString(identifier));
        if (type.RequiresYear || year.HasValue)
            query.Append("&an=").Append(year ?? DateTime.Now.Year);
        if (type.RequiresMonth && month.HasValue)
            query.Append("&luna=").Append(month.Value);
        if (type.RequiresPeriodMonths)
        {
            if (startMonth.HasValue) query.Append("&lunai=").Append(startMonth.Value);
            if (endMonth.HasValue) query.Append("&lunas=").Append(endMonth.Value);
        }
        if (type.RequiresMotiv && !string.IsNullOrWhiteSpace(motiv))
            query.Append("&motiv=").Append(Uri.EscapeDataString(motiv.Trim()));
        if (type.RequiresRegistrationNumber && !string.IsNullOrWhiteSpace(registrationNumber))
            query.Append("&numar_inregistrare=").Append(Uri.EscapeDataString(registrationNumber.Trim()));
        if (type.SupportsBranchCui && !string.IsNullOrWhiteSpace(branchCui))
            query.Append("&cui_pui=").Append(Uri.EscapeDataString(branchCui.Trim()));

        var thumbprint = CertificateAuthService.ResolveThumbprint(_profile, _store)
            ?? throw new InvalidOperationException("Nu există certificat digital disponibil pentru solicitări SPV.");
        var jar = CertificateAuthService.CookieJarPath(thumbprint);

        var (ok, body, error) = await SpvMtlsClient.GetAsync($"{RequestUrl}?{query}", thumbprint, jar, cancellationToken)
            .ConfigureAwait(false);
        SpvRequestResult result;
        if (!ok)
        {
            result = new SpvRequestResult { Error = error, RawResponse = body };
            SaveRequestToHistory(result, type, year, month, motiv, registrationNumber, branchCui, startMonth, endMonth, identifier);
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("eroare", out var eroare))
            {
                result = new SpvRequestResult
                {
                    Error = eroare.GetString() ?? "Eroare necunoscută de la ANAF.",
                    RawResponse = body
                };
            }
            else
            {
                var requestId = root.TryGetProperty("id_solicitare", out var id)
                    ? (id.ValueKind == JsonValueKind.Number ? id.GetRawText() : id.GetString() ?? string.Empty)
                    : string.Empty;
                result = string.IsNullOrWhiteSpace(requestId)
                    ? new SpvRequestResult
                    {
                        Error = "Răspunsul ANAF nu conține id_solicitare.",
                        RawResponse = body
                    }
                    : new SpvRequestResult { RequestId = requestId, RawResponse = body };
            }
        }
        catch (JsonException)
        {
            result = new SpvRequestResult { Error = "Răspuns ANAF invalid (nu este JSON).", RawResponse = body };
        }

        SaveRequestToHistory(result, type, year, month, motiv, registrationNumber, branchCui, startMonth, endMonth, identifier);
        return result;
    }

    /// <summary>Descarcă documentul asociat unei solicitări / unui mesaj SPV și îl salvează local. Returnează calea fișierului.</summary>
    public async Task<string> DownloadDocumentAsync(string id, CancellationToken cancellationToken = default)
    {
        var thumbprint = CertificateAuthService.ResolveThumbprint(_profile, _store)
            ?? throw new InvalidOperationException("Nu există certificat digital disponibil.");
        var jar = CertificateAuthService.CookieJarPath(thumbprint);

        var (ok, bytes, error) = await SpvMtlsClient.GetBytesAsync(
            $"{DownloadUrl}?id={Uri.EscapeDataString(id.Trim())}", thumbprint, jar, cancellationToken).ConfigureAwait(false);
        if (!ok)
            throw new InvalidOperationException(error);

        var text = Encoding.UTF8.GetString(bytes).TrimStart();
        if (text.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("eroare", out var eroare))
                throw new InvalidOperationException($"ANAF: {eroare.GetString()}");
        }

        var extension = bytes.AsSpan().StartsWith("%PDF-"u8) ? ".pdf"
            : bytes.AsSpan().StartsWith("PK"u8) ? ".zip"
            : ".xml";
        var dir = Path.Combine(_store.GetDownloadsDirectory(_profile.CUI, _profile.Slug), "cereri");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"cerere_{Sanitize(id)}{extension}");
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
        UpdateRequestStatus(id, "Descărcată", path);
        return path;
    }

    private static string Sanitize(string value)
    {
        var sanitized = string.Join("_", value.Split(Path.GetInvalidFileNameChars()));
        return sanitized.Length > 0 ? sanitized : "fisier";
    }

    /// <summary>Salvează cererea în istoricul local după trimitere (inclusiv erorile și parametrii compleți).</summary>
    public void SaveRequestToHistory(SpvRequestResult result, SpvRequestType type,
        int? year, int? month, string? motiv, string? registrationNumber,
        string? branchCui, int? startMonth, int? endMonth, string? cuiOrCnp = null)
    {
        var history = _store.LoadRequestHistory(_profile.CUI, _profile.Slug);
        if (!string.IsNullOrWhiteSpace(result.RequestId) && history.Any(h => h.Id == result.RequestId))
            return;

        var identifier = !string.IsNullOrWhiteSpace(cuiOrCnp)
            ? cuiOrCnp.Trim()
            : (_profile.IsPersoanaFizica && !string.IsNullOrWhiteSpace(_profile.CNP)
                ? _profile.CNP
                : _profile.CUI);

        history.Insert(0, new SpvRequestHistory
        {
            Id = result.RequestId,
            TipCerere = type.Label,
            CuiSauCnp = identifier,
            An = year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Luna = month?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            LunaInceput = startMonth?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            LunaSfarsit = endMonth?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Motiv = motiv?.Trim() ?? string.Empty,
            NumarInregistrare = registrationNumber?.Trim() ?? string.Empty,
            CuiPui = branchCui?.Trim() ?? string.Empty,
            DataTrimitere = DateTimeOffset.Now.ToString("O"),
            Status = result.Ok ? "Trimisă" : "Eroare",
            Error = result.Error,
            RawResponse = result.RawResponse
        });

        // Păstrăm maxim 500 de înregistrări
        if (history.Count > 500)
            history.RemoveRange(500, history.Count - 500);

        _store.SaveRequestHistory(_profile.CUI, _profile.Slug, history);
    }

    /// <summary>Actualizează statusul unei cereri după descărcare / eroare.</summary>
    public void UpdateRequestStatus(string requestId, string status, string? localFilePath = null, string? error = null)
    {
        if (string.IsNullOrWhiteSpace(requestId))
            return;

        var history = _store.LoadRequestHistory(_profile.CUI, _profile.Slug);
        var entry = history.FirstOrDefault(h => h.Id == requestId || h.MessageId == requestId);
        if (entry is null)
            return;

        entry.Status = status;
        if (!string.IsNullOrWhiteSpace(localFilePath))
            entry.LocalFilePath = localFilePath;
        if (error is not null)
            entry.Error = error;

        _store.SaveRequestHistory(_profile.CUI, _profile.Slug, history);
    }

    /// <summary>
    /// Reconciliază istoricul cu mesajele SPV sincronizate și fișierele locale din folderul „cereri”,
    /// astfel încât să fie afișate și ID-ul mesajului, data răspunsului, calea fișierului și statusul real.
    /// </summary>
    public List<SpvRequestHistory> ReconcileHistoryWithMessages()
    {
        var history = _store.LoadRequestHistory(_profile.CUI, _profile.Slug);
        var messages = _store.LoadMessages(_profile.CUI, _profile.Slug);
        var cereriDir = Path.Combine(_store.GetDownloadsDirectory(_profile.CUI, _profile.Slug), "cereri");
        var changed = false;

        var byUploadId = messages
            .Where(m => !string.IsNullOrWhiteSpace(m.UploadId))
            .GroupBy(m => m.UploadId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.MessageDate).First(), StringComparer.OrdinalIgnoreCase);

        foreach (var entry in history)
        {
            if (string.IsNullOrWhiteSpace(entry.LocalFilePath) && !string.IsNullOrWhiteSpace(entry.Id) && Directory.Exists(cereriDir))
            {
                var found = Directory.EnumerateFiles(cereriDir, $"cerere_{Sanitize(entry.Id)}.*").FirstOrDefault();
                if (found is not null)
                {
                    entry.LocalFilePath = found;
                    if (entry.Status is "Trimisă" or "Disponibilă în SPV" or "Eroare descărcare")
                        entry.Status = "Descărcată";
                    changed = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.Id) && byUploadId.TryGetValue(entry.Id.Trim(), out var msg))
            {
                if (string.IsNullOrWhiteSpace(entry.MessageId) && !string.IsNullOrWhiteSpace(msg.DownloadId))
                {
                    entry.MessageId = msg.DownloadId;
                    changed = true;
                }
                if (string.IsNullOrWhiteSpace(entry.DataRaspuns) && !string.IsNullOrWhiteSpace(msg.MessageDate))
                {
                    entry.DataRaspuns = msg.MessageDate;
                    changed = true;
                }
                if (string.IsNullOrWhiteSpace(entry.LocalFilePath) && !string.IsNullOrWhiteSpace(msg.DownloadId) && Directory.Exists(cereriDir))
                {
                    var foundByMsg = Directory.EnumerateFiles(cereriDir, $"cerere_{Sanitize(msg.DownloadId)}.*").FirstOrDefault();
                    if (foundByMsg is not null)
                    {
                        entry.LocalFilePath = foundByMsg;
                        changed = true;
                    }
                }
                if (entry.Status == "Trimisă")
                {
                    entry.Status = !string.IsNullOrWhiteSpace(entry.LocalFilePath) && File.Exists(entry.LocalFilePath)
                        ? "Descărcată"
                        : "Disponibilă în SPV";
                    changed = true;
                }
            }
        }

        if (changed)
            _store.SaveRequestHistory(_profile.CUI, _profile.Slug, history);

        return history;
    }
}
