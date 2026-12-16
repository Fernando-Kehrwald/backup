using System.Drawing.Drawing2D;
using BackupEscola.ClientCore;

namespace BackupEscola.Cliente;

/// <summary>Janela única do cliente: conexão, operação atual, progresso e erros.</summary>
public sealed class MainForm : Form
{
    private static readonly Color Navy = Color.FromArgb(15, 61, 110);
    private static readonly Color Green = Color.FromArgb(22, 163, 74);
    private static readonly Color Orange = Color.FromArgb(217, 119, 6);

    private readonly AgentClient _agent;
    private readonly WindowsEnvironment _env;
    private readonly CancellationTokenSource _cts = new();
    private readonly Label _lblConn = new();
    private readonly Panel _dot = new();
    private readonly TextBox _txtServer = new();
    private readonly Button _btnConnect = new();
    private readonly Button _btnAuto = new();
    private readonly Label _lblOperation = new();
    private readonly Label _lblDetail = new();
    private readonly ProgressBar _progress = new();
    private readonly Label _lblPercent = new();
    private readonly ListBox _log = new();
    private Task? _runTask;
    private bool _busy;

    public MainForm(string? manualServer)
    {
        _env = Program.CreateEnvironment(m => AddLog(m));
        _agent = new AgentClient(_env, manualServer);
        _agent.StatusChanged += s => UI(() => ApplyStatus(s));
        _agent.Log += m => AddLog(m);

        Text = "Backup Escola — Cliente";
        try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Font = new Font("Segoe UI", 10f);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(620, 520);
        Size = new Size(720, 560);
        BackColor = Color.FromArgb(243, 246, 250);

        BuildLayout();
        _txtServer.Text = manualServer ?? "";

        Load += (_, _) =>
        {
            AddLog($"Computador: {Environment.MachineName} — executando como {(WindowsEnvironment.IsAdministrator() ? "administrador" : "usuário comum (alguns perfis podem ficar inacessíveis)")}.");
            _runTask = Task.Run(() => _agent.RunAsync(_cts.Token));
        };
        FormClosing += OnClosing;
    }

