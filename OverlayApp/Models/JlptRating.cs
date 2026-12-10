using System;
using System.Collections.Generic;
using System.Linq;

namespace OverlayApp.Models
{
    internal record JlptRating(IReadOnlyList<int> Levels, string Source)
    {
        internal int Level => Levels.Count == 1 ? Levels[0] : 0;
        internal string Label => "JLPT " + string.Join(" / ", Levels.Select(level => $"N{level}"));
        internal static JlptRating From(IEnumerable<int> levels, string source) =>
            new(levels.Distinct().OrderBy(level => level).ToArray(), source);
    }
}
