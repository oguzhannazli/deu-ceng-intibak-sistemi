namespace Intibak.Infrastructure.Firebase;

/// <summary>
/// Firebase istemci yapılandırması.
/// Yalnızca herkese açık istemci Web API anahtarı ve ProjectId tutulur;
/// kesinlikle Admin / Service Account gizli anahtarı masaüstü uygulamasına gömülmez.
/// Güvenlik sunucu tarafında Firebase Auth JWT + firestore.rules ile sağlanır.
/// </summary>
public sealed class FirebaseOptions
{
    public required string ProjectId { get; init; }
    public required string WebApiKey { get; init; }
    public string DatabaseId { get; init; } = "(default)";

    public string FirestoreDocumentsBaseUrl =>
        $"https://firestore.googleapis.com/v1/projects/{ProjectId}/databases/{DatabaseId}/documents";
}

/// <summary>
/// Firebase Auth ile giriş yapan komisyon hocasının aktif oturum bilgileri.
/// </summary>
public sealed class AuthenticatedInstructor
{
    public required string Uid { get; init; }
    public required string Email { get; init; }
    public required string FullName { get; set; }
    public required string Title { get; set; }
    public required string Role { get; init; }
    public bool IsActive { get; init; }
    public required string IdToken { get; set; }
    public required string RefreshToken { get; set; }
    public DateTime ExpiresAtUtc { get; set; }

    public string DisplayLabel => string.IsNullOrWhiteSpace(Title) ? FullName : $"{Title} {FullName}";
    public bool IsTokenExpired => DateTime.UtcNow >= ExpiresAtUtc.AddMinutes(-2);
}
