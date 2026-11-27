using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BudgetPhone.Services;

/// <summary>A problem worth showing as-is, e.g. "Can't reach your PC".</summary>
public class ApiException(string message) : Exception(message);

/// <summary>
/// Talks to the budget app on your PC over https. The PC only answers devices on your home network that have signed in,
/// so this keeps the sign-in token in the phone's secure storage and sends it with every request.
///
/// The PC's certificate is its own (not from a certificate authority), so it's pinned: the first time, the user compares its
/// security code with the PC's Settings page, and from then on only that exact certificate is accepted. Another device on
/// the Wi-Fi pretending to be the PC can't read the password or the data.
/// </summary>
public class ApiClient
{
    const string ServerKey = "server", TokenKey = "token", UserKey = "user", PinKey = "pin:";
    public const int DefaultPort = 5193;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    readonly HttpClient _http;
    string? _token;
    /// <summary>The SHA-256 fingerprint of the PC's certificate that's trusted; null until the user has checked the code.</summary>
    string? _pin;
    /// <summary>The fingerprint the PC presented on the last connection.</summary>
    string? _seen;
    /// <summary>True only while fetching the certificate to show its code (nothing is sent or read then).</summary>
    bool _probing;

    public ApiClient()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                _seen = cert?.GetCertHashString(HashAlgorithmName.SHA256);
                if (_seen is null) return false;
                return _probing || string.Equals(_seen, _pin, StringComparison.OrdinalIgnoreCase);
            },
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    public string Server { get; private set; } = Preferences.Get(ServerKey, "");
    public string UserName { get; private set; } = Preferences.Get(UserKey, "");
    public bool IsSignedIn => _token is not null && Server.Length > 0;

    /// <summary>Raised when the PC no longer accepts the token (signed out on the PC, password changed, user removed).</summary>
    public event Action? SignedOut;

    public async Task LoadAsync()
    {
        try { _token = await SecureStorage.GetAsync(TokenKey); }
        catch { _token = null; } // Secure storage can be reset by the OS, e.g. after a restore; just sign in again.
        _pin = Server.Length > 0 ? Preferences.Get(PinKey + Server, null) : null;
        // Signed in before https (or the PC was never checked): sign in again, which checks the security code.
        if (!Server.StartsWith("https://") || _pin is null) Forget();
    }

    /// <summary>"192.168.1.20" → "https://192.168.1.20:5193/". Always https, even if http:// was typed.</summary>
    public static string NormalizeServer(string input)
    {
        var s = input.Trim().TrimEnd('/');
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        if (!s.Contains("://")) s = "https://" + s;
        var hasPort = s[(s.IndexOf("://") + 3)..].Contains(':');
        var uri = new UriBuilder(s) { Scheme = "https" };
        if (!hasPort) uri.Port = DefaultPort;
        uri.Path = "/";
        return uri.Uri.ToString();
    }

    /// <summary>"3F9A12BC77E05D41…" → "3F9A 12BC 77E0 5D41", the same code the PC's Settings page shows.</summary>
    static string Code(string sha256Hex) => string.Join(' ', Enumerable.Range(0, 4).Select(i => sha256Hex.Substring(i * 4, 4))).ToUpperInvariant();

    /// <summary>
    /// Null when this PC's certificate is already trusted. Otherwise connects (sending nothing) to get the PC's security code,
    /// for the user to compare with the PC's Settings page before signing in; call <see cref="TrustServer"/> if it matches.
    /// </summary>
    public async Task<string?> CheckServerAsync(string server)
    {
        Server = NormalizeServer(server);
        _pin = Preferences.Get(PinKey + Server, null);
        if (_pin is not null) return null;
        _seen = null;
        _probing = true;
        try { using var _ = await _http.GetAsync(Server + "api/ping"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        finally { _probing = false; }
        return _seen is null
            ? throw new ApiException("Can't reach your PC. Make sure you're on your home Wi-Fi and the budget app is running in phone mode.")
            : Code(_seen);
    }

    /// <summary>The user confirmed the code matches: trust this certificate for this PC from now on.</summary>
    public void TrustServer()
    {
        _pin = _seen;
        Preferences.Set(PinKey + Server, _pin);
    }

    public async Task SignInAsync(string server, string userName, string password)
    {
        Server = NormalizeServer(server);
        if (_pin is null) throw new ApiException("Check the PC's security code first.");
        var body = new { userName, password, deviceName = $"{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}".Trim() };
        var res = await SendAsync(() => _http.PostAsJsonAsync(Server + "api/auth/login", body, Json), signingIn: true);
        var login = (await res.Content.ReadFromJsonAsync<LoginResponse>(Json))!;
        (_token, UserName) = (login.Token, login.UserName);
        await SecureStorage.SetAsync(TokenKey, login.Token);
        Preferences.Set(ServerKey, Server);
        Preferences.Set(UserKey, UserName);
    }

    public async Task SignOutAsync()
    {
        try { if (IsSignedIn) await SendAsync(() => Request(HttpMethod.Post, "api/auth/logout")); }
        catch { /* Signing out locally is what matters; the PC can also sign this phone out from Settings. */ }
        Forget();
    }

    public async Task<T> GetAsync<T>(string path)
    {
        var res = await SendAsync(() => Request(HttpMethod.Get, path));
        return res.StatusCode == HttpStatusCode.NoContent ? default! : (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    public async Task<T> PutAsync<T>(string path, object body)
    {
        var res = await SendAsync(() => Request(HttpMethod.Put, path, JsonContent.Create(body, options: Json)));
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    public Task PostAsync(string path, object body) => SendAsync(() => Request(HttpMethod.Post, path, JsonContent.Create(body, options: Json)));

    public Task DeleteAsync(string path) => SendAsync(() => Request(HttpMethod.Delete, path));

    public async Task<ReceiptDto> UploadReceiptAsync(int transactionId, Stream file, string fileName, string contentType)
    {
        var res = await SendAsync(() =>
        {
            var content = new StreamContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            var form = new MultipartFormDataContent { { content, "file", fileName } };
            return Request(HttpMethod.Post, $"api/transactions/{transactionId}/receipts", form);
        });
        return (await res.Content.ReadFromJsonAsync<ReceiptDto>(Json))!;
    }

    /// <summary>Downloads a receipt to the phone's cache so it can be opened in another app.</summary>
    public async Task<string> DownloadReceiptAsync(ReceiptDto r)
    {
        var res = await SendAsync(() => Request(HttpMethod.Get, r.Url));
        var path = Path.Combine(FileSystem.CacheDirectory, $"{r.Id}-{Path.GetFileName(r.FileName)}");
        await using var file = File.Create(path);
        await res.Content.CopyToAsync(file);
        return path;
    }

    Task<HttpResponseMessage> Request(HttpMethod method, string path, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, Server + path) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return _http.SendAsync(req);
    }

    async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send, bool signingIn = false)
    {
        HttpResponseMessage res;
        try { res = await send(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (_seen is not null && _pin is not null && !string.Equals(_seen, _pin, StringComparison.OrdinalIgnoreCase))
            {
                // A different certificate: the PC app was reinstalled or moved, or something is pretending to be the PC.
                Preferences.Remove(PinKey + Server);
                _pin = null;
                Forget();
                SignedOut?.Invoke();
                throw new ApiException("Your PC's security certificate has changed. Sign in again and check the security code against the PC's Settings page.");
            }
            throw new ApiException("Can't reach your PC. Make sure you're on your home Wi-Fi and the budget app is running in phone mode.");
        }

        if (res.IsSuccessStatusCode) return res;
        var detail = await ReadProblem(res);
        switch (res.StatusCode)
        {
            case HttpStatusCode.Unauthorized when signingIn:
                throw new ApiException(detail ?? "That user name or password isn't right.");
            case HttpStatusCode.Unauthorized:
                Forget();
                SignedOut?.Invoke();
                throw new ApiException("You've been signed out. Please sign in again.");
            case HttpStatusCode.Forbidden:
                throw new ApiException("Your PC only accepts connections from your home network.");
            default:
                throw new ApiException(detail ?? $"Something went wrong on the PC ({(int)res.StatusCode}).");
        }
    }

    static async Task<string?> ReadProblem(HttpResponseMessage res)
    {
        try
        {
            var text = await res.Content.ReadAsStringAsync();
            if (text.Length == 0) return null;
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("detail", out var d) ? d.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    void Forget()
    {
        _token = null;
        SecureStorage.Remove(TokenKey);
    }
}
