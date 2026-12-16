using System.Globalization;
using Intibak.Core.Enums;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;

namespace Intibak.Core.Services;

/// <summary>
/// DEÜ 4'lük harf notu, YÖK 100'lük dönüşümü, Kariyer Planlama/Staj gibi notsuz (B/S) dersler
/// ve N:1 kredi ağırlıklı ortalama hesabını yapan deterministik not motoru.
/// </summary>
public class GradeCalculator : IGradeCalculator
{
    private static readonly Dictionary<string, double> TurkishLetterPoints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AA"] = 4.00,
        ["BA"] = 3.50,
        ["BB"] = 3.00,
        ["CB"] = 2.50,
        ["CC"] = 2.00,
        ["DC"] = 1.50,
        ["DD"] = 1.00,
        ["FD"] = 0.50,
        ["FF"] = 0.00
    };

    /// <summary>
    /// Kariyer Planlama, Staj vb. notsuz başarılı (Pass) not kodları.
    /// NOT: Türkiye üniversitelerinde tek harf "B" = Başarılı (Pass) demektir; sayısal ortalama hesabına girmez.
    /// </summary>
    private static readonly HashSet<string> PassOnlyGrades = new(StringComparer.OrdinalIgnoreCase)
    {
        "B", "BL", "S", "P", "G", "GE", "YT", "BASARILI", "BAŞARILI", "PASS", "SATISFACTORY"
    };

    /// <summary>Notsuz başarısız / devamsız / çekilmiş (Fail/Withdraw) not kodları.</summary>
    private static readonly HashSet<string> FailOnlyGrades = new(StringComparer.OrdinalIgnoreCase)
    {
        "BZ", "K", "U", "YZ", "DZ", "NA", "W", "NP", "F",
        "BASARISIZ", "BAŞARISIZ", "KALDI", "UNSATISFACTORY", "DEVAMSIZ"
    };

    /// <summary>Önceki kurumdan muaf alınmış ders kodları.</summary>
    private static readonly HashSet<string> ExemptGrades = new(StringComparer.OrdinalIgnoreCase)
    {
        "M", "MU", "EX", "MUAF"
    };

    private static string Normalize(string? rawGrade)
        => (rawGrade ?? string.Empty).Trim().ToUpper(CultureInfo.InvariantCulture);

    public GradeCategory ClassifyGrade(string? rawGrade)
    {
        var g = Normalize(rawGrade);
        if (string.IsNullOrEmpty(g))
            return GradeCategory.Unknown;

        if (TurkishLetterPoints.ContainsKey(g))
            return GradeCategory.LetterGraded;

        if (PassOnlyGrades.Contains(g) || FailOnlyGrades.Contains(g))
            return GradeCategory.PassFail;

        if (ExemptGrades.Contains(g))
            return GradeCategory.Exempt;

        if (TryParseNumeric100(g, out _))
            return GradeCategory.Numeric100;

        return GradeCategory.Unknown;
    }

    public double? TryGetNumeric4Point(string? rawGrade)
    {
        var g = Normalize(rawGrade);
        if (TurkishLetterPoints.TryGetValue(g, out var point))
            return point;

        if (TryParseNumeric100(g, out var score100))
            return Convert100ToYok4Point(score100);

        return null;
    }

    public bool IsPassingGrade(string? rawGrade, double studentCgpa, out CourseEligibilityStatus status)
    {
        var g = Normalize(rawGrade);
        var category = ClassifyGrade(g);

        switch (category)
        {
            case GradeCategory.LetterGraded:
                if (g is "AA" or "BA" or "BB" or "CB" or "CC")
                {
                    status = CourseEligibilityStatus.Eligible;
                    return true;
                }

                if (g is "DC" or "DD")
                {
                    if (studentCgpa >= 2.00)
                    {
                        status = CourseEligibilityStatus.ConditionalEligible;
                        return true;
                    }

                    status = CourseEligibilityStatus.ExcludedConditionalLowGpa;
                    return false;
                }

                // FD, FF
                status = CourseEligibilityStatus.ExcludedFailed;
                return false;

            case GradeCategory.PassFail:
                if (PassOnlyGrades.Contains(g))
                {
                    status = CourseEligibilityStatus.Eligible;
                    return true;
                }

                status = CourseEligibilityStatus.ExcludedFailed;
                return false;

            case GradeCategory.Exempt:
                status = CourseEligibilityStatus.Eligible;
                return true;

            case GradeCategory.Numeric100:
                if (TryParseNumeric100(g, out var score100))
                {
                    // 100'lük sistemde 60 ve üzeri doğrudan geçer; 50-59 şartlı (GNO >= 2.00); < 50 başarısız.
                    if (score100 >= 60.0)
                    {
                        status = CourseEligibilityStatus.Eligible;
                        return true;
                    }
                    if (score100 >= 50.0)
                    {
                        if (studentCgpa >= 2.00)
                        {
                            status = CourseEligibilityStatus.ConditionalEligible;
                            return true;
                        }
                        status = CourseEligibilityStatus.ExcludedConditionalLowGpa;
                        return false;
                    }
                }

                status = CourseEligibilityStatus.ExcludedFailed;
                return false;

            default:
                status = CourseEligibilityStatus.RequiresManualCheck;
                return false;
        }
    }

    /// <summary>
    /// 4'lük sistemdeki ortalama puanı DEÜ harf notuna çevirir.
    /// Umut Taşkıran gerçek DEÜ komisyon verisiyle doğrulandı:
    /// CAL198 (AA=4.0) + CAL289 (CB=2.5) = 3.25 -> BB ; CPE205 (BB=3.0) + CPE208 (CC=2.0) = 2.50 -> CB.
    /// </summary>
    public string ConvertNumeric4PointToDeuLetter(double average4Point)
    {
        var avg = Math.Round(average4Point, 4);

        if (avg > 3.75) return "AA";
        if (avg > 3.25) return "BA";
        if (avg > 2.75) return "BB";
        if (avg > 2.25) return "CB";
        if (avg > 1.75) return "CC";
        if (avg > 1.25) return "DC";
        if (avg > 0.75) return "DD";
        if (avg > 0.25) return "FD";
        return "FF";
    }

    /// <summary>
    /// 1:1 veya N:1 eşleşmelerde kredi ağırlıklı DEÜ harf notunu hesaplar.
    /// B/S/M gibi notsuz dersler sayısal ortalamaya 0.0 olarak KATILMAZ (ortalama koruması).
    /// </summary>
    public (string? DeuGrade, double? WeightedAverage) CalculateCombinedDeuGrade(
        IReadOnlyList<TranscriptCourse> sourceCourses,
        DeuCourse targetDeuCourse)
    {
        if (sourceCourses.Count == 0)
            return (null, null);

        // Hedef DEÜ dersi zaten notsuz (Kariyer Planlama / Staj gibi) ise sonuç doğrudan S (Başarılı).
        if (targetDeuCourse.IsPassFailOnly)
            return ("S", null);

        var numericEntries = new List<(double Weight, double Point)>();
        bool hasPassOrExempt = false;

        foreach (var course in sourceCourses)
        {
            var category = ClassifyGrade(course.RawGrade);

            if (category is GradeCategory.PassFail or GradeCategory.Exempt)
            {
                hasPassOrExempt = true;
                continue; // Notsuz ders sayısal ortalamaya 0.0 olarak katılmaz!
            }

            var point = TryGetNumeric4Point(course.RawGrade);
            if (point.HasValue)
            {
                // Öncelik yerel kredi ağırlığı; yerel kredi 0 girildiyse AKTS; o da 0 ise eşit ağırlık (1.0).
                double weight = course.LocalCredit > 0
                    ? course.LocalCredit
                    : (course.Ects > 0 ? course.Ects : 1.0);

                numericEntries.Add((weight, point.Value));
            }
        }

        // Tüm kaynak dersler notsuz (B/S/M) ise sahte harf notu uydurulmaz -> S/M döner.
        if (numericEntries.Count == 0)
            return hasPassOrExempt ? ("S", null) : (null, null);

        double totalWeight = numericEntries.Sum(e => e.Weight);
        double weightedSum = numericEntries.Sum(e => e.Weight * e.Point);
        double weightedAvg = Math.Round(weightedSum / totalWeight, 4);

        string letter = ConvertNumeric4PointToDeuLetter(weightedAvg);
        return (letter, weightedAvg);
    }

    private static bool TryParseNumeric100(string normalizedGrade, out double score)
    {
        // Hem nokta hem virgül ondalık ayracını destekle (ör. "82.5" veya "82,5").
        var canonical = normalizedGrade.Replace(',', '.');
        if (double.TryParse(canonical, NumberStyles.Float, CultureInfo.InvariantCulture, out score))
            return score >= 0.0 && score <= 100.0;

        score = 0;
        return false;
    }

    /// <summary>
    /// YÖK resmi 100'lük -> 4'lük doğrusal dönüşüm formülü (30 -> 1.00, 100 -> 4.00).
    /// </summary>
    private static double Convert100ToYok4Point(double score100)
    {
        if (score100 < 30.0)
            return 0.0;

        double yok4 = 1.0 + ((score100 - 30.0) * 3.0 / 70.0);
        return Math.Clamp(Math.Round(yok4, 2), 0.0, 4.0);
    }
}
