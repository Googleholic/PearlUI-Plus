using System.IO;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

/// <summary>Names for new files, so that a result never lands on top of something that is there already.</summary>
internal static class FreeName
{
    /// <summary>"Holiday.jpg" in the folder, or "Holiday 2.jpg" and so on when that is taken.</summary>
    /// <param name="exists">For tests; by default it looks on the disk.</param>
    public static string In(string folder, string name, string extension, Func<string, bool> exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        string path = Path.Combine(folder, name + extension);
        for (int n = 2; exists(path); n++) path = Path.Combine(folder, $"{name} {n}{extension}");
        return path;
    }

    /// <summary>Beside the original. The suffix ("2048", "rotated") is for results that would have the same name otherwise.</summary>
    public static string Beside(string original, string suffix, string extension, Func<string, bool> exists = null)
    {
        string name = Path.GetFileNameWithoutExtension(original);
        return In(Path.GetDirectoryName(original), string.IsNullOrEmpty(suffix) ? name : name + " " + suffix, extension, exists);
    }

    /// <summary>The name a result is written under until it is complete. It keeps the extension: ffmpeg goes by that.</summary>
    public static string Part(string target) =>
        Path.Combine(Path.GetDirectoryName(target), $"{Path.GetFileNameWithoutExtension(target)}.part-{Guid.NewGuid().ToString("N")[..6]}{Path.GetExtension(target)}");

    /// <summary>Whether it is such a name.</summary>
    public static bool IsPart(string path) => Regex.IsMatch(Path.GetFileName(path), @"^.+\.part-[0-9a-f]{6}\.[A-Za-z0-9]{1,5}\z");

    /// <summary>What was typed as a name, made into one Windows accepts; null when nothing is left of it.</summary>
    public static string Clean(string typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        string name = new string(typed.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (name.Length > 120) name = name[..120].TrimEnd('.', ' ');
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        return name.Length == 0 ? null : reserved ? "_" + name : name;
    }

    /// <summary>"Scan 2" before "Scan 10", the way Finder and File Explorer sort.</summary>
    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                string x = a[si..i].TrimStart('0'), y = b[sj..j].TrimStart('0');
                int c = x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
