using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>
/// Neural Russian accentuator over the RUAccent nn_accent ONNX model (ADR 0017),
/// seated behind <see cref="IAccentor"/>. Model, vocabulary and dictionaries are
/// constructor data, mirroring crates/studybible-accent: this adapter does not
/// decide asset packaging or touch the file system itself.
/// </summary>
public sealed class OnnxAccentor : IAccentor, IDisposable
{
    private const float ScoreMin = 0.55f;
    private const int MaxWordChars = 40;
    private const int LabelStressPrimary = 1;

    private readonly InferenceSession _session;
    private readonly IReadOnlyList<string> _inputNames;
    private readonly Dictionary<string, long> _vocab;
    private readonly long _bos;
    private readonly long _eos;
    private readonly long _unk;
    private readonly Dictionary<string, string> _yo;
    private readonly Dictionary<string, string> _lexicon;
    private bool _disposed;

    public OnnxAccentor(byte[] modelOnnx, string vocab, string? yoWordsTsv = null, string? lexiconTsv = null)
    {
        if (modelOnnx is null || modelOnnx.Length == 0)
        {
            throw new ArgumentException("ONNX model bytes are empty", nameof(modelOnnx));
        }
        _vocab = ParseVocab(vocab);
        _bos = RequiredToken("[bos]");
        _eos = RequiredToken("[eos]");
        _unk = RequiredToken("[unk]");
        _session = new InferenceSession(modelOnnx);
        _inputNames = _session.InputMetadata.Keys.ToArray();
        _yo = ParseTsv(yoWordsTsv);
        _lexicon = ParseTsv(lexiconTsv);
    }

    private long RequiredToken(string token)
    {
        if (!_vocab.TryGetValue(token, out var id))
        {
            throw new InvalidDataException("vocab.txt: missing token " + token);
        }
        return id;
    }

