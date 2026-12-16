using System.Globalization;
using Intibak.Core.Enums;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;

namespace Intibak.Core.Services;

/// <summary>
/// DEÜ Bilgisayar Mühendisliği Muafiyet ve İntibak Mevzuatı Deterministik Kural Motoru.
/// Yapay zekadan bağımsız, %100 matematiksel ve denetlenebilir kuralları uygular.
/// </summary>
public class AdaptationRuleEngine : IAdaptationRuleEngine
{
    public const double PrimaryTriageThreshold = 75.0;
    public const double BorderlineTriageThreshold = 50.0;
    public const double EctsPerSemester = 30.0;

    private readonly IGradeCalculator _gradeCalculator;

    public AdaptationRuleEngine(IGradeCalculator? gradeCalculator = null)
    {
        _gradeCalculator = gradeCalculator ?? new GradeCalculator();
    }

    /// <summary>
    /// Aynı ders birden fazla dönemde alındıysa yalnızca en son (en güncel) kaydı tutar;
    /// eski kayıtlar oturum hafızasına alınmadan temizlenir.
    /// </summary>
    public IReadOnlyList<TranscriptCourse> DeduplicateLatestAttempts(
        IReadOnlyList<TranscriptCourse> rawTranscriptCourses)
    {
        if (rawTranscriptCourses.Count == 0)
            return [];

        var latestByCode = new Dictionary<string, (TranscriptCourse Course, int Index)>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < rawTranscriptCourses.Count; i++)
        {
            var course = rawTranscriptCourses[i];
            var key = NormalizeCourseCode(course.CourseCode);

            if (!latestByCode.TryGetValue(key, out var existing))
            {
                latestByCode[key] = (course, i);
                continue;
            }

            // Daha yüksek AttemptOrder veya aynı AttemptOrder'da transkriptte daha sonra gelen kayıt kazanır.
            if (course.AttemptOrder > existing.Course.AttemptOrder ||
                (course.AttemptOrder == existing.Course.AttemptOrder && i > existing.Index))
            {
                latestByCode[key] = (course, i);
            }
        }

