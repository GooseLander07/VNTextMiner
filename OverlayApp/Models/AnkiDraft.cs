using System;

namespace OverlayApp.Models
{
    internal sealed class AnkiDraft(MiningContext context)
    {
        internal string Dialogue { get; private set; } = context.Sentence.Text;
        internal int Start { get; private set; } = context.Start;
        internal int Length { get; private set; } = context.Length;
        internal bool HasHighlight => Start >= 0 && Length > 0 && Start + Length <= Dialogue.Length;

        internal void Edit(string text)
        {
            if (Dialogue == text) return;
            if (HasHighlight)
            {
                int prefix = 0;
                while (prefix < Dialogue.Length && prefix < text.Length && Dialogue[prefix] == text[prefix]) prefix++;
                if (prefix < Start + Length)
                {
                    int suffix = 0;
                    while (suffix < Dialogue.Length - prefix && suffix < text.Length - prefix &&
                        Dialogue[^(suffix + 1)] == text[^(suffix + 1)]) suffix++;
                    if (Start >= Dialogue.Length - suffix)
                        Start += text.Length - Dialogue.Length;
                    else
                    {
                        string target = Dialogue.Substring(Start, Length);
                        int location = text.IndexOf(target, StringComparison.Ordinal);
                        if (location < 0 || text.IndexOf(target, location + 1, StringComparison.Ordinal) >= 0)
                            Length = 0;
                        else
                            Start = location;
                    }
                }
            }
            Dialogue = text;
        }

        internal void Highlight(int start, int length)
        {
            if (start < 0 || length == 0 || start + length > Dialogue.Length ||
                string.IsNullOrWhiteSpace(Dialogue.Substring(start, length))) return;
            Start = start;
            Length = length;
        }
    }

    internal record AnkiPreviewEdits(string Dialogue, int Start, int Length, string Meaning, bool UsePreset);
}
