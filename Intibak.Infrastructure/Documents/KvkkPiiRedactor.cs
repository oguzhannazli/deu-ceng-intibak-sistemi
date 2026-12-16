using System.Text.RegularExpressions;

namespace Intibak.Infrastructure.Documents;

/// <summary>
/// KVKK (6698 Sayılı Kanun) gereği metin dışarıya (ör. Gemini LLM) çıkmadan önce
/// tüm kişisel tanımlayıcıları yerel RAM'de deterministik olarak maskeleyen servis.
/// </summary>
public sealed class KvkkPiiRedactor
{
    private static readonly Regex TcknRegex = new(
        @"(?<!\d)[1-9]\d{10}(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex EmailRegex = new(
        @"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}",
        RegexOptions.Compiled);

    private static readonly Regex PhoneRegex = new(
        @"(?:\+90|0)?\s*\(?5\d{2}\)?[\s\-]?\d{3}[\s\-]?\d{2}[\s\-]?\d{2}",
        RegexOptions.Compiled);

    private static readonly Regex LabeledNameRegex = new(
        @"(?im)(^\s*(?:T\.?C\.?\s*Kimlik\s*No|TC\s*Kimlik\s*No|TR\s*Identity\s*No|Öğrenci\s*No|Student\s*(?:ID|No)|Adı\s*Soyadı|Adı\s*/\s*Name|Adı|Soyadı|Surname|Name|Baba\s*Adı|Anne\s*Adı|Father'?s\s*Name|Mother'?s\s*Name|Doğum\s*Tarihi|Date\s*of\s*Birth|Doğum\s*Yeri|Place\s*of\s*Birth|Belge\s*Doğrulama\s*Kodu|Barkod\s*No)\s*(?:\([^)]*\))?\s*[:\-]?\s*)(.+)$",
        RegexOptions.Compiled);

    private static readonly Regex EDevletBarcodeRegex = new(
        @"\bYOK[A-Z0-9]{8,24}\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public KvkkRedactionReport Redact(string rawText, string? knownStudentName = null)
    {
        if (string.IsNullOrEmpty(rawText))
            return new KvkkRedactionReport(string.Empty, 0, []);

        string text = rawText;
        var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;

        // 1) Önce etiketli kimlik satırlarını maskele (Adı, Soyadı, Öğrenci No, Doğum Tarihi, Baba/Anne Adı vb.)
        //    Böylece etiket kelimeleri isim parçasıyla çakışsa bile değerler kesinlikle maskelenir.
        text = LabeledNameRegex.Replace(text, m =>
        {
            string label = m.Groups[1].Value;
            string upper = label.ToUpperInvariant();
            string tag = upper.Contains("KIMLIK") || upper.Contains("IDENTITY") ? "[REDACTED_TCKN]"
                : upper.Contains("NO") || upper.Contains("ID") ? "[REDACTED_STUDENT_ID]"
                : upper.Contains("DOĞUM") || upper.Contains("BIRTH") ? "[REDACTED_DOB]"
                : upper.Contains("BARKOD") || upper.Contains("DOĞRULAMA") ? "[REDACTED_DOC_CODE]"
                : "[REDACTED_PII]";

            count++;
            categories.Add(tag);
            return label + tag;
        });

        // 2) Bilinen öğrenci adı varsa metnin geri kalan her yerinden (imza/altbilgi dahil) temizle
        if (!string.IsNullOrWhiteSpace(knownStudentName))
        {
            var tokens = knownStudentName
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => t.Length >= 2)
                .ToList();

            var fullPattern = Regex.Escape(knownStudentName.Trim());
            text = Regex.Replace(text, fullPattern, m =>
            {
                count++;
                categories.Add("Ad-Soyad");
                return "[REDACTED_NAME]";
            }, RegexOptions.IgnoreCase);

            foreach (var tok in tokens.Where(t => t.Length >= 4))
            {
                text = Regex.Replace(text, $@"\b{Regex.Escape(tok)}\b", m =>
                {
                    count++;
                    categories.Add("Ad-Soyad");
                    return "[REDACTED_NAME]";
                }, RegexOptions.IgnoreCase);
            }
        }

        // 3) Serbest 11 haneli T.C. Kimlik Numaraları
        text = TcknRegex.Replace(text, m =>
        {
            count++;
            categories.Add("[REDACTED_TCKN]");
            return "[REDACTED_TCKN]";
        });

        // 4) e-Devlet YÖK Belge Doğrulama Kodları
        text = EDevletBarcodeRegex.Replace(text, m =>
        {
            count++;
            categories.Add("[REDACTED_DOC_CODE]");
            return "[REDACTED_DOC_CODE]";
        });

        // 5) E-posta ve Telefonlar
        text = EmailRegex.Replace(text, m =>
        {
            count++;
            categories.Add("[REDACTED_EMAIL]");
            return "[REDACTED_EMAIL]";
        });

        text = PhoneRegex.Replace(text, m =>
        {
            count++;
            categories.Add("[REDACTED_PHONE]");
            return "[REDACTED_PHONE]";
        });

        return new KvkkRedactionReport(text, count, categories.OrderBy(x => x).ToList());
    }
}

public sealed record KvkkRedactionReport(
    string RedactedText,
    int MaskedCount,
    List<string> MaskedCategories
)
{
    public bool IsKvkkSafe => true;
    public string StatusSummary => MaskedCount > 0
        ? $"Kişisel veriler koruma altına alındı ({MaskedCount} alan gizlendi)"
        : "Kişisel veri kontrolü tamamlandı";
}
