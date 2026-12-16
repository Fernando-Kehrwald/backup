using BackupEscola.ClientCore;

namespace BackupEscola.Cliente;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Global\BackupEscola.Cliente", out bool first);
        if (!first)
        {
            MessageBox.Show("O Cliente do Backup Escola já está aberto neste computador.", "Backup Escola", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => e.SetObserved();

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(ResolveServerArgument(args)));
    }

    /// <summary>
    /// IP do servidor: argumento da linha de comando ("Cliente.exe 192.168.0.10" ou "--servidor 192.168.0.10")
    /// ou arquivo "servidor.txt" ao lado do executável (útil no pendrive). Sem nada = descoberta automática.
    /// </summary>
    private static string? ResolveServerArgument(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].Trim();
            if ((a.Equals("--servidor", StringComparison.OrdinalIgnoreCase) || a.Equals("/servidor", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length)
                return args[i + 1].Trim();
            if (!a.StartsWith('-') && !a.StartsWith('/')) return a;
        }
        try
        {
            string file = Path.Combine(AppContext.BaseDirectory, "servidor.txt");
            if (File.Exists(file))
            {
                string? line = File.ReadAllLines(file).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
                if (!string.IsNullOrEmpty(line)) return line;
            }
        }
        catch
        {
        }
        return null;
    }

    private static void LogCrash(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "BackupEscola");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "cliente-erros.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\r\n\r\n");
        }
        catch
        {
        }
    }

    internal static WindowsEnvironment CreateEnvironment(Action<string> log) => new(log);
}
