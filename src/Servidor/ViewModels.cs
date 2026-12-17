using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Util;

namespace BackupEscola.Servidor;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Linha da tabela de computadores.</summary>
public sealed class MachineRowVM : Observable
{
    private bool _isChecked;
    private string _computer = "";
    private string _responsible = "";
    private string _user = "";
    private string _ip = "";
    private string _patrimony = "";
    private string _sector = "";
    private string _size = "—";
    private double _percent;
    private string _percentText = "—";
    private bool _indeterminate;
    private string _speed = "—";
    private string _eta = "—";
    private string _status = "";
    private Brush _statusBack = Brushes.LightGray;
    private Brush _statusFore = Brushes.Black;
    private string _priority = "Normal";
    private bool _connected;
    private string _subtitle = "";
    private string _idLine = "";
    private string _progressDetail = "";
    private string _priorityBadge = "";
    private StatusKind _kind;

    public MachineRowVM(string id) => MachineId = id;

    public string MachineId { get; }
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
    public string Computer { get => _computer; private set => Set(ref _computer, value); }
    public string Responsible { get => _responsible; private set => Set(ref _responsible, value); }
    public string User { get => _user; private set => Set(ref _user, value); }
    public string Ip { get => _ip; private set => Set(ref _ip, value); }
    public string Patrimony { get => _patrimony; private set => Set(ref _patrimony, value); }
    public string Sector { get => _sector; private set => Set(ref _sector, value); }
    public string Size { get => _size; private set => Set(ref _size, value); }
    public double Percent { get => _percent; private set => Set(ref _percent, value); }
    public string PercentText { get => _percentText; private set => Set(ref _percentText, value); }
    public bool Indeterminate { get => _indeterminate; private set => Set(ref _indeterminate, value); }
    public string Speed { get => _speed; private set => Set(ref _speed, value); }
    public string Eta { get => _eta; private set => Set(ref _eta, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public Brush StatusBack { get => _statusBack; private set => Set(ref _statusBack, value); }
    public Brush StatusFore { get => _statusFore; private set => Set(ref _statusFore, value); }
    public string Priority { get => _priority; private set => Set(ref _priority, value); }
    public bool Connected { get => _connected; private set => Set(ref _connected, value); }
    public FontWeight ComputerWeight => FontWeights.SemiBold;
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }
    public string IdLine { get => _idLine; private set => Set(ref _idLine, value); }
    public string ProgressDetail { get => _progressDetail; private set => Set(ref _progressDetail, value); }
    public string PriorityBadge { get => _priorityBadge; private set => Set(ref _priorityBadge, value); }
    public StatusKind Kind { get => _kind; private set => Set(ref _kind, value); }

    public void Update(MachineRow r)
    {
        Computer = r.ComputerName;
        Responsible = r.Responsible;
        User = r.User;
        Ip = r.Ip;
        Patrimony = r.Patrimony;
        Sector = r.Sector;
        Size = r.TotalBytes >= 0 ? Fmt.Bytes(r.TotalBytes) : "—";
        Indeterminate = r.Percent < 0 && r.Kind == StatusKind.Active;
        Percent = Math.Max(0, r.Percent);
        PercentText = r.Percent >= 0 ? Fmt.Percent(Math.Floor(r.Percent)) : "—";
        Speed = r.Speed > 0 ? Fmt.Speed(r.Speed) : "—";
        Eta = r.Eta.HasValue ? Fmt.Duration(r.Eta.Value) : "—";
        Status = r.StatusText;
        var (back, fore) = Colors(r.Kind);
        if (!ReferenceEquals(StatusBack, back)) StatusBack = back;
        if (!ReferenceEquals(StatusFore, fore)) StatusFore = fore;
        Priority = r.Priority > 0 ? "Alta" : r.Priority < 0 ? "Baixa" : "Normal";
        Connected = r.Connected;
        Kind = r.Kind;
        string user = r.User.Contains('\\') ? r.User[(r.User.LastIndexOf('\\') + 1)..] : r.User;
        Subtitle = string.Join("  ·  ", new[] { string.IsNullOrWhiteSpace(r.Responsible) ? "Sem responsável" : r.Responsible, user }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var ids = new[] { r.Patrimony, r.Sector }.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        IdLine = ids.Count > 0 ? string.Join("  ·  ", ids) : "—";
        if (r.Kind == StatusKind.Active)
            ProgressDetail = string.Join("  ·  ", new[] { r.Speed > 0 ? Fmt.Speed(r.Speed) : "", r.Eta.HasValue ? "resta " + Fmt.Duration(r.Eta.Value) : "" }.Where(x => x.Length > 0));
        else if (r.Kind == StatusKind.Queued)
            ProgressDetail = "aguardando vaga na fila";
        else
            ProgressDetail = "";
        PriorityBadge = r.Priority > 0 ? "PRIORIDADE ALTA" : r.Priority < 0 ? "PRIORIDADE BAIXA" : "";
    }

    private static readonly Dictionary<StatusKind, (Brush, Brush)> Palette = new()
    {
        [StatusKind.Neutral] = (B("#E2E8F0"), B("#334155")),
        [StatusKind.Connected] = (B("#E0F2FE"), B("#075985")),
        [StatusKind.Active] = (B("#DBEAFE"), B("#1D4ED8")),
        [StatusKind.Queued] = (B("#EDE9FE"), B("#5B21B6")),
        [StatusKind.Success] = (B("#DCFCE7"), B("#166534")),
        [StatusKind.Warning] = (B("#FEF3C7"), B("#92400E")),
        [StatusKind.Error] = (B("#FEE2E2"), B("#991B1B")),
        [StatusKind.Paused] = (B("#FFEDD5"), B("#9A3412")),
        [StatusKind.Offline] = (B("#F1F5F9"), B("#64748B")),
    };

    private static (Brush, Brush) Colors(StatusKind k) => Palette[k];

    private static Brush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

/// <summary>Nó de árvore de pastas com caixa de seleção e carregamento sob demanda.</summary>
public sealed class FolderNode : Observable
{
    private static readonly FolderNode Placeholder = new("Carregando...", "", null, null);
    private bool _isChecked;
    private bool _isExpanded;
    private bool _loaded;
    private readonly Func<FolderNode, Task<List<FolderNode>>>? _loader;

    public FolderNode(string name, string path, FolderNode? parent, Func<FolderNode, Task<List<FolderNode>>>? loader, string? tag = null, bool hasChildren = true)
    {
        Name = name;
        Path = path;
        Parent = parent;
        Tag = tag;
        _loader = loader;
        if (loader != null && hasChildren) Children.Add(Placeholder);
        else _loaded = true;
    }

    public string Name { get; }
    public string Path { get; }
    public string? Tag { get; }
    public FolderNode? Parent { get; }
    public ObservableCollection<FolderNode> Children { get; } = new();
    public bool IsPlaceholder => ReferenceEquals(this, Placeholder);
    public string Display => Tag == null ? Name : $"{Name}";
    public string Icon => Tag switch
    {
        "Usuário" => "👤",
        "Disco" => "💽",
        "Arquivo" => "📄",
        _ => "📁",
    };

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (!Set(ref _isChecked, value)) return;
            foreach (var c in Children)
                if (!c.IsPlaceholder) c.IsChecked = value;
        }
    }

    /// <summary>Define o estado sem propagar para os filhos.</summary>
    public void SetCheckedSilently(bool value) => Set(ref _isChecked, value, nameof(IsChecked));

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!Set(ref _isExpanded, value)) return;
            if (value && !_loaded) _ = LoadAsync();
        }
    }

    public async Task LoadAsync()
    {
        if (_loaded || _loader == null) return;
        _loaded = true;
        try
        {
            var kids = await _loader(this);
            Children.Clear();
            foreach (var k in kids)
            {
                if (!k.HasExplicitState) k.SetCheckedSilently(IsChecked);
                Children.Add(k);
            }
        }
        catch (Exception ex)
        {
            Children.Clear();
            Children.Add(new FolderNode("Erro: " + ex.Message, "", this, null, hasChildren: false));
        }
    }

    /// <summary>Estado definido pelo carregador (ex.: configuração salva), que não deve herdar o do pai.</summary>
    public bool HasExplicitState { get; set; }

    /// <summary>Indica se os filhos já foram carregados.</summary>
    public bool IsLoaded => _loaded;

    public IEnumerable<FolderNode> LoadedChildren => Children.Where(c => !c.IsPlaceholder && c.Path.Length > 0);
}

