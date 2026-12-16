using Intibak.Core.Interfaces;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Intibak.Infrastructure.AI;

/// <summary>
/// Aşama 1: Tamamen yerel, sıfır maliyetli ve Python gerektirmeyen C# ONNX Embedding Motoru.
/// - İngilizce içerikler için: BAAI/bge-small-en-v1.5 (384 boyut, CLS Pooling + L2 Norm)
/// - Türkçe / Çapraz-Dil içerikler için: paraphrase-multilingual-MiniLM-L12-v2 (384 boyut, Mean Pooling + L2 Norm)
/// </summary>
public sealed class OnnxEmbeddingEngine : ISimilarityEngine, IDisposable
{
    private readonly string _modelsRootDir;
    private readonly object _loadLock = new();

    private InferenceSession? _bgeSession;
    private HfTokenizer? _bgeTokenizer;

    private InferenceSession? _multiSession;
    private HfTokenizer? _multiTokenizer;

    public OnnxEmbeddingEngine(string modelsRootDir)
    {
        _modelsRootDir = modelsRootDir;
    }

    public bool AreModelsAvailable =>
        File.Exists(Path.Combine(_modelsRootDir, "bge-small-en-v1.5", "model_optimized.onnx")) &&
        File.Exists(Path.Combine(_modelsRootDir, "multilingual-minilm-l12", "model_optimized.onnx"));

    public Task<float[]> ComputeEmbeddingAsync(string text, string languageCode, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bool useMultilingual = IsMultilingualPreferred(languageCode, text);
            return useMultilingual ? RunMultilingual(text) : RunBgeSmall(text);
        }, ct);
    }

    /// <summary>
    /// İki L2-normalize edilmiş 384 boyutlu vektör arasındaki kosinüs benzerliğini hesaplar (0.0 - 1.0).
    /// </summary>
    public double ComputeCosineSimilarity(ReadOnlySpan<float> vectorA, ReadOnlySpan<float> vectorB)
    {
        if (vectorA.Length == 0 || vectorA.Length != vectorB.Length)
            return 0.0;

        float dot = DotProduct(vectorA, vectorB);
        float normA = MathF.Sqrt(DotProduct(vectorA, vectorA));
        float normB = MathF.Sqrt(DotProduct(vectorB, vectorB));

        if (normA <= 1e-8f || normB <= 1e-8f)
            return 0.0;

        return Math.Clamp(dot / (double)(normA * normB), -1.0, 1.0);
    }

    private static float DotProduct(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        float sum = 0f;
        for (int i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }

    public static bool IsMultilingualPreferred(string? languageCode, string? text)
    {
        if (!string.IsNullOrWhiteSpace(languageCode) &&
            languageCode.Trim().StartsWith("TR", StringComparison.OrdinalIgnoreCase))
            return true;

        // Dil kodu verilmemişse metinde Türkçe karakter yoğunluğuna bak
        if (!string.IsNullOrEmpty(text))
        {
            int trChars = text.Count(ch => ch is 'ç' or 'ğ' or 'ı' or 'İ' or 'ö' or 'ş' or 'ü' or 'Ç' or 'Ğ' or 'Ö' or 'Ş' or 'Ü');
            if (trChars >= 3)
                return true;
        }

        return false;
    }

    private float[] RunBgeSmall(string text)
    {
        EnsureBgeLoaded();
        var (inputIds, attentionMask, tokenTypeIds) = _bgeTokenizer!.Encode(text);
        return RunInference(_bgeSession!, inputIds, attentionMask, tokenTypeIds, useClsPooling: true);
    }

    private float[] RunMultilingual(string text)
    {
        EnsureMultilingualLoaded();
        var (inputIds, attentionMask, tokenTypeIds) = _multiTokenizer!.Encode(text);
        return RunInference(_multiSession!, inputIds, attentionMask, tokenTypeIds, useClsPooling: false);
    }

    private static float[] RunInference(
        InferenceSession session,
        long[] inputIds,
        long[] attentionMask,
        long[] tokenTypeIds,
        bool useClsPooling)
    {
        int seqLen = inputIds.Length;
        int[] dims = [1, seqLen];

        var inputs = new List<NamedOnnxValue>(3)
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(inputIds, dims)),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(attentionMask, dims)),
            NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(tokenTypeIds, dims))
        };

        using var results = session.Run(inputs);
        var outputTensor = results.First().AsTensor<float>();

        int hiddenSize = outputTensor.Dimensions[2]; // 384
        var embedding = new float[hiddenSize];

        if (useClsPooling)
        {
            // BGE-Small: [CLS] (token index 0) vektörü
            for (int d = 0; d < hiddenSize; d++)
                embedding[d] = outputTensor[0, 0, d];
        }
        else
        {
            // Multilingual MiniLM: attention_mask ağırlıklı Mean Pooling
            float maskSum = 0f;
            for (int t = 0; t < seqLen; t++)
            {
                float m = attentionMask[t];
                if (m <= 0f) continue;
                maskSum += m;
                for (int d = 0; d < hiddenSize; d++)
                    embedding[d] += outputTensor[0, t, d] * m;
            }

            if (maskSum > 0f)
            {
                for (int d = 0; d < hiddenSize; d++)
                    embedding[d] /= maskSum;
            }
        }

        // L2 Normalizasyon (vektör boyunu 1.0 yap -> kosinüs benzerliği = doğrudan iç çarpım!)
        float norm = MathF.Sqrt(DotProduct(embedding, embedding));
        if (norm > 1e-8f)
        {
            for (int d = 0; d < hiddenSize; d++)
                embedding[d] /= norm;
        }

        return embedding;
    }

    private void EnsureBgeLoaded()
    {
        if (_bgeSession is not null) return;
        lock (_loadLock)
        {
            if (_bgeSession is not null) return;
            string dir = Path.Combine(_modelsRootDir, "bge-small-en-v1.5");
            _bgeTokenizer = HfTokenizer.LoadFromFile(Path.Combine(dir, "tokenizer.json"), maxLength: 512);
            _bgeSession = new InferenceSession(Path.Combine(dir, "model_optimized.onnx"));
        }
    }

    private void EnsureMultilingualLoaded()
    {
        if (_multiSession is not null) return;
        lock (_loadLock)
        {
            if (_multiSession is not null) return;
            string dir = Path.Combine(_modelsRootDir, "multilingual-minilm-l12");
            _multiTokenizer = HfTokenizer.LoadFromFile(Path.Combine(dir, "tokenizer.json"), maxLength: 128);
            _multiSession = new InferenceSession(Path.Combine(dir, "model_optimized.onnx"));
        }
    }

    public void Dispose()
    {
        _bgeSession?.Dispose();
        _multiSession?.Dispose();
    }
}
