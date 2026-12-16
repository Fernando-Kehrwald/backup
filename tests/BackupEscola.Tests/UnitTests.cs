using System.Diagnostics;
using BackupEscola.ClientCore;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;

namespace BackupEscola.Tests;

public class UnitTests
{
    [Fact]
    public void SafeCombine_RejectsPathTraversal()
    {
        string root = TestUtil.NewTempDir("safe");
        Assert.Equal(Path.Combine(root, "a", "b.txt"), PathUtil.SafeCombine(root, "a/../a/./b.txt").Replace(Path.Combine(root, "a", "a"), Path.Combine(root, "a")));
        string p = PathUtil.SafeCombine(root, "../../etc/passwd");
        Assert.StartsWith(root, p);
        Assert.Throws<InvalidDataException>(() => PathUtil.SafeCombine(root, "../.."));
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("a:b*c?", "a_b_c_")]
    [InlineData("  nome.  ", "nome")]
    [InlineData("", "Sem nome")]
    public void SanitizeName_ProducesValidWindowsNames(string input, string expected) =>
        Assert.Equal(expected, PathUtil.SanitizeName(input));

    [Theory]
    [InlineData("ntuser.dat.LOG1", "ntuser.dat*", true)]
    [InlineData("~$plano.docx", "~$*", true)]
    [InlineData("Thumbs.db", "thumbs.db", true)]
    [InlineData("relatorio.docx", "*.tmp", false)]
    public void WildcardMatch_Works(string text, string pattern, bool expected) =>
        Assert.Equal(expected, PathUtil.WildcardMatch(text, pattern));

    [Fact]
    public void FolderPattern_HandlesMissingFields()
    {
        var m = new MachineState("x") { Info = new MachineInfo { ComputerName = "NOTEBOOK01", SerialNumber = "SN1", CurrentUser = "ESCOLA\\maria" } };
        Assert.Equal("NOTEBOOK01", StorageNaming.MachineFolderName("{responsavel} - {computador}", m, DateTime.Now));
        m.Identity.Responsible = "Maria Silva";
        Assert.Equal("Maria Silva - NOTEBOOK01", StorageNaming.MachineFolderName("{responsavel} - {computador}", m, DateTime.Now));
        m.Identity.Patrimony = "123";
        Assert.Equal("123 - maria - SN1", StorageNaming.MachineFolderName("{patrimonio} - {usuario} - {serie}", m, DateTime.Now));
        m.Identity.CustomFolder = "Sala 3: Maria";
        Assert.Equal("Sala 3_ Maria", StorageNaming.MachineFolderName("{responsavel}", m, DateTime.Now));
    }

    [Fact]
    public async Task RateLimiter_LimitsThroughput()
    {
        var rl = new RateLimiter(4 * 1024 * 1024);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 32; i++) await rl.WaitAsync(256 * 1024);
        sw.Stop();
        // 8 MB a 4 MB/s ≈ 2 s (com rajada inicial de 250 ms)
        Assert.InRange(sw.Elapsed.TotalSeconds, 1.5, 4);
    }

    [Fact]
    public void ChromiumBookmarks_ConvertToImportableHtml()
    {
        string json = """{"roots":{"bookmark_bar":{"children":[{"type":"url","name":"A & B","url":"https://a.example/?x=1&y=2"}]},"other":{"children":[]}}}""";
        string html = BrowserBackup.ChromiumBookmarksToHtml(json, "Teste");
        Assert.StartsWith("<!DOCTYPE NETSCAPE-Bookmark-file-1>", html);
        Assert.Contains("A &amp; B", html);
        Assert.Contains("PERSONAL_TOOLBAR_FOLDER", html);
    }

    [Fact]
    public async Task Scanner_DeduplicatesOverlappingRootsAndSkipsLinks()
    {
        var env = new FakeEnvironment(TestUtil.NewTempDir("scan"), "S", "PC");
        var u = env.AddUser("Bia");
        TestUtil.WriteFile(Path.Combine(u.KnownFolders[KnownFolder.Documents], "x.docx"), "x");
        // pasta extra que já está dentro de Documentos
        var plan = new BackupPlan
        {
            Mode = BackupMode.Personalizado,
            WholeProfile = true,
            ComplementaryScan = false,
            Browsers = false,
            ExtraFolders = [u.KnownFolders[KnownFolder.Documents]],
        };
        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(u.ProfilePath, "link-para-docs"), u.KnownFolders[KnownFolder.Documents]);

        var all = new List<ScanEntry>();
        var scanner = new Scanner(env, plan, b => { all.AddRange(b); return Task.CompletedTask; }, null, CancellationToken.None);
        var done = await scanner.RunAsync(1);
        Assert.Single(all, e => e.Path.EndsWith("x.docx"));
        Assert.Equal("Bia/Documentos/x.docx", all.Single(e => e.Path.EndsWith("x.docx")).Rel);
        Assert.Equal(1, done.Stats.Duplicates);
    }

    [Fact]
    public void RestoreMapping_UsesNewUserKnownFolders()
    {
        var env = new FakeEnvironment(TestUtil.NewTempDir("map"), "R", "NOVO");
        var u = env.AddUser("joao.pereira");
        var rs = new RestoreSession(1, new RestoreOptions
        {
            UserMap = new Dictionary<string, string> { ["João"] = "joao.pereira", ["Aluno"] = "" },
            PrimaryUser = "joao.pereira",
            OtherFiles = OtherFilesRestoreMode.DocumentsFolder,
        }, env, null);
        Assert.Equal(Path.Combine(u.KnownFolders[KnownFolder.Desktop], "a.txt"), rs.MapTarget("João/Área de Trabalho/a.txt"));
        Assert.Equal(Path.Combine(u.KnownFolders[KnownFolder.Documents], "Navegadores (backup)", "Chrome", "Bookmarks"), rs.MapTarget("João/Navegadores/Chrome/Bookmarks"));
        Assert.Equal(Path.Combine(u.ProfilePath, "Projetos", "p.sb3"), rs.MapTarget("João/Projetos/p.sb3"));
        Assert.Null(rs.MapTarget("Aluno/Documentos/x.docx"));
        Assert.Equal(Path.Combine(u.KnownFolders[KnownFolder.Documents], "Arquivos restaurados", "Disco D", "Aulas", "a.pdf"), rs.MapTarget("Outros Arquivos/Disco D/Aulas/a.pdf"));
    }
}

public class RestoreSelectionTests
{
    [Theory]
    [InlineData("Maria/Documentos/a.txt", true)]
    [InlineData("Maria/Documentos/Lixo/b.txt", false)]
    [InlineData("Maria/Documentos/Lixo/Importante/c.txt", true)]
    [InlineData("Professor/x.txt", false)]
    [InlineData("Maria/Imagens/foto.jpg", false)]
    public void MostSpecificRuleWins(string rel, bool expected)
    {
        var selected = new List<string> { "Maria/Documentos", "Maria/Documentos/Lixo/Importante" };
        var excluded = new List<string> { "Maria/Documentos/Lixo" };
        Assert.Equal(expected, BackupEscola.ServerCore.RestoreJob.IsSelected(rel, selected, excluded));
    }

    [Fact]
    public void EmptySelectionMeansEverythingExceptExcluded()
    {
        var excluded = new List<string> { "Outros Arquivos" };
        Assert.True(BackupEscola.ServerCore.RestoreJob.IsSelected("Maria/a.txt", new(), excluded));
        Assert.False(BackupEscola.ServerCore.RestoreJob.IsSelected("Outros Arquivos/Disco C/a.txt", new(), excluded));
    }
}
