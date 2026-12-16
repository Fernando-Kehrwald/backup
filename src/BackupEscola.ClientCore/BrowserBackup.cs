using System.Net;
using System.Text;
using System.Text.Json;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;
using Microsoft.Data.Sqlite;

namespace BackupEscola.ClientCore;

/// <summary>
/// Backup de Chrome, Edge e Firefox: favoritos, histórico (opcional), configurações e lista de extensões.
/// Gera também um arquivo de favoritos em HTML (importável em qualquer navegador) e instruções para senhas.
/// </summary>
public static class BrowserBackup
{
    private static readonly string[] ChromiumFiles = ["Bookmarks", "Bookmarks.bak", "Preferences", "Custom Dictionary.txt"];
    private static readonly string[] ChromiumHistoryFiles = ["History", "Favicons", "Top Sites"];
    private static readonly string[] FirefoxFiles = ["prefs.js", "search.json.mozlz4", "handlers.json", "containers.json", "extensions.json", "xulstore.json"];
    private static readonly string[] FirefoxHistoryFiles = ["places.sqlite", "favicons.sqlite"];

    public static void Collect(IClientEnvironment env, UserProfileInfo user, string backupUser, bool history,
        List<(string Path, string Rel)> files, List<GeneratedFile> generated, List<ScanIssue> issues)
    {
        string local = env.GetLocalAppData(user);
        string roaming = env.GetRoamingAppData(user);
        string baseRel = $"{backupUser}/{FolderNames.Browsers}";
        var found = new List<string>();

        foreach (var (name, dir, process) in new[]
        {
            ("Chrome", Path.Combine(local, "Google", "Chrome", "User Data"), "chrome"),
            ("Edge", Path.Combine(local, "Microsoft", "Edge", "User Data"), "msedge"),
        })
        {
            if (!Directory.Exists(dir)) continue;
            bool running = env.IsProcessRunning(process);
            var profileNames = ReadChromiumProfileNames(Path.Combine(dir, "Local State"));
            foreach (var profDir in SafeDirs(dir))
            {
                string pn = Path.GetFileName(profDir);
                if (!(pn == "Default" || pn.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))) continue;
                if (!File.Exists(Path.Combine(profDir, "Preferences")) && !File.Exists(Path.Combine(profDir, "Bookmarks"))) continue;
                string display = profileNames.GetValueOrDefault(pn, pn);
                string rel = $"{baseRel}/{name}/{PathUtil.SanitizeName(pn)}";
                found.Add($"{name} — perfil \"{display}\" ({pn})");

                foreach (var f in ChromiumFiles.Concat(history ? ChromiumHistoryFiles : []))
                {
                    string p = Path.Combine(profDir, f);
                    if (File.Exists(p)) files.Add((p, $"{rel}/{f}"));
                }

                string bm = Path.Combine(profDir, "Bookmarks");
                if (File.Exists(bm))
                {
                    try
                    {
                        string html = ChromiumBookmarksToHtml(File.ReadAllText(bm, Encoding.UTF8), $"{name} - {display}");
                        generated.Add(new GeneratedFile { Rel = $"{rel}/Favoritos para importar.html", Content = html });
                    }
                    catch (Exception ex)
                    {
                        issues.Add(new ScanIssue { Kind = IssueKind.Error, Path = bm, Message = $"Favoritos do {name}: {ex.Message}" });
                    }
                }

                var exts = ListChromiumExtensions(Path.Combine(profDir, "Extensions"), name);
                generated.Add(new GeneratedFile { Rel = $"{rel}/Extensões instaladas.txt", Content = exts });
            }
            if (running)
            {
                issues.Add(new ScanIssue
                {
                    Kind = IssueKind.BrowserOpen,
                    Path = dir,
                    Message = $"{name} está aberto no notebook ({user.Name}). Os favoritos são copiados mesmo assim; " +
                              (history ? "para copiar o histórico, feche o navegador e use \"Repetir arquivos com erro\"." : "feche o navegador para garantir a cópia mais recente."),
                });
            }
        }

