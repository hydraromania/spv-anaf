using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

public sealed class ArchiveResult
{
    public string ZipPath { get; init; } = string.Empty;
    public int InvoiceCount { get; init; }
    public int MessageCount { get; init; }
    public long Bytes { get; init; }
}

/// <summary>
/// Arhivare pe perioadă: colectează facturile (XML/PDF/ZIP) și mesajele SPV dintr-un interval
/// și produce un arhivă ZIP în folderul local „arhive”, cu manifest CSV.
/// Arhiva se poate descărca (Save As) sau copia pe un stick USB.
/// </summary>
public sealed class ArchiveService
{
    private readonly ProfileStore _store;
    private readonly CompanyProfile _profile;

    public ArchiveService(ProfileStore store, CompanyProfile profile)
    {
        _store = store;
        _profile = profile;
    }

    public string ArchivesDirectory =>
        Path.Combine(_store.GetDownloadsDirectory(_profile.CUI, _profile.Slug), "arhive");

    public ArchiveResult BuildArchive(DateTime? from, DateTime? to,
        bool includeReceived, bool includeSent, bool includeMessages)
    {
        var archiveName = BuildArchiveName(from, to);
        var stagingDir = Path.Combine(Path.GetTempPath(), $"spv_backup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            // 1. Includem baza de date (fișierele JSON de profil)
            var dbDir = Path.Combine(stagingDir, "baza_date");
            Directory.CreateDirectory(dbDir);
            var companyDir = Path.Combine(_store.RootDir, "companies", $"{_profile.CUI}_{_profile.Slug}");
            if (Directory.Exists(companyDir))
            {
                foreach (var jsonFile in Directory.EnumerateFiles(companyDir, "*.json"))
                {
                    File.Copy(jsonFile, Path.Combine(dbDir, Path.GetFileName(jsonFile)), true);
                }
            }

            // 2. Includem folderele cu documente descărcate
            var downloadsRoot = _store.GetDownloadsDirectory(_profile.CUI, _profile.Slug);
            if (Directory.Exists(downloadsRoot))
            {
                var targetDownloads = Path.Combine(stagingDir, "documente");
                Directory.CreateDirectory(targetDownloads);
                CopyDirectory(downloadsRoot, targetDownloads, excludeArchives: true);
            }

            Directory.CreateDirectory(ArchivesDirectory);
            var zipPath = Path.Combine(ArchivesDirectory, $"{archiveName}.zip");
            if (File.Exists(zipPath))
                File.Delete(zipPath);
            ZipFile.CreateFromDirectory(stagingDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);

            return new ArchiveResult
            {
                ZipPath = zipPath,
                Bytes = new FileInfo(zipPath).Length
            };
        }
        finally
        {
            try { Directory.Delete(stagingDir, recursive: true); } catch { /* cleanup */ }
        }
    }

