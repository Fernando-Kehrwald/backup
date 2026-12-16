using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;

namespace BackupEscola.Servidor;

public sealed class UserMapRow : Observable
{
    private string _target = "";
    public string BackupUser { get; init; } = "";
    public List<string> Targets { get; init; } = new();
    public string Target { get => _target; set => Set(ref _target, value); }
}

public sealed class BackupItem
{
    public BackupEntry? Entry { get; init; }
    public string Folder { get; init; } = "";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
}

public partial class RestoreWindow : Window
{
    private const string DontRestore = "(não restaurar)";
    private readonly MachineState _machine;
    private readonly ObservableCollection<UserMapRow> _map = new();
    private readonly ObservableCollection<FolderNode> _roots = new();
    private readonly List<string> _targetUsers;
    private string _source = "";
    private long? _sourceJobId;

    public RestoreWindow(MachineState machine)
    {
        InitializeComponent();
        _machine = machine;
        TxtTitle.Text = $"Restaurar arquivos no notebook {machine.DisplayName}";
        _targetUsers = machine.Info.Users.Where(u => !u.IsPublic).Select(u => u.Name).OrderBy(n => n).ToList();
        CmbPrimary.ItemsSource = _targetUsers;
        CmbPrimary.SelectedItem = machine.Info.Users.FirstOrDefault(u => u.IsCurrent && !u.IsPublic)?.Name ?? _targetUsers.FirstOrDefault();
        MapList.ItemsSource = _map;
        Tree.ItemsSource = _roots;

        var items = App.Manager.ListBackups()
            .OrderByDescending(b => b.Created)
            .Select(b => new BackupItem
            {
                Entry = b,
                Folder = b.Folder,
                Title = string.IsNullOrWhiteSpace(b.Responsible) ? b.ComputerName : $"{b.Responsible} - {b.ComputerName}",
                Subtitle = $"{Fmt.DateTime(b.Created)} — {b.Mode} — {b.Status} — {Fmt.Number(b.Files)} arquivos, {Fmt.Bytes(b.Bytes)}",
            }).ToList();
        LstBackups.ItemsSource = items;
        if (items.Count == 0) TxtSource.Text = "Nenhum backup registrado neste servidor. Use \"Procurar outra pasta de backup\" para escolher uma pasta (ex.: de um HD externo).";
    }

    public RestoreRequest? Result { get; private set; }

