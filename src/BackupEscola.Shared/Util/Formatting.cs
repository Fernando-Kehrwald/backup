using System.Globalization;

namespace BackupEscola.Shared.Util;

public static class Fmt
{
    public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Bytes(long bytes)
    {
        if (bytes < 0) return "—";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes} B" : v.ToString(v >= 100 ? "0" : "0.0", PtBr) + " " + units[u];
    }

    public static string Speed(double bytesPerSecond)
        => bytesPerSecond <= 0 ? "—" : Bytes((long)bytesPerSecond) + "/s";

    public static string Number(long n) => n.ToString("N0", PtBr);

    public static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.Zero) return "—";
        if (t.TotalSeconds < 60) return $"{(int)t.TotalSeconds} s";
        if (t.TotalMinutes < 60) return $"{(int)t.TotalMinutes} min {t.Seconds:00} s";
        return $"{(int)t.TotalHours} h {t.Minutes:00} min";
    }

    public static string DurationLong(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return $"{(int)Math.Max(1, t.TotalSeconds)} segundos";
        if (t.TotalHours < 1) return $"{(int)Math.Round(t.TotalMinutes)} minutos";
        return $"{(int)t.TotalHours} h {t.Minutes:00} min";
    }

    public static string DateTime(DateTime dt) => dt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", PtBr);

    public static string FolderDate(DateTime dt) => dt.ToLocalTime().ToString("dd-MM-yyyy_HH-mm", PtBr);

    public static string Percent(double p) => p < 0 ? "—" : p.ToString("0", PtBr) + "%";
}
