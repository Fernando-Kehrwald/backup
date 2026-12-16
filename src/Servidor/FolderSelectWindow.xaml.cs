using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;
using BackupEscola.Shared.Util;

namespace BackupEscola.Servidor;

/// <summary>
/// Navegação remota nas pastas do notebook para montar a configuração individual (BackupPlan personalizado).
/// Regras: usuário marcado = perfil incluído; disco marcado = varredura complementar;
/// pasta marcada sob nó desmarcado = pasta extra (todos os arquivos); pasta desmarcada sob nó marcado = exclusão.
/// </summary>
public partial class FolderSelectWindow : Window
{
    private const string NoUser = "\u0001(nenhum)";
    private static readonly StringComparer PathCmp = StringComparer.OrdinalIgnoreCase;

    private readonly MachineState _machine;
    private readonly BackupPlan _initial;
    private readonly bool _hadCustom;
    private readonly ObservableCollection<FolderNode> _roots = new();
    private readonly Dictionary<KnownFolder, CheckBox> _kf;
    private readonly HashSet<string> _extra;
    private readonly HashSet<string> _excluded;

    public FolderSelectWindow(MachineState machine)
    {
        InitializeComponent();
        _machine = machine;
        _hadCustom = machine.CustomPlan != null;
        var s = App.Manager.Settings;
        _initial = machine.CustomPlan?.Clone() ?? new BackupPlan
        {
            Mode = BackupMode.Personalizado,
            IncludePublic = s.IncludePublic,
            Browsers = s.Browsers,
            BrowserHistory = s.BrowserHistory,
            WholeProfile = true,
            ComplementaryScan = true,
        };
        _extra = new HashSet<string>(_initial.ExtraFolders.Select(PathUtil.NormalizeDir), PathCmp);
        _excluded = new HashSet<string>(_initial.ExcludedPaths.Select(PathUtil.NormalizeDir), PathCmp);

        _kf = new()
        {
            [KnownFolder.Desktop] = KfDesktop,
            [KnownFolder.Documents] = KfDocuments,
            [KnownFolder.Downloads] = KfDownloads,
            [KnownFolder.Pictures] = KfPictures,
            [KnownFolder.Videos] = KfVideos,
            [KnownFolder.Music] = KfMusic,
            [KnownFolder.Favorites] = KfFavorites,
            [KnownFolder.OneDrive] = KfOneDrive,
        };
        foreach (var (k, cb) in _kf) cb.IsChecked = _initial.KnownFolders.Contains(k);
        ChkWholeProfile.IsChecked = _initial.WholeProfile;
        ChkBrowsers.IsChecked = _initial.Browsers;
        ChkHistory.IsChecked = _initial.BrowserHistory;
        ChkHistory.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = ChkBrowsers });
        var extraExt = _initial.Extensions.Except(s.Extensions.Concat(s.ExtraExtensions), StringComparer.OrdinalIgnoreCase);
        TxtExtensions.Text = string.Join(", ", extraExt);
        BtnRemove.IsEnabled = _hadCustom;
        TxtTitle.Text = $"Selecionar pastas — {machine.DisplayName}";
        Tree.ItemsSource = _roots;
        Loaded += async (_, _) => await LoadRootsAsync();
    }

    private UserProfileInfo? UserFor(string profilePath) =>
        _machine.Info.Users.FirstOrDefault(u => PathCmp.Equals(PathUtil.NormalizeDir(u.ProfilePath), PathUtil.NormalizeDir(profilePath)));

    private async Task LoadRootsAsync()
    {
        var listing = await App.Manager.ListDirAsync(_machine.MachineId, "");
        if (listing.Error != null)
        {
            TxtTreeHint.Text = "Não foi possível listar o notebook: " + listing.Error;
            return;
        }
        foreach (var e in listing.Entries)
        {
            bool isChecked;
            if (e.Tag == "Usuário")
            {
                var u = UserFor(e.Path);
                bool isPublic = u?.IsPublic ?? e.Name.StartsWith("Público", StringComparison.OrdinalIgnoreCase);
                isChecked = isPublic
                    ? _initial.IncludePublic
                    : _initial.Users.Count == 0 || _initial.Users.Contains(u?.Name ?? e.Name, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                var disk = _machine.Info.Disks.FirstOrDefault(d => PathCmp.Equals(d.Name, e.Path));
                isChecked = _initial.ComplementaryScan && (_initial.ScanDrives.Count > 0
                    ? _initial.ScanDrives.Contains(e.Path, PathCmp)
                    : disk == null || disk.DriveType == "Fixo");
            }
            string label = e.Tag == "Disco" && e.Size > 0 ? $"{e.Name}  ({Fmt.Bytes(e.Size)} usados)" : e.Name;
            var node = new FolderNode(label, e.Path, null, LoadChildrenAsync, e.Tag);
            node.SetCheckedSilently(isChecked);
            _roots.Add(node);
        }
        TxtTreeHint.Text = "Expanda os itens para ver as subpastas. Marque/desmarque para incluir ou excluir.";
    }

    private async Task<List<FolderNode>> LoadChildrenAsync(FolderNode parent)
    {
        var listing = await App.Manager.ListDirAsync(_machine.MachineId, parent.Path);
        if (listing.Error != null) throw new InvalidOperationException(listing.Error);
        var list = new List<FolderNode>();
        foreach (var e in listing.Entries.Where(x => x.IsDir))
        {
            var node = new FolderNode(e.Name, e.Path, parent, LoadChildrenAsync);
            string norm = PathUtil.NormalizeDir(e.Path);
            if (parent.IsChecked && _excluded.Contains(norm))
            {
                node.SetCheckedSilently(false);
                node.HasExplicitState = true;
            }
            else if (!parent.IsChecked && _extra.Contains(norm))
            {
                node.SetCheckedSilently(true);
                node.HasExplicitState = true;
            }
            list.Add(node);
        }
        return list;
    }

    // ------------------------------------------------------------------ montagem do plano

    private IEnumerable<FolderNode> AllLoaded()
    {
        var stack = new Stack<FolderNode>(_roots);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            foreach (var c in n.LoadedChildren) stack.Push(c);
        }
    }

    private BackupPlan? BuildPlan()
    {
        if (_roots.Count == 0)
        {
            MessageBox.Show(this, "A lista de pastas do notebook ainda não foi carregada.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        var s = App.Manager.Settings;
        var plan = new BackupPlan
        {
            Mode = BackupMode.Personalizado,
            KnownFolders = _kf.Where(k => k.Value.IsChecked == true).Select(k => k.Key).ToList(),
            WholeProfile = ChkWholeProfile.IsChecked == true,
            Browsers = ChkBrowsers.IsChecked == true,
            BrowserHistory = ChkBrowsers.IsChecked == true && ChkHistory.IsChecked == true,
            Extensions = TxtExtensions.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList(),
            UseShadowCopy = s.UseShadowCopy,
        };

        var userRoots = _roots.Where(r => r.Tag == "Usuário").ToList();
        var diskRoots = _roots.Where(r => r.Tag == "Disco").ToList();
        var users = new List<string>();
        plan.IncludePublic = false;
        foreach (var r in userRoots)
        {
            var u = UserFor(r.Path);
            bool isPublic = u?.IsPublic ?? r.Name.StartsWith("Público", StringComparison.OrdinalIgnoreCase);
            if (isPublic) plan.IncludePublic = r.IsChecked;
            else if (r.IsChecked) users.Add(u?.Name ?? r.Name);
        }
        int realUsers = userRoots.Count(r => !(UserFor(r.Path)?.IsPublic ?? r.Name.StartsWith("Público", StringComparison.OrdinalIgnoreCase)));
        // lista vazia significa "todos"; se nenhum foi marcado, usa um marcador que não corresponde a ninguém
        plan.Users = users.Count == 0 ? new List<string> { NoUser } : users.Count == realUsers ? new List<string>() : users;
        plan.ScanDrives = diskRoots.Where(d => d.IsChecked).Select(d => d.Path).ToList();
        plan.ComplementaryScan = plan.ScanDrives.Count > 0;

        var loaded = new Dictionary<string, FolderNode>(PathCmp);
        foreach (var n in AllLoaded())
        {
            loaded[PathUtil.NormalizeDir(n.Path)] = n;
            foreach (var c in n.LoadedChildren)
            {
                if (c.IsChecked == n.IsChecked) continue;
                if (c.IsChecked) plan.ExtraFolders.Add(c.Path);
                else plan.ExcludedPaths.Add(c.Path);
            }
        }

        // Mantém escolhas anteriores em pastas que não foram abertas nesta sessão (coerentes com o nó carregado mais próximo).
        bool? AncestorState(string norm)
        {
            string? p = norm;
            while (true)
            {
                p = Path.GetDirectoryName(p.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(p)) return null;
                if (loaded.TryGetValue(PathUtil.NormalizeDir(p), out var anc))
                    return anc.IsLoaded && anc.LoadedChildren.Any() ? null : anc.IsChecked;
            }
        }
        foreach (var e in _extra.Where(e => !loaded.ContainsKey(e)))
            if (AncestorState(e) == false) plan.ExtraFolders.Add(e);
        foreach (var e in _excluded.Where(e => !loaded.ContainsKey(e)))
            if (AncestorState(e) == true) plan.ExcludedPaths.Add(e);

        if (plan.Users.Contains(NoUser) && !plan.IncludePublic && !plan.ComplementaryScan && plan.ExtraFolders.Count == 0)
        {
            MessageBox.Show(this, "Nada foi selecionado. Marque ao menos um usuário, disco ou pasta.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        if (plan.KnownFolders.Count == 0 && !plan.WholeProfile && !plan.ComplementaryScan && plan.ExtraFolders.Count == 0)
        {
            MessageBox.Show(this, "Marque ao menos uma pasta pessoal, \"Restante do perfil\", um disco ou uma pasta na árvore.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        return plan;
    }

    private bool SavePlan()
    {
        var plan = BuildPlan();
        if (plan == null) return false;
        App.Manager.SetCustomPlan(_machine.MachineId, plan);
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (SavePlan()) DialogResult = true;
    }

    private void SaveAndStart_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(App.Manager.Settings.DestinationRoot))
        {
            MessageBox.Show(this, "Defina primeiro a pasta de destino dos backups (botão \"Alterar destino\").", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!SavePlan()) return;
        var msgs = App.Manager.StartBackup(new[] { _machine.MachineId }, new BackupOptions { Mode = BackupMode.Personalizado, UseIndividualConfig = true }, scanOnly: false);
        if (msgs.Count > 0) MessageBox.Show(this, string.Join("\n", msgs), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Remover a configuração individual? Este computador voltará a usar o modo escolhido ao iniciar o backup.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        App.Manager.SetCustomPlan(_machine.MachineId, null);
        DialogResult = true;
    }
}
