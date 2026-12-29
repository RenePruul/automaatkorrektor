using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Automaatkorrektor.Core;

/// <summary>
/// The language model of py3langid 0.4.0: a naive Bayes classifier over byte sequences, which a
/// state machine finds in the UTF-8 text. The file is made by tools/convert_language_model.py.
/// </summary>
internal sealed class LanguageModel
{
    private const string ResourceName = "Automaatkorrektor.Core.Model.language-model.br";
    private const int FormatVersion = 1;

    private readonly string[] _languages;
    private readonly float[] _priors;
    private readonly ushort[] _rowOfState;
    private readonly int[] _featureOfState;

    // A row of the transition table is stored as its differences from the row of the start state.
    private readonly int[] _startRow;
    private readonly int[] _rowStarts;
    private readonly byte[] _differenceBytes;
    private readonly int[] _differenceStates;

    /// <summary>One row for each feature, with one weight for each language.</summary>
    private readonly Half[] _weights;

    private LanguageModel(Stream stream)
    {
        if (!Read<byte>(stream, 4).AsSpan().SequenceEqual("AKLM"u8))
        {
            throw new InvalidDataException("Not a language model.");
        }

        if (Read<int>(stream, 6) is not [FormatVersion, var nameLength, var languages, var features, var states, var rows])
        {
            throw new InvalidDataException("Unsupported language model version.");
        }

        _languages = Encoding.ASCII.GetString(Read<byte>(stream, nameLength)).Split('\n');
        _priors = Read<float>(stream, languages);
        _rowOfState = Read<ushort>(stream, states);
        _featureOfState = Read<int>(stream, states);
        _startRow = Read<int>(stream, 256);
        _rowStarts = Read<int>(stream, rows + 1);
        _differenceBytes = Read<byte>(stream, _rowStarts[^1]);
        _differenceStates = Read<int>(stream, _rowStarts[^1]);
        _weights = Read<Half>(stream, features * languages);
    }

    public static LanguageModel Load()
    {
        using var resource =
            typeof(LanguageModel).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException("The language model is missing.");
        using var stream = new BrotliStream(resource, CompressionMode.Decompress);
        return new LanguageModel(stream);
    }

    /// <summary>The most likely language and its probability. Without known sequences all are equally likely.</summary>
    public (string Language, double Probability) Classify(ReadOnlySpan<byte> utf8)
    {
        var scores = Score(utf8);

        // Dividing by the square root of the length keeps the probabilities comparable between lengths.
        var scale = 1 / Math.Sqrt(Math.Max(utf8.Length, 1));
        var highest = scores.Max();
        var total = 0.0;
        for (var i = 0; i < scores.Length; i++)
        {
            scores[i] = Math.Exp((scores[i] - highest) * scale);
            total += scores[i];
        }

        // Some languages have two entries, one for each script.
        var best = _languages
            .Zip(scores)
            .GroupBy(entry => entry.First, entry => entry.Second)
            .Select(group => (Language: group.Key, Probability: group.Sum() / total))
            .MaxBy(entry => entry.Probability);
        return best;
    }

    private double[] Score(ReadOnlySpan<byte> utf8)
    {
        var scores = new double[_languages.Length];
        var counts = CountFeatures(utf8);
        if (counts.Count == 0)
        {
            return scores;
        }

        for (var i = 0; i < scores.Length; i++)
        {
            scores[i] = _priors[i];
        }

        foreach (var (feature, count) in counts)
        {
            var frequency = Math.Log(1 + count);
            var weights = _weights.AsSpan(feature * scores.Length, scores.Length);
            for (var i = 0; i < scores.Length; i++)
            {
                scores[i] += frequency * (double)weights[i];
            }
        }

        return scores;
    }

    private Dictionary<int, int> CountFeatures(ReadOnlySpan<byte> utf8)
    {
        var counts = new Dictionary<int, int>();
        var state = 0;
        foreach (var letter in utf8)
        {
            state = NextState(state, letter);
            var feature = _featureOfState[state];
            if (feature >= 0)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(counts, feature, out _)++;
            }
        }

        return counts;
    }

    private int NextState(int state, byte letter)
    {
        var row = _rowOfState[state];
        var start = _rowStarts[row];
        var index = _differenceBytes.AsSpan(start, _rowStarts[row + 1] - start).IndexOf(letter);
        return index < 0 ? _startRow[letter] : _differenceStates[start + index];
    }

    private static T[] Read<T>(Stream stream, int count)
        where T : unmanaged
    {
        var values = new T[count];
        stream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }
}
