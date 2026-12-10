using System.Text;

namespace OverlayApp.Services
{
    internal static class KatakanaText
    {
        internal static bool IsLetter(char value) =>
            value is >= 'ァ' and <= 'ヺ' or 'ヽ' or 'ヾ' || value is >= 'ｦ' and <= 'ﾝ' and not 'ｰ';

        internal static bool IsMark(char value) => value is 'ー' or 'ｰ' or '\u3099' or '\u309a' or 'ﾞ' or 'ﾟ';

        internal static bool IsDash(char value) => value is '-' or '−' or '‐' or '–' or '—' or '―' or '─' or '－';

        internal static bool IsLongVowelDash(string text, int index) =>
            IsDash(text[index]) && index > 0 && index + 1 < text.Length &&
            (IsLetter(text[index - 1]) || IsMark(text[index - 1])) &&
            (IsLetter(text[index + 1]) || index > 1 && IsLetter(text[index - 2]) && char.IsDigit(text[index + 1]));

        internal static string NormalizeLineDashes(string text) => string.Create(text.Length, text, static (result, source) =>
        {
            for (int i = 0; i < result.Length; i++) result[i] = IsLongVowelDash(source, i) ? 'ー' : source[i];
        });

        internal static char KatakanaLookalike(char value) => value switch
        {
            '二' => 'ニ', '口' => 'ロ', '力' => 'カ', '工' => 'エ', '夕' => 'タ',
            '八' => 'ハ', '卜' => 'ト', 'へ' => 'ヘ', 'べ' => 'ベ', 'ぺ' => 'ペ',
            _ => value
        };

        internal static string Normalize(string text)
        {
            var result = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char value = text[i];
                if (value is >= 'ｦ' and <= 'ﾟ')
                {
                    int start = i;
                    while (i + 1 < text.Length && text[i + 1] is >= 'ｦ' and <= 'ﾟ') i++;
                    result.Append(text[start..(i + 1)].Normalize(NormalizationForm.FormKC));
                }
                else if (IsLongVowelDash(text, i))
                    result.Append('ー');
                else
                    result.Append(value);
            }
            return result.ToString().Normalize(NormalizationForm.FormC);
        }

        internal static string? RepairLookalike(string term)
        {
            if (term.Length < 4) return null;
            int correction = -1;
            for (int i = 0; i < term.Length; i++)
            {
                char value = term[i];
                if (IsLetter(value) || IsMark(value)) continue;
                if (correction >= 0 || KatakanaLookalike(value) == value) return null;
                correction = i;
            }
            return correction < 0 ? null :
                term[..correction] + KatakanaLookalike(term[correction]) + term[(correction + 1)..];
        }
    }
}
