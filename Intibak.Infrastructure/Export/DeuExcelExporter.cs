using ClosedXML.Excel;
using Intibak.Core.Enums;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;
using Intibak.Core.Services;

namespace Intibak.Infrastructure.Export;

/// <summary>
/// DEÜ Bilgisayar Mühendisliği resmi "BİL" Muafiyet ve İntibak Çizelgesi Excel (.xlsx) üreticisi.
/// N:1 eşleşmelerde sağ taraf DEÜ hücrelerini dikey birleştirir ve 'T-U' saatlerini metin formatında (@)
/// kilitleyerek Excel'in "3-2" değerini tarihe (46084) bozma hatasını tamamen önler.
/// </summary>
public sealed class DeuExcelExporter
{
    private readonly IAdaptationRuleEngine _ruleEngine;

    public DeuExcelExporter(IAdaptationRuleEngine? ruleEngine = null)
    {
        _ruleEngine = ruleEngine ?? new AdaptationRuleEngine();
    }

    public void Export(AdaptationSession session, string outputFilePath, string? commissionHead = null)
    {
        var approved = session.Matches
            .Where(m => m.Decision == EquivalencyDecision.Approved)
            .OrderBy(m => m.DeuCourse.Semester == 0 ? 99 : m.DeuCourse.Semester)
            .ThenBy(m => m.DeuCourse.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var placement = _ruleEngine.CalculatePlacement(approved);

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("BİL");

        ws.Style.Font.FontName = "Calibri";
        ws.Style.Font.FontSize = 10;

        // 1) Kurumsal Başlık Bloğu
        ws.Range("A1:O1").Merge().Value = "DOKUZ EYLÜL ÜNİVERSİTESİ MÜHENDİSLİK FAKÜLTESİ";
        ws.Range("A1:O1").Style.Font.SetBold().Font.SetFontSize(13).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range("A1:O1").Style.Fill.SetBackgroundColor(XLColor.FromHtml("#1E3A8A")).Font.SetFontColor(XLColor.White);
        ws.Row(1).Height = 24;

        ws.Range("A2:O2").Merge().Value = "BİLGİSAYAR MÜHENDİSLİĞİ BÖLÜMÜ — DERS MUAFİYET VE İNTİBAK ÇİZELGESİ";
        ws.Range("A2:O2").Style.Font.SetBold().Font.SetFontSize(11).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range("A2:O2").Style.Fill.SetBackgroundColor(XLColor.FromHtml("#EFF6FF")).Font.SetFontColor(XLColor.FromHtml("#1E3A8A"));
        ws.Row(2).Height = 20;

        // 2) Öğrenci & Başvuru Meta Satırları (Yerel RAM'den — buluta hiç gitmez!)
        WriteMetaRow(ws, 4, "ADI SOYADI", session.StudentDisplayName, "GEÇİŞ TÜRÜ", session.TransferType.ToString());
        WriteMetaRow(ws, 5, "GELDİĞİ ÜNİVERSİTE", $"{session.SourceUniversityName} ({session.CurriculumYear})", "GENEL ORTALAMA (GNO)", $"{session.StudentCgpa:0.00}");
        WriteMetaRow(ws, 6, "İNTİBAK SINIFI / YARIYILI", $"{placement.AdaptedClassYear}. Sınıf / {placement.AdaptedSemester}. Yarıyıl", "ONAYLI DEÜ AKTS", $"{placement.TotalApprovedDeuEcts:0.#} AKTS");

        // 3) İki Taraflı Grup Başlıkları
        ws.Range("A8:G8").Merge().Value = "ÖĞRENCİNİN DAHA ÖNCE ALDIĞI VE BAŞARILI OLDUĞU DERSLER";
        ws.Range("A8:G8").Style.Font.SetBold().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Fill.SetBackgroundColor(XLColor.FromHtml("#334155")).Font.SetFontColor(XLColor.White);

        ws.Range("H8:O8").Merge().Value = "MUAF SAYILDIĞI DEÜ BİLGİSAYAR MÜHENDİSLİĞİ DERSLERİ";
        ws.Range("H8:O8").Style.Font.SetBold().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Fill.SetBackgroundColor(XLColor.FromHtml("#1E3A8A")).Font.SetFontColor(XLColor.White);
        ws.Row(8).Height = 22;

        string[] headers =
        [
            "KODU", "DERS ADI", "T", "U", "KREDİ", "AKTS", "NOT",
            "YARIYIL", "DEÜ KODU", "DEÜ DERS ADI", "T-U", "KREDİ", "AKTS", "MUAF / NOT", "AÇIKLAMA / İSTİSNA"
        ];

        for (int col = 1; col <= headers.Length; col++)
        {
            var cell = ws.Cell(9, col);
            cell.Value = headers[col - 1];
            cell.Style.Font.SetBold()
                .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                .Alignment.SetVertical(XLAlignmentVerticalValues.Center)
                .Fill.SetBackgroundColor(XLColor.FromHtml("#E2E8F0"));
        }
        ws.Row(9).Height = 22;

        // 4) Eşleşme Satırları (1:1 ve N:1 dikey birleştirme destekli)
        int row = 10;
        double sumExtCredit = 0;
        double sumExtEcts = 0;
        double sumDeuCredit = 0;
        double sumDeuEcts = 0;

        foreach (var match in approved)
        {
            int startRow = row;
            var sources = match.SourceCourses.Count > 0 ? match.SourceCourses : [];

            foreach (var src in sources)
            {
                ws.Cell(row, 1).Style.NumberFormat.Format = "@";
                ws.Cell(row, 1).Value = src.CourseCode;
                ws.Cell(row, 2).Value = src.CourseTitle;
                ws.Cell(row, 3).Value = src.TheoryHours;
                ws.Cell(row, 4).Value = src.PracticeHours;
                ws.Cell(row, 5).Value = src.LocalCredit;
                ws.Cell(row, 6).Value = src.Ects;
                ws.Cell(row, 7).Style.NumberFormat.Format = "@";
                ws.Cell(row, 7).Value = src.RawGrade;

                ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                sumExtCredit += src.LocalCredit;
                sumExtEcts += src.Ects;
                row++;
            }

            int endRow = Math.Max(startRow, row - 1);

            // Sağ taraf DEÜ bilgileri
            string semLabel = match.DeuCourse.Semester > 0 ? $"{match.DeuCourse.Semester}. YY" : "Seçmeli";
            string gradeLabel = string.IsNullOrWhiteSpace(match.CalculatedDeuGrade)
                ? "MUAF"
                : $"MUAF / {match.CalculatedDeuGrade}";

            string note = BuildExplanationNote(match);

            ws.Cell(startRow, 8).Value = semLabel;
            ws.Cell(startRow, 9).Style.NumberFormat.Format = "@";
            ws.Cell(startRow, 9).Value = match.DeuCourse.Code;
            ws.Cell(startRow, 10).Value = match.DeuCourse.Title;

            // Excel tarih bozulmasını ("3-2" -> 3 Şubat / 46084) kesin engelleyen metin kilidi!
            ws.Cell(startRow, 11).Style.NumberFormat.Format = "@";
            ws.Cell(startRow, 11).Value = match.DeuCourse.FormattedHours;

            ws.Cell(startRow, 12).Value = match.DeuCourse.LocalCredit;
            ws.Cell(startRow, 13).Value = match.DeuCourse.Ects;
            ws.Cell(startRow, 14).Style.NumberFormat.Format = "@";
            ws.Cell(startRow, 14).Value = gradeLabel;
            ws.Cell(startRow, 15).Value = note;

            // N:1 eşleşmede sağ taraf hücrelerini dikey birleştir
            if (endRow > startRow)
            {
                for (int col = 8; col <= 15; col++)
                {
                    ws.Range(startRow, col, endRow, col).Merge();
                }
            }

            for (int col = 8; col <= 15; col++)
            {
                ws.Cell(startRow, col).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                if (col is 8 or 9 or 11 or 12 or 13 or 14)
                    ws.Cell(startRow, col).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }
            ws.Cell(startRow, 14).Style.Font.SetBold().Font.SetFontColor(XLColor.FromHtml("#15803D"));
            ws.Cell(startRow, 15).Style.Alignment.WrapText = true;

            sumDeuCredit += match.DeuCourse.LocalCredit;
            sumDeuEcts += match.DeuCourse.Ects;
        }

        // 5) TOPLAM Satırı
        ws.Range(row, 1, row, 4).Merge().Value = "TOPLAM (DIŞ DERSLER)";
        ws.Cell(row, 5).Value = Math.Round(sumExtCredit, 2);
        ws.Cell(row, 6).Value = Math.Round(sumExtEcts, 2);
        ws.Cell(row, 7).Value = "-";

        ws.Range(row, 8, row, 11).Merge().Value = "TOPLAM (ONAYLI DEÜ)";
        ws.Cell(row, 12).Value = Math.Round(sumDeuCredit, 2);
        ws.Cell(row, 13).Value = Math.Round(sumDeuEcts, 2);
        ws.Range(row, 14, row, 15).Merge().Value = placement.SummaryText;

        ws.Range(row, 1, row, 15).Style.Font.SetBold()
            .Fill.SetBackgroundColor(XLColor.FromHtml("#F1F5F9"))
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Row(row).Height = 22;

        // Tablo kenarlıkları
        var tableRange = ws.Range(8, 1, row, 15);
        tableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Medium;
        tableRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

        // 6) Komisyon Karar ve İmza Bloğu
        int sigRow = row + 2;
        ws.Range(sigRow, 1, sigRow, 15).Merge().Value =
            $"İntibak komisyonumuz {DateTime.Now:dd / MM / yyyy} tarihinde toplanarak, öğrencinin daha önceden almış olduğu derslerin bölüm müfredat programına intibakına yukarıdaki şekilde karar vermiştir.";
        ws.Range(sigRow, 1, sigRow, 15).Style.Alignment.SetWrapText(true).Font.SetItalic();
        ws.Row(sigRow).Height = 28;

        int signNamesRow = sigRow + 2;
        ws.Range(signNamesRow, 2, signNamesRow, 6).Merge().Value = commissionHead ?? "İntibak Komisyonu Başkanı";
        ws.Range(signNamesRow, 9, signNamesRow, 14).Merge().Value = "İntibak Komisyonu Üyeleri";
        ws.Range(signNamesRow, 2, signNamesRow, 14).Style.Font.SetBold().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);

        // Sütun genişlikleri & yazdırma ayarı (Yatay A4, tek sayfa genişliğine sığdır)
        double[] widths = [12, 30, 5, 5, 8, 8, 8, 9, 12, 30, 8, 8, 8, 13, 30];
        for (int i = 0; i < widths.Length; i++)
            ws.Column(i + 1).Width = widths[i];

        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.FitToPages(1, 0);

        var dir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        wb.SaveAs(outputFilePath);
    }

