using Intibak.Core.Enums;
using Intibak.Core.Models;
using Intibak.Core.Services;

namespace Intibak.Tests;

public class AdaptationRuleEngineTests
{
    private readonly AdaptationRuleEngine _engine = new();

    [Fact]
    public void DeduplicateLatestAttempts_RepeatedCourse_KeepsOnlyLatestInMemory()
    {
        // Öğrenci aynı dersi önce FF alıp sonra CB ile geçmiş (boşluk farkı: "CPE 104" vs "CPE104").
        var rawRows = new List<TranscriptCourse>
        {
            new() { CourseCode = "CPE 104", CourseTitle = "Discrete Math", TermTaken = "2022-2023 Güz", AttemptOrder = 1, RawGrade = "FF" },
            new() { CourseCode = "MAT101", CourseTitle = "Calculus I", TermTaken = "2022-2023 Güz", AttemptOrder = 1, RawGrade = "BB" },
            new() { CourseCode = "CPE104", CourseTitle = "Discrete Math", TermTaken = "2023-2024 Güz", AttemptOrder = 2, RawGrade = "CB" }
        };

        var unique = _engine.DeduplicateLatestAttempts(rawRows);

        Assert.Equal(2, unique.Count);
        var discrete = Assert.Single(unique, c => c.CourseCode.Replace(" ", "") == "CPE104");
        Assert.Equal("CB", discrete.RawGrade);
        Assert.Equal(2, discrete.AttemptOrder);
    }

    [Fact]
    public void ApproveMatch_OneToManyAttempt_HardBlockedUntilRevoked()
    {
        var session = new AdaptationSession { StudentCgpa = 3.00 };
        var extCourse = new TranscriptCourse
        {
            CourseCode = "EE201",
            CourseTitle = "Circuits & Logic Systems",
            TheoryHours = 3,
            PracticeHours = 2,
            LocalCredit = 4,
            Ects = 6,
            RawGrade = "BA"
        };
        var deuLogic = new DeuCourse { Code = "CME 2201", Title = "Digital Logic Design", TheoryHours = 3, PracticeHours = 2, LocalCredit = 4, Ects = 6 };
        var deuCircuits = new DeuCourse { Code = "CME 1205", Title = "Electrical Circuits", TheoryHours = 3, PracticeHours = 0, LocalCredit = 3, Ects = 5 };

        // 1) İlk eşleşme onaylanır ve ders kilitlenir
        var match = _engine.ApproveMatch(session, [extCourse], deuLogic, "Dr. Göksu Tüysüzoğlu");
        Assert.True(extCourse.IsConsumed);
        Assert.Equal("CME 2201", extCourse.ConsumedByDeuCourseCode);

        // 2) Aynı dış dersi 2. bir DEÜ dersine (1:N) bağlamaya çalışınca KESİN ENGEL!
        var secondValidation = _engine.ValidateMatch([extCourse], deuCircuits, session.StudentCgpa);
        Assert.True(secondValidation.HasHardBlock);
        Assert.Contains(secondValidation.Violations, v => v.Code == RuleViolationCode.OneToManyForbidden);
        Assert.Throws<InvalidOperationException>(() =>
            _engine.ApproveMatch(session, [extCourse], deuCircuits, "Dr. Göksu Tüysüzoğlu"));

        // 3) Hoca önceki eşleşmeyi iptal ederse kilit açılır ve diğer derse aktarılabilir
        bool revoked = _engine.RevokeMatch(session, match.MatchId);
        Assert.True(revoked);
        Assert.False(extCourse.IsConsumed);

        var reassigned = _engine.ApproveMatch(session, [extCourse], deuCircuits, "Dr. Göksu Tüysüzoğlu");
        Assert.Equal(EquivalencyDecision.Approved, reassigned.Decision);
        Assert.Equal("CME 1205", extCourse.ConsumedByDeuCourseCode);
    }

    [Fact]
    public void ValidateMatch_FailedCourseFF_IsHardBlocked()
    {
        var session = new AdaptationSession { StudentCgpa = 2.97 };
        var failedCpe104 = new TranscriptCourse
        {
            CourseCode = "CPE104",
            CourseTitle = "Discrete Structures",
            TheoryHours = 3,
            PracticeHours = 0,
            LocalCredit = 3,
            Ects = 5,
            RawGrade = "FF"
        };
        var deuTarget = new DeuCourse { Code = "CME 1204", Title = "Discrete Math", TheoryHours = 3, PracticeHours = 0, LocalCredit = 3, Ects = 5 };

        var check = _engine.ValidateMatch([failedCpe104], deuTarget, session.StudentCgpa);

        Assert.True(check.HasHardBlock);
        Assert.Contains(check.Violations, v => v.Code == RuleViolationCode.CourseNotEligible);
        Assert.Throws<InvalidOperationException>(() =>
            _engine.ApproveMatch(session, [failedCpe104], deuTarget, "Dr. Göksu Tüysüzoğlu"));
    }

