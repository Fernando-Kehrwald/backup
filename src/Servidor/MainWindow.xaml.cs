using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Protocol;
using BackupEscola.Shared.Util;

namespace BackupEscola.Servidor;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<MachineRowVM> _rows = new();
    private readonly Dictionary<string, MachineRowVM> _byId = new();
    private readonly DispatcherTimer _timer;
    private JobManager M => App.Manager;
    private int _logCount;

    public MainWindow()
    {
        InitializeComponent();
        Grid.DataContext = _rows;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => RefreshAll();
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var ips = Discovery.GetLocalIPv4Addresses();
        TxtServerInfo.Text = M.ServerStartError ??
                             $"Aguardando notebooks — IP deste computador: {(ips.Count > 0 ? string.Join(", ", ips) : "desconhecido")} — porta {M.ListeningPort}";
        if (M.ServerStartError != null)
            MessageBox.Show(this, M.ServerStartError, "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Error);
        RefreshAll();
        _timer.Start();
        if (string.IsNullOrWhiteSpace(M.Settings.DestinationRoot))
        {
            MessageBox.Show(this, "Bem-vindo! Primeiro, escolha a pasta (ou HD externo) onde os backups serão guardados.", "Backup Escola",
                MessageBoxButton.OK, MessageBoxImage.Information);
            ChangeDestination_Click(this, new RoutedEventArgs());
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var (_, stats) = M.GetSnapshot();
        if (stats.Running > 0 || stats.Queued > 0)
        {
            var r = MessageBox.Show(this,
                $"Há {stats.Running} operação(ões) em andamento e {stats.Queued} na fila.\n\nSe fechar o servidor, elas serão interrompidas e poderão ser retomadas do ponto em que pararam ao abrir o servidor novamente.\n\nDeseja fechar?",
                "Backup Escola", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) e.Cancel = true;
        }
        if (!e.Cancel) _timer.Stop();
    }

    // ================================================================= atualização periódica

    private void RefreshAll()
    {
        var (rows, stats) = M.GetSnapshot();
        var seen = new HashSet<string>();
        foreach (var r in rows)
        {
            seen.Add(r.MachineId);
            if (!_byId.TryGetValue(r.MachineId, out var vm))
            {
                vm = new MachineRowVM(r.MachineId);
                _byId[r.MachineId] = vm;
                _rows.Add(vm);
            }
            vm.Update(r);
        }
        foreach (var gone in _byId.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _rows.Remove(_byId[gone]);
            _byId.Remove(gone);
        }
        TxtEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        StatConnected.Text = stats.Connected.ToString();
        StatRunning.Text = stats.Running.ToString();
        StatQueued.Text = stats.Queued.ToString();
        StatCompleted.Text = stats.Completed.ToString();
        StatIssues.Text = stats.WithIssues.ToString();
        StatFiles.Text = Fmt.Number(stats.FilesTransferred);
        StatVolume.Text = Fmt.Bytes(stats.BytesTransferred);
        StatSpeed.Text = Fmt.Speed(stats.Speed);
        StatFree.Text = stats.FreeSpace >= 0 ? Fmt.Bytes(stats.FreeSpace) : "—";
        StatFreeLabel.Text = stats.TotalSpace > 0 ? $"Espaço disponível (de {Fmt.Bytes(stats.TotalSpace)})" : "Espaço disponível";
        FreeBar.Value = stats.TotalSpace > 0 ? 100.0 * (stats.TotalSpace - stats.FreeSpace) / stats.TotalSpace : 0;
        StatFree.Foreground = stats.FreeSpace >= 0 && stats.FreeSpace < (long)(M.Settings.MinFreeSpaceGB + 5) * 1024 * 1024 * 1024
            ? (System.Windows.Media.Brush)FindResource("RedBrush") : (System.Windows.Media.Brush)FindResource("NavyBrush");
        TxtDestination.Text = string.IsNullOrWhiteSpace(stats.DestinationRoot) ? "(não definido)" : stats.DestinationRoot;

        var log = M.GetGlobalLog();
        if (log.Count != _logCount)
        {
            _logCount = log.Count;
            GlobalLogList.ItemsSource = log.Reverse().ToList();
            TxtLastLog.Text = log.Count > 0 ? log[^1] : "Pronto.";
        }
        RefreshDetails();
    }

    private string? _detailsMachine;
    private int _historyCount = -1;
    private int _errorsCount = -1;

    private void RefreshDetails()
    {
        string? id = (Grid.SelectedItem as MachineRowVM)?.MachineId;
        var m = id != null ? M.GetMachine(id) : null;
        if (m == null)
        {
            DTitle.Text = "Selecione um computador";
            DSubtitle.Text = "Clique em uma linha da tabela para ver os detalhes.";
            return;
        }
        bool changedMachine = id != _detailsMachine;
        _detailsMachine = id;
        DTitle.Text = m.DisplayName;
        DSubtitle.Text = (m.Connected ? "● Conectado" : "○ Desconectado") + (m.Ip.Length > 0 ? $" — {m.Ip}" : "") +
                         (!string.IsNullOrWhiteSpace(m.Identity.Notes) ? $"\nObs.: {m.Identity.Notes}" : "");

        var d = M.GetDetails(m.MachineId);
        var op = new List<(string, string)>();
        if (d == null)
        {
            op.Add(("Situação", m.Connected ? "Conectado — nenhuma operação" : "Desconectado"));
        }
        else
        {
            op.Add(("Operação", d.Type == JobType.Restore ? "Restauração" : $"Backup ({d.ModeText})"));
            op.Add(("Situação", d.StatusText));
            op.Add(("Total de arquivos", Fmt.Number(d.TotalFiles)));
            op.Add(("Transferidos", Fmt.Number(d.DoneFiles)));
            if (d.UnchangedFiles > 0) op.Add(("Inalterados", Fmt.Number(d.UnchangedFiles)));
            if (d.SkippedFiles > 0) op.Add(("Ignorados", Fmt.Number(d.SkippedFiles)));
            op.Add(("Restantes", Fmt.Number(d.RemainingFiles)));
            op.Add(("Com erro", Fmt.Number(d.FailedFiles)));
            op.Add(("Tamanho total", Fmt.Bytes(d.TotalBytes)));
            op.Add(("Volume processado", Fmt.Bytes(d.ProcessedBytes)));
            op.Add(("Velocidade atual", Fmt.Speed(d.Speed)));
            op.Add(("Tempo decorrido", Fmt.Duration(d.Elapsed)));
            op.Add(("Tempo restante", d.Eta.HasValue ? Fmt.Duration(d.Eta.Value) : "—"));
            if (d.CloudOnly > 0) op.Add(("Somente na nuvem", Fmt.Number(d.CloudOnly) + " (OneDrive, não copiados)"));
            if (!string.IsNullOrEmpty(d.DestFolder)) op.Add(("Pasta", d.DestFolder));
        }
        FillGrid(DOpGrid, op);
        DCurrentFile.Text = string.IsNullOrEmpty(d?.CurrentFile) ? "—" : d!.CurrentFile;

        var i = m.Info;
        FillGrid(DInfoGrid, new List<(string, string)>
        {
            ("Computador", i.ComputerName),
            ("Usuário conectado", i.CurrentUser),
            ("Fabricante", i.Manufacturer),
            ("Modelo", i.Model),
            ("Número de série", i.SerialNumber),
            ("Sistema", $"{i.OsName} {i.OsVersion}".Trim()),
            ("Patrimônio", m.Identity.Patrimony),
            ("Setor/turma", m.Identity.Sector),
            ("Cliente", i.ClientVersion + (i.IsAdmin ? " (administrador)" : " (sem administrador!)")),
            ("Navegadores abertos", i.RunningBrowsers.Count > 0 ? string.Join(", ", i.RunningBrowsers) : "nenhum"),
        });
        DUsers.Text = i.Users.Count == 0 ? "—" : string.Join("\n", i.Users.Select(u => $"• {(u.IsPublic ? "Público" : u.Name)}{(u.IsCurrent ? " (conectado)" : "")} — {u.ProfilePath}"));
        DDisks.Text = i.Disks.Count == 0 ? "—" : string.Join("\n", i.Disks.Select(x =>
            $"• {x.Name} {x.Label} ({x.DriveType}, {x.Format}) — {Fmt.Bytes(x.UsedBytes)} usados de {Fmt.Bytes(x.TotalBytes)}"));
        DSelected.Text = d == null || d.SelectedFolders.Count == 0
            ? (m.CustomPlan != null ? "Configuração individual definida (Selecionar pastas)." : "—")
            : string.Join("\n", d.SelectedFolders.Select(s => "• " + s));
        DCategories.Text = d == null || d.Categories.Count == 0 ? "—" :
            string.Join("\n", d.Categories.OrderByDescending(c => c.Value.Bytes).Select(c => $"• {c.Key}: {Fmt.Number(c.Value.Count)} arquivos — {Fmt.Bytes(c.Value.Bytes)}"));

        if (d != null)
        {
            if (changedMachine || d.Log.Count != _historyCount)
            {
                _historyCount = d.Log.Count;
                HistoryList.ItemsSource = d.Log.AsEnumerable().Reverse().Select(l => $"{Fmt.DateTime(l.Time)}  {(l.Level >= 2 ? "✖ " : l.Level == 1 ? "⚠ " : "")}{l.Message}").ToList();
            }
            if (changedMachine || d.Problems.Count != _errorsCount)
            {
                _errorsCount = d.Problems.Count;
                ErrorsList.ItemsSource = d.Problems;
                TabErrors.Header = d.FailedFiles > 0 ? $"Arquivos com erro ({Fmt.Number(d.FailedFiles)})" : "Arquivos com erro";
            }
        }
        else if (changedMachine)
        {
            HistoryList.ItemsSource = null;
            ErrorsList.ItemsSource = null;
            TabErrors.Header = "Arquivos com erro";
            _historyCount = _errorsCount = -1;
        }
    }

    private static void FillGrid(System.Windows.Controls.Grid grid, List<(string Label, string Value)> rows)
    {
        if (grid.RowDefinitions.Count != rows.Count)
        {
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            for (int r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = new TextBlock { Foreground = System.Windows.Media.Brushes.SlateGray, Margin = new Thickness(0, 1, 12, 1) };
                var v = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
                System.Windows.Controls.Grid.SetRow(l, r);
                System.Windows.Controls.Grid.SetRow(v, r);
                System.Windows.Controls.Grid.SetColumn(v, 1);
                grid.Children.Add(l);
                grid.Children.Add(v);
            }
        }
        for (int r = 0; r < rows.Count; r++)
        {
            ((TextBlock)grid.Children[r * 2]).Text = rows[r].Label;
            ((TextBlock)grid.Children[r * 2 + 1]).Text = string.IsNullOrEmpty(rows[r].Value) ? "—" : rows[r].Value;
        }
    }

    // ================================================================= seleção

    /// <summary>Computadores marcados; se nenhum estiver marcado, o da linha selecionada.</summary>
    private List<string> SelectedIds()
    {
        var ids = _rows.Where(r => r.IsChecked).Select(r => r.MachineId).ToList();
        if (ids.Count == 0 && Grid.SelectedItem is MachineRowVM vm) ids.Add(vm.MachineId);
        return ids;
    }

    private MachineState? SingleSelected(string action)
    {
        MachineRowVM? vm = Grid.SelectedItem as MachineRowVM;
        if (vm == null)
        {
            var checkedRows = _rows.Where(r => r.IsChecked).ToList();
            if (checkedRows.Count == 1) vm = checkedRows[0];
        }
        if (vm == null)
        {
            Info($"Clique em um computador da tabela para {action}.");
            return null;
        }
        return M.GetMachine(vm.MachineId);
    }

    private bool EnsureAny(List<string> ids)
    {
        if (ids.Count > 0) return true;
        Info("Marque um ou mais computadores na tabela (caixa de seleção) ou clique em uma linha.");
        return false;
    }

    private void Info(string text) => MessageBox.Show(this, text, "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Information);

    private void ShowMessages(List<string> msgs)
    {
        if (msgs.Count > 0) MessageBox.Show(this, string.Join("\n", msgs.Take(25)), "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Information);
        RefreshAll();
    }

    private void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        bool v = ChkAll.IsChecked == true;
        foreach (var r in _rows) r.IsChecked = v;
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _historyCount = _errorsCount = -1;
        RefreshDetails();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is MachineRowVM) EditIdentity_Click(sender, e);
    }

    // ================================================================= comandos

    private bool EnsureDestination()
    {
        if (!string.IsNullOrWhiteSpace(M.Settings.DestinationRoot)) return true;
        Info("Escolha primeiro a pasta de destino dos backups.");
        ChangeDestination_Click(this, new RoutedEventArgs());
        return !string.IsNullOrWhiteSpace(M.Settings.DestinationRoot);
    }

    private void StartAll_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureDestination()) return;
        var ids = M.Machines.Where(m => m.Connected).Select(m => m.MachineId).ToList();
        if (ids.Count == 0)
        {
            Info("Nenhum computador conectado.");
            return;
        }
        var mode = M.Settings.DefaultMode;
        var r = MessageBox.Show(this,
            $"Iniciar o backup no modo {StatusText.Of(mode)} em {ids.Count} computador(es) conectado(s)?\n\n" +
            $"No máximo {M.Settings.MaxConcurrent} transferirão ao mesmo tempo; os demais aguardarão na fila automaticamente.\n" +
            "Computadores com configuração individual (Selecionar pastas) usarão a própria configuração.",
            "Iniciar backup de todos", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        ShowMessages(M.StartBackup(ids, new BackupOptions
        {
            Mode = mode,
            Browsers = M.Settings.Browsers,
            BrowserHistory = M.Settings.BrowserHistory,
            IncludePublic = M.Settings.IncludePublic,
        }, scanOnly: false));
    }

    private void StartSelected_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (!EnsureAny(ids) || !EnsureDestination()) return;
        var dlg = new BackupOptionsWindow(ids.Count, analyze: false) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        ShowMessages(M.StartBackup(ids, dlg.Result, scanOnly: false));
    }

    private void Analyze_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (!EnsureAny(ids)) return;
        var dlg = new BackupOptionsWindow(ids.Count, analyze: true) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        ShowMessages(M.StartBackup(ids, dlg.Result, scanOnly: true));
    }

    private void SelectFolders_Click(object sender, RoutedEventArgs e)
    {
        var m = SingleSelected("selecionar as pastas");
        if (m == null) return;
        if (!m.Connected)
        {
            Info($"{m.ComputerName} está desconectado. Para navegar nas pastas, o Cliente precisa estar aberto no notebook.");
            return;
        }
        new FolderSelectWindow(m) { Owner = this }.ShowDialog();
        RefreshAll();
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (EnsureAny(ids)) ShowMessages(M.Pause(ids));
    }

    private void Resume_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (EnsureAny(ids)) ShowMessages(M.Resume(ids));
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (!EnsureAny(ids)) return;
        var r = MessageBox.Show(this, $"Cancelar a operação em {ids.Count} computador(es)?\n\nOs arquivos já copiados permanecem no servidor. Nenhum arquivo do notebook é apagado.",
            "Cancelar", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (r == MessageBoxResult.Yes) ShowMessages(M.Cancel(ids));
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (EnsureAny(ids)) ShowMessages(M.RetryErrors(ids));
    }

    private void Priority_Click(object sender, RoutedEventArgs e)
    {
        BtnPriority.ContextMenu.PlacementTarget = BtnPriority;
        BtnPriority.ContextMenu.IsOpen = true;
    }

    private void PriorityItem_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (!EnsureAny(ids)) return;
        int p = int.Parse((string)((MenuItem)sender).Tag);
        M.SetPriority(ids, p);
        RefreshAll();
    }

    private void EditIdentity_Click(object sender, RoutedEventArgs e)
    {
        var m = SingleSelected("editar a identificação");
        if (m == null) return;
        var dlg = new IdentityWindow(m, M.Settings.FolderPattern) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            M.UpdateIdentity(m.MachineId, dlg.Result);
            RefreshAll();
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var m = SingleSelected("abrir a pasta do backup");
        if (m == null) return;
        string? folder = m.CurrentJob?.Row.DestFolder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            folder = M.Settings.DestinationRoot;
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                Info("Ainda não há pasta de backup para este computador.");
                return;
            }
        }
        Shell.OpenFolder(folder);
    }

    private void ViewReport_Click(object sender, RoutedEventArgs e)
    {
        var m = SingleSelected("visualizar o relatório");
        if (m == null) return;
        string? path = M.GetReportPath(m.MachineId);
        if (path == null || !File.Exists(path))
        {
            Info("O relatório é gerado ao final do backup ou da restauração. Este computador ainda não tem relatório.");
            return;
        }
        Shell.Open(path);
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var m = SingleSelected("restaurar (selecione o notebook NOVO)");
        if (m == null) return;
        if (!m.Connected)
        {
            Info($"{m.ComputerName} está desconectado. Abra o Cliente.exe no notebook novo para restaurar.");
            return;
        }
        var dlg = new RestoreWindow(m) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.Result != null)
            ShowMessages(M.StartRestore(m.MachineId, dlg.Result));
    }

    private void GeneralReport_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureDestination()) return;
        try
        {
            string? path = M.WriteGeneralReportNow();
            if (path != null) Shell.Open(path);
        }
        catch (Exception ex)
        {
            Info("Não foi possível gerar o relatório geral: " + ex.Message);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        M.RefreshInfo(M.Machines.Where(m => m.Connected).Select(m => m.MachineId));
        RefreshAll();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds();
        if (!EnsureAny(ids)) return;
        var offline = ids.Where(id => M.GetMachine(id) is { Connected: false }).ToList();
        if (offline.Count == 0)
        {
            Info("Somente computadores desconectados podem ser removidos da lista.");
            return;
        }
        if (MessageBox.Show(this, $"Remover {offline.Count} computador(es) desconectado(s) da lista?\nOs backups já feitos e os relatórios são mantidos.",
                "Remover", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (var id in offline) M.RemoveMachine(id);
        RefreshAll();
    }

    private void ChangeDestination_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Escolha a pasta, disco ou HD externo onde os backups serão guardados",
            InitialDirectory = Directory.Exists(M.Settings.DestinationRoot) ? M.Settings.DestinationRoot : "",
        };
        if (dlg.ShowDialog(this) != true) return;
        string folder = dlg.FolderName;
        try
        {
            string test = Path.Combine(folder, ".teste_escrita_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(test, "ok");
            File.Delete(test);
        }
        catch (Exception ex)
        {
            Info("Não é possível gravar nessa pasta: " + ex.Message);
            return;
        }
        var s = M.Settings;
        s.DestinationRoot = folder;
        M.SaveSettings(s);
        try
        {
            var di = new DriveInfo(Path.GetPathRoot(folder)!);
            if (di.DriveFormat.StartsWith("FAT", StringComparison.OrdinalIgnoreCase))
                Info($"Atenção: o disco {di.Name} usa {di.DriveFormat}. Arquivos maiores que 4 GB não poderão ser gravados. Recomenda-se NTFS ou exFAT.");
        }
        catch
        {
        }
        RefreshAll();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(M.Settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            bool portsChanged = dlg.Result.TcpPort != M.Settings.TcpPort || dlg.Result.DiscoveryPort != M.Settings.DiscoveryPort;
            M.SaveSettings(dlg.Result);
            if (portsChanged) Info("As novas portas serão usadas quando o servidor for aberto novamente.");
            RefreshAll();
        }
    }

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        string manual = Path.Combine(AppContext.BaseDirectory, "Manual.html");
        if (File.Exists(manual))
        {
            Shell.Open(manual);
            return;
        }
        MessageBox.Show(this,
            "Como usar:\n\n" +
            "1. Escolha a pasta de destino (botão \"Alterar destino\").\n" +
            "2. Execute o Cliente.exe em cada notebook (pode ser pelo pendrive). Eles aparecem nesta tabela.\n" +
            "3. Clique em um computador e use \"Editar identificação\" para informar o responsável e o patrimônio.\n" +
            "4. Clique em \"Iniciar backup de todos\" (ou marque alguns e use \"Iniciar backup dos selecionados\").\n" +
            "5. Acompanhe o progresso. Ao final, cada pasta terá um Relatório.html.\n" +
            "6. Para restaurar: abra o Cliente.exe no notebook novo, selecione-o e clique em \"Iniciar restauração\".\n\n" +
            "Se os notebooks não encontrarem o servidor, use Configurações > Rede > Configurar firewall, ou informe o IP " +
            "deste computador no Cliente (ou em um arquivo servidor.txt no pendrive).",
            "Ajuda — Backup Escola", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