        string ffRoot = Path.Combine(roaming, "Mozilla", "Firefox", "Profiles");
        if (Directory.Exists(ffRoot))
        {
            bool running = env.IsProcessRunning("firefox");
            foreach (var profDir in SafeDirs(ffRoot))
            {
                string pn = Path.GetFileName(profDir);
                if (!File.Exists(Path.Combine(profDir, "prefs.js")) && !File.Exists(Path.Combine(profDir, "places.sqlite"))) continue;
                string rel = $"{baseRel}/Firefox/{PathUtil.SanitizeName(pn)}";
                found.Add($"Firefox — perfil {pn}");
                foreach (var f in FirefoxFiles.Concat(history ? FirefoxHistoryFiles : []))
                {
                    string p = Path.Combine(profDir, f);
                    if (File.Exists(p)) files.Add((p, $"{rel}/{f}"));
                }
                string bkDir = Path.Combine(profDir, "bookmarkbackups");
                if (Directory.Exists(bkDir))
                {
                    foreach (var f in SafeFiles(bkDir))
                        files.Add((f, $"{rel}/bookmarkbackups/{Path.GetFileName(f)}"));
                }

                string places = Path.Combine(profDir, "places.sqlite");
                if (File.Exists(places))
                {
                    try
                    {
                        string html = FirefoxBookmarksToHtml(places, $"Firefox - {pn}");
                        generated.Add(new GeneratedFile { Rel = $"{rel}/Favoritos para importar.html", Content = html });
                    }
                    catch (Exception ex)
                    {
                        issues.Add(new ScanIssue
                        {
                            Kind = running ? IssueKind.BrowserOpen : IssueKind.Error,
                            Path = places,
                            Message = running
                                ? $"Firefox aberto ({user.Name}): não foi possível exportar os favoritos em HTML. Feche o Firefox e analise novamente (a pasta bookmarkbackups foi copiada)."
                                : "Favoritos do Firefox: " + ex.Message,
                        });
                    }
                }
                generated.Add(new GeneratedFile { Rel = $"{rel}/Extensões instaladas.txt", Content = ListFirefoxExtensions(Path.Combine(profDir, "extensions.json")) });
            }
            if (running && history)
            {
                issues.Add(new ScanIssue
                {
                    Kind = IssueKind.BrowserOpen,
                    Path = ffRoot,
                    Message = $"Firefox está aberto ({user.Name}). Para copiar o histórico, feche o navegador e use \"Repetir arquivos com erro\".",
                });
            }
        }

