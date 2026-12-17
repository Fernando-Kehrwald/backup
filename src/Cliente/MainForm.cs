using System.Drawing.Drawing2D;
using BackupEscola.ClientCore;

namespace BackupEscola.Cliente;

/// <summary>
/// Janela única do cliente: conexão, operação atual, progresso e mensagens.
/// O layout é calculado em código (em pixels lógicos multiplicados pela escala do DPI),
/// para não cortar textos em telas com zoom de 125%, 150% ou mais.
/// </summary>
public sealed class MainForm : Form
{
    internal static readonly Color Navy = Color.FromArgb(15, 61, 110);
    internal static readonly Color Page = Color.FromArgb(243, 246, 250);
    internal static readonly Color Border = Color.FromArgb(221, 227, 234);
    internal static readonly Color Muted = Color.FromArgb(100, 116, 139);
    internal static readonly Color TextColor = Color.FromArgb(31, 41, 55);
    internal static readonly Color Green = Color.FromArgb(22, 163, 74);
    internal static readonly Color Orange = Color.FromArgb(217, 119, 6);
    internal static readonly Color Red = Color.FromArgb(220, 38, 38);
    internal static readonly Color Blue = Color.FromArgb(37, 99, 235);

    private readonly AgentClient _agent;
    private readonly WindowsEnvironment _env;
    private readonly CancellationTokenSource _cts = new();
    private Task? _runTask;
    private bool _busy;
    private bool _connected;
    private bool _manualOpen;

    // cabeçalho
    private readonly Panel _header = new();
    private readonly Label _lblTitle = new();
    private readonly Label _lblMachine = new();
    private readonly Label _lblAdmin = new();
    private Icon? _appIcon;
    private Icon? _headerIcon;

    // cartão de conexão
    private readonly Card _connCard = new();
    private readonly StatusIcon _statusIcon = new();
    private readonly Label _lblConn = new();
    private readonly Label _lblConnSub = new();
    private readonly LinkLabel _lnkChange = new();
    private readonly Label _lblIp = new();
    private readonly TextBox _txtServer = new();
    private readonly Button _btnConnect = new();
    private readonly Button _btnAuto = new();

    // cartão da operação
    private readonly Card _opCard = new();
    private readonly Label _lblOpCaption = new();
    private readonly Label _lblOperation = new();
    private readonly Label _lblDetail = new();
    private readonly FlatProgress _bar = new();
    private readonly Label _lblPercent = new();

    // aviso e mensagens
    private readonly Card _info = new() { Fill = Color.FromArgb(239, 246, 255), Stroke = Color.FromArgb(191, 219, 254) };
    private readonly Label _lblInfo = new();
    private readonly Card _logCard = new();
    private readonly Label _lblLogCaption = new();
    private readonly ListBox _log = new();
    private readonly Label _lblFooter = new();

    public MainForm(string? manualServer)
    {
        _env = Program.CreateEnvironment(m => AddLog(m));
        _agent = new AgentClient(_env, manualServer);
        _agent.StatusChanged += s => UI(() => ApplyStatus(s));
        _agent.Log += m => AddLog(m);

        Text = "Backup Escola — Cliente";
        try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = _appIcon; } catch { }
        Font = new Font("Segoe UI", 10f);
        BackColor = Page;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;

        BuildControls();
        _txtServer.Text = manualServer ?? "";
        _manualOpen = !string.IsNullOrWhiteSpace(manualServer);

        ClientSize = new Size(S(700), S(640));
        MinimumSize = new Size(S(560), S(520));

