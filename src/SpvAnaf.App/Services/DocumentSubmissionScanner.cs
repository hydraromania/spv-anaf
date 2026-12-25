using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

/// <summary>
/// Scanează un folder local pentru documente PDF (declarații ANAF etc.), extrage metadate
/// (tip, dată, semnătură digitală, validitate structurală) și reconciliază statusul cu recipisele SPV.
/// </summary>
public static partial class DocumentSubmissionScanner
{
    public static SubmittedDocument InspectPdf(string filePath)
    {
        var doc = new SubmittedDocument
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath)
        };

        if (!File.Exists(filePath))
        {
            doc.IsValid = false;
            doc.Status = "Invalid";
            doc.ValidationDetails = "Fișierul nu există pe disc.";
            return doc;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(filePath);
        }
        catch (Exception ex)
        {
            doc.IsValid = false;
            doc.Status = "Invalid";
            doc.ValidationDetails = $"Nu poate fi citit: {ex.Message}";
            return doc;
        }

        var isPdfHeader = bytes.Length >= 5 && bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8);
        var ascii = Encoding.Latin1.GetString(bytes);
        var hasEof = ascii.Contains("%%EOF", StringComparison.Ordinal);
        var isValid = isPdfHeader && hasEof && bytes.Length > 200;

        doc.IsValid = isValid;
        doc.ValidationDetails = isValid
            ? $"PDF valid ({bytes.Length / 1024.0:0.0} KB)"
            : !isPdfHeader ? "Header %PDF- lipsește"
            : !hasEof ? "Marker %%EOF lipsește (PDF corupt/incomplet)"
            : "Fișier prea mic";

        // Detecție semnătură digitală PDF (/Type /Sig, /ByteRange, /SigFlags sau /SubFilter adbe.pkcs7 / ETSI.CAdES)
        var hasSigDict = ascii.Contains("/ByteRange", StringComparison.Ordinal)
                         && (ascii.Contains("/adbe.pkcs7", StringComparison.OrdinalIgnoreCase)
                             || ascii.Contains("/ETSI.CAdES", StringComparison.OrdinalIgnoreCase)
                             || ascii.Contains("/Type/Sig", StringComparison.Ordinal)
                             || ascii.Contains("/Type /Sig", StringComparison.Ordinal));
        var hasSigError = ascii.Contains("NEVALIDAT", StringComparison.OrdinalIgnoreCase)
                          || ascii.Contains("ERORI DE VALIDARE", StringComparison.OrdinalIgnoreCase);

        doc.IsSigned = hasSigDict;
        doc.SignatureDetails = hasSigDict
            ? "Semnătură digitală PKCS#7 / CAdES detectată"
            : "Nesemnat digital (lipsește /ByteRange + /Sig)";

        if (hasSigError)
        {
            doc.IsValid = false;
            doc.ValidationDetails = "PDF conține mențiuni de eroare de validare.";
        }

        doc.DocumentType = DetectDocumentType(doc.FileName, ascii);
        doc.DocumentDate = DetectDocumentDate(doc.FileName, ascii, File.GetLastWriteTime(filePath));

        if (!doc.IsValid)
            doc.Status = "Invalid";
        else if (!doc.IsSigned)
            doc.Status = "Nesemnat";
        else
            doc.Status = "Pregătit";

        return doc;
    }

    public static List<SubmittedDocument> ScanFolder(string folderPath, List<SubmittedDocument> existing)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return existing;

        var byPath = existing
            .GroupBy(d => d.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var result = new List<SubmittedDocument>();
        foreach (var file in Directory.EnumerateFiles(folderPath, "*.pdf", SearchOption.TopDirectoryOnly)
                     .OrderByDescending(File.GetLastWriteTime))
        {
            var inspected = InspectPdf(file);
            if (byPath.TryGetValue(file, out var prev))
            {
                // Păstrează statusul de transmitere / recipisă dacă documentul a fost deja transmis
                if (prev.Status is "Trimis" or "Eroare" or "Recipisă OK")
                {
                    inspected.Status = prev.Status;
                    inspected.SentAt = prev.SentAt;
                    inspected.ErrorReason = prev.ErrorReason;
                    inspected.ReceiptId = prev.ReceiptId;
                    inspected.ReceiptText = prev.ReceiptText;
                    inspected.ReceiptFilePath = prev.ReceiptFilePath;
                }
            }
            result.Add(inspected);
        }

        return result;
    }

    /// <summary>Reconciliază documentele trimise cu recipisele / erorile sosite în mesajele SPV.</summary>
    public static int ReconcileReceipts(List<SubmittedDocument> documents, List<SpvMessage> messages)
    {
        var updated = 0;
        var relevant = messages
            .Where(m => m.MessageType.Contains("RECIPISA", StringComparison.OrdinalIgnoreCase)
                        || m.Subject.Contains("recipisa", StringComparison.OrdinalIgnoreCase)
                        || m.Subject.Contains("declaratie", StringComparison.OrdinalIgnoreCase)
                        || m.Subject.Contains("declarație", StringComparison.OrdinalIgnoreCase)
                        || m.MessageType.Contains("EROARE", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.MessageDate)
            .ToList();

        foreach (var doc in documents)
        {
            if (doc.Status == "Recipisă OK" && !string.IsNullOrWhiteSpace(doc.ReceiptId))
                continue;

            var typeToken = doc.DocumentType is "PDF" or "" ? string.Empty : doc.DocumentType;
            if (string.IsNullOrEmpty(typeToken))
                continue;

            // Caută recipisă care menționează tipul declarației și, dacă există, o dată compatibilă
            var match = relevant.FirstOrDefault(m =>
                (m.Subject.Contains(typeToken, StringComparison.OrdinalIgnoreCase)
                 || m.MessageType.Contains(typeToken, StringComparison.OrdinalIgnoreCase))
                && DateMatches(m.MessageDate, doc.DocumentDate));

            if (match is null)
                continue;

            var isError = match.MessageType.Contains("EROARE", StringComparison.OrdinalIgnoreCase)
                          || match.Subject.Contains("eror", StringComparison.OrdinalIgnoreCase)
                          || match.Subject.Contains("respins", StringComparison.OrdinalIgnoreCase);

            doc.ReceiptId = match.DownloadId;
            doc.ReceiptText = $"{match.MessageType}: {match.Subject}";

            if (isError)
            {
                doc.Status = "Eroare";
                doc.ErrorReason = match.Subject;
            }
            else
            {
                doc.Status = "Recipisă OK";
                doc.ErrorReason = string.Empty;
            }
            updated++;
        }

        return updated;
    }

    private static bool DateMatches(string? messageDate, string? docDate)
    {
        if (string.IsNullOrWhiteSpace(docDate)) return true;
        if (!DateTime.TryParse(docDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return true;
        if (string.IsNullOrWhiteSpace(messageDate)) return true;
        if (DateTime.TryParseExact(messageDate.Trim(), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var m))
            return m.Date >= d.Date.AddDays(-2) && m.Date <= d.Date.AddDays(45);
        return true;
    }

    private static string DetectDocumentType(string fileName, string content)
    {
        var match = DeclTypeRegex().Match(fileName);
        if (match.Success)
            return match.Groups[1].Value.ToUpperInvariant();

        match = DeclTypeRegex().Match(content.Length > 200_000 ? content[..200_000] : content);
        if (match.Success)
            return match.Groups[1].Value.ToUpperInvariant();

        if (fileName.Contains("bilant", StringComparison.OrdinalIgnoreCase)) return "BILANT";
        if (fileName.Contains("d406", StringComparison.OrdinalIgnoreCase) || fileName.Contains("saft", StringComparison.OrdinalIgnoreCase)) return "D406";
        return "PDF";
    }

    private static string DetectDocumentDate(string fileName, string content, DateTime fallback)
    {
        // PDF CreationDate / ModDate: D:YYYYMMDDHHmmSS
        var pdfDate = PdfDateRegex().Match(content);
        if (pdfDate.Success && DateTime.TryParseExact(pdfDate.Groups[1].Value, "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var created))
            return created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // Dată din numele fișierului (YYYY-MM-DD sau YYYYMMDD)
        var fnDate = FileDateRegex().Match(fileName);
        if (fnDate.Success)
        {
            var raw = fnDate.Value.Replace("-", "").Replace("_", "");
            if (DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return fallback.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])(D100|D101|D106|D112|D120|D130|D180|D205|D208|D212|D300|D301|D311|D390|D392|D393|D394|D406|D710|D700)(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex DeclTypeRegex();

    [GeneratedRegex(@"/(?:CreationDate|ModDate)\s*\(D:(\d{8})")]
    private static partial Regex PdfDateRegex();

    [GeneratedRegex(@"(?<!\d)(20\d{2}[-_]?(?:0[1-9]|1[0-2])[-_]?(?:0[1-9]|[12]\d|3[01]))(?!\d)")]
    private static partial Regex FileDateRegex();
}
