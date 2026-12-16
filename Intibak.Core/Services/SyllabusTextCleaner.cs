using System.Text.RegularExpressions;

namespace Intibak.Core.Services;

/// <summary>
/// Ders içeriği ve haftalık konulardan sınav/quiz/vize/final gibi akademik olmayan idari satırları
/// temizleyerek Embedding (BGE-Small / SBERT) ve LLM 14 haftalık kapsam analizinin gürültüsünü önler.
/// </summary>
public static class SyllabusTextCleaner
{
    private static readonly Regex WeekPrefixRegex = new(
        @"^(?:W\d{1,2}|Week\s*\d{1,2}|\d{1,2}\.?\s*Hafta)\s*[:\-\.]?\s*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Yalnızca sınav / quiz / vize / final / ara sınav / bütünleme / değerlendirme içeren satırları yakalar.
    /// </summary>
    private static readonly Regex PureExamBoilerplateRegex = new(
        @"^(?:(?:\d{1,2}\s*)?(?:mid[\s\-]?term|final|vize|ara|genel|yarıyıl\s*sonu|bütünleme|quiz|kısa|make[\s\-]?up|re[\s\-]?sit|exam|exams|sınav|sınavı|sınavlar|değerlendirme|evaluation|review|genel\s*tekrar|studying\s*course\s*note|week|hafta|and|ve|\s|[/\-.,:&()0-9])+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ExamScheduleNoteRegex = new(
        @"(?:mid[\s\-]?term\s+exam\s+is\s+(?:done|given|held)|information\s+will\s+be\s+given\s+about\s+the\s+final\s+exam|a\s+survey\s+will\s+be\s+conducted)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TrailingExamTagRegex = new(
        @"(?:,|;|\s+and|\s+ve)?\s*\b(?:mid[\s\-]?term(?:\s+exam)?|final\s+exam|vize(?:\s+sınavı)?|ara\s+sınav|quiz)\b\.?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Haftalık konu listesinden saf sınav/quiz maddelerini çıkarır; gerçek konu içeren satırların
    /// sonundaki ", Mid-Term." gibi ekleri kırparak gerçek akademik konuyu korur.
    /// </summary>
    public static List<string> CleanWeeklyTopics(IEnumerable<string>? weeklyTopics)
    {
        if (weeklyTopics is null)
            return [];

        var cleaned = new List<string>();
        foreach (var raw in weeklyTopics)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string body = WeekPrefixRegex.Replace(raw.Trim(), string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(body))
                continue;

            if (IsNonAcademicExamLine(body))
                continue;

            // Satır gerçek konu içeriyor ama sonunda ", Mid-Term." gibi bir sınav eki varsa sadece onu kırp
            string stripped = TrailingExamTagRegex.Replace(body, string.Empty).Trim().TrimEnd(',', ';');
            if (string.IsNullOrWhiteSpace(stripped) || IsNonAcademicExamLine(stripped))
                continue;

            cleaned.Add(stripped);
        }

        return cleaned;
    }

    public static bool IsNonAcademicExamLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        string trimmed = text.Trim();
        if (ExamScheduleNoteRegex.IsMatch(trimmed))
            return true;

        return PureExamBoilerplateRegex.IsMatch(trimmed);
    }

    /// <summary>
    /// Embedding ve LLM karşılaştırması için temiz metin oluşturur:
    /// 1) Öncelik: Saf Ders İçeriği (syllabusText) + temizlenmiş Haftalık Konular (sınav/quiz hariç).
    /// 2) Yedek (Fallback): İçerik ve haftalık konular tamamen boşsa yalnızca o zaman 'objectives' kullanılır.
    /// </summary>
    public static (string ComparisonText, bool UsedObjectivesFallback) BuildAiComparisonText(
        string? title,
        string? syllabusContent,
        IEnumerable<string>? weeklyTopics,
        string? objectives)
    {
        var cleanTopics = CleanWeeklyTopics(weeklyTopics);
        string cleanContent = (syllabusContent ?? string.Empty).Trim();

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(title))
            parts.Add(title.Trim());

        bool hasRealContent = false;
        if (!string.IsNullOrWhiteSpace(cleanContent))
        {
            parts.Add(cleanContent);
            hasRealContent = true;
        }

        if (cleanTopics.Count > 0)
        {
            parts.Add("Topics: " + string.Join("; ", cleanTopics));
            hasRealContent = true;
        }

        if (hasRealContent)
            return (string.Join("\n", parts), false);

        // İçerik yoksa yedek olarak Dersin Amacı (objectives) kullanılır ve uyarı bayrağı true döner
        if (!string.IsNullOrWhiteSpace(objectives))
        {
            parts.Add(objectives.Trim());
            return (string.Join("\n", parts), true);
        }

        return (string.Join("\n", parts), false);
    }
}
