using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Services;

public sealed class SyncResult
{
    public int MessagesFetched { get; set; }
    public int MessagesNew { get; set; }
    public int InvoicesNew { get; set; }
    public int EtransportNew { get; set; }
    public bool AuthFailed { get; set; }
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();
}

public sealed class SyncService
{
    private readonly ProfileStore store;
    private readonly CompanyProfile profile;
    private readonly HttpClient httpClient;
    private readonly SpvCertificateClient certClient;
    private readonly AnafSpvClient tokenClient;
    private readonly AnafEtransportClient etransportClient;
    private readonly UblInvoiceParser parser = new();
    private static readonly Regex SignatureFileName = new(@"(?i)(^|[^a-z])(semnatura|semn|sig|signature)([^a-z]|$)", RegexOptions.Compiled);

    public SyncService(ProfileStore store, CompanyProfile profile, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(httpClient);
        this.store = store;
        this.profile = profile;
        this.httpClient = httpClient;
        certClient = new SpvCertificateClient(profile, store);
        tokenClient = new AnafSpvClient(httpClient, profile, store);
        etransportClient = new AnafEtransportClient(httpClient, profile);
    }

    public async Task<SyncResult> SyncSpvAsync(int days = 59, CancellationToken cancellationToken = default)
    {
        var result = new SyncResult();
        // SPVWS2 (certificat mTLS = recipise/somații/notificări) și FCTEL (OAuth2 = facturi e-Factura)
        // sunt două API-uri separate — le sincronizăm pe ambele.
        var (fetchedMessages, channelById) = await FetchSpvMessagesAsync(days, cancellationToken, result);
        return await ProcessMessagesAsync(fetchedMessages, channelById, "SPV", includeUnprocessedInvoices: true, result, cancellationToken);
    }

    /// <summary>Sincronizează exclusiv mesajele/documentele din SPVWS2 (certificat mTLS).</summary>
    public async Task<SyncResult> SyncSpvMessagesOnlyAsync(int days = 59, CancellationToken cancellationToken = default)
    {
        var result = new SyncResult();
        var thumbprint = CertificateAuthService.TryResolveThumbprint(profile);
        if (string.IsNullOrWhiteSpace(thumbprint))
            throw new InvalidOperationException("Nu este configurat un certificat digital pentru descărcarea documentelor din SPVWS2.");

        var certMessages = await certClient.GetMessagesAsync(days, cancellationToken);
        var channelById = new Dictionary<string, string>(StringComparer.Ordinal);
        var unique = new List<SpvMessage>();
        foreach (var m in certMessages)
        {
            if (!string.IsNullOrWhiteSpace(m.ExternalMessageId) && channelById.TryAdd(m.ExternalMessageId, "certificat"))
                unique.Add(m);
        }

        return await ProcessMessagesAsync(unique, channelById, "Mesaje SPV", includeUnprocessedInvoices: false, result, cancellationToken);
    }

