using Intibak.Core.Enums;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;
using Intibak.Core.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Intibak.Infrastructure.Export;

/// <summary>
/// İmzaya hazır resmi DEÜ Bilgisayar Mühendisliği İntibak Karar Raporu PDF üreticisi (QuestPDF).
/// </summary>
public sealed class DeuPdfExporter
{
    private readonly IAdaptationRuleEngine _ruleEngine;

    static DeuPdfExporter()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public DeuPdfExporter(IAdaptationRuleEngine? ruleEngine = null)
    {
        _ruleEngine = ruleEngine ?? new AdaptationRuleEngine();
    }

    public void Export(AdaptationSession session, string outputPdfPath, string? instructorDisplay = null)
    {
        var approved = session.Matches
            .Where(m => m.Decision == EquivalencyDecision.Approved)
            .OrderBy(m => m.DeuCourse.Semester == 0 ? 99 : m.DeuCourse.Semester)
            .ThenBy(m => m.DeuCourse.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var placement = _ruleEngine.CalculatePlacement(approved);
        double totalExtEcts = Math.Round(approved.SelectMany(m => m.SourceCourses).Sum(c => c.Ects), 2);
        double totalDeuCredit = Math.Round(approved.Sum(m => m.DeuCourse.LocalCredit), 2);

        var dir = Path.GetDirectoryName(outputPdfPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(24);
                page.DefaultTextStyle(x => x.FontSize(9).FontColor("#1E293B"));

                page.Header().Column(col =>
                {
                    col.Item().Background("#1E3A8A").Padding(10).Column(h =>
                    {
                        h.Item().AlignCenter().Text("DOKUZ EYLÜL ÜNİVERSİTESİ MÜHENDİSLİK FAKÜLTESİ")
                            .Bold().FontSize(12).FontColor(Colors.White);
                        h.Item().AlignCenter().Text("BİLGİSAYAR MÜHENDİSLİĞİ BÖLÜMÜ — DERS MUAFİYET VE İNTİBAK ÇİZELGESİ")
                            .FontSize(9.5f).FontColor("#DBEAFE");
                    });

                    col.Item().PaddingTop(8).Border(1).BorderColor("#CBD5E1").Padding(8).Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text($"Öğrenci Adı Soyadı: {session.StudentDisplayName}").Bold();
                            c.Item().Text($"Geldiği Üniversite: {session.SourceUniversityName} ({session.CurriculumYear})");
                        });
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text($"Geçiş Türü: {session.TransferType}   |   GNO: {session.StudentCgpa:0.00}");
                            c.Item().Text($"İntibak Sınıfı / Yarıyılı: {placement.AdaptedClassYear}. Sınıf / {placement.AdaptedSemester}. Yarıyıl")
                                .Bold().FontColor("#1E3A8A");
                        });
                        r.ConstantItem(150).AlignRight().Column(c =>
                        {
                            c.Item().Text($"Tarih: {DateTime.Now:dd.MM.yyyy}");
                            c.Item().Text($"Onaylı DEÜ: {placement.TotalApprovedDeuEcts:0.#} AKTS").Bold().FontColor("#15803D");
                        });
                    });
                });

                page.Content().PaddingTop(10).Column(col =>
                {
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(68);   // Dış Kod
                            cols.RelativeColumn(2.4f); // Dış Ad
                            cols.ConstantColumn(36);   // Dış AKTS
                            cols.ConstantColumn(36);   // Dış Not
                            cols.ConstantColumn(44);   // DEÜ YY
                            cols.ConstantColumn(68);   // DEÜ Kod
                            cols.RelativeColumn(2.4f); // DEÜ Ad
                            cols.ConstantColumn(36);   // T-U
                            cols.ConstantColumn(38);   // DEÜ AKTS
                            cols.ConstantColumn(62);   // Sonuç
                            cols.RelativeColumn(1.8f); // Not/İstisna
                        });

                        table.Header(header =>
                        {
                            string[] titles =
                            [
                                "Dış Kod", "Alınan Ders", "AKTS", "Not",
                                "YY", "DEÜ Kod", "Muaf DEÜ Dersi", "T-U", "AKTS", "Karar", "Açıklama"
                            ];

                            foreach (var t in titles)
                            {
                                header.Cell().Background("#E2E8F0").Border(0.5f).BorderColor("#94A3B8")
                                    .Padding(4).AlignCenter().Text(t).Bold().FontSize(8.5f);
                            }
                        });

                        bool alt = false;
                        foreach (var m in approved)
                        {
                            string bg = alt ? "#F8FAFC" : "#FFFFFF";
                            alt = !alt;

                            string extCodes = string.Join("\n", m.SourceCourses.Select(s => s.CourseCode));
                            string extTitles = string.Join("\n", m.SourceCourses.Select(s => s.CourseTitle));
                            string extEcts = string.Join("\n", m.SourceCourses.Select(s => $"{s.Ects:0.#}"));
                            string extGrades = string.Join("\n", m.SourceCourses.Select(s => s.RawGrade));
                            string sem = m.DeuCourse.Semester > 0 ? $"{m.DeuCourse.Semester}. YY" : "Seç.";
                            string decision = string.IsNullOrWhiteSpace(m.CalculatedDeuGrade)
                                ? "MUAF"
                                : $"MUAF / {m.CalculatedDeuGrade}";

                            var notes = new List<string>();
                            if (m.IsManyToOne && m.WeightedNumericAverage.HasValue)
                                notes.Add($"N:1 ({m.WeightedNumericAverage.Value:0.00})");
                            if (m.IsCommissionOverride && !string.IsNullOrWhiteSpace(m.OverrideJustification))
                                notes.Add($"İstisna: {m.OverrideJustification}");
                            if (!string.IsNullOrWhiteSpace(m.CommissionNotes))
                                notes.Add(m.CommissionNotes);

                            void Cell(string text, bool center = false, bool bold = false, string? color = null)
                            {
                                var c = table.Cell().Background(bg).Border(0.5f).BorderColor("#CBD5E1").Padding(4);
                                var t = center ? c.AlignCenter().Text(text) : c.Text(text);
                                t.FontSize(8.3f);
                                if (bold) t.Bold();
                                if (color is not null) t.FontColor(color);
                            }

                            Cell(extCodes, center: true);
                            Cell(extTitles);
                            Cell(extEcts, center: true);
                            Cell(extGrades, center: true, bold: true);
                            Cell(sem, center: true);
                            Cell(m.DeuCourse.Code, center: true, bold: true);
                            Cell(m.DeuCourse.Title);
                            Cell(m.DeuCourse.FormattedHours, center: true);
                            Cell($"{m.DeuCourse.Ects:0.#}", center: true);
                            Cell(decision, center: true, bold: true, color: "#15803D");
                            Cell(string.Join(" | ", notes));
                        }
                    });

                    col.Item().PaddingTop(8).Background("#F1F5F9").Border(0.5f).BorderColor("#94A3B8").Padding(6)
                        .Text($"ÖZET: {approved.Count} DEÜ dersi muaf sayıldı  |  Toplam Dış AKTS: {totalExtEcts:0.#}  |  Toplam DEÜ Kredi: {totalDeuCredit:0.#}  |  {placement.SummaryText}")
                        .Bold().FontSize(9);

                    col.Item().PaddingTop(14).Text(
                        $"İntibak komisyonumuz {DateTime.Now:dd/MM/yyyy} tarihinde toplanarak yukarıdaki ders muafiyet ve intibak kararına varmıştır.")
                        .Italic().FontSize(8.8f);

                    col.Item().PaddingTop(18).Row(r =>
                    {
                        r.RelativeItem().AlignCenter().Column(c =>
                        {
                            c.Item().Text("İntibak Komisyonu Başkanı").Bold();
                            c.Item().PaddingTop(18).Text("__________________________");
                        });
                        r.RelativeItem().AlignCenter().Column(c =>
                        {
                            c.Item().Text("Raporu Hazırlayan / Üye").Bold();
                            c.Item().PaddingTop(4).Text(instructorDisplay ?? "Komisyon Üyesi").FontSize(8.5f);
                            c.Item().PaddingTop(10).Text("__________________________");
                        });
                        r.RelativeItem().AlignCenter().Column(c =>
                        {
                            c.Item().Text("İntibak Komisyonu Üyesi").Bold();
                            c.Item().PaddingTop(18).Text("__________________________");
                        });
                    });
                });

                page.Footer().AlignRight().Text(x =>
                {
                    x.Span("DEÜ CENG Akıllı İntibak Karar Destek Sistemi • Sayfa ").FontSize(8).FontColor("#64748B");
                    x.CurrentPageNumber().FontSize(8).FontColor("#64748B");
                    x.Span(" / ").FontSize(8).FontColor("#64748B");
                    x.TotalPages().FontSize(8).FontColor("#64748B");
                });
            });
        }).GeneratePdf(outputPdfPath);
    }
}
