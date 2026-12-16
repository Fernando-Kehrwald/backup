using System.Management;
using System.Runtime.Versioning;

namespace BackupEscola.ClientCore;

/// <summary>
/// Cria cópias de sombra (VSS) sob demanda para ler arquivos em uso (ex.: Outlook .pst aberto).
/// Requer execução como administrador. Todas as cópias criadas são removidas em ReleaseAll().
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ShadowCopyManager
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (string Id, string Device)?> _byVolume = new(StringComparer.OrdinalIgnoreCase);

    public string? GetShadowPath(string originalPath, Action<string>? log)
    {
        string? root = Path.GetPathRoot(originalPath);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return null;
        (string Id, string Device)? shadow;
        lock (_lock)
        {
            if (!_byVolume.TryGetValue(root, out shadow))
            {
                shadow = Create(root, log);
                _byVolume[root] = shadow; // guarda também a falha, para não tentar de novo a cada arquivo
            }
        }
        if (shadow == null) return null;
        return shadow.Value.Device.TrimEnd('\\') + "\\" + originalPath[root.Length..];
    }

    private static (string, string)? Create(string volume, Action<string>? log)
    {
        try
        {
            using var cls = new ManagementClass(@"\\.\root\cimv2", "Win32_ShadowCopy", null);
            using var inParams = cls.GetMethodParameters("Create");
            inParams["Volume"] = volume;
            inParams["Context"] = "ClientAccessible";
            using var outParams = cls.InvokeMethod("Create", inParams, null);
            uint ret = Convert.ToUInt32(outParams["ReturnValue"]);
            if (ret != 0)
            {
                log?.Invoke($"Cópia de sombra indisponível para {volume} (código {ret}).");
                return null;
            }
            string id = outParams["ShadowID"]?.ToString() ?? "";
            using var searcher = new ManagementObjectSearcher($"SELECT DeviceObject FROM Win32_ShadowCopy WHERE ID='{id}'");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    string device = mo["DeviceObject"]?.ToString() ?? "";
                    if (device.Length > 0)
                    {
                        log?.Invoke($"Cópia de sombra criada para {volume}.");
                        return (id, device);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"Cópia de sombra falhou para {volume}: {ex.Message}");
        }
        return null;
    }

    public void ReleaseAll(Action<string>? log)
    {
        List<string> ids;
        lock (_lock)
        {
            ids = _byVolume.Values.Where(v => v != null).Select(v => v!.Value.Id).ToList();
            _byVolume.Clear();
        }
        foreach (var id in ids)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT * FROM Win32_ShadowCopy WHERE ID='{id}'");
                foreach (ManagementObject mo in searcher.Get())
                {
                    using (mo) mo.Delete();
                }
                log?.Invoke("Cópia de sombra removida.");
            }
            catch (Exception ex)
            {
                log?.Invoke("Falha ao remover cópia de sombra: " + ex.Message);
            }
        }
    }
}
