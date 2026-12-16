using Intibak.Core.Enums;
using Intibak.Core.Models;
using Intibak.Core.Services;

namespace Intibak.Tests;

public class GradeCalculatorTests
{
    private readonly GradeCalculator _calc = new();

    [Theory]
    [InlineData("AA", GradeCategory.LetterGraded)]
    [InlineData("cb", GradeCategory.LetterGraded)]
    [InlineData("FF", GradeCategory.LetterGraded)]
    [InlineData("B", GradeCategory.PassFail)]      // Kariyer Planlama: Başarılı!
    [InlineData("S", GradeCategory.PassFail)]
    [InlineData("YT", GradeCategory.PassFail)]
    [InlineData("BZ", GradeCategory.PassFail)]
    [InlineData("K", GradeCategory.PassFail)]
    [InlineData("DZ", GradeCategory.PassFail)]
    [InlineData("M", GradeCategory.Exempt)]
    [InlineData("MU", GradeCategory.Exempt)]
    [InlineData("85", GradeCategory.Numeric100)]
    [InlineData("72,5", GradeCategory.Numeric100)]
    [InlineData("??", GradeCategory.Unknown)]
    public void ClassifyGrade_RecognizesAllTurkishUniversityGradeFormats(string raw, GradeCategory expected)
    {
        Assert.Equal(expected, _calc.ClassifyGrade(raw));
    }

    [Theory]
    [InlineData("AA", 2.50, true, CourseEligibilityStatus.Eligible)]
    [InlineData("B", 1.50, true, CourseEligibilityStatus.Eligible)]        // Kariyer Planlama B -> GNO düşük olsa bile geçer
    [InlineData("S", 2.00, true, CourseEligibilityStatus.Eligible)]
    [InlineData("DC", 2.97, true, CourseEligibilityStatus.ConditionalEligible)]  // Şartlı geçer (GNO 2.97 >= 2.00)
    [InlineData("DC", 1.95, false, CourseEligibilityStatus.ExcludedConditionalLowGpa)]
    [InlineData("FF", 3.50, false, CourseEligibilityStatus.ExcludedFailed)]      // Başarısız FF ders
    [InlineData("BZ", 3.20, false, CourseEligibilityStatus.ExcludedFailed)]
    [InlineData("DZ", 3.20, false, CourseEligibilityStatus.ExcludedFailed)]
    public void IsPassingGrade_AppliesDeuCgpaAndPassFailRules(
        string rawGrade, double cgpa, bool expectedPass, CourseEligibilityStatus expectedStatus)
    {
        bool passed = _calc.IsPassingGrade(rawGrade, cgpa, out var status);

        Assert.Equal(expectedPass, passed);
        Assert.Equal(expectedStatus, status);
    }

    [Fact]
    public void CalculateCombinedDeuGrade_SampleCase_Cal198AA_Plus_Cal289CB_ReturnsBB()
    {
        // Örnek DEÜ komisyon N:1 hesabı:
        // CAL198 (AA=4.0, 4 kr) + CAL289 (CB=2.5, 4 kr) = 3.25 -> DEÜ komisyon kararı: BB
        var sources = new List<TranscriptCourse>
        {
            new() { CourseCode = "CAL198", CourseTitle = "Linear Algebra", LocalCredit = 4, Ects = 5, RawGrade = "AA" },
            new() { CourseCode = "CAL289", CourseTitle = "Differential Equations", LocalCredit = 4, Ects = 5, RawGrade = "CB" }
        };
        var target = new DeuCourse { Code = "CME 2207", Title = "Engineering Mathematics", LocalCredit = 4, Ects = 6 };

        var (grade, avg) = _calc.CalculateCombinedDeuGrade(sources, target);

        Assert.Equal(3.25, avg);
        Assert.Equal("BB", grade);
    }

