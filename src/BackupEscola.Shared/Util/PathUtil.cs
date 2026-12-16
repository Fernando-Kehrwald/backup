using System.Text;
using BackupEscola.Shared.Model;

namespace BackupEscola.Shared.Util;

public static class FolderNames
{
    public const string OtherFiles = "Outros Arquivos";
    public const string Browsers = "Navegadores";
    public const string PublicUser = "Público";
    public const string ReportHtml = "Relatório.html";
    public const string ReportCsv = "Relatório.csv";
    public const string InfoFile = "_info_backup.json";
    public const string RestoredBrowsers = "Navegadores (backup)";
    public const string RestoredOtherFiles = "Arquivos restaurados";

    private static readonly Dictionary<KnownFolder, string> Pt = new()
    {
        [KnownFolder.Desktop] = "Área de Trabalho",
        [KnownFolder.Documents] = "Documentos",
        [KnownFolder.Downloads] = "Downloads",
        [KnownFolder.Pictures] = "Imagens",
        [KnownFolder.Videos] = "Vídeos",
        [KnownFolder.Music] = "Músicas",
        [KnownFolder.Favorites] = "Favoritos",
        [KnownFolder.OneDrive] = "OneDrive",
    };

    public static string Get(KnownFolder kf) => Pt[kf];

    public static KnownFolder? FromBackupName(string name)
    {
        foreach (var kv in Pt)
            if (string.Equals(kv.Value, name, StringComparison.OrdinalIgnoreCase)) return kv.Key;
        return null;
    }

    public static bool IsReservedTopLevel(string name) =>
        name.Equals(OtherFiles, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(ReportHtml, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(ReportCsv, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(InfoFile, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Relatório de restauração", StringComparison.OrdinalIgnoreCase);
}

public static class PathUtil
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly char[] InvalidChars = "<>:\"/\\|?*".ToCharArray();

    /// <summary>Converte um nome qualquer em um nome de arquivo/pasta válido no Windows.</summary>
    public static string SanitizeName(string? name, string fallback = "Sem nome")
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c < 32 || Array.IndexOf(InvalidChars, c) >= 0) sb.Append('_');
            else sb.Append(c);
        }
        string s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s.Length == 0) return fallback;
        string stem = s.Split('.')[0];
        if (ReservedNames.Contains(stem)) s = "_" + s;
        if (s.Length > 120) s = s[..120].TrimEnd('.', ' ');
        return s;
    }

    /// <summary>Normaliza um caminho lógico (separador "/"), removendo "." e "..".</summary>
    public static string NormalizeLogical(string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var outParts = new List<string>(parts.Length);
        foreach (var p in parts)
        {
            if (p == "." || p == "..") continue;
            outParts.Add(SanitizeName(p, "_"));
        }
        return string.Join('/', outParts);
    }

    /// <summary>Combina raiz + caminho lógico garantindo que o resultado fique dentro da raiz.</summary>
    public static string SafeCombine(string root, string logical)
    {
        string norm = NormalizeLogical(logical);
        if (norm.Length == 0) throw new InvalidDataException("Caminho lógico vazio.");
        string full = Path.GetFullPath(Path.Combine(root, norm.Replace('/', Path.DirectorySeparatorChar)));
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Caminho fora da pasta de destino: " + logical);
        return full;
    }

    /// <summary>Caminho relativo lógico ("/") de <paramref name="path"/> dentro de <paramref name="root"/>, ou null.</summary>
    public static string? RelativeIfInside(string root, string path)
    {
        string r = NormalizeDir(root);
        string p = NormalizeDir(path);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (p.Equals(r, cmp)) return "";
        if (!p.StartsWith(r + Path.DirectorySeparatorChar, cmp)) return null;
        return p[(r.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
    }

    public static bool IsSameOrInside(string root, string path) => RelativeIfInside(root, path) != null;

    public static string NormalizeDir(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { full = path; }
        if (full.Length > 3 || (!OperatingSystem.IsWindows() && full.Length > 1))
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    /// <summary>"C:\pasta" → "Disco C"; caminho UNC → "Rede"; outros → "Raiz".</summary>
    public static string DriveLabel(string path)
    {
        if (path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0])) return "Disco " + char.ToUpperInvariant(path[0]);
        if (path.StartsWith(@"\\")) return "Rede";
        return "Raiz";
    }

    /// <summary>Caminho de "path" sem a raiz do volume, em formato lógico.</summary>
    public static string WithoutRoot(string path)
    {
        string root = Path.GetPathRoot(path) ?? "";
        return path[root.Length..].Replace('\\', '/').Trim('/');
    }

    /// <summary>Gera "nome (1).ext", "nome (2).ext"... até encontrar um nome livre.</summary>
    public static string UniqueName(string path)
    {
        // Um ".bkpart" existente não impede o nome: permite retomar uma restauração interrompida.
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path) ?? "";
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 1; i < 10000; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{name} ({Guid.NewGuid():N}){ext}");
    }

    /// <summary>Teste simples de curinga (* e ?), sem diferenciar maiúsculas.</summary>
    public static bool WildcardMatch(string text, string pattern)
    {
        int t = 0, p = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(text[t])))
            {
                t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
