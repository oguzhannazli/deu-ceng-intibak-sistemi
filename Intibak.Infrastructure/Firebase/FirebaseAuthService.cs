using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Intibak.Infrastructure.Firebase;

/// <summary>
/// Firebase Authentication REST istemcisi (Email/Password giriş + JWT Token yenileme + users/{uid} profil doğrulama).
/// </summary>
public sealed class FirebaseAuthService
{
    private readonly FirebaseOptions _options;
    private readonly HttpClient _http;

    public AuthenticatedInstructor? CurrentInstructor { get; private set; }

    public FirebaseAuthService(FirebaseOptions options, HttpClient? httpClient = null)
    {
        _options = options;
        _http = httpClient ?? new HttpClient();
    }

    public async Task<AuthenticatedInstructor> SignInWithEmailPasswordAsync(
        string email,
        string password,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("E-posta ve şifre boş bırakılamaz.");

        var signInUrl =
            $"https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key={Uri.EscapeDataString(_options.WebApiKey)}";

        var payload = new
        {
            email = email.Trim(),
            password,
            returnSecureToken = true
        };

        using var response = await _http.PostAsJsonAsync(signInUrl, payload, ct);
        var rawBody = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            var errCode = ExtractFirebaseErrorMessage(rawBody);
            throw new InvalidOperationException(MapFriendlyTurkishAuthError(errCode));
        }

        using var doc = JsonDocument.Parse(rawBody);
        var root = doc.RootElement;
        string uid = root.GetProperty("localId").GetString() ?? throw new InvalidOperationException("Kullanıcı UID alınamadı.");
        string idToken = root.GetProperty("idToken").GetString() ?? throw new InvalidOperationException("ID Token alınamadı.");
        string refreshToken = root.GetProperty("refreshToken").GetString() ?? string.Empty;
        int expiresInSec = int.TryParse(root.GetProperty("expiresIn").GetString(), out var sec) ? sec : 3600;

        // Firestore'dan users/{uid} komisyon profilini çek ve isActive kontrolü yap
        var profile = await FetchUserProfileAsync(uid, idToken, ct);
        if (!profile.IsActive)
        {
            throw new InvalidOperationException("Bu öğretim üyesi hesabı aktif değil. Bölüm yöneticisiyle iletişime geçiniz.");
        }

        CurrentInstructor = new AuthenticatedInstructor
        {
            Uid = uid,
            Email = email.Trim(),
            FullName = profile.FullName,
            Title = profile.Title,
            Role = profile.Role,
            IsActive = profile.IsActive,
            IdToken = idToken,
            RefreshToken = refreshToken,
            ExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresInSec)
        };

        return CurrentInstructor;
    }

    /// <summary>
    /// Aktif ID Token süresi dolmak üzereyse RefreshToken ile sessizce yeniler.
    /// </summary>
    public async Task<string> GetValidIdTokenAsync(CancellationToken ct = default)
    {
        if (CurrentInstructor is null)
            throw new InvalidOperationException("Önce Firebase ile giriş yapılmalıdır.");

        if (!CurrentInstructor.IsTokenExpired)
            return CurrentInstructor.IdToken;

        var refreshUrl =
            $"https://securetoken.googleapis.com/v1/token?key={Uri.EscapeDataString(_options.WebApiKey)}";

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = CurrentInstructor.RefreshToken
        });

        using var response = await _http.PostAsync(refreshUrl, content, ct);
        var rawBody = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Oturum süresi doldu; lütfen tekrar giriş yapınız.");

        using var doc = JsonDocument.Parse(rawBody);
        var root = doc.RootElement;
        CurrentInstructor.IdToken = root.GetProperty("id_token").GetString()!;
        CurrentInstructor.RefreshToken = root.GetProperty("refresh_token").GetString()!;
        int expiresIn = int.TryParse(root.GetProperty("expires_in").GetString(), out var sec) ? sec : 3600;
        CurrentInstructor.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn);

        return CurrentInstructor.IdToken;
    }

    public void SignOut()
    {
        CurrentInstructor = null;
    }

    private async Task<(string FullName, string Title, string Role, bool IsActive)> FetchUserProfileAsync(
        string uid, string idToken, CancellationToken ct)
    {
        var url = $"{_options.FirestoreDocumentsBaseUrl}/users/{Uri.EscapeDataString(uid)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                "Komisyon üyesi profili (users/{uid}) Firestore'da bulunamadı. Yöneticiden hesap yetkilendirmesi isteyiniz.");
        }

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var fields = doc.RootElement.GetProperty("fields");

        string fullName = GetStringField(fields, "fullName");
        string title = GetStringField(fields, "title");
        string role = GetStringField(fields, "role");
        bool isActive = fields.TryGetProperty("isActive", out var actEl) &&
                        actEl.TryGetProperty("booleanValue", out var bVal) &&
                        bVal.GetBoolean();

        return (fullName, title, role, isActive);
    }

    private static string GetStringField(JsonElement fields, string name)
        => fields.TryGetProperty(name, out var el) && el.TryGetProperty("stringValue", out var val)
            ? val.GetString() ?? string.Empty
            : string.Empty;

    private static string ExtractFirebaseErrorMessage(string rawBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString() ?? "UNKNOWN_ERROR";
            }
        }
        catch { }

        return "UNKNOWN_ERROR";
    }

    private static string MapFriendlyTurkishAuthError(string code) => code switch
    {
        "EMAIL_NOT_FOUND" or "INVALID_PASSWORD" or "INVALID_LOGIN_CREDENTIALS"
            => "E-posta veya şifre hatalı. Lütfen kontrol edip tekrar deneyiniz.",
        "INVALID_EMAIL"
            => "Geçerli bir e-posta adresi giriniz.",
        "USER_DISABLED"
            => "Bu kullanıcı hesabı devre dışı bırakılmıştır.",
        "TOO_MANY_ATTEMPTS_TRY_LATER"
            => "Çok fazla hatalı deneme yapıldı. Lütfen kısa bir süre sonra tekrar deneyiniz.",
        _ => $"Giriş başarısız ({code})."
    };
}
