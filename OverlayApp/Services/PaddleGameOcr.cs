using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.Json;
using Rect = System.Windows.Rect;

namespace OverlayApp.Services
{
    internal record OcrFragment(string Text, Rect Bounds, float Confidence = 1);
    internal record DetectedDialogue(IReadOnlyList<OcrFragment> Fragments, bool? Vertical = null, float Confidence = 1);

    internal sealed class PaddleGameOcr : IDisposable
    {
        private const int RecognitionHeight = 48;
        private readonly InferenceSession _detector;
        private readonly InferenceSession _recognizer;
        private readonly string[] _characters;

        public PaddleGameOcr(string modelDirectory)
        {
            var alphabet = JsonSerializer.Deserialize<string[]>(File.ReadAllText(
                Path.Combine(modelDirectory, "small-rec-characters.json")))
                ?? throw new InvalidDataException("The OCR character list is empty.");
            _characters = new[] { "" }.Concat(alphabet).Append(" ").ToArray();
            using var options = new SessionOptions
            {
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
                InterOpNumThreads = 1
            };
            _detector = new InferenceSession(Path.Combine(modelDirectory, "small-det.onnx"), options);
            try { _recognizer = new InferenceSession(Path.Combine(modelDirectory, "small-rec.onnx"), options); }
            catch { _detector.Dispose(); throw; }
        }

