using Intibak.Core.Enums;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;
using Intibak.Core.Services;
using Intibak.Infrastructure.AI;

namespace Intibak.Tests;

public class InstitutionalMemoryTests
{
    [Fact]
    public void BuildDeterministicMatchId_ManyToOne_IsOrderIndependentAndSlugSafe()
    {
        string id1 = InstitutionalMemoryEntry.BuildDeterministicMatchId(
            "Karabük Üniversitesi", 2023, ["CAL289", "CAL 198"], "CME 2207");
        string id2 = InstitutionalMemoryEntry.BuildDeterministicMatchId(
            "karabuk", 2023, ["CAL198", "CAL289"], "CME2207");

        Assert.Equal("karabuk_2023_CAL198_CAL289__CME2207", id1);
        Assert.Equal(id1, id2);
    }

    [Fact]
    public void CreateUniversitySlug_NormalizesTurkishCharactersToFirestoreRegex()
    {
        Assert.Equal("karabuk", InstitutionalMemoryEntry.CreateUniversitySlug("Karabük Üniversitesi"));
        Assert.Equal("hitit_universitesi", InstitutionalMemoryEntry.CreateUniversitySlug("Hitit Üniversitesi"));
        Assert.Equal("izmir_yuksek_teknoloji", InstitutionalMemoryEntry.CreateUniversitySlug("İzmir Yüksek Teknoloji"));
    }

    [Fact]
    public void Stage0_LookupInstitutionalMemory_RecallsInstantMatchWithoutCallingAi()
    {
        var ruleEngine = new AdaptationRuleEngine();
        // AI çağrısı yapılırsa hata fırlatan sahte servislerle gerçekten AI çağrısı = 0 olduğunu kanıtla!
        var smart = new SmartEquivalencyService(new ThrowingSimilarityEngine(), new ThrowingLlmService(), ruleEngine);

        var memory = new List<InstitutionalMemoryEntry>
        {
            new()
            {
                MatchId = "karabuk_2023_CAL198_CAL289__CME2207",
                UniversitySlug = "karabuk",
                CurriculumYear = 2023,
                ExternalCourseCodes = ["CAL198", "CAL289"],
                DeuCourseCode = "CME 2207",
                Decision = "MUAF",
                LlmCoveragePercent = 92.0,
                ApprovedByUid = "uid-1",
                ApprovedByName = "Dr. Öğr. Üyesi Göksu Tüysüzoğlu",
                Notes = "Linear Algebra + Diff Eq birlikte CME 2207'yi tam kapsıyor."
            }
        };

        var deuCourses = new List<DeuCourse>
        {
            new() { Code = "CME 2207", Title = "Differential Equations and Linear Algebra", Semester = 3, TheoryHours = 4, PracticeHours = 0, LocalCredit = 4, Ects = 6 }
        };

        var studentCourses = new List<TranscriptCourse>
        {
            new() { CourseCode = "CAL289", CourseTitle = "Diff Eq", TheoryHours = 4, LocalCredit = 4, Ects = 5, RawGrade = "CB" },
            new() { CourseCode = "CAL198", CourseTitle = "Linear Algebra", TheoryHours = 4, LocalCredit = 4, Ects = 5, RawGrade = "AA" }
        };

        var hits = smart.LookupInstitutionalMemory(studentCourses, "Karabük Üniversitesi", 2023, memory, deuCourses, studentCgpa: 2.97);

        var hit = Assert.Single(hits);
        Assert.True(hit.FromInstitutionalMemory);
        Assert.Equal("CME 2207", hit.DeuCourse.Code);
        Assert.Equal(TriageTier.PrimaryCandidate, hit.Tier);
        Assert.Equal("BB", hit.RuleCheck.CalculatedDeuGrade); // Yeni öğrencinin notu canlı hesaplandı!
        Assert.Contains("Geçmiş Komisyon Kararı", hit.InstitutionalMemoryInfo);
    }

    private sealed class ThrowingSimilarityEngine : ISimilarityEngine
    {
        public Task<float[]> ComputeEmbeddingAsync(string text, string languageCode, CancellationToken ct = default)
            => throw new InvalidOperationException("Stage 0 hafıza varken Embedding çağrılmamalı!");
        public double ComputeCosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b) => 0;
    }

    private sealed class ThrowingLlmService : ILlmService
    {
        public Task<LlmCoverageAnalysis> AnalyzeTopicCoverageAsync(string t, string s, DeuCourse d, CancellationToken ct = default)
            => throw new InvalidOperationException("Stage 0 hafıza varken Gemini LLM çağrılmamalı!");
    }
}
