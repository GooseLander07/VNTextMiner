using System;
using System.IO;
using System.Text.Json;
using OverlayApp.Models;

namespace OverlayApp.Services
{
    public static class ConfigService
    {
        private static string ConfigPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VNTextMiner",
            "config.json");

        public static AppConfig Current { get; private set; } = new AppConfig();

        public static void Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    Current = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                    if (Current.LookupWidth == 480) Current.LookupWidth = 640;
                    MigrateAnkiModel(Current);
                    MigrateGameProfile(Current);
                }
            }
            catch
            {
                // If load fails, stick to defaults
                Current = new AppConfig();
            }
        }

        internal static void MigrateGameProfile(AppConfig config)
        {
            config.GameProfiles ??= new();
            if (config.GameProfiles.Count != 0 || config.GameRegion == null || string.IsNullOrWhiteSpace(config.GameProcess))
                return;
            config.GameProfiles.Add(new GameProfile
            {
                ProcessName = config.GameProcess, Title = config.GameTitle, ExecutablePath = config.GameExecutablePath,
                Region = config.GameRegion, FreezeAfterCapture = config.FreezeAfterCapture
            });
        }

        internal static void MigrateAnkiModel(AppConfig config)
        {
            config.AnkiDeckModels ??= new(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(config.AnkiDeck) && !string.IsNullOrWhiteSpace(config.AnkiModel) &&
                config.AnkiModel != VocabularyCard.ModelName)
                config.AnkiDeckModels.TryAdd(config.AnkiDeck, config.AnkiModel);
            config.AnkiModel = "";
        }

        internal static string GetAnkiModel(string deck) =>
            Current.AnkiDeckModels.TryGetValue(deck, out var model) && !string.IsNullOrWhiteSpace(model)
                ? model : VocabularyCard.ModelName;

        internal static void SetAnkiModel(string deck, string model)
        {
            if (model == VocabularyCard.ModelName) Current.AnkiDeckModels.Remove(deck);
            else Current.AnkiDeckModels[deck] = model;
            Save();
        }

        public static void Save()
        {
            try
            {
                // Ensure directory exists
                string? dir = Path.GetDirectoryName(ConfigPath);
                if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ConfigPath, json);
            }
            catch { /* Ignore save errors for now */ }
        }
    }
}