    private static void CopyDirectory(string sourceDir, string targetDir, bool excludeArchives)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            if (excludeArchives && Path.GetFileName(sourceDir).Equals("arhive", StringComparison.OrdinalIgnoreCase))
                continue;
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), true);
        }
        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            if (excludeArchives && Path.GetFileName(subDir).Equals("arhive", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyDirectory(subDir, Path.Combine(targetDir, Path.GetFileName(subDir)), excludeArchives);
        }
    }

    public IReadOnlyList<FileInfo> ListArchives()
    {
        if (!Directory.Exists(ArchivesDirectory))
            return Array.Empty<FileInfo>();
        return new DirectoryInfo(ArchivesDirectory).EnumerateFiles("*.zip")
            .OrderByDescending(f => f.LastWriteTime)
            .ToList();
    }

    /// <summary>Copiază arhiva pe un stick USB (folder rădăcină ales de utilizator). Returnează calea destinației.</summary>
    public string CopyToDrive(string zipPath, string destinationDirectory)
    {
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Arhiva nu există pe disc.", zipPath);
        if (!Directory.Exists(destinationDirectory))
            throw new DirectoryNotFoundException($"Destinația nu există: {destinationDirectory}");

        var dest = Path.Combine(destinationDirectory, Path.GetFileName(zipPath));
        File.Copy(zipPath, dest, overwrite: true);
        return dest;
    }

    public static IReadOnlyList<DriveInfo> GetRemovableDrives()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.IsReady && (d.DriveType == DriveType.Removable || d.DriveType == DriveType.Fixed && d.VolumeLabel.Contains("USB", StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
        catch
        {
            return Array.Empty<DriveInfo>();
        }
    }

    private int AddInvoices(IEnumerable<SpvInvoice> invoices, string stagingDir, string direction)
    {
        var dir = Path.Combine(stagingDir, "facturi", direction);
        var count = 0;
        foreach (var invoice in invoices)
        {
            var name = string.IsNullOrWhiteSpace(invoice.ExternalInvoiceId)
                ? $"factura_{count}"
                : Sanitize(invoice.ExternalInvoiceId);
            var targetDir = Path.Combine(dir, name);
            Directory.CreateDirectory(targetDir);
            CopyIfExists(invoice.XmlPath, targetDir);
            CopyIfExists(invoice.PdfPath, targetDir);
            CopyIfExists(invoice.ZipPath, targetDir);
            count++;
        }
        return count;
    }

    private string BuildManifest(
        IEnumerable<SpvInvoice> received, IEnumerable<SpvInvoice> sent,
        IReadOnlyCollection<SpvMessage> messages, DateTime? from, DateTime? to)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SPV_ANAF arhivă pe perioadă");
        sb.AppendLine($"# Companie: {_profile.Name} ({_profile.CUI})");
        sb.AppendLine($"# Perioadă: {FormatDate(from)} → {FormatDate(to)}");
        sb.AppendLine($"# Facturi primite: {received.Count()}; facturi trimise: {sent.Count()}; mesaje SPV: {messages.Count}");
        sb.AppendLine();
        sb.AppendLine("Directie;Data emitere;Serie;Numar;Tip (cod factura);Partener;CUI partener;Total;Moneda;Stare;ID mesaj");
        foreach (var (invoice, direction) in received.Select(i => (i, "Primita")).Concat(sent.Select(i => (i, "Trimisa"))))
        {
            var partner = direction == "Primita" ? invoice.SupplierName : invoice.BuyerName;
            var partnerCif = direction == "Primita" ? invoice.SupplierCif : invoice.BuyerCif;
            sb.AppendLine(string.Join(';', new[]
            {
                Csv(direction),
                Csv(invoice.IssueDate),
                Csv(invoice.InvoiceSeries),
                Csv(invoice.InvoiceNumber),
                Csv(invoice.InvoiceTypeCode),
                Csv(partner),
                Csv(partnerCif),
                Csv(invoice.TotalAmount.HasValue ? invoice.TotalAmount.Value.ToString("F2", CultureInfo.InvariantCulture) : string.Empty),
                Csv(invoice.Currency),
                Csv(invoice.Status),
                Csv(invoice.MessageExternalId)
            }));
        }
        return sb.ToString();
    }

    private string BuildArchiveName(DateTime? from, DateTime? to)
    {
        return $"backup_{_profile.CUI}_{DateTime.Now:yyyyMMdd_HHmmss}";
    }

    private static bool InRange(string? dateText, DateTime? from, DateTime? to)
    {
        if (from is null && to is null)
            return true;
        if (string.IsNullOrWhiteSpace(dateText))
            return false;
        if (!DateTime.TryParse(dateText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;
        return InRangeDate(date, from, to);
    }

    private static bool InRangeMessage(string? messageDate, DateTime? from, DateTime? to)
    {
        if (from is null && to is null)
            return true;
        if (string.IsNullOrWhiteSpace(messageDate))
            return false;
        if (DateTime.TryParseExact(messageDate.Trim(), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var exact))
            return InRangeDate(exact, from, to);
        if (DateTime.TryParse(messageDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return InRangeDate(parsed, from, to);
        return false;
    }

    private static bool InRangeDate(DateTime date, DateTime? from, DateTime? to)
    {
        if (from is not null && date.Date < from.Value.Date)
            return false;
        if (to is not null && date.Date > to.Value.Date)
            return false;
        return true;
    }

    private static string FormatDate(DateTime? date) =>
        date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";

    private static void CopyIfExists(string? path, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;
        var dest = Path.Combine(targetDir, Path.GetFileName(path));
        try { File.Copy(path, dest, overwrite: true); } catch { /* fișier blocat */ }
    }

    private static string Sanitize(string value)
    {
        var sanitized = string.Join("_", value.Split(Path.GetInvalidFileNameChars()));
        return sanitized.Length > 0 ? sanitized : "fisier";
    }

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Contains(';') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
            return '"' + text.Replace("\"", "\"\"") + '"';
        return text;
    }
}