    [Fact]
    public void ApproveMatch_SampleTransferCase_Cpe103HourDeficit_RequiresOverrideJustification()
    {
        // Örnek komisyon istisnası: CPE103 (2+0, 2 kr, 6 AKTS) -> CME 1203 (2+2, 3 kr, 4 AKTS)
        var session = new AdaptationSession { StudentCgpa = 2.97 };
        var cpe103 = new TranscriptCourse
        {
            CourseCode = "CPE103",
            CourseTitle = "Introduction to Computer Engineering",
            TheoryHours = 2,
            PracticeHours = 0,
            LocalCredit = 2,
            Ects = 6,
            RawGrade = "BA"
        };
        var cme1203 = new DeuCourse
        {
            Code = "CME 1203",
            Title = "Introduction to Computer Engineering",
            TheoryHours = 2,
            PracticeHours = 2,
            LocalCredit = 3,
            Ects = 4
        };

        var check = _engine.ValidateMatch([cpe103], cme1203, session.StudentCgpa);

        Assert.False(check.HasHardBlock);
        Assert.True(check.RequiresCommissionOverride);
        Assert.Contains(check.Violations, v => v.Code == RuleViolationCode.WeeklyHoursDeficit);
        Assert.Contains(check.Violations, v => v.Code == RuleViolationCode.LocalCreditDeficit);

        // Gerekçesiz onay denemesi engellenir
        Assert.Throws<InvalidOperationException>(() =>
            _engine.ApproveMatch(session, [cpe103], cme1203, "Dr. Göksu Tüysüzoğlu"));

        // Gerekçeli Komisyon İstisnası (Override) ile onaylanır
        var approved = _engine.ApproveMatch(
            session,
            [cpe103],
            cme1203,
            "Dr. Göksu Tüysüzoğlu",
            isCommissionOverride: true,
            overrideJustification: "AKTS yeterli (6 >= 4) ve içerik %90 uyumlu, komisyon takdiri.");

        Assert.True(approved.IsCommissionOverride);
        Assert.Equal("BA", approved.CalculatedDeuGrade);
    }

    [Fact]
    public void RankCandidates_CombinedLogicAndCircuits_PrefersHigherCreditDeuCourseWhenBothQualify()
    {
        // Kullanıcı kuralı: Kredi/saat ve kapsam şartı ikisinde de sağlanıyorsa yüksek AKTS/kredili DEÜ dersi #1 önerilir!
        var combinedCourse = new TranscriptCourse
        {
            CourseCode = "EE201",
            CourseTitle = "Circuits & Logic Systems",
            TheoryHours = 3,
            PracticeHours = 2,
            LocalCredit = 4,
            Ects = 6,
            RawGrade = "BB"
        };

        var deuCircuits = new DeuCourse { Code = "CME 1205", Title = "Electrical Circuits", TheoryHours = 3, PracticeHours = 0, LocalCredit = 3, Ects = 5 };
        var deuLogic = new DeuCourse { Code = "CME 2201", Title = "Digital Logic Design", TheoryHours = 3, PracticeHours = 2, LocalCredit = 4, Ects = 6 };

        var candidates = new List<CandidateRecommendation>
        {
            new()
            {
                DeuCourse = deuCircuits,
                EmbeddingSimilarity = 0.86,
                LlmCoveragePercent = 86.0, // Kapsam 2 puan yüksek ama AKTS 5
                Tier = _engine.DetermineTriageTier(86.0),
                RuleCheck = _engine.ValidateMatch([combinedCourse], deuCircuits, 3.00)
            },
            new()
            {
                DeuCourse = deuLogic,
                EmbeddingSimilarity = 0.84,
                LlmCoveragePercent = 84.0, // İkisi de >= %75 Yeşil ve kredi tam -> AKTS 6 kazanmalı!
                Tier = _engine.DetermineTriageTier(84.0),
                RuleCheck = _engine.ValidateMatch([combinedCourse], deuLogic, 3.00)
            }
        };

        var ranked = _engine.RankCandidatesWithHighCreditTieBreaker(candidates);

        Assert.Equal("CME 2201", ranked[0].DeuCourse.Code);
        Assert.True(ranked[0].IsHighCreditAdvantageRecommended);
        Assert.Contains("Yüksek Kredi", ranked[0].RecommendationBadge);
        Assert.False(ranked[1].IsHighCreditAdvantageRecommended);
    }

