using System.Globalization;
using System.Windows;
using BackupEscola.ServerCore;

namespace BackupEscola.Servidor;

public partial class IdentityWindow : Window
{
    private readonly MachineState _machine;
    private readonly string _pattern;

    public IdentityWindow(MachineState machine, string pattern)
    {
        InitializeComponent();
        _machine = machine;
        _pattern = pattern;
        var id = machine.Identity;
        TxtTitle.Text = machine.ComputerName;
        TxtSubtitle.Text = $"{machine.Info.Manufacturer} {machine.Info.Model} — série {machine.Info.SerialNumber} — usuário {machine.Info.CurrentUser}".Trim();
        TxtResponsible.Text = id.Responsible;
        TxtPatrimony.Text = id.Patrimony;
        TxtSector.Text = id.Sector;
        TxtNotes.Text = id.Notes;
        TxtFolder.Text = id.CustomFolder;
        TxtSpeed.Text = id.SpeedLimitMBps > 0 ? id.SpeedLimitMBps.ToString(CultureInfo.CurrentCulture) : "0";
        Result = new MachineIdentity();
        Loaded += (_, _) => TxtResponsible.Focus();
        UpdatePreview();
    }

    public MachineIdentity Result { get; private set; }

    private MachineIdentity Build()
    {
        double.TryParse(TxtSpeed.Text.Replace('.', ','), NumberStyles.Float, CultureInfo.GetCultureInfo("pt-BR"), out double speed);
        return new MachineIdentity
        {
            Responsible = TxtResponsible.Text.Trim(),
            Patrimony = TxtPatrimony.Text.Trim(),
            Sector = TxtSector.Text.Trim(),
            Notes = TxtNotes.Text.Trim(),
            CustomFolder = TxtFolder.Text.Trim(),
            Priority = _machine.Identity.Priority,
            SpeedLimitMBps = Math.Max(0, speed),
        };
    }

    private void UpdatePreview()
    {
        if (TxtPreview == null) return;
        var temp = new MachineState(_machine.MachineId) { Info = _machine.Info, Identity = Build() };
        TxtPreview.Text = StorageNaming.MachineFolderName(_pattern, temp, DateTime.Now) + "\\" + Shared.Util.Fmt.FolderDate(DateTime.Now);
    }

    private void Field_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdatePreview();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Result = Build();
        DialogResult = true;
    }
}
