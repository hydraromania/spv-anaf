using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpvAnaf.App.Views;
using Xunit;

namespace SpvAnaf.Tests;

/// <summary>
/// Verifică că ecranul de setări SPV / OAuth se încarcă efectiv: XAML valid,
/// resurse (teme + pictograme) rezolvate și controalele așteptate prezente.
/// </summary>
[Collection("WpfUi")]
public sealed class SettingsScreenTests
{
    [Fact]
    public void CompanySettingsView_SeIncarcaCuResurseSiControale()
    {
        var error = RunSta(() =>
        {
            var root = new CompanySettingsView();

            // Controale esențiale din layout-ul cerut (Client ID / Secret sunt aplicat automat de aplicație, nu se editează în formular).
            Assert.NotNull(Find(root, "EnvBox"));
            Assert.NotNull(Find(root, "ApiBaseUrlBox"));
            Assert.NotNull(Find(root, "RedirectUriBox"));
            Assert.NotNull(Find(root, "TokenBox"));
            Assert.NotNull(Find(root, "AuthorizeButton"));
            Assert.NotNull(Find(root, "RefreshTokenButton"));
            Assert.NotNull(Find(root, "SaveButton"));
            Assert.NotNull(Find(root, "TestButton"));
        });

        Assert.Null(error);
    }

    [Fact]
    public void IconiteleVectorialeSuntIncarcateInDictionarulAplicatiei()
    {
        var error = RunSta(() =>
        {
            foreach (var key in new[]
            {
                "Icon.Dashboard", "Icon.Download", "Icon.Upload", "Icon.Message", "Icon.Truck",
                "Icon.Archive", "Icon.List", "Icon.Settings", "Icon.Token", "Icon.Info"
            })
            {
                Assert.NotNull(Application.Current.FindResource(key));
            }
        });

        Assert.Null(error);
    }

    [Fact]
    public void AppSettingsView_AreButoaneleBackupSiRestore()
    {
        var error = RunSta(() =>
        {
            var view = new AppSettingsView();
            Assert.NotNull(Find(view, "BackupDbButton"));
            Assert.NotNull(Find(view, "RestoreDbButton"));
        });

        Assert.Null(error);
    }

    [Fact]
    public void DatabaseBackupService_BackupSiRestorePastreazaDatele()
    {
        var tempRoot = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "SPV_ANAF_BackupTest", Guid.NewGuid().ToString("N"));
        var dataDir = System.IO.Path.Combine(tempRoot, "data");
        var zipPath = System.IO.Path.Combine(tempRoot, "backup.zip");
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dataDir, "companies", "RO1_test"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(dataDir, "app.json"), "{\"Theme\":\"Dark\"}");
            System.IO.File.WriteAllText(System.IO.Path.Combine(dataDir, "companies", "RO1_test", "profile.json"), "{\"CUI\":\"RO1\"}");

            SpvAnaf.App.Services.DatabaseBackupService.CreateBackup(zipPath, dataDir);
            Assert.True(System.IO.File.Exists(zipPath));

            // Ștergem directorul și restaurăm din arhivă.
            System.IO.Directory.Delete(dataDir, recursive: true);
            SpvAnaf.App.Services.DatabaseBackupService.RestoreBackup(zipPath, dataDir);

            Assert.Equal("{\"Theme\":\"Dark\"}", System.IO.File.ReadAllText(System.IO.Path.Combine(dataDir, "app.json")));
            Assert.Equal("{\"CUI\":\"RO1\"}", System.IO.File.ReadAllText(System.IO.Path.Combine(dataDir, "companies", "RO1_test", "profile.json")));
        }
        finally
        {
            if (System.IO.Directory.Exists(tempRoot))
                System.IO.Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static object? Find(FrameworkElement root, string name) => root.FindName(name);

    private static Exception? RunSta(Action action)
    {
        try
        {
            WpfTestHost.RunSta(action);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
