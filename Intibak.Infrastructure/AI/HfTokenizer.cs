using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Intibak.Infrastructure.AI;

/// <summary>
/// HuggingFace tokenizer.json dosyalarını doğrudan C# içinde okuyan hafif, bağımsız tokenizer.
/// Hem BERT WordPiece (bge-small-en-v1.5) hem XLM-RoBERTa Unigram/SentencePiece (multilingual-MiniLM-L12)
/// modellerini sıfır Python bağımlılığıyla destekler.
/// </summary>
public sealed class HfTokenizer
{
    private readonly bool _isWordPiece;
    private readonly int _clsId;
    private readonly int _sepId;
    private readonly int _unkId;
    private readonly int _maxLength;

    // WordPiece sözlüğü
    private readonly Dictionary<string, int>? _wordPieceVocab;

    // Unigram (SentencePiece) sözlüğü + log olasılıkları
    private readonly Dictionary<string, (int Id, double Score)>? _unigramVocab;
    private readonly int _maxUnigramPieceLen;

    private HfTokenizer(
        bool isWordPiece,
        int clsId,
        int sepId,
        int unkId,
        int maxLength,
        Dictionary<string, int>? wordPieceVocab,
        Dictionary<string, (int Id, double Score)>? unigramVocab,
        int maxUnigramPieceLen)
    {
        _isWordPiece = isWordPiece;
        _clsId = clsId;
        _sepId = sepId;
        _unkId = unkId;
        _maxLength = maxLength;
        _wordPieceVocab = wordPieceVocab;
        _unigramVocab = unigramVocab;
        _maxUnigramPieceLen = maxUnigramPieceLen;
    }

    public static HfTokenizer LoadFromFile(string tokenizerJsonPath, int maxLength = 512)
    {
        if (!File.Exists(tokenizerJsonPath))
            throw new FileNotFoundException("tokenizer.json bulunamadı.", tokenizerJsonPath);

        using var stream = File.OpenRead(tokenizerJsonPath);
        using var doc = JsonDocument.Parse(stream);
        var model = doc.RootElement.GetProperty("model");
        string modelType = model.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "WordPiece" : "WordPiece";

        if (modelType.Equals("WordPiece", StringComparison.OrdinalIgnoreCase))
        {
            var vocab = new Dictionary<string, int>(32000, StringComparer.Ordinal);
            foreach (var prop in model.GetProperty("vocab").EnumerateObject())
            {
                vocab[prop.Name] = prop.Value.GetInt32();
            }

            int clsId = vocab.TryGetValue("[CLS]", out var c) ? c : 101;
            int sepId = vocab.TryGetValue("[SEP]", out var s) ? s : 102;
            int unkId = vocab.TryGetValue("[UNK]", out var u) ? u : 100;

            return new HfTokenizer(true, clsId, sepId, unkId, maxLength, vocab, null, 0);
        }
        else
        {
            // SentencePiece / Unigram (multilingual-MiniLM-L12-v2)
            var vocabArr = model.GetProperty("vocab");
            var unigram = new Dictionary<string, (int Id, double Score)>(260000, StringComparer.Ordinal);
            int maxLen = 1;
            int idx = 0;

            foreach (var entry in vocabArr.EnumerateArray())
            {
                string piece = entry[0].GetString() ?? string.Empty;
                double score = entry[1].GetDouble();
                if (!unigram.ContainsKey(piece))
                {
                    unigram[piece] = (idx, score);
                    if (piece.Length > maxLen)
                        maxLen = piece.Length;
                }
                idx++;
            }

            int unkId = model.TryGetProperty("unk_id", out var unkEl) ? unkEl.GetInt32() : 3;
            int clsId = unigram.TryGetValue("<s>", out var sTok) ? sTok.Id : 0;
            int sepId = unigram.TryGetValue("</s>", out var eTok) ? eTok.Id : 2;

            return new HfTokenizer(false, clsId, sepId, unkId, maxLength, null, unigram, Math.Min(maxLen, 32));
        }
    }