        public List<DetectedDialogue> Read(Bitmap image)
        {
            var lines = new List<DetectedDialogue>();
            foreach (var box in Detect(image))
            {
                bool vertical = box.Height > box.Width * 1.6;
                using var crop = image.Clone(box, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                if (vertical) crop.RotateFlip(RotateFlipType.Rotate270FlipNone);
                var line = Recognize(crop, box, vertical);
                if (line != null) lines.Add(line);
            }
            return lines;
        }

        private IReadOnlyList<Rectangle> Detect(Bitmap image)
        {
            double scale = Math.Min(2, 960d / Math.Max(image.Width, image.Height));
            int width = Math.Max(32, (int)Math.Round(image.Width * scale / 32) * 32);
            int height = Math.Max(32, (int)Math.Round(image.Height * scale / 32) * 32);
            var resized = GameTextRecognizer.Resize(image, width, height, InterpolationMode.HighQualityBicubic);
            var input = new DenseTensor<float>(new[] { 1, 3, height, width });
            FillTensor(input, resized, width, height, detector: true);
            using var output = _detector.Run(new[] { NamedOnnxValue.CreateFromTensor(_detector.InputNames[0], input) });
            var map = output[0].AsTensor<float>();
            int mapWidth = map.Dimensions[^1], mapHeight = map.Dimensions[^2];
            var boxes = FindBoxes(map.ToArray(), mapWidth, mapHeight, image.Size);
            return boxes.OrderBy(box => box.Height > box.Width * 1.6 ? -box.Right : box.Top)
                .ThenBy(box => box.Left).Take(24).ToArray();
        }

        private static List<Rectangle> FindBoxes(float[] scores, int width, int height, Size source)
        {
            var boxes = new List<Rectangle>();
            var pending = new Queue<int>();
            for (int start = 0; start < scores.Length; start++)
            {
                if (scores[start] < 0.2f) continue;
                int left = start % width, right = left, top = start / width, bottom = top;
                float sum = scores[start];
                int count = 1;
                scores[start] = 0;
                pending.Enqueue(start);
                while (pending.TryDequeue(out int index))
                {
                    int x = index % width, y = index / width;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                    if (x > 0) Visit(index - 1);
                    if (x + 1 < width) Visit(index + 1);
                    if (y > 0) Visit(index - width);
                    if (y + 1 < height) Visit(index + width);
                }
                if (count < 12 || sum / count < 0.4f || right - left < 3 || bottom - top < 3) continue;
                int padding = Math.Max(2, (int)Math.Round(Math.Min(right - left, bottom - top) * 0.48));
                int x0 = Math.Max(0, (left - padding) * source.Width / width);
                int y0 = Math.Max(0, (top - padding) * source.Height / height);
                int x1 = Math.Min(source.Width, (right + padding + 1) * source.Width / width);
                int y1 = Math.Min(source.Height, (bottom + padding + 1) * source.Height / height);
                if (x1 - x0 >= 6 && y1 - y0 >= 6) boxes.Add(Rectangle.FromLTRB(x0, y0, x1, y1));

                void Visit(int neighbor)
                {
                    float score = scores[neighbor];
                    if (score < 0.2f) return;
                    scores[neighbor] = 0;
                    pending.Enqueue(neighbor);
                    sum += score;
                    count++;
                }
            }
            return boxes;
        }

        private DetectedDialogue? Recognize(Bitmap crop, Rectangle box, bool vertical)
        {
            int contentWidth = Math.Clamp((int)Math.Ceiling(crop.Width * (double)RecognitionHeight / crop.Height), 1, 3200);
            int width = Math.Max(48, (contentWidth + 7) / 8 * 8);
            var pixels = GameTextRecognizer.Resize(crop, contentWidth, RecognitionHeight, InterpolationMode.HighQualityBicubic);
            var input = new DenseTensor<float>(new[] { 1, 3, RecognitionHeight, width });
            FillTensor(input, pixels, contentWidth, RecognitionHeight, detector: false,
                invert: HasDarkBackground(pixels, contentWidth));
            using var output = _recognizer.Run(new[] { NamedOnnxValue.CreateFromTensor(_recognizer.InputNames[0], input) });
            var predictions = output[0].AsTensor<float>();
            int classes = predictions.Dimensions[^1], steps = predictions.Dimensions[^2];
            if (classes != _characters.Length && classes != _characters.Length - 1)
                throw new InvalidDataException("The OCR model and character list do not match.");
            var scores = predictions.ToArray();
            var glyphs = new List<(int Id, int First, int Last, float Confidence)>();
            int previous = 0;
            for (int step = 0; step < steps && (step + 0.5) * width / steps <= contentWidth; step++)
            {
                var row = scores.AsSpan(step * classes, classes);
                int best = 0;
                for (int i = 1; i < classes; i++)
                    if (row[i] > row[best]) best = i;
                if (best != 0)
                {
                    if (best != previous) glyphs.Add((best, step, step, row[best]));
                    else
                    {
                        var last = glyphs[^1];
                        glyphs[^1] = (best, last.First, step, Math.Max(last.Confidence, row[best]));
                    }
                }
                previous = best;
            }
            if (glyphs.Count == 0) return null;

            double positionScale = (vertical ? box.Height : box.Width) * (double)width / (steps * contentWidth);
            var fragments = new List<OcrFragment>(glyphs.Count);
            for (int i = 0; i < glyphs.Count; i++)
            {
                var glyph = glyphs[i];
                double start = i == 0 ? glyph.First - 0.5 : (glyph.First + glyphs[i - 1].Last + 1) / 2d;
                double end = i == glyphs.Count - 1 ? glyph.Last + 1.5 : (glyph.Last + glyphs[i + 1].First + 1) / 2d;
                double length = vertical ? box.Height : box.Width;
                start = Math.Clamp(start * positionScale, 0, length);
                end = Math.Clamp(end * positionScale, start, length);
                var bounds = vertical ? new Rect(box.Left, box.Top + start, box.Width, end - start)
                    : new Rect(box.Left + start, box.Top, end - start, box.Height);
                fragments.Add(new OcrFragment(_characters[glyph.Id], bounds, glyph.Confidence));
            }
            return new DetectedDialogue(fragments, vertical, glyphs.Average(glyph => glyph.Confidence));
        }

        private static bool HasDarkBackground(byte[] pixels, int width)
        {
            int sum = 0;
            for (int x = 0; x < width; x++)
            {
                int first = x * 4;
                int last = ((RecognitionHeight - 1) * width + x) * 4;
                sum += pixels[first] + pixels[first + 1] + pixels[first + 2] +
                    pixels[last] + pixels[last + 1] + pixels[last + 2];
            }
            return sum < width * 6 * 112;
        }

        private static void FillTensor(DenseTensor<float> tensor, byte[] bgra, int width, int height,
            bool detector, bool invert = false)
        {
            var buffer = tensor.Buffer.Span;
            int stride = tensor.Dimensions[^1];
            int plane = stride * height;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int source = (y * width + x) * 4;
                    int destination = y * stride + x;
                    float blue = bgra[source] / 255f, green = bgra[source + 1] / 255f, red = bgra[source + 2] / 255f;
                    if (invert) (blue, green, red) = (1 - blue, 1 - green, 1 - red);
                    buffer[destination] = detector ? (blue - 0.485f) / 0.229f : blue * 2 - 1;
                    buffer[plane + destination] = detector ? (green - 0.456f) / 0.224f : green * 2 - 1;
                    buffer[2 * plane + destination] = detector ? (red - 0.406f) / 0.225f : red * 2 - 1;
                }
            }
        }

        public void Dispose()
        {
            _detector.Dispose();
            _recognizer.Dispose();
        }
    }
}
