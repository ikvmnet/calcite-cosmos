using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    /// <summary>
    /// The filters S's rules apply, named so that each renders by name in <c>Rule.ToString()</c> and the order test can
    /// read what a rule tests. None reads a table; each decides a property of the values it is handed, and the forms' only
    /// by their structure.
    /// </summary>
    internal static class RenderingPrimitives
    {

        /// <summary>Whether two sets of function keys share one (G6): a call's keys meeting those Calcite answers null over.</summary>
        public static Primitive<ValueSet<FunctionKey>, ValueSet<FunctionKey>, bool> Overlaps { get; } =
            Primitive.Create<ValueSet<FunctionKey>, ValueSet<FunctionKey>, bool>("overlaps", (a, b) => a.Intersect(b).IsEmpty == false);

        /// <summary>
        /// A literal is a whole number of a class, read exactly (G6): what a spelling that asks a class of an operand needs of
        /// it, which a number held approximately, whose place no bound reads, never is.
        /// </summary>
        public static Primitive<FunctionValueClass, string, bool> WholeOfClass { get; } = Primitive.Create<FunctionValueClass, string, bool>("whole-of-class", (a, c) =>
            JsonValues.TryNumberOf(c, out var n) && n == decimal.Truncate(n) && FunctionValueClasses.Holds(a, c));

        /// <summary>
        /// Calcite's fold by a function, by the name its rows are filed under, leaves a text as it is (G6): the call on the one
        /// value, evaluated as Calcite does (<see cref="RenderingImage.Evaluate"/>); never where C# cannot say Calcite's answer.
        /// </summary>
        public static Primitive<string, string, bool> FoldsToItself { get; } = Primitive.Create<string, string, bool>("folds-to-itself", (function, text) =>
            RenderingImage.Evaluate(function, [JsonValues.Of(text)]) == JsonValues.Of(text));

        /// <summary>
        /// What a parameter's place holds (3B): the kinds of value its type holds and SQL's null, within its type's range.
        /// Assembles a value from the two rows the rule hands it; it decides nothing.
        /// </summary>
        public static Primitive<ValueSet<string>, PathValues, PathValues> ParamValues { get; } = Primitive.Create<ValueSet<string>, PathValues, PathValues>("param-values", (kinds, range) =>
            PathValues.Meet(PathValues.OfKinds(kinds.Add(JsonValues.NullType)), range));

        /// <summary>
        /// The characters a parameter's place may hold (3B): every band but those its set sends no string holding, where its
        /// type's kinds hold a string, and none where they hold none, an empty row the pair's product still reads.
        /// </summary>
        public static Primitive<ValueSet<string>, ValueSet<string>, ValueSet<string>, ValueSet<string>> ParamChars { get; } =
            Primitive.Create<ValueSet<string>, ValueSet<string>, ValueSet<string>, ValueSet<string>>("param-chars", (kinds, all, unsendable) =>
                kinds.Contains(JsonValues.StringType) ? ValueSet.From(all.Where(band => unsendable.Contains(band) == false)) : ValueSet<string>.Empty);

        /// <summary>
        /// The characters an anchor place may hold (3B): its parameter's, but each class that is one of the bands cut or lies
        /// within one (<c>within</c>, a class and the band it lies within). Assembles a value from the rows the rule hands it;
        /// it decides nothing.
        /// </summary>
        public static Primitive<ValueSet<string>, ValueSet<string>, ValueSet<(string, string)>, ValueSet<string>> AnchorChars { get; } =
            Primitive.Create<ValueSet<string>, ValueSet<string>, ValueSet<(string, string)>, ValueSet<string>>("anchor-chars", (chars, cut, within) =>
                ValueSet.From(chars.Where(c => cut.Contains(c) == false && within.Any(w => w.Item1 == c && cut.Contains(w.Item2)) == false)));

        /// <summary>Every truth of the first set is in the second.</summary>
        public static Primitive<Truths, Truths, bool> TruthsWithin { get; } = Primitive.Create<Truths, Truths, bool>("truths-within", (a, b) => (a & ~b) == Truths.None);

        /// <summary>Every outcome of the first set is in the second.</summary>
        public static Primitive<ServiceOutcomes, ServiceOutcomes, bool> OutcomesWithin { get; } =
            Primitive.Create<ServiceOutcomes, ServiceOutcomes, bool>("outcomes-within", (a, b) => (a & ~b) == ServiceOutcomes.None);

        /// <summary>A set of classes holds one: the existential over cells.</summary>
        public static Primitive<ValueSet<CellClass>, bool> SetNonempty { get; } = Primitive.Create<ValueSet<CellClass>, bool>("set-nonempty", s => s.IsEmpty == false);

        /// <summary>A cell of the outcomes holds a value that is no boolean: the existential over cells, which S's rule rests on the rows that read one (G2).</summary>
        public static Primitive<CellOutcomes, bool> HoldsNoBoolean { get; } = Primitive.Create<CellOutcomes, bool>("holds-no-boolean", o => o.HoldsNoBoolean);

        /// <summary>A form tests one path, and has no parts.</summary>
        public static Primitive<ServiceForm, bool> FormIsLeaf { get; } = Primitive.Create<ServiceForm, bool>("form-is-leaf", f => f.Members.Count == 0);

        /// <summary>A form is a connective over parts: never a ternary, which S composes from its parts' agreements and never evaluates.</summary>
        public static Primitive<ServiceForm, bool> FormIsCompound { get; } = Primitive.Create<ServiceForm, bool>("form-is-compound", f => f.Members.Count > 0 && f.Kind != ServiceFormKind.Choose);

        /// <summary>Two prices name one form: one form exact at two positions.</summary>
        public static Primitive<Priced, Priced, bool> SameForm { get; } = Primitive.Create<Priced, Priced, bool>("same-form", (a, b) => a.Form is { } f && f.Equals(b.Form));

        /// <summary>
        /// The tests whose licence a leaf's evaluation takes for granted: a comparison of two paths read as a path against a
        /// literal leans on <see cref="CosmosServiceTest.ComparePaths"/>'s (<c>Service.TwoPathsCompareAsAPathAndALiteral</c>,
        /// G3); none for any other form. What licenses one is S's.
        /// </summary>
        public static Primitive<ServiceForm, ValueSet<CosmosServiceTest>> FormLeansOn { get; } = Primitive.Create<ServiceForm, ValueSet<CosmosServiceTest>>("form-leans-on", f =>
            f.Kind == ServiceFormKind.ComparePaths ? ValueSet.Of(CosmosServiceTest.ComparePaths) : ValueSet<CosmosServiceTest>.Empty);

        /// <summary>
        /// The connective whose laws evaluating a form by its first part and its rest takes for granted: a junction's own
        /// where it has more than two members, which the rest regroups and rids of copies; none otherwise.
        /// </summary>
        public static Primitive<ServiceForm, ValueSet<CosmosServiceTest>> FormRegroups { get; } = Primitive.Create<ServiceForm, ValueSet<CosmosServiceTest>>("form-regroups", f =>
            f.Kind is ServiceFormKind.And or ServiceFormKind.Or && f.Members.Count > 2 ? ValueSet.Of(f.Test) : ValueSet<CosmosServiceTest>.Empty);

        /// <summary>
        /// A form compares a path with a string, which places an interval by the side it lies on, and the service's order
        /// and Calcite's may rank that side apart.
        /// </summary>
        public static Primitive<ServiceForm, bool> StringComparison { get; } = Primitive.Create<ServiceForm, bool>("string-comparison", f =>
            f.Kind == ServiceFormKind.Compare && JsonValues.IsString(f.Literal!));

        /// <summary>A form orders a path against a string, which the service's order and Calcite's may rank apart.</summary>
        public static Primitive<ServiceForm, bool> StringOrdering { get; } = Primitive.Create<ServiceForm, bool>("string-ordering", f =>
            f.Kind == ServiceFormKind.Compare && f.Test is CosmosServiceTest.Less or CosmosServiceTest.LessOrEqual or CosmosServiceTest.Greater or CosmosServiceTest.GreaterOrEqual
            && JsonValues.IsString(f.Literal!));

        /// <summary>
        /// A junction holds a member of its own connective, or one part twice: its connective's associativity and idempotence
        /// regroup it into another form (<see cref="ServiceForm.Regrouped"/>, G4).
        /// </summary>
        public static Primitive<ServiceForm, bool> FormIsGrouped { get; } = Primitive.Create<ServiceForm, bool>("form-is-grouped", f =>
            f.Kind is ServiceFormKind.And or ServiceFormKind.Or && ServiceForm.Regrouped(f).Equals(f) == false);

        /// <summary>A form is the negation of the other.</summary>
        public static Primitive<ServiceForm, ServiceForm, bool> FormNegates { get; } = Primitive.Create<ServiceForm, ServiceForm, bool>("form-negates", (f, g) =>
            f.Kind == ServiceFormKind.Not && f.Members[0].Equals(g));

        /// <summary>A form is a junction of the connective.</summary>
        public static Primitive<ServiceForm, CosmosServiceTest, bool> FormHeads { get; } = Primitive.Create<ServiceForm, CosmosServiceTest, bool>("form-heads", (f, j) =>
            f.Kind is ServiceFormKind.And or ServiceFormKind.Or && f.Test == j);

        /// <summary>Two forms are junctions of one connective.</summary>
        public static Primitive<ServiceForm, ServiceForm, bool> FormJoins { get; } = Primitive.Create<ServiceForm, ServiceForm, bool>("form-joins", (f, g) =>
            f.Kind is ServiceFormKind.And or ServiceFormKind.Or && g.Kind == f.Kind);

        /// <summary>A form is a member of another as written.</summary>
        public static Primitive<ServiceForm, ServiceForm, bool> FormHolds { get; } = Primitive.Create<ServiceForm, ServiceForm, bool>("form-holds", (f, h) => f.Members.Contains(h));

        /// <summary>A junction is the one form joined with the other, in either order: one is a part, the other the rest.</summary>
        public static Primitive<ServiceForm, ServiceForm, ServiceForm, bool> FormDecomposes { get; } = Primitive.Create<ServiceForm, ServiceForm, ServiceForm, bool>("form-decomposes", (f, l, m) =>
            ServiceForm.Decomposes(f, l, m) || ServiceForm.Decomposes(f, m, l));

        /// <summary>A price is of a form: an exact form was found.</summary>
        public static Primitive<Priced, bool> PricedIsReal { get; } = Primitive.Create<Priced, bool>("priced-is-real", p => p.Form is not null);

        /// <summary>A node's best is real and one of its implied forms.</summary>
        public static Primitive<Priced, ValueSet<ServiceForm>, bool> BestIsImplied { get; } = Primitive.Create<Priced, ValueSet<ServiceForm>, bool>("best-is-implied", (b, s) =>
            b.Form is { } f && s.Contains(f));

        /// <summary>A node has no best, or one none of its implied forms is: the first's negation.</summary>
        public static Primitive<Priced, ValueSet<ServiceForm>, bool> BestIsNotImplied { get; } = Primitive.Create<Priced, ValueSet<ServiceForm>, bool>("best-is-not-implied", (b, s) =>
            b.Form is not { } f || s.Contains(f) == false);

        /// <summary>
        /// A matcher's spelling splits an affix's pattern (<see cref="ServiceLeaf.Splits"/>, the matcher's own evaluation of a
        /// concrete pattern): an affix cut of a range, made of strings as written, does not say what that matcher matches.
        /// </summary>
        public static Primitive<ServiceForm, CosmosAnswer, ValueSet<(LikeUnit, string)>, bool> SpellingSplits { get; } =
            Primitive.Create<ServiceForm, CosmosAnswer, ValueSet<(LikeUnit, string)>, bool>("spelling-splits", (f, m, likes) =>
                f.PatternOf(ServiceTable.UnitsOf(likes)) is { } pattern && ServiceLeaf.Splits(m, pattern));

        /// <summary>The Rex builder writes a form over the atom's reader: every comparison, membership and test of it is in the grammar.</summary>
        public static Primitive<ServiceForm, PredicateAtom, RenderingRexGrammar.Value, bool> RexWritable { get; } =
            Primitive.Create<ServiceForm, PredicateAtom, RenderingRexGrammar.Value, bool>("rex-writable", (f, a, g) => g.Writes(f, a.Reader));

        /// <summary>The Rex builder writes a form over a reading's reader: <c>rex-writable</c> asked of a reading rather than an atom.</summary>
        public static Primitive<ServiceForm, string, RenderingRexGrammar.Value, bool> RexWritableOver { get; } =
            Primitive.Create<ServiceForm, string, RenderingRexGrammar.Value, bool>("rex-writable-over", (f, k, g) => g.Writes(f, k));

        /// <summary>
        /// A cast to <c>DECIMAL(p, s)</c> holds a number's whole digits (G8): it is zero, or its digits before the point number
        /// no more than <c>p - s</c>. Calcite raises on a cast they do not fit (<c>Calcite.ReturningDecimalParsesTheRendering</c>,
        /// <c>DECIMAL(19, 18) = 50</c>), so a number read through one that does not denotes nothing.
        /// </summary>
        public static Primitive<string, long, long, bool> WholeDigitsFit { get; } = Primitive.Create<string, long, long, bool>("whole-digits-fit", (c, p, s) =>
            JsonValues.TryNumberOf(c, out var x) && (x == 0 || WholeDigits(x) <= p - s));

        /// <summary>A number has no more places than a scale: a cast to it keeps the number as it is.</summary>
        public static Primitive<string, long, bool> PlacesWithin { get; } = Primitive.Create<string, long, bool>("places-within", (c, s) =>
            JsonValues.TryNumberOf(c, out var x) && Places(x) <= s);

        /// <summary>A number has more places than a scale: a cast to it truncates the number toward zero, by less than one.</summary>
        public static Primitive<string, long, bool> PlacesBeyond { get; } = Primitive.Create<string, long, bool>("places-beyond", (c, s) =>
            JsonValues.TryNumberOf(c, out var x) && Places(x) > s);

        /// <summary>
        /// A reading of the raw value through every column, its innermost <c>raw</c> naming none (<c>cast:VARCHAR:raw</c>,
        /// not <c>cast:VARCHAR:raw:ANY</c>): what a reading's own name says of its shape, as <see cref="FormIsLeaf"/> says
        /// of a form's.
        /// </summary>
        public static Primitive<string, bool> ReadsEveryColumn { get; } = Primitive.Create<string, bool>("reads-every-column", reader =>
            PredicateAtom.ColumnOf(reader) is null && (reader == PredicateAtom.RawReader || reader.EndsWith(":" + PredicateAtom.RawReader, System.StringComparison.Ordinal)));

        /// <summary>
        /// The digits a number has before its point, as a <c>BigDecimal</c>'s precision less its scale counts them: the
        /// whole part's, and below one less a digit for each zero after the point, so <c>0.05</c> has -1. Zero has none.
        /// </summary>
        static int WholeDigits(decimal value)
        {
            var x = Math.Abs(value);
            if (x >= 1)
                return decimal.Truncate(x).ToString(CultureInfo.InvariantCulture).Length;

            var digits = 0;
            for (; x != 0 && x < 0.1m; x *= 10)
                digits--;

            return digits;
        }

        /// <summary>The places a number has after its point, its trailing zeros apart.</summary>
        static int Places(decimal value) => (value / 1.000000000000000000000000000000000m).Scale;

    }

}
