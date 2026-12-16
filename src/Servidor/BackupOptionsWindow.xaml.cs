using System.Windows;
using System.Windows.Controls;
using BackupEscola.ServerCore;
using BackupEscola.Shared.Model;

namespace BackupEscola.Servidor;

public partial class BackupOptionsWindow : Window
{
    private readonly Dictionary<KnownFolder, CheckBox> _kf;

    public BackupOptionsWindow(int machineCount, bool analyze)
    {
        InitializeComponent();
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
        var s = App.Manager.Settings;
        Title = analyze ? "Analisar computadores" : "Iniciar backup";
        TxtTitle.Text = analyze
            ? $"Analisar {machineCount} computador(es) — apenas conta arquivos e tamanho, sem copiar"
            : $"Iniciar backup em {machineCount} computador(es)";
        BtnOk.Content = analyze ? "Analisar" : "Iniciar backup";
        TxtFootnote.Text = analyze
            ? "Depois da análise, clique em \"Iniciar backup dos selecionados\" para copiar usando a lista já levantada."
            : $"No máximo {s.MaxConcurrent} computadores transferem ao mesmo tempo; os demais aguardam na fila. Nada é apagado dos notebooks.";
        ChkPublic.IsChecked = s.IncludePublic;
        ChkBrowsers.IsChecked = s.Browsers;
        ChkHistory.IsChecked = s.BrowserHistory;
        ChkHistory.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = ChkBrowsers });
        RbIncremental.IsEnabled = !analyze;
        (s.DefaultMode switch
        {
            BackupMode.Rapido => RbRapido,
            BackupMode.Personalizado => RbPersonalizado,
            BackupMode.Incremental when !analyze => RbIncremental,
            _ => RbCompleto,
        }).IsChecked = true;
        Mode_Changed(this, new RoutedEventArgs());
    }

    public BackupOptions Result { get; private set; } = new();

    private BackupMode SelectedMode =>
        RbRapido.IsChecked == true ? BackupMode.Rapido :
        RbPersonalizado.IsChecked == true ? BackupMode.Personalizado :
        RbIncremental.IsChecked == true ? BackupMode.Incremental : BackupMode.Completo;

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelCustom == null) return;
        PanelCustom.IsEnabled = RbPersonalizado.IsChecked == true;
        PanelCustom.Opacity = PanelCustom.IsEnabled ? 1 : 0.5;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var mode = SelectedMode;
        var known = _kf.Where(k => k.Value.IsChecked == true).Select(k => k.Key).ToList();
        if (mode == BackupMode.Personalizado && known.Count == 0 && ChkWholeProfile.IsChecked != true && ChkComplementary.IsChecked != true)
        {
            MessageBox.Show(this, "Selecione ao menos uma pasta ou opção.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Result = new BackupOptions
        {
            Mode = mode,
            KnownFolders = mode == BackupMode.Personalizado ? known : Enum.GetValues<KnownFolder>().ToList(),
            WholeProfile = ChkWholeProfile.IsChecked == true,
            ComplementaryScan = ChkComplementary.IsChecked == true,
            ExtraExtensions = TxtExtensions.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant()).Where(x => x.Length > 0).ToList(),
            IncludePublic = ChkPublic.IsChecked == true,
            Browsers = ChkBrowsers.IsChecked == true,
            BrowserHistory = ChkBrowsers.IsChecked == true && ChkHistory.IsChecked == true,
            UseIndividualConfig = ChkIndividual.IsChecked == true,
        };
        DialogResult = true;
    }
}
