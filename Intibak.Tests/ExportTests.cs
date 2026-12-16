using ClosedXML.Excel;
using Intibak.Core.Models;
using Intibak.Core.Services;
using Intibak.Infrastructure.Export;

namespace Intibak.Tests;

public class ExportTests
{
    [Fact]
    public void DeuExcelAndPdfExporters_ProduceValidOfficialFiles_WithoutExcelDateCorruption()
    {
        var engine = new AdaptationRuleEngine();
        var session = new AdaptationSession
        {
            StudentDisplayName = "Örnek Test Öğrencisi",
            SourceUniversityName = "Karabük Üniversitesi",
            SourceUniversitySlug = "karabuk",
            CurriculumYear = 2023,
            StudentCgpa = 2.97
        };

        var cal198 = new TranscriptCourse { CourseCode = "CAL198", CourseTitle = "Linear Algebra", TheoryHours = 4, PracticeHours = 0, LocalCredit = 4, Ects = 5, RawGrade = "AA" };
        var cal289 = new TranscriptCourse { CourseCode = "CAL289", CourseTitle = "Differential Equations", TheoryHours = 4, PracticeHours = 0, LocalCredit = 4, Ects = 5, RawGrade = "CB" };
        var cpe103 = new TranscriptCourse { CourseCode = "CPE103", CourseTitle = "Intro to Computer Eng", TheoryHours = 2, PracticeHours = 0, LocalCredit = 2, Ects = 6, RawGrade = "BA" };

        engine.ApproveMatch(session, [cal198, cal289],
            new DeuCourse { Code = "CME 2207", Title = "Engineering Mathematics", Semester = 4, TheoryHours = 4, PracticeHours = 0, LocalCredit = 4, Ects = 6 },
            "Dr. Göksu Tüysüzoğlu");

        engine.ApproveMatch(session, [cpe103],
            new DeuCourse { Code = "CME 1203", Title = "Introduction to Computer Engineering", Semester = 1, TheoryHours = 3, PracticeHours = 2, LocalCredit = 3, Ects = 4 },
            "Dr. Göksu Tüysüzoğlu",
            isCommissionOverride: true,
            overrideJustification: "AKTS yeterli (6 >= 4)");

        string tempDir = Path.Combine(Path.GetTempPath(), "intibak_export_test_" + Guid.NewGuid().ToString("N"));
        string xlsxPath = Path.Combine(tempDir, "DEU_Intibak_Test.xlsx");
        string pdfPath = Path.Combine(tempDir, "DEU_Intibak_Test.pdf");

        try
        {
            new DeuExcelExporter(engine).Export(session, xlsxPath);
            new DeuPdfExporter(engine).Export(session, pdfPath, "Dr. Öğr. Üyesi Göksu Tüysüzoğlu");

            Assert.True(File.Exists(xlsxPath));
            Assert.True(new FileInfo(xlsxPath).Length > 4000);
            Assert.True(File.Exists(pdfPath));
            Assert.True(new FileInfo(pdfPath).Length > 4000);

            // ClosedXML ile geri okuyup "3-2" değerinin tarihe (46084) bozulmadığını ve N:1 birleşmesini kanıtla!
            using var wb = new XLWorkbook(xlsxPath);
            var ws = wb.Worksheet("BİL");
            Assert.Equal("3-2", ws.Cell(10, 11).GetString()); // CME 1203 (1. yarıyıl) satırı metin olarak "3-2"!
            Assert.Equal(XLDataType.Text, ws.Cell(10, 11).DataType);
            Assert.Equal("MUAF / BA", ws.Cell(10, 14).GetString());

            // N:1 eşleşme (CME 2207 -> satır 11 ve 12 dikey birleşmiş olmalı!)
            Assert.Equal("MUAF / BB", ws.Cell(11, 14).GetString());
            Assert.True(ws.Cell(11, 14).IsMerged());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