    private static void WriteMetaRow(IXLWorksheet ws, int r, string leftLabel, string leftVal, string rightLabel, string rightVal)
    {
        ws.Range(r, 1, r, 2).Merge().Value = leftLabel;
        ws.Range(r, 1, r, 2).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#F8FAFC"));
        ws.Range(r, 3, r, 7).Merge().Value = leftVal;

        ws.Range(r, 8, r, 10).Merge().Value = rightLabel;
        ws.Range(r, 8, r, 10).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#F8FAFC"));
        ws.Range(r, 11, r, 15).Merge().Value = rightVal;

        ws.Range(r, 1, r, 15).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        ws.Range(r, 1, r, 15).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
    }

    private static string BuildExplanationNote(EquivalencyMatch match)
    {
        var parts = new List<string>();
        if (match.IsManyToOne && match.WeightedNumericAverage.HasValue)
            parts.Add($"N:1 Ort: {match.WeightedNumericAverage.Value:0.00}");
        if (match.IsCommissionOverride && !string.IsNullOrWhiteSpace(match.OverrideJustification))
            parts.Add($"İstisna: {match.OverrideJustification}");
        if (!string.IsNullOrWhiteSpace(match.CommissionNotes))
            parts.Add(match.CommissionNotes);
        return string.Join(" | ", parts);
    }
}
