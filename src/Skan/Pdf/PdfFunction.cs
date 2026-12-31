using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Functions that turn the amount of an ink into a colour (7.10): sampled, exponential and joined ones. Those written as programs are not run.</summary>
internal static class PdfFunction
{
    /// <summary>The values at <paramref name="x"/>, or null when the function is of another kind or damaged.</summary>
    public static double[]? At(PdfFile file, object? function, double x, ReadContext context, int depth = 0)
    {
        context.Work();
        if (depth > 4) return null;
        if (file.Get(function) is List<object?> each) // one function for every value
        {
            if (each.Count > 32) return null;
            var all = new List<double>();
            foreach (var one in each) if (At(file, one, x, context, depth + 1) is [var value, ..]) all.Add(value); else return null;
            return [.. all];
        }
        if (file.DictOf(function) is not { } dict || file.NumbersOf(dict["Domain"], 2) is not { } domain) return null;
        x = Math.Clamp(x, Math.Min(domain[0], domain[1]), Math.Max(domain[0], domain[1]));
        switch (file.IntOf(dict["FunctionType"], -1))
        {
            case 2:
                double[] from = Numbers(dict["C0"]) ?? [0], to = Numbers(dict["C1"]) ?? [1];
                context.Work(from.Length);
                var power = Math.Pow(x, file.NumberOf(dict["N"], 1));
                return [.. from.Zip(to, (a, b) => a + power * (b - a))];
            case 3:
                if (file.Get(dict["Functions"]) is not List<object?> { Count: > 0 } parts || Numbers(dict["Bounds"]) is not { } bounds || bounds.Length != parts.Count - 1 || Numbers(dict["Encode"]) is not { } encode || encode.Length < 2 * parts.Count) return null;
                var i = 0;
                while (i < bounds.Length && x >= bounds[i]) i++;
                double low = i == 0 ? domain[0] : bounds[i - 1], high = i == bounds.Length ? domain[1] : bounds[i];
                return At(file, parts[i], high > low ? encode[2 * i] + (x - low) * (encode[2 * i + 1] - encode[2 * i]) / (high - low) : encode[2 * i], context, depth + 1);
            case 0:
                if (file.Get(function) is not PdfStream stream || Numbers(dict["Range"]) is not { Length: >= 2 } range || Numbers(dict["Size"]) is not [var size and >= 1 and < 1 << 20]) return null;
                var bits = file.IntOf(dict["BitsPerSample"]);
                if (bits is not (8 or 16)) return null;
                var data = file.Data(stream).Span;
                var count = range.Length / 2;
                context.Work(count);
                var place = domain[1] > domain[0] ? (x - domain[0]) / (domain[1] - domain[0]) * (size - 1) : 0;
                var first = (int)place;
                var output = new double[count];
                for (var k = 0; k < count; k++)
                {
                    double a = Sample(data, (long)first * count + k), b = Sample(data, Math.Min(first + 1L, (int)size - 1) * count + k);
                    output[k] = range[2 * k] + (a + (b - a) * (place - first)) * (range[2 * k + 1] - range[2 * k]);
                }
                return output;
                double Sample(ReadOnlySpan<byte> d, long index) => bits == 8 ? index < d.Length ? d[(int)index] / 255.0 : 0 : 2 * index + 1 < d.Length ? (d[(int)(2 * index)] << 8 | d[(int)(2 * index) + 1]) / 65535.0 : 0;
            default:
                return null;
        }

        double[]? Numbers(object? o) => file.Get(o) is List<object?> { Count: < 4096 } list ? file.NumbersOf(list, list.Count) : null;
    }
}