    private void Backups_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (LstBackups.SelectedItem is BackupItem b) SetSource(b.Folder, b.Entry?.JobId);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Escolha a pasta do backup (a pasta com data, ex.: 15-03-2025_14-30)",
            InitialDirectory = Directory.Exists(App.Manager.Settings.DestinationRoot) ? App.Manager.Settings.DestinationRoot : "",
        };
        if (dlg.ShowDialog(this) != true) return;
        string folder = dlg.FolderName;
        // Se escolheram a pasta do computador, usa o backup mais recente dentro dela.
        if (JobManager.GetBackupUserFolders(folder).Count == 0 && !Directory.Exists(Path.Combine(folder, FolderNames.OtherFiles)))
        {
            var latest = Directory.GetDirectories(folder).OrderByDescending(Directory.GetCreationTimeUtc).FirstOrDefault();
            if (latest != null && (JobManager.GetBackupUserFolders(latest).Count > 0 || Directory.Exists(Path.Combine(latest, FolderNames.OtherFiles))))
                folder = latest;
        }
        LstBackups.SelectedItem = null;
        SetSource(folder, null);
    }

    private void SetSource(string folder, long? jobId)
    {
        _source = folder;
        _sourceJobId = jobId;
        TxtSource.Text = folder;
        _map.Clear();
        _roots.Clear();
        var users = JobManager.GetBackupUserFolders(folder);
        var current = _machine.Info.Users.FirstOrDefault(u => u.IsCurrent && !u.IsPublic)?.Name;
        foreach (var u in users.Where(u => !u.Equals(FolderNames.PublicUser, StringComparison.OrdinalIgnoreCase)))
        {
            var targets = new List<string>(_targetUsers) { DontRestore };
            string target = _targetUsers.FirstOrDefault(t => t.Equals(u, StringComparison.OrdinalIgnoreCase))
                            ?? (users.Count(x => !x.Equals(FolderNames.PublicUser, StringComparison.OrdinalIgnoreCase)) == 1 ? current : null)
                            ?? current ?? _targetUsers.FirstOrDefault() ?? DontRestore;
            _map.Add(new UserMapRow { BackupUser = u, Targets = targets, Target = target });
        }

        try
        {
            foreach (var dir in Directory.GetDirectories(folder).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase))
            {
                string name = Path.GetFileName(dir);
                if (name.StartsWith('_')) continue;
                bool isOther = name.Equals(FolderNames.OtherFiles, StringComparison.OrdinalIgnoreCase);
                var node = new FolderNode(name, name, null, LoadChildren, isOther ? "Disco" : "Usuário");
                node.SetCheckedSilently(true);
                _roots.Add(node);
            }
            TxtTreeHint.Text = _roots.Count == 0
                ? "Esta pasta não parece ser um backup (não há pastas de usuários)."
                : "Desmarque o que não deve ser restaurado. Expanda para escolher pastas e arquivos.";
        }
        catch (Exception ex)
        {
            TxtTreeHint.Text = "Erro ao ler a pasta: " + ex.Message;
        }
    }

    private Task<List<FolderNode>> LoadChildren(FolderNode parent)
    {
        var list = new List<FolderNode>();
        string full = Path.Combine(_source, parent.Path.Replace('/', Path.DirectorySeparatorChar));
        foreach (var d in Directory.GetDirectories(full).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
        {
            string name = Path.GetFileName(d);
            list.Add(new FolderNode(name, parent.Path + "/" + name, parent, LoadChildren));
        }
        foreach (var f in Directory.GetFiles(full).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).Take(3000))
        {
            if (f.EndsWith(Shared.Protocol.FileReceiver.PartialExtension, StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileName(f);
            long size = 0;
            try { size = new FileInfo(f).Length; } catch { }
            list.Add(new FolderNode($"{name}  ({Fmt.Bytes(size)})", parent.Path + "/" + name, parent, null, "Arquivo", hasChildren: false));
        }
        return Task.FromResult(list);
    }

    private void Collect(FolderNode node, bool parentChecked, List<string> selected, List<string> excluded)
    {
        if (node.IsChecked && !parentChecked) selected.Add(node.Path);
        else if (!node.IsChecked && parentChecked) excluded.Add(node.Path);
        foreach (var c in node.LoadedChildren) Collect(c, node.IsChecked, selected, excluded);
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_source) || !Directory.Exists(_source))
        {
            MessageBox.Show(this, "Escolha o backup de origem.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_targetUsers.Count == 0)
        {
            MessageBox.Show(this, "O notebook não informou nenhum perfil de usuário. Entre no Windows com o usuário de destino ao menos uma vez e clique em Atualizar.",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selected = new List<string>();
        var excluded = new List<string>();
        bool allChecked = _roots.All(r => r.IsChecked);
        foreach (var r in _roots) Collect(r, allChecked, selected, excluded);
        if (allChecked) selected.Clear();
        else if (selected.Count == 0)
        {
            MessageBox.Show(this, "Nada foi marcado para restaurar.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var options = new RestoreOptions
        {
            PrimaryUser = CmbPrimary.SelectedItem as string ?? "",
            Conflict = RbReplace.IsChecked == true ? ConflictPolicy.Replace :
                RbSkip.IsChecked == true ? ConflictPolicy.Skip :
                RbNewer.IsChecked == true ? ConflictPolicy.ReplaceIfNewer : ConflictPolicy.KeepBoth,
            OtherFiles = RbDocs.IsChecked == true ? OtherFilesRestoreMode.DocumentsFolder : OtherFilesRestoreMode.OriginalPath,
            ApplyBookmarks = ChkBookmarks.IsChecked == true,
        };
        foreach (var m in _map)
        {
            if (m.Target == DontRestore)
            {
                options.UserMap[m.BackupUser] = "";
                excluded.Add(m.BackupUser);
            }
            else
            {
                options.UserMap[m.BackupUser] = m.Target;
            }
        }

        string summary = string.Join("\n", _map.Select(m => $"  {m.BackupUser} → {m.Target}"));
        if (MessageBox.Show(this,
                $"Restaurar de:\n  {_source}\n\npara o notebook {_machine.ComputerName}:\n{summary}\n\nContinuar?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        Result = new RestoreRequest
        {
            SourceFolder = _source,
            SourceJobId = _sourceJobId,
            SelectedPaths = selected,
            ExcludedPaths = excluded,
            Options = options,
        };
        DialogResult = true;
    }
}
