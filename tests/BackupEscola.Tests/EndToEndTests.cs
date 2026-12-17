using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;

namespace BackupEscola.Tests;

/// <summary>Testes ponta a ponta: servidor e cliente reais conversando por TCP local.</summary>
public class EndToEndTests
{
    private static readonly DateTime OldDate = new(2024, 3, 15, 10, 30, 0, DateTimeKind.Utc);

    private const string ChromeBookmarks = """
        {"roots":{"bookmark_bar":{"children":[{"type":"url","name":"Portal da Escola","url":"https://escola.example/","date_added":"13350000000000000"},
        {"type":"folder","name":"Aulas","children":[{"type":"url","name":"Matemática","url":"https://mat.example/"}]}],"type":"folder","name":"Barra"},
        "other":{"children":[],"type":"folder"},"synced":{"children":[],"type":"folder"}},"version":1}
        """;

    /// <summary>Monta um notebook "antigo" típico de professor.</summary>
    private static FakeEnvironment CreateOldLaptop(string id = "M1", string name = "NOTEBOOK01")
    {
        var env = new FakeEnvironment(TestUtil.NewTempDir("old_" + id), id, name);
        string redirectedDocs = Path.Combine(env.Root, "D", "Docs da Maria");
        var maria = env.AddUser("Maria", redirectDocumentsTo: redirectedDocs);
        TestUtil.WriteFile(Path.Combine(maria.KnownFolders[KnownFolder.Desktop], "lista de chamada.txt"), "chamada", OldDate);
        TestUtil.WriteFile(Path.Combine(redirectedDocs, "Planos", "plano de aula.docx"), "plano de aula conteúdo", OldDate);
        TestUtil.WriteFile(Path.Combine(redirectedDocs, "notas.xlsx"), "notas", OldDate);
        TestUtil.WriteFile(Path.Combine(maria.KnownFolders[KnownFolder.Pictures], "Festa Junina", "foto1.jpg"), "jpgdata", OldDate);
        TestUtil.WriteRandom(Path.Combine(maria.KnownFolders[KnownFolder.Videos], "apresentacao.mp4"), 3_500_000, 1);
        TestUtil.WriteFile(Path.Combine(maria.ProfilePath, "Projetos Escolares", "feira.pptx"), "feira de ciências");
        TestUtil.WriteFile(Path.Combine(maria.ProfilePath, "AppData", "Local", "Temp", "lixo.tmp"), "temporário");
        TestUtil.WriteFile(Path.Combine(maria.ProfilePath, "AppData", "Roaming", "app", "config.ini"), "config");
        TestUtil.WriteFile(Path.Combine(maria.ProfilePath, "NTUSER.DAT"), "registro");
        TestUtil.WriteFile(Path.Combine(maria.KnownFolders[KnownFolder.Desktop], "desktop.ini"), "[.ShellClassInfo]");
        TestUtil.WriteFile(Path.Combine(maria.ProfilePath, "AppData", "Local", "Google", "Chrome", "User Data", "Default", "Bookmarks"), ChromeBookmarks);
        TestUtil.WriteFile(Path.Combine(maria.ProfilePath, "AppData", "Local", "Google", "Chrome", "User Data", "Default", "Preferences"), "{}");
        TestUtil.WriteFile(Path.Combine(maria.ProfilePath, "AppData", "Local", "Google", "Chrome", "User Data", "Default", "History"), "historico");

        var prof = env.AddUser("Professor", isCurrent: false);
        TestUtil.WriteFile(Path.Combine(prof.KnownFolders[KnownFolder.Documents], "provas", "prova 1.pdf"), "prova");

        // pastas pessoais fora dos perfis (varredura complementar)
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "Material Escolar", "aula 1.docx"), "material");
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "Material Escolar", "programa.exe"), "exe"); // extensão fora da lista
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "Windows", "System32", "relatorio.docx"), "sistema");
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "Program Files", "App", "manual.pdf"), "manual");
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "xampp", "a.dll"), "x");
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "xampp", "b.dll"), "x");
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "xampp", "c.dll"), "x");
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "xampp", "htdocs.html"), "x");
        TestUtil.WriteFile(Path.Combine(env.DriveRoot, "pagefile.sys"), "x");
        return env;
    }

    [Fact]
    public async Task CompleteBackup_OrganizesVerifiesAndReports()
    {
        await using var server = new TestServer();
        var env = CreateOldLaptop();
        await using var client = new TestClient(env, server.Address);
        var machine = await server.WaitForMachine("M1");
        server.Manager.UpdateIdentity("M1", new MachineIdentity { Responsible = "Maria Silva", Patrimony = "PAT-001", Sector = "5º ano" });

        var msgs = server.Manager.StartBackup(["M1"], new BackupOptions { Mode = BackupMode.Completo }, scanOnly: false);
        Assert.Empty(msgs);
        var job = await server.WaitForJobEnd("M1");

        Assert.Equal(JobStatus.Completed, job.Status);
        string dest = job.Row.DestFolder!;
        Assert.StartsWith(Path.Combine(server.Manager.Settings.DestinationRoot, "Maria Silva - NOTEBOOK01"), dest);

        // organização por usuário com nomes em português
        string F(string rel) => Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(F("Maria/Área de Trabalho/lista de chamada.txt")));
        Assert.True(File.Exists(F("Maria/Documentos/Planos/plano de aula.docx")), "Documentos redirecionados devem ser encontrados");
        Assert.True(File.Exists(F("Maria/Documentos/notas.xlsx")));
        Assert.True(File.Exists(F("Maria/Imagens/Festa Junina/foto1.jpg")));
        Assert.True(File.Exists(F("Maria/Vídeos/apresentacao.mp4")));
        Assert.True(File.Exists(F("Maria/Projetos Escolares/feira.pptx")), "pastas personalizadas do perfil");
        Assert.True(File.Exists(F("Professor/Documentos/provas/prova 1.pdf")), "outros usuários");
        Assert.True(File.Exists(F($"Outros Arquivos/{PathUtil.DriveLabel(env.DriveRoot)}/Material Escolar/aula 1.docx")), "varredura complementar");

        // navegadores
        Assert.True(File.Exists(F("Maria/Navegadores/Chrome/Default/Bookmarks")));
        string favHtml = File.ReadAllText(F("Maria/Navegadores/Chrome/Default/Favoritos para importar.html"));
        Assert.Contains("Portal da Escola", favHtml);
        Assert.Contains("https://mat.example/", favHtml);
        Assert.True(File.Exists(F("Maria/Navegadores/LEIA-ME - Senhas e migração.txt")));
        Assert.False(File.Exists(F("Maria/Navegadores/Chrome/Default/History")), "histórico só quando selecionado");

        // exclusões
        Assert.False(Directory.Exists(F("Maria/AppData")));
        Assert.False(File.Exists(F("Maria/NTUSER.DAT")));
        Assert.False(File.Exists(F("Maria/Área de Trabalho/desktop.ini")));
        Assert.False(File.Exists(F($"Outros Arquivos/{PathUtil.DriveLabel(env.DriveRoot)}/Material Escolar/programa.exe")));
        Assert.False(Directory.Exists(F($"Outros Arquivos/{PathUtil.DriveLabel(env.DriveRoot)}/Windows")));
        Assert.False(Directory.Exists(F($"Outros Arquivos/{PathUtil.DriveLabel(env.DriveRoot)}/Program Files")));
        Assert.False(Directory.Exists(F($"Outros Arquivos/{PathUtil.DriveLabel(env.DriveRoot)}/xampp")));
        Assert.False(Directory.Exists(F($"Outros Arquivos/{PathUtil.DriveLabel(env.DriveRoot)}/Users")), "perfis não são duplicados na varredura complementar");
        Assert.Empty(Directory.GetFiles(dest, "*.bkpart", SearchOption.AllDirectories));

        // integridade e datas preservadas
        Assert.Equal(TestUtil.Sha(Path.Combine(env.Users[0].KnownFolders[KnownFolder.Videos], "apresentacao.mp4")), TestUtil.Sha(F("Maria/Vídeos/apresentacao.mp4")));
        Assert.Equal(OldDate, File.GetLastWriteTimeUtc(F("Maria/Documentos/notas.xlsx")));

        // relatórios
        Assert.True(File.Exists(Path.Combine(dest, "Relatório.html")));
        Assert.True(File.Exists(Path.Combine(dest, "Relatório.csv")));
        Assert.True(File.Exists(Path.Combine(dest, "_info_backup.json")));
        string html = TestUtil.ReadReport(Path.Combine(dest, "Relatório.html"));
        Assert.Contains("Maria Silva", html);
        Assert.Contains("PAT-001", html);
        await TestUtil.WaitUntil(() => File.Exists(Path.Combine(server.Manager.Settings.DestinationRoot, "Relatório Geral.html")), TimeSpan.FromSeconds(10), "relatório geral");

        Assert.Equal(job.TotalFiles, job.DoneFiles);
        Assert.Equal(0, job.FailedFiles);

        // a identificação permanece salva
        var reloaded = server.Db.LoadMachines().Single(m => m.MachineId == "M1");
        Assert.Equal("Maria Silva", reloaded.Identity.Responsible);
    }

    [Fact]
    public async Task QuickMode_CopiesOnlyMainFolders_AndAnalyzeThenStartReusesScan()
    {
        await using var server = new TestServer();
        var env = CreateOldLaptop("M2", "NOTEBOOK02");
        await using var client = new TestClient(env, server.Address);
        await server.WaitForMachine("M2");

        server.Manager.StartBackup(["M2"], new BackupOptions { Mode = BackupMode.Rapido }, scanOnly: true);
        await TestUtil.WaitUntil(() => server.Manager.GetMachine("M2")!.CurrentJob!.Status == JobStatus.Analyzed, TimeSpan.FromSeconds(20), "análise");
        var job = server.Manager.GetMachine("M2")!.CurrentJob!;
        Assert.True(job.TotalFiles > 0);
        Assert.Null(job.Row.DestFolder);
        var details = server.Manager.GetDetails("M2")!;
        Assert.Contains(details.Categories.Keys, k => k == "Vídeos");

        server.Manager.StartBackup(["M2"], new BackupOptions { Mode = BackupMode.Rapido }, scanOnly: false);
        var done = await server.WaitForJobEnd("M2");
        Assert.Same(job, done);
        Assert.Equal(JobStatus.Completed, done.Status);
        string dest = done.Row.DestFolder!;
        Assert.True(File.Exists(Path.Combine(dest, "Maria", "Documentos", "notas.xlsx")));
        Assert.False(Directory.Exists(Path.Combine(dest, "Maria", "Projetos Escolares")), "modo rápido não copia o perfil inteiro");
        Assert.False(Directory.Exists(Path.Combine(dest, "Outros Arquivos")), "modo rápido não faz varredura complementar");
    }

    [Fact]
    public async Task InterruptedTransfer_ResumesFromPartialFile()
    {
        await using var server = new TestServer();
        var env = new FakeEnvironment(TestUtil.NewTempDir("resume"), "M3", "NOTEBOOK03");
        var u = env.AddUser("Ana");
        string big = Path.Combine(u.KnownFolders[KnownFolder.Videos], "aula gravada.mp4");
        TestUtil.WriteRandom(big, 12 * 1024 * 1024, 7);
        TestUtil.WriteFile(Path.Combine(u.KnownFolders[KnownFolder.Documents], "a.txt"), "a");

        var client = new TestClient(env, server.Address);
        await server.WaitForMachine("M3");
        // limita a velocidade para conseguir interromper no meio
        server.Manager.UpdateIdentity("M3", new MachineIdentity { Responsible = "Ana Souza", SpeedLimitMBps = 3 });
        server.Manager.StartBackup(["M3"], new BackupOptions { Mode = BackupMode.Rapido, Browsers = false }, false);
        var job = server.Manager.GetMachine("M3")!.CurrentJob!;
        await TestUtil.WaitUntil(() => job.Status == JobStatus.Transferring && job.TransferredBytes > 3 * 1024 * 1024, TimeSpan.FromSeconds(30), "parte da transferência");

        // "desliga" o notebook no meio da transferência
        await client.DisposeAsync();
        await TestUtil.WaitUntil(() => job.Status == JobStatus.Interrupted, TimeSpan.FromSeconds(20), "estado interrompido");
        long before = job.TransferredBytes;
        string partial = Directory.GetFiles(job.Row.DestFolder!, "*.bkpart", SearchOption.AllDirectories).Single();
        Assert.True(new FileInfo(partial).Length > 0);

        // reconecta sem limite: deve retomar sozinho a partir do arquivo parcial
        server.Manager.UpdateIdentity("M3", new MachineIdentity { Responsible = "Ana Souza", SpeedLimitMBps = 0 });
        await using var client2 = new TestClient(env, server.Address);
        var done = await server.WaitForJobEnd("M3");
        Assert.Equal(JobStatus.Completed, done.Status);
        string dst = Path.Combine(done.Row.DestFolder!, "Ana", "Vídeos", "aula gravada.mp4");
        Assert.Equal(TestUtil.Sha(big), TestUtil.Sha(dst));
        Assert.True(done.TransferredBytes < 12 * 1024 * 1024 + before - 1024 * 1024,
            $"a retomada não deve reenviar o arquivo inteiro (enviados {done.TransferredBytes}, antes {before})");
    }

    [Fact]
    public async Task PauseAndResume_ThenCancelKeepsReceivedFiles()
    {
        await using var server = new TestServer();
        var env = new FakeEnvironment(TestUtil.NewTempDir("pause"), "M4", "NOTEBOOK04");
        var u = env.AddUser("Carlos");
        for (int i = 0; i < 6; i++) TestUtil.WriteRandom(Path.Combine(u.KnownFolders[KnownFolder.Documents], $"arquivo{i}.pdf"), 1024 * 1024, i);
        await using var client = new TestClient(env, server.Address);
        await server.WaitForMachine("M4");
        server.Manager.UpdateIdentity("M4", new MachineIdentity { SpeedLimitMBps = 2 });
        server.Manager.StartBackup(["M4"], new BackupOptions { Mode = BackupMode.Rapido, Browsers = false }, false);
        var job = server.Manager.GetMachine("M4")!.CurrentJob!;
        await TestUtil.WaitUntil(() => job.Status == JobStatus.Transferring && job.TransferredBytes > 512 * 1024, TimeSpan.FromSeconds(20), "transferindo");

        Assert.Empty(server.Manager.Pause(["M4"]));
        Assert.Equal(JobStatus.Paused, job.Status);
        await Task.Delay(1500);
        long frozen = job.TransferredBytes;
        await Task.Delay(1000);
        Assert.True(job.TransferredBytes - frozen < 1024 * 1024 + 64 * 1024, "não deve continuar transferindo após pausar");

        server.Manager.UpdateIdentity("M4", new MachineIdentity { SpeedLimitMBps = 0 });
        Assert.Empty(server.Manager.Resume(["M4"]));
        var done = await server.WaitForJobEnd("M4");
        Assert.Equal(JobStatus.Completed, done.Status);
        Assert.Equal(6, done.DoneFiles);
    }

    [Fact]
    public async Task Incremental_CopiesOnlyNewOrModifiedFiles()
    {
        await using var server = new TestServer();
        var env = new FakeEnvironment(TestUtil.NewTempDir("inc"), "M5", "NOTEBOOK05");
        var u = env.AddUser("Pedro");
        string docs = u.KnownFolders[KnownFolder.Documents];
        for (int i = 0; i < 10; i++) TestUtil.WriteFile(Path.Combine(docs, $"doc{i}.docx"), "versão 1 " + i, OldDate);
        await using var client = new TestClient(env, server.Address);
        await server.WaitForMachine("M5");

        server.Manager.StartBackup(["M5"], new BackupOptions { Mode = BackupMode.Completo, Browsers = false }, false);
        var first = await server.WaitForJobEnd("M5");
        Assert.Equal(JobStatus.Completed, first.Status);

        TestUtil.WriteFile(Path.Combine(docs, "doc3.docx"), "versão 2 alterada", DateTime.UtcNow);
        TestUtil.WriteFile(Path.Combine(docs, "novo.docx"), "arquivo novo");

        server.Manager.StartBackup(["M5"], new BackupOptions { Mode = BackupMode.Incremental }, false);
        await TestUtil.WaitUntil(() => server.Manager.GetMachine("M5")!.CurrentJob != first, TimeSpan.FromSeconds(5), "novo trabalho");
        var inc = await server.WaitForJobEnd("M5");
        Assert.Equal(JobStatus.Completed, inc.Status);
        Assert.Equal(first.Row.DestFolder, inc.Row.DestFolder);
        Assert.Equal(2, inc.DoneFiles);
        Assert.Equal(9, inc.UnchangedFiles);
        Assert.Equal("versão 2 alterada", File.ReadAllText(Path.Combine(inc.Row.DestFolder!, "Pedro", "Documentos", "doc3.docx")));
    }

    [Fact]
    public async Task Queue_RespectsConcurrencyLimitAndPriority()
    {
        await using var server = new TestServer(maxConcurrent: 1);
        var clients = new List<TestClient>();
        var ids = new List<string>();
        for (int n = 0; n < 3; n++)
        {
            string id = "Q" + n;
            ids.Add(id);
            var env = new FakeEnvironment(TestUtil.NewTempDir("queue" + n), id, "NOTEBOOK1" + n);
            var u = env.AddUser("Aluno" + n);
            for (int i = 0; i < 4; i++) TestUtil.WriteRandom(Path.Combine(u.KnownFolders[KnownFolder.Pictures], $"img{i}.png"), 400_000, n * 10 + i);
            clients.Add(new TestClient(env, server.Address));
        }
        foreach (var id in ids) await server.WaitForMachine(id);
        foreach (var id in ids) server.Manager.UpdateIdentity(id, new MachineIdentity { SpeedLimitMBps = 4, Priority = id == "Q2" ? 1 : 0 });

        server.Manager.StartBackup(ids, new BackupOptions { Mode = BackupMode.Rapido, Browsers = false }, false);
        int maxActive = 0;
        string? firstStarted = null;
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < end)
        {
            var jobs = ids.Select(i => server.Manager.GetMachine(i)!.CurrentJob!).ToList();
            var active = jobs.Where(j => j.Status == JobStatus.Transferring).ToList();
            maxActive = Math.Max(maxActive, active.Count);
            if (firstStarted == null && active.Count > 0) firstStarted = active[0].Machine.MachineId;
            if (jobs.All(j => StatusText.IsTerminal(j.Status))) break;
            await Task.Delay(20);
        }
        Assert.All(ids, id => Assert.Equal(JobStatus.Completed, server.Manager.GetMachine(id)!.CurrentJob!.Status));
        Assert.Equal(1, maxActive);
        Assert.Equal("Q2", firstStarted);
        foreach (var c in clients) await c.DisposeAsync();
    }

    [Fact]
    public async Task Restore_MapsUsersAndAppliesConflictPolicies()
    {
        await using var server = new TestServer();
        var oldEnv = CreateOldLaptop("M6", "NOTEBOOK06");
        await using (var oldClient = new TestClient(oldEnv, server.Address))
        {
            await server.WaitForMachine("M6");
            server.Manager.UpdateIdentity("M6", new MachineIdentity { Responsible = "Maria Silva" });
            server.Manager.StartBackup(["M6"], new BackupOptions { Mode = BackupMode.Completo }, false);
            var b = await server.WaitForJobEnd("M6");
            Assert.Equal(JobStatus.Completed, b.Status);
        }
        var backup = server.Manager.ListBackups().Single(b => b.MachineId == "M6");
        Assert.Contains("Maria", JobManager.GetBackupUserFolders(backup.Folder));
        Assert.Contains("Professor", JobManager.GetBackupUserFolders(backup.Folder));
        Assert.DoesNotContain("Outros Arquivos", JobManager.GetBackupUserFolders(backup.Folder));

        // notebook novo: usuário com outro nome e um arquivo conflitante
        var newEnv = new FakeEnvironment(TestUtil.NewTempDir("new"), "N1", "NOVO01");
        var nu = newEnv.AddUser("maria.silva");
        string conflict = Path.Combine(nu.KnownFolders[KnownFolder.Documents], "notas.xlsx");
        TestUtil.WriteFile(conflict, "arquivo que já estava no notebook novo");
        await using var newClient = new TestClient(newEnv, server.Address);
        await server.WaitForMachine("N1");

        var req = new RestoreRequest
        {
            SourceFolder = backup.Folder,
            SourceJobId = backup.JobId,
            SelectedPaths = ["Maria", "Outros Arquivos"],
            Options = new RestoreOptions
            {
                UserMap = new Dictionary<string, string> { ["Maria"] = "maria.silva", ["Professor"] = "" },
                PrimaryUser = "maria.silva",
                Conflict = ConflictPolicy.KeepBoth,
                OtherFiles = OtherFilesRestoreMode.DocumentsFolder,
                ApplyBookmarks = true,
            },
        };
        Assert.Empty(server.Manager.StartRestore("N1", req));
        var r = await server.WaitForJobEnd("N1");
        Assert.Equal(JobStatus.Completed, r.Status);

        string docs = nu.KnownFolders[KnownFolder.Documents];
        Assert.Equal("arquivo que já estava no notebook novo", File.ReadAllText(conflict));
        Assert.Equal("notas", File.ReadAllText(Path.Combine(docs, "notas (1).xlsx")));
        Assert.True(File.Exists(Path.Combine(docs, "Planos", "plano de aula.docx")));
        Assert.Equal(OldDate, File.GetLastWriteTimeUtc(Path.Combine(docs, "Planos", "plano de aula.docx")));
        Assert.True(File.Exists(Path.Combine(nu.KnownFolders[KnownFolder.Desktop], "lista de chamada.txt")));
        Assert.True(File.Exists(Path.Combine(nu.ProfilePath, "Projetos Escolares", "feira.pptx")));
        Assert.True(File.Exists(Path.Combine(docs, "Arquivos restaurados", PathUtil.DriveLabel(oldEnv.DriveRoot), "Material Escolar", "aula 1.docx")));
        Assert.True(File.Exists(Path.Combine(docs, "Navegadores (backup)", "Chrome", "Default", "Favoritos para importar.html")));
        Assert.False(Directory.Exists(Path.Combine(docs, "provas")), "usuário Professor não foi selecionado");
        Assert.Equal(
            TestUtil.Sha(Path.Combine(oldEnv.Users[0].KnownFolders[KnownFolder.Videos], "apresentacao.mp4")),
            TestUtil.Sha(Path.Combine(nu.KnownFolders[KnownFolder.Videos], "apresentacao.mp4")));
        Assert.Empty(Directory.GetFiles(nu.ProfilePath, "*.bkpart", SearchOption.AllDirectories));
        Assert.NotNull(r.ReportPath);
        Assert.True(File.Exists(r.ReportPath));

        // segunda restauração com "Ignorar": nada é sobrescrito nem duplicado
        req.Options.Conflict = ConflictPolicy.Skip;
        Assert.Empty(server.Manager.StartRestore("N1", req));
        await TestUtil.WaitUntil(() => server.Manager.GetMachine("N1")!.CurrentJob != r, TimeSpan.FromSeconds(5), "novo trabalho");
        var r2 = await server.WaitForJobEnd("N1");
        Assert.Equal(JobStatus.Completed, r2.Status);
        Assert.Equal(0, r2.DoneFiles);
        Assert.Equal(r2.TotalFiles, r2.SkippedFiles);
        Assert.False(File.Exists(Path.Combine(docs, "notas (2).xlsx")));
    }

    [Fact]
    public async Task ServerRestart_ResumesIncompleteBackup()
    {
        string dir = TestUtil.NewTempDir("restart");
        string db = Path.Combine(dir, "servidor.db");
        string dest = Path.Combine(dir, "dest");
        var env = new FakeEnvironment(TestUtil.NewTempDir("restart_nb"), "M7", "NOTEBOOK07");
        var u = env.AddUser("Julia");
        string big = Path.Combine(u.KnownFolders[KnownFolder.Documents], "grande.zip");
        TestUtil.WriteRandom(big, 8 * 1024 * 1024, 3);
        TestUtil.WriteFile(Path.Combine(u.KnownFolders[KnownFolder.Documents], "pequeno.txt"), "p");

        var server1 = new TestServer(db, dest);
        var client = new TestClient(env, server1.Address);
        await server1.WaitForMachine("M7");
        server1.Manager.UpdateIdentity("M7", new MachineIdentity { Responsible = "Julia Costa", SpeedLimitMBps = 2 });
        server1.Manager.StartBackup(["M7"], new BackupOptions { Mode = BackupMode.Rapido, Browsers = false }, false);
        var job1 = server1.Manager.GetMachine("M7")!.CurrentJob!;
        await TestUtil.WaitUntil(() => job1.TransferredBytes > 2 * 1024 * 1024, TimeSpan.FromSeconds(30), "parte da transferência");
        long jobId = job1.Id;

        // "queda de energia" do servidor
        await server1.DisposeAsync();
        await client.DisposeAsync();

        await using var server2 = new TestServer(db, dest);
        var job2 = server2.Manager.GetMachine("M7")!.CurrentJob!;
        Assert.Equal(jobId, job2.Id);
        Assert.Equal(JobStatus.Interrupted, job2.Status);
        Assert.Equal("Julia Costa", server2.Manager.GetMachine("M7")!.Identity.Responsible);

        server2.Manager.UpdateIdentity("M7", new MachineIdentity { Responsible = "Julia Costa", SpeedLimitMBps = 0 });
        await using var client2 = new TestClient(env, server2.Address);
        var done = await server2.WaitForJobEnd("M7");
        Assert.Equal(JobStatus.Completed, done.Status);
        Assert.Equal(TestUtil.Sha(big), TestUtil.Sha(Path.Combine(done.Row.DestFolder!, "Julia", "Documentos", "grande.zip")));
    }

    [Fact]
    public async Task FolderBrowsingAndCustomSelection_FromServer()
    {
        await using var server = new TestServer();
        var env = CreateOldLaptop("M8", "NOTEBOOK08");
        string extra = Path.Combine(env.Root, "E", "Aulas 2026");
        TestUtil.WriteFile(Path.Combine(extra, "cronograma.odt"), "cronograma");
        TestUtil.WriteFile(Path.Combine(extra, "dados.bin"), "qualquer extensão em pasta selecionada");
        await using var client = new TestClient(env, server.Address);
        await server.WaitForMachine("M8");

        var root = await server.Manager.ListDirAsync("M8", "");
        Assert.Null(root.Error);
        Assert.Contains(root.Entries, e => e.Tag == "Usuário" && e.Name == "Maria");
        var sub = await server.Manager.ListDirAsync("M8", Path.Combine(env.Root, "E"));
        Assert.Contains(sub.Entries, e => e.Name == "Aulas 2026");

        server.Manager.SetCustomPlan("M8", new BackupPlan
        {
            Mode = BackupMode.Personalizado,
            Users = ["Maria"],
            IncludePublic = false,
            KnownFolders = [KnownFolder.Documents, KnownFolder.Desktop],
            WholeProfile = false,
            ExtraFolders = [extra],
            ExcludedPaths = [Path.Combine(env.Root, "D", "Docs da Maria", "Planos")],
            ComplementaryScan = false,
            Browsers = false,
        });
        server.Manager.StartBackup(["M8"], new BackupOptions { Mode = BackupMode.Completo, UseIndividualConfig = true }, false);
        var job = await server.WaitForJobEnd("M8");
        Assert.Equal(JobStatus.Completed, job.Status);
        string dest = job.Row.DestFolder!;
        Assert.True(File.Exists(Path.Combine(dest, "Maria", "Documentos", "notas.xlsx")));
        Assert.False(Directory.Exists(Path.Combine(dest, "Maria", "Documentos", "Planos")), "pasta desmarcada");
        Assert.False(Directory.Exists(Path.Combine(dest, "Maria", "Imagens")), "pasta conhecida desmarcada");
        Assert.False(Directory.Exists(Path.Combine(dest, "Professor")), "usuário não selecionado");
        Assert.True(File.Exists(Path.Combine(dest, "Outros Arquivos", PathUtil.DriveLabel(extra), PathUtil.WithoutRoot(extra).Replace('/', Path.DirectorySeparatorChar), "dados.bin")));
    }

    [Fact]
    public async Task TreeSelection_UncheckedKnownFolderAndPublicAreSkipped()
    {
        await using var server = new TestServer();
        var env = CreateOldLaptop("M10", "NOTEBOOK10");
        await using var client = new TestClient(env, server.Address);
        await server.WaitForMachine("M10");
        var maria = env.Users.First(u => u.Name == "Maria");

        // Como a tela "Selecionar pastas" monta o plano: usuário marcado, Área de Trabalho desmarcada na árvore.
        server.Manager.SetCustomPlan("M10", new BackupPlan
        {
            Mode = BackupMode.Personalizado,
            Users = ["Maria"],
            IncludePublic = false,
            WholeProfile = true,
            ExcludedPaths = [maria.KnownFolders[KnownFolder.Desktop]],
            ComplementaryScan = false,
            Browsers = false,
        });
        server.Manager.StartBackup(["M10"], new BackupOptions { Mode = BackupMode.Completo }, false);
        var job = await server.WaitForJobEnd("M10");
        Assert.Equal(JobStatus.Completed, job.Status);
        string dest = job.Row.DestFolder!;
        Assert.False(Directory.Exists(Path.Combine(dest, "Maria", "Área de Trabalho")), "pasta conhecida desmarcada na árvore");
        Assert.True(File.Exists(Path.Combine(dest, "Maria", "Documentos", "notas.xlsx")));
        Assert.True(File.Exists(Path.Combine(dest, "Maria", "Projetos Escolares", "feira.pptx")));
        Assert.False(Directory.Exists(Path.Combine(dest, "Outros Arquivos")));
    }

    [Fact]
    public async Task LockedOrMissingFiles_AreReportedWithoutStoppingBackup()
    {
        await using var server = new TestServer();
        var env = new FakeEnvironment(TestUtil.NewTempDir("err"), "M9", "NOTEBOOK09");
        var u = env.AddUser("Lia");
        string docs = u.KnownFolders[KnownFolder.Documents];
        for (int i = 0; i < 5; i++) TestUtil.WriteFile(Path.Combine(docs, $"ok{i}.txt"), "ok" + i);
        string vanish = Path.Combine(docs, "vai sumir.txt");
        TestUtil.WriteFile(vanish, "x");
        await using var client = new TestClient(env, server.Address);
        await server.WaitForMachine("M9");

        server.Manager.StartBackup(["M9"], new BackupOptions { Mode = BackupMode.Rapido, Browsers = false }, scanOnly: true);
        await TestUtil.WaitUntil(() => server.Manager.GetMachine("M9")!.CurrentJob!.Status == JobStatus.Analyzed, TimeSpan.FromSeconds(20), "análise");
        File.Delete(vanish); // removido entre a análise e a cópia
        server.Manager.StartBackup(["M9"], new BackupOptions { Mode = BackupMode.Rapido, Browsers = false }, false);
        var job = await server.WaitForJobEnd("M9");
        Assert.Equal(JobStatus.CompletedWithIssues, job.Status);
        Assert.Equal(5, job.DoneFiles);
        Assert.Equal(1, job.FailedFiles);
        string csv = TestUtil.ReadReport(Path.Combine(job.Row.DestFolder!, "Relatório.csv"));
        Assert.Contains("vai sumir.txt", csv);
        Assert.Contains("não encontrado", csv, StringComparison.OrdinalIgnoreCase);

        // recria e usa "Repetir arquivos com erro"
        TestUtil.WriteFile(vanish, "voltou");
        Assert.Empty(server.Manager.RetryErrors(["M9"]));
        var again = await server.WaitForJobEnd("M9");
        Assert.Equal(JobStatus.Completed, again.Status);
        Assert.Equal("voltou", File.ReadAllText(Path.Combine(job.Row.DestFolder!, "Lia", "Documentos", "vai sumir.txt")));
    }
}
