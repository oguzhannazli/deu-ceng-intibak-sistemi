using Intibak.Core.Enums;
using Intibak.Core.Models;

namespace Intibak.Core.Interfaces;

/// <summary>
/// Not ayrıştırma, YÖK 100'lük dönüşümü, B/S (notsuz başarılı) tespiti ve N:1 ağırlıklı not hesabı arayüzü.
/// </summary>
public interface IGradeCalculator
{
    GradeCategory ClassifyGrade(string? rawGrade);
    double? TryGetNumeric4Point(string? rawGrade);
    bool IsPassingGrade(string? rawGrade, double studentCgpa, out CourseEligibilityStatus status);
    string ConvertNumeric4PointToDeuLetter(double average4Point);

    /// <summary>
    /// 1:1 veya N:1 kaynak derslerin kredi ağırlıklı DEÜ harf notunu hesaplar.
    /// B/S gibi notsuz başarılı derslerin ortalamayı 0.0 olarak aşağı çekmesini engeller.
    /// </summary>
    (string? DeuGrade, double? WeightedAverage) CalculateCombinedDeuGrade(
        IReadOnlyList<TranscriptCourse> sourceCourses,
        DeuCourse targetDeuCourse);
}

/// <summary>
/// Deterministik DEÜ Muafiyet ve İntibak Mevzuat Kural Motoru arayüzü.
/// </summary>
public interface IAdaptationRuleEngine
{
    /// <summary>
    /// Aynı ders birden fazla kez alındıysa yalnızca en son (en güncel) kaydı tutar;
    /// eski tekrarları oturum hafızasına almadan doğrudan eler.
    /// </summary>
    IReadOnlyList<TranscriptCourse> DeduplicateLatestAttempts(
        IReadOnlyList<TranscriptCourse> rawTranscriptCourses);

    /// <summary>
    /// Tekilleştirilmiş transkript derslerinin uygunluğunu değerlendirir
    /// (FF/FD/DZ/BZ/K eleme, B/S notsuz başarılı kabul, DC/DD GNO >= 2.00 kontrolü).
    /// </summary>
    IReadOnlyDictionary<Guid, CourseEligibilityStatus> EvaluateTranscriptEligibility(
        IReadOnlyList<TranscriptCourse> transcriptCourses,
        double studentCgpa);

    /// <summary>
    /// Verilen 1:1 veya N:1 eşleşme adayını tüm DEÜ kurallarına (1:N kilidi, not, kredi, saat, AKTS, B/S) göre doğrular.
    /// </summary>
    RuleValidationResult ValidateMatch(
        IReadOnlyList<TranscriptCourse> sourceCourses,
        DeuCourse targetDeuCourse,
        double studentCgpa,
        IReadOnlyDictionary<Guid, CourseEligibilityStatus>? precomputedEligibility = null);

    /// <summary>
    /// Bir eşleşmeyi onaylar; kaynak dersleri IsConsumed=true ile kilitler (1:N koruması).
    /// </summary>
    EquivalencyMatch ApproveMatch(
        AdaptationSession session,
        IReadOnlyList<TranscriptCourse> sourceCourses,
        DeuCourse targetDeuCourse,
        string instructorName,
        bool isCommissionOverride = false,
        string? overrideJustification = null,
        string? commissionNotes = null);

    /// <summary>
    /// Onaylanmış bir eşleşmeyi geri alır ve kaynak derslerin 1:N kilidini serbest bırakır.
    /// </summary>
    bool RevokeMatch(AdaptationSession session, Guid matchId);

    /// <summary>
    /// Kapsam yüzdesine göre 3 kademeli triyaj bandını belirler (>=75 Yeşil, 50-74.9 Sarı, <50 Gri).
    /// </summary>
    TriageTier DetermineTriageTier(double coveragePercent);

    /// <summary>
    /// Bir dış ders için gelen DEÜ adaylarını sıralar; kapsam ve kredi şartını sağlayan birden fazla aday varsa
    /// yüksek AKTS/kredili DEÜ dersini (öğrenci lehine) #1 öneri olarak işaretler.
    /// </summary>
    IReadOnlyList<CandidateRecommendation> RankCandidatesWithHighCreditTieBreaker(
        IReadOnlyList<CandidateRecommendation> candidates);

    /// <summary>
    /// Onaylı DEÜ derslerinin toplam AKTS'sine göre 30 AKTS/yarıyıl kuralıyla intibak sınıfını ve yarıyılını hesaplar.
    /// </summary>
    PlacementResult CalculatePlacement(IEnumerable<EquivalencyMatch> approvedMatches);
}

/// <summary>
/// Aşama 1: Modüler anlamsal benzerlik motoru (Yerel ONNX BGE-Small / Multilingual SBERT).
/// Hocanın geri bildirimine uygun olarak ileride farklı modellerle tak-çalıştır değiştirilebilir.
/// </summary>
public interface ISimilarityEngine
{
    Task<float[]> ComputeEmbeddingAsync(string text, string languageCode, CancellationToken ct = default);
    double ComputeCosineSimilarity(ReadOnlySpan<float> vectorA, ReadOnlySpan<float> vectorB);
}

/// <summary>
/// Aşama 2: Top-3 aday için 14 haftalık derin konu kapsam analizi ve transkript JSON ayrıştırma arayüzü.
/// </summary>
public interface ILlmService
{
    Task<LlmCoverageAnalysis> AnalyzeTopicCoverageAsync(
        string externalCourseTitle,
        string externalSyllabus,
        DeuCourse targetDeuCourse,
        CancellationToken ct = default);
}

public sealed record LlmCoverageAnalysis(
    double CoveragePercent,
    List<string> MatchedTopics,
    List<string> MissingTopics,
    string Confidence,
    string ReasoningSummary
);
