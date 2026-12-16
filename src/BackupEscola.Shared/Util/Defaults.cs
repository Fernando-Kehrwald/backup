namespace BackupEscola.Shared.Util;

/// <summary>Listas padrão de extensões e exclusões. Todas são editáveis nas configurações do servidor.</summary>
public static class Defaults
{
    public static readonly Dictionary<string, string[]> ExtensionCategories = new()
    {
        ["Documentos"] =
        [
            "doc", "docx", "docm", "dot", "dotx", "dotm", "rtf", "odt", "ott", "fodt", "wpd", "wps", "pages",
            "pdf", "xps", "oxps", "epub", "mobi", "txt", "md", "csv", "tsv", "log", "tex", "pub", "one", "onepkg", "vsd", "vsdx",
        ],
        ["Planilhas"] = ["xls", "xlsx", "xlsm", "xlsb", "xlt", "xltx", "xltm", "ods", "ots", "fods", "numbers"],
        ["Apresentações"] = ["ppt", "pptx", "pptm", "pps", "ppsx", "pot", "potx", "odp", "otp", "fodp", "key", "sxi"],
        ["LibreOffice/Outros escritório"] = ["odg", "otg", "odf", "odb", "sxw", "sxc", "sxd", "mdb", "accdb", "pst", "ost", "eml", "msg"],
        ["Imagens"] =
        [
            "jpg", "jpeg", "jpe", "jfif", "png", "gif", "bmp", "dib", "tif", "tiff", "webp", "heic", "heif", "avif", "ico", "svg", "psd", "ai", "eps",
            "cdr", "xcf", "raw", "cr2", "cr3", "nef", "arw", "dng", "orf", "rw2", "emf", "wmf",
        ],
        ["Vídeos"] =
        [
            "mp4", "m4v", "avi", "mkv", "mov", "wmv", "flv", "webm", "mpg", "mpeg", "m2ts", "mts", "ts", "3gp", "3g2", "vob", "ogv", "f4v", "asf",
            "wlmp", "mswmm", "prproj", "veg", "kdenlive",
        ],
        ["Áudio"] = ["mp3", "wav", "wma", "aac", "m4a", "flac", "ogg", "oga", "opus", "mid", "midi", "aif", "aiff", "amr", "aup", "aup3"],
        ["Compactados"] = ["zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "xz", "iso", "cab"],
        ["Projetos e programas"] =
        [
            "sb", "sb2", "sb3", "ggb", "ino", "fzz", "py", "ipynb", "java", "c", "cpp", "h", "cs", "js", "html", "htm", "css", "php", "sql",
            "dwg", "dxf", "skp", "blend", "stl", "obj", "3mf", "gcode", "mmap", "xmind", "kdbx", "notebook", "flipchart", "gsp", "cmap", "drawio",
        ],
    };

    public static List<string> AllExtensions() =>
        ExtensionCategories.Values.SelectMany(x => x).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static readonly Dictionary<string, string> ExtToCategory = BuildExtMap();

    private static Dictionary<string, string> BuildExtMap()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in ExtensionCategories)
            foreach (var e in kv.Value)
                d.TryAdd(e, kv.Key);
        return d;
    }

    public static string CategoryOf(string path)
    {
        string ext = Path.GetExtension(path).TrimStart('.');
        return ExtToCategory.TryGetValue(ext, out var c) ? c : "Outros";
    }

    /// <summary>Nomes de pastas sempre ignorados dentro dos perfis.</summary>
    public static List<string> ExcludedDirNames() =>
    [
        "AppData", "Application Data", "Local Settings", "$Recycle.Bin", "System Volume Information",
        ".cache", ".nuget", ".gradle", ".m2", "MicrosoftEdgeBackups", "IntelGraphicsProfiles", "OneDriveTemp",
        "Temporary Internet Files", "INetCache",
    ];

    /// <summary>Arquivos sempre ignorados.</summary>
    public static List<string> ExcludedFilePatterns() =>
    [
        "ntuser.dat*", "ntuser.ini", "ntuser.pol", "usrclass.dat*", "desktop.ini", "thumbs.db", "ehthumbs.db",
        "~$*", "*.tmp", "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log*", "*.bkpart", "IconCache.db",
    ];

    /// <summary>Pastas da raiz dos discos ignoradas na varredura complementar.</summary>
    public static readonly string[] SystemRootDirs =
    [
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information",
        "Recovery", "PerfLogs", "MSOCache", "$WINDOWS.~BT", "$Windows.~WS", "$WinREAgent", "Windows.old", "Config.Msi",
        "Intel", "AMD", "NVIDIA", "Drivers", "OneDriveTemp", "$SysReset", "$GetCurrent", "ESD", "Users", "Documents and Settings",
        "inetpub", "boot", "EFI", "hp", "SWSetup", "Dell", "Lenovo", "Acer", "Asus", "Positivo", "Program Files (Arm)", "XboxGames",
        "Temp", "Tmp", "Windows10Upgrade", "found.000", "$AV_ASW",
    ];
}
