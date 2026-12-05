using System.Text.Json;
using FragClips.Core.Games;
using FragClips.Core.Input;

namespace FragClips.Infrastructure;

public sealed record AutomationSettings(int Version, bool Enabled, Shortcut SaveShortcut, GameProfile[] Games)
{
    public static AutomationSettings Default => new(1, false, Shortcut.SaveDefault, []);

    public void Validate()
    {
        if (Version != 1 || SaveShortcut is null || Games is null || Games.Length > 200)
            throw new InvalidDataException("Configuración de juegos inválida.");
        SaveShortcut.Validate();
        foreach (var game in Games)
        {
            if (game is null) throw new InvalidDataException("Perfil vacío.");
            GameCatalog.Validate(game);
        }
        if (Games.Select(g => Path.GetFullPath(g.Executable)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Games.Length)
            throw new InvalidDataException("Perfiles duplicados.");
    }
}

public static class AutomationSettingsFile
{
    public static AutomationSettings Load(string path)
    {
        if (!File.Exists(path)) return AutomationSettings.Default;
        if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException("Configuración de juegos demasiado grande.");
        var settings = JsonSerializer.Deserialize<AutomationSettings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Configuración vacía.");
        settings.Validate();
        return settings;
    }

    public static void Save(string path, AutomationSettings settings)
    {
        settings.Validate();
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(settings));
    }
}
