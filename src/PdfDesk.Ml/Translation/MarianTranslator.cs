using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace PdfDesk.Ml.Translation;

/// <summary>Marian (OPUS-MT) 超参：全部来自 config.json，不要写死。</summary>
internal sealed class MarianConfig
{
    public int EosId { get; init; }

    public int PadId { get; init; } = 65_000;

    public int DecoderStartId { get; init; } = 65_000;

    public int VocabSize { get; init; } = 65_001;

    public int DecoderHeads { get; init; } = 8;

    public int DModel { get; init; } = 512;

    /// <summary>bad_words_ids（本模型是 pad）：贪心时手动屏蔽，否则偶发把 pad 当译文吐出来。</summary>
    public HashSet<int> BadWords { get; } = [];

    public static MarianConfig Load(string directory)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "config.json")));
        JsonElement root = doc.RootElement;
        int GetInt(string name, int fallback)
            => root.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.Number
                ? element.GetInt32()
                : fallback;

        var config = new MarianConfig
        {
            EosId = GetInt("eos_token_id", 0),
            PadId = GetInt("pad_token_id", 65_000),
            DecoderStartId = GetInt("decoder_start_token_id", 65_000),
            VocabSize = GetInt("vocab_size", 65_001),
            DecoderHeads = GetInt("decoder_attention_heads", 8),
            DModel = GetInt("d_model", 512),
        };

        if (root.TryGetProperty("bad_words_ids", out JsonElement bad) && bad.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement group in bad.EnumerateArray())
            {
                foreach (JsonElement id in group.EnumerateArray())
                {
                    config.BadWords.Add(id.GetInt32());
                }
            }
        }

        return config;
    }
}

/// <summary>
/// spm id 与模型 id 的桥。
///
/// 这是离线翻译最重要的一处「静默错误源」：config.vocab_size = 65001，而 source.spm / target.spm
/// 只有约 32000 片；模型真正的 id 空间是仓库里的 vocab.json（65001 条）。
/// 直接把 spm id 喂进模型不会抛异常，只会得到通顺但完全不相关的译文。
/// </summary>
internal sealed class VocabBridge
{
    private readonly Dictionary<string, int> _pieceToModel;
    private readonly Dictionary<int, string> _modelToPiece;
    private readonly Dictionary<string, int> _pieceToSpm = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _spmToPiece = new();

    public VocabBridge(string directory, SentencePieceTokenizer spm)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "vocab.json")));
        int count = doc.RootElement.GetPropertyCount();
        _pieceToModel = new Dictionary<string, int>(count, StringComparer.Ordinal);
        _modelToPiece = new Dictionary<int, string>(count);
        foreach (JsonProperty property in doc.RootElement.EnumerateObject())
        {
            int id = property.Value.GetInt32();
            _pieceToModel[property.Name] = id;
            _modelToPiece[id] = property.Name;
        }

        if (spm.Vocabulary is { } vocabulary)
        {
            foreach ((string piece, int id) in vocabulary)
            {
                _pieceToSpm[piece] = id;
                _spmToPiece[id] = piece;
            }
        }
    }

    public string PieceOf(int modelId) => _modelToPiece.TryGetValue(modelId, out string? piece) ? piece : $"<{modelId}?>";

    public int ToModelId(int spmId)
        => _spmToPiece.TryGetValue(spmId, out string? piece) && _pieceToModel.TryGetValue(piece, out int modelId)
            ? modelId
            : 1;

    public string Decode(IReadOnlyList<int> modelIds, SentencePieceTokenizer spm)
    {
        var spmIds = new List<int>(modelIds.Count);
        var unmatched = new StringBuilder();
        foreach (int id in modelIds)
        {
            if (!_modelToPiece.TryGetValue(id, out string? piece))
            {
                continue;
            }

            if (_pieceToSpm.TryGetValue(piece, out int spmId))
            {
                spmIds.Add(spmId);
            }
            else
            {
                unmatched.Append(piece.Replace('▁', ' '));
            }
        }

        string text = spmIds.Count > 0 ? spm.Decode(spmIds, considerSpecialTokens: false) : "";
        return (text + unmatched).Replace('▁', ' ').Trim();
    }
}

/// <summary>sentencepiece 加载（Marian 的 spm 是 unigram；不添加 BOS，源句末尾补 &lt;/s&gt;）。</summary>
internal static class SpmLoader
{
    public static SentencePieceTokenizer Open(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return SentencePieceTokenizer.Create(
            stream, addBeginningOfSentence: false, addEndOfSentence: true, specialTokens: null);
    }
}

