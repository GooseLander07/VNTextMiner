using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OverlayApp.Services
{
    internal sealed class OcrHistory(string path)
    {
        private string ImageDirectory => Path.Combine(Path.GetDirectoryName(path)!, "images");
        internal static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VNTextMiner", "History", "ocr.jsonl");

        internal List<SentenceEntry> Load()
        {
            var entries = new List<SentenceEntry>();
            if (!File.Exists(path)) return entries;
            foreach (string line in File.ReadLines(path))
            {
                try
                {
                    var item = JsonSerializer.Deserialize<Capture>(line);
                    if (item != null && !string.IsNullOrWhiteSpace(item.Text))
                        entries.Add(new SentenceEntry
                        {
                            Text = item.Text,
                            Source = item.Source,
                            CapturedAt = item.CapturedAt,
                            ScreenshotPath = Guid.TryParseExact(item.Image, "N", out Guid image)
                                ? Path.Combine(ImageDirectory, image.ToString("N") + ".jpg") : null
                        });
                }
                catch (JsonException) { }
            }
            return entries;
        }

        internal void Append(SentenceEntry entry)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string? imageId = null;
            Exception? imageError = null;
            if (entry.Screenshot is { Length: > 0 } jpeg)
            {
                try
                {
                    Directory.CreateDirectory(ImageDirectory);
                    imageId = Guid.NewGuid().ToString("N");
                    var imagePath = Path.Combine(ImageDirectory, imageId + ".jpg");
                    File.WriteAllBytes(imagePath, jpeg);
                    entry.ScreenshotPath = imagePath;
                    entry.Screenshot = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    imageId = null;
                    imageError = ex;
                }
            }
            string line = JsonSerializer.Serialize(new Capture(entry.Text, entry.Source, entry.CapturedAt, imageId));
            // Separate the new record from any incomplete tail left by an interruption.
            using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(file);
            if (file.Length > 0) writer.WriteLine();
            writer.Write(line);
            if (imageError != null) throw new IOException("The dialogue was saved, but its screenshot could not be stored.", imageError);
        }

        private record Capture(string Text, string Source, DateTimeOffset CapturedAt, string? Image = null);
    }
}