public static class Shell
{
    public static void Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Não foi possível abrir:\n" + path + "\n\n" + ex.Message, "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public static void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Não foi possível abrir a pasta:\n" + path + "\n\n" + ex.Message, "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Verifica (sem pedir administrador) se as regras do Backup Escola existem no Firewall do Windows.</summary>
    public static bool? FirewallRulesExist()
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", "advfirewall firewall show rule name=\"Backup Escola - Servidor TCP\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(10000)) return null;
            return p.ExitCode == 0;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Cria as regras do Firewall do Windows (pede elevação).</summary>
    public static bool ConfigureFirewall(int tcpPort, int udpPort, out string message)
    {
        string exe = Environment.ProcessPath ?? "Servidor.exe";
        string script =
            "netsh advfirewall firewall delete rule name=\"Backup Escola - Servidor TCP\" >nul 2>&1 & " +
            "netsh advfirewall firewall delete rule name=\"Backup Escola - Descoberta UDP\" >nul 2>&1 & " +
            "netsh advfirewall firewall delete rule name=\"Backup Escola - Servidor.exe\" >nul 2>&1 & " +
            $"netsh advfirewall firewall add rule name=\"Backup Escola - Servidor TCP\" dir=in action=allow protocol=TCP localport={tcpPort} profile=any & " +
            $"netsh advfirewall firewall add rule name=\"Backup Escola - Descoberta UDP\" dir=in action=allow protocol=UDP localport={udpPort} profile=any & " +
            $"netsh advfirewall firewall add rule name=\"Backup Escola - Servidor.exe\" dir=in action=allow program=\"{exe}\" enable=yes profile=any";
        try
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + script)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            p?.WaitForExit(20000);
            bool ok = p != null && p.ExitCode == 0;
            message = ok
                ? $"Regras criadas no Firewall do Windows: TCP {tcpPort}, UDP {udpPort} e o programa Servidor.exe (todas as redes)."
                : "O comando do firewall terminou com erro. Veja o manual para configurar manualmente.";
            return ok;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            message = "A configuração do firewall foi cancelada (é preciso confirmar como administrador).";
            return false;
        }
        catch (Exception ex)
        {
            message = "Falha ao configurar o firewall: " + ex.Message;
            return false;
        }
    }
}