/// <summary>
/// OPUS-MT (Marian) 的 ONNX 推理：编码 + 贪心解码（beam=1）。
///
/// 三个必须遵守的实测结论：
/// 1. 用拆分版 decoder_model + decoder_with_past_model，不要用 merged；
/// 2. Run 返回的张量底层随结果集释放而失效，作为下一轮输入前必须拷贝；
/// 3. 输入输出一律按名字找，不按下标（decoder 的输入顺序与直觉不同）。
/// </summary>
internal sealed class MarianTranslator : IDisposable
{
    private const int MaxNewTokens = 128;

    private readonly InferenceSession _encoder;
    private readonly InferenceSession _decoderFirst;
    private readonly InferenceSession _decoderPast;
    private readonly SentencePieceTokenizer _source;
    private readonly SentencePieceTokenizer _target;
    private readonly VocabBridge _sourceVocab;
    private readonly VocabBridge _targetVocab;
    private readonly MarianConfig _config;

    private readonly string _encoderInputIds;
    private readonly string _encoderMask;
    private readonly string _encoderOutput;
    private readonly string[] _firstPresent;
    private readonly string[] _pastNames;
    private readonly string[] _pastPresent;
    private readonly string _logitsName;

    public MarianTranslator(string directory)
    {
        _config = MarianConfig.Load(directory);

        // 线程数取一半：ONNX 默认吃满所有核，会和 UI/渲染抢 CPU 导致拖动卡顿
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
        };
        _encoder = new InferenceSession(Path.Combine(directory, "encoder_model_quantized.onnx"), options);
        _decoderFirst = new InferenceSession(Path.Combine(directory, "decoder_model_quantized.onnx"), options);
        _decoderPast = new InferenceSession(Path.Combine(directory, "decoder_with_past_model_quantized.onnx"), options);

        _source = SpmLoader.Open(Path.Combine(directory, "source.spm"));
        _target = SpmLoader.Open(Path.Combine(directory, "target.spm"));
        _sourceVocab = new VocabBridge(directory, _source);
        _targetVocab = new VocabBridge(directory, _target);

        string[] encoderInputs = _encoder.InputMetadata.Keys.ToArray();
        _encoderInputIds = encoderInputs.First(n => n == "input_ids");
        _encoderMask = encoderInputs.First(n => n.EndsWith("attention_mask", StringComparison.Ordinal));
        _encoderOutput = _encoder.OutputMetadata.Keys.First(n => n.Contains("hidden", StringComparison.Ordinal));