    private void BuildLayout()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = Navy, Padding = new Padding(18, 10, 18, 8) };
        header.Controls.Add(new Label
        {
            Text = Environment.MachineName,
            ForeColor = Color.FromArgb(191, 219, 254),
            Font = new Font("Segoe UI", 10f),
            AutoSize = true,
            Location = new Point(20, 44),
        });
        header.Controls.Add(new Label
        {
            Text = "Backup Escola — Cliente",
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 16f),
            AutoSize = true,
            Location = new Point(18, 10),
        });

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 14, 18, 10),
            ColumnCount = 1,
            RowCount = 5,
        };
        // alturas fixas (em pixels lógicos, escaladas pelo DPI) para um layout previsível
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // conexão
        var connBox = Card("Conexão com o servidor");
        var connRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 6) };
        _dot.Size = new Size(14, 14);
        _dot.Margin = new Padding(0, 6, 8, 0);
        _dot.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var b = new SolidBrush(_dot.Tag is Color c ? c : Orange);
            e.Graphics.FillEllipse(b, 0, 0, 13, 13);
        };
        _lblConn.AutoSize = true;
        _lblConn.Font = new Font("Segoe UI Semibold", 10.5f);
        _lblConn.Text = "Iniciando...";
        _lblConn.Margin = new Padding(0, 2, 0, 0);
        connRow.Controls.Add(_dot);
        connRow.Controls.Add(_lblConn);

        var ipRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        ipRow.Controls.Add(new Label { Text = "IP do servidor (opcional):", AutoSize = true, Margin = new Padding(0, 7, 6, 0) });
        _txtServer.Width = 170;
        _txtServer.PlaceholderText = "automático";
        _btnConnect.Text = "Conectar";
        _btnConnect.AutoSize = true;
        _btnConnect.Click += (_, _) =>
        {
            _agent.ManualServer = _txtServer.Text;
            AddLog(string.IsNullOrWhiteSpace(_txtServer.Text) ? "Procurando o servidor automaticamente." : $"Conectando ao servidor {_txtServer.Text}.");
        };
        _btnAuto.Text = "Procurar automaticamente";
        _btnAuto.AutoSize = true;
        _btnAuto.Click += (_, _) =>
        {
            _txtServer.Text = "";
            _agent.ManualServer = null;
            AddLog("Procurando o servidor automaticamente.");
        };
        _txtServer.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _btnConnect.PerformClick();
            }
        };
        ipRow.Controls.Add(_txtServer);
        ipRow.Controls.Add(_btnConnect);
        ipRow.Controls.Add(_btnAuto);
        var connInner = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        connInner.Controls.Add(connRow);
        connInner.Controls.Add(ipRow);
        connBox.Controls.Add(connInner);

        // operação
        var opBox = Card("Operação atual");
        var opInner = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        opInner.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        opInner.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        opInner.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        opInner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        opInner.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));
        _lblOperation.Text = "Aguardando";
        _lblOperation.Font = new Font("Segoe UI Semibold", 12.5f);
        _lblOperation.ForeColor = Navy;
        _lblOperation.AutoSize = true;
        _lblDetail.AutoSize = false;
        _lblDetail.Height = 40;
        _lblDetail.Dock = DockStyle.Fill;
        _lblDetail.AutoEllipsis = true;
        _lblDetail.ForeColor = Color.FromArgb(71, 85, 105);
        _progress.Dock = DockStyle.Fill;
        _progress.Height = 22;
        _progress.Style = ProgressBarStyle.Marquee;
        _progress.MarqueeAnimationSpeed = 0;
        _lblPercent.TextAlign = ContentAlignment.MiddleRight;
        _lblPercent.Dock = DockStyle.Fill;
        _lblPercent.Font = new Font("Segoe UI Semibold", 10f);
        opInner.Controls.Add(_lblOperation, 0, 0);
        opInner.SetColumnSpan(_lblOperation, 2);
        opInner.Controls.Add(_lblDetail, 0, 1);
        opInner.SetColumnSpan(_lblDetail, 2);
        opInner.Controls.Add(_progress, 0, 2);
        opInner.Controls.Add(_lblPercent, 1, 2);
        opBox.Controls.Add(opInner);

        var hint = new Label
        {
            Text = "Depois de conectado, o técnico pode deixar este notebook: o backup e a restauração são iniciados e acompanhados pelo servidor. " +
                   "Mantenha o notebook ligado na tomada, conectado à rede e com a tampa aberta.",
            AutoSize = false,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(30, 64, 175),
            Margin = new Padding(0, 2, 0, 6),
        };

        // registro
        var logBox = Card("Mensagens e erros");
        _log.Dock = DockStyle.Fill;
        _log.BorderStyle = BorderStyle.None;
        _log.HorizontalScrollbar = true;
        _log.Font = new Font("Segoe UI", 9f);
        logBox.Controls.Add(_log);

        var footer = new Label
        {
            Text = "Os arquivos originais deste notebook nunca são apagados.",
            AutoSize = true,
            ForeColor = Color.FromArgb(100, 116, 139),
            Margin = new Padding(0, 4, 0, 0),
            Font = new Font("Segoe UI", 8.5f),
        };

        body.Controls.Add(connBox, 0, 0);
        body.Controls.Add(opBox, 0, 1);
        body.Controls.Add(hint, 0, 2);
        body.Controls.Add(logBox, 0, 3);
        body.Controls.Add(footer, 0, 4);

        Controls.Add(body);
        Controls.Add(header);
    }

    private static GroupBox Card(string title) => new()
    {
        Text = title,
        Dock = DockStyle.Fill,
        AutoSize = false,
        Padding = new Padding(12, 6, 12, 10),
        Margin = new Padding(0, 0, 0, 10),
        Font = new Font("Segoe UI Semibold", 9.5f),
        ForeColor = Color.FromArgb(51, 65, 85),
        BackColor = Color.White,
    };

    private void ApplyStatus(AgentStatus s)
    {
        _lblConn.Text = s.Connection;
        _dot.Tag = s.Connected ? Green : s.Connection.StartsWith("Sem conexão") ? Color.FromArgb(220, 38, 38) : Orange;
        _dot.Invalidate();
        _lblOperation.Text = s.Operation;
        _lblDetail.Text = s.Detail;
        _busy = s.Connected && (s.Operation.StartsWith("Enviando") || s.Operation.StartsWith("Analisando") || s.Operation.StartsWith("Restaurando") || s.Operation.StartsWith("Recebendo"));
        if (s.Percent >= 0)
        {
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = (int)Math.Clamp(s.Percent, 0, 100);
            _lblPercent.Text = $"{s.Percent:0}%";
        }
        else if (_busy)
        {
            _progress.Style = ProgressBarStyle.Marquee;
            _progress.MarqueeAnimationSpeed = 30;
            _lblPercent.Text = "";
        }
        else
        {
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = 0;
            _lblPercent.Text = "";
        }
    }

    private void AddLog(string message)
    {
        UI(() =>
        {
            _log.Items.Add($"{DateTime.Now:HH:mm:ss}  {message}");
            while (_log.Items.Count > 300) _log.Items.RemoveAt(0);
            _log.TopIndex = Math.Max(0, _log.Items.Count - 1);
        });
    }

    private void UI(Action a)
    {
        if (IsDisposed) return;
        try
        {
            if (InvokeRequired) BeginInvoke(a);
            else a();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_busy && e.CloseReason == CloseReason.UserClosing)
        {
            var r = MessageBox.Show(this,
                "Há uma operação em andamento. Se fechar agora, ela será retomada do ponto em que parou quando o Cliente for aberto novamente.\n\nDeseja fechar mesmo assim?",
                "Backup Escola", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        _cts.Cancel();
        try { _runTask?.Wait(2000); } catch { }
        _env.ReleaseShadowCopies();
        _env.KeepAwake(false);
    }
}
