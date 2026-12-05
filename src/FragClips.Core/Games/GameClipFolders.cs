using System.Security.Cryptography;

namespace FragClips.Core.Games;

public static class GameClipFolders
{
    public static string FolderName(string? gameName)
    {
        var clean = new string((gameName ?? "").Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray());
        clean = string.Join(' ', clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        if (clean.Length == 0) clean = "Capturas manuales";
        var stem = clean.Split('.')[0];
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && "123456789¹²³".Contains(stem[3]))) clean = "_" + clean;
        if (clean.Length > 80)
            clean = clean[..70].TrimEnd(' ', '.') + "-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(clean)))[..8].ToLowerInvariant();
        return clean;
    }

    public static string DirectoryFor(string root, string? gameName)
    {
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Selecciona una carpeta de clips absoluta.");
        var fullRoot = Path.GetFullPath(root);
        var boundary = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        var result = Path.GetFullPath(Path.Combine(fullRoot, FolderName(gameName)));
        if (!result.StartsWith(boundary, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Carpeta de juego fuera del destino.");
        return result;
    }
}
