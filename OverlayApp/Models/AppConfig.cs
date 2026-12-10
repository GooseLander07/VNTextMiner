using System.Collections.Generic;

namespace OverlayApp.Models
{
    public class AppConfig
    {
        public string AnkiDeck { get; set; } = "";
        public string AnkiModel { get; set; } = "";
        public Dictionary<string, string> AnkiDeckModels { get; set; } = new(System.StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, string>> SavedMappings { get; set; } = new Dictionary<string, Dictionary<string, string>>();

        public double WindowTop { get; set; } = 100;
        public double WindowLeft { get; set; } = 100;
        public double WindowWidth { get; set; } = 800;
        public double WindowHeight { get; set; } = 700;
        public bool IsPaused { get; set; } = false;
        public bool ShowJlptIndicators { get; set; } = true;
        public string GameProcess { get; set; } = "";
        public string GameExecutablePath { get; set; } = "";
        public string GameTitle { get; set; } = "";
        public DialogueRegion? GameRegion { get; set; }
        public List<GameProfile> GameProfiles { get; set; } = new();
        public bool ShortcutsConfigured { get; set; }
        public HotkeyBinding ToggleOverlay { get; set; } = new(3, 0x77);
        public HotkeyBinding RedrawRegion { get; set; } = new(3, 0x78);
        public HotkeyBinding FreezeCapture { get; set; } = new(3, 0x79);
        public bool FreezeAfterCapture { get; set; }
        public bool LightLookup { get; set; }
        public double LookupWidth { get; set; } = 640;
        public double LookupFontSize { get; set; } = 17;
        public bool ShowLookupContext { get; set; } = true;
        public bool ShowExamples { get; set; } = true;
        public bool UnderlineHover { get; set; }
        public bool AlwaysUnderlineJlpt { get; set; }
        public int OcrIntervalMs { get; set; } = 350;
    }

    public record DialogueRegion(double X, double Y, double Width, double Height);
    public sealed class GameProfile
    {
        public string ExecutablePath { get; set; } = "";
        public string ProcessName { get; set; } = "";
        public string Title { get; set; } = "";
        public DialogueRegion? Region { get; set; }
        public bool FreezeAfterCapture { get; set; }
    }
    public record HotkeyBinding(uint Modifiers, uint Key);
}
