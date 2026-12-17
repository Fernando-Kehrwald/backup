using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using BackupEscola.ServerCore;

namespace BackupEscola.Servidor;

public partial class App : Application
{
    private Mutex? _mutex;

    public static JobManager Manager { get; private set; } = null!;
    public static Database Database { get; private set; } = null!;
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BackupEscola");

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    /// <summary>Garante que nenhuma janela fique maior que a tela (notebooks com 1366x768 ou menos).</summary>
    private static void FitToScreen(Window w)
    {
        if (w.WindowState != WindowState.Normal) return;
        var area = SystemParameters.WorkArea;
        bool changed = false;
        if (w.ActualWidth > area.Width)
        {
            w.MinWidth = Math.Min(w.MinWidth, area.Width);
            w.Width = area.Width;
            changed = true;
        }
        if (w.ActualHeight > area.Height)
        {
            w.MinHeight = Math.Min(w.MinHeight, area.Height);
            w.Height = area.Height;
            changed = true;
        }
        if (changed || w.Left < area.Left || w.Top < area.Top || w.Left + w.ActualWidth > area.Right || w.Top + w.ActualHeight > area.Bottom)
        {
            double width = Math.Min(w.ActualWidth, area.Width), height = Math.Min(w.ActualHeight, area.Height);
            if (changed) { width = w.Width; height = double.IsNaN(w.Height) ? height : Math.Min(w.Height, area.Height); }
            w.Left = Math.Max(area.Left, Math.Min(w.Left, area.Right - width));
            w.Top = Math.Max(area.Top, Math.Min(w.Top, area.Bottom - height));
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) => FitToScreen((Window)o)));
        _mutex = new Mutex(true, @"Global\BackupEscola.Servidor", out bool first);
        if (!first)
        {
            MessageBox.Show("O Servidor do Backup Escola já está aberto neste computador.", "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => LogCrash(ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            LogCrash(ev.Exception);
            ev.SetObserved();
        };

        try
        {
            Directory.CreateDirectory(DataDir);
            Database = new Database(Path.Combine(DataDir, "servidor.db"));
            Manager = new JobManager(Database);
            ApplyArguments(e.Args);
            Manager.StartListening();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            MessageBox.Show("Não foi possível iniciar o servidor:\n\n" + ex.Message, "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        // mantém o computador central acordado enquanto o servidor estiver aberto
        try { SetThreadExecutionState(0x80000000 | 0x00000001); } catch { }

        var w = new MainWindow();
        MainWindow = w;
        w.Show();
    }

    /// <summary>Argumentos opcionais: --destino "E:\BACKUPS" define a pasta de destino.</summary>
    private static void ApplyArguments(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!args[i].Equals("--destino", StringComparison.OrdinalIgnoreCase) && !args[i].Equals("/destino", StringComparison.OrdinalIgnoreCase)) continue;
            string folder = args[i + 1].Trim().Trim('"');
            if (folder.Length == 0) continue;
            Directory.CreateDirectory(folder);
            var s = Manager.Settings;
            s.DestinationRoot = folder;
            Manager.SaveSettings(s);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (Manager != null) Manager.DisposeAsync().AsTask().Wait(3000);
            Database?.Dispose();
        }
        catch
        {
        }
        try { SetThreadExecutionState(0x80000000); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        MessageBox.Show("Ocorreu um erro inesperado:\n\n" + e.Exception.Message + "\n\nO servidor continua funcionando. Detalhes em " + Path.Combine(DataDir, "erros.log"),
            "Backup Escola", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    public static void LogCrash(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(Path.Combine(DataDir, "erros.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\r\n\r\n");
        }
        catch
        {
        }
    }
}
