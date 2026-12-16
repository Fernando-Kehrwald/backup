using System.Globalization;
using System.Text.Json;
using System.Windows;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.Servidor;

public partial class SettingsWindow : Window
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private readonly ServerSettings _s;

    public SettingsWindow(ServerSettings current)
    {
        InitializeComponent();
        _s = JsonSerializer.Deserialize<ServerSettings>(JsonSerializer.Serialize(current, Json.Options), Json.Options)!;
        foreach (var m in Enum.GetValues<BackupMode>())
            CmbMode.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = StatusText.Of(m), Tag = m });
        CmbMode.SelectedIndex = Array.IndexOf(Enum.GetValues<BackupMode>(), _s.DefaultMode);
        TxtServerName.Text = _s.ServerName;
        TxtPattern.Text = _s.FolderPattern;
        TxtConcurrent.Text = _s.MaxConcurrent.ToString();
        TxtAttempts.Text = _s.MaxAttempts.ToString();
        TxtMinFree.Text = _s.MinFreeSpaceGB.ToString(Pt);
        ChkAutoResume.IsChecked = _s.AutoResume;
        ChkVerify.IsChecked = _s.VerifyReread;
        ChkPublic.IsChecked = _s.IncludePublic;
        ChkBrowsers.IsChecked = _s.Browsers;
        ChkHistory.IsChecked = _s.BrowserHistory;
        ChkShadow.IsChecked = _s.UseShadowCopy;
        FillLists(_s.Extensions, _s.ExcludedDirNames, _s.ExcludedFilePatterns);
        TxtExtraExtensions.Text = string.Join(", ", _s.ExtraExtensions);
        TxtTcp.Text = _s.TcpPort.ToString();
        TxtUdp.Text = _s.DiscoveryPort.ToString();
        TxtGlobalLimit.Text = _s.GlobalLimitMBps.ToString(Pt);
        TxtMachineLimit.Text = _s.DefaultMachineLimitMBps.ToString(Pt);
        var ips = Discovery.GetLocalIPv4Addresses();
        TxtIps.Text = ips.Count > 0 ? string.Join("   ", ips) : "nenhum endereço de rede encontrado";
    }

    public ServerSettings Result => _s;

    private void FillLists(IEnumerable<string> ext, IEnumerable<string> dirs, IEnumerable<string> files)
    {
        TxtExtensions.Text = string.Join(", ", ext);
        TxtExcludedDirs.Text = string.Join(", ", dirs);
        TxtExcludedFiles.Text = string.Join(", ", files);
    }

    private static List<string> SplitList(string text, bool extensions) =>
        text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Select(x => extensions ? x.TrimStart('*').TrimStart('.').ToLowerInvariant() : x)
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void DefaultLists_Click(object sender, RoutedEventArgs e) =>
        FillLists(Defaults.AllExtensions(), Defaults.ExcludedDirNames(), Defaults.ExcludedFilePatterns());

    private void Firewall_Click(object sender, RoutedEventArgs e)
    {
        int.TryParse(TxtTcp.Text, out int tcp);
        int.TryParse(TxtUdp.Text, out int udp);
        if (tcp <= 0) tcp = _s.TcpPort;
        if (udp <= 0) udp = _s.DiscoveryPort;
        bool ok = Shell.ConfigureFirewall(tcp, udp, out string msg);
        MessageBox.Show(this, msg, "Firewall", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private bool ReadInt(string text, int min, int max, string field, out int value)
    {
        if (int.TryParse(text.Trim(), out value) && value >= min && value <= max) return true;
        MessageBox.Show(this, $"Valor inválido em \"{field}\" (use um número entre {min} e {max}).", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private bool ReadDouble(string text, string field, out double value)
    {
        if (double.TryParse(text.Trim().Replace('.', ','), NumberStyles.Float, Pt, out value) && value >= 0) return true;
        MessageBox.Show(this, $"Valor inválido em \"{field}\".", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadInt(TxtConcurrent.Text, 1, 64, "Backups simultâneos", out int conc)) return;
        if (!ReadInt(TxtAttempts.Text, 1, 20, "Tentativas por arquivo", out int att)) return;
        if (!ReadInt(TxtTcp.Text, 1, 65535, "Porta TCP", out int tcp)) return;
        if (!ReadInt(TxtUdp.Text, 1, 65535, "Porta UDP", out int udp)) return;
        if (!ReadDouble(TxtMinFree.Text, "Espaço livre mínimo", out double minFree)) return;
        if (!ReadDouble(TxtGlobalLimit.Text, "Limite global", out double gl)) return;
        if (!ReadDouble(TxtMachineLimit.Text, "Limite por computador", out double ml)) return;
        var ext = SplitList(TxtExtensions.Text, true);
        if (ext.Count == 0)
        {
            MessageBox.Show(this, "A lista de extensões não pode ficar vazia.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _s.ServerName = string.IsNullOrWhiteSpace(TxtServerName.Text) ? Environment.MachineName : TxtServerName.Text.Trim();
        _s.DefaultMode = (BackupMode)((System.Windows.Controls.ComboBoxItem)CmbMode.SelectedItem).Tag;
        _s.FolderPattern = string.IsNullOrWhiteSpace(TxtPattern.Text) ? "{responsavel} - {computador}" : TxtPattern.Text.Trim();
        _s.MaxConcurrent = conc;
        _s.MaxAttempts = att;
        _s.MinFreeSpaceGB = minFree;
        _s.AutoResume = ChkAutoResume.IsChecked == true;
        _s.VerifyReread = ChkVerify.IsChecked == true;
        _s.IncludePublic = ChkPublic.IsChecked == true;
        _s.Browsers = ChkBrowsers.IsChecked == true;
        _s.BrowserHistory = ChkHistory.IsChecked == true;
        _s.UseShadowCopy = ChkShadow.IsChecked == true;
        _s.Extensions = ext;
        _s.ExtraExtensions = SplitList(TxtExtraExtensions.Text, true);
        _s.ExcludedDirNames = SplitList(TxtExcludedDirs.Text, false);
        _s.ExcludedFilePatterns = SplitList(TxtExcludedFiles.Text, false);
        _s.TcpPort = tcp;
        _s.DiscoveryPort = udp;
        _s.GlobalLimitMBps = gl;
        _s.DefaultMachineLimitMBps = ml;
        DialogResult = true;
    }
}
