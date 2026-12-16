using System.IO;
using System.Text.Json;
using Intibak.Core.Interfaces;
using Intibak.Core.Services;
using Intibak.Infrastructure.AI;
using Intibak.Infrastructure.Documents;
using Intibak.Infrastructure.Export;
using Intibak.Infrastructure.Firebase;

namespace IntibakUygulamasi;

/// <summary>
/// Uygulama genelinde paylaşılan servislerin merkezi başlatıcısı (Composition Root).
/// </summary>
public static class AppServices
{
    public static FirebaseOptions FirebaseOptions { get; }
    public static FirebaseAuthService Auth { get; }
    public static FirestoreCatalogService Catalog { get; }
    public static IGradeCalculator GradeCalculator { get; }
    public static IAdaptationRuleEngine RuleEngine { get; }
    public static PdfDocumentReader PdfReader { get; }
    public static KvkkPiiRedactor KvkkRedactor { get; }
    public static TurkishTranscriptParser TranscriptParser { get; }
    public static DeuExcelExporter ExcelExporter { get; }
    public static DeuPdfExporter PdfExporter { get; }
    public static OnnxEmbeddingEngine OnnxEngine { get; }
    public static GeminiLlmService Gemini { get; }
    public static SmartEquivalencyService SmartMatching { get; }

    static AppServices()
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "firebase-config.json");
        if (!File.Exists(configPath))
        {
            throw new FileNotFoundException(
                "firebase-config.json yapılandırma dosyası bulunamadı.", configPath);
        }

        var json = File.ReadAllText(configPath);
        FirebaseOptions = JsonSerializer.Deserialize<FirebaseOptions>(json)
            ?? throw new InvalidOperationException("firebase-config.json okunamadı.");

        Auth = new FirebaseAuthService(FirebaseOptions);
        Catalog = new FirestoreCatalogService(FirebaseOptions, Auth);
        GradeCalculator = new GradeCalculator();
        RuleEngine = new AdaptationRuleEngine(GradeCalculator);
        PdfReader = new PdfDocumentReader();
        KvkkRedactor = new KvkkPiiRedactor();
        TranscriptParser = new TurkishTranscriptParser(RuleEngine, KvkkRedactor);
        ExcelExporter = new DeuExcelExporter(RuleEngine);
        PdfExporter = new DeuPdfExporter(RuleEngine);

        string modelsDir = ResolveModelsDirectory();
        OnnxEngine = new OnnxEmbeddingEngine(modelsDir);
        Gemini = new GeminiLlmService();
        SmartMatching = new SmartEquivalencyService(OnnxEngine, Gemini, RuleEngine);
    }

    private static string ResolveModelsDirectory()
    {
        // 1) Çalışan .exe'nin kendi klasörü içinde 'models' ara (publish / portable kurulum)
        string direct = Path.Combine(AppContext.BaseDirectory, "models");
        if (Directory.Exists(direct))
            return direct;

        // 2) Geliştirme ortamında üst klasörlere doğru (6 seviye) dinamik ara (her bilgisayarda çalışır!)
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && current is not null; i++)
        {
            string candidate = Path.Combine(current.FullName, "models");
            if (Directory.Exists(candidate))
                return candidate;
            current = current.Parent;
        }

        return direct;
    }
}