    private static Dictionary<string, long> ParseVocab(string vocab)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        var lines = (vocab ?? string.Empty).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var token = lines[i].TrimEnd('\r');
            if (!result.ContainsKey(token))
            {
                result[token] = i;
            }
        }
        return result;
    }

    private static Dictionary<string, string> ParseTsv(string? tsv)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (tsv is null)
        {
            return result;
        }
        foreach (var rawLine in tsv.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }
            var key = line.Substring(0, tab);
            var value = line.Substring(tab + 1);
            if (key.Length > 0 && value.Length > 0)
            {
                result[key] = value;
            }
        }
        return result;
    }

    /// <summary>Stress one word with the neural model: U+0301 after the stressed vowel.</summary>
    public string AccentWord(string word)
    {
        if (_disposed || word.Length == 0 || word.Length > MaxWordChars || HasAccentOrYo(word) || VowelCount(word) <= 1)
        {
            return word;
        }
        var chars = word.ToCharArray();
        var ids = new long[chars.Length + 2];
        ids[0] = _bos;
        for (var i = 0; i < chars.Length; i++)
        {
            var key = char.ToLowerInvariant(chars[i]).ToString();
            ids[i + 1] = _vocab.TryGetValue(key, out var id) ? id : _unk;
        }
        ids[ids.Length - 1] = _eos;
        var seq = ids.Length;

        var inputs = new List<NamedOnnxValue>(_inputNames.Count);
        foreach (var name in _inputNames)
        {
            long[] data;
            if (name == "input_ids")
            {
                data = (long[])ids.Clone();
            }
            else if (name == "attention_mask")
            {
                data = Enumerable.Repeat(1L, seq).ToArray();
            }
            else
            {
                data = new long[seq];
            }
            inputs.Add(NamedOnnxValue.CreateFromTensor(name, new DenseTensor<long>(data, new[] { 1, seq })));
        }

        Tensor<float> logits;
        try
        {
            using var output = _session.Run(inputs);
            logits = output[0].AsTensor<float>();
        }
        catch (OnnxRuntimeException)
        {
            return word;
        }
        var dimensions = logits.Dimensions;
        if (dimensions.Length != 3 || dimensions[0] != 1 || dimensions[1] != seq || dimensions[2] <= LabelStressPrimary)
        {
            return word;
        }

        var bestPos = -1;
        var bestScore = 0f;
        var labels = dimensions[2];
        for (var i = 1; i < seq; i++)
        {
            var argmax = 0;
            var max = float.NegativeInfinity;
            for (var label = 0; label < labels; label++)
            {
                var value = logits[0, i, label];
                if (value > max)
                {
                    max = value;
                    argmax = label;
                }
            }
            if (argmax != LabelStressPrimary)
            {
                continue;
            }
            var sum = 0f;
            for (var label = 0; label < labels; label++)
            {
                sum += MathF.Exp(logits[0, i, label] - max);
            }
            var score = MathF.Exp(logits[0, i, LabelStressPrimary] - max) / sum;
            var pos = i - 1;
            if (score >= ScoreMin && pos < chars.Length && score > bestScore)
            {
                bestPos = pos;
                bestScore = score;
            }
        }
        if (bestPos < 0 || !IsVowel(chars[bestPos]))
        {
            return word;
        }
        var result = new StringBuilder(word.Length + 2);
        for (var i = 0; i < chars.Length; i++)
        {
            result.Append(chars[i]);
            if (i == bestPos)
            {
                result.Append(AccentMark.Char);
            }
        }
        return result.ToString();
    }

    /// <summary>Stress text: word splitting, punctuation, spacing and case preserved.</summary>
    public string AccentText(string text)
    {
        var output = new StringBuilder(text.Length + 16);
        var word = new StringBuilder();

        void Flush()
        {
            if (word.Length == 0)
            {
                return;
            }
            var w = word.ToString();
            var lead = 0;
            while (lead < w.Length && w[lead] == '-')
            {
                lead++;
            }
            var trail = 0;
            while (trail < w.Length - lead && w[w.Length - 1 - trail] == '-')
            {
                trail++;
            }
            if (lead + trail >= w.Length)
            {
                output.Append(w);
            }
            else
            {
                output.Append(w, 0, lead);
                output.Append(AccentOrYo(w.Substring(lead, w.Length - lead - trail)));
                output.Append(w, w.Length - trail, trail);
            }
            word.Clear();
        }

        foreach (var c in text)
        {
            if (IsWordChar(c))
            {
                word.Append(c);
            }
            else
            {
                Flush();
                output.Append(c);
            }
        }
        Flush();
        return output.ToString();
    }

    private string AccentOrYo(string word)
    {
        if (word.Length == 0 || HasAccentOrYo(word))
        {
            return word;
        }
        var lower = word.ToLowerInvariant();
        string DictRep(string rep)
        {
            var anyUpper = false;
            var anyLower = false;
            foreach (var c in word)
            {
                if (char.IsUpper(c)) anyUpper = true;
                if (char.IsLower(c)) anyLower = true;
            }
            if (anyUpper && !anyLower)
            {
                return rep.ToUpperInvariant();
            }
            if (word.Length > 0 && char.IsUpper(word[0]) && rep.Length > 0)
            {
                return char.ToUpperInvariant(rep[0]) + rep.Substring(1);
            }
            return rep;
        }

        if (_yo.TryGetValue(lower, out var yoRep))
        {
            return DictRep(yoRep);
        }
        if (VowelCount(word) <= 1)
        {
            return word;
        }
        if (_lexicon.TryGetValue(lower, out var lexRep))
        {
            return DictRep(lexRep);
        }
        return AccentWord(word);
    }

    private static bool HasAccentOrYo(string word)
    {
        foreach (var c in word)
        {
            if (c == AccentMark.Char || c == 'ё' || c == 'Ё')
            {
                return true;
            }
        }
        return false;
    }

    private static int VowelCount(string word)
    {
        var count = 0;
        foreach (var c in word)
        {
            if (IsVowel(c))
            {
                count++;
            }
        }
        return count;
    }

    private static bool IsWordChar(char c) =>
        c == '-' || c == AccentMark.Char || c is >= '\u0400' and <= '\u04FF';

    private static bool IsVowel(char c) =>
        char.ToLowerInvariant(c) is 'а' or 'е' or 'ё' or 'и' or 'о' or 'у' or 'ы' or 'э' or 'ю' or 'я';

    public void Dispose()
    {
        if (!_disposed)
        {
            _session.Dispose();
            _disposed = true;
        }
    }
}
