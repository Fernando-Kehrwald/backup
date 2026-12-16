using BackupEscola.Shared.Model;

namespace BackupEscola.ClientCore;

/// <summary>Abstração do sistema operacional (permite testar a lógica do cliente fora do Windows).</summary>
public interface IClientEnvironment
{
    MachineInfo CollectInfo();

    /// <summary>Perfis de usuário existentes, com as pastas conhecidas já resolvidas.</summary>
    List<UserProfileInfo> GetUsers(bool includePublic);

    List<DiskInfo> GetDisks();

    /// <summary>Raízes dos discos fixos (para a varredura complementar).</summary>
    List<string> GetFixedDriveRoots();

    /// <summary>Caminhos absolutos que nunca devem ser varridos na varredura complementar.</summary>
    List<string> GetSystemExcludedPaths();

    string GetLocalAppData(UserProfileInfo user);
    string GetRoamingAppData(UserProfileInfo user);

    bool IsProcessRunning(string processName);

    /// <summary>Tenta obter um caminho alternativo (cópia de sombra) para um arquivo bloqueado. Null se indisponível.</summary>
    string? GetShadowCopyPath(string originalPath);

    /// <summary>Libera cópias de sombra criadas.</summary>
    void ReleaseShadowCopies();

    /// <summary>Evita a suspensão do computador enquanto houver operação em andamento.</summary>
    void KeepAwake(bool busy);
}
