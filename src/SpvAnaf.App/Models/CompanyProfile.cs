namespace SpvAnaf.App.Models;

public class CompanyProfile
{
    public string CUI { get; set; } = string.Empty;
    public string CNP { get; set; } = string.Empty;
    public bool IsPersoanaFizica => CUI.Length == 13 || CNP.Length == 13;
    public string TipContribuabil => IsPersoanaFizica ? "PF" : "PJ";
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Environment { get; set; } = "Producție";
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public string TokenExpiresAt { get; set; } = string.Empty;
    public string TokenType { get; set; } = "Bearer";
    public string TokenLastSyncAt { get; set; } = string.Empty;
    public string TokenLastError { get; set; } = string.Empty;
    public string ApiBaseUrl { get; set; } = string.Empty;
    public string RedirectUri { get; set; } = string.Empty;
    public string DownloadFolder { get; set; } = string.Empty;

    /// <summary>Folderul scanat pentru documente PDF de transmis (declarații etc.).</summary>
    public string SubmitDocumentsFolder { get; set; } = string.Empty;

    /// <summary>Thumbprint-ul certificatului digital folosit la autentificarea SPVWS2 (mTLS) și la solicitările cerere.</summary>
    public string CertificateThumbprint { get; set; } = string.Empty;

    /// <summary>Subiectul certificatului (CN), afișat în interfață pentru lizibilitate.</summary>
    public string CertificateSubject { get; set; } = string.Empty;

    /// <summary>Starea token-ului afișată în listă: Valid / Expiră în 10 zile / Expirat / Lipsă.</summary>
    public string TokenStatus
    {
        get
        {
            if (string.IsNullOrWhiteSpace(AccessToken))
                return "Lipsă";
            if (!string.IsNullOrWhiteSpace(TokenExpiresAt) &&
                DateTimeOffset.TryParse(TokenExpiresAt, out var expires))
            {
                if (expires <= DateTimeOffset.Now)
                    return "Expirat";
                if (expires <= DateTimeOffset.Now.AddDays(10))
                    return "Expiră în 10 zile";
            }
            return "Valid";
        }
    }

    /// <summary>True dacă tokenul trebuie reîmprospărat automat (lipsește sau expiră în următoarele 10 zile).</summary>
    public bool NeedsTokenRenewal =>
        string.IsNullOrWhiteSpace(AccessToken) ||
        (!string.IsNullOrWhiteSpace(TokenExpiresAt) &&
         DateTimeOffset.TryParse(TokenExpiresAt, out var expires) && expires <= DateTimeOffset.Now.AddDays(10));
}
