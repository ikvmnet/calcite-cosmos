using System.Collections.Generic;

using Apache.Calcite.Cosmos.Facts.Saturation;

namespace Apache.Calcite.Cosmos.Facts
{

    /// <summary>
    /// The kind of value a parameter of each SQL type is sent as, a constant of the bind (3B): an integer type's a long, an
    /// approximate type's a double, a character type's a string, <c>BOOLEAN</c>'s a boolean, and none for any other type.
    /// What the service compares a stored value with where a statement names a parameter's slot, which the rendering graph's
    /// leaf reads (<c>ServiceLeaf</c>) and nothing under <c>Facts</c> may ask the bind itself; a test holds the bind to it.
    /// </summary>
    /// <remarks>
    /// The bind converts the data context's value to the parameter's type as Calcite's generated code does, whichever driver
    /// bound it (<c>Calcite.AParameterIsConvertedToItsTypeWhenRead</c>), so what it sends of a slot of one of these types is a
    /// value of the type, in that kind: what Calcite compares is what the service is sent. A slot carrying a stored form is
    /// sent as that form's spelling, a string, whatever its type, which no slot of the rendering graph's carries. "None" says
    /// nothing of what the bind sends a slot of another type: the rendering graph places no comparison of one, so binds none.
    /// </remarks>
    internal static class ParameterValueKinds
    {

        /// <summary>A whole number, as a long.</summary>
        public const string Long = "long";

        /// <summary>A number, as a double.</summary>
        public const string Double = "double";

        /// <summary>A string.</summary>
        public const string String = "string";

        /// <summary>A boolean.</summary>
        public const string Boolean = "boolean";

        /// <summary>Each SQL type a parameter of which is sent as a kind of value, by the name Calcite gives the type.</summary>
        public static IReadOnlyDictionary<string, string> ByType { get; } = new Dictionary<string, string>
        {
            ["TINYINT"] = Long,
            ["SMALLINT"] = Long,
            ["INTEGER"] = Long,
            ["BIGINT"] = Long,
            ["FLOAT"] = Double,
            ["REAL"] = Double,
            ["DOUBLE"] = Double,
            ["CHAR"] = String,
            ["VARCHAR"] = String,
            ["BOOLEAN"] = Boolean,
        };

        /// <summary>The kind of value a parameter of a SQL type is sent as, or <c>null</c> for a type of none.</summary>
        public static string? Of(string type) => ByType.TryGetValue(type, out var kind) ? kind : null;

        /// <summary>
        /// The kind of value what a reading reads is sent as where the reading is a parameter's (<c>param:T</c>,
        /// <see cref="PredicateAtom.ParameterReader"/>), its type's; <c>null</c> for any other reading, whose value is
        /// stored, not sent.
        /// </summary>
        public static string? SentBy(string reader) => PredicateAtom.ParameterTypeOf(reader) is { } type ? Of(type) : null;

    }

}
