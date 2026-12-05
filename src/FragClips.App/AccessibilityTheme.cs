using System.Windows;
using System.Windows.Media;

namespace FragClips.App;

/// <summary>Follow the user's Windows contrast setting without changing that setting.</summary>
internal static class AccessibilityTheme
{
    private static readonly Dictionary<string, object> Originals = [];
    public static void Apply(ResourceDictionary resources, bool highContrast)
    {
        string[] backgrounds = ["Canvas", "SidebarSurface", "Sidebar", "Card", "CardElevated", "Input", "InputHover", "MediaSurface", "MediaOverlay", "PillSurface", "LivePillSurface", "HoverSurface", "CalloutSurface", "DisabledSurface", "DangerHoverSurface", "CloseHover"];
        string[] foregrounds = ["Text", "Muted", "Placeholder", "Positive", "Warning", "Danger", "RecDot"];
        string[] borders = ["Line", "LineSubtle", "LivePillBorder", "ScrollThumb", "ScrollThumbHover", "PrimaryBorder", "SelectionBorder"];
        void Set(string key, Brush value)
        {
            if (!Originals.ContainsKey(key) && resources.Contains(key)) Originals[key] = resources[key];
            if (highContrast) resources[key] = value;
            else if (Originals.TryGetValue(key, out var original)) resources[key] = original;
        }
        foreach (var key in backgrounds) Set(key, SystemColors.WindowBrush);
        foreach (var key in foregrounds) Set(key, SystemColors.WindowTextBrush);
        foreach (var key in borders) Set(key, SystemColors.WindowTextBrush);
        foreach (var key in new[] { "Accent", "BrandViolet", "Purple" }) Set(key, SystemColors.HighlightBrush);
        foreach (var key in new[] { "SelectionSurface", "HighlightSurface" }) Set(key, SystemColors.WindowBrush);
        foreach (var key in new[] { "PrimaryGradient", "PrimaryGradientHover" }) Set(key, SystemColors.HighlightBrush);
        Set("PrimaryText", SystemColors.HighlightTextBrush);
        Set("DisabledText", SystemColors.GrayTextBrush);
    }
}
