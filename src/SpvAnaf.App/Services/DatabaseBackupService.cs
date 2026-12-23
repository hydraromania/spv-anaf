using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace SpvAnaf.App.Services;

/// <summary>
/// Backup și Restore complet al bazei de date locale (%APPDATA%\SPV_ANAF:
/// profile companii, facturi, mesaje, loguri, setări aplicație).
/// </summary>
public static class DatabaseBackupService
{
    public static string DefaultDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPV_ANAF");

    public static void CreateBackup(string destinationZipPath, string? dataRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationZipPath);
        var root = dataRoot ?? DefaultDataRoot;
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Directorul de date SPV_ANAF nu există.");

        var parent = Path.GetDirectoryName(Path.GetFullPath(destinationZipPath));
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var tempZip = destinationZipPath + ".tmp";
        if (File.Exists(tempZip))
            File.Delete(tempZip);

        ZipFile.CreateFromDirectory(root, tempZip, CompressionLevel.Optimal, includeBaseDirectory: false);
        File.Move(tempZip, destinationZipPath, overwrite: true);
    }

    public static void RestoreBackup(string sourceZipPath, string? dataRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceZipPath);
        if (!File.Exists(sourceZipPath))
            throw new FileNotFoundException("Arhiva de backup nu a fost găsită.", sourceZipPath);

        // Validare rapidă: verificăm că arhiva ZIP e validă și conține date SPV_ANAF (app.json sau companies/).
        using (var archive = ZipFile.OpenRead(sourceZipPath))
        {
            var looksLikeSpvBackup = archive.Entries.Any(e =>
                e.FullName.Equals("app.json", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.Equals("anaf-client.json", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.StartsWith("companies/", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.StartsWith("companies\\", StringComparison.OrdinalIgnoreCase));
            if (!looksLikeSpvBackup)
                throw new InvalidDataException("Arhiva selectată nu pare a fi un backup valid SPV_ANAF.");
        }

        var root = dataRoot ?? DefaultDataRoot;
        Directory.CreateDirectory(root);
        ZipFile.ExtractToDirectory(sourceZipPath, root, overwriteFiles: true);
    }
}
