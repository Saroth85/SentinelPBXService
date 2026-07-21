namespace SentinelPbx.Service;

/// <summary>
/// Risoluzione robusta di path relativi: prova la CWD, poi risale dalla directory dei binari
/// (BaseDirectory) cercando il file. Utile perché `dotnet run --project ...` non normalizza
/// la CWD, quindi lo stesso path relativo può risolvere in due punti diversi a seconda di
/// come è stato avviato il processo.
/// </summary>
internal static class PathResolver
{
    /// <summary>
    /// Restituisce il primo path esistente tra: path assoluto/relativo alla CWD,
    /// oppure combinazioni con directory antenate di AppContext.BaseDirectory (fino a 6 livelli).
    /// Se nessuno esiste, restituisce il path originale (lasciando al chiamante la decisione).
    /// </summary>
    public static string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        if (Path.IsPathRooted(path) && File.Exists(path)) return path;

        // 1) relativo alla CWD del processo
        var fromCwd = Path.GetFullPath(path);
        if (File.Exists(fromCwd)) return fromCwd;

        // 2) risalgo dagli output di build fino alla root del repo
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++)
        {
            var candidate = Path.GetFullPath(Path.Combine(dir.FullName, path));
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        return path;
    }
}