        // Orijinal transkript sırasını koruyarak tekil listeyi döndür.
        return latestByCode.Values
            .OrderBy(entry => entry.Index)
            .Select(entry => entry.Course)
            .ToList();
    }

    public IReadOnlyDictionary<Guid, CourseEligibilityStatus> EvaluateTranscriptEligibility(
        IReadOnlyList<TranscriptCourse> transcriptCourses,
        double studentCgpa)
    {
        var result = new Dictionary<Guid, CourseEligibilityStatus>(transcriptCourses.Count);

        foreach (var course in transcriptCourses)
        {
            _gradeCalculator.IsPassingGrade(course.RawGrade, studentCgpa, out var status);
            result[course.RowId] = status;
        }

        return result;
    }

    public RuleValidationResult ValidateMatch(
        IReadOnlyList<TranscriptCourse> sourceCourses,
        DeuCourse targetDeuCourse,
        double studentCgpa,
        IReadOnlyDictionary<Guid, CourseEligibilityStatus>? precomputedEligibility = null)
    {
        var violations = new List<RuleViolation>();

        if (sourceCourses.Count == 0)
        {
            violations.Add(new RuleViolation(
                RuleViolationCode.EmptySourceCourses,
                RuleViolationSeverity.HardBlock,
                "Eşleştirme için en az bir dış ders seçilmelidir."));

            return new RuleValidationResult { Violations = violations };
        }

        // 1) Kesin Yönetmelik Kilidi (HardBlock): 1:N çifte kullanım ve başarısız ders kontrolü
        foreach (var src in sourceCourses)
        {
            if (src.IsConsumed)
            {
                violations.Add(new RuleViolation(
                    RuleViolationCode.OneToManyForbidden,
                    RuleViolationSeverity.HardBlock,
                    $"'{src.CourseCode}' dersi zaten '{src.ConsumedByDeuCourseCode}' için kullanılmış (1:N çifte sayım yasaktır)."));
            }

            CourseEligibilityStatus eligibility;
            if (precomputedEligibility != null && precomputedEligibility.TryGetValue(src.RowId, out var cached))
            {
                eligibility = cached;
            }
            else
            {
                _gradeCalculator.IsPassingGrade(src.RawGrade, studentCgpa, out eligibility);
            }

            if (eligibility is not (CourseEligibilityStatus.Eligible or CourseEligibilityStatus.ConditionalEligible))
            {
                violations.Add(new RuleViolation(
                    RuleViolationCode.CourseNotEligible,
                    RuleViolationSeverity.HardBlock,
                    $"'{src.CourseCode}' ({src.RawGrade}) dersi muafiyet için uygun değil ({eligibility})."));
            }
        }

        // 2) Toplam kredi, saat ve AKTS hesabı (1:1 veya N:1)
        double totalCredit = Math.Round(sourceCourses.Sum(c => c.LocalCredit), 2);
        double totalEcts = Math.Round(sourceCourses.Sum(c => c.Ects), 2);
        int totalHours = sourceCourses.Sum(c => c.TotalWeeklyHours);

        // 3) Kredi / Saat / AKTS Kontrolü (Warning -> Komisyon gerekçeli istisna/override ile onaylayabilir)
        if (totalCredit + 0.001 < targetDeuCourse.LocalCredit)
        {
            violations.Add(new RuleViolation(
                RuleViolationCode.LocalCreditDeficit,
                RuleViolationSeverity.Warning,
                $"Yerel kredi eksik: {totalCredit:0.#} < {targetDeuCourse.LocalCredit:0.#} ({targetDeuCourse.Code})."));
        }

        if (totalEcts + 0.001 < targetDeuCourse.Ects)
        {
            violations.Add(new RuleViolation(
                RuleViolationCode.EctsDeficit,
                RuleViolationSeverity.Warning,
                $"AKTS eksik: {totalEcts:0.#} < {targetDeuCourse.Ects:0.#} ({targetDeuCourse.Code})."));
        }

        if (totalHours < targetDeuCourse.TotalWeeklyHours)
        {
            violations.Add(new RuleViolation(
                RuleViolationCode.WeeklyHoursDeficit,
                RuleViolationSeverity.Warning,
                $"Haftalık ders saati eksik: {totalHours} saat < {targetDeuCourse.TotalWeeklyHours} saat ({targetDeuCourse.FormattedHours})."));
        }

        // 4) Notsuz (B/S/M) -> Harf Notlu DEÜ Dersi bilgilendirme uyarısı
        bool allPassFailOrExempt = sourceCourses.All(c =>
            _gradeCalculator.ClassifyGrade(c.RawGrade) is GradeCategory.PassFail or GradeCategory.Exempt);

        if (allPassFailOrExempt && !targetDeuCourse.IsPassFailOnly)
        {
            violations.Add(new RuleViolation(
                RuleViolationCode.PassFailToLetterGradedTarget,
                RuleViolationSeverity.Warning,
                "Dış ders(ler) notsuz (B/S/M) geçilmiştir; DEÜ tablosuna harf notu üretilmeden 'S' (Muaf/Başarılı) olarak işlenir."));
        }

        // 5) DEÜ Harf Notu ve N:1 Ağırlıklı Ortalama Hesabı
        var (deuGrade, weightedAvg) = _gradeCalculator.CalculateCombinedDeuGrade(sourceCourses, targetDeuCourse);

        return new RuleValidationResult
        {
            Violations = violations,
            CalculatedDeuGrade = deuGrade,
            WeightedNumericAverage = weightedAvg,
            TotalSourceCredit = totalCredit,
            TotalSourceEcts = totalEcts,
            TotalSourceWeeklyHours = totalHours
        };
    }

    public EquivalencyMatch ApproveMatch(
        AdaptationSession session,
        IReadOnlyList<TranscriptCourse> sourceCourses,
        DeuCourse targetDeuCourse,
        string instructorName,
        bool isCommissionOverride = false,
        string? overrideJustification = null,
        string? commissionNotes = null)
    {
        var validation = ValidateMatch(sourceCourses, targetDeuCourse, session.StudentCgpa);

        if (validation.HasHardBlock)
        {
            var reasons = string.Join(" | ", validation.Violations
                .Where(v => v.Severity == RuleViolationSeverity.HardBlock)
                .Select(v => v.Message));
            throw new InvalidOperationException($"Kesin yönetmelik ihlali nedeniyle onaylanamaz: {reasons}");
        }

        if (validation.RequiresCommissionOverride)
        {
            if (!isCommissionOverride || string.IsNullOrWhiteSpace(overrideJustification))
            {
                throw new InvalidOperationException(
                    "Kredi/saat/AKTS veya not uyarısı bulunan eşleştirmeler yalnızca gerekçe notu girilerek komisyon istisnası (Override) ile onaylanabilir.");
            }
        }

        // 1:N kilidini devreye al — her kaynak dersi tüketildi olarak işaretle.
        foreach (var src in sourceCourses)
        {
            src.IsConsumed = true;
            src.ConsumedByDeuCourseCode = targetDeuCourse.Code;
        }

        var match = new EquivalencyMatch
        {
            DeuCourse = targetDeuCourse,
            SourceCourses = sourceCourses.ToList(),
            Decision = EquivalencyDecision.Approved,
            CalculatedDeuGrade = validation.CalculatedDeuGrade,
            WeightedNumericAverage = validation.WeightedNumericAverage,
            RuleCheckResult = validation,
            IsCommissionOverride = isCommissionOverride && validation.RequiresCommissionOverride,
            OverrideJustification = overrideJustification,
            CommissionNotes = commissionNotes,
            ApprovedByInstructor = instructorName,
            ApprovedAtUtc = DateTime.UtcNow
        };

        session.Matches.Add(match);
        return match;
    }

    public bool RevokeMatch(AdaptationSession session, Guid matchId)
    {
        var match = session.Matches.FirstOrDefault(m => m.MatchId == matchId);
        if (match is null)
            return false;

        // 1:N kilidini serbest bırak — dersler başka bir DEÜ eşleşmesinde tekrar kullanılabilir.
        foreach (var src in match.SourceCourses)
        {
            src.IsConsumed = false;
            src.ConsumedByDeuCourseCode = null;
        }

        session.Matches.Remove(match);
        return true;
    }

    public TriageTier DetermineTriageTier(double coveragePercent)
    {
        if (coveragePercent >= PrimaryTriageThreshold)
            return TriageTier.PrimaryCandidate;

        if (coveragePercent >= BorderlineTriageThreshold)
            return TriageTier.BorderlineReview;

        return TriageTier.Irrelevant;
    }

    /// <summary>
    /// Tek bir dış ders için birden fazla DEÜ adayı (ör. birleşik Logic+Circuits dersi) çıktığında
    /// sıralama ve Yüksek Kredi Avantajı eşitlik bozucu kuralını uygular.
    /// </summary>
    public IReadOnlyList<CandidateRecommendation> RankCandidatesWithHighCreditTieBreaker(
        IReadOnlyList<CandidateRecommendation> candidates)
    {
        if (candidates.Count == 0)
            return [];

        // Önce tüm rozetleri temizle
        foreach (var c in candidates)
        {
            c.IsHighCreditAdvantageRecommended = false;
            c.RecommendationBadge = null;
        }

        // Kapsam (>= %75 Yeşil) VE kredi/saat/AKTS şartlarını eksiksiz sağlayan uygun adaylar
        var fullyQualifiedPrimary = candidates
            .Where(c => c.Tier == TriageTier.PrimaryCandidate && c.RuleCheck.IsFullyCompliant)
            .ToList();

        var ranked = candidates
            .OrderBy(c => c.RuleCheck.HasHardBlock ? 1 : 0)                         // 1) Kesin engeli olmayanlar önce
            .ThenBy(c => (int)c.Tier)                                               // 2) Yeşil (0) -> Sarı (1) -> Gri (2)
            .ThenBy(c => c.RuleCheck.IsFullyCompliant ? 0 : 1)                      // 3) Kredi/saat/AKTS tam uyanlar önce
            .ThenByDescending(c =>
                c.Tier == TriageTier.PrimaryCandidate && c.RuleCheck.IsFullyCompliant
                    ? c.DeuCourse.Ects                                              // 4) EŞİTLİK BOZUCU: İkisi de uygun & kredi tam ise yüksek AKTS!
                    : 0.0)
            .ThenByDescending(c =>
                c.Tier == TriageTier.PrimaryCandidate && c.RuleCheck.IsFullyCompliant
                    ? c.DeuCourse.LocalCredit                                       // 5) AKTS de eşitse yüksek yerel kredi!
                    : 0.0)
            .ThenByDescending(c => c.EffectiveScorePercent)                         // 6) Diğer durumlarda en yüksek kapsam/benzerlik %
            .ToList();

        // Birden fazla aday kapsam + kredi şartını sağladıysa kazanan yüksek kredili adaya rozet tak
        if (fullyQualifiedPrimary.Count >= 2)
        {
            var winner = ranked[0];
            bool hasStrictlyHigherCredit = fullyQualifiedPrimary.Any(other =>
                other.DeuCourse.Code != winner.DeuCourse.Code &&
                (winner.DeuCourse.Ects > other.DeuCourse.Ects ||
                 (Math.Abs(winner.DeuCourse.Ects - other.DeuCourse.Ects) < 0.001 &&
                  winner.DeuCourse.LocalCredit > other.DeuCourse.LocalCredit)));

            if (hasStrictlyHigherCredit)
            {
                winner.IsHighCreditAdvantageRecommended = true;
                winner.RecommendationBadge = "Yüksek Kredi Avantajı (Önerilen)";
            }
        }

        return ranked;
    }

    public PlacementResult CalculatePlacement(IEnumerable<EquivalencyMatch> approvedMatches)
    {
        double totalDeuEcts = Math.Round(
            approvedMatches
                .Where(m => m.Decision == EquivalencyDecision.Approved)
                .Sum(m => m.DeuCourse.Ects),
            2);

        int completedSemesters = (int)Math.Floor(totalDeuEcts / EctsPerSemester);
        int adaptedSemester = Math.Clamp(completedSemesters + 1, 1, 8);
        int adaptedClassYear = (adaptedSemester + 1) / 2;

        string summary = $"{adaptedClassYear}. Sınıf / {adaptedSemester}. Yarıyıl (Onaylı Toplam: {totalDeuEcts:0.#} AKTS)";
        return new PlacementResult(totalDeuEcts, adaptedSemester, adaptedClassYear, summary);
    }

    private static string NormalizeCourseCode(string code)
        => string.Concat((code ?? string.Empty).Where(c => !char.IsWhiteSpace(c)))
                 .ToUpper(CultureInfo.InvariantCulture);
}
