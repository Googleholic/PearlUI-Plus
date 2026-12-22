using System.Text;
using System.Text.RegularExpressions;

namespace PearUI.Terminal;

/// <summary>
/// Decides which typed lines the command history may keep: not the ones that carry a password, token or key, and not the ones that start with
/// a space (the usual way to keep a line out of the history). A variable that holds a secret ($TOKEN, %TOKEN%) is fine: the line does not say
/// what it is. When in doubt the line is left out: typing it again costs less than a password in a file. Plain C# so the tests can link it.
/// </summary>
internal static class HistorySecrets
{
    public static bool MayKeep(string line) => !string.IsNullOrWhiteSpace(line) && !char.IsWhiteSpace(line[0]) && !HasSecret(line);

    public static bool HasSecret(string line) => HasSecret(line, 0);

    private static bool HasSecret(string line, int depth)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;
        if (KnownTokens.IsMatch(line) || InAddress(line) || InAssignment(line) || InHeader(line)) return true;
        foreach (Match m in NamedPair.Matches(line))
            if (IsSecretName(m.Groups[1].Value) && IsLiteral(m.Groups[2].Value)) return true;

        var words = Words(line);
        if (InOptions(words) || InKnownTools(words, line)) return true;
        // A command inside quotes: ssh server "mysql -psecret", bash -c '…'
        return depth < 3 && words.Any(w => w.Quote != '\0' && w.Text.Length < line.Length && w.Text.Any(char.IsWhiteSpace) && HasSecret(w.Text, depth + 1));
    }

    // ================= things that are a secret wherever they are =================
    private const RegexOptions Plain = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Regex KnownTokens = new(string.Join("|",
        @"\bgh[pousr]_[A-Za-z0-9]{10,}", @"\bgithub_pat_[A-Za-z0-9_]{10,}",             // GitHub
        @"\bgl(pat|dt|rt|ptt|cbt|oas)-[A-Za-z0-9_-]{10,}",                              // GitLab
        @"\bsk-(ant|proj|svcacct|or|admin)-[A-Za-z0-9_-]{8,}", @"\bsk-[A-Za-z0-9]{16,}", // Anthropic, OpenAI
        @"\b[srp]k_(live|test)_[A-Za-z0-9]{8,}", @"\bwhsec_[A-Za-z0-9+/=]{10,}",        // Stripe
        @"\bxox[a-z]-[A-Za-z0-9-]{8,}", @"\bxapp-[0-9]-[A-Za-z0-9-]{8,}",               // Slack
        @"hooks\.slack\.com/services/[A-Za-z0-9]", @"discord(app)?\.com/api/webhooks/[0-9]+/[A-Za-z0-9_-]",
        @"\b(AKIA|ASIA)[0-9A-Z]{12,}", @"\bAIza[0-9A-Za-z_-]{20,}", @"\bya29\.[A-Za-z0-9_-]{10,}",  // AWS, Google
        @"\bnpm_[A-Za-z0-9]{20,}", @"\bpypi-[A-Za-z0-9_-]{20,}", @"\bhf_[A-Za-z0-9]{20,}", @"\bdop_v1_[a-f0-9]{20,}",
        @"\bSG\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}", @"\btskey-[a-z]+-[A-Za-z0-9]{6,}", @"\bAGE-SECRET-KEY-1[A-Z0-9]{10,}",
        @"\b[0-9]{8,10}:AA[A-Za-z0-9_-]{30,}",                                          // Telegram bots
        @"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}",                                   // JSON web tokens
        @"-----BEGIN [A-Z ]*PRIVATE KEY"), Plain);

    /// <summary>scheme://user:password@host</summary>
    private static readonly Regex UserInAddress = new(@"[A-Za-z][A-Za-z0-9+.-]*://[^\s/:@""']*:([^\s@""']+)@", Plain);

    private static bool InAddress(string line) =>
        UserInAddress.Matches(line).Any(m => !m.Groups[1].Value.Contains('/') ? IsLiteral(m.Groups[1].Value) : !StartsWithPort(m.Groups[1].Value));

    /// <summary>http://host:8080/@name has no password in it.</summary>
    private static bool StartsWithPort(string s) => Regex.IsMatch(s, @"^\d{1,5}/", RegexOptions.CultureInvariant);

    /// <summary>("API_TOKEN", "value"), as in SetEnvironmentVariable.</summary>
    private static readonly Regex NamedPair = new(@"[""']([A-Za-z_][\w.:-]*)[""']\s*,\s*[""']([^""']+)[""']", Plain);

    // ================= name=value and name: value =================
    private static bool InAssignment(string line)
    {
        for (int i = 1; i < line.Length; i++)
        {
            char sep = line[i];
            if (sep is not ('=' or ':')) continue;
            if (sep == '=' && (i + 1 < line.Length && line[i + 1] is '=' or '~' || line[i - 1] is '=' or '!' or '<' or '>')) continue;   // a comparison

            int end = i;
            bool spaceBefore = false;
            while (end > 0 && line[end - 1] == ' ') { end--; spaceBefore = true; }
            if (end == 0) continue;
            bool quotedName = line[end - 1] is '"' or '\'' or '}';
            if (quotedName) end--;
            if (end > 0 && line[end - 1] == '\\') end--;   // \"name\": in a quoted body
            int start = end;
            while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] is '_' or '-' or '.' or '$')) start--;
            if (start == end) continue;
            string name = line[start..end];

            int at = i + 1;
            bool spaceAfter = false;
            while (at < line.Length && line[at] == ' ') { at++; spaceAfter = true; }
            if (at >= line.Length) continue;
            string value = ValueAt(line, at, out char quote);
            if (value.Length == 0) continue;

            bool random = LooksRandom(value);
            if (IsSecretName(name) && IsLiteral(value, quote))
            {
                if (IsFolderName(name, value)) continue;
                // password=x, --password=x, "password": "x", -Password:x, /pass:x. With spaces around it, it may be code or prose instead.
                bool option = start < line.Length && (name[0] == '-' || (start > 0 && line[start - 1] == '/' && (start == 1 || line[start - 2] == ' ')));
                bool sure = sep == '=' ? !(spaceBefore || spaceAfter) || quote != '\0' : quotedName || (option && !spaceAfter);
                if (sure || random) return true;
            }
            else if (random && HasSecretWord(name) && IsLiteral(value, quote) && (sep == '=' || spaceAfter || quotedName)) return true;
        }
        return false;
    }

    /// <summary>PWD is also the folder a shell is in.</summary>
    private static bool IsFolderName(string name, string value) =>
        name.TrimStart('$', '-').Equals("pwd", StringComparison.OrdinalIgnoreCase) && (value[0] is '/' or '~' || (value.Length > 2 && value[1] == ':'));

    private static string ValueAt(string line, int at, out char quote)
    {
        quote = '\0';
        if (line[at] == '\\' && at + 1 < line.Length && line[at + 1] == '"') at++;
        if (line[at] is '"' or '\'')
        {
            quote = line[at];
            int close = line.IndexOf(quote, at + 1);
            return (close < 0 ? line[(at + 1)..] : line[(at + 1)..close]).TrimEnd('\\');
        }
        int end = at;
        while (end < line.Length && !char.IsWhiteSpace(line[end]) && line[end] is not ('"' or '\'' or '&' or ';' or '|' or ',')) end++;
        return line[at..end];
    }

    // ================= HTTP headers =================
    private static readonly Regex Authorization = new(@"(?i:\bauthorization[""']?\s*[:=]\s*[""']?)(?i:(bearer|basic|token|digest|negotiate|apikey|key)\s+)?([^\s""']+)", Plain);
    private static readonly Regex Bearer = new(@"(?i:\bbearer)\s+([^\s""']+)", Plain);
    private static readonly Regex NamedHeader = new(@"([A-Za-z][A-Za-z0-9_-]*)\s*:\s+([^\s""']+)", Plain);
    private static readonly Regex HeaderOption = new(@"(^|\s)(-H|--header|-Headers?)\b|@\{", Plain);

    private static bool InHeader(string line)
    {
        bool sending = HeaderOption.IsMatch(line);   // else it may be a sentence: git commit -m "Authorization: tidy up"
        foreach (Match m in Authorization.Matches(line))
            if (IsLiteral(m.Groups[2].Value) && (sending || LooksRandom(m.Groups[2].Value))) return true;
        foreach (Match m in Bearer.Matches(line))
            if (IsLiteral(m.Groups[1].Value) && (sending || LooksRandom(m.Groups[1].Value))) return true;
        if (!sending) return false;
        foreach (Match m in NamedHeader.Matches(line))
            if ((IsSecretName(m.Groups[1].Value) || m.Groups[1].Value.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) && IsLiteral(m.Groups[2].Value)) return true;
        return false;
    }

    // ================= options =================
    /// <summary>--password x, -Password x, --api-key x; and setx API_TOKEN x, config set password x.</summary>
    private static bool InOptions(List<Word> words)
    {
        bool sets = words.Any(w => w.Is("setx", "config", "configure", "user-secrets"));
        for (int i = 0; i + 1 < words.Count; i++)
        {
            var (name, value) = (words[i], words[i + 1]);
            if (name.Text.Length < 3 || value.Text.Length == 0 || value.Quote == '\0' && value.Text[0] is '-' or '|' or '&' or ';' or '>' or '<') continue;
            if (!IsLiteral(value.Text, value.Quote)) continue;
            bool option = name.Text[0] == '-' || (name.Text[0] == '/' && name.Text.IndexOf('/', 1) < 0);
            if (option && IsSecretName(name.Text))
            {
                if (name.Text == "-pass" && value.Text is "1" or "2" or "3") continue;   // ffmpeg's first and second pass
                return true;
            }
            if (option && HasSecretWord(name.Text) && LooksRandom(value.Text)) return true;
            if (!option && name.Text.IndexOf('=') < 0 && IsSecretName(name.Text) && (sets ? !value.Text.StartsWith('/') : LooksRandom(value.Text))) return true;
        }
        return false;
    }

    // ================= programs with their own way of taking a password =================
    private static bool InKnownTools(List<Word> words, string line)
    {
        for (int i = 0; i < words.Count; i++)
        {
            string tool = words[i].Program;
            var rest = new List<Word>();
            for (int k = i + 1; k < words.Count && !words[k].IsBreak; k++) rest.Add(words[k]);
            if (rest.Count == 0) continue;

            switch (tool)
            {
                case "mysql" or "mysqldump" or "mysqladmin" or "mysqlimport" or "mysqlcheck" or "mysqlshow" or "mysqlpump" or "mysqlsh"
                    or "mariadb" or "mariadb-dump" or "mariadb-admin" or "mycli":
                    if (Attached(rest, "-p")) return true;   // apart, as in "-p shop", the word after it is the database
                    break;
                case "7z" or "7za" or "7zr" or "7zz" or "rar" or "unrar" or "winrar":
                    if (Attached(rest, "-p") || Attached(rest, "-hp")) return true;
                    break;
                case "zip" or "unzip" or "sqlcmd" or "osql" or "bcp":
                    if (Attached(rest, "-P") || After(rest, "-P")) return true;
                    break;
                case "sshpass":
                    if (Attached(rest, "-p") || After(rest, "-p")) return true;
                    break;
                case "docker" or "podman" or "nerdctl" or "helm" or "az" or "oc" or "crane" or "skopeo" or "oras" or "buildah" or "cf":
                    if (rest.Any(w => w.Is("login")) && (Attached(rest, "-p") || After(rest, "-p"))) return true;
                    break;
                case "mongo" or "mongosh" or "mongodump" or "mongorestore" or "mongoexport" or "mongoimport" or "psexec" or "psexec64" or "cqlsh":
                    if (After(rest, "-p")) return true;
                    break;
                case "redis-cli":
                    if (After(rest, "-a")) return true;
                    break;
                case "plink" or "pscp" or "psftp" or "putty" or "kitty":
                    if (After(rest, "-pw")) return true;
                    break;
                case "schtasks":
                    if (After(rest, "/rp")) return true;
                    break;
                case "ssh-keygen":
                    if (After(rest, "-N") || After(rest, "-P")) return true;
                    break;
                case "nuget":
                    if (rest.Any(w => w.Is("push")) && After(rest, "-k")) return true;
                    break;
                case "gh":
                    if (rest.Any(w => w.Is("secret")) && (After(rest, "-b") || Attached(rest, "-b") || After(rest, "--body") || Attached(rest, "--body="))) return true;
                    break;
                case "openssl":
                    if (rest.Any(w => w.Text.StartsWith("pass:", StringComparison.Ordinal) && IsLiteral(w.Text[5..], w.Quote)) || (rest[0].Is("enc") && After(rest, "-k"))) return true;
                    break;
                case "curl" or "wget" or "http" or "https" or "xh":
                    if (UserAndPassword(rest, "-u", ':') || UserAndPassword(rest, "--user", ':') || UserAndPassword(rest, "-U", ':')
                        || UserAndPassword(rest, "--proxy-user", ':') || (tool is not ("curl" or "wget") && UserAndPassword(rest, "-a", ':'))) return true;
                    break;
                case "smbclient" or "rpcclient":
                    if (UserAndPassword(rest, "-U", '%')) return true;
                    break;
                case "xfreerdp" or "wfreerdp":
                    if (Attached(rest, "/p:")) return true;
                    break;
                case "htpasswd":
                    if (rest.Any(w => w.Text.Length > 1 && w.Text[0] == '-' && w.Text[1] != '-' && w.Text.Contains('b')) && rest.Count(w => w.Text[..Math.Min(1, w.Text.Length)] != "-") >= 2) return true;
                    break;
                case "vault":
                    if (rest[0].Is("login") && rest.Skip(1).Any(w => !w.Text.StartsWith('-') && w.Text.IndexOf('=') < 0 && IsLiteral(w.Text, w.Quote))) return true;
                    break;
                case "net" or "net1":
                    if (NetPassword(rest)) return true;
                    break;
                case "rasdial":
                    if (rest.Count(w => !w.Text.StartsWith('/')) >= 3) return true;
                    break;
                case "convertto-securestring":
                    if (rest.Any(w => w.Text.StartsWith("-a", StringComparison.OrdinalIgnoreCase))) return true;   // -AsPlainText, also when cut short
                    break;
                case "echo" or "printf" or "write-output":
                    // A password handed to the next program: echo secret | docker login --password-stdin
                    if (TakesPasswordFromPipe.IsMatch(line) && rest.Any(w => !w.Text.StartsWith('-') && IsLiteral(w.Text, w.Quote))) return true;
                    break;
            }
        }
        return false;
    }

    private static readonly Regex TakesPasswordFromPipe = new(@"\|.*(--password-stdin|--with-token|--pass-stdin|\bsudo\s+(-\S+\s+)*-S\b|\bchpasswd\b|\bpasswd\b.*--stdin|\bcryptsetup\b)", Plain);

    /// <summary>-psecret</summary>
    private static bool Attached(List<Word> words, string option) =>
        words.Any(w => w.Text.Length > option.Length && w.Text.StartsWith(option, StringComparison.Ordinal) && IsLiteral(w.Text[option.Length..].Trim('"', '\''), w.Quote));

    /// <summary>-p secret</summary>
    private static bool After(List<Word> words, string option)
    {
        for (int i = 0; i + 1 < words.Count; i++)
            if (words[i].Text == option && words[i + 1] is { Text.Length: > 0 } v && (v.Quote != '\0' || v.Text[0] != '-') && IsLiteral(v.Text, v.Quote)) return true;
        return false;
    }

    /// <summary>-u name:secret, -uname:secret or --user=name:secret</summary>
    private static bool UserAndPassword(List<Word> words, string option, char between)
    {
        for (int i = 0; i < words.Count; i++)
        {
            string both = words[i].Text == option ? (i + 1 < words.Count ? words[i + 1].Text : "")
                : words[i].Text.StartsWith(option, StringComparison.Ordinal) ? words[i].Text[option.Length..].TrimStart('=') : "";
            int at = both.IndexOf(between);
            if (at >= 0 && IsLiteral(both[(at + 1)..])) return true;
        }
        return false;
    }

    /// <summary>net user name password, net use X: \\server\share password</summary>
    private static bool NetPassword(List<Word> rest)
    {
        var plain = rest.Where(w => !w.Text.StartsWith('/')).ToList();
        if (plain.Count == 0) return false;
        IEnumerable<Word> left;
        if (plain[0].Is("user")) left = plain.Skip(2);
        else if (plain[0].Is("use")) left = plain.Skip(1).Where(w => !w.Text.StartsWith(@"\\", StringComparison.Ordinal) && !Regex.IsMatch(w.Text, "^[A-Za-z]:$"));
        else return false;
        return left.Any(w => w.Text != "*" && IsLiteral(w.Text, w.Quote));
    }

    // ================= names =================
    private static readonly HashSet<string> SecretWords = new() { "password", "passwd", "pwd", "pass", "passphrase", "passcode", "secret", "token", "apikey", "pat" };
    private static readonly string[] SecretEndings = { "password", "passwd", "passphrase", "secret", "token", "apikey", "pass" };
    private static readonly HashSet<string> OtherWords = new() { "bypass", "compass", "encompass", "surpass", "trespass", "underpass", "overpass" };
    private static readonly HashSet<string> KeyKinds = new() { "api", "access", "secret", "private", "encryption", "signing", "master", "account", "storage", "auth", "shared", "license", "app", "subscription", "service" };
    private static readonly HashSet<string> NotGiven = new() { "no", "without", "ask", "prompt", "show", "hide", "require", "forgot", "reset", "skip" };

    /// <summary>A name whose value is a secret: password, DB_PASSWORD, -ClientSecret, api-key, $env:GH_TOKEN. Not token-file or no-password.</summary>
    public static bool IsSecretName(string name)
    {
        var parts = NameParts(name);
        if (parts.Count == 0 || NotGiven.Contains(parts[0])) return false;
        string last = parts[^1];
        if (last == "pat") return parts.Count == 1 ? name.TrimStart('$') == "PAT" : true;
        if (SecretWords.Contains(last)) return true;
        if (last == "key") return parts.Count > 1 && KeyKinds.Contains(parts[^2]);
        if (last == "base" && parts.Count > 2 && parts[^2] == "key" && parts[^3] == "secret") return true;   // SECRET_KEY_BASE
        return !OtherWords.Contains(last) && SecretEndings.Any(e => last.EndsWith(e, StringComparison.Ordinal));
    }

    /// <summary>A name that has to do with secrets, but whose value need not be one.</summary>
    private static bool HasSecretWord(string name) =>
        NameParts(name).Any(p => SecretWords.Contains(p) || p is "key" or "auth" or "credential" or "credentials" or "signature" or "sig" or "tokens" or "secrets" or "keys");

    /// <summary>DB_PASSWORD, dbPassword and --db-password are all "db", "password".</summary>
    private static List<string> NameParts(string name)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        void End() { if (part.Length > 0) parts.Add(part.ToString().ToLowerInvariant()); part.Clear(); }
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (!char.IsLetter(c)) { End(); continue; }   // a number at the end says nothing: TOKEN2
            bool starts = char.IsUpper(c) && i > 0 && (char.IsLower(name[i - 1]) || (char.IsUpper(name[i - 1]) && i + 1 < name.Length && char.IsLower(name[i + 1])));
            if (starts) End();
            part.Append(c);
        }
        End();
        return parts;
    }

    // ================= values =================
    private static readonly HashSet<string> Nothing = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "null", "$null", "none", "yes", "no", "on", "off" };

    /// <summary>False for a variable, a command whose output is used, a placeholder or a file: those do not give the secret away.</summary>
    private static bool IsLiteral(string value, char quote = '\0')
    {
        if (string.IsNullOrWhiteSpace(value) || Nothing.Contains(value)) return false;
        if (quote == '\'') return true;   // taken as it is by every shell
        char c = value[0], d = value.Length > 1 ? value[1] : '\0';
        if (c == '$' && (char.IsLetter(d) || d is '_' or '{' or '(')) return false;
        if (c == '%' && value.Length > 2 && value.IndexOf('%', 1) > 1) return false;
        if (c is '`' or '(' or '<' || (c == '@' && quote == '\0') || value.StartsWith("{{", StringComparison.Ordinal)) return false;
        if (value.All(x => x == '*') || value.StartsWith("op://", StringComparison.Ordinal)) return false;
        if (value.StartsWith("./", StringComparison.Ordinal) || value.StartsWith("../", StringComparison.Ordinal) || value.StartsWith("~/", StringComparison.Ordinal)) return false;
        return !value.StartsWith("id=", StringComparison.Ordinal);   // docker build --secret id=…
    }

    /// <summary>Long, and letters and digits mixed without a break: a key rather than a word, a name or a path.</summary>
    private static bool LooksRandom(string value)
    {
        if (value.Length < 16) return false;
        int run = 0;
        bool digit = false, letter = false;
        foreach (char c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c)) { run = 0; digit = letter = false; continue; }
            run++;
            if (char.IsAsciiDigit(c)) digit = true; else letter = true;
            if (run >= 12 && digit && letter) return true;
        }
        return false;
    }

    // ================= words =================
    /// <param name="Quote">The quote the word starts with, or '\0'.</param>
    private readonly record struct Word(string Text, char Quote)
    {
        public bool IsBreak => Quote == '\0' && Text is "|" or "||" or "&" or "&&" or ";";
        public bool Is(params string[] any) { foreach (string s in any) if (Text.Equals(s, StringComparison.OrdinalIgnoreCase)) return true; return false; }

        /// <summary>The program's own name: "C:\Tools\mysql.exe" and (mysql are both mysql.</summary>
        public string Program
        {
            get
            {
                string s = Text.TrimStart('(', '$', '`', '{')[..];
                s = s[(s.LastIndexOfAny(new[] { '/', '\\' }) + 1)..].ToLowerInvariant();
                return s.EndsWith(".exe", StringComparison.Ordinal) ? s[..^4] : s;
            }
        }
    }

    private static List<Word> Words(string line)
    {
        var words = new List<Word>();
        var word = new StringBuilder();
        bool any = false;
        char first = '\0', inside = '\0';
        void End() { if (any) words.Add(new Word(word.ToString(), first)); word.Clear(); any = false; first = '\0'; }
        foreach (char c in line)
        {
            if (inside != '\0')
            {
                if (c == inside) inside = '\0'; else word.Append(c);
            }
            else if (c is '"' or '\'')
            {
                if (!any) first = c;
                inside = c;
                any = true;
            }
            else if (char.IsWhiteSpace(c)) End();
            else if (c is '|' or ';' or '&')
            {
                End();
                words.Add(new Word(c.ToString(), '\0'));
            }
            else { word.Append(c); any = true; }
        }
        End();
        return words;
    }
}