    [Fact]
    public void CalculateCombinedDeuGrade_SampleCase_Cpe205BB_Plus_Cpe208CC_ReturnsCB()
    {
        // Örnek DEÜ komisyon N:1 hesabı:
        // CPE205 (BB=3.0) + CPE208 (CC=2.0) = 2.50 -> DEÜ komisyon kararı: CB
        var sources = new List<TranscriptCourse>
        {
            new() { CourseCode = "CPE205", CourseTitle = "Electric Circuits", LocalCredit = 3, Ects = 5, RawGrade = "BB" },
            new() { CourseCode = "CPE208", CourseTitle = "Electronics", LocalCredit = 3, Ects = 5, RawGrade = "CC" }
        };
        var target = new DeuCourse { Code = "CME 2203", Title = "Digital Logic & Circuits", LocalCredit = 4, Ects = 6 };

        var (grade, avg) = _calc.CalculateCombinedDeuGrade(sources, target);

        Assert.Equal(2.50, avg);
        Assert.Equal("CB", grade);
    }

    [Fact]
    public void CalculateCombinedDeuGrade_UnequalCredits_ComputesWeightedAverageCorrectly()
    {
        // (4 * 4.0 + 2 * 2.0) / 6 = 20 / 6 = 3.3333 -> BA
        var sources = new List<TranscriptCourse>
        {
            new() { CourseCode = "MAT101", CourseTitle = "Math I", LocalCredit = 4, Ects = 6, RawGrade = "AA" },
            new() { CourseCode = "MAT102", CourseTitle = "Math Lab", LocalCredit = 2, Ects = 3, RawGrade = "CC" }
        };
        var target = new DeuCourse { Code = "MAT 1001", Title = "Calculus", LocalCredit = 4, Ects = 6 };

        var (grade, avg) = _calc.CalculateCombinedDeuGrade(sources, target);

        Assert.Equal(3.3333, avg);
        Assert.Equal("BA", grade);
    }

    [Fact]
    public void CalculateCombinedDeuGrade_PassOnlyGradeInManyToOne_DoesNotDragAverageDown()
    {
        // B (Başarılı) notsuz dersi BB (3.0) ile N:1 birleşirse 0.0 olarak ortalamayı bozmamalı!
        var sources = new List<TranscriptCourse>
        {
            new() { CourseCode = "CPE201", CourseTitle = "Programming", LocalCredit = 3, Ects = 5, RawGrade = "BB" },
            new() { CourseCode = "CPE201L", CourseTitle = "Programming Lab", LocalCredit = 1, Ects = 2, RawGrade = "B" }
        };
        var target = new DeuCourse { Code = "CME 1212", Title = "Algorithms & Programming", LocalCredit = 4, Ects = 7 };

        var (grade, avg) = _calc.CalculateCombinedDeuGrade(sources, target);

        Assert.Equal(3.0, avg);
        Assert.Equal("BB", grade);
    }

    [Fact]
    public void CalculateCombinedDeuGrade_KariyerPlanlamaPassOnly_ReturnsSWithoutFakeLetterGrade()
    {
        var sources = new List<TranscriptCourse>
        {
            new() { CourseCode = "KRP101", CourseTitle = "Kariyer Planlama", LocalCredit = 0, Ects = 2, RawGrade = "B" }
        };
        var target = new DeuCourse
        {
            Code = "KRP 1001",
            Title = "Career Planning",
            LocalCredit = 0,
            Ects = 2,
            IsPassFailOnly = true
        };

        var (grade, avg) = _calc.CalculateCombinedDeuGrade(sources, target);

        Assert.Null(avg);
        Assert.Equal("S", grade);
    }

    [Fact]
    public void CalculateCombinedDeuGrade_Numeric100Scale_ConvertsViaYokFormula()
    {
        // YÖK: 1 + (85 - 30) * 3 / 70 = 3.36 -> BA
        var sources = new List<TranscriptCourse>
        {
            new() { CourseCode = "BM101", CourseTitle = "Algoritma", LocalCredit = 3, Ects = 5, RawGrade = "85" }
        };
        var target = new DeuCourse { Code = "CME 1211", Title = "Algorithms", LocalCredit = 3, Ects = 5 };

        var (grade, avg) = _calc.CalculateCombinedDeuGrade(sources, target);

        Assert.Equal(3.36, avg);
        Assert.Equal("BA", grade);
    }
}
