using System.Runtime.InteropServices;
using System.Text;

namespace PearUI.Actions;

/// <summary>Finds emoji and symbols by name. Windows has the names of all of them, so PearUI brings no list.</summary>
internal static class Symbols
{
    public sealed record Symbol(string Text, string Name, bool Emoji, string[] Words, double Extra);

    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int u_charName(int code, int choice, byte[] buffer, int length, ref int error);
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)] private static extern sbyte u_hasBinaryProperty(int code, int which);
    private const int UCHAR_EMOJI = 57, UCHAR_EMOJI_PRESENTATION = 58;

    private static readonly (int From, int To)[] Ranges =
    {
        (0xA1, 0xFF), (0x370, 0x3FF), (0x2010, 0x205E), (0x2070, 0x209C), (0x20A0, 0x20C0), (0x2100, 0x218B), (0x2190, 0x23FF), (0x25A0, 0x27BF), (0x2B00, 0x2BFF),
        (0x1F300, 0x1F3FA), (0x1F400, 0x1F64F), (0x1F680, 0x1F6FC), (0x1F7E0, 0x1F7F0), (0x1F90C, 0x1F9FF), (0x1FA70, 0x1FAFF),
    };

    /// <summary>What people type for things Unicode has a stiffer name for.</summary>
    private static readonly Dictionary<int, string> Also = new()
    {
        [0x1F602] = "laugh laughing lol haha funny", [0x1F923] = "laugh laughing lol rofl", [0x1F600] = "happy smile", [0x1F642] = "smile happy", [0x1F60A] = "smile happy blush",
        [0x1F44D] = "like yes ok good approve", [0x1F44E] = "dislike no bad", [0x1F44C] = "okay perfect", [0x1F62D] = "cry sad", [0x1F622] = "cry sad", [0x1F61E] = "sad", [0x1F614] = "sad",
        [0x2764] = "love", [0x1F60D] = "love heart", [0x1F970] = "love hearts", [0x1F618] = "kiss love", [0x1F621] = "angry mad", [0x1F914] = "think hmm", [0x1F937] = "dunno", [0x1F926] = "facepalm",
        [0x1F64F] = "pray please thanks thank", [0x1F44F] = "clap bravo applause", [0x1F389] = "celebrate congratulations", [0x1F973] = "party", [0x2705] = "tick done yes", [0x2714] = "tick done yes",
        [0x2713] = "tick", [0x274C] = "no wrong x", [0x1F525] = "hot lit", [0x1F4AF] = "100", [0x1F680] = "launch", [0x1F697] = "car", [0x1F69A] = "truck", [0x1F6FB] = "ute", [0x2615] = "coffee tea",
        [0x1F37B] = "cheers", [0x1F377] = "red wine", [0x1F528] = "tool", [0x1F6E0] = "tools", [0x1F477] = "builder tradie", [0x1F4DE] = "phone call", [0x1F4F1] = "cell", [0x1F4E7] = "email",
        [0x2709] = "email mail", [0x1F4B0] = "cash", [0x1F4C5] = "date", [0x1F3E0] = "home", [0x1F44B] = "hello hi bye wave", [0x1F440] = "look", [0x1F4AA] = "strong muscle",
        [0xB2] = "squared", [0xB3] = "cubed", [0xB0] = "degrees", [0xD7] = "times multiply", [0xF7] = "divide", [0x2192] = "right", [0x2190] = "left", [0x2191] = "up", [0x2193] = "down",
        [0x2022] = "dot point", [0x2026] = "dots", [0x2122] = "trademark tm", [0xAE] = "trademark", [0x2248] = "approximately",
    };

    private static readonly Lazy<List<Symbol>> All = new(Read);

    private static List<Symbol> Read()
    {
        var list = new List<Symbol>(4500);
        var buffer = new byte[128];
        try
        {
            foreach (var (from, to) in Ranges)
                for (int c = from; c <= to; c++)
                {
                    int error = 0, n = u_charName(c, 0, buffer, buffer.Length, ref error);
                    if (error > 0 || n <= 0) continue;
                    string name = Encoding.ASCII.GetString(buffer, 0, n).ToLowerInvariant();
                    if (c == 0x2764) name = "red heart";   // "heavy black heart", from before it had a colour
                    bool emoji = c > 0xFF && u_hasBinaryProperty(c, UCHAR_EMOJI) != 0;
                    string text = char.ConvertFromUtf32(c);
                    if (emoji && u_hasBinaryProperty(c, UCHAR_EMOJI_PRESENTATION) == 0) text += "\uFE0F";   // a heart, not the black outline of one
                    Also.TryGetValue(c, out string also);
                    list.Add(new Symbol(text, char.ToUpperInvariant(name[0]) + name[1..], emoji, (name + " " + also).Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries), (also != null ? 3 : 0) - name.Count(x => x == ' ') * 0.5));
                }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }   // older Windows 10
        return list;
    }

    /// <summary>The best ones first: whole words before beginnings of words, plain symbols before emoji when both will do, then the common ones and short names.</summary>
    public static List<Symbol> Find(string typed, bool emojiOnly, int count)
    {
        var words = typed.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = new List<(double Score, Symbol Symbol)>();
        if (words.Length == 0) return new();
        foreach (var s in All.Value)
        {
            if (emojiOnly && !s.Emoji) continue;
            double score = 0;
            foreach (string w in words)
            {
                int best = 0;
                foreach (string have in s.Words)
                    if (have.StartsWith(w, StringComparison.Ordinal)) best = Math.Max(best, have.Length == w.Length ? 2 : 1);
                if (best == 0) { score = -1; break; }
                score += best * 10;
            }
            if (score > 0) found.Add((score + (s.Emoji == emojiOnly ? 4 : 0) + s.Extra, s));
        }
        return found.OrderByDescending(f => f.Score).Take(count).Select(f => f.Symbol).ToList();
    }
}