    [Fact]
    public void RankCandidates_WhenOnlyOneQualifiesPrimaryTier_HigherCoverageWinsOverHigherCredit()
    {
        // Biri %85 (Yeşil), diğeri %55 (Sarı) ise yüksek kredili de olsa %55 olan %85'in önüne GEÇEMEZ!
        var ext = new TranscriptCourse
        {
            CourseCode = "EE201",
            CourseTitle = "Circuits Focused",
            TheoryHours = 3,
            PracticeHours = 2,
            LocalCredit = 4,
            Ects = 6,
            RawGrade = "BB"
        };
        var deuCircuits = new DeuCourse { Code = "CME 1205", Title = "Electrical Circuits", TheoryHours = 3, PracticeHours = 0, LocalCredit = 3, Ects = 5 };
        var deuLogic = new DeuCourse { Code = "CME 2201", Title = "Digital Logic Design", TheoryHours = 3, PracticeHours = 2, LocalCredit = 4, Ects = 6 };

        var candidates = new List<CandidateRecommendation>
        {
            new()
            {
                DeuCourse = deuLogic,
                EmbeddingSimilarity = 0.70,
                LlmCoveragePercent = 55.0, // Sarı (Sınırda)
                Tier = _engine.DetermineTriageTier(55.0),
                RuleCheck = _engine.ValidateMatch([ext], deuLogic, 3.00)
            },
            new()
            {
                DeuCourse = deuCircuits,
                EmbeddingSimilarity = 0.88,
                LlmCoveragePercent = 85.0, // Yeşil (Birincil)
                Tier = _engine.DetermineTriageTier(85.0),
                RuleCheck = _engine.ValidateMatch([ext], deuCircuits, 3.00)
            }
        };

        var ranked = _engine.RankCandidatesWithHighCreditTieBreaker(candidates);

        Assert.Equal("CME 1205", ranked[0].DeuCourse.Code);
        Assert.False(ranked[0].IsHighCreditAdvantageRecommended);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(29, 1, 1)]
    [InlineData(30, 1, 2)]
    [InlineData(60, 2, 3)]
    [InlineData(86, 2, 3)]   // Örnek Af başvurusu: 86 AKTS -> 2. Sınıf / 3. Yarıyıl
    [InlineData(120, 3, 5)]
    [InlineData(185, 4, 7)]
    [InlineData(240, 4, 8)]  // Tavan: 8. Yarıyıl
    public void CalculatePlacement_Applies30EctsPerSemesterRule(double ects, int expectedClass, int expectedSemester)
    {
        var matches = ects > 0
            ? new List<EquivalencyMatch>
            {
                new()
                {
                    DeuCourse = new DeuCourse { Code = "SUM", Title = "Approved Total", Ects = ects },
                    Decision = EquivalencyDecision.Approved
                }
            }
            : new List<EquivalencyMatch>();

        var placement = _engine.CalculatePlacement(matches);

        Assert.Equal(ects, placement.TotalApprovedDeuEcts);
        Assert.Equal(expectedClass, placement.AdaptedClassYear);
        Assert.Equal(expectedSemester, placement.AdaptedSemester);
    }

