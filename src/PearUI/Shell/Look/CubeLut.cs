using System.Globalization;
using System.IO;

namespace PearUI.Shell.Look;

/// <summary>A colour look (.cube file, 1D or 3D) and a test picture to show it on. Plain C# so the tests can link it.</summary>
internal sealed class CubeLut
{
    private const int MostSize3D = 129, MostSize1D = 65536;
    private readonly float[] _table;   // red changes fastest
    private readonly bool _is3D;
    private readonly float[] _min, _max;

    public int Size { get; }
    public string Title { get; }

    private CubeLut(float[] table, int size, bool is3D, string title, float[] min, float[] max) => (_table, Size, _is3D, Title, _min, _max) = (table, size, is3D, title, min, max);

    /// <summary>Null when it isn't one, or not a whole one.</summary>
    public static CubeLut Read(TextReader file)
    {
        string title = null;
        int size = 0, n = 0;
        bool is3D = false;
        float[] table = null, min = { 0, 0, 0 }, max = { 1, 1, 1 };
        while (file.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (char.IsLetter(line[0]) && !line.StartsWith("nan", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("inf", StringComparison.OrdinalIgnoreCase))
            {
                var words = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                switch (words[0])
                {
                    case "TITLE": title = line[5..].Trim().Trim('"'); break;
                    case "LUT_3D_SIZE" or "LUT_1D_SIZE":
                        if (table != null || words.Length < 2 || !int.TryParse(words[1], out size)) return null;
                        is3D = words[0] == "LUT_3D_SIZE";
                        if (size < 2 || size > (is3D ? MostSize3D : MostSize1D)) return null;
                        table = new float[3 * (is3D ? size * size * size : size)];
                        break;
                    case "DOMAIN_MIN": if (!Three(line[10..], min, 0)) return null; break;
                    case "DOMAIN_MAX": if (!Three(line[10..], max, 0)) return null; break;
                    case "LUT_3D_INPUT_RANGE" or "LUT_1D_INPUT_RANGE":
                        if (words.Length < 3 || !Number(words[1], out float lo) || !Number(words[2], out float hi)) return null;
                        (min, max) = (new[] { lo, lo, lo }, new[] { hi, hi, hi });
                        break;
                }
                continue;
            }
            if (table == null || n >= table.Length || !Three(line, table, n)) return null;
            n += 3;
        }
        return table != null && n == table.Length && Enumerable.Range(0, 3).All(i => max[i] > min[i]) ? new(table, size, is3D, title, min, max) : null;
    }

    private static bool Number(ReadOnlySpan<char> s, out float f) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && float.IsFinite(f);

    private static bool Three(ReadOnlySpan<char> s, float[] into, int at)
    {
        for (int i = 0; i < 3; i++)
        {
            s = s.TrimStart();
            int end = s.IndexOfAny(' ', '\t');
            if (!Number(end < 0 ? s : s[..end], out into[at + i])) return false;
            s = end < 0 ? default : s[end..];
        }
        return s.Trim().Length == 0;
    }

    public (float R, float G, float B) Apply(float r, float g, float b)
    {
        float x = Place(r, 0), y = Place(g, 1), z = Place(b, 2);
        if (!_is3D) return (Along(x, 0), Along(y, 1), Along(z, 2));
        int x0 = Math.Min((int)x, Size - 2), y0 = Math.Min((int)y, Size - 2), z0 = Math.Min((int)z, Size - 2);
        float fx = x - x0, fy = y - y0, fz = z - z0;
        Span<float> sum = stackalloc float[3];
        sum.Clear();
        for (int corner = 0; corner < 8; corner++)
        {
            int dx = corner & 1, dy = corner >> 1 & 1, dz = corner >> 2;
            float weight = (dx == 1 ? fx : 1 - fx) * (dy == 1 ? fy : 1 - fy) * (dz == 1 ? fz : 1 - fz);
            int at = 3 * (x0 + dx + Size * (y0 + dy + Size * (z0 + dz)));
            for (int i = 0; i < 3; i++) sum[i] += weight * _table[at + i];
        }
        return (sum[0], sum[1], sum[2]);
    }

    private float Place(float v, int channel) => Math.Clamp((v - _min[channel]) / (_max[channel] - _min[channel]), 0, 1) * (Size - 1);

    private float Along(float at, int channel)
    {
        int i = Math.Min((int)at, Size - 2);
        return _table[3 * i + channel] + (at - i) * (_table[3 * i + 3 + channel] - _table[3 * i + channel]);
    }

    // ---------------------------------------------------------------- the test picture
    /// <summary>Every hue from dark to light, skin, sky and leaf colours, and a grey ramp. BGRA, without and with this look.</summary>
    public (byte[] Before, byte[] After) Picture(int width, int height)
    {
        var (before, after) = (new byte[width * height * 4], new byte[width * height * 4]);
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = Sample((x + 0.5f) / width, (y + 0.5f) / height);
                int at = 4 * (y * width + x);
                Put(before, at, r, g, b);
                (r, g, b) = Apply(r, g, b);
                Put(after, at, r, g, b);
            }
        });
        return (before, after);
    }

    private static void Put(byte[] to, int at, float r, float g, float b)
    {
        static byte Byte(float v) => (byte)(Math.Clamp(v, 0, 1) * 255 + 0.5f);
        (to[at], to[at + 1], to[at + 2], to[at + 3]) = (Byte(b), Byte(g), Byte(r), 255);
    }

    private static readonly (float R, float G, float B)[] Patches =
    {
        (0.95f, 0.80f, 0.70f), (0.85f, 0.65f, 0.52f), (0.68f, 0.46f, 0.34f), (0.38f, 0.25f, 0.19f),   // skin
        (0.45f, 0.65f, 0.88f), (0.16f, 0.36f, 0.56f), (0.36f, 0.50f, 0.22f), (0.90f, 0.55f, 0.25f),   // sky, sea, leaves, sunset
    };

    private static (float, float, float) Sample(float x, float y)
    {
        if (y > 0.85f) return (x, x, x);
        if (y > 0.55f) return Patches[Math.Min((int)(x * Patches.Length), Patches.Length - 1)];
        float light = 1 - y / 0.55f, hue = x * 6;
        float C(float shift) { float k = (shift + hue) % 6; return 1 - Math.Clamp(Math.Min(k, 4 - k), 0, 1); }
        float Mix(float c) => light > 0.5f ? c + (1 - c) * (light - 0.5f) * 2 : c * light * 2;
        return (Mix(C(5)), Mix(C(3)), Mix(C(1)));
    }
}