        Load += (_, _) =>
        {
            AddLog(WindowsEnvironment.IsAdministrator()
                ? "Executando como administrador: todos os usuários deste notebook podem ser copiados."
                : "Atenção: sem permissão de administrador. Feche e abra de novo clicando em \"Sim\" no aviso do Windows.");
            _runTask = Task.Run(() => _agent.RunAsync(_cts.Token));
            Arrange();
        };
        Resize += (_, _) => Arrange();
        DpiChanged += (_, _) => BeginInvoke(Arrange);
        FormClosing += OnClosing;
    }

    /// <summary>Converte pixels lógicos (96 DPI) para pixels reais.</summary>
    private int S(double v) => (int)Math.Round(v * DeviceDpi / 96.0);

    // ================================================================ construção

    private void BuildControls()
    {
        // cabeçalho
        _header.BackColor = Navy;
        _header.Paint += (_, e) =>
        {
            if (_appIcon == null) return;
            int sz = S(36);
            if (_headerIcon == null || _headerIcon.Width != sz) _headerIcon = new Icon(_appIcon, sz, sz);
            e.Graphics.DrawIcon(_headerIcon, new Rectangle(S(18), (_header.Height - sz) / 2, sz, sz));
        };
        _lblTitle.Text = "Backup Escola — Cliente";
        _lblTitle.ForeColor = Color.White;
        _lblTitle.Font = new Font("Segoe UI Semibold", 15f);
        _lblTitle.AutoSize = true;
        _lblTitle.BackColor = Color.Transparent;
        _lblMachine.Text = "Computador: " + Environment.MachineName;
        _lblMachine.ForeColor = Color.FromArgb(191, 219, 254);
        _lblMachine.AutoSize = true;
        _lblMachine.BackColor = Color.Transparent;
        bool admin = WindowsEnvironment.IsAdministrator();
        _lblAdmin.Text = admin ? "Administrador" : "Sem administrador";
        _lblAdmin.ForeColor = Color.White;
        _lblAdmin.BackColor = admin ? Color.FromArgb(21, 128, 61) : Orange;
        _lblAdmin.Font = new Font("Segoe UI Semibold", 8.5f);
        _lblAdmin.AutoSize = true;
        _lblAdmin.Padding = new Padding(S(6), S(2), S(6), S(2));
        _header.Controls.AddRange([_lblTitle, _lblMachine, _lblAdmin]);

        // conexão
        _lblConn.Font = new Font("Segoe UI Semibold", 13f);
        _lblConn.ForeColor = TextColor;
        _lblConn.Text = "Iniciando...";
        _lblConn.AutoEllipsis = true;
        _lblConnSub.ForeColor = Muted;
        _lblConnSub.AutoEllipsis = true;
        _lnkChange.Text = "Alterar servidor";
        _lnkChange.LinkColor = Blue;
        _lnkChange.ActiveLinkColor = Navy;
        _lnkChange.AutoSize = true;
        _lnkChange.TextAlign = ContentAlignment.MiddleRight;
        _lnkChange.LinkBehavior = LinkBehavior.HoverUnderline;
        _lnkChange.LinkClicked += (_, _) =>
        {
            _manualOpen = !_manualOpen;
            Arrange();
            if (_manualOpen) _txtServer.Focus();
        };
        _lblIp.Text = "IP do servidor:";
        _lblIp.ForeColor = TextColor;
        _lblIp.AutoSize = true;
        _txtServer.PlaceholderText = "ex.: 192.168.0.10";
        _txtServer.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            _btnConnect.PerformClick();
        };
        StyleButton(_btnConnect, "Conectar", primary: true);
        _btnConnect.Click += (_, _) =>
        {
            _agent.ManualServer = _txtServer.Text;
            AddLog(string.IsNullOrWhiteSpace(_txtServer.Text) ? "Procurando o servidor automaticamente." : $"Conectando ao servidor {_txtServer.Text.Trim()}.");
        };
        StyleButton(_btnAuto, "Procurar automaticamente", primary: false);
        _btnAuto.Click += (_, _) =>
        {
            _txtServer.Text = "";
            _agent.ManualServer = null;
            AddLog("Procurando o servidor automaticamente na rede.");
        };
        _connCard.Controls.AddRange([_statusIcon, _lblConn, _lblConnSub, _lnkChange, _lblIp, _txtServer, _btnConnect, _btnAuto]);

        // operação
        Caption(_lblOpCaption, "OPERAÇÃO ATUAL");
        _lblOperation.Font = new Font("Segoe UI Semibold", 14f);
        _lblOperation.ForeColor = Navy;
        _lblOperation.Text = "Aguardando";
        _lblOperation.AutoEllipsis = true;
        _lblDetail.ForeColor = Color.FromArgb(71, 85, 105);
        _lblDetail.AutoEllipsis = true;
        _lblPercent.Font = new Font("Segoe UI Semibold", 11f);
        _lblPercent.ForeColor = Navy;
        _lblPercent.TextAlign = ContentAlignment.MiddleRight;
        _opCard.Controls.AddRange([_lblOpCaption, _lblOperation, _lblDetail, _bar, _lblPercent]);

        // aviso
        _lblInfo.Text = "Depois de conectado, pode deixar este notebook: o backup e a restauração são comandados pelo computador central. " +
                        "Mantenha-o ligado na tomada, conectado à rede e com a tampa aberta.";
        _lblInfo.ForeColor = Color.FromArgb(30, 64, 175);
        _lblInfo.BackColor = Color.Transparent;
        _info.Controls.Add(_lblInfo);

        // mensagens
        Caption(_lblLogCaption, "MENSAGENS");
        _log.BorderStyle = BorderStyle.None;
        _log.Font = new Font("Segoe UI", 9.5f);
        _log.ForeColor = Color.FromArgb(51, 65, 85);
        _log.HorizontalScrollbar = true;
        _log.IntegralHeight = false;
        _logCard.Controls.AddRange([_lblLogCaption, _log]);

        _lblFooter.Text = "Os arquivos originais deste notebook nunca são apagados.";
        _lblFooter.ForeColor = Muted;
        _lblFooter.Font = new Font("Segoe UI", 8.5f);
        _lblFooter.AutoSize = true;

        Controls.AddRange([_header, _connCard, _opCard, _info, _logCard, _lblFooter]);
    }

    private static void Caption(Label l, string text)
    {
        l.Text = text;
        l.Font = new Font("Segoe UI Semibold", 8.5f);
        l.ForeColor = Muted;
        l.AutoSize = true;
    }

    private void StyleButton(Button b, string text, bool primary)
    {
        b.Text = text;
        b.AutoSize = true;
        b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        b.FlatStyle = FlatStyle.Flat;
        b.Cursor = Cursors.Hand;
        b.Padding = new Padding(S(8), S(2), S(8), S(2));
        b.FlatAppearance.BorderColor = primary ? Blue : Border;
        b.BackColor = primary ? Blue : Color.White;
        b.ForeColor = primary ? Color.White : TextColor;
        b.Font = new Font("Segoe UI Semibold", 9.5f);
    }

    // ================================================================ layout

    private static int TextHeight(string text, Font font, int width, int maxLines = 0)
    {
        int line = TextRenderer.MeasureText("Ag", font).Height;
        if (width <= 0) return line;
        int h = TextRenderer.MeasureText(string.IsNullOrEmpty(text) ? " " : text, font, new Size(width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
        if (maxLines > 0) h = Math.Min(h, line * maxLines);
        return Math.Max(h, line);
    }

    private void Arrange()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        SuspendLayout();
        int W = ClientSize.Width, H = ClientSize.Height;
        int m = S(16), pad = S(16), gap = S(12);
        int cw = W - 2 * m;          // largura dos cartões
        int iw = cw - 2 * pad;       // largura interna

        // cabeçalho
        _header.SetBounds(0, 0, W, S(78));
        int tx = S(66);
        _lblTitle.Location = new Point(tx, S(12));
        _lblMachine.Location = new Point(tx, _lblTitle.Bottom + S(2));
        _lblAdmin.Location = new Point(W - m - _lblAdmin.Width, (_header.Height - _lblAdmin.Height) / 2);

        int y = _header.Bottom + gap + S(2);

        // cartão de conexão
        int icon = S(44);
        _statusIcon.SetBounds(pad, pad, icon, icon);
        int lx = pad + icon + S(14);
        _lnkChange.Location = new Point(cw - pad - _lnkChange.Width, pad + S(2));
        int connW = _lnkChange.Left - lx - S(8);
        int connH = TextRenderer.MeasureText("Ag", _lblConn.Font).Height;
        int subH = TextRenderer.MeasureText("Ag", _lblConnSub.Font).Height;
        _lblConn.SetBounds(lx, pad - S(1), Math.Max(S(50), connW), connH);
        _lblConnSub.SetBounds(lx, _lblConn.Bottom + S(2), cw - pad - lx, subH);
        int ch = Math.Max(pad + icon, _lblConnSub.Bottom) + pad;
        bool showManual = _manualOpen || !_connected;
        foreach (Control c in new Control[] { _lblIp, _txtServer, _btnConnect, _btnAuto }) c.Visible = showManual;
        if (showManual)
        {
            int ry = ch;
            int rowH = Math.Max(_btnConnect.Height, _txtServer.Height);
            _lblIp.Location = new Point(pad, ry + (rowH - _lblIp.Height) / 2);
            _txtServer.SetBounds(_lblIp.Right + S(8), ry + (rowH - _txtServer.Height) / 2, S(170), _txtServer.Height);
            _btnConnect.Location = new Point(_txtServer.Right + S(8), ry + (rowH - _btnConnect.Height) / 2);
            _btnAuto.Location = new Point(_btnConnect.Right + S(6), _btnConnect.Top);
            if (_btnAuto.Right > cw - pad)
            {
                // tela estreita: botão "automático" na linha de baixo
                _btnAuto.Location = new Point(_txtServer.Left, ry + rowH + S(6));
                ch = _btnAuto.Bottom + pad;
            }
            else ch = ry + rowH + pad;
        }
        _connCard.SetBounds(m, y, cw, ch);
        y = _connCard.Bottom + gap;

        // cartão da operação
        _lblOpCaption.Location = new Point(pad, pad - S(2));
        int opH = TextRenderer.MeasureText("Ag", _lblOperation.Font).Height;
        _lblOperation.SetBounds(pad, _lblOpCaption.Bottom + S(4), iw, opH);
        int detH = TextHeight(_lblDetail.Text, _lblDetail.Font, iw, maxLines: 2);
        _lblDetail.SetBounds(pad, _lblOperation.Bottom + S(2), iw, detH);
        int pctW = S(56);
        int barY = _lblDetail.Bottom + S(12);
        _bar.SetBounds(pad, barY + S(6), iw - pctW - S(8), S(10));
        _lblPercent.SetBounds(cw - pad - pctW, barY, pctW, S(22));
        _opCard.SetBounds(m, y, cw, _lblPercent.Bottom + pad - S(4));
        y = _opCard.Bottom + gap;

        // aviso
        int infoPad = S(12);
        int infoH = TextHeight(_lblInfo.Text, _lblInfo.Font, cw - 2 * infoPad);
        _lblInfo.SetBounds(infoPad, infoPad, cw - 2 * infoPad, infoH);
        _info.SetBounds(m, y, cw, infoH + 2 * infoPad);
        y = _info.Bottom + gap;

        // rodapé e mensagens (ocupa o restante)
        _lblFooter.Location = new Point(m, H - S(8) - _lblFooter.Height);
        int logH = Math.Max(S(90), _lblFooter.Top - S(8) - y);
        _logCard.SetBounds(m, y, cw, logH);
        _lblLogCaption.Location = new Point(pad, pad - S(4));
        _log.SetBounds(pad, _lblLogCaption.Bottom + S(6), iw, Math.Max(S(30), logH - _lblLogCaption.Bottom - S(6) - S(10)));
        ResumeLayout(true);
        Invalidate(true);
    }

    // ================================================================ estado

    private void ApplyStatus(AgentStatus s)
    {
        bool wasConnected = _connected;
        _connected = s.Connected;
        string main = s.Connection, sub = "";
        if (s.Connected)
        {
            main = "Conectado ao servidor";
            sub = s.Connection.StartsWith("Conectado ao servidor ") ? s.Connection["Conectado ao servidor ".Length..] : s.Connection;
            _statusIcon.Set(Green, '\uE73E');
        }
        else if (s.Connection.StartsWith("Sem conexão") || s.Connection.StartsWith("Recusado"))
        {
            main = "Sem conexão com o servidor";
            sub = s.Connection.Contains(':') ? s.Connection[(s.Connection.IndexOf(':') + 1)..].Trim() : "";
            if (sub.Length == 0) sub = "Verifique a rede ou informe o IP do servidor abaixo.";
            _statusIcon.Set(Red, '\uE711');
        }
        else
        {
            sub = string.IsNullOrWhiteSpace(_agent.ManualServer)
                ? "Procurando automaticamente. Se demorar, digite o IP do servidor abaixo."
                : "Servidor informado: " + _agent.ManualServer;
            _statusIcon.Set(Orange, '\uE895');
        }
        _lblConn.Text = main;
        _lblConnSub.Text = sub;
        if (s.Connected && !wasConnected) _manualOpen = false;

        _lblOperation.Text = s.Connected || !string.IsNullOrEmpty(s.Operation) && s.Operation != "Aguardando" ? s.Operation : "Aguardando conexão";
        _lblDetail.Text = s.Detail;
        _busy = s.Connected && (s.Operation.StartsWith("Enviando") || s.Operation.StartsWith("Analisando") || s.Operation.StartsWith("Restaurando") || s.Operation.StartsWith("Recebendo"));
        if (s.Percent >= 0)
        {
            _bar.Indeterminate = false;
            _bar.Value = Math.Clamp(s.Percent, 0, 100);
            _lblPercent.Text = $"{Math.Floor(s.Percent):0}%";
        }
        else
        {
            _bar.Indeterminate = _busy;
            _bar.Value = 0;
            _lblPercent.Text = "";
        }
        Arrange();
    }

    private void AddLog(string message)
    {
        UI(() =>
        {
            _log.Items.Add($"{DateTime.Now:HH:mm:ss}   {message}");
            while (_log.Items.Count > 300) _log.Items.RemoveAt(0);
            _log.TopIndex = Math.Max(0, _log.Items.Count - 1);
        });
    }

    private void UI(Action a)
    {
        if (IsDisposed) return;
        try
        {
            if (!IsHandleCreated) { a(); return; }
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
                "Há uma operação em andamento. Se fechar agora, ela continua do ponto em que parou quando o Cliente for aberto de novo.\n\nDeseja fechar mesmo assim?",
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

/// <summary>Painel branco com cantos arredondados e borda fina.</summary>
internal sealed class Card : Panel
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color Fill { get; set; } = Color.White;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color Stroke { get; set; } = MainForm.Border;

    public Card()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = MainForm.Page;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int r = (int)(10 * DeviceDpi / 96.0);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Rounded(rect, r);
        using var fill = new SolidBrush(Fill);
        using var pen = new Pen(Stroke);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control is Label or LinkLabel) e.Control.BackColor = Fill;
        if (e.Control is ListBox) e.Control.BackColor = Fill;
    }

    internal static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = Math.Max(1, radius * 2);
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Círculo colorido com um símbolo (conectado, procurando, sem conexão).</summary>
internal sealed class StatusIcon : Control
{
    private Color _color = MainForm.Orange;
    private char _glyph = '\uE895';

    public StatusIcon()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.White;
    }

    public void Set(Color color, char glyph)
    {
        if (_color == color && _glyph == glyph) return;
        _color = color;
        _glyph = glyph;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Color.FromArgb(36, _color))) g.FillEllipse(bg, 0, 0, Width - 1, Height - 1);
        using var f = new Font("Segoe MDL2 Assets", Height * 0.32f, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, _glyph.ToString(), f, ClientRectangle, _color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>Barra de progresso plana e arredondada (com animação quando o total ainda não é conhecido).</summary>
internal sealed class FlatProgress : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private double _value;
    private bool _indeterminate;
    private float _phase;

    public FlatProgress()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Color.White;
        _timer.Tick += (_, _) =>
        {
            _phase = (_phase + 0.012f) % 1.3f;
            Invalidate();
        };
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public double Value
    {
        get => _value;
        set
        {
            if (Math.Abs(_value - value) < 0.01) return;
            _value = value;
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Indeterminate
    {
        get => _indeterminate;
        set
        {
            if (_indeterminate == value) return;
            _indeterminate = value;
            _timer.Enabled = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int r = Height / 2;
        var track = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Card.Rounded(track, r))
        using (var b = new SolidBrush(Color.FromArgb(226, 232, 240)))
            g.FillPath(b, path);
        Rectangle fill;
        if (_indeterminate)
        {
            int w = Width / 4;
            int x = (int)((_phase - 0.3f) * Width);
            fill = Rectangle.Intersect(new Rectangle(x, 0, w, Height - 1), track);
        }
        else
        {
            fill = new Rectangle(0, 0, (int)((Width - 1) * Math.Clamp(_value, 0, 100) / 100.0), Height - 1);
        }
        if (fill.Width < 2) return;
        using var fpath = Card.Rounded(fill, Math.Min(r, fill.Width / 2));
        using var fb = new SolidBrush(MainForm.Blue);
        g.FillPath(fb, fpath);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
