using System.Text.RegularExpressions;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;

namespace BackupEscola.ServerCore;

/// <summary>Estado em memória de um notebook conhecido pelo servidor.</summary>
public sealed class MachineState
{
    public MachineState(string machineId)
    {
        MachineId = machineId;
    }

    public string MachineId { get; }
    public MachineInfo Info { get; set; } = new();
    public MachineIdentity Identity { get; set; } = new();
    public BackupPlan? CustomPlan { get; set; }
    public ClientSession? Session { get; set; }
    public string Ip { get; set; } = "";
    public DateTime LastSeen { get; set; }
    public JobBase? CurrentJob { get; set; }
    public RateLimiter Limiter { get; } = new();
    public DateTime QueuedAt { get; set; } = DateTime.UtcNow;

    public bool Connected => Session != null && !Session.IsClosed;

    public string ComputerName => string.IsNullOrEmpty(Info.ComputerName) ? MachineId : Info.ComputerName;

    public string CurrentUserShort
    {
        get
        {
            string u = Info.CurrentUser ?? "";
            int i = u.LastIndexOf('\\');
            return i >= 0 ? u[(i + 1)..] : u;
        }
    }

    public string DisplayName => string.IsNullOrWhiteSpace(Identity.Responsible) ? ComputerName : $"{Identity.Responsible} - {ComputerName}";
}

public static class StorageNaming
{
    /// <summary>Nome da pasta do notebook conforme o padrão configurado.</summary>
    public static string MachineFolderName(string pattern, MachineState m, DateTime now)
    {
        if (!string.IsNullOrWhiteSpace(m.Identity.CustomFolder)) return PathUtil.SanitizeName(m.Identity.CustomFolder);
        if (string.IsNullOrWhiteSpace(pattern)) pattern = "{responsavel} - {computador}";
        string result = Regex.Replace(pattern, @"\{(\w+)\}", match => match.Groups[1].Value.ToLowerInvariant() switch
        {
            "responsavel" => m.Identity.Responsible,
            "computador" => m.ComputerName,
            "usuario" => m.CurrentUserShort,
            "patrimonio" => m.Identity.Patrimony,
            "serie" => m.Info.SerialNumber,
            "setor" => m.Identity.Sector,
            "data" => Fmt.FolderDate(now),
            _ => match.Value,
        } ?? "");
        // remove separadores que ficaram sobrando por campos vazios
        result = Regex.Replace(result, @"(\s*[-_–]\s*){2,}", " - ");
        result = Regex.Replace(result, @"\(\s*\)|\[\s*\]", "");
        result = result.Trim(' ', '-', '_', '–');
        if (result.Length == 0) result = m.ComputerName;
        return PathUtil.SanitizeName(result, m.ComputerName);
    }

    public static string CreateJobFolder(string root, string machineFolder, DateTime now)
    {
        string baseDir = Path.Combine(root, machineFolder);
        string name = Fmt.FolderDate(now);
        string path = Path.Combine(baseDir, name);
        for (int i = 2; Directory.Exists(path); i++) path = Path.Combine(baseDir, $"{name}_{i}");
        Directory.CreateDirectory(path);
        return path;
    }
}
