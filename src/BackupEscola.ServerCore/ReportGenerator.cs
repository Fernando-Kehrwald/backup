using System.Net;
using System.Text;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;

namespace BackupEscola.ServerCore;

/// <summary>Relatórios HTML (legíveis) e CSV (planilha) individuais, de restauração e geral.</summary>
public static class ReportGenerator
{
    private const int MaxHtmlRows = 3000;

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string Csv(string? s)
    {
        s ??= "";
        return s.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private const string Css = """
        <style>
        body{font-family:"Segoe UI",Arial,sans-serif;margin:24px;color:#1f2937;background:#f8fafc}
        h1{font-size:22px;margin:0 0 4px} h2{font-size:17px;margin:28px 0 8px;color:#0f3d6e}
        .sub{color:#64748b;margin-bottom:18px}
        table{border-collapse:collapse;background:#fff;box-shadow:0 1px 3px rgba(0,0,0,.08);margin-bottom:8px}
        th,td{padding:6px 12px;border-bottom:1px solid #e5e7eb;text-align:left;font-size:13px;vertical-align:top}
        th{background:#0f3d6e;color:#fff;font-weight:600} tr:nth-child(even) td{background:#f9fafb}
        table.kv th{background:#eef2f7;color:#334155;width:240px}
        .ok{color:#15803d;font-weight:600}.warn{color:#b45309;font-weight:600}.err{color:#b91c1c;font-weight:600}
        .badge{display:inline-block;padding:2px 10px;border-radius:12px;font-size:12px;font-weight:600}
        .b-ok{background:#dcfce7;color:#166534}.b-warn{background:#fef3c7;color:#92400e}.b-err{background:#fee2e2;color:#991b1b}.b-n{background:#e2e8f0;color:#334155}
        .num{text-align:right;white-space:nowrap} .path{font-family:Consolas,monospace;font-size:12px;word-break:break-all}
        .note{background:#eff6ff;border-left:4px solid #3b82f6;padding:10px 14px;margin:10px 0;font-size:13px}
        footer{margin-top:30px;color:#94a3b8;font-size:12px}
        </style>
        """;

    private static string Badge(JobStatus s) => s switch
    {
        JobStatus.Completed => $"<span class='badge b-ok'>{H(StatusText.Of(s))}</span>",
        JobStatus.CompletedWithIssues => $"<span class='badge b-warn'>{H(StatusText.Of(s))}</span>",
        JobStatus.Failed or JobStatus.Cancelled => $"<span class='badge b-err'>{H(StatusText.Of(s))}</span>",
        _ => $"<span class='badge b-n'>{H(StatusText.Of(s))}</span>",
    };

    private static void Kv(StringBuilder sb, string k, string v, bool raw = false) =>
        sb.Append("<tr><th>").Append(H(k)).Append("</th><td>").Append(raw ? v : H(v)).Append("</td></tr>\n");

    public static string WriteBackupReport(JobManager mgr, BackupJob job)
    {
        var db = mgr.Db;
        var m = job.Machine;
        job.RecountFromDb();
        string folder = job.Row.DestFolder!;
        string htmlPath = Path.Combine(folder, FolderNames.ReportHtml);
        string csvPath = Path.Combine(folder, FolderNames.ReportCsv);
        var issues = db.GetIssues(job.Id);
        var elapsed = job.Elapsed;

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang='pt-BR'><head><meta charset='utf-8'><title>Relatório de backup - ").Append(H(m.DisplayName)).Append("</title>").Append(Css).Append("</head><body>\n");
        sb.Append("<h1>Relatório de backup</h1><div class='sub'>").Append(H(m.DisplayName)).Append(" — gerado em ").Append(H(Fmt.DateTime(DateTime.Now))).Append("</div>\n");

        sb.Append("<h2>Resumo</h2><table class='kv'>\n");
        Kv(sb, "Responsável", m.Identity.Responsible);
        Kv(sb, "Computador", m.ComputerName);
        Kv(sb, "Patrimônio", m.Identity.Patrimony);
        Kv(sb, "Setor / turma", m.Identity.Sector);
        Kv(sb, "Usuários copiados", string.Join(", ", job.Summary.UserFolders.Keys));
        Kv(sb, "Modo", StatusText.Of(job.Plan.Mode));
        Kv(sb, "Início", job.Row.Started.HasValue ? Fmt.DateTime(job.Row.Started.Value) : "—");
        Kv(sb, "Término", job.Row.Finished.HasValue ? Fmt.DateTime(job.Row.Finished.Value) : "—");
        Kv(sb, "Arquivos encontrados", Fmt.Number(job.TotalFiles));
        Kv(sb, "Arquivos transferidos", Fmt.Number(job.DoneFiles));
        if (job.UnchangedFiles > 0) Kv(sb, "Arquivos inalterados (incremental)", Fmt.Number(job.UnchangedFiles));
        Kv(sb, "Arquivos com erro", $"<span class='{(job.FailedFiles > 0 ? "err" : "ok")}'>{Fmt.Number(job.FailedFiles)}</span>", raw: true);
        Kv(sb, "Somente na nuvem (não copiados)", Fmt.Number(job.Summary.Stats.CloudOnly));
        Kv(sb, "Pastas inacessíveis", Fmt.Number(job.Summary.Stats.Inaccessible));
        Kv(sb, "Duplicados evitados", Fmt.Number(job.Summary.Stats.Duplicates));
        Kv(sb, "Volume transferido", Fmt.Bytes(job.DoneBytes));
        Kv(sb, "Volume total do backup", Fmt.Bytes(job.DoneBytes + job.UnchangedBytes));
        Kv(sb, "Tempo total", Fmt.DurationLong(elapsed));
        if (elapsed.TotalSeconds > 1) Kv(sb, "Velocidade média", Fmt.Speed(job.TransferredBytes > 0 ? job.TransferredBytes / elapsed.TotalSeconds : job.DoneBytes / elapsed.TotalSeconds));
        if (job.Summary.ShadowCopyFiles > 0) Kv(sb, "Arquivos lidos de cópia de sombra (estavam em uso)", Fmt.Number(job.Summary.ShadowCopyFiles));
        Kv(sb, "Verificação", "Quantidade, tamanho e SHA-256 de cada arquivo" + (mgr.Settings.VerifyReread ? " (com releitura do disco do servidor)" : ""));
        Kv(sb, "Resultado", Badge(job.Status), raw: true);
        Kv(sb, "Pasta do backup", $"<span class='path'>{H(folder)}</span>", raw: true);
        sb.Append("</table>\n");
        foreach (var n in job.Summary.Notes) sb.Append("<div class='note'>").Append(H(n)).Append("</div>\n");

        sb.Append("<h2>Equipamento</h2><table class='kv'>\n");
        Kv(sb, "Fabricante / modelo", $"{m.Info.Manufacturer} {m.Info.Model}".Trim());
        Kv(sb, "Número de série", m.Info.SerialNumber);
        Kv(sb, "Sistema operacional", $"{m.Info.OsName} ({m.Info.OsVersion})");
        Kv(sb, "Usuário conectado", m.Info.CurrentUser);
        Kv(sb, "Endereço IP", m.Ip);
        foreach (var d in m.Info.Disks) Kv(sb, $"Disco {d.Name}", $"{d.Label} {d.Format} — {Fmt.Bytes(d.UsedBytes)} usados de {Fmt.Bytes(d.TotalBytes)}".Trim());
        if (!string.IsNullOrWhiteSpace(m.Identity.Notes)) Kv(sb, "Observações", m.Identity.Notes);
        sb.Append("</table>\n");

        if (job.Summary.Categories.Count > 0)
        {
            sb.Append("<h2>Arquivos por tipo</h2><table><tr><th>Tipo</th><th class='num'>Arquivos</th><th class='num'>Tamanho</th></tr>\n");
            foreach (var kv in job.Summary.Categories.OrderByDescending(k => k.Value[1]))
                sb.Append("<tr><td>").Append(H(kv.Key)).Append("</td><td class='num'>").Append(Fmt.Number(kv.Value[0])).Append("</td><td class='num'>").Append(Fmt.Bytes(kv.Value[1])).Append("</td></tr>\n");
            sb.Append("</table>\n");
        }

        if (job.Summary.UserFolders.Count > 0)
        {
            sb.Append("<h2>Usuários</h2><table><tr><th>Pasta no backup</th><th>Perfil original</th></tr>\n");
            foreach (var kv in job.Summary.UserFolders)
                sb.Append("<tr><td>").Append(H(kv.Key)).Append("</td><td class='path'>").Append(H(kv.Value)).Append("</td></tr>\n");
            sb.Append("</table>\n");
        }

        var browserIssues = issues.Where(i => i.Kind == IssueKind.BrowserOpen).ToList();
        if (job.Plan.Browsers)
        {
            sb.Append("<h2>Navegadores</h2>");
            sb.Append("<div class='note'>Favoritos, configurações e a lista de extensões foram salvos em <b>&lt;usuário&gt;\\Navegadores</b>, com um arquivo ")
              .Append("<i>Favoritos para importar.html</i> por perfil. <b>Senhas</b> não podem ser copiadas como arquivos: siga o arquivo ")
              .Append("<i>LEIA-ME - Senhas e migração.txt</i> (exportação/sincronização oficial do navegador, com o usuário responsável).</div>\n");
            foreach (var bi in browserIssues) sb.Append("<div class='note warn'>").Append(H(bi.Message)).Append("</div>\n");
        }

        var failed = db.IterateFiles(job.Id, FileStatus.Failed).ToList();
        if (failed.Count > 0)
        {
            sb.Append($"<h2>Arquivos com erro ({Fmt.Number(failed.Count)})</h2>");
            sb.Append("<div class='note'>Use <b>Repetir arquivos com erro</b> no servidor após resolver a causa (ex.: fechar o programa que está usando o arquivo).</div>");
            sb.Append("<table><tr><th>Arquivo (origem)</th><th>Tipo</th><th>Erro</th><th class='num'>Tamanho</th></tr>\n");
            foreach (var f in failed.Take(MaxHtmlRows))
                sb.Append("<tr><td class='path'>").Append(H(f.Src)).Append("</td><td>").Append(H(f.Kind.HasValue ? StatusText.Of(f.Kind.Value) : "Erro"))
                  .Append("</td><td>").Append(H(f.Error)).Append("</td><td class='num'>").Append(Fmt.Bytes(f.Size)).Append("</td></tr>\n");
            if (failed.Count > MaxHtmlRows) sb.Append($"<tr><td colspan='4'>… e mais {failed.Count - MaxHtmlRows} (veja o arquivo CSV)</td></tr>");
            sb.Append("</table>\n");
        }

        var cloud = issues.Where(i => i.Kind == IssueKind.CloudOnly).ToList();
        if (cloud.Count > 0)
        {
            sb.Append($"<h2>OneDrive — arquivos somente na nuvem ({Fmt.Number(cloud.Count)})</h2>");
            sb.Append("<div class='note'>Estes arquivos não estão baixados no notebook e por isso não foram copiados. Eles continuam disponíveis na conta OneDrive do usuário ")
              .Append("(basta entrar com a mesma conta no notebook novo). Para incluí-los no backup, marque \"Sempre manter neste dispositivo\" e repita o backup.</div>");
            AppendIssueTable(sb, cloud, showSize: true);
        }

        var denied = issues.Where(i => i.Kind is IssueKind.AccessDenied or IssueKind.Error).ToList();
        if (denied.Count > 0)
        {
            sb.Append($"<h2>Pastas/arquivos inacessíveis ou ignorados por erro ({Fmt.Number(denied.Count)})</h2>");
            AppendIssueTable(sb, denied, showSize: false);
        }

        var skipped = db.IterateFiles(job.Id, FileStatus.Skipped, MaxHtmlRows).ToList();
        if (skipped.Count > 0)
        {
            sb.Append("<h2>Arquivos ignorados</h2><table><tr><th>Arquivo</th><th>Motivo</th></tr>");
            foreach (var f in skipped) sb.Append("<tr><td class='path'>").Append(H(f.Src)).Append("</td><td>").Append(H(f.Error)).Append("</td></tr>");
            sb.Append("</table>");
        }

        sb.Append("<h2>Exclusões aplicadas</h2><div class='note'>Por padrão são ignorados: Windows, Arquivos de Programas, ProgramData, arquivos temporários, caches, ")
          .Append("Lixeira, arquivos de paginação/hibernação, AppData (exceto dados dos navegadores) e pastas de programas instalados fora de \"Arquivos de Programas\". ")
          .Append("Os arquivos originais do notebook nunca são apagados.</div>");

        var log = job.GetLog();
        if (log.Count > 0)
        {
            sb.Append("<h2>Histórico da operação</h2><table><tr><th>Horário</th><th>Evento</th></tr>");
            foreach (var e in log) sb.Append("<tr><td>").Append(H(Fmt.DateTime(e.Time))).Append("</td><td>").Append(H(e.Message)).Append("</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("<footer>Backup Escola — relatório gerado automaticamente. Lista completa de arquivos em ").Append(H(FolderNames.ReportCsv)).Append(".</footer></body></html>");
        File.WriteAllText(htmlPath, sb.ToString(), new UTF8Encoding(false));

        using (var w = new StreamWriter(csvPath, false, new UTF8Encoding(true)))
        {
            w.WriteLine("Situação;Caminho no backup;Origem no notebook;Tamanho (bytes);Modificado em;SHA-256;Tentativas;Erro");
            foreach (var f in db.IterateFiles(job.Id))
            {
                string mod = f.MTime > 0 ? Fmt.DateTime(new DateTime(f.MTime, DateTimeKind.Utc)) : "";
                w.WriteLine(string.Join(';', Csv(StatusText.Of(f.Status)), Csv(f.Rel), Csv(f.Src), f.Size, Csv(mod), Csv(f.Sha), f.Attempts, Csv(f.Error)));
            }
            foreach (var i in issues.Where(i => i.Kind is IssueKind.CloudOnly or IssueKind.AccessDenied or IssueKind.Error))
                w.WriteLine(string.Join(';', Csv(i.Kind == IssueKind.CloudOnly ? "Somente na nuvem" : "Inacessível"), "", Csv(i.Path), i.Size, "", "", 0, Csv(i.Message)));
        }
        return htmlPath;
    }

    private static void AppendIssueTable(StringBuilder sb, List<ScanIssue> list, bool showSize)
    {
        sb.Append("<table><tr><th>Caminho</th><th>Detalhe</th>").Append(showSize ? "<th class='num'>Tamanho</th>" : "").Append("</tr>\n");
        foreach (var i in list.Take(MaxHtmlRows))
        {
            sb.Append("<tr><td class='path'>").Append(H(i.Path)).Append("</td><td>").Append(H(i.Message)).Append("</td>");
            if (showSize) sb.Append("<td class='num'>").Append(Fmt.Bytes(i.Size)).Append("</td>");
            sb.Append("</tr>\n");
        }
        if (list.Count > MaxHtmlRows) sb.Append($"<tr><td colspan='3'>… e mais {list.Count - MaxHtmlRows} (veja o arquivo CSV)</td></tr>");
        sb.Append("</table>\n");
    }

    public static string WriteRestoreReport(JobManager mgr, RestoreJob job)
    {
        var db = mgr.Db;
        job.RecountFromDb();
        var m = job.Machine;
        string folder = job.Request.SourceFolder;
        string stamp = Fmt.FolderDate(job.Row.Created);
        string baseName = $"Relatório de restauração - {PathUtil.SanitizeName(m.ComputerName)} - {stamp}";
        string htmlPath = Path.Combine(folder, baseName + ".html");
        string csvPath = Path.Combine(folder, baseName + ".csv");
        try
        {
            Directory.CreateDirectory(folder);
            using (File.Open(htmlPath, FileMode.OpenOrCreate, FileAccess.Write)) { }
        }
        catch
        {
            // pasta do backup somente leitura: grava na raiz do destino
            string alt = Path.Combine(mgr.Settings.DestinationRoot, "_Relatórios de restauração");
            Directory.CreateDirectory(alt);
            htmlPath = Path.Combine(alt, baseName + ".html");
            csvPath = Path.Combine(alt, baseName + ".csv");
        }

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang='pt-BR'><head><meta charset='utf-8'><title>").Append(H(baseName)).Append("</title>").Append(Css).Append("</head><body>\n");
        sb.Append("<h1>Relatório de restauração</h1><div class='sub'>").Append(H(m.DisplayName)).Append(" — gerado em ").Append(H(Fmt.DateTime(DateTime.Now))).Append("</div>\n");
        sb.Append("<h2>Resumo</h2><table class='kv'>\n");
        Kv(sb, "Notebook de destino", m.ComputerName);
        Kv(sb, "Responsável", m.Identity.Responsible);
        Kv(sb, "Backup de origem", folder);
        foreach (var kv in job.Request.Options.UserMap) Kv(sb, $"Usuário \"{kv.Key}\"", string.IsNullOrEmpty(kv.Value) ? "não restaurado" : "→ " + kv.Value);
        Kv(sb, "Arquivos selecionados", Fmt.Number(job.TotalFiles));
        Kv(sb, "Arquivos restaurados", Fmt.Number(job.DoneFiles));
        Kv(sb, "Arquivos ignorados (já existiam/política de conflito)", Fmt.Number(job.SkippedFiles));
        Kv(sb, "Arquivos com erro", $"<span class='{(job.FailedFiles > 0 ? "err" : "ok")}'>{Fmt.Number(job.FailedFiles)}</span>", raw: true);
        Kv(sb, "Volume restaurado", Fmt.Bytes(job.DoneBytes));
        Kv(sb, "Tempo total", Fmt.DurationLong(job.Elapsed));
        Kv(sb, "Verificação", "SHA-256 de cada arquivo conferido no notebook");
        Kv(sb, "Resultado", Badge(job.Status), raw: true);
        sb.Append("</table>\n");
        foreach (var n in job.Summary.Notes) sb.Append("<div class='note'>").Append(H(n)).Append("</div>\n");

        var failed = db.IterateFiles(job.Id, FileStatus.Failed).ToList();
        if (failed.Count > 0)
        {
            sb.Append($"<h2>Arquivos com erro ({Fmt.Number(failed.Count)})</h2><table><tr><th>Arquivo</th><th>Destino</th><th>Erro</th></tr>");
            foreach (var f in failed.Take(MaxHtmlRows))
                sb.Append("<tr><td class='path'>").Append(H(f.Rel)).Append("</td><td class='path'>").Append(H(f.Target)).Append("</td><td>").Append(H(f.Error)).Append("</td></tr>");
            sb.Append("</table>");
        }
        var skipped = db.IterateFiles(job.Id, FileStatus.Skipped, MaxHtmlRows).ToList();
        if (skipped.Count > 0)
        {
            sb.Append("<h2>Arquivos ignorados</h2><table><tr><th>Arquivo</th><th>Destino</th><th>Motivo</th></tr>");
            foreach (var f in skipped)
                sb.Append("<tr><td class='path'>").Append(H(f.Rel)).Append("</td><td class='path'>").Append(H(f.Target)).Append("</td><td>").Append(H(f.Error)).Append("</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("<footer>Backup Escola — lista completa em ").Append(H(Path.GetFileName(csvPath))).Append(".</footer></body></html>");
        File.WriteAllText(htmlPath, sb.ToString(), new UTF8Encoding(false));

        using (var w = new StreamWriter(csvPath, false, new UTF8Encoding(true)))
        {
            w.WriteLine("Situação;Caminho no backup;Destino no notebook;Tamanho (bytes);SHA-256;Erro/Motivo");
            foreach (var f in db.IterateFiles(job.Id))
                w.WriteLine(string.Join(';', Csv(StatusText.Of(f.Status)), Csv(f.Rel), Csv(f.Target), f.Size, Csv(f.Sha), Csv(f.Error)));
        }
        return htmlPath;
    }

    public static string WriteGeneralReport(JobManager mgr)
    {
        string root = mgr.Settings.DestinationRoot;
        Directory.CreateDirectory(root);
        string htmlPath = Path.Combine(root, "Relatório Geral.html");
        string csvPath = Path.Combine(root, "Relatório Geral.csv");
        var machines = mgr.Machines.OrderBy(m => m.Identity.Responsible).ThenBy(m => m.ComputerName).ToList();

        var rows = new List<(MachineState M, JobRow? Job, List<StatusCount> Counts)>();
        foreach (var m in machines)
        {
            var job = mgr.Db.GetJobs(JobType.Backup, m.MachineId).FirstOrDefault(j => !j.ScanOnly);
            rows.Add((m, job, job != null ? mgr.Db.GetStatusCounts(job.JobId) : new List<StatusCount>()));
        }

        long C(List<StatusCount> c, params FileStatus[] s) => c.Where(x => s.Contains(x.Status)).Sum(x => x.Count);
        long B(List<StatusCount> c, params FileStatus[] s) => c.Where(x => s.Contains(x.Status)).Sum(x => x.Bytes);

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang='pt-BR'><head><meta charset='utf-8'><title>Relatório geral de backups</title>").Append(Css).Append("</head><body>\n");
        sb.Append("<h1>Relatório geral de backups</h1><div class='sub'>Gerado em ").Append(H(Fmt.DateTime(DateTime.Now))).Append(" — destino ").Append(H(root)).Append("</div>\n");
        int ok = rows.Count(r => r.Job?.Status == JobStatus.Completed);
        int warn = rows.Count(r => r.Job?.Status is JobStatus.CompletedWithIssues or JobStatus.Failed);
        int none = rows.Count(r => r.Job == null);
        sb.Append("<table class='kv'>");
        Kv(sb, "Computadores", rows.Count.ToString());
        Kv(sb, "Backups concluídos", $"<span class='ok'>{ok}</span>", raw: true);
        Kv(sb, "Concluídos com pendências / falhas", $"<span class='warn'>{warn}</span>", raw: true);
        Kv(sb, "Sem backup", none.ToString());
        Kv(sb, "Volume total", Fmt.Bytes(rows.Sum(r => B(r.Counts, FileStatus.Done, FileStatus.Unchanged))));
        sb.Append("</table>\n<h2>Computadores</h2>\n");
        sb.Append("<table><tr><th>Responsável</th><th>Computador</th><th>Patrimônio</th><th>Setor</th><th>Data</th><th>Modo</th><th class='num'>Encontrados</th><th class='num'>Transferidos</th><th class='num'>Com erro</th><th class='num'>Volume</th><th>Resultado</th><th>Pasta</th></tr>\n");
        foreach (var (m, job, counts) in rows)
        {
            sb.Append("<tr><td>").Append(H(m.Identity.Responsible)).Append("</td><td>").Append(H(m.ComputerName)).Append("</td><td>").Append(H(m.Identity.Patrimony))
              .Append("</td><td>").Append(H(m.Identity.Sector)).Append("</td>");
            if (job == null)
            {
                sb.Append("<td colspan='7'>Nenhum backup realizado</td><td></td></tr>\n");
                continue;
            }
            sb.Append("<td>").Append(H(Fmt.DateTime(job.Created))).Append("</td><td>").Append(H(StatusText.Of(job.Mode))).Append("</td>")
              .Append("<td class='num'>").Append(Fmt.Number(counts.Sum(c => c.Count))).Append("</td>")
              .Append("<td class='num'>").Append(Fmt.Number(C(counts, FileStatus.Done, FileStatus.Unchanged))).Append("</td>")
              .Append("<td class='num'>").Append(Fmt.Number(C(counts, FileStatus.Failed))).Append("</td>")
              .Append("<td class='num'>").Append(Fmt.Bytes(B(counts, FileStatus.Done, FileStatus.Unchanged))).Append("</td>")
              .Append("<td>").Append(Badge(job.Status)).Append("</td><td class='path'>");
            if (!string.IsNullOrEmpty(job.DestFolder))
            {
                string rel = Path.GetRelativePath(root, job.DestFolder);
                string link = string.Join('/', rel.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString)) + "/" + Uri.EscapeDataString(FolderNames.ReportHtml);
                sb.Append("<a href='").Append(H(link)).Append("'>").Append(H(rel)).Append("</a>");
            }
            sb.Append("</td></tr>\n");
        }
        sb.Append("</table><footer>Backup Escola</footer></body></html>");
        File.WriteAllText(htmlPath, sb.ToString(), new UTF8Encoding(false));

        using (var w = new StreamWriter(csvPath, false, new UTF8Encoding(true)))
        {
            w.WriteLine("Responsável;Computador;Patrimônio;Setor;Número de série;Modelo;Data;Modo;Encontrados;Transferidos;Inalterados;Com erro;Volume (bytes);Resultado;Pasta");
            foreach (var (m, job, counts) in rows)
            {
                w.WriteLine(string.Join(';',
                    Csv(m.Identity.Responsible), Csv(m.ComputerName), Csv(m.Identity.Patrimony), Csv(m.Identity.Sector), Csv(m.Info.SerialNumber),
                    Csv($"{m.Info.Manufacturer} {m.Info.Model}".Trim()),
                    Csv(job != null ? Fmt.DateTime(job.Created) : ""), Csv(job != null ? StatusText.Of(job.Mode) : ""),
                    counts.Sum(c => c.Count), C(counts, FileStatus.Done), C(counts, FileStatus.Unchanged), C(counts, FileStatus.Failed),
                    B(counts, FileStatus.Done, FileStatus.Unchanged), Csv(job != null ? StatusText.Of(job.Status) : "Sem backup"), Csv(job?.DestFolder)));
            }
        }
        return htmlPath;
    }
}