    public (long[] InputIds, long[] AttentionMask, long[] TokenTypeIds) Encode(string text)
    {
        var ids = new List<long>(Math.Min(_maxLength, 128)) { _clsId };

        if (!string.IsNullOrWhiteSpace(text))
        {
            if (_isWordPiece)
                EncodeWordPiece(text, ids);
            else
                EncodeUnigram(text, ids);
        }

        if (ids.Count >= _maxLength)
            ids = ids.Take(_maxLength - 1).ToList();

        ids.Add(_sepId);

        int len = ids.Count;
        var inputIds = ids.ToArray();
        var attentionMask = new long[len];
        var tokenTypeIds = new long[len];
        Array.Fill(attentionMask, 1L);

        return (inputIds, attentionMask, tokenTypeIds);
    }

    private void EncodeWordPiece(string text, List<long> output)
    {
        var vocab = _wordPieceVocab!;
        string normalized = StripAccentsAndLower(text);
        var words = BasicSplitWords(normalized);

        foreach (var word in words)
        {
            if (output.Count >= _maxLength - 1)
                break;

            if (vocab.TryGetValue(word, out int wholeId))
            {
                output.Add(wholeId);
                continue;
            }

            // Greedy longest-match-first WordPiece alt-kelime bölme
            int start = 0;
            bool failed = false;
            var subIds = new List<int>();

            while (start < word.Length)
            {
                int end = word.Length;
                int foundId = -1;

                while (start < end)
                {
                    string substr = word[start..end];
                    if (start > 0)
                        substr = "##" + substr;

                    if (vocab.TryGetValue(substr, out int id))
                    {
                        foundId = id;
                        break;
                    }
                    end--;
                }

                if (foundId == -1)
                {
                    failed = true;
                    break;
                }

                subIds.Add(foundId);
                start = end;
            }

            if (failed)
            {
                output.Add(_unkId);
            }
            else
            {
                foreach (var sid in subIds)
                {
                    if (output.Count >= _maxLength - 1)
                        break;
                    output.Add(sid);
                }
            }
        }
    }

    private void EncodeUnigram(string text, List<long> output)
    {
        var vocab = _unigramVocab!;
        // Boşlukları tekilleştir ve SentencePiece '▁' (U+2581) kelime başı işaretini uygula
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawWord in words)
        {
            if (output.Count >= _maxLength - 1)
                break;

            string token = "▁" + rawWord;
            int n = token.Length;

            // Viterbi DP ile en yüksek olasılıklı Unigram alt-kelime bölümlemesi
            var bestScore = new double[n + 1];
            var bestPrev = new int[n + 1];
            var bestId = new int[n + 1];

            Array.Fill(bestScore, double.NegativeInfinity);
            bestScore[0] = 0.0;

            for (int i = 0; i < n; i++)
            {
                if (double.IsNegativeInfinity(bestScore[i]))
                    continue;

                int maxEnd = Math.Min(n, i + _maxUnigramPieceLen);
                bool matchedAny = false;

                for (int j = i + 1; j <= maxEnd; j++)
                {
                    string piece = token[i..j];
                    if (vocab.TryGetValue(piece, out var entry))
                    {
                        matchedAny = true;
                        double candidate = bestScore[i] + entry.Score;
                        if (candidate > bestScore[j])
                        {
                            bestScore[j] = candidate;
                            bestPrev[j] = i;
                            bestId[j] = entry.Id;
                        }
                    }
                }

                if (!matchedAny)
                {
                    double fallback = bestScore[i] - 20.0;
                    if (fallback > bestScore[i + 1])
                    {
                        bestScore[i + 1] = fallback;
                        bestPrev[i + 1] = i;
                        bestId[i + 1] = _unkId;
                    }
                }
            }

            var pieceIds = new List<int>();
            int cur = n;
            while (cur > 0)
            {
                pieceIds.Add(bestId[cur]);
                cur = bestPrev[cur];
            }
            pieceIds.Reverse();

            foreach (var pid in pieceIds)
            {
                if (output.Count >= _maxLength - 1)
                    break;
                output.Add(pid);
            }
        }
    }

    private static string StripAccentsAndLower(string input)
    {
        string lowered = input.ToLowerInvariant();
        string decomposed = lowered.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static List<string> BasicSplitWords(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();

        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else if (char.IsPunctuation(ch) || char.IsSymbol(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                tokens.Add(ch.ToString());
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }
}
