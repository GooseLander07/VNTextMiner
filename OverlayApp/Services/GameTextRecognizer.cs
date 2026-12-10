using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using Rect = System.Windows.Rect;

namespace OverlayApp.Services
{
    internal record GameLine(SentenceEntry Sentence, IReadOnlyList<Rect> WordBounds,
        bool IsVertical, double RuleEdge, double RuleGap, float Confidence = 1);
    internal record GameFrame(string Fingerprint, IReadOnlyList<GameLine>? Lines, string Text = "", byte[]? Screenshot = null);

    internal sealed class GameTextRecognizer : IDisposable
    {
        private readonly Lazy<OcrEngine> _windows = new(CreateWindowsEngine);
        private readonly Lazy<PaddleGameOcr?> _paddle;
        private bool _paddleFailed;
        private byte[]? _lastAnalyzedPixels;
        private string? _lastAnalyzedFingerprint;
        private Rectangle[] _stableTextAreas = Array.Empty<Rectangle>();
        private long _lastAnalysisAt;

        public GameTextRecognizer()
        {
            _paddle = new Lazy<PaddleGameOcr?>(() =>
            {
                try { return new PaddleGameOcr(Path.Combine(AppContext.BaseDirectory, "OcrModels")); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    TypeInitializationException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
                    System.Text.Json.JsonException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
                {
                    System.Diagnostics.Trace.TraceWarning("Bundled OCR unavailable: {0}", error.Message);
                    return null;
                }
            });
        }

        private static OcrEngine CreateWindowsEngine()
        {
            var japanese = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(language =>
                language.LanguageTag.Equals("ja", StringComparison.OrdinalIgnoreCase) ||
                language.LanguageTag.StartsWith("ja-", StringComparison.OrdinalIgnoreCase));
            return (japanese == null ? null : OcrEngine.TryCreateFromLanguage(japanese))
                ?? throw new InvalidOperationException("Bundled OCR is unavailable. Install Japanese OCR in Windows Language & region settings.");
        }

        public async Task<GameFrame?> ReadAsync(Rectangle bounds, Rectangle gameBounds, string? previous, string? previousText,
            TextAnalyzer? analyzer, JapaneseLookup? lookup, bool watchForNewDialogue)
        {
            using var captured = WindowFactory.Capture(bounds);
            if (captured == null) return null;

            var pixels = ReadPixels(captured);
            var fingerprint = Convert.ToHexString(SHA256.HashData(pixels));
            if (fingerprint == previous) return new GameFrame(fingerprint, null);

            // Read the dialogue and its reference image from the same frame.
            using var gameImage = gameBounds != bounds && gameBounds.Contains(bounds) ? WindowFactory.Capture(gameBounds) : null;
            var localBounds = new Rectangle(bounds.X - gameBounds.X, bounds.Y - gameBounds.Y, bounds.Width, bounds.Height);
            using var dialogue = gameImage?.Clone(localBounds, PixelFormat.Format32bppRgb);
            if (dialogue != null)
            {
                pixels = ReadPixels(dialogue);
                fingerprint = Convert.ToHexString(SHA256.HashData(pixels));
                if (fingerprint == previous) return new GameFrame(fingerprint, null);
            }
            var source = dialogue ?? captured;
            if (watchForNewDialogue && previous != null && previous == _lastAnalyzedFingerprint &&
                Environment.TickCount64 - _lastAnalysisAt < 1350 && OnlySmallChangesOutsideText(pixels, source.Width))
                return new GameFrame(previous, null);

            var lines = await ReadBitmapAsync(source, analyzer, lookup);
            _lastAnalyzedPixels = pixels;
            _lastAnalyzedFingerprint = fingerprint;
            _lastAnalysisAt = Environment.TickCount64;
            _stableTextAreas = lines.SelectMany(line => line.WordBounds)
                .Where(box => !box.IsEmpty)
                .Select(box => Rectangle.FromLTRB((int)Math.Floor(box.Left) - 4, (int)Math.Floor(box.Top) - 4,
                    (int)Math.Ceiling(box.Right) + 4, (int)Math.Ceiling(box.Bottom) + 4)).ToArray();

            string text = string.Join("\n", lines.Select(line => line.Sentence.Text));
            var screenshot = gameImage ?? (gameBounds == bounds ? captured : null);
            byte[]? reference = screenshot != null && text.Length > 0 && text != previousText
                ? ScreenCaptureService.EncodeJpeg(screenshot) : null;
            return new GameFrame(fingerprint, lines, text, reference);
        }

        private bool OnlySmallChangesOutsideText(byte[] pixels, int width)
        {
            if (_lastAnalyzedPixels == null || _lastAnalyzedPixels.Length != pixels.Length || _stableTextAreas.Length == 0)
                return false;
            int height = pixels.Length / 4 / width;
            int budget = Math.Max(4, width * height / 450);
            for (int y = 0; y < height; y += 3)
            for (int x = 0; x < width; x += 3)
            {
                int offset = (y * width + x) * 4;
                int difference = Math.Abs(pixels[offset] - _lastAnalyzedPixels[offset]) +
                    Math.Abs(pixels[offset + 1] - _lastAnalyzedPixels[offset + 1]) +
                    Math.Abs(pixels[offset + 2] - _lastAnalyzedPixels[offset + 2]);
                if (difference < 48) continue;
                if (--budget < 0 || _stableTextAreas.Any(area => area.Contains(x, y))) return false;
            }
            return true;
        }

        internal async Task<List<GameLine>> ReadBitmapAsync(Bitmap source, TextAnalyzer? analyzer, JapaneseLookup? lookup,
            bool windowsOnly = false)
        {
            PaddleGameOcr? paddle = windowsOnly || _paddleFailed ? null : _paddle.Value;
            if (paddle != null)
            {
                try { return ReadPaddle(source, paddle, analyzer, lookup); }
                catch (Exception error) when (error is IOException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
                {
                    _paddleFailed = true;
                    System.Diagnostics.Trace.TraceWarning("Bundled OCR failed: {0}", error.Message);
                }
            }

            double scale = Math.Min(2, (double)OcrEngine.MaxImageDimension / Math.Max(source.Width, source.Height));
            int width = Math.Max(1, (int)(source.Width * scale));
            int height = Math.Max(1, (int)(source.Height * scale));
            double scaleX = (double)source.Width / width, scaleY = (double)source.Height / height;
            var original = Resize(source, width, height, InterpolationMode.HighQualityBicubic);
            var windowsLines = await ReadLinesAsync(original, width, height, scaleX, scaleY, analyzer, lookup);
            var windowsQuality = MeasureText(windowsLines);
            if (windowsQuality.Japanese == 0 || windowsQuality.UnmatchedKatakana > 0)
            {
                var contrast = Resize(source, width, height, InterpolationMode.NearestNeighbor);
                EnhanceContrast(contrast);
                var alternate = await ReadLinesAsync(contrast, width, height, scaleX, scaleY, analyzer, lookup);
                if (PreferAlternate(windowsLines, alternate)) return alternate;
            }
            return windowsLines;
        }

        private static List<GameLine> ReadPaddle(Bitmap source, PaddleGameOcr paddle, TextAnalyzer? analyzer, JapaneseLookup? lookup)
        {
            var lines = MapPaddle(paddle.Read(source), analyzer, lookup);
            var quality = MeasureText(lines);
            if (lines.Count > 0 && quality.UnmatchedKatakana == 0 && lines.All(line => line.Confidence >= 0.78f))
                return lines;

            using var contrast = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppRgb);
            var pixels = ReadPixels(source);
            EnhanceContrast(pixels);
            var data = contrast.LockBits(new Rectangle(0, 0, contrast.Width, contrast.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
            finally { contrast.UnlockBits(data); }
            var alternate = MapPaddle(paddle.Read(contrast), analyzer, lookup);
            return PreferAlternate(lines, alternate) ? alternate : lines;
        }

        private static bool PreferAlternate(List<GameLine> original, List<GameLine> alternate)
        {
            if (original.Count == 0) return alternate.Count > 0;
            if (alternate.Count == 0) return false;
            var quality = MeasureText(original);
            var next = MeasureText(alternate);
            return next.Japanese >= Math.Max(1, quality.Japanese - 1) &&
                (next.Score > quality.Score || next.Score == quality.Score &&
                    alternate.Average(line => line.Confidence) > original.Average(line => line.Confidence) + 0.04);
        }

        private static List<GameLine> MapPaddle(List<DetectedDialogue> detected, TextAnalyzer? analyzer, JapaneseLookup? lookup)
        {
            var lines = new List<GameLine>(detected.Count);
            foreach (var line in detected)
                if (MapLine(line, analyzer, lookup) is { } mapped) lines.Add(mapped);
            return lines;
        }

        private async Task<List<GameLine>> ReadLinesAsync(byte[] pixels, int width, int height,
            double scaleX, double scaleY, TextAnalyzer? analyzer, JapaneseLookup? lookup)
        {
            using var image = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(pixels),
                BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
            var result = await _windows.Value.RecognizeAsync(image);
            var lines = new List<GameLine>();
            foreach (var line in result.Lines)
            {
                var fragments = line.Words.Select(word => new OcrFragment(word.Text, new Rect(
                    word.BoundingRect.X * scaleX, word.BoundingRect.Y * scaleY,
                    word.BoundingRect.Width * scaleX, word.BoundingRect.Height * scaleY))).ToArray();
                var recognized = MapLine(new DetectedDialogue(fragments), analyzer, lookup);
                if (recognized != null) lines.Add(recognized);
            }
            return lines;
        }

        private static (int Japanese, int UnmatchedKatakana, int Score) MeasureText(List<GameLine> lines)
        {
            int japanese = 0;
            int unmatched = 0;
            foreach (var line in lines)
            {
                japanese += line.Sentence.Text.Count(c =>
                    KatakanaText.IsLetter(c) || c is >= 'ぁ' and <= 'ゖ' or >= '\u3400' and <= '\u9fff');
                unmatched += line.Sentence.Tokens.Where(token => token.UnmatchedKatakana).Sum(token => token.Surface.Length);
            }
            return (japanese, unmatched, japanese - unmatched);
        }

        internal static byte[] Resize(Bitmap source, int width, int height, InterpolationMode mode)
        {
            if (width == source.Width && height == source.Height &&
                (source.PixelFormat == PixelFormat.Format32bppRgb || source.PixelFormat == PixelFormat.Format32bppArgb))
                return ReadPixels(source);
            using var resized = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            using var graphics = Graphics.FromImage(resized);
            graphics.InterpolationMode = mode;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(source, 0, 0, width, height);
            return ReadPixels(resized);
        }

        private static void EnhanceContrast(byte[] pixels)
        {
            var histogram = new int[256];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte luminance = (byte)((29 * pixels[i] + 150 * pixels[i + 1] + 77 * pixels[i + 2]) >> 8);
                pixels[i] = luminance;
                histogram[luminance]++;
            }
            int discard = pixels.Length / 4 / 1000;
            int low = 0, high = 255, count = 0;
            while (low < 255 && (count += histogram[low]) <= discard) low++;
            count = 0;
            while (high > 0 && (count += histogram[high]) <= discard) high--;
            int range = Math.Max(24, high - low);
            for (int i = 0; i < pixels.Length; i += 4)
                pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)Math.Clamp((pixels[i] - low) * 255 / range, 0, 255);
        }

        private static byte[] ReadPixels(Bitmap image)
        {
            var area = new Rectangle(0, 0, image.Width, image.Height);
            var data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                int rowLength = image.Width * 4;
                var pixels = new byte[rowLength * image.Height];
                if (data.Stride == rowLength)
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                else
                    for (int y = 0; y < image.Height; y++)
                        Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * rowLength, rowLength);
                return pixels;
            }
            finally { image.UnlockBits(data); }
        }

