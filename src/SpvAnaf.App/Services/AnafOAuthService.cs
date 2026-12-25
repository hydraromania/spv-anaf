using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

/// <summary>
/// Flux OAuth2 ANAF: schimb de cod de autorizare și reînnoire automată a tokenului.
/// ANAF cere autentificare client prin Basic Auth (client_id:client_secret) și
/// parametrul token_content_type=jwt.
/// </summary>
public sealed class AnafOAuthService(HttpClient httpClient)
{
    public const string AuthorizeUrl = "https://logincert.anaf.ro/anaf-oauth2/v1/authorize";
    public const string TokenUrl = "https://logincert.anaf.ro/anaf-oauth2/v1/token";
    public const string DefaultRedirectUri = "https://localhost:5000/callback";

    private readonly HttpClient httpClient = httpClient;

    public static string BuildAuthorizeUrl(string clientId, string redirectUri = DefaultRedirectUri, string? state = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        var query = $"response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
                    $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                    $"&token_content_type=jwt";
        if (!string.IsNullOrWhiteSpace(state))
            query += $"&state={Uri.EscapeDataString(state)}";
        return AuthorizeUrl + "?" + query;
    }

    /// <summary>Schimbă codul de autorizare în token și îl persistă pe profil (criptat DPAPI).</summary>
    public async Task ExchangeCodeAsync(CompanyProfile profile, ProfileStore store, string code, string redirectUri = DefaultRedirectUri, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        RequireCredentials(profile);
        var body = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code.Trim(),
            ["redirect_uri"] = redirectUri,
            ["token_content_type"] = "jwt"
        }, profile, cancellationToken);
        ApplyToken(profile, store, body);
    }

    /// <summary>Reînnoiește tokenul folosind refresh_token.</summary>
    public async Task RefreshAsync(CompanyProfile profile, ProfileStore store, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profile.RefreshToken))
            throw new InvalidOperationException("Lipsește refresh token-ul. Este necesară o nouă autentificare.");
        RequireCredentials(profile);
        var body = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = profile.RefreshToken,
            ["token_content_type"] = "jwt"
        }, profile, cancellationToken);
        ApplyToken(profile, store, body);
    }

    /// <summary>
    /// Deschide browserul intern (WebView2) pentru autorizare și extrage automat codul.
    /// Dacă eșuează, permite introducerea manuală a codului.
    /// </summary>
    public async Task<bool> AuthorizeInteractiveAsync(CompanyProfile profile, ProfileStore store, string redirectUri = DefaultRedirectUri, CancellationToken cancellationToken = default)
    {
        RequireCredentials(profile);
        var state = Guid.NewGuid().ToString("N");
        var url = BuildAuthorizeUrl(profile.ClientId, redirectUri, state);

        string? code = null;

        // Încercăm autentificarea în browserul intern pentru automatizare completă
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var win = new Views.AnafOAuthWindow(url, redirectUri)
            {
                Owner = GetActiveOwner()
            };
            if (win.ShowDialog() == true)
            {
                code = win.AuthCode;
            }
        });

        if (string.IsNullOrWhiteSpace(code))
        {
            // Fallback: browser extern + introducere manuală dacă utilizatorul a închis fereastra internă
            // sau dacă WebView2 nu a putut fi utilizat.
            if (MessageBox.Show("Autentificarea automată a fost închisă. Doriți să încercați autentificarea în browserul extern?", 
                "Autentificare", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                code = AskForCode();
            }
        }

        if (string.IsNullOrWhiteSpace(code))
            return false;

        await ExchangeCodeAsync(profile, store, code!, redirectUri, cancellationToken);
        return true;
    }

    private async Task<JsonObject> PostTokenAsync(
        Dictionary<string, string> form,
        CompanyProfile profile,
        CancellationToken cancellationToken)
    {
        form["client_id"] = profile.ClientId;
        form["client_secret"] = profile.ClientSecret;

        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(form)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{profile.ClientId}:{profile.ClientSecret}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var detail = ExtractError(body);
            throw new InvalidOperationException(
                $"ANAF a respuns {(int)response.StatusCode} la schimbul de token: {detail}");
        }

        if (JsonNode.Parse(body) is not JsonObject node)
            throw new InvalidDataException("Răspuns invalid de la ANAF la schimbul de token.");
        return node;
    }

    private static void ApplyToken(CompanyProfile profile, ProfileStore store, JsonObject node)
    {
        var accessToken = node["access_token"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidDataException("Răspunsul ANAF nu conține access_token.");

        profile.AccessToken = accessToken;
        var refresh = node["refresh_token"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(refresh))
            profile.RefreshToken = refresh;
        profile.TokenType = node["token_type"]?.GetValue<string>() ?? "Bearer";
        var expiresIn = node["expires_in"]?.GetValue<long>();
        profile.TokenExpiresAt = expiresIn.HasValue
            ? DateTimeOffset.UtcNow.AddSeconds(expiresIn.Value).ToString("O")
            : DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        profile.TokenLastError = string.Empty;
        profile.TokenLastSyncAt = DateTimeOffset.UtcNow.ToString("O");
        store.SaveProfile(profile);
    }

    private static void RequireCredentials(CompanyProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ClientId) || string.IsNullOrWhiteSpace(profile.ClientSecret))
            throw new InvalidOperationException(
                "Client ID și Client Secret lipsesc. Sunt setate automat la nivel de aplicație; " +
                "verifică Setări aplicație.");
    }

    private static Window? GetActiveOwner() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        ?? Application.Current?.MainWindow;

    private static string ExtractError(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is JsonObject node)
            {
                return node["error_description"]?.GetValue<string>()
                    ?? node["error"]?.GetValue<string>()
                    ?? body;
            }
        }
        catch (JsonException)
        {
            // răspuns non-JSON
        }
        return body.Length > 300 ? body[..300] : body;
    }

    private static string AskForCode()
    {
        var window = new Window
        {
            Title = "Cod de autorizare ANAF",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = GetActiveOwner(),
            ResizeMode = ResizeMode.NoResize
        };
        var box = new TextBox { FontSize = 14, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 12) };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = "ANAF redirecționează către https://localhost:5000/callback. " +
                   "Dacă browserul arată eroare de conexiune, copiază adresa completă din bara de adrese " +
                   "și lipește-o aici, sau doar parametrul code. Aplicația extrage automat codul.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Schimbă în token", MinWidth = 140, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Renunță", MinWidth = 100, IsCancel = true };
        ok.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        window.Content = panel;
        if (window.ShowDialog() != true)
            return string.Empty;
        return ExtractCode(box.Text);
    }

    /// <summary>Extrage codul OAuth dintr-o adresă URL completă sau returnează textul ca atare dacă nu e URL.</summary>
    private static string ExtractCode(string input)
    {
        var text = input.Trim();
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        var q = text.IndexOf('?');
        if (q < 0)
            return text;
        foreach (var part in text[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && Uri.UnescapeDataString(kv[0]).Equals("code", StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(kv[1]);
        }
        return text;
    }

    private static CallbackListener? TryStartListener(string redirectUri)
    {
        try
        {
            var uri = new Uri(redirectUri);
            if (uri.Host is not ("localhost" or "127.0.0.1"))
                return null;
            return new CallbackListener(uri.Port);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>Listener TCP minimal pe localhost: nu cere rezervare URL și funcționează fără admin.</summary>
    private sealed class CallbackListener(int port) : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, port);
        private CancellationTokenSource? cts;

        public void Dispose()
        {
            try { cts?.Cancel(); } catch { }
            try { listener.Stop(); } catch { }
            cts?.Dispose();
        }

        public async Task<(string? Code, string? Error)> WaitForCallbackAsync(CancellationToken cancellationToken)
        {
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            listener.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));

            try
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                using var stream = client.GetStream();
                var buffer = new byte[8192];
                var read = await stream.ReadAsync(buffer, timeout.Token);
                var request = Encoding.UTF8.GetString(buffer, 0, read);
                var firstLine = request.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
                var parts = firstLine.Split(' ');
                var query = parts.Length > 1 ? parts[1] : string.Empty;
                var code = ReadQueryValue(query, "code");
                var error = ReadQueryValue(query, "error");

                var message = string.IsNullOrWhiteSpace(error)
                    ? "<html><body><h3>Autentificare finalizată.</h3><p>Poți închide fereastra browserului.</p></body></html>"
                    : $"<html><body><h3>Eroare ANAF: {error}</h3></body></html>";
                var response = Encoding.UTF8.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
                    $"Content-Length: {message.Length}\r\nConnection: close\r\n\r\n{message}");
                await stream.WriteAsync(response, timeout.Token);
                return (code, error);
            }
            catch (OperationCanceledException)
            {
                return (null, null);
            }
            catch (SocketException)
            {
                return (null, null);
            }
        }

        private static string? ReadQueryValue(string query, string name)
        {
            var index = query.IndexOf('?');
            if (index >= 0) query = query[(index + 1)..];
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length == 2 && Uri.UnescapeDataString(parts[0]) == name)
                    return Uri.UnescapeDataString(parts[1]);
            }
            return null;
        }
    }
}
