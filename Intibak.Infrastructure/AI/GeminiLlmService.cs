using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;
using Intibak.Core.Services;

namespace Intibak.Infrastructure.AI;

/// <summary>
/// Aşama 2: Top-3 DEÜ adayı için 14 haftalık derin konu kapsamı ve eksik konu analizi yapan
/// Google Gemini Interactions API (v1) istemcisi (store: false KVKK korumalı + 503 otomatik yedek model).
/// KVKK gereği istemlere ASLA öğrenci adı/TC/notu gönderilmez; yalnızca anonim ders içerikleri gider.
/// </summary>
public sealed class GeminiLlmService : ILlmService
{
    public const string DefaultModel = "gemini-3.5-flash-lite";
    private static readonly string[] ModelFallbackChain =
    [
        "gemini-3.5-flash-lite",
        "gemini-4-hydrogen",
        "gemini-3.1-flash-lite"
    ];

    private const string InteractionsEndpoint = "https://generativelanguage.googleapis.com/v1/interactions";

    private readonly HttpClient _http;
    private string _apiKey;

    public string ModelName { get; set; } = DefaultModel;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);

    public GeminiLlmService(string? apiKey = null, HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        _apiKey = ResolveInitialApiKey(apiKey);
    }

    public void SetApiKey(string apiKey)
    {
        _apiKey = (apiKey ?? string.Empty).Trim();
    }

    public async Task<LlmCoverageAnalysis> AnalyzeTopicCoverageAsync(
        string externalCourseTitle,
        string externalSyllabus,
        DeuCourse targetDeuCourse,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            // Çalışma anında yeni eklenen Windows kullanıcı ortam değişkenini tekrar kontrol et
            _apiKey = ResolveInitialApiKey(null);
        }

        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "Gemini API anahtarı tanımlı değil. Lütfen Eşleştirme ekranındaki API Anahtarı kutusundan giriniz veya GEMINI_API_KEY ortam değişkenini ayarlayınız.");
        }

        var (deuText, deuFallback) = SyllabusTextCleaner.BuildAiComparisonText(
            targetDeuCourse.Title,
            targetDeuCourse.SyllabusText,
            targetDeuCourse.WeeklyTopics,
            targetDeuCourse.Objectives);

        string systemInstruction =
            "You are an academic course equivalency evaluator for Dokuz Eylül University Computer Engineering Department. " +
            "Compare ONLY the technical/academic syllabus topics of the student's external course(s) against the target DEÜ course. " +
            "Ignore midterm/final exams, quizzes, and generic boilerplate. " +
            "Be strict and accurate: if key DEÜ topics (e.g., UML/Design Patterns in OOAD, or ODE/Laplace in Engineering Math) are missing from the external syllabus, deduct coveragePercent accordingly and list them in missingTopics. " +
            "Write reasoningSummary in concise academic Turkish (1-2 sentences).";

        string userPrompt =
            $"TARGET DEÜ COURSE:\n" +
            $"Code: {targetDeuCourse.Code}\n" +
            $"Title: {targetDeuCourse.Title}\n" +
            $"Content & Weekly Topics:\n{deuText}\n" +
            (deuFallback ? "(Note: Only objectives available for target.)\n" : "") +
            $"\nEXTERNAL COURSE(S) TO EVALUATE:\n" +
            $"Title: {externalCourseTitle}\n" +
            $"Syllabus:\n{externalSyllabus}\n\n" +
            "Evaluate what percentage (0 to 100) of the TARGET DEÜ COURSE's core topics are covered by the EXTERNAL COURSE(S).";

        var responseSchema = new
        {
            type = "object",
            properties = new
            {
                coveragePercent = new { type = "number", description = "0 to 100 percentage of DEU target topics covered" },
                matchedTopics = new { type = "array", items = new { type = "string" }, description = "Key DEU topics covered" },
                missingTopics = new { type = "array", items = new { type = "string" }, description = "Key DEU topics missing" },
                confidence = new { type = "string", @enum = new[] { "High", "Medium", "Low" } },
                reasoningSummary = new { type = "string", description = "Concise 1-2 sentence Turkish explanation for the commission" }
            },
            required = new[] { "coveragePercent", "matchedTopics", "missingTopics", "confidence", "reasoningSummary" }
        };

        // Seçili model + yedek modeller (503 yoğunluk / 429 kota anında otomatik geçiş!)
        var modelsToTry = new List<string> { ModelName };
        foreach (var fb in ModelFallbackChain)
        {
            if (!modelsToTry.Contains(fb, StringComparer.OrdinalIgnoreCase))
                modelsToTry.Add(fb);
        }

        string lastError = string.Empty;
        foreach (var model in modelsToTry)
        {
            var requestBody = new
            {
                model,
                store = false, // KVKK & gizlilik: sunucuda saklama kapalı!
                system_instruction = systemInstruction,
                input = userPrompt,
                generation_config = new { temperature = 0.1 },
                response_format = new
                {
                    type = "text",
                    mime_type = "application/json",
                    schema = responseSchema
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, InteractionsEndpoint)
            {
                Content = JsonContent.Create(requestBody)
            };
            req.Headers.Add("x-goog-api-key", _apiKey);

            // Her model denemesi için 20 sn zaman aşımı: biri takılırsa 45 sn beklemek yerine anında yedek modele geç!
            using var perAttemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            perAttemptCts.CancelAfter(TimeSpan.FromSeconds(20));

            HttpResponseMessage resp;
            string raw;
            try
            {
                resp = await _http.SendAsync(req, perAttemptCts.Token);
                raw = await resp.Content.ReadAsStringAsync(perAttemptCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = $"(Timeout - {model})";
                continue; // Yedek modele geç
            }

            using (resp)
            {
                if (resp.IsSuccessStatusCode)
                {
                    string outputJson = ExtractInteractionOutputText(raw);
                    return ParseCoverageJson(outputJson);
                }

                lastError = $"({(int)resp.StatusCode} - {model}): {raw}";
                if (resp.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
                    continue; // Bir sonraki yedek modele geç

                throw new InvalidOperationException($"Gemini API hatası {lastError}");
            }
        }

        throw new InvalidOperationException($"Tüm Gemini modellerinde geçici yoğunluk hatası: {lastError}");
    }

    private static string ExtractInteractionOutputText(string rawResponse)
    {
        using var doc = JsonDocument.Parse(rawResponse);
        var root = doc.RootElement;

        // 1) Güncel Interactions API v1 şeması: steps[type=="model_output"].content[type=="text"].text
        if (root.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
        {
            foreach (var step in steps.EnumerateArray())
            {
                if (step.TryGetProperty("type", out var stType) &&
                    string.Equals(stType.GetString(), "model_output", StringComparison.OrdinalIgnoreCase) &&
                    step.TryGetProperty("content", out var contentArr) &&
                    contentArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in contentArr.EnumerateArray())
                    {
                        if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                        {
                            var text = textEl.GetString();
                            if (!string.IsNullOrWhiteSpace(text))
                                return text.Trim();
                        }
                    }
                }
            }
        }

        // 2) Alternatif düz outputs[...].text şeması
        if (root.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in outputs.EnumerateArray())
            {
                if (item.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                {
                    var text = textEl.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        return text.Trim();
                }
            }
        }

        throw new InvalidOperationException("Gemini yanıtında beklenen JSON metni bulunamadı.");
    }

    private static LlmCoverageAnalysis ParseCoverageJson(string jsonText)
    {
        string cleaned = jsonText.Trim();
        if (cleaned.StartsWith("```"))
        {
            int firstNl = cleaned.IndexOf('\n');
            int lastFence = cleaned.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNl > 0 && lastFence > firstNl)
                cleaned = cleaned[(firstNl + 1)..lastFence].Trim();
        }

        using var doc = JsonDocument.Parse(cleaned);
        var r = doc.RootElement;

        double coverage = r.TryGetProperty("coveragePercent", out var cEl) ? Math.Clamp(cEl.GetDouble(), 0, 100) : 0;
        string confidence = r.TryGetProperty("confidence", out var cfEl) ? cfEl.GetString() ?? "Medium" : "Medium";
        string summary = r.TryGetProperty("reasoningSummary", out var sEl) ? sEl.GetString() ?? string.Empty : string.Empty;

        static List<string> ReadList(JsonElement root, string prop)
        {
            var list = new List<string>();
            if (root.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                        list.Add(s.Trim());
                }
            }
            return list;
        }

        return new LlmCoverageAnalysis(
            CoveragePercent: Math.Round(coverage, 1),
            MatchedTopics: ReadList(r, "matchedTopics"),
            MissingTopics: ReadList(r, "missingTopics"),
            Confidence: confidence,
            ReasoningSummary: summary);
    }

    private static string ResolveInitialApiKey(string? explicitKey)
    {
        if (!string.IsNullOrWhiteSpace(explicitKey))
            return explicitKey.Trim();

        string? procKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (!string.IsNullOrWhiteSpace(procKey))
            return procKey.Trim();

        // Visual Studio açıkken yeni eklenen Windows kullanıcı ortam değişkenini yeniden başlatmadan oku!
        string? userKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY", EnvironmentVariableTarget.User);
        if (!string.IsNullOrWhiteSpace(userKey))
            return userKey.Trim();

        string localKeyFile = Path.Combine(AppContext.BaseDirectory, "gemini-key.txt");
        if (File.Exists(localKeyFile))
            return File.ReadAllText(localKeyFile).Trim();

        return string.Empty;
    }
}
