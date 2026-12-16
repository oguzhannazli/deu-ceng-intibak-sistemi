using Intibak.Core.Enums;
using Intibak.Core.Interfaces;
using Intibak.Core.Models;
using Intibak.Core.Services;

namespace Intibak.Infrastructure.AI;

/// <summary>
/// 2 Aşamalı Akıllı İntibak Orkestratörü:
///   Aşama 1: Yerel C# ONNX Embedding (BGE-Small [EN] / Multilingual SBERT [TR]) -> Top-3 DEÜ Adayı
///   Aşama 2: (İsteğe bağlı / API anahtarı varsa) Gemini LLM 14 Haftalık Konu Kapsamı + Eksik Konular
///   Aşama 3: Deterministik DEÜ Kural Motoru + 3 Kademeli Triyaj + Yüksek Kredi Eşitlik Bozucu
/// </summary>
public sealed class SmartEquivalencyService
{
    private readonly ISimilarityEngine _similarityEngine;
    private readonly ILlmService _llmService;
    private readonly IAdaptationRuleEngine _ruleEngine;

    // DEÜ derslerinin dil bazlı yerel embedding önbelleği (uygulama oturumu boyunca 1 kez hesaplanır!)
    private readonly Dictionary<string, float[]> _deuBgeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float[]> _deuMultiCache = new(StringComparer.OrdinalIgnoreCase);

    public SmartEquivalencyService(
        ISimilarityEngine similarityEngine,
        ILlmService llmService,
        IAdaptationRuleEngine ruleEngine)
    {
        _similarityEngine = similarityEngine;
        _llmService = llmService;
        _ruleEngine = ruleEngine;
    }

    /// <summary>
    /// Aşama 0: Kurumsal Hafıza'da aynı (üniversite + yıl + dış ders grubu) için geçmiş komisyon kararı var mı kontrol eder.
    /// Varsa yapay zeka (ONNX / Gemini) çağrısı = 0 maliyetle anında aday kartı oluşturur!
    /// </summary>
    public List<CandidateRecommendation> LookupInstitutionalMemory(
        IReadOnlyList<TranscriptCourse> selectedSourceCourses,
        string universityNameOrSlug,
        int curriculumYear,
        IReadOnlyList<InstitutionalMemoryEntry> memoryEntries,
        IReadOnlyList<DeuCourse> deuCourses,
        double studentCgpa)
    {
        if (selectedSourceCourses.Count == 0 || memoryEntries.Count == 0)
            return [];

        string targetSlug = InstitutionalMemoryEntry.CreateUniversitySlug(universityNameOrSlug);
        var selectedCodes = selectedSourceCourses
            .Select(c => InstitutionalMemoryEntry.NormalizeCode(c.CourseCode))
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var matches = new List<CandidateRecommendation>();
        foreach (var entry in memoryEntries)
        {
            if (!entry.UniversitySlug.Equals(targetSlug, StringComparison.OrdinalIgnoreCase))
                continue;
            if (entry.CurriculumYear != curriculumYear)
                continue;

            var memCodes = entry.ExternalCourseCodes
                .Select(InstitutionalMemoryEntry.NormalizeCode)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!selectedCodes.SequenceEqual(memCodes, StringComparer.OrdinalIgnoreCase))
                continue;

            var deu = deuCourses.FirstOrDefault(d =>
                InstitutionalMemoryEntry.NormalizeCode(d.Code) ==
                InstitutionalMemoryEntry.NormalizeCode(entry.DeuCourseCode));
            if (deu is null)
                continue;

            var ruleCheck = _ruleEngine.ValidateMatch(selectedSourceCourses, deu, studentCgpa);
            var tier = entry.Decision.Equals("MUAF", StringComparison.OrdinalIgnoreCase)
                ? TriageTier.PrimaryCandidate
                : TriageTier.Irrelevant;

            string info = $"Geçmiş Komisyon Kararı (Emsal) | Karar: {entry.Decision} | Onaylayan: {entry.ApprovedByName} ({entry.UpdatedAtLocalDisplay})";
            if (!string.IsNullOrWhiteSpace(entry.Notes))
                info += $" | Not: {entry.Notes}";

            matches.Add(new CandidateRecommendation
            {
                DeuCourse = deu,
                EmbeddingSimilarity = 1.0,
                LlmCoveragePercent = entry.LlmCoveragePercent,
                LlmReasoningSummary = string.IsNullOrWhiteSpace(entry.Notes)
                    ? $"Bu ders eşleşmesi daha önce {entry.ApprovedByName} tarafından '{entry.Decision}' olarak onaylanmıştır."
                    : entry.Notes,
                Tier = tier,
                RuleCheck = ruleCheck,
                FromInstitutionalMemory = true,
                InstitutionalMemoryInfo = info,
                RecommendationBadge = $"Emsal Karar ({entry.Decision})"
            });
        }

