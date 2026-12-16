using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;

namespace BackupEscola.Tests;

/// <summary>Carga: muitos notebooks ao mesmo tempo, fila e muitos arquivos pequenos.</summary>
public class StressTests
{
    [Fact]
    public async Task TwentyFiveLaptops_AllCompleteWithQueueAndManySmallFiles()
    {
        const int laptops = 25;
        const int smallFiles = 150;
        await using var server = new TestServer(maxConcurrent: 8);
        var clients = new List<TestClient>();
        try
        {
            for (int i = 0; i < laptops; i++)
            {
                string id = $"S{i:00}";
                var env = new FakeEnvironment(TestUtil.NewTempDir("stress_" + id), id, $"NOTE{i:00}");
                var u = env.AddUser("Aluno" + i);
                string docs = u.KnownFolders[KnownFolder.Documents];
                for (int f = 0; f < smallFiles; f++)
                    TestUtil.WriteFile(Path.Combine(docs, $"pasta{f % 10}", $"arquivo {f}.txt"), $"conteúdo {id} {f}");
                TestUtil.WriteRandom(Path.Combine(u.KnownFolders[KnownFolder.Videos], "aula.mp4"), 1_500_000 + i * 1000, i);
                clients.Add(new TestClient(env, server.Address));
            }
            for (int i = 0; i < laptops; i++) await server.WaitForMachine($"S{i:00}");

            var ids = Enumerable.Range(0, laptops).Select(i => $"S{i:00}").ToList();
            var msgs = server.Manager.StartBackup(ids, new BackupOptions { Mode = BackupMode.Rapido, Browsers = false }, scanOnly: false);
            Assert.Empty(msgs);

            int maxTransferring = 0;
            await TestUtil.WaitUntil(() =>
            {
                var jobs = ids.Select(id => server.Manager.GetMachine(id)!.CurrentJob).ToList();
                maxTransferring = Math.Max(maxTransferring, jobs.Count(j => j != null && j.Status == JobStatus.Transferring));
                return jobs.All(j => j != null && StatusText.IsTerminal(j.Status));
            }, TimeSpan.FromSeconds(180), "término de todos os backups");

            Assert.True(maxTransferring <= 8, $"limite de simultâneos violado: {maxTransferring}");
            for (int i = 0; i < laptops; i++)
            {
                var job = server.Manager.GetMachine($"S{i:00}")!.CurrentJob!;
                Assert.Equal(JobStatus.Completed, job.Status);
                string dest = job.Row.DestFolder!;
                string userDir = Path.Combine(dest, "Aluno" + i);
                Assert.Equal(smallFiles, Directory.GetFiles(Path.Combine(userDir, "Documentos"), "*", SearchOption.AllDirectories).Length);
                var src = clients[i].Env.Users[0].KnownFolders[KnownFolder.Videos];
                Assert.Equal(TestUtil.Sha(Path.Combine(src, "aula.mp4")), TestUtil.Sha(Path.Combine(userDir, "Vídeos", "aula.mp4")));
                Assert.True(File.Exists(Path.Combine(dest, "Relatório.html")));
            }
            var (_, stats) = server.Manager.GetSnapshot();
            Assert.Equal(laptops, stats.Completed);
        }
        finally
        {
            foreach (var c in clients) await c.DisposeAsync();
        }
    }
}
