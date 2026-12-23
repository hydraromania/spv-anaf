using SpvAnaf.App.Models;
using SpvAnaf.App.Services;
using Xunit;

namespace SpvAnaf.Tests;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string rootDir = Path.Combine(
        Path.GetTempPath(),
        "SPV_ANAF_Tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void TokenProtector_RoundTripsDpapiAndKeepsLegacyValues()
    {
        const string secret = "parolă-🔐-token";

        var protectedValue = TokenProtector.Protect(secret);

        Assert.StartsWith("dpapi:", protectedValue);
        Assert.NotEqual(secret, protectedValue);
        Assert.Equal(secret, TokenProtector.Unprotect(protectedValue));
        Assert.Equal("legacy-token", TokenProtector.Unprotect("legacy-token"));
    }

    [Fact]
    public void ProfileStore_EncryptsSecretsAndIsolatesCompanies()
    {
        var store = new ProfileStore(rootDir);
        var first = new CompanyProfile
        {
            CUI = "RO100",
            Name = "Prima",
            Slug = "companie",
            ClientSecret = "secret-1",
            AccessToken = "access-1",
            RefreshToken = "refresh-1"
        };
        var second = new CompanyProfile
        {
            CUI = "RO200",
            Name = "A doua",
            Slug = "companie",
            ClientSecret = "secret-2",
            AccessToken = "access-2",
            RefreshToken = "refresh-2"
        };

        store.SaveProfile(first);
        store.SaveProfile(second);
        store.SaveMessages(first.CUI, first.Slug, new[] { new SpvMessage { Id = "mesaj-1", IsRead = true } });
        store.SaveReceivedInvoices(first.CUI, first.Slug, new[]
        {
            new SpvInvoice
            {
                Id = "factura-1",
                Items = new List<SpvInvoiceLine> { new() { LineId = "1", Name = "Serviciu", Quantity = 2 } }
            }
        });
        store.SaveSentInvoices(first.CUI, first.Slug, new[] { new SpvInvoice { Id = "trimisa-1" } });
        store.SaveEtransportNotifications(first.CUI, first.Slug, new[] { new EtransportNotification { Uit = "UIT-1" } });

        var rawProfile = File.ReadAllText(ProfilePath(first));
        Assert.Contains("dpapi:", rawProfile);
        Assert.DoesNotContain(first.ClientSecret, rawProfile);
        Assert.DoesNotContain(first.AccessToken, rawProfile);
        Assert.DoesNotContain(first.RefreshToken, rawProfile);

        var loadedFirst = store.LoadProfile(first.CUI, first.Slug);
        var loadedSecond = store.LoadProfile(second.CUI, second.Slug);
        Assert.NotNull(loadedFirst);
        Assert.NotNull(loadedSecond);
        Assert.Equal(first.ClientSecret, loadedFirst.ClientSecret);
        Assert.Equal(first.AccessToken, loadedFirst.AccessToken);
        Assert.Equal(first.RefreshToken, loadedFirst.RefreshToken);
        Assert.Equal(second.AccessToken, loadedSecond.AccessToken);
        Assert.Equal(2, store.LoadProfiles().Count);

        var message = Assert.Single(store.LoadMessages(first.CUI, first.Slug));
        Assert.True(message.IsRead);
        Assert.Empty(store.LoadMessages(second.CUI, second.Slug));
        Assert.Equal("Serviciu", Assert.Single(Assert.Single(store.LoadReceivedInvoices(first.CUI, first.Slug)).Items).Name);
        Assert.Empty(store.LoadReceivedInvoices(second.CUI, second.Slug));
        Assert.Single(store.LoadSentInvoices(first.CUI, first.Slug));
        Assert.Empty(store.LoadSentInvoices(second.CUI, second.Slug));
        Assert.Equal("UIT-1", Assert.Single(store.LoadEtransportNotifications(first.CUI, first.Slug)).Uit);
        Assert.Empty(store.LoadEtransportNotifications(second.CUI, second.Slug));

        store.DeleteProfile(second.CUI, second.Slug);
        Assert.Null(store.LoadProfile(second.CUI, second.Slug));
        Assert.NotNull(store.LoadProfile(first.CUI, first.Slug));
    }

    [Fact]
    public void ProfileStore_ReplacesFilesAtomicallyWithoutTemporaryFiles()
    {
        var store = new ProfileStore(rootDir);
        var profile = new CompanyProfile { CUI = "RO300", Slug = "atomic", Name = "Inițial" };
        store.SaveProfile(profile);

        profile.Name = "Actualizat";
        store.SaveProfile(profile);

        var path = ProfilePath(profile);
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal("Actualizat", store.LoadProfile(profile.CUI, profile.Slug)?.Name);
    }

    [Fact]
    public void ProfileStore_SyncLogRedactsTokens()
    {
        var store = new ProfileStore(rootDir);
        var profile = new CompanyProfile
        {
            CUI = "RO400",
            Slug = "log",
            ClientSecret = "client-secret",
            AccessToken = "access-secret",
            RefreshToken = "refresh-secret"
        };

        store.AppendSyncLog(
            profile.CUI,
            profile.Slug,
            $"access_token={profile.AccessToken} refresh_token={profile.RefreshToken} client_secret={profile.ClientSecret} Bearer bearer-secret",
            profile);
        var log = store.ReadSyncLog(profile.CUI, profile.Slug);

        Assert.DoesNotContain(profile.ClientSecret, log);
        Assert.DoesNotContain(profile.AccessToken, log);
        Assert.DoesNotContain(profile.RefreshToken, log);
        Assert.DoesNotContain("bearer-secret", log);
        Assert.Contains("[REDACTED]", log);
        Assert.Equal(string.Empty, store.ReadSyncLog("RO404", "lipsa"));
    }

    private string ProfilePath(CompanyProfile profile) =>
        Path.Combine(rootDir, "companies", $"{profile.CUI}_{profile.Slug}", "profile.json");

    public void Dispose()
    {
        if (Directory.Exists(rootDir))
            Directory.Delete(rootDir, recursive: true);
    }
}