    [Fact]
    public void EndToEnd_SampleTransferCoreScenario_ValidatesAllRulesTogether()
    {
        // Örnek yatay geçiş transkriptindeki kritik senaryoları tek oturumda uçtan uca doğrula:
        // - Tekrar ders (eski FF elenir, yeni CC kalır)
        // - FF ders (CPE104) elenir
        // - DC şartlı geçer (CPE306, GNO 2.97 >= 2.00) geçer
        // - Kariyer Planlama (B) notsuz geçer
        // - N:1 CAL198 (AA) + CAL289 (CB) -> CME 2207 (BB)
        var rawTranscript = new List<TranscriptCourse>
        {
            new() { CourseCode = "CPE104", CourseTitle = "Discrete Structures", LocalCredit = 3, Ects = 5, TheoryHours = 3, RawGrade = "FF" },
            new() { CourseCode = "CPE306", CourseTitle = "Database Management", LocalCredit = 3, Ects = 6, TheoryHours = 3, PracticeHours = 2, RawGrade = "DC" },
            new() { CourseCode = "CAL198", CourseTitle = "Linear Algebra", LocalCredit = 4, Ects = 5, TheoryHours = 4, RawGrade = "AA" },
            new() { CourseCode = "CAL289", CourseTitle = "Differential Equations", LocalCredit = 4, Ects = 5, TheoryHours = 4, RawGrade = "CB" },
            new() { CourseCode = "KRP101", CourseTitle = "Kariyer Planlama", LocalCredit = 0, Ects = 2, TheoryHours = 1, RawGrade = "B" },
            new() { CourseCode = "PHY101", CourseTitle = "Physics I", AttemptOrder = 1, LocalCredit = 4, Ects = 6, TheoryHours = 3, PracticeHours = 2, RawGrade = "FF" },
            new() { CourseCode = "PHY101", CourseTitle = "Physics I", AttemptOrder = 2, LocalCredit = 4, Ects = 6, TheoryHours = 3, PracticeHours = 2, RawGrade = "CC" }
        };

        var session = new AdaptationSession
        {
            SourceUniversityName = "Karabük Üniversitesi",
            SourceUniversitySlug = "karabuk",
            CurriculumYear = 2023,
            StudentCgpa = 2.97,
            TranscriptCourses = _engine.DeduplicateLatestAttempts(rawTranscript).ToList()
        };

        // 7 satırdan PHY101 tekilleşti -> 6 benzersiz ders
        Assert.Equal(6, session.TranscriptCourses.Count);

        var eligibility = _engine.EvaluateTranscriptEligibility(session.TranscriptCourses, session.StudentCgpa);
        var cpe104 = session.TranscriptCourses.Single(c => c.CourseCode == "CPE104");
        var cpe306 = session.TranscriptCourses.Single(c => c.CourseCode == "CPE306");
        var cal198 = session.TranscriptCourses.Single(c => c.CourseCode == "CAL198");
        var cal289 = session.TranscriptCourses.Single(c => c.CourseCode == "CAL289");
        var krp101 = session.TranscriptCourses.Single(c => c.CourseCode == "KRP101");
        var phy101 = session.TranscriptCourses.Single(c => c.CourseCode == "PHY101");

        Assert.Equal(CourseEligibilityStatus.ExcludedFailed, eligibility[cpe104.RowId]);
        Assert.Equal(CourseEligibilityStatus.ConditionalEligible, eligibility[cpe306.RowId]);
        Assert.Equal(CourseEligibilityStatus.Eligible, eligibility[krp101.RowId]);
        Assert.Equal(CourseEligibilityStatus.Eligible, eligibility[phy101.RowId]);

        // Eşleştirmeleri onayla
        var mMath = _engine.ApproveMatch(session, [cal198, cal289],
            new DeuCourse { Code = "CME 2207", Title = "Engineering Mathematics", LocalCredit = 4, Ects = 6, TheoryHours = 4 },
            "Komisyon");
        var mDb = _engine.ApproveMatch(session, [cpe306],
            new DeuCourse { Code = "CME 3204", Title = "Database Management Systems", LocalCredit = 3, Ects = 6, TheoryHours = 3, PracticeHours = 2 },
            "Komisyon");
        var mKrp = _engine.ApproveMatch(session, [krp101],
            new DeuCourse { Code = "KRP 1001", Title = "Career Planning", LocalCredit = 0, Ects = 2, TheoryHours = 1, IsPassFailOnly = true },
            "Komisyon");
        var mPhy = _engine.ApproveMatch(session, [phy101],
            new DeuCourse { Code = "PHY 1101", Title = "Physics I", LocalCredit = 4, Ects = 6, TheoryHours = 3, PracticeHours = 2 },
            "Komisyon");

        Assert.Equal("BB", mMath.CalculatedDeuGrade);
        Assert.Equal("DC", mDb.CalculatedDeuGrade);
        Assert.Equal("S", mKrp.CalculatedDeuGrade);
        Assert.Equal("CC", mPhy.CalculatedDeuGrade);

        var placement = _engine.CalculatePlacement(session.Matches);
        Assert.Equal(20.0, placement.TotalApprovedDeuEcts); // 6 + 6 + 2 + 6
        Assert.Equal(1, placement.AdaptedClassYear);
        Assert.Equal(1, placement.AdaptedSemester);
    }
}