        if (found.Count > 0)
            generated.Add(new GeneratedFile { Rel = $"{baseRel}/LEIA-ME - Senhas e migração.txt", Content = PasswordGuide(user.Name, found) });
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); } catch { return []; }
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try { return Directory.GetFiles(dir); } catch { return []; }
    }

    private static Dictionary<string, string> ReadChromiumProfileNames(string localState)
    {
        var d = new Dictionary<string, string>();
        try
        {
            if (!File.Exists(localState)) return d;
            using var fs = new FileStream(localState, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            if (doc.RootElement.TryGetProperty("profile", out var prof) && prof.TryGetProperty("info_cache", out var cache))
            {
                foreach (var p in cache.EnumerateObject())
                    if (p.Value.TryGetProperty("name", out var n)) d[p.Name] = n.GetString() ?? p.Name;
            }
        }
        catch
        {
        }
        return d;
    }

    public static string ChromiumBookmarksToHtml(string json, string title)
    {
        using var doc = JsonDocument.Parse(json);
        var sb = HtmlHeader(title);
        if (doc.RootElement.TryGetProperty("roots", out var roots))
        {
            foreach (var (key, label) in new[] { ("bookmark_bar", "Barra de favoritos"), ("other", "Outros favoritos"), ("synced", "Favoritos do celular") })
            {
                if (!roots.TryGetProperty(key, out var node)) continue;
                if (!node.TryGetProperty("children", out var ch) || ch.GetArrayLength() == 0) continue;
                sb.Append("    <DT><H3");
                if (key == "bookmark_bar") sb.Append(" PERSONAL_TOOLBAR_FOLDER=\"true\"");
                sb.Append('>').Append(WebUtility.HtmlEncode(label)).Append("</H3>\n    <DL><p>\n");
                WriteChromiumChildren(sb, ch, 2);
                sb.Append("    </DL><p>\n");
            }
        }
        sb.Append("</DL><p>\n");
        return sb.ToString();
    }

    private static void WriteChromiumChildren(StringBuilder sb, JsonElement children, int depth)
    {
        string ind = new(' ', depth * 4);
        foreach (var c in children.EnumerateArray())
        {
            string type = c.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            string name = c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            long added = 0;
            if (c.TryGetProperty("date_added", out var da) && long.TryParse(da.GetString(), out long webkit))
                added = Math.Max(0, webkit / 1_000_000 - 11644473600);
            if (type == "url")
            {
                string url = c.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                sb.Append(ind).Append("<DT><A HREF=\"").Append(WebUtility.HtmlEncode(url)).Append("\" ADD_DATE=\"").Append(added).Append("\">")
                  .Append(WebUtility.HtmlEncode(name)).Append("</A>\n");
            }
            else if (type == "folder")
            {
                sb.Append(ind).Append("<DT><H3 ADD_DATE=\"").Append(added).Append("\">").Append(WebUtility.HtmlEncode(name)).Append("</H3>\n");
                sb.Append(ind).Append("<DL><p>\n");
                if (c.TryGetProperty("children", out var ch)) WriteChromiumChildren(sb, ch, depth + 1);
                sb.Append(ind).Append("</DL><p>\n");
            }
        }
    }

    public static string FirefoxBookmarksToHtml(string placesPath, string title)
    {
        // Copia para um arquivo temporário (o Firefox pode manter o banco aberto).
        string tmp = Path.Combine(Path.GetTempPath(), "bkesc_places_" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            using (var src = new FileStream(placesPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = File.Create(tmp))
                src.CopyTo(dst);
            string wal = placesPath + "-wal";
            if (File.Exists(wal))
            {
                try
                {
                    using var src = new FileStream(wal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var dst = File.Create(tmp + "-wal");
                    src.CopyTo(dst);
                }
                catch
                {
                }
            }

            SqliteInit.Ensure();
            var items = new List<(long Id, long Parent, int Type, string Title, string? Url, long Added, int Pos)>();
            using (var conn = new SqliteConnection($"Data Source={tmp};Mode=ReadWrite;Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT b.id, b.parent, b.type, IFNULL(b.title,''), p.url, IFNULL(b.dateAdded,0), b.position FROM moz_bookmarks b LEFT JOIN moz_places p ON p.id = b.fk";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    items.Add((r.GetInt64(0), r.GetInt64(1), r.GetInt32(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5), r.GetInt32(6)));
            }

            var byParent = items.GroupBy(i => i.Parent).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Pos).ToList());
            var sb = HtmlHeader(title);
            void Write(long parent, int depth)
            {
                if (!byParent.TryGetValue(parent, out var children)) return;
                string ind = new(' ', depth * 4);
                foreach (var c in children)
                {
                    if (c.Type == 1 && c.Url != null && !c.Url.StartsWith("place:"))
                    {
                        sb.Append(ind).Append("<DT><A HREF=\"").Append(WebUtility.HtmlEncode(c.Url)).Append("\" ADD_DATE=\"").Append(c.Added / 1_000_000).Append("\">")
                          .Append(WebUtility.HtmlEncode(c.Title)).Append("</A>\n");
                    }
                    else if (c.Type == 2)
                    {
                        string name = c.Title switch
                        {
                            "menu" => "Menu de favoritos",
                            "toolbar" => "Barra de favoritos",
                            "unfiled" => "Outros favoritos",
                            "mobile" => "Favoritos do celular",
                            _ => c.Title,
                        };
                        if (c.Title == "tags" && parent == 1) continue;
                        sb.Append(ind).Append("<DT><H3>").Append(WebUtility.HtmlEncode(name)).Append("</H3>\n").Append(ind).Append("<DL><p>\n");
                        Write(c.Id, depth + 1);
                        sb.Append(ind).Append("</DL><p>\n");
                    }
                }
            }
            Write(1, 1);
            sb.Append("</DL><p>\n");
            return sb.ToString();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { tmp, tmp + "-wal", tmp + "-shm" })
            {
                try { File.Delete(f); } catch { }
            }
        }
    }

    private static StringBuilder HtmlHeader(string title)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE NETSCAPE-Bookmark-file-1>\n<!-- Gerado pelo Backup Escola. Importe em: Configurações > Favoritos > Importar (arquivo HTML). -->\n");
        sb.Append("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">\n");
        sb.Append("<TITLE>").Append(WebUtility.HtmlEncode(title)).Append("</TITLE>\n<H1>").Append(WebUtility.HtmlEncode(title)).Append("</H1>\n<DL><p>\n");
        return sb;
    }

    private static string ListChromiumExtensions(string extDir, string browser)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Extensões instaladas no {browser}");
        sb.AppendLine("Reinstale pela loja oficial após a migração (ou ative a sincronização da conta).");
        sb.AppendLine();
        if (!Directory.Exists(extDir))
        {
            sb.AppendLine("(nenhuma extensão encontrada)");
            return sb.ToString();
        }
        foreach (var idDir in SafeDirs(extDir))
        {
            string id = Path.GetFileName(idDir);
            string? verDir = SafeDirs(idDir).OrderByDescending(x => x).FirstOrDefault();
            if (verDir == null) continue;
            string name = id;
            try
            {
                string manifest = Path.Combine(verDir, "manifest.json");
                using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
                name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? id : id;
                if (name.StartsWith("__MSG_") && name.EndsWith("__"))
                {
                    string key = name[6..^2];
                    string defLocale = doc.RootElement.TryGetProperty("default_locale", out var dl) ? dl.GetString() ?? "en" : "en";
                    foreach (var loc in new[] { "pt_BR", "pt_PT", defLocale, "en" })
                    {
                        string msgFile = Path.Combine(verDir, "_locales", loc, "messages.json");
                        if (!File.Exists(msgFile)) continue;
                        using var md = JsonDocument.Parse(File.ReadAllText(msgFile));
                        var match = md.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
                        if (match.Value.ValueKind == JsonValueKind.Object && match.Value.TryGetProperty("message", out var m))
                        {
                            name = m.GetString() ?? name;
                            break;
                        }
                    }
                }
            }
            catch
            {
            }
            string store = browser == "Edge"
                ? $"https://microsoftedge.microsoft.com/addons/detail/{id}"
                : $"https://chromewebstore.google.com/detail/{id}";
            sb.AppendLine($"- {name}  [{id}]  {store}");
        }
        return sb.ToString();
    }

    private static string ListFirefoxExtensions(string extensionsJson)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Extensões instaladas no Firefox");
        sb.AppendLine("Reinstale em https://addons.mozilla.org após a migração (ou ative a sincronização da conta Firefox).");
        sb.AppendLine();
        try
        {
            if (!File.Exists(extensionsJson))
            {
                sb.AppendLine("(nenhuma extensão encontrada)");
                return sb.ToString();
            }
            using var fs = new FileStream(extensionsJson, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            if (doc.RootElement.TryGetProperty("addons", out var addons))
            {
                foreach (var a in addons.EnumerateArray())
                {
                    string type = a.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    string location = a.TryGetProperty("location", out var l) ? l.GetString() ?? "" : "";
                    if (type != "extension" || location != "app-profile") continue;
                    string id = a.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                    string name = a.TryGetProperty("defaultLocale", out var dl) && dl.TryGetProperty("name", out var n) ? n.GetString() ?? id : id;
                    sb.AppendLine($"- {name}  [{id}]");
                }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("Não foi possível ler a lista: " + ex.Message);
        }
        return sb.ToString();
    }

    public static string PasswordGuide(string user, List<string> found)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"MIGRAÇÃO DOS NAVEGADORES — usuário {user}");
        sb.AppendLine(new string('=', 60));
        sb.AppendLine();
        sb.AppendLine("Perfis encontrados:");
        foreach (var f in found) sb.AppendLine("  • " + f);
        sb.AppendLine();
        sb.AppendLine("FAVORITOS");
        sb.AppendLine("  Cada perfil tem o arquivo \"Favoritos para importar.html\". No notebook novo:");
        sb.AppendLine("  • Chrome:  Menu ⋮ > Favoritos e listas > Importar favoritos e configurações > Arquivo HTML de favoritos.");
        sb.AppendLine("  • Edge:    Configurações > Perfis > Importar dados do navegador > Arquivo HTML de favoritos.");
        sb.AppendLine("  • Firefox: Favoritos > Gerenciar favoritos > Importar e backup > Importar favoritos de HTML.");
        sb.AppendLine("  (Na restauração, o Backup Escola tenta aplicar os favoritos do Chrome/Edge automaticamente se o navegador estiver fechado.)");
        sb.AppendLine();
        sb.AppendLine("SENHAS SALVAS (requer participação do usuário responsável)");
        sb.AppendLine("  As senhas são criptografadas pelo Windows e NÃO podem ser copiadas como arquivos.");
        sb.AppendLine("  Opção recomendada: entrar com a conta Google/Microsoft/Firefox no navegador e ativar a SINCRONIZAÇÃO,");
        sb.AppendLine("  no notebook antigo e no novo.");
        sb.AppendLine("  Opção sem sincronização (o arquivo CSV gerado contém as senhas em texto aberto — apague após importar):");
        sb.AppendLine("  • Chrome:  Gerenciador de senhas (chrome://password-manager/settings) > Exportar senhas / Importar senhas.");
        sb.AppendLine("  • Edge:    Configurações > Perfis > Senhas (edge://wallet/passwords) > ⋯ > Exportar senhas / Importar.");
        sb.AppendLine("  • Firefox: about:logins > ⋯ > Exportar senhas / Importar de um arquivo.");
        sb.AppendLine();
        sb.AppendLine("EXTENSÕES");
        sb.AppendLine("  Veja \"Extensões instaladas.txt\" em cada perfil e reinstale pela loja oficial (ou use a sincronização).");
        sb.AppendLine();
        sb.AppendLine("HISTÓRICO");
        sb.AppendLine("  Quando selecionado, os arquivos de histórico (History / places.sqlite) são copiados para preservação.");
        sb.AppendLine("  A importação do histórico deve ser feita pela sincronização da conta do navegador.");
        return sb.ToString();
    }
}

internal static class SqliteInit
{
    private static int _done;

    public static void Ensure()
    {
        if (Interlocked.Exchange(ref _done, 1) == 0) SQLitePCL.Batteries_V2.Init();
    }
}
