using Intibak.Core.Models;
using Intibak.Infrastructure.AI;

namespace Intibak.Tests;

public class OnnxEmbeddingTests
{
    private static string ResolveModelsDir()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && cur is not null; i++)
        {
            string cand = Path.Combine(cur.FullName, "models");
            if (Directory.Exists(cand))
                return cand;
            cur = cur.Parent;
        }
        return Path.Combine(AppContext.BaseDirectory, "models");
    }

    [Fact]
    public async Task BgeSmall_EnglishCourses_RanksMatchingCourseSignificantlyHigherThanUnrelated()
    {
        using var engine = new OnnxEmbeddingEngine(ResolveModelsDir());
        if (!engine.AreModelsAvailable)
            return;

        string deuDataStructures =
            "Data Structures\nObject Oriented Programming Design Principles, Recursion, Priority Queue, List, Dictionary, Hash Tables, Collision Resolution, Graphs, Shortest Paths, Binary Search Trees, AVL Trees, Red-Black Trees";
        string kbDataStructures =
            "Data Structures\nArrays, Linked Lists, Stacks, Queues, Recursion, Trees, Binary Search Trees, AVL Trees, Hashing, Graph Traversals, Dijkstra Shortest Path";
        string kbChemistry =
            "General Chemistry\nAtoms, Molecules, Stoichiometry, Chemical Bonding, Gases, Thermochemistry, Acids and Bases, Electrochemistry";

        var vDeu = await engine.ComputeEmbeddingAsync(deuDataStructures, "EN");
        var vMatch = await engine.ComputeEmbeddingAsync(kbDataStructures, "EN");
        var vUnrelated = await engine.ComputeEmbeddingAsync(kbChemistry, "EN");

        Assert.Equal(384, vDeu.Length);
        Assert.Equal(384, vMatch.Length);

        double simMatch = engine.ComputeCosineSimilarity(vDeu, vMatch);
        double simUnrelated = engine.ComputeCosineSimilarity(vDeu, vUnrelated);

        Assert.True(simMatch > 0.75, $"Benzer ders skoru > 0.75 olmalı, bulunan: {simMatch:F4}");
        Assert.True(simMatch - simUnrelated > 0.25,
            $"Benzer ({simMatch:F4}) ile alakasız ({simUnrelated:F4}) arasında belirgin fark olmalı!");
    }

    [Fact]
    public async Task MultilingualSbert_TurkishToEnglishCrossLingual_MatchesCorrectly()
    {
        using var engine = new OnnxEmbeddingEngine(ResolveModelsDir());
        if (!engine.AreModelsAvailable)
            return;

        string trOperatingSystems =
            "İşletim Sistemleri\nSüreç yönetimi, iş parçacıkları, CPU zamanlama, kilitlenme (deadlock), bellek yönetimi, sanal bellek, sayfalama, dosya sistemleri";
        string enOperatingSystems =
            "Operating Systems\nProcess management, threads, CPU scheduling, synchronization, deadlocks, memory management, virtual memory, paging, file systems";
        string enCalculus =
            "Calculus I\nLimits, continuity, derivatives, chain rule, integrals, curve sketching, series";

        var vTr = await engine.ComputeEmbeddingAsync(trOperatingSystems, "TR");
        var vEnMatch = await engine.ComputeEmbeddingAsync(enOperatingSystems, "TR");
        var vEnOther = await engine.ComputeEmbeddingAsync(enCalculus, "TR");

        Assert.Equal(384, vTr.Length);
        double simMatch = engine.ComputeCosineSimilarity(vTr, vEnMatch);
        double simOther = engine.ComputeCosineSimilarity(vTr, vEnOther);

        Assert.True(simMatch > 0.65, $"TR->EN eşleşen ders skoru > 0.65 olmalı, bulunan: {simMatch:F4}");
        Assert.True(simMatch > simOther + 0.25,
            $"TR->EN eşleşen ({simMatch:F4}) alakasızdan ({simOther:F4}) çok daha yüksek olmalı!");
    }

    [Fact]
    public async Task GeminiLlmService_CalculusVsDiffEq_DropsFalsePositiveToLowCoverage()
    {
        var gemini = new GeminiLlmService();
        if (!gemini.IsConfigured)
            return; // Ortamda GEMINI_API_KEY yoksa atla

        var deuDiffEq = new DeuCourse
        {
            Code = "CME 2207",
            Title = "Engineering Mathematics",
            SyllabusText = "Linear Algebra, Matrices, Determinants, Eigenvalues and Eigenvectors, First and Higher Order Ordinary Differential Equations, Laplace Transforms, Fourier Series",
            WeeklyTopics =
            [
                "W1: Matrices and Linear Systems",
                "W4: Eigenvalues and Eigenvectors",
                "W8: First Order Ordinary Differential Equations",
                "W11: Laplace Transforms"
            ]
        };

        var result = await gemini.AnalyzeTopicCoverageAsync(
            externalCourseTitle: "CAL195 Mathematics I",
            externalSyllabus: "Functions and graphs, limits, continuity, derivatives, chain rule, implicit differentiation, L'Hospital rule, curve sketching, asymptotes.",
            targetDeuCourse: deuDiffEq);

        Assert.True(result.CoveragePercent < 30.0,
            $"Calculus I vs Eng. Math/Diff Eq kapsamı < %30 olmalı, bulunan: {result.CoveragePercent}");
        Assert.NotEmpty(result.MissingTopics);
        Assert.False(string.IsNullOrWhiteSpace(result.ReasoningSummary));
    }
}
