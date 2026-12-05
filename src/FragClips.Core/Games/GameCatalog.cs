namespace FragClips.Core.Games;

public sealed record GameProfile(string Name, string Executable);
public sealed record GameIdentity(ulong Window, uint ProcessId, string Executable);

/// <summary>Recognition is explicit. A large/fullscreen window alone is never a game.</summary>
public static class GameCatalog
{
    private static readonly Dictionary<string,string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        // Call of Duty (HQ / BO6 / MWIII / MWII / Warzone / legacy PC titles)
        ["cod.exe"]="Call of Duty",
        ["cod22-cod.exe"]="Call of Duty: Modern Warfare II",
        ["cod23-cod.exe"]="Call of Duty: Modern Warfare III",
        ["cod24-cod.exe"]="Call of Duty: Black Ops 6",
        ["sp22-cod.exe"]="Call of Duty: Modern Warfare II",
        ["mp22-cod.exe"]="Call of Duty: Modern Warfare II",
        ["sp23-cod.exe"]="Call of Duty: Modern Warfare III",
        ["mp23-cod.exe"]="Call of Duty: Modern Warfare III",
        ["sp24-cod.exe"]="Call of Duty: Black Ops 6",
        ["mp24-cod.exe"]="Call of Duty: Black Ops 6",
        ["ModernWarfare.exe"]="Call of Duty: Modern Warfare",
        ["BlackOpsColdWar.exe"]="Call of Duty: Black Ops Cold War",
        ["Vanguard.exe"]="Call of Duty: Vanguard",
        ["BlackOps4.exe"]="Call of Duty: Black Ops 4",
        ["BlackOps3.exe"]="Call of Duty: Black Ops III",

        // Shooters & competitive titles
        ["cs2.exe"]="Counter-Strike 2", ["dota2.exe"]="Dota 2", ["r5apex.exe"]="Apex Legends",
        ["VALORANT-Win64-Shipping.exe"]="VALORANT", ["FortniteClient-Win64-Shipping.exe"]="Fortnite",
        ["RocketLeague.exe"]="Rocket League", ["Overwatch.exe"]="Overwatch",
        ["League of Legends.exe"]="League of Legends", ["RainbowSix.exe"]="Rainbow Six Siege",
        ["RainbowSix_Vulkan.exe"]="Rainbow Six Siege", ["RainbowSix_DX12.exe"]="Rainbow Six Siege",
        ["Marvel-Win64-Shipping.exe"]="Marvel Rivals", ["TslGame.exe"]="PUBG: BATTLEGROUNDS",
        ["BF2042.exe"]="Battlefield 2042", ["bfv.exe"]="Battlefield V", ["bf1.exe"]="Battlefield 1",
        ["EscapeFromTarkov.exe"]="Escape from Tarkov", ["HaloInfinite.exe"]="Halo Infinite",
        ["destiny2.exe"]="Destiny 2", ["DeltaForceClient-Win64-Shipping.exe"]="Delta Force",
        ["Discovery.exe"]="THE FINALS", ["XDefiant.exe"]="XDefiant", ["RustClient.exe"]="Rust",
        ["Warframe.x64.exe"]="Warframe",

        // Open world, RPG & sports
        ["GTA5.exe"]="Grand Theft Auto V", ["GTA5_Enhanced.exe"]="Grand Theft Auto V Enhanced",
        ["RDR2.exe"]="Red Dead Redemption 2", ["Cyberpunk2077.exe"]="Cyberpunk 2077",
        ["eldenring.exe"]="Elden Ring", ["witcher3.exe"]="The Witcher 3",
        ["bg3.exe"]="Baldur's Gate 3", ["bg3_dx11.exe"]="Baldur's Gate 3",
        ["Minecraft.Windows.exe"]="Minecraft", ["RobloxPlayerBeta.exe"]="Roblox",
        ["DeadByDaylight-Win64-Shipping.exe"]="Dead by Daylight", ["helldivers2.exe"]="Helldivers 2",
        ["Diablo IV.exe"]="Diablo IV", ["Wow.exe"]="World of Warcraft",
        ["FC25.exe"]="EA SPORTS FC 25", ["FC24.exe"]="EA SPORTS FC 24",
        ["ForzaHorizon5.exe"]="Forza Horizon 5", ["GenshinImpact.exe"]="Genshin Impact",
        ["Palworld-Win64-Shipping.exe"]="Palworld", ["PathOfExile2.exe"]="Path of Exile 2",
        ["PathOfExileSteam.exe"]="Path of Exile", ["PathOfExile.exe"]="Path of Exile"
    };
    public static bool IsKnownExecutableName(string fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && Known.ContainsKey(fileName);
    public static string? KnownNameForFileName(string fileName) =>
        string.IsNullOrWhiteSpace(fileName) ? null : Known.GetValueOrDefault(fileName);
    public static string? Recognize(string executable, IReadOnlyList<GameProfile> profiles)
    {
        if (!Path.IsPathFullyQualified(executable)) return null;
        var full = Path.GetFullPath(executable);
        var custom = profiles.FirstOrDefault(p => string.Equals(Path.GetFullPath(p.Executable),full,StringComparison.OrdinalIgnoreCase));
        return custom?.Name ?? Known.GetValueOrDefault(Path.GetFileName(full));
    }
    public static void Validate(GameProfile profile)
    {
        if(string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length>100 || !Path.IsPathFullyQualified(profile.Executable)
            || !string.Equals(Path.GetExtension(profile.Executable),".exe",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("El perfil requiere un nombre y la ruta absoluta de un ejecutable .exe.");
    }
}

/// <summary>Two consecutive observations avoid switching on transient windows.</summary>
public sealed class GameActivationGate
{
    private GameIdentity? previous;
    public bool Observe(GameIdentity? candidate)
    {
        var ready=candidate is not null && candidate==previous;
        previous=candidate;
        return ready;
    }
    public void Reset()=>previous=null;
}
