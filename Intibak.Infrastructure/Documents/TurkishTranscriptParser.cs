using System.Globalization;
using System.Text.RegularExpressions;
using Intibak.Core.Enums;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;
using Intibak.Core.Services;

namespace Intibak.Infrastructure.Documents;

/// <summary>
/// Türkiye üniversitelerinin e-Devlet (YÖK) ve OBS transkript PDF satırlarını yerel olarak
/// TranscriptCourse nesnelerine ayrıştırır, KVKK maskelemesini üretir ve tekrar dersleri tekilleştirir.
/// </summary>
public sealed class TurkishTranscriptParser
{
    private static readonly Regex TermHeaderRegex = new(
        @"(20\d{2}\s*[-/]\s*20\d{2})\s*(Güz|Bahar|Yaz|Fall|Spring|Summer|Muafiyet|Exemption)[^\r\n]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CgpaRegex = new(
        @"(?:GNO|CGPA|Genel\s*(?:Not\s*)?Ortalaması?|AGNO)\s*(?:\([^)]*\))?\s*[:\-]?\s*([0-4][.,]\d{1,2})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex UniversityRegex = new(
        @"([A-ZÇĞİIÖŞÜ][A-ZÇĞİIÖŞÜa-zçğıiöşü\.\-\s]{2,70}(?:ÜN[İI]VERS[İI]TES[İI]|YÜKSEK\s+TEKNOLOJ[İI]\s+ENST[İI]TÜSÜ|UNIVERSITY))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex StudentFirstNameRegex = new(
        @"(?:^|\s)Adı\s*(?:\([^)]*\))?\s*[:\-]\s*([A-ZÇĞİÖŞÜa-zçğıöşü\s]{2,40}?)(?=\s{2,}|Soyadı|T\.C\.|Doğum|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex StudentLastNameRegex = new(
        @"(?:^|\s)Soyadı\s*(?:\([^)]*\))?\s*[:\-]\s*([A-ZÇĞİÖŞÜa-zçğıöşü\s]{2,40}?)(?=\s{2,}|T\.C\.|Doğum|Öğrenci|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// e-Devlet / OBS ders satırı kalıbı:
    /// Örn: "CAL198  Linear Algebra  Z  İng.  4  0  4  5  AA  16  G"
    /// veya: "CPE306  Database Management  Z  İng.  3  2  4  6  DC  6  SG"
    /// veya: "KRP101  Kariyer Planlama  Z  Tr.  1  0  0  2  B  0  G"
    /// </summary>
    private static readonly Regex CourseRowRegex = new(
        @"^(?<code1>[A-ZÇĞİÖŞÜ]{2,6}(?:\s*-?\s*\d{3,4}[A-Z]?))\s+(?<title>.+?)\s+(?:(?<status>[ZSMS])\s+)?(?:(?:İng\.?|Ing\.?|Tr\.?|Türkçe|English|Alm\.?|Fr\.?)\s+)?(?<t>\d{1,2})\s+(?<u>\d{1,2})\s+(?<uk>\d{1,2}(?:[.,]\d{1,2})?)\s+(?<akts>\d{1,2}(?:[.,]\d{1,2})?)\s+(?<grade>AA|BA|BB|CB|CC|DC|DD|FD|FF|DZ|BZ|BL|YT|YZ|NA|MU|EX|GE|NP|[BSPGKMWUF]|\d{1,3}(?:[.,]\d{1,2})?)(?:\s|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Daha sade transkript satırı kalıbı (T ve U sütunu olmayan, yalnızca Kredi + AKTS + Not olan okullar için):
    /// Örn: "MAT101  Calculus I  4.0  6.0  BB"
    /// </summary>
    private static readonly Regex SimpleCourseRowRegex = new(
        @"^(?<code1>[A-ZÇĞİÖŞÜ]{2,6}\s*-?\s*\d{3,4}[A-Z]?)\s+(?<title>[A-Za-zÇĞİÖŞÜçğıöşü0-9\-\(\)\/&,\.\s]{3,90}?)\s+(?<uk>\d{1,2}(?:[.,]\d{1,2})?)\s+(?<akts>\d{1,2}(?:[.,]\d{1,2})?)\s+(?<grade>AA|BA|BB|CB|CC|DC|DD|FD|FF|DZ|BZ|BL|YT|YZ|NA|MU|EX|GE|NP|[BSPGKMWUF]|\d{1,3})(?:\s|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly IAdaptationRuleEngine _ruleEngine;
    private readonly KvkkPiiRedactor _redactor;

    public TurkishTranscriptParser(
        IAdaptationRuleEngine? ruleEngine = null,
        KvkkPiiRedactor? redactor = null)
    {
        _ruleEngine = ruleEngine ?? new AdaptationRuleEngine();
        _redactor = redactor ?? new KvkkPiiRedactor();
    }

    public ParsedTranscriptResult Parse(PdfExtractionResult extraction)
    {
        string studentName = ExtractStudentNameLocalOnly(extraction.Lines);
        string university = ExtractUniversityName(extraction.Lines);
        double cgpa = ExtractFinalCgpa(extraction.FullText);

        var rawCourses = new List<TranscriptCourse>();
        string currentTerm = "Genel";
        int termCounter = 0;

        // Bir satırda sığmayan e-Devlet sütunlarını yakalamak için kayan pencere + satır taraması
        foreach (var rawLine in extraction.Lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            var termMatch = TermHeaderRegex.Match(line);
            if (termMatch.Success)
            {
                currentTerm = termMatch.Value.Trim();
                termCounter++;
                continue;
            }

            if (TryParseCourseLine(line, currentTerm, Math.Max(1, termCounter), out var course) && course is not null)
            {
                rawCourses.Add(course);
            }
        }

        // Kullanıcı kuralı: Tekrar alınan derslerde yalnızca EN SON dönemdeki kayıt hafızaya alınır!
        var deduplicated = _ruleEngine.DeduplicateLatestAttempts(rawCourses).ToList();
        var eligibility = _ruleEngine.EvaluateTranscriptEligibility(deduplicated, cgpa);
        var kvkkReport = _redactor.Redact(extraction.FullText, studentName);

        return new ParsedTranscriptResult(
            StudentDisplayNameLocalOnly: studentName,
            DetectedUniversityName: university,
            DetectedCgpa: cgpa,
            RawCourseCount: rawCourses.Count,
            DeduplicatedCourses: deduplicated,
            EligibilityMap: eligibility,
            KvkkReport: kvkkReport,
            RequiresOcr: extraction.IsScannedImagePdf && !extraction.UsedOcrFallback);
    }

    /// <summary>
    /// Öğrencinin yüklediği Ders İçerikleri PDF'inden ders koduna veya ders adına göre
    /// mevcut TranscriptCourse satırlarına syllabus metnini eşleştirir (CPE/CME kod kayması dahil).
    /// </summary>
    public int AttachSyllabusFromPdf(
        IList<TranscriptCourse> courses,
        PdfExtractionResult syllabusPdf)
    {
        if (courses.Count == 0 || string.IsNullOrWhiteSpace(syllabusPdf.FullText))
            return 0;

        // PDF metnini ders kodu başlıklarına göre bloklara böl
        var codeHeaderRegex = new Regex(
            @"(?m)^\s*(?:Ders\s*Kodu\s*[:\-]?\s*)?([A-ZÇĞİÖŞÜ]{2,6}\s*-?\s*\d{3,4}[A-Z]?)\b",
            RegexOptions.IgnoreCase);

        var matches = codeHeaderRegex.Matches(syllabusPdf.FullText);
        var blocks = new List<(string NormCode, string Text)>();

        for (int i = 0; i < matches.Count; i++)
        {
            int start = matches[i].Index;
            int end = i + 1 < matches.Count ? matches[i + 1].Index : syllabusPdf.FullText.Length;
            string code = NormalizeCode(matches[i].Groups[1].Value);
            string blockText = syllabusPdf.FullText[start..end].Trim();
            if (blockText.Length >= 40)
            {
                blocks.Add((code, blockText.Length > 8000 ? blockText[..8000] : blockText));
            }
        }

        int attached = 0;
        foreach (var course in courses)
        {
            string targetCode = NormalizeCode(course.CourseCode);

            // 1) Doğrudan kod eşleşmesi
            var exact = blocks.FirstOrDefault(b => b.NormCode == targetCode);
            if (!string.IsNullOrEmpty(exact.Text))
            {
                course.SyllabusText = exact.Text;
                course.SyllabusSource = SyllabusSource.UploadedPdf;
                attached++;
                continue;
            }

            // 2) Kod kayması fallback (ör. transkript CPE207, PDF CME207 -> ders adı metin içinde geçiyorsa eşle)
            string cleanTitle = course.CourseTitle.Trim();
            if (cleanTitle.Length >= 6)
            {
                var byTitle = blocks.FirstOrDefault(b =>
                    b.Text.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrEmpty(byTitle.Text))
                {
                    course.SyllabusText = byTitle.Text;
                    course.SyllabusSource = SyllabusSource.UploadedPdf;
                    attached++;
                }
            }
        }

        return attached;
    }

    private static bool TryParseCourseLine(string line, string term, int attemptOrder, out TranscriptCourse? course)
    {
        course = null;

        // Başlık veya özet satırlarını ele
        if (line.StartsWith("Ders", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Toplam", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("DNO", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("GNO", StringComparison.OrdinalIgnoreCase))
            return false;

        var m = CourseRowRegex.Match(line);
        if (m.Success)
        {
            string code = NormalizeDisplayCode(m.Groups["code1"].Value);
            string title = CleanTitle(m.Groups["title"].Value);
            if (title.Length < 2)
                return false;

            course = new TranscriptCourse
            {
                CourseCode = code,
                CourseTitle = title,
                TermTaken = term,
                AttemptOrder = attemptOrder,
                TheoryHours = ParseInt(m.Groups["t"].Value),
                PracticeHours = ParseInt(m.Groups["u"].Value),
                LocalCredit = ParseDouble(m.Groups["uk"].Value),
                Ects = ParseDouble(m.Groups["akts"].Value),
                RawGrade = m.Groups["grade"].Value.Trim().ToUpperInvariant(),
                SyllabusSource = SyllabusSource.Missing
            };
            return true;
        }

        var sm = SimpleCourseRowRegex.Match(line);
        if (sm.Success)
        {
            string code = NormalizeDisplayCode(sm.Groups["code1"].Value);
            string title = CleanTitle(sm.Groups["title"].Value);
            if (title.Length < 2)
                return false;

            double credit = ParseDouble(sm.Groups["uk"].Value);
            course = new TranscriptCourse
            {
                CourseCode = code,
                CourseTitle = title,
                TermTaken = term,
                AttemptOrder = attemptOrder,
                TheoryHours = (int)Math.Round(credit),
                PracticeHours = 0,
                LocalCredit = credit,
                Ects = ParseDouble(sm.Groups["akts"].Value),
                RawGrade = sm.Groups["grade"].Value.Trim().ToUpperInvariant(),
                SyllabusSource = SyllabusSource.Missing
            };
            return true;
        }

        return false;
    }

    private static string ExtractStudentNameLocalOnly(List<string> lines)
    {
        string first = string.Empty;
        string last = string.Empty;

        foreach (var line in lines.Take(200))
        {
            if (line.Length < 4) continue; // Dikey barkod tek hane satırlarını atla

            if (string.IsNullOrEmpty(first))
            {
                var mf = StudentFirstNameRegex.Match(line);
                if (mf.Success) first = CleanExtractedName(mf.Groups[1].Value);
            }

            if (string.IsNullOrEmpty(last))
            {
                var ml = StudentLastNameRegex.Match(line);
                if (ml.Success) last = CleanExtractedName(ml.Groups[1].Value);
            }

            if (!string.IsNullOrEmpty(first) && !string.IsNullOrEmpty(last))
                break;
        }

        return $"{first} {last}".Trim();
    }

    private static string CleanExtractedName(string raw)
    {
        // e-Devlet sağ/sol dikey barkod tek hane rakam kalıntılarını temizle (ör. "UMUT  1" -> "UMUT")
        string cleaned = Regex.Replace(raw.Trim(), @"\s+\d{1,2}$", "").Trim();
        return Regex.Replace(cleaned, @"\s{2,}", " ");
    }

    private static string ExtractUniversityName(List<string> lines)
    {
        // e-Devlet dikey barkod satırları ilk 60+ satırı doldurabildiği için ilk 200 satırı tara
        string? englishFallback = null;
        foreach (var line in lines.Take(200))
        {
            if (line.Length < 6 || line.StartsWith("***", StringComparison.Ordinal))
                continue;

            var m = UniversityRegex.Match(line);
            if (!m.Success)
                continue;

            string candidate = Regex.Replace(m.Groups[1].Value.Trim(), @"\s{2,}", " ");
            candidate = Regex.Replace(candidate, @"^(?:T\.?\s*C\.?\s*|\()", "", RegexOptions.IgnoreCase).Trim(' ', '(', ')');

            if (candidate.Contains("TARAFINDAN", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("GENERATED", StringComparison.OrdinalIgnoreCase))
                continue;

            if (candidate.Contains("ÜNİVERSİTE", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("UNIVERSITE", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("ENSTİTÜSÜ", StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }

            englishFallback ??= candidate;
        }

        return englishFallback ?? string.Empty;
    }

    private static double ExtractFinalCgpa(string fullText)
    {
        var matches = CgpaRegex.Matches(fullText);
        if (matches.Count == 0)
            return 0.0;

        // Transkriptteki en son GNO değeri öğrencinin güncel genel ortalamasıdır.
        var lastVal = matches[^1].Groups[1].Value;
        return ParseDouble(lastVal);
    }

    private static string NormalizeDisplayCode(string raw)
        => Regex.Replace(raw.Trim().ToUpperInvariant(), @"\s+", " ");

    private static string NormalizeCode(string raw)
        => Regex.Replace(raw.Trim().ToUpperInvariant(), @"[\s\-]+", "");

    private static string CleanTitle(string raw)
        => Regex.Replace(raw.Trim(), @"\s{2,}", " ");

    private static int ParseInt(string s)
        => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static double ParseDouble(string s)
        => double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0.0;
}

public sealed record ParsedTranscriptResult(
    string StudentDisplayNameLocalOnly,
    string DetectedUniversityName,
    double DetectedCgpa,
    int RawCourseCount,
    List<TranscriptCourse> DeduplicatedCourses,
    IReadOnlyDictionary<Guid, CourseEligibilityStatus> EligibilityMap,
    KvkkRedactionReport KvkkReport,
    bool RequiresOcr
);
