using System.Security.AccessControl;
using System.Security.Principal;
using PearUI.Core;
using PearUI.Terminal;
using Xunit;

namespace PearUI.Tests;

public class TerminalHistoryTests
{
    // None of these is real. The ones with a known prefix are put together here, so no scanner takes this file for a leak.
    private const string Hex40 = "3f2a9c1be07d4a55c8812f90ab34cd56ef781234";
    private const string Mixed = "aB3dE5fG7hJ9kL1mN3pQ5rS7tU9vW1xY3zA5";

    public static TheoryData<string> Secret => new()
    {
        // options
        "mytool --password hunter2", "mytool --password=hunter2", "mytool --db-password 'x y z'", "mytool -Password hunter2", "tool -Password:hunter2",
        "mytool --token abc", "mytool --api-key abc123", "mytool --client-secret=abc", "keytool -list -storepass changeit", "tool --passphrase \"open sesame\"",
        "cmdkey /add:server /user:me /pass:hunter2", "az storage blob list --account-key abc123==",
        // programs with their own way
        "mysql -uroot -phunter2 shop", "mysqldump --all-databases -u root -phunter2 > all.sql", @"""C:\Program Files\MySQL\bin\mysql.exe"" -u root -phunter2",
        "docker exec -it db mysql -uroot -phunter2", "sshpass -p hunter2 ssh me@host", "sshpass -phunter2 ssh me@host", "docker login -u me -p hunter2 ghcr.io",
        "7z a -phunter2 out.7z docs", "7z a -mhe=on -p\"two words\" out.7z docs", "zip -P hunter2 out.zip a.txt", "redis-cli -h host -a hunter2", "plink -ssh me@host -pw hunter2",
        "sqlcmd -S host -U sa -P hunter2", "curl -u me:hunter2 https://example.com", "curl --user me:hunter2 https://example.com", "curl -ume:hunter2 https://example.com",
        "net user bob hunter2 /add", "net user bob hunter2", @"net use Z: \\nas\share hunter2 /user:bob", "schtasks /create /ru me /rp hunter2 /tn x", "ssh-keygen -t ed25519 -N hunter2",
        "openssl enc -aes-256-cbc -pass pass:hunter2 -in a", "smbclient //nas/share -U me%hunter2", "htpasswd -b .htpasswd me hunter2",
        "echo hunter2 | docker login -u me --password-stdin", "echo hunter2 | sudo -S apt update", "gh secret set API_URL --body hunter2", "vault login hunter2",
        "ssh server \"mysql -uroot -phunter2 -e 'show tables'\"", "bash -c 'PGPASSWORD=hunter2 psql mydb'", "cd site && mysql -uroot -phunter2",
        // variables
        "PASSWORD=hunter2 ./run.sh", "export TOKEN=abc", "set DB_PASSWORD=hunter2", "$env:GH_TOKEN = \"abc\"", "$env:GH_TOKEN='abc'", "$password = 'hunter2'", "setx API_TOKEN abc",
        "docker run -e MYSQL_ROOT_PASSWORD=hunter2 mysql", "SECRET_KEY_BASE=abc rails s", "AWS_SECRET_ACCESS_KEY=abc aws s3 ls", "set pwd=hunter2", "export PASSWORD='$notavariable'",
        "kubectl create secret generic db --from-literal=password=hunter2", "java -Dspring.datasource.password=hunter2 -jar app.jar",
        "[Environment]::SetEnvironmentVariable(\"API_TOKEN\", \"abc\", \"User\")", "sqlcmd \"Server=x;User Id=sa;Password=hunter2;\"", "npm config set //registry.npmjs.org/:_authToken abc",
        "dotnet user-secrets set \"Db:Password\" \"hunter2\"", "aws configure set aws_secret_access_key abc",
        // PowerShell
        "ConvertTo-SecureString \"hunter2\" -AsPlainText -Force", "$p = ConvertTo-SecureString 'hunter2' -AsPlainText -Force",
        // headers and bodies
        "curl -H \"Authorization: Bearer abcdef\" https://example.com", "curl -H 'Authorization: Basic bWU6aHVudGVy' https://example.com", "curl -H \"X-Api-Key: abc\" https://example.com",
        "curl -H \"Cookie: session=abc\" https://example.com", "curl -d '{\"user\":\"me\",\"password\":\"hunter2\"}' https://example.com", "curl -d \"{\\\"password\\\": \\\"hunter2\\\"}\" https://example.com",
        "irm https://example.com -Headers @{ Authorization = \"Bearer abcdef\" }", "http example.com \"Authorization: Bearer " + Mixed + "\"",
        // addresses
        "git clone https://me:hunter2@github.com/me/x.git", "psql postgres://me:hunter2@db:5432/shop", "curl \"https://example.com/x?user=1&access_token=abc\"", "curl https://example.com/?api_key=abc",
        // tokens anyone knows
        "git clone https://" + "ghp_" + Mixed + "@github.com/me/x", "echo " + "github_pat_" + Mixed, "x " + "glpat-" + Mixed, "x " + "sk-" + "ant-api03-" + Mixed, "x " + "sk-" + Mixed,
        "x " + "xoxb-" + "1234567890-abcdef", "x " + "AKIA" + "IOSFODNN7EXAMPLE", "x " + "AIza" + Mixed, "x " + "sk_" + "live_" + Mixed, "x " + "eyJ" + "hbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.abc",
        "x 123456789:" + "AA" + Mixed, "x " + "npm_" + Mixed,
        // long and random after a name that has to do with keys
        "tool --key " + Mixed, "tool KEY_ID=" + Mixed, "tool --auth " + Mixed, "tool signature=" + Hex40,
    };

    public static TheoryData<string> Ordinary => new()
    {
        "ls -la", "cd ..", "dir", "git status", "git show " + Hex40, "git checkout " + Hex40 + " -- src/a.cs", "git cherry-pick 3f2a9c1", "git commit -m \"Fix the token refresh\"",
        "git commit -m \"fix password: show the hint\"", "git commit -m \"Authorization: tidy up\"", "git commit -m 'add bearer authentication'", "git log --author=me --since=2.weeks", "git config credential.helper store",
        "npm run token:build", "npm run password:reset", "yarn secret:scan", "npm run build -- --mode=production", "node scripts/generate-token.js", "npm token list",
        "ssh me@example.com", "ssh -p 2222 me@example.com", "ssh -i ~/.ssh/id_ed25519 me@example.com", "ssh -i C:\\Users\\me\\.ssh\\key.pem -p 22 me@host", "scp -P 2222 a.txt me@host:/srv/", "ssh-keygen -t ed25519 -C me@example.com",
        "ssh server \"docker logs -f web\"", "git clone git@github.com:me/x.git", "git clone ssh://git@example.com:22/me/x.git", "git clone https://github.com/me/x.git", "curl http://localhost:8080/@me", "curl -u me https://example.com",
        "docker run -p 8080:80 nginx", "docker run --rm -it -p 80:80 -v C:\\data:/data app", "docker pull app@sha256:" + Hex40 + Hex40, "docker login -u me --password-stdin", "docker build --secret id=npm,src=.npmrc .",
        "cat pass.txt | docker login -u me --password-stdin", "echo $TOKEN | docker login -u me --password-stdin",
        "mysql -u root -p", "mysql -u root -p shop", "mysql -P 3307 -h db shop", "mysql -uroot shop", "mongosh --port 27017", "psql -p 5433 -U me shop", "redis-cli -p 6380", "mkdir -p a/b/c", "7z a out.7z docs", "sudo -S true",
        "mytool --password", "mytool --password $PASS", "mytool --password=%PASS%", "mytool --password \"$PASS\"", "mytool --token $(cat token.txt)", "mytool --token-file C:\\keys\\token.txt", "mytool --no-password shop", "mytool --password --verbose",
        "TOKEN=$OTHER ./run.sh", "$env:GH_TOKEN = Get-Content token.txt", "$token = az account get-access-token", "$cred = Get-Credential", "curl -H \"Authorization: Bearer $TOKEN\" https://example.com", "curl -H 'Accept: application/json' https://example.com",
        "curl -H \"Authorization: Bearer ${TOKEN}\" https://example.com", "git clone https://me:$TOKEN@github.com/me/x.git",
        "net user", "net user bob", "net user bob /delete", "net user bob * /add", "net use", "net use Z: \\\\nas\\share", "net use Z: /delete", "net use Z: \\\\nas\\share /user:bob", "net stop spooler", "passwd bob", "pwd", "echo $PWD", "PWD=/srv/app",
        "powershell -ExecutionPolicy Bypass -File install.ps1", "ffmpeg -i a.mp4 -pass 1 -f null NUL", "ffmpeg -i a.mp4 -c:v libx264 -crf 18 -vf scale=1920:-1 out.mp4",
        "for /f \"tokens=2 delims=:\" %a in (a.txt) do echo %a", "python train.py --max_tokens=4096 --lr=0.001", "sort --key=2 a.txt", "sort -k 2 a.txt", "rg password src", "grep -rn token src/", "rg \"api_key\" --type cs", "code secrets.md", "type password-policy.txt", "del token.json",
        "cd \"C:\\Code\\My Projects\\Example\\src\\Example\\Widgets\\UsageReport2026Backup\"", "dotnet build src\\PearUI -v q -nologo", "dotnet test tests\\PearUI.Tests --filter Token", "dotnet publish -p:Version=1.7.0.12", "cp IMG_20261222_174014_1234567890ABCDEF.jpg D:\\Photos",
        "winget install --id Git.Git -e", "adb connect 192.168.1.20:5555", "openssl x509 -in cert.pem -noout -text", "openssl rand -hex 32", "gh auth login", "gh auth token", "gh secret list", "vault login", "kubectl get secret db -o yaml", "kubectl get pods -n auth",
        "ConvertFrom-SecureString $s", "Get-Help ConvertTo-SecureString", "if ($token -eq $null) { exit }", "[ \"$TOKEN\" == \"\" ] && echo none", "echo hello", "echo done | tee log.txt", "claude --resume 1b9d6bcd-bbfd-4b2d-9b5d-ab8dfbbd4bed",
        "certutil -hashfile setup.exe SHA256", "tar -xzf node-v22.1.0-linux-x64.tar.gz", "set PATH=%PATH%;C:\\Tools", "set PASSWORD_FILE=C:\\x.txt", "compass watch", "wg i vlc", "update all",
    };

    [Theory, MemberData(nameof(Secret))]
    public void Leaves_out_a_line_with_a_secret(string line) => Assert.True(HistorySecrets.HasSecret(line), line);

    [Theory, MemberData(nameof(Ordinary))]
    public void Keeps_an_ordinary_command(string line) => Assert.True(HistorySecrets.MayKeep(line), line);

    [Theory]
    [InlineData(" ls")]
    [InlineData("\tls")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Leaves_out_a_line_that_starts_with_a_space(string line) => Assert.False(HistorySecrets.MayKeep(line));

    [Fact]
    public void Odd_text_does_not_throw()
    {
        var random = new Random(7);
        const string from = "ab=:\"'$%-/\\ |&;(){}@<>P.,*1`~é日 tokenpassword";
        for (int i = 0; i < 20000; i++)
            HistorySecrets.HasSecret(new string(Enumerable.Range(0, random.Next(60)).Select(_ => from[random.Next(from.Length)]).ToArray()));
    }

    [Fact]
    public void Long_lines_are_quick()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (string part in new[] { "a=", "\"a b\" ", "token ", "x://a:", "-p ", ": " }) HistorySecrets.HasSecret(string.Concat(Enumerable.Repeat(part, 2000 / part.Length)));
        Assert.True(clock.ElapsedMilliseconds < 5000, clock.ElapsedMilliseconds + " ms");
    }

    // ================= the file =================
    private static void InFolder(Action<string> test)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PearUI.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { test(Path.Combine(dir, "history.json")); }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static List<HistoryEntry> Lines(params string[] lines) => lines.Select(l => new HistoryEntry(l, new DateTime(2026, 12, 22))).ToList();
    private static void Fail(Exception ex) => throw new InvalidOperationException("noted an error", ex);

    private static void OnlyForThisUser(string file)
    {
        var rights = new FileInfo(file).GetAccessControl(AccessControlSections.Access);
        Assert.True(rights.AreAccessRulesProtected, file);
        using var me = WindowsIdentity.GetCurrent();
        var who = rights.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value).Distinct().Order().ToList();
        Assert.Equal(new[] { me.User!.Value, "S-1-5-18" }.Distinct().Order(), who);
    }

    [Fact]
    public void The_file_and_its_backup_are_for_this_user_only_and_stay_so() => InFolder(path =>
    {
        HistoryFile.Write(path, Lines("one"), Fail);
        OnlyForThisUser(path);
        HistoryFile.Write(path, Lines("one", "two"), Fail);
        HistoryFile.Write(path, Lines("one", "two", "three"), Fail);
        OnlyForThisUser(path);
        OnlyForThisUser(SafeFile.BackupOf(path));
        Assert.Equal(new[] { "one", "two", "three" }, HistoryFile.Read(path, out _, out _).Select(e => e.Text));
    });

    [Fact]
    public void A_file_from_before_is_closed_to_others() => InFolder(path =>
    {
        SafeFile.Write(path, "[]");
        SafeFile.Write(path, "[]");
        Assert.False(new FileInfo(path).GetAccessControl(AccessControlSections.Access).AreAccessRulesProtected);
        HistoryFile.ProtectAll(path, Fail);
        OnlyForThisUser(path);
        OnlyForThisUser(SafeFile.BackupOf(path));
    });

    [Fact]
    public void Saved_secrets_go_from_the_file_and_the_backup() => InFolder(path =>
    {
        string old = System.Text.Json.JsonSerializer.Serialize(Lines("ls", "mysql -uroot -phunter2", "cd .."));
        SafeFile.Write(path, old);
        SafeFile.Write(path, old);

        var kept = HistoryFile.Read(path, out var state, out bool cleaned);
        Assert.Equal(SafeFileState.Read, state);
        Assert.True(cleaned);
        Assert.Equal(new[] { "ls", "cd .." }, kept.Select(e => e.Text));
        HistoryFile.Write(path, kept, Fail);
        HistoryFile.CleanBackup(path, Fail);

        foreach (string file in Directory.GetFiles(Path.GetDirectoryName(path)!)) Assert.DoesNotContain("hunter2", File.ReadAllText(file));
        OnlyForThisUser(path);
        OnlyForThisUser(SafeFile.BackupOf(path));
        HistoryFile.Read(path, out _, out cleaned);
        Assert.False(cleaned);
        Assert.Contains("cd ..", File.ReadAllText(SafeFile.BackupOf(path)));
    });

    [Fact]
    public void Rights_that_cannot_be_set_are_noted_and_nothing_more()
    {
        var noted = new List<Exception>();
        HistoryFile.Protect("", noted.Add);
        Assert.Single(noted);
    }
}
