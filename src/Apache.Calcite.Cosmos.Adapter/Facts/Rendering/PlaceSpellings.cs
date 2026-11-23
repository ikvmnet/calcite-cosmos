using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

using Eggnog;

namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    /// <summary>
    /// A place's spelling and the paths a form over it may read: a path's or a computed place's is itself, and a pair's
    /// (h11) the two it compares, written as a JSON array, which no path's or call's spelling begins with. Writing and
    /// reading text; it decides nothing.
    /// </summary>
    internal static class PlaceSpellings
    {

        static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>A pair's spelling, of its left place's and its right's.</summary>
        public static string Of(string left, string right) => JsonSerializer.Serialize<string[]>([left, right], Relaxed);

        /// <summary>
        /// A parameter's place's spelling (3B), by its ordinal: <c>?0</c>, which no path's, call's or pair's spelling is, and
        /// a form over it reads the parameter's value.
        /// </summary>
        public static string Parameter(long ordinal) => "?" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// A parameter's anchor place's spelling (3B), by its ordinal: <c>?0!</c>, the parameter's read where only an anchor
        /// may be bound, which a form over it reads as the parameter's value too.
        /// </summary>
        public static string Anchor(long ordinal) => Parameter(ordinal) + "!";

        /// <summary>Whether a spelling is an anchor place's (<see cref="Anchor"/>).</summary>
        public static bool IsAnchor(string? spelling) => spelling is ['?', .., '!'];

        /// <summary>
        /// The ordinal a parameter's place's spelling or its anchor place's names (<see cref="Parameter"/>,
        /// <see cref="Anchor"/>), and whether it is the anchor's; <c>null</c> for any other spelling.
        /// </summary>
        public static (long Ordinal, bool Anchor)? ParameterOf(string? spelling) =>
            spelling is ['?', .. var rest] && (IsAnchor(spelling) ? rest[..^1] : rest) is { Length: > 0 } digits && digits.All(char.IsAsciiDigit)
                && long.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ordinal)
                ? (ordinal, IsAnchor(spelling))
                : null;

        /// <summary>A pair's two places, or <c>null</c> for any other spelling.</summary>
        public static (string Left, string Right)? Sides(string spelling) =>
            spelling.StartsWith('[') && JsonSerializer.Deserialize<string[]>(spelling) is [var left, var right] ? (left, right) : null;

        /// <summary>The spellings a form over the place may read: a pair's two, or the place's own.</summary>
        public static ValueSet<string> Set(string spelling) => Sides(spelling) is (var left, var right) ? ValueSet.Of(left, right) : ValueSet.Of(spelling);

    }

}
