using System.Linq;

using Apache.Calcite.Cosmos.Facts.Saturation;

namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    /// <summary>
    /// Legality read off the IR alone, never off S's answer: which conjuncts S is asked (spec §5.2).
    /// </summary>
    internal static class RenderingFamily
    {

        /// <summary>
        /// Whether S owns a conjunct: it holds no opaque term, and no comparison of a <c>UUID</c> cast with a parameter,
        /// anywhere within it. No list of shapes: within the family S's Unproven is the answer (O2), so since the switch
        /// (h15) S owns every reading the loader makes — a type test, a <c>CASE</c>, a truth value, an affix, a call, a pair,
        /// an element and, since 3B's switch, a comparison with a parameter among them. An opaque term, which S has no
        /// reading of, stays the translator's for good.
        /// </summary>
        /// <remarks>
        /// A <c>UUID</c> cast compared with a parameter stays the translator's, with the whole conjunct holding it, until S
        /// reads a <c>UUID</c> (h26): a bridge, legality read off the IR's syntax, which the translator's stored writer makes
        /// sound by spelling one value one way. <c>UUID</c> alone: a <c>DATE</c> or <c>TIMESTAMP</c> cast compared with a
        /// parameter is S's, which declines it, having no reading of the cast.
        /// </remarks>
        public static bool Owns(SqlPredicate conjunct) => conjunct.Subterms.All(term => term switch
        {
            SqlPredicate.Opaque => false,
            SqlPredicate.Compare { Left: SqlValue.Cast { Target: "UUID" }, Right: SqlValue.Parameter } => false,
            SqlPredicate.Compare { Left: SqlValue.Parameter, Right: SqlValue.Cast { Target: "UUID" } } => false,
            SqlPredicate.Compare c => Owns(c.Left) && Owns(c.Right),
            SqlPredicate.In i => Owns(i.Value),
            SqlPredicate.IsNull n => Owns(n.Value),
            SqlPredicate.IsDefined d => Owns(d.Value),
            SqlPredicate.TypeTest t => Owns(t.Value),
            SqlPredicate.Affix a => Owns(a.Value),
            _ => true,
        });

        /// <summary>Whether a value holds no opaque term in a <c>CASE</c>'s conditions, anywhere within it.</summary>
        static bool Owns(SqlValue value) => value switch
        {
            SqlValue.Cast c => Owns(c.Value),
            SqlValue.DecimalCast d => Owns(d.Value),
            SqlValue.Box b => Owns(b.Value),
            SqlValue.Call c => c.Operands.All(Owns),
            SqlValue.Case c => c.Conditions.All(Owns) && c.Arms.All(Owns),
            _ => true,
        };

        /// <summary>The reading a type test's row is keyed by, whatever reads its path: what it asks is the document's kind (<c>Calcite.TypeTestsAreTheirBodies</c>).</summary>
        public const string TypeTest = "type test";

        /// <summary>The reading a presence test's row is keyed by, whatever reads its path: what it asks is whether the document holds the path.</summary>
        public const string PresenceTest = "presence test";

        /// <summary>A reading's reader as the vocabulary's analysis names it; <c>null</c> for a call, a literal and a parameter.</summary>
        internal static string? ReaderOf(SqlValue value) => value switch
        {
            SqlValue.Text => PredicateAtom.TextReader,
            SqlValue.Raw { Column: { } column } => PredicateAtom.RawIn(column),
            SqlValue.Raw => PredicateAtom.RawReader,
            SqlValue.Typed t => PredicateAtom.TypedReader(t.Type),
            SqlValue.Query => PredicateAtom.QueryReader,
            SqlValue.Cast c => ReaderOf(c.Value) is { } inner ? PredicateAtom.CastReader(c.Target, inner) : null,
            _ => null,
        };

    }

}
