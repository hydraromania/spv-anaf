using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SpvAnaf.App.Models;
using SpvAnaf.App.Services;

namespace SpvAnaf.App.Views;

/// <summary>
/// Interacțiune pentru DownloadsView.xaml (secțiunea Backup): listează backup-urile efectuate
/// (arhiva ZIP a bazei de date JSON + documentele descărcate) și permite crearea de backup-uri noi.
/// </summary>
public sealed partial class DownloadsView : ViewBase
{
    private readonly List<FileRow> _all = new();
    private readonly ObservableCollection<FileRow> _rows = new();

    private string? _downloadsRoot;
    private string? _archivesRoot;
    private ArchiveService? _archiveService;
    private string? _lastArchivePath;

    public DownloadsView() : base()
    {
        InitializeComponent();
        FilesGrid.ItemsSource = _rows;
    }

    public override void SetContext(CompanyProfile profile, ProfileStore store)
    {
        base.SetContext(profile, store);
        _archiveService = new ArchiveService(store, profile);
        _downloadsRoot = store.GetDownloadsDirectory(profile.CUI, profile.Slug);
        _archivesRoot = _archiveService.ArchivesDirectory;
        RefreshData();
    }

    public override void RefreshData()
    {
        if (Profile is null || Store is null || _archivesRoot is null)
            return;

        _all.Clear();
        if (Directory.Exists(_archivesRoot))
        {
            foreach (var path in Directory.EnumerateFiles(_archivesRoot, "*.zip", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var info = new FileInfo(path);
                    _all.Add(new FileRow(info));
                }
                catch { }
            }
        }

        _all.Sort((left, right) => right.Modified.CompareTo(left.Modified)); // Cele mai recente primele

        _rows.Clear();
        foreach (var row in _all)
            _rows.Add(row);

        StatusText.Text = $"Backup-uri găsite: {_all.Count}. Folder stocare: {_archivesRoot}";
        FilesGrid.SelectedItem = null;
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        SaveArchiveButton.IsEnabled = FilesGrid.SelectedItem is FileRow row && File.Exists(row.FullPath);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshData();

    private void FilesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateActionButtons();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_downloadsRoot)) return;
        Directory.CreateDirectory(_downloadsRoot);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _downloadsRoot, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare deschidere folder: {ex.Message}";
        }
    }

    private void OpenArchives_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_archivesRoot)) return;
        Directory.CreateDirectory(_archivesRoot);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _archivesRoot, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare deschidere folder backup-uri: {ex.Message}";
        }
    }

    private void CreateArchive_Click(object sender, RoutedEventArgs e)
    {
        if (_archiveService is null) return;

        CreateArchiveButton.IsEnabled = false;
        StatusText.Text = "Creare backup complet în curs (DB + Documente)...";
        try
        {
            var result = _archiveService.BuildArchive(null, null, true, true, true);
            _lastArchivePath = result.ZipPath;
            RefreshData();
            StatusText.Text = $"Backup creat cu succes: {Path.GetFileName(result.ZipPath)} ({FormatBytes(result.Bytes)}).";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Eroare la crearea backup-ului: {ex.Message}";
            MessageBox.Show(ex.Message, "Backup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            CreateArchiveButton.IsEnabled = true;
        }
    }

    private void SaveArchive_Click(object sender, RoutedEventArgs e)
    {
        var row = FilesGrid.SelectedItem as FileRow;
        var path = row?.FullPath ?? _lastArchivePath;

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            StatusText.Text = "Selectați un backup din listă pentru a-l exporta.";
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Salvează backup-ul SPV_ANAF",
            FileName = Path.GetFileName(path),
            DefaultExt = ".zip",
            Filter = "Arhivă ZIP (*.zip)|*.zip"
        };
        if (dialog.ShowDialog() == true)
        {
            try
            {
                File.Copy(path, dialog.FileName, overwrite: true);
                StatusText.Text = $"Backup exportat: {dialog.FileName}";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Eroare la export: {ex.Message}";
            }
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < sizes.Length - 1)
        {
            size /= 1024;
            order++;
        }
        return $"{size:0.##} {sizes[order]}";
    }

    private sealed class FileRow
    {
        public FileRow(FileInfo info)
        {
            FullPath = info.FullName;
            Name = info.Name;
            Size = info.Length;
            Modified = info.LastWriteTime;
        }
        public string FullPath { get; }
        public string Name { get; }
        public long Size { get; }
        public DateTime Modified { get; }
        public string SizeDisplay => FormatBytes(Size);
        public string ModifiedDisplay => Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
