using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Rendering;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning.Stage3
{

    /// <summary>
    /// Branch-only, deleted at b16: the declines the spec's §8.3 names for row C2, each with the kind the owner's standing
    /// decisions give it (the spec's §16), restored from 3A's names by push (<c>504d52bb^</c>) as names by item. A
    /// correctness fix stands on "technical accuracy first" (2026-10-22), Q3 (2026-11-03), "a filter Calcite fails on every
    /// row fails as Calcite fails it" (2026-11-08) and the rule that an unprovable push's decline is a correctness fix; the
    /// emulator's rule is the owner's cut (66824eba), now a missing row; request units are a decline with no correctness
    /// reason the spec names by item; and a push kept on the translator is one 3B lists and leaves (item 13). A decision
    /// holds only for the shape it names: a push no item names is open, <see cref="WhereTriage.Closable"/>.
    /// </summary>
    internal static class OwnerDecisions
    {

        internal const string CorrectnessFix = "correctness-fix decline", EmulatorRule = "Emulator decline", RequestUnits = "request-unit decline",
            Kept = "kept on the translator";

        const string Production = nameof(RenderingSet.Production), Emulator = nameof(RenderingSet.Emulator);

        /// <summary>One item of the spec's §8.3: its number, its name, its kind and its cause.</summary>
        internal sealed record Decision(string Item, string Name, string Kind, string Cause);

        static readonly Decision VariantOrdering = new("1", "a VARIANT ordering against a parameter", CorrectnessFix,
            "Calcite fails to compile it, and param:VARIANT has no reader kind, so no pair forms (2026-11-08)");

        static readonly Decision VariantEquality = new("2", "a VARIANT equality with a parameter", CorrectnessFix,
            "through Calcite's own driver the bind sends the value as it came, which the service compares where Calcite keeps no row (2026-10-22)");

        static readonly Decision AnyEquality = new("2", "an ANY equality with a parameter", RequestUnits, "param:ANY has no reader kind, and pairing it needs ANY's per-pair grid, unmeasured");

        static readonly Decision IntegerSum = new("3", "an integer sum compared with a parameter", CorrectnessFix, "Calcite wraps an integer's arithmetic in its type and the service never does (Q3)");

        static readonly Decision Double = new("4", "a DOUBLE comparison with a parameter over a path that may hold an integer past 2^53", CorrectnessFix,
            "Calcite's column reads the stored integer's double where the service compares the integer itself (2026-10-22)");

        static readonly Decision Real = new("7", "a REAL comparison with a parameter", CorrectnessFix,
            "Calcite compares floats where the service compares the double it is sent, and no claim says how they meet (2026-10-22)");

        static readonly Decision EmulatorOrdering = new("6", "a text ordering against a parameter under Emulator", EmulatorRule,
            "the emulator's stored order has no bound row, so no anchor: the owner's cut (66824eba)");

        static readonly Decision KeptAnchored = new("10", "an anchored ordering inside a conjunct the translator keeps", RequestUnits,
            "the translator refuses an anchored verdict from the switch");

        static readonly Decision KeptSafeCast = new("13", "a stored date's SAFE_CAST or TRY_CAST compared with a parameter", Kept,
            "opaque and the translator's, wrong at a month's last day, left to 3C");

        static readonly Decision DateCastFifteen = new("15", "a DATE or TIMESTAMP cast of a stored date compared with a parameter under =, <>, <=, > or IN", CorrectnessFix,
            "the cast reads day 00 as the month before's last day, which the stored text compares as itself (2026-10-22)");

        static readonly Decision DateCastSixteen = new("16", "the same casts under < and >=", RequestUnits,
            "today's text agrees with Calcite there, and S has no reading of the cast to prove it with until 3C's range");

        static readonly Decision Collection = new("18", "an array, multiset, map or row ordering against a parameter", CorrectnessFix,
            "sent bound to the Java collection Calcite holds, which no row says how the service orders (a row's bind fails by name where Calcite's plan fails as well)");

        /// <summary>Every item, for the report.</summary>
        internal static readonly IReadOnlyList<Decision> Items =
            [VariantOrdering, VariantEquality, AnyEquality, IntegerSum, Double, EmulatorOrdering, Real, KeptAnchored, KeptSafeCast, DateCastFifteen, DateCastSixteen, Collection];

        static readonly string[] Orderings = ["op:<", "op:<=", "op:>", "op:>="];

        static readonly string[] Equalities = ["op:=", "op:<>"];

        /// <summary>The item of §8.3 that names a push's shape, read off its class, its tags and its set, or <c>null</c>.</summary>
        internal static Decision? Of(TranslatorCensus.Push push)
        {
            var tags = push.Classes.ToHashSet();
            bool Ordered() => Orderings.Any(tags.Contains);
            bool Equated() => Equalities.Any(tags.Contains);
            bool Typed(params string[] types) => types.Any(t => tags.Contains("param:" + t));

            if (push.Class == TranslatorCensus.DateCastFifteen)
                return DateCastFifteen;
            if (push.Class == TranslatorCensus.DateCastSixteen)
                return DateCastSixteen;
            if (push.Class == TranslatorCensus.SafeDateCast)
                return KeptSafeCast;
            if (Typed("ARRAY", "MULTISET", "MAP", "ROW") && Ordered())
                return Collection;
            if (Typed("VARIANT"))
                return Ordered() ? VariantOrdering : Equated() ? VariantEquality : null;
            if (Typed("ANY") && Equated())
                return AnyEquality;
            if (tags.Contains("integer sum"))
                return IntegerSum;
            if (Typed("REAL"))
                return Real;
            if (Typed("DOUBLE", "FLOAT"))
                return Double;
            if (push.Set == Emulator && Typed("CHAR", "VARCHAR") && Ordered())
                return EmulatorOrdering;
            if (push.Set == Production && push.Comparisons > 0 && tags.Contains("opaque"))
                return KeptAnchored;
            return null;
        }

    }

}
