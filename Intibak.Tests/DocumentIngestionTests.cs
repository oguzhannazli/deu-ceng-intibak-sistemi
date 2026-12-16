using Intibak.Core.Enums;
using Intibak.Infrastructure.Documents;

namespace Intibak.Tests;

public class DocumentIngestionTests
{
    [Fact]
    public void KvkkRedactor_MasksTcknStudentIdNameEmailPhoneAndBarcode()
    {
        var redactor = new KvkkPiiRedactor();
        string raw = """
            T.C. Kimlik No: 12345678901
            Adı: Örnek Öğrenci
            Soyadı: Deneme
            Öğrenci No: 2021510099
            Doğum Tarihi: 01.01.2002
            E-posta: ogrenci@example.edu.tr
            Tel: 0532 123 45 67
            Barkod No: YOK9988776655AA
            CAL198  Linear Algebra  Z  İng.  4  0  4  5  AA  16  G
            """;

        var report = redactor.Redact(raw, "Örnek Öğrenci Deneme");

        Assert.True(report.IsKvkkSafe);
        Assert.True(report.MaskedCount >= 6);
        Assert.DoesNotContain("12345678901", report.RedactedText);
        Assert.DoesNotContain("2021510099", report.RedactedText);
        Assert.DoesNotContain("ogrenci@example.edu.tr", report.RedactedText);
        Assert.DoesNotContain("0532 123 45 67", report.RedactedText);
        Assert.DoesNotContain("YOK9988776655AA", report.RedactedText);
        // Ders satırı zarar görmeden korunmalı!
        Assert.Contains("CAL198", report.RedactedText);
        Assert.Contains("Linear Algebra", report.RedactedText);
    }

    [Fact]
    public async Task OptionalLocalPdf_WhenSampleEnvConfigured_ExtractsCoursesCgpaAndMasksPii()
    {
        string? transcriptPath = Environment.GetEnvironmentVariable("INTIBAK_SAMPLE_TRANSCRIPT_PDF");
        string? syllabusPath = Environment.GetEnvironmentVariable("INTIBAK_SAMPLE_SYLLABUS_PDF");

        if (string.IsNullOrWhiteSpace(transcriptPath) || !File.Exists(transcriptPath))
            return; // Makinede yerel örnek PDF tanımlı değilse testi güvenle atla

        var reader = new PdfDocumentReader();
        var parser = new TurkishTranscriptParser();

        var pdfResult = await reader.ReadAsync(transcriptPath);
        Assert.False(pdfResult.IsScannedImagePdf);

        var parsed = parser.Parse(pdfResult);

        Assert.True(parsed.DeduplicatedCourses.Count >= 10,
            $"Beklenen >= 10 ders, bulunan: {parsed.DeduplicatedCourses.Count}");
        Assert.False(string.IsNullOrWhiteSpace(parsed.DetectedUniversityName));
        Assert.True(parsed.KvkkReport.MaskedCount >= 2);

        if (!string.IsNullOrWhiteSpace(parsed.StudentDisplayNameLocalOnly))
        {
            Assert.DoesNotContain(parsed.StudentDisplayNameLocalOnly, parsed.KvkkReport.RedactedText, StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(syllabusPath) && File.Exists(syllabusPath))
        {
            var syllabusPdf = await reader.ReadAsync(syllabusPath);
            int attached = parser.AttachSyllabusFromPdf(parsed.DeduplicatedCourses, syllabusPdf);
            Assert.True(attached >= 3, $"Ders içerikleri PDF'inden en az 3 ders eşleşmeli, bulunan: {attached}");
        }
    }
}