        return matches;
    }

    /// <summary>
    /// Verilen 1:1 veya N:1 dış ders grubu için DEÜ müfredatındaki en yakın Top-K adaylarını
    /// (ONNX Embedding + isteğe bağlı Gemini LLM + DEÜ Kural Motoru + Yüksek Kredi Sıralaması) döndürür.
    /// </summary>
    public async Task<IReadOnlyList<CandidateRecommendation>> FindTopCandidatesAsync(
        IReadOnlyList<TranscriptCourse> selectedSourceCourses,
        IReadOnlyList<DeuCourse> deuCourses,
        double studentCgpa,
        bool runGeminiDeepAnalysis = false,
        int topK = 3,
        CancellationToken ct = default)
    {
        if (selectedSourceCourses.Count == 0 || deuCourses.Count == 0)
            return [];

        // 1) Dış ders(ler)in temizlenmiş karşılaştırma metnini oluştur (sınav/quiz satırları temizlenmiş!)
        string combinedTitle = string.Join(" + ", selectedSourceCourses.Select(c => c.CourseTitle));
        var cleanExternalParts = new List<string>();
        foreach (var src in selectedSourceCourses)
        {
            var (text, _) = SyllabusTextCleaner.BuildAiComparisonText(
                src.CourseTitle,
                src.SyllabusText,
                null,
                null);
            cleanExternalParts.Add(text);
        }
        string combinedExternalText = string.Join("\n\n", cleanExternalParts);

        bool useMultilingual = OnnxEmbeddingEngine.IsMultilingualPreferred(null, combinedExternalText);
        string langCode = useMultilingual ? "TR" : "EN";

        // 2) Aşama 1: Dış ders vektörünü ve (önbellekte olmayan) DEÜ vektörlerini yerel ONNX ile hesapla
        var sourceVec = await _similarityEngine.ComputeEmbeddingAsync(combinedExternalText, langCode, ct);

        var scored = new List<(DeuCourse Course, double Cosine, bool UsedObjectivesFallback)>(deuCourses.Count);
        foreach (var deu in deuCourses)
        {
            ct.ThrowIfCancellationRequested();
            var (deuVec, usedFallback) = await GetOrComputeDeuEmbeddingAsync(deu, useMultilingual, ct);
            double sim = _similarityEngine.ComputeCosineSimilarity(sourceVec, deuVec);
            scored.Add((deu, sim, usedFallback));
        }

        // En yakın Top-K DEÜ adayını seç
        var topCandidates = scored
            .OrderByDescending(x => x.Cosine)
            .Take(Math.Max(1, topK))
            .ToList();

        // 3) Aşama 2 (Opsiyonel Gemini LLM) + Aşama 3 (Deterministik DEÜ Kural Motoru)
        var recommendations = new List<CandidateRecommendation>(topCandidates.Count);

        foreach (var item in topCandidates)
        {
            double? llmCoverage = null;
            string? llmReasoning = null;
            var matchedTopics = new List<string>();
            var missingTopics = new List<string>();

            if (runGeminiDeepAnalysis)
            {
                try
                {
                    var llm = await _llmService.AnalyzeTopicCoverageAsync(
                        combinedTitle,
                        combinedExternalText,
                        item.Course,
                        ct);

                    llmCoverage = llm.CoveragePercent;
                    llmReasoning = llm.ReasoningSummary;
                    matchedTopics = llm.MatchedTopics;
                    missingTopics = llm.MissingTopics;
                }
                catch (Exception ex)
                {
                    missingTopics.Add($"⚠ Gemini analizi atlandı: {ex.Message}");
                }
            }

            if (item.UsedObjectivesFallback)
            {
                missingTopics.Add("⚠ Bu DEÜ dersinin haftalık içeriği eksik; yalnızca Dersin Amacı üzerinden kıyaslandı.");
            }

            // Gemini 14 haftalık kapsam yüzdesi için standart DEÜ eşikleri (>=%75 Yeşil, %50-74 Sarı).
            // Gemini kapalıyken (ham BGE-Small kosinüs dağılımı dar olduğu için) kalibre eşik (>=%82 Yeşil, %68-81 Sarı) uygulanır!
            TriageTier tier;
            if (llmCoverage.HasValue)
            {
                tier = _ruleEngine.DetermineTriageTier(llmCoverage.Value);
            }
            else
            {
                double rawPct = Math.Round(item.Cosine * 100.0, 1);
                tier = rawPct >= 82.0 ? TriageTier.PrimaryCandidate
                     : rawPct >= 68.0 ? TriageTier.BorderlineReview
                     : TriageTier.Irrelevant;
            }
            var ruleCheck = _ruleEngine.ValidateMatch(selectedSourceCourses, item.Course, studentCgpa);

            recommendations.Add(new CandidateRecommendation
            {
                DeuCourse = item.Course,
                EmbeddingSimilarity = Math.Round(item.Cosine, 4),
                LlmCoveragePercent = llmCoverage,
                LlmReasoningSummary = llmReasoning,
                Tier = tier,
                RuleCheck = ruleCheck,
                MatchedTopics = matchedTopics,
                MissingTopics = missingTopics
            });
        }

        // 4) Kullanıcı Kuralı: Yüksek Kredi Avantajı Eşitlik Bozucu ile nihai sıralama!
        return _ruleEngine.RankCandidatesWithHighCreditTieBreaker(recommendations);
    }

    /// <summary>
    /// Öğrencinin tüm geçtiği dersleri tarayıp aynı DEÜ dersine işaret eden ikili N:1 birleştirme
    /// adaylarını (ör. CAL198 + CAL289 -> CME 2207) otomatik tespit eder.
    /// </summary>
    public async Task<List<ManyToOneHint>> DetectManyToOneHintsAsync(
        IReadOnlyList<TranscriptCourse> eligibleCourses,
        IReadOnlyList<DeuCourse> deuCourses,
        CancellationToken ct = default)
    {
        var deuToSources = new Dictionary<string, List<(TranscriptCourse Course, double Score)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var src in eligibleCourses.Where(c => !c.IsConsumed))
        {
            var top = await FindTopCandidatesAsync([src], deuCourses, 3.0, runGeminiDeepAnalysis: false, topK: 2, ct: ct);
            foreach (var cand in top.Where(c => c.EmbeddingSimilarity >= 0.55 && c.EmbeddingSimilarity <= 0.88))
            {
                if (!deuToSources.TryGetValue(cand.DeuCourse.Code, out var list))
                {
                    list = [];
                    deuToSources[cand.DeuCourse.Code] = list;
                }
                list.Add((src, cand.EmbeddingSimilarity));
            }
        }

        var hints = new List<ManyToOneHint>();
        foreach (var kv in deuToSources.Where(kv => kv.Value.Count >= 2))
        {
            var deu = deuCourses.First(d => d.Code.Equals(kv.Key, StringComparison.OrdinalIgnoreCase));
            var ordered = kv.Value.OrderByDescending(x => x.Score).Take(2).ToList();
            hints.Add(new ManyToOneHint(
                DeuCourse: deu,
                SuggestedSources: ordered.Select(x => x.Course).ToList(),
                Reason: $"{string.Join(" + ", ordered.Select(x => x.Course.CourseCode))} dersleri birlikte {deu.Code} ({deu.Title}) için N:1 adayı görünüyor."));
        }

        return hints;
    }

    private async Task<(float[] Vector, bool UsedFallback)> GetOrComputeDeuEmbeddingAsync(
        DeuCourse deu,
        bool useMultilingual,
        CancellationToken ct)
    {
        var cache = useMultilingual ? _deuMultiCache : _deuBgeCache;
        var (text, usedFallback) = SyllabusTextCleaner.BuildAiComparisonText(
            deu.Title,
            deu.SyllabusText,
            deu.WeeklyTopics,
            deu.Objectives);

        if (cache.TryGetValue(deu.Code, out var cached))
            return (cached, usedFallback);

        string lang = useMultilingual ? "TR" : "EN";
        var vec = await _similarityEngine.ComputeEmbeddingAsync(text, lang, ct);
        cache[deu.Code] = vec;
        return (vec, usedFallback);
    }
}

public sealed record ManyToOneHint(
    DeuCourse DeuCourse,
    List<TranscriptCourse> SuggestedSources,
    string Reason
);