        private static GameLine? MapLine(DetectedDialogue line, TextAnalyzer? analyzer, JapaneseLookup? lookup)
        {
            var text = new StringBuilder();
            var spans = new List<(int Start, int Length, Rect Bounds, float Confidence)>();
            string previous = "";
            foreach (var word in line.Fragments)
            {
                string value = KatakanaText.Normalize(word.Text);
                if (value.Length == 0) continue;
                if (line.Vertical == null && previous.Length > 0 && IsLatinWordEdge(previous[^1]) && IsLatinWordEdge(value[0]))
                    text.Append(' ');
                spans.Add((text.Length, value.Length, word.Bounds, word.Confidence));
                text.Append(value);
                previous = value;
            }

            string sentenceText = KatakanaText.NormalizeLineDashes(text.ToString());
            if (string.IsNullOrWhiteSpace(sentenceText)) return null;
            var firstBox = spans[0].Bounds;
            var lastBox = spans[^1].Bounds;
            double dx = Math.Abs(lastBox.Left + lastBox.Right - firstBox.Left - firstBox.Right);
            double dy = Math.Abs(lastBox.Top + lastBox.Bottom - firstBox.Top - firstBox.Bottom);
            bool vertical = line.Vertical ?? (spans.Count > 1 ? dy > dx * 1.25 && dy > firstBox.Height :
                spans[0].Length > 1 && firstBox.Height > firstBox.Width * 1.6);
            double ruleEdge = spans.Max(span => vertical ? span.Bounds.Right : span.Bounds.Bottom);
            var sizes = spans.Select(span => vertical ? span.Bounds.Width : span.Bounds.Height).Order().ToArray();
            double ruleGap = Math.Clamp(sizes[sizes.Length / 2] * 0.12, 2, 6);
            var tokens = lookup?.Tokenize(sentenceText, analyzer) ?? analyzer?.Analyze(sentenceText) ?? new List<Token>();
            var hiraganaCorrections = lookup?.GroupSplitHiragana(sentenceText, tokens);

            var areas = new List<Rect>(tokens.Count);
            int firstSpan = 0;
            foreach (var token in tokens)
            {
                var area = Rect.Empty;
                double confidence = 0;
                int characters = 0;
                int end = token.Start + token.Surface.Length;
                while (firstSpan < spans.Count && spans[firstSpan].Start + spans[firstSpan].Length <= token.Start)
                    firstSpan++;
                for (int i = firstSpan; i < spans.Count && spans[i].Start < end; i++)
                {
                    var span = spans[i];
                    int from = Math.Max(token.Start, span.Start) - span.Start;
                    int to = Math.Min(end, span.Start + span.Length) - span.Start;
                    double start = (double)from / span.Length;
                    double stop = (double)to / span.Length;
                    confidence += span.Confidence * (to - from);
                    characters += to - from;
                    var box = span.Bounds;
                    var piece = vertical
                        ? new Rect(box.X, box.Y + box.Height * start, box.Width, box.Height * (stop - start))
                        : new Rect(box.X + box.Width * start, box.Y, box.Width * (stop - start), box.Height);
                    area.Union(piece);
                }
                areas.Add(characters > 0 && confidence / characters >= 0.65 ? area : Rect.Empty);
            }

            // Map the captured glyphs first, then update text offsets for lookup and Anki.
            StringBuilder? corrected = null;
            int adjustment = 0;
            foreach (var token in tokens)
            {
                token.Start += adjustment;
                string? spelling = hiraganaCorrections?.GetValueOrDefault(token);
                if (spelling == null && token.KatakanaRun && token.OriginalForm.Length == token.Surface.Length &&
                    KatakanaText.RepairLookalike(token.Surface) == token.OriginalForm)
                    spelling = token.OriginalForm;
                if (spelling == null) continue;
                corrected ??= new StringBuilder(sentenceText);
                corrected.Remove(token.Start, token.Surface.Length).Insert(token.Start, spelling);
                adjustment += spelling.Length - token.Surface.Length;
                token.Surface = spelling;
            }

            return new GameLine(new SentenceEntry
            {
                Text = corrected?.ToString() ?? sentenceText,
                Tokens = new ObservableCollection<Token>(tokens)
            }, areas, vertical, ruleEdge, ruleGap, line.Confidence);
        }

        private static bool IsLatinWordEdge(char c) => char.IsAsciiLetterOrDigit(c);

        public void Dispose()
        {
            if (_paddle.IsValueCreated) _paddle.Value?.Dispose();
        }
    }
}
