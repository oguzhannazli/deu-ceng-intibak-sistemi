namespace Intibak.Core.Enums;

/// <summary>
/// Öğrencinin DEÜ Bilgisayar Mühendisliği bölümüne geçiş türü.
/// </summary>
public enum TransferType
{
    YatayGecis,
    Dgs,
    Af,
    Cap,
    Yandal,
    Diger
}

/// <summary>
/// Transkriptteki bir ders notunun hangi notlandırma tipine ait olduğunu belirtir.
/// </summary>
public enum GradeCategory
{
    /// <summary>Klasik 4'lük harf notu (AA, BA, BB, CB, CC, DC, DD, FD, FF).</summary>
    LetterGraded,

    /// <summary>100'lük sayısal not (0 - 100 arası, YÖK dönüşüm tablosuyla çevrilir).</summary>
    Numeric100,

    /// <summary>Kariyer Planlama / Staj gibi notsuz Başarılı-Başarısız (B, S, P, G, YT / BZ, K, U, YZ).</summary>
    PassFail,

    /// <summary>Önceki kurumdan muaf alınmış ders (M, MU, EX).</summary>
    Exempt,

    /// <summary>Tanınmayan veya eksik not metni (manuel inceleme gerektirir).</summary>
    Unknown
}

/// <summary>
/// Bir transkript dersinin DEÜ intibak sürecine dahil edilip edilemeyeceğini gösterir.
/// </summary>
public enum CourseEligibilityStatus
{
    /// <summary>Doğrudan başarılı (AA-CC veya B/S/G/P/YT/MU) — intibak adayı olabilir.</summary>
    Eligible,

    /// <summary>Şartlı başarılı (DC/DD) ve öğrenci GNO >= 2.00 — intibak adayı olabilir.</summary>
    ConditionalEligible,

    /// <summary>Başarısız/Devamsız (FF, FD, DZ, NA, W, BZ, K, U, YZ) — otomatik elenir.</summary>
    ExcludedFailed,

    /// <summary>Şartlı başarılı (DC/DD) ancak öğrenci GNO < 2.00 — otomatik elenir.</summary>
    ExcludedConditionalLowGpa,

    /// <summary>Not metni çözümlenemedi — hoca düzenlemeli.</summary>
    RequiresManualCheck
}

/// <summary>
/// 3 kademeli akıllı eşleştirme triyaj bandı.
/// </summary>
public enum TriageTier
{
    /// <summary>Yeşil bant (>= %75 kapsam): Birincil eşdeğerlik adayı.</summary>
    PrimaryCandidate,

    /// <summary>Sarı bant (%50 - %74.9 kapsam): Sınırda, komisyon incelemesi önerilir.</summary>
    BorderlineReview,

    /// <summary>Gri bant (< %50 kapsam): Alakasız, birincil listeden gizlenir.</summary>
    Irrelevant
}

/// <summary>
/// Komisyon hocasının bir eşleştirme önerisine verdiği nihai karar.
/// </summary>
public enum EquivalencyDecision
{
    Pending,
    Approved,
    Rejected
}

/// <summary>
/// Kural motorunun ürettiği ihlalin şiddet düzeyi.
/// </summary>
public enum RuleViolationSeverity
{
    /// <summary>Kesin yönetmelik ihlali (ör. 1:N çifte sayım, FF ders) — onay butonu kilitlenir.</summary>
    HardBlock,

    /// <summary>Esnetilebilir uyarı (ör. saat/kredi farkı) — komisyon gerekçe notuyla (Override) onaylayabilir.</summary>
    Warning
}

/// <summary>
/// Deterministik DEÜ kural motoru tarafından üretilen standart ihlal kodları.
/// </summary>
public enum RuleViolationCode
{
    EmptySourceCourses,
    OneToManyForbidden,
    CourseNotEligible,
    LocalCreditDeficit,
    EctsDeficit,
    WeeklyHoursDeficit,
    PassFailToLetterGradedTarget,
    OverrideJustificationRequired
}

/// <summary>
/// Ders içeriğinin (syllabus) hangi veri kaynağından elde edildiğini gösterir.
/// </summary>
public enum SyllabusSource
{
    UploadedPdf,
    FirestoreCatalog,
    UniversityBolognaWeb,
    ManualEntry,
    Missing
}