        _firstPresent = _decoderFirst.OutputMetadata.Keys
            .Where(n => n.StartsWith("present", StringComparison.Ordinal)).ToArray();
        _pastNames = _decoderPast.InputMetadata.Keys
            .Where(n => n.StartsWith("past_key_values", StringComparison.Ordinal)).ToArray();
        _pastPresent = _decoderPast.OutputMetadata.Keys
            .Where(n => n.StartsWith("present", StringComparison.Ordinal)).ToArray();
        _logitsName = _decoderPast.OutputMetadata.Keys.First(n => n.Contains("logits", StringComparison.Ordinal));
    }

    /// <summary>翻译一句（调用方负责按句切分与串行化）</summary>
    public (string Text, int Tokens) Translate(string text)
    {
        long[] sourceIds = _source.EncodeToIds(text).Select(id => (long)_sourceVocab.ToModelId(id)).ToArray();
        if (sourceIds.Length == 0)
        {
            return ("", 0);
        }

        int length = sourceIds.Length;
        var mask = new DenseTensor<long>(Enumerable.Repeat(1L, length).ToArray(), [1, length]);

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> encoded = _encoder.Run(
        [
            NamedOnnxValue.CreateFromTensor(_encoderInputIds, new DenseTensor<long>(sourceIds, [1, length])),
            NamedOnnxValue.CreateFromTensor(_encoderMask, mask),
        ], [_encoderOutput]);

        NamedOnnxValue hidden = NamedOnnxValue.CreateFromTensor(
            "encoder_hidden_states", Clone(encoded.First(r => r.Name == _encoderOutput).AsTensor<float>()));

        List<int> generated = GreedyDecode(hidden, mask);
        return (_targetVocab.Decode(generated, _target), generated.Count);
    }

    private List<int> GreedyDecode(NamedOnnxValue hidden, DenseTensor<long> maskTensor)
    {
        var generated = new List<int>();
        NamedOnnxValue mask = NamedOnnxValue.CreateFromTensor("encoder_attention_mask", maskTensor);

        int next;
        List<NamedOnnxValue> past;
        using (IDisposableReadOnlyCollection<DisposableNamedOnnxValue> first = _decoderFirst.Run(
        [
            NamedOnnxValue.CreateFromTensor("input_ids",
                new DenseTensor<long>(new[] { (long)_config.DecoderStartId }, [1, 1])),
            hidden,
            mask,
        ], _firstPresent.Prepend(_logitsName).ToArray()))
        {
            next = ArgMax(first.First(r => r.Name == _logitsName).AsTensor<float>());
            past = _pastNames
                .Select(n => NamedOnnxValue.CreateFromTensor(
                    n, Clone(Find(first, "present" + n["past_key_values".Length..]))))
                .ToList();
        }

        if (next == _config.EosId)
        {
            return generated;
        }

        generated.Add(next);

        var encoderPast = new Dictionary<string, NamedOnnxValue>();
        for (int i = 0; i < _pastNames.Length; i++)
        {
            if (_pastNames[i].Contains(".encoder.", StringComparison.Ordinal))
            {
                encoderPast[_pastNames[i]] = past[i];
            }
        }

        string[] outNames = _pastPresent.Prepend(_logitsName).ToArray();
        while (generated.Count < MaxNewTokens)
        {
            var inputs = new List<NamedOnnxValue>(2 + past.Count)
            {
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(new[] { (long)next }, [1, 1])),
                mask,
            };
            inputs.AddRange(past);

            using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> step = _decoderPast.Run(inputs, outNames);
            next = ArgMax(step.First(r => r.Name == _logitsName).AsTensor<float>());
            if (next == _config.EosId)
            {
                break;
            }

            generated.Add(next);

            // 短片段上 OPUS-MT 会整段复读（pdf → pdf pdf … 直到 token 上限）。
            // 一旦已生成的内容本身就是同一块的重复，就没必要继续解码了；
            // 输出清理会把重复块合并成一块。
            if (IsWholeTokenRepetition(generated))
            {
                break;
            }

            var nextPast = new List<NamedOnnxValue>(_pastNames.Length);
            foreach (string name in _pastNames)
            {
                nextPast.Add(encoderPast.TryGetValue(name, out NamedOnnxValue? cached)
                    ? cached
                    : NamedOnnxValue.CreateFromTensor(
                        name, Clone(Find(step, "present" + name["past_key_values".Length..]))));
            }

            past = nextPast;
        }

        return generated;
    }

    private static Tensor<float> Find(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results, string name)
        => results.First(r => r.Name == name).AsTensor<float>();

    /// <summary>ORT 1.32 的结果张量是 OrtValueTensor，直接当下一轮输入会抛异常，必须拷贝。</summary>
    private static DenseTensor<float> Clone(Tensor<float> tensor)
        => new(tensor.ToArray(), tensor.Dimensions.ToArray());

    /// <summary>logits 形状 [1, L, vocab]，取最后一个位置做 argmax，并屏蔽 bad_words。</summary>
    private int ArgMax(Tensor<float> logits)
    {
        int vocab = (int)logits.Dimensions[^1];
        int offset = ((int)logits.Length / vocab - 1) * vocab;
        int best = 0;
        float bestValue = float.NegativeInfinity;
        for (int i = 0; i < vocab; i++)
        {
            if (_config.BadWords.Contains(i))
            {
                continue;
            }

            float value = logits.GetValue(offset + i);
            if (value > bestValue)
            {
                bestValue = value;
                best = i;
            }
        }

        return best;
    }

    /// <summary>已生成的 token 序列是否整段由同一块重复组成（周期可为 1）。</summary>
    internal static bool IsWholeTokenRepetition(IReadOnlyList<int> tokens)
    {
        int n = tokens.Count;
        if (n < 2)
        {
            return false;
        }

        for (int period = 1; period <= n / 2; period++)
        {
            if (n % period != 0)
            {
                continue;
            }

            bool same = true;
            for (int i = period; i < n; i++)
            {
                if (tokens[i] != tokens[i % period])
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        _encoder.Dispose();
        _decoderFirst.Dispose();
        _decoderPast.Dispose();
    }
}
