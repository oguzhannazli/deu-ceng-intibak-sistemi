using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Intibak.Infrastructure.Documents;

/// <summary>
/// Taranmış (görüntü tabanlı) PDF'ler tespit edildiğinde devreye girecek opsiyonel OCR arayüzü.
/// </summary>
public interface IOcrFallbackService
{
    Task<string> ExtractTextViaOcrAsync(string pdfFilePath, CancellationToken ct = default);
}

/// <summary>
/// PdfPig ile dijital PDF dosyalarından satır düzenini (X/Y koordinatlarına göre) koruyarak metin çıkaran servis.
/// </summary>
public sealed class PdfDocumentReader
{
    private const double MinAvgCharsPerPageForDigital = 40.0;
    private const double RowYTolerance = 3.5;

    private readonly IOcrFallbackService? _ocrFallback;

    public PdfDocumentReader(IOcrFallbackService? ocrFallback = null)
    {
        _ocrFallback = ocrFallback;
    }

    public async Task<PdfExtractionResult> ReadAsync(string pdfFilePath, CancellationToken ct = default)
    {
        if (!File.Exists(pdfFilePath))
            throw new FileNotFoundException("PDF dosyası bulunamadı.", pdfFilePath);

        var pageTexts = new List<string>();
        var allLines = new List<string>();

        using (var document = PdfDocument.Open(pdfFilePath))
        {
            foreach (var page in document.GetPages())
            {
                ct.ThrowIfCancellationRequested();
                var rows = ExtractVisualRows(page);
                allLines.AddRange(rows);
                pageTexts.Add(string.Join(Environment.NewLine, rows));
            }
        }

        string combined = string.Join(Environment.NewLine, allLines);
        int pageCount = Math.Max(1, pageTexts.Count);
        double avgChars = combined.Trim().Length / (double)pageCount;
        bool isScanned = avgChars < MinAvgCharsPerPageForDigital;

        if (isScanned && _ocrFallback is not null)
        {
            string ocrText = await _ocrFallback.ExtractTextViaOcrAsync(pdfFilePath, ct);
            var ocrLines = ocrText
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            return new PdfExtractionResult(
                FilePath: pdfFilePath,
                PageCount: pageCount,
                FullText: ocrText,
                Lines: ocrLines,
                IsScannedImagePdf: true,
                UsedOcrFallback: true);
        }

        return new PdfExtractionResult(
            FilePath: pdfFilePath,
            PageCount: pageCount,
            FullText: combined,
            Lines: allLines,
            IsScannedImagePdf: isScanned,
            UsedOcrFallback: false);
    }

    /// <summary>
    /// PdfPig kelimelerini dikey taban çizgisine (Y) göre gruplayıp soldan sağa (X) sıralayarak
    /// çok sütunlu transkript tablolarını temiz tek satırlara dönüştürür.
    /// </summary>
    private static List<string> ExtractVisualRows(Page page)
    {
        var words = page.GetWords().ToList();
        if (words.Count == 0)
            return [];

        // PDF koordinat sisteminde Y yukarı doğru artar -> büyük Y sayfanın üstüdür.
        var sortedByY = words.OrderByDescending(w => w.BoundingBox.Bottom).ToList();
        var rowGroups = new List<(double BaselineY, List<Word> Words)>();

        foreach (var word in sortedByY)
        {
            double y = word.BoundingBox.Bottom;
            var match = rowGroups.FirstOrDefault(g => Math.Abs(g.BaselineY - y) <= RowYTolerance);

            if (match.Words is not null)
            {
                match.Words.Add(word);
            }
            else
            {
                rowGroups.Add((y, [word]));
            }
        }

        var rows = new List<string>(rowGroups.Count);
        foreach (var group in rowGroups.OrderByDescending(g => g.BaselineY))
        {
            var ordered = group.Words.OrderBy(w => w.BoundingBox.Left).ToList();
            var sb = new StringBuilder();
            Word? prev = null;

            foreach (var w in ordered)
            {
                if (prev is not null)
                {
                    double gap = w.BoundingBox.Left - prev.BoundingBox.Right;
                    // Sütun boşluklarını korumak için geniş aralıkta çift boşluk koy
                    sb.Append(gap > 12.0 ? "  " : " ");
                }
                sb.Append(w.Text);
                prev = w;
            }

            string line = sb.ToString().Trim();
            if (!string.IsNullOrEmpty(line))
                rows.Add(line);
        }

        return rows;
    }
}

public sealed record PdfExtractionResult(
    string FilePath,
    int PageCount,
    string FullText,
    List<string> Lines,
    bool IsScannedImagePdf,
    bool UsedOcrFallback
);