    /// <summary>Sincronizează exclusiv facturile e-Factura din FCTEL (OAuth2). Aruncă UnauthorizedAccessException la eroare de token.</summary>
    public async Task<SyncResult> SyncEfacturaAsync(int days = 59, CancellationToken cancellationToken = default)
    {
        var result = new SyncResult();
        var hasToken = !string.IsNullOrWhiteSpace(profile.AccessToken) || !string.IsNullOrWhiteSpace(profile.RefreshToken);
        if (!hasToken)
        {
            result.AuthFailed = true;
            throw new UnauthorizedAccessException("Lipsește tokenul OAuth2. Configurați autentificarea din Setări SPV / OAuth.");
        }

        if (!await EnsureTokenAsync(cancellationToken))
        {
            result.AuthFailed = true;
            throw new UnauthorizedAccessException("Tokenul OAuth2 este expirat și nu a putut fi reînnoit.");
        }

        IReadOnlyList<SpvMessage> tokenMessages;
        try
        {
            tokenMessages = await tokenClient.GetAllMessagesPagedAsync(days, profile.CUI, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsAuthError(ex))
        {
            result.AuthFailed = true;
            throw new UnauthorizedAccessException($"Autentificare OAuth2 eșuată ({ex.Message}). Reautentificați-vă din Setări SPV / OAuth.", ex);
        }

        var channelById = new Dictionary<string, string>(StringComparer.Ordinal);
        var unique = new List<SpvMessage>();
        foreach (var m in tokenMessages)
        {
            if (!string.IsNullOrWhiteSpace(m.ExternalMessageId) && channelById.TryAdd(m.ExternalMessageId, "token"))
                unique.Add(m);
        }

        return await ProcessMessagesAsync(unique, channelById, "e-Factura", includeUnprocessedInvoices: true, result, cancellationToken);
    }

    private async Task<SyncResult> ProcessMessagesAsync(
        IReadOnlyList<SpvMessage> fetchedMessages,
        Dictionary<string, string> channelById,
        string label,
        bool includeUnprocessedInvoices,
        SyncResult result,
        CancellationToken cancellationToken)
    {
        var existing = store.LoadMessages(profile.CUI, profile.Slug);
        var existingIds = new HashSet<string>(
            existing.Select(message => message.ExternalMessageId).Where(id => id.Length > 0),
            StringComparer.Ordinal);

        var fetched = fetchedMessages.Count;
        var newMessages = new List<SpvMessage>();
        foreach (var message in fetchedMessages)
        {
            if (existingIds.Add(message.ExternalMessageId))
                newMessages.Add(message);
        }

        var mergedMessages = MergeMessages(existing, newMessages);
        store.SaveMessages(profile.CUI, profile.Slug, mergedMessages);

        // Procesăm mesajele noi + recuperăm facturi FACTURA neprocesate sau cu fișiere locale lipsă (fără a duplica în DB).
        var downloadsRoot = store.GetDownloadsDirectory(profile.CUI, profile.Slug);
        var invoicesReceived = store.LoadReceivedInvoices(profile.CUI, profile.Slug);
        var invoicesSent = store.LoadSentInvoices(profile.CUI, profile.Slug);
        var invoiceIdsReceived = new HashSet<string>(
            invoicesReceived.Select(invoice => invoice.ExternalInvoiceId).Where(id => id.Length > 0),
            StringComparer.Ordinal);
        var invoiceIdsSent = new HashSet<string>(
            invoicesSent.Select(invoice => invoice.ExternalInvoiceId).Where(id => id.Length > 0),
            StringComparer.Ordinal);
        var knownInvoiceMsgIds = new HashSet<string>(
            invoicesReceived.Concat(invoicesSent)
                .Select(i => i.MessageExternalId)
                .Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);
        var invoicesMissingFiles = invoicesReceived.Concat(invoicesSent)
            .Where(i => !string.IsNullOrWhiteSpace(i.MessageExternalId) &&
                        ((!FileExists(i.XmlPath) && !FileExists(i.PdfPath) && !FileExists(i.ZipPath)) ||
                         (IsReceivedInvoice(i.MessageType) && !FileExists(i.PdfPath))))
            .Select(i => i.MessageExternalId)
            .ToHashSet(StringComparer.Ordinal);
        // Reconciliem flagurile locale pe facturile deja salvate (fără a le duplica sau redescărca).
        foreach (var inv in invoicesReceived.Concat(invoicesSent))
        {
            inv.HasXml = FileExists(inv.XmlPath);
            inv.HasPdf = FileExists(inv.PdfPath);
            inv.HasArchive = FileExists(inv.ZipPath);
            if (inv.HasXml || inv.HasPdf || inv.HasArchive)
            {
                inv.Archived = true;
                if (string.IsNullOrWhiteSpace(inv.ArchivedAt))
                    inv.ArchivedAt = DateTimeOffset.UtcNow.ToString("O");
            }
        }
        var toProcess = includeUnprocessedInvoices
            ? newMessages
                .Concat(existing.Where(m =>
                    m.MessageType.Contains("FACTURA", StringComparison.OrdinalIgnoreCase) &&
                    (!knownInvoiceMsgIds.Contains(m.ExternalMessageId) || invoicesMissingFiles.Contains(m.ExternalMessageId))))
                .GroupBy(m => m.ExternalMessageId, StringComparer.Ordinal)
                .Select(g => g.First())
                .ToList()
            : newMessages
                .Concat(existing.Where(m =>
                    !m.MessageType.Contains("FACTURA", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(m.DownloadId) &&
                    channelById.ContainsKey(m.ExternalMessageId)))
                .GroupBy(m => m.ExternalMessageId, StringComparer.Ordinal)
                .Select(g => g.First())
                .ToList();
        int invoicesNew = 0;
        int processed = 0;

        foreach (var message in toProcess)
        {
            var monthFolder = ParseMonthFolder(message.MessageDate);
            var messageDir = Path.Combine(downloadsRoot, monthFolder, SanitizeFileName(message.ExternalMessageId));
            Directory.CreateDirectory(messageDir);

            string? zipPath = null;
            string? xmlPath = null;
            string? pdfPath = null;

            // Verificăm mai întâi dacă fișierele facturii există deja local (evită redescărcarea inutilă).
            var existingFiles = Directory.GetFiles(messageDir, "*.*", SearchOption.TopDirectoryOnly);
            var existingXml = existingFiles.FirstOrDefault(f =>
                f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                !SignatureFileName.IsMatch(Path.GetFileName(f).ToLowerInvariant()));
            var existingPdf = existingFiles.FirstOrDefault(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
            var existingZip = existingFiles.FirstOrDefault(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

            if (existingXml is not null || existingPdf is not null || existingZip is not null)
            {
                xmlPath = existingXml;
                pdfPath = existingPdf;
                zipPath = existingZip;
                store.AppendSyncLog(profile.CUI, profile.Slug,
                    $"Factura {message.ExternalMessageId} are deja fișiere locale — se sare descărcarea.", profile);
            }
            else if (message.DownloadId.Length > 0)
            {
                byte[]? archive = null;
                try
                {
                    var defaultChannel = message.MessageType.Contains("FACTURA", StringComparison.OrdinalIgnoreCase)
                        ? "token"
                        : "certificat";
                    var messageChannel = channelById.GetValueOrDefault(message.ExternalMessageId, defaultChannel);
                    archive = await DownloadArchiveForAsync(message, messageChannel, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result.Errors.Add($"Descărcare eșuată pentru {message.ExternalMessageId}: {ex.Message}");
                }

                if (archive is not null && archive.AsSpan().StartsWith("%PDF-"u8))
                {
                    pdfPath = Path.Combine(messageDir, $"{SanitizeFileName(message.DownloadId)}.pdf");
                    File.WriteAllBytes(pdfPath, archive);
                }
                else if (archive is not null && archive.AsSpan().StartsWith("PK"u8))
                {
                    zipPath = Path.Combine(messageDir, $"{SanitizeFileName(message.DownloadId)}.zip");
                    File.WriteAllBytes(zipPath, archive);
                    using var zip = new ZipArchive(new MemoryStream(archive));
                    foreach (var entry in zip.Entries)
                    {
                        if (entry.Length == 0 || string.IsNullOrEmpty(entry.Name))
                            continue;
                        var target = Path.Combine(messageDir, SanitizeFileName(entry.Name));
                        using var outStream = File.Create(target);
                        using var entryStream = entry.Open();
                        entryStream.CopyTo(outStream);
                        var lower = entry.Name.ToLowerInvariant();
                        if (lower.EndsWith(".xml") && !SignatureFileName.IsMatch(lower) && xmlPath is null)
                            xmlPath = target;
                        else if (lower.EndsWith(".pdf") && pdfPath is null)
                            pdfPath = target;
                    }
                }
            }

            if (xmlPath is not null)
            {
                var parsed = parser.Parse(File.ReadAllText(xmlPath, Encoding.UTF8));

                // Pentru facturile primite, salvăm automat și PDF-ul local ca previzualizarea să meargă offline și peste X luni.
                if (IsReceivedInvoice(message.MessageType) && !FileExists(pdfPath) &&
                    (!string.IsNullOrWhiteSpace(profile.AccessToken) || !string.IsNullOrWhiteSpace(profile.RefreshToken)))
                {
                    try
                    {
                        if (await EnsureTokenAsync(cancellationToken))
                        {
                            var standard = parsed.DocumentType == "CreditNote" || parsed.InvoiceTypeCode == "381" ? "FCN" : "FACT1";
                            var pdfBytes = await tokenClient.TransformXmlToPdfAsync(File.ReadAllText(xmlPath, Encoding.UTF8), standard, cancellationToken);
                            var targetPdf = Path.ChangeExtension(xmlPath, ".pdf");
                            File.WriteAllBytes(targetPdf, pdfBytes);
                            pdfPath = targetPdf;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        result.Warnings.Add($"PDF auto-generare eșuată pentru {message.ExternalMessageId}: {ex.Message}");
                    }
                }

                var mapped = MapInvoice(message, parsed, xmlPath, pdfPath, zipPath);
                var (targetList, targetIds) = IsReceivedInvoice(message.MessageType)
                    ? (invoicesReceived, invoiceIdsReceived)
                    : (invoicesSent, invoiceIdsSent);

                var existingInvoice = targetList.FirstOrDefault(i =>
                    (!string.IsNullOrWhiteSpace(message.ExternalMessageId) && i.MessageExternalId == message.ExternalMessageId) ||
                    (!string.IsNullOrWhiteSpace(mapped.ExternalInvoiceId) && i.ExternalInvoiceId == mapped.ExternalInvoiceId));
                if (existingInvoice is null)
                {
                    mapped.Archived = true;
                    mapped.ArchivedAt = DateTimeOffset.UtcNow.ToString("O");
                    targetIds.Add(mapped.ExternalInvoiceId);
                    targetList.Add(mapped);
                    invoicesNew++;
                }
                else
                {
                    // Actualizăm căile/flagurile fără să multiplicăm factura.
                    if (!FileExists(existingInvoice.XmlPath))
                        existingInvoice.XmlPath = xmlPath;
                    if (FileExists(pdfPath) && !FileExists(existingInvoice.PdfPath))
                        existingInvoice.PdfPath = pdfPath!;
                    if (FileExists(zipPath) && !FileExists(existingInvoice.ZipPath))
                        existingInvoice.ZipPath = zipPath!;
                    existingInvoice.HasXml = FileExists(existingInvoice.XmlPath);
                    existingInvoice.HasPdf = FileExists(existingInvoice.PdfPath);
                    existingInvoice.HasArchive = FileExists(existingInvoice.ZipPath);
                    if (existingInvoice.HasXml || existingInvoice.HasPdf || existingInvoice.HasArchive)
                    {
                        existingInvoice.Archived = true;
                        if (string.IsNullOrWhiteSpace(existingInvoice.ArchivedAt))
                            existingInvoice.ArchivedAt = DateTimeOffset.UtcNow.ToString("O");
                    }
                }
            }

            // Checkpoint la fiecare 50 de mesaje pentru a păstra progresul la sincronizări mari (500+ facturi).
            if (++processed % 50 == 0)
            {
                store.SaveReceivedInvoices(profile.CUI, profile.Slug, invoicesReceived);
                store.SaveSentInvoices(profile.CUI, profile.Slug, invoicesSent);
            }
        }

        store.SaveReceivedInvoices(profile.CUI, profile.Slug, invoicesReceived);
        store.SaveSentInvoices(profile.CUI, profile.Slug, invoicesSent);

        result.MessagesFetched = fetched;
        result.MessagesNew = newMessages.Count;
        result.InvoicesNew = invoicesNew;
        foreach (var warning in result.Warnings)
            store.AppendSyncLog(profile.CUI, profile.Slug, warning, profile);
        foreach (var error in result.Errors)
            store.AppendSyncLog(profile.CUI, profile.Slug, error, profile);
        store.AppendSyncLog(
            profile.CUI,
            profile.Slug,
            $"{label} sincronizat: {newMessages.Count} mesaje noi, {invoicesNew} facturi noi, {fetched} citite de la ANAF.",
            profile);
        return result;
    }

    private async Task<(IReadOnlyList<SpvMessage> Messages, Dictionary<string, string> ChannelById)> FetchSpvMessagesAsync(
        int days, CancellationToken cancellationToken, SyncResult result)
    {
        var combined = new List<SpvMessage>();
        var channelById = new Dictionary<string, string>(StringComparer.Ordinal);
        bool certSucceeded = false;

        var thumbprint = CertificateAuthService.TryResolveThumbprint(profile);
        if (!string.IsNullOrWhiteSpace(thumbprint))
        {
            try
            {
                var certMessages = await certClient.GetMessagesAsync(days, cancellationToken);
                certSucceeded = true;
                foreach (var m in certMessages)
                {
                    if (!string.IsNullOrWhiteSpace(m.ExternalMessageId) && channelById.TryAdd(m.ExternalMessageId, "certificat"))
                        combined.Add(m);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Warnings.Add(
                    $"Canalul cu certificat digital (SPVWS2) a eșuat ({ex.Message}).");
            }
        }

        // FCTEL (OAuth2) aduce facturile e-Factura — se apelează întotdeauna când există token
        // sau când certificatul mTLS nu a reușit (fallback pentru teste/profiluri fără certificat).
        var hasToken = !string.IsNullOrWhiteSpace(profile.AccessToken) || !string.IsNullOrWhiteSpace(profile.RefreshToken);
        if (hasToken || !certSucceeded)
        {
            if (!hasToken)
                result.Warnings.Add(
                    "Nu există token OAuth2; facturile e-Factura nu pot fi descărcate până la autentificarea din Setări SPV / OAuth.");

            try
            {
                await EnsureTokenAsync(cancellationToken);
                var tokenMessages = await tokenClient.GetAllMessagesPagedAsync(days, profile.CUI, cancellationToken);
                foreach (var m in tokenMessages)
                {
                    if (!string.IsNullOrWhiteSpace(m.ExternalMessageId) && channelById.TryAdd(m.ExternalMessageId, "token"))
                        combined.Add(m);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!certSucceeded)
                    throw;
                result.Warnings.Add($"Canalul OAuth2 e-Factura (FCTEL) a eșuat ({ex.Message}).");
            }
        }
        else
        {
            result.Warnings.Add(
                "Nu există token OAuth2 configurat; au fost sincronizate doar mesajele SPVWS2 (fără facturile e-Factura).");
        }

        return (combined, channelById);
    }

    /// <summary>Reîmprospătează tokenul OAuth2 dacă e expirat/în pragul de 10 zile; nu deschide browser în timpul sincronizării.</summary>
    private async Task<bool> EnsureTokenAsync(CancellationToken cancellationToken)
    {
        if (!profile.NeedsTokenRenewal) return true;
        if (string.IsNullOrWhiteSpace(profile.RefreshToken)) return false;
        try
        {
            await new AnafOAuthService(httpClient).RefreshAsync(profile, store, cancellationToken);
            return true;
        }
        catch { return false; }
    }

    private async Task<byte[]> DownloadArchiveForAsync(SpvMessage message, string channel, CancellationToken cancellationToken)
    {
        if (channel == "certificat")
        {
            try
            {
                return await certClient.DownloadAsync(message.DownloadId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                store.AppendSyncLog(profile.CUI, profile.Slug,
                    $"Descărcarea prin certificat a eșuat pentru {message.ExternalMessageId} ({ex.Message}); se încearcă prin token OAuth2.", profile);
            }
        }

        await EnsureTokenAsync(cancellationToken);
        // În API-ul FCTEL (OAuth2), /descarcare?id= primește `id`-ul mesajului (ExternalMessageId),
        // nu `id_solicitare` (indexul de încărcare).
        var tokenId = channel == "token" && !string.IsNullOrWhiteSpace(message.ExternalMessageId)
            ? message.ExternalMessageId
            : (!string.IsNullOrWhiteSpace(message.DownloadId) && message.DownloadId != "null"
                ? message.DownloadId
                : message.ExternalMessageId);
        if (string.IsNullOrWhiteSpace(tokenId))
            throw new InvalidOperationException("Lipsește identificatorul de descărcare al mesajului.");
        return await tokenClient.DownloadArchiveAsync(tokenId, cancellationToken);
    }

    /// <summary>
    /// Descărcare arhivă cu fallback: certificat digital (SPVWS2) primul, token OAuth2 (FCTEL) la eșec.
    /// messageId = identificatorul mesajului în SPVWS2, uploadId = id_solicitare pentru canalul cu token.
    /// </summary>
    public async Task<byte[]> DownloadAsync(string messageId, string? uploadId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        if (!string.IsNullOrWhiteSpace(CertificateAuthService.TryResolveThumbprint(profile)))
        {
            try
            {
                return await certClient.DownloadAsync(messageId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                store.AppendSyncLog(profile.CUI, profile.Slug,
                    $"Descărcarea prin certificat a eșuat ({ex.Message}); se încearcă prin token OAuth2.", profile);
            }
        }

        await EnsureTokenAsync(cancellationToken);
        var tokenId = !string.IsNullOrWhiteSpace(uploadId) && uploadId != "null" ? uploadId : messageId;
        return await tokenClient.DownloadArchiveAsync(tokenId, cancellationToken);
    }

    public async Task<SyncResult> SyncEtransportAsync(int days = 60, CancellationToken cancellationToken = default)
    {
        var result = new SyncResult();
        IReadOnlyList<EtransportNotification> fetched;
        try
        {
            fetched = await etransportClient.GetMessagesAsync(days, profile.CUI, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsAuthError(ex))
        {
            if (!await EnsureTokenAsync(cancellationToken))
            {
                result.AuthFailed = true;
                result.Warnings.Add("e-Transport: lipsește tokenul OAuth2 valid. Generați-l din Setări SPV / OAuth.");
                return result;
            }
            try
            {
                fetched = await etransportClient.GetMessagesAsync(days, profile.CUI, cancellationToken);
            }
            catch (Exception retryEx) when (retryEx is not OperationCanceledException)
            {
                if (IsAuthError(retryEx))
                    result.AuthFailed = true;
                result.Warnings.Add($"e-Transport: {retryEx.Message}");
                return result;
            }
        }

        var existing = store.LoadEtransportNotifications(profile.CUI, profile.Slug);
        var existingIds = new HashSet<string>(
            existing.Select(EtransportDedupeKey).Where(id => id.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var merged = new List<EtransportNotification>(existing);
        int added = 0;
        foreach (var notification in fetched)
        {
            var key = EtransportDedupeKey(notification);
            if (key.Length == 0 || existingIds.Add(key))
            {
                merged.Add(notification);
                added++;
            }
        }
        store.SaveEtransportNotifications(profile.CUI, profile.Slug, merged);

        var etDir = Path.Combine(
            store.GetDownloadsDirectory(profile.CUI, profile.Slug),
            "etransport");
        Directory.CreateDirectory(etDir);
        var snapshot = Path.Combine(etDir, $"etransport-{profile.CUI}-{DateTime.Now:yyyyMMdd}.json");
        if (added > 0 || !File.Exists(snapshot))
            File.WriteAllText(snapshot, JsonSerializer.Serialize(merged, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

        result.EtransportNew = added;
        store.AppendSyncLog(
            profile.CUI,
            profile.Slug,
            $"e-Transport sincronizat: {added} notificări noi din {fetched.Count} preluate de la ANAF.",
            profile);
        return result;
    }

    public static bool IsAuthError(Exception ex)
    {
        if (ex is UnauthorizedAccessException)
            return true;
        if (ex is HttpRequestException hre &&
            hre.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return true;
        var m = ex.Message;
        return m.Contains("401", StringComparison.OrdinalIgnoreCase)
            || m.Contains("403", StringComparison.OrdinalIgnoreCase)
            || m.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)
            || m.Contains("invalid_token", StringComparison.OrdinalIgnoreCase)
            || m.Contains("lipsește tokenul", StringComparison.OrdinalIgnoreCase)
            || m.Contains("expired", StringComparison.OrdinalIgnoreCase);
    }

    private static List<SpvMessage> MergeMessages(List<SpvMessage> existing, List<SpvMessage> incoming)
    {
        var byId = existing.ToDictionary(message => message.Id, StringComparer.Ordinal);
        foreach (var message in incoming)
        {
            if (byId.TryGetValue(message.Id, out var previous))
            {
                previous.MessageDate = message.MessageDate;
                previous.MessageType = message.MessageType;
                previous.Subject = message.Subject;
                previous.SenderCif = message.SenderCif;
                previous.ReceiverCif = message.ReceiverCif;
                previous.DownloadId = message.DownloadId;
                previous.Status = message.Status;
                previous.Payload = message.Payload;
                previous.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
                // IsRead se păstrează de la sincronizarea anterioră.
            }
            else
            {
                var now = DateTimeOffset.UtcNow.ToString("O");
                message.CreatedAt = now;
                message.UpdatedAt = now;
                byId[message.Id] = message;
            }
        }
        return byId.Values.OrderByDescending(message => message.MessageDate, StringComparer.Ordinal).ToList();
    }

    private static SpvInvoice MapInvoice(SpvMessage message, ParsedUblInvoice parsed, string xmlPath, string? pdfPath, string? zipPath)
    {
        var issue = parsed.IssueDate?.ToString("yyyy-MM-dd") ?? string.Empty;
        var due = parsed.DueDate?.ToString("yyyy-MM-dd") ?? string.Empty;
        return new SpvInvoice
        {
            ExternalInvoiceId = parsed.Id.Length > 0 ? parsed.Id : message.ExternalMessageId,
            MessageExternalId = message.ExternalMessageId,
            MessageType = message.MessageType,
            InvoiceTypeCode = parsed.InvoiceTypeCode,
            DocumentLabel = parsed.DocumentType == "CreditNote" ? "Notă de credit" : "Factură",
            InvoiceSeries = parsed.Series,
            InvoiceNumber = parsed.Number,
            IssueDate = issue,
            DueDate = due,
            ReceivedAt = DateTimeOffset.UtcNow.ToString("O"),
            SupplierCif = parsed.Supplier.Cif,
            SupplierName = parsed.Supplier.Name,
            SupplierAddress = parsed.Supplier.Address.ToString(),
            BuyerCif = parsed.Buyer.Cif,
            BuyerName = parsed.Buyer.Name,
            BuyerAddress = parsed.Buyer.Address.ToString(),
            DownloadId = message.DownloadId,
            UploadId = message.UploadId,
            Status = message.Status,
            Currency = parsed.Currency,
            TaxExclusiveAmount = parsed.TaxExclusiveAmount,
            TaxAmount = parsed.TaxAmount,
            TotalAmount = parsed.PayableAmount,
            XmlPath = xmlPath,
            PdfPath = pdfPath ?? string.Empty,
            ZipPath = zipPath ?? string.Empty,
            HasXml = FileExists(xmlPath),
            HasPdf = FileExists(pdfPath),
            HasArchive = FileExists(zipPath),
            Items = parsed.Items.Select(line => new SpvInvoiceLine
            {
                LineId = line.Id,
                Name = line.Name,
                Quantity = line.Quantity,
                UnitCode = line.UnitCode,
                UnitPrice = line.UnitPrice,
                LineTotal = line.LineTotal,
                VatPercent = line.VatPercent
            }).ToList(),
        };
    }

    private static bool IsReceivedInvoice(string messageType) =>
        !messageType.Contains("TRIMIS", StringComparison.OrdinalIgnoreCase)
        && !messageType.Contains("TRIMITA", StringComparison.OrdinalIgnoreCase);

    private static long ParseMessageDateUtcMs(string? messageDate)
    {
        if (string.IsNullOrWhiteSpace(messageDate))
            return 0;
        if (DateTime.TryParseExact(messageDate.Trim(), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var value))
            return new DateTimeOffset(value).ToUnixTimeMilliseconds();
        return 0;
    }

    private static string ParseMonthFolder(string messageDate)
    {
        if (DateTime.TryParseExact(messageDate.Trim(),
                new[] { "yyyyMMddHHmm", "dd.MM.yyyy HH:mm:ss", "yyyy-MM-dd HH:mm:ss" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            return value.ToString("yyyy-MM");
        return DateTime.Now.ToString("yyyy-MM");
    }

    private static string EtransportDedupeKey(EtransportNotification n)
    {
        if (!string.IsNullOrWhiteSpace(n.MessageId)) return n.MessageId.Trim();
        if (!string.IsNullOrWhiteSpace(n.Id)) return n.Id.Trim();
        if (!string.IsNullOrWhiteSpace(n.Uit)) return $"{n.Uit.Trim()}|{n.Data.Trim()}";
        return string.Empty;
    }

    private static bool FileExists(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    private static string SanitizeFileName(string value)
    {
        var sanitized = string.Join("_", value.Split(Path.GetInvalidFileNameChars()));
        return sanitized.Length > 0 ? sanitized : "fisier";
    }

    private static long DaysToMilliseconds(int days) => (long)days * 24 * 60 * 60 * 1000;
}
