using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Rendering;

using Eggnog;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Facts.Saturation
{

    /// <summary>
    /// One cell of a path's import: a set of the values it may hold, inside one <see cref="PredicateAtom.State"/>, never
    /// empty. A value is <see cref="JsonValues"/>' spelling, a structure its type and <c>|</c>, and <c>null</c> the absent
    /// path. Strings are cut by UTF-16 unit, numbers by value, and every cell kept has an inhabitant (<c>DESIGN.md</c>,
    /// <i>Cells, and Calcite on one</i>).
    /// </summary>
    internal abstract record PathCell : IComparable<PathCell>
    {

        public sealed record Absent : PathCell;

        public sealed record Null : PathCell;

        /// <summary>Any object, or any array.</summary>
        public sealed record Structure(string Type) : PathCell;

        /// <summary>One scalar other than null.</summary>
        public sealed record Point(string Value) : PathCell;

        /// <summary>
        /// The strings strictly between two, either of which may be missing, whose characters are of the classes, but these;
        /// and where an affix cut them (S's, spec §4.2 h07), those each pattern of <paramref name="Like"/> matches and none of
        /// <paramref name="NotLike"/> does (<see cref="AffixPattern"/>).
        /// </summary>
        public sealed record Strings(string? Low, string? High, ValueSet<string> Except, ValueSet<string> Classes, ValueSet<string>? Like = null, ValueSet<string>? NotLike = null) : PathCell
        {

            internal bool Holds(string text) =>
                (Low is null || string.CompareOrdinal(text, StringOf(Low)) > 0) && (High is null || string.CompareOrdinal(text, StringOf(High)) < 0)
                && BandsOfText(text).IsSubsetOf(Classes)
                && (Like is null || Like.All(p => AffixPattern.Matches(text, p))) && (NotLike is null || NotLike.All(p => AffixPattern.Matches(text, p) == false));

            /// <summary>Whether an affix cut the cell.</summary>
            internal bool Affixed => Like is not null || NotLike is not null;

        }

        /// <summary>
        /// The numbers of one kind within the bounds whose double lies within the double bounds, both ends held, but these.
        /// </summary>
        public sealed record Numbers(bool Integral, Bound? Lower, Bound? Upper, ValueSet<string> Except, double? DoubleLow = null, double? DoubleHigh = null) : PathCell
        {

            /// <summary>The bounds, an integer's held at the least and the most integer within them.</summary>
            internal (Bound? Lower, Bound? Upper) Held => Integral
                ? (Lower is Bound l ? Bound.AtLeast(l.Open && Math.Floor(l.Value) == l.Value ? l.Value + 1 : Math.Ceiling(l.Value)) : null,
                    Upper is Bound u ? Bound.AtMost(u.Open && Math.Ceiling(u.Value) == u.Value ? u.Value - 1 : Math.Floor(u.Value)) : null)
                : (Lower, Upper);

            /// <summary>Which side of a number every value lies on: -1 below, 1 above, or <c>null</c> where not every one.</summary>
            internal int? Side(decimal c) => Held is var (lower, upper) && upper is Bound u && (u.Value < c || u.Value == c && u.Open) ? -1
                : lower is Bound l && (l.Value > c || l.Value == c && l.Open) ? 1 : null;

            /// <summary>
            /// Which side of a double every value's double lies on: -1, 1, 0 where each is it, or <c>null</c>. A bound's double
            /// bounds the doubles within it, since rounding never falls as a number rises.
            /// </summary>
            internal int? DoubleSide(double d)
            {
                var (lower, upper) = Held;
                var low = lower is Bound l ? Math.Max(DoubleBound.Of(l.Value), DoubleLow ?? double.NegativeInfinity) : DoubleLow;
                var high = upper is Bound u ? Math.Min(DoubleBound.Of(u.Value), DoubleHigh ?? double.PositiveInfinity) : DoubleHigh;
                return high < d ? -1 : low > d ? 1 : low == d && high == d ? 0 : null;
            }

            /// <summary>Which side of a number every value's double lies on, by value: below the number's double is below it.</summary>
            internal int? RoundedSide(decimal c) => DoubleSide(DoubleBound.Of(c)) is 0 ? DoubleBound.Compare(DoubleBound.Of(c), c) : DoubleSide(DoubleBound.Of(c));

            /// <summary>
            /// The side of a literal integers of the cell lie on as the emulator may return them, holding one written with a
            /// point as its double, from the magnitude the reading's rows say a double's unit is whole from
            /// (<see cref="Renderings.PointedSide"/>): by their doubles, <c>null</c> where not one way; none for a cell no
            /// double moves.
            /// </summary>
            internal int?[] PointedSide(decimal c, decimal from) => Integral && (Side(-from) != 1 || Side(from) != -1)
                ? [DoubleSide(DoubleBound.Of(c)) is int side and not 0 ? side : null] : [];

            /// <summary>
            /// The least and the greatest whole double from <paramref name="least"/> to <paramref name="most"/> a value's double
            /// may be, <c>null</c> where none may: a cell of fractions whose doubles reach a whole double, or of integers past a
            /// limit whose doubles round back onto it.
            /// </summary>
            internal (double Low, double High)? WholeDoubles(double least, double most)
            {
                var (lower, upper) = Held;
                var low = Math.Ceiling(Math.Max(lower is Bound l ? Math.Max(DoubleBound.Of(l.Value), DoubleLow ?? double.NegativeInfinity) : DoubleLow ?? double.NegativeInfinity, least));
                var high = Math.Floor(Math.Min(upper is Bound u ? Math.Min(DoubleBound.Of(u.Value), DoubleHigh ?? double.PositiveInfinity) : DoubleHigh ?? double.PositiveInfinity, most));
                return low <= high ? (low, high) : null;
            }

            /// <summary>Whether some value's double may be whole from <paramref name="least"/> to <paramref name="most"/> (<see cref="WholeDoubles"/>).</summary>
            internal bool MayRoundToWhole(double least, double most) => WholeDoubles(least, most) is not null;

            /// <summary>
            /// Whether some value of the cell has a whole double from <paramref name="least"/> to <paramref name="most"/>, where
            /// <see cref="WholeDoubles"/> reads an open bound's double as one the cell may hold. A cell of integers is read as
            /// it reads one. A fraction's double is whole only where the fraction rounds onto it, which no fraction does onto
            /// 0: so of the whole doubles it gives, one other than 0 lying inside the bounds' doubles is some fraction's, and
            /// one at a bound's double is held where a fraction of the cell is found whose double it is, as a tie is
            /// (<c>MayTie</c>'s <c>AtDouble</c>). Every whole double strictly between the least and the greatest lies inside,
            /// and of two or more there one is not 0, so the ends and the two beside them are all that is asked.
            /// </summary>
            internal bool HoldsWholeDouble(double least, double most)
            {
                if (WholeDoubles(least, most) is not var (low, high))
                    return false;
                if (Integral)
                    return true;

                var (lower, upper) = (Lower is Bound l ? DoubleBound.Of(l.Value) : double.NegativeInfinity, Upper is Bound u ? DoubleBound.Of(u.Value) : double.PositiveInfinity);
                return new[] { low, Math.Ceiling(Math.BitIncrement(low)), Math.Floor(Math.BitDecrement(high)), high }
                    .Where(d => d >= low && d <= high && d != 0).Distinct()
                    .Any(d => (d > lower && d < upper) || (this with { DoubleLow = d, DoubleHigh = d }).Witness() is not null);
            }

            /// <summary>Whether a number's double lies within the double bounds.</summary>
            internal bool Rounds(string value) => DoubleBound.Of(value) is var d && d >= (DoubleLow ?? d) && d <= (DoubleHigh ?? d);

        }

        /// <summary>A kind the theory does not know, of which nothing is said.</summary>
        public sealed record Unknown : PathCell;

        /// <summary>
        /// A cell of a pair's product (S's alone, h11): a cell of each place, and how the left value lies against the right,
        /// -1, 0 or 1, which parts the product where a comparison of the two turns: two strings by UTF-16 unit, two numbers by
        /// value and two booleans as false below true (3B); <c>null</c> where the two are not parted so. Two numbers parted off
        /// a place's diagonal are parted by how their doubles lie too (<paramref name="Doubled"/>), so that a reading or the
        /// service comparing doubles is one way on each; on the diagonal the two are one value, and its cells leave that
        /// <c>null</c>, as every pair but two numbers does.
        /// </summary>
        public sealed record Pair(PathCell Left, PathCell Right, int? Order = null, int? Doubled = null) : PathCell
        {

            /// <summary>
            /// Whether the cell holds one value on both sides: a place's diagonal, or two strings or booleans that are equal.
            /// Two numbers off the diagonal that are equal may be written apart, with a point and without, which a cell keeps
            /// no spelling of.
            /// </summary>
            public bool OneValue => Order == 0 && Doubled is null;

            /// <summary>
            /// The one way the left number lies against the right on every inhabitant, each side read as one of the ways it
            /// is handed, by its value or by its double; <c>null</c> where the cell is not parted by both, or where the ways
            /// may part. Two read alike lie as the cell's order says, by value or by double; read apart, they lie so where
            /// both orders agree and are not level, since a number lies within half a unit of its double, and otherwise only
            /// where the side read one way is a value its double is (<see cref="Representable"/>), which reads it either way,
            /// or, where the doubles are level, where the side read by its value is a point: the other side's double is then
            /// the point's own, which lies against the point as the point's rounding does. The order of two concrete readings
            /// on a cell (d), which the facts graph's Calcite side and the service's both read with the ways their rows give.
            /// </summary>
            /// <param name="left">How the left side's value is read: by itself, by its double, or either.</param>
            /// <param name="right">How the right side's value is read.</param>
            public int? Compared((bool Value, bool Double) left, (bool Value, bool Double) right)
            {
                if (Order is not int order || Doubled is not int doubled || left is (false, false) || right is (false, false))
                    return null;

                // The left read by its value and the right by its double, or the other way round: the sign of the left against
                // the right.
                int? Apart(bool valueIsLeft)
                {
                    var (valueSide, doubleSide) = valueIsLeft ? (Left, Right) : (Right, Left);
                    if (doubled == 0 && valueSide is Point { Value: var p } && TryNumberOf(p, out var v))
                        return (valueIsLeft ? -1 : 1) * DoubleBound.Compare(DoubleBound.Of(v), v);

                    var (valueSideExact, doubleSideExact) = (Representable(valueSide), Representable(doubleSide));
                    return order == doubled ? (order != 0 || valueSideExact || doubleSideExact ? order : null) : doubleSideExact ? order : valueSideExact ? doubled : null;
                }

                var signs = new HashSet<int?>();
                foreach (var l in new[] { true, false }.Where(byValue => byValue ? left.Value : left.Double))
                    foreach (var r in new[] { true, false }.Where(byValue => byValue ? right.Value : right.Double))
                        signs.Add(l == r ? (l ? order : doubled) : Apart(valueIsLeft: l));

                return signs.Count == 1 ? signs.Single() : null;
            }

        }

        /// <summary>
        /// The cell that is a state whole, every value it stands for: a string of every character class, cut by no affix, and
        /// a number of no double bound, so its <see cref="Coarse"/> state is the state. What the raise evaluator reads a
        /// state a path may hold through (<see cref="PredicateAtom.RaisesOver"/>), the cell methods carrying the raises the
        /// coarse readings leave out.
        /// </summary>
        public static PathCell Of(PredicateAtom.State state) => state switch
        {
            PredicateAtom.State.Absent => new Absent(),
            PredicateAtom.State.Null => new Null(),
            PredicateAtom.State.Structure s => new Structure(s.Type),
            PredicateAtom.State.Scalar s => new Point(s.Value),
            PredicateAtom.State.AnyString s => new Strings(null, null, s.Except, AllBands),
            PredicateAtom.State.AnyNumber n => new Numbers(n.Integral, n.Lower, n.Upper, ValueSet<string>.Empty),
            _ => new Unknown(),
        };

        /// <summary>The state the cell lies in, which the coarse reading answers on.</summary>
        public PredicateAtom.State Coarse => this switch
        {
            Absent => PredicateAtom.State.AbsentState,
            Null => PredicateAtom.State.NullState,
            Structure s => new PredicateAtom.State.Structure(s.Type),
            Point p => new PredicateAtom.State.Scalar(p.Value),
            Strings s => new PredicateAtom.State.AnyString(s.Except),
            Numbers n => new PredicateAtom.State.AnyNumber(n.Integral, n.Lower, n.Upper),
            _ => new PredicateAtom.State.Unknown(),
        };

        static readonly string[] OrderNames = ["below", "equal", "above"];

        /// <summary>The cell spelled one way, which it is ordered by.</summary>
        public string Text => this switch
        {
            Absent => "absent",
            Null => "null",
            Structure s => s.Type,
            Point p => p.Value,
            Strings s => "strings" + (s.Low is null ? "" : " > " + SqlValue.Quote(StringOf(s.Low))) + (s.High is null ? "" : " < " + SqlValue.Quote(StringOf(s.High)))
                + " in [" + string.Join(",", s.Classes.AsEnumerable()) + "]" + But(s.Except)
                + (s.Like is null ? "" : " like " + string.Join(", ", s.Like.Select(SqlValue.Quote))) + (s.NotLike is null ? "" : " not like " + string.Join(", ", s.NotLike.Select(SqlValue.Quote))),
            Numbers n => (n.Integral ? "integers" : "fractions") + (n.Lower is Bound l ? (l.Open ? " > " : " >= ") + Number(l.Value) : "")
                + (n.Upper is Bound h ? (h.Open ? " < " : " <= ") + Number(h.Value) : "")
                + (n.DoubleLow is double dl ? " double >= " + dl.ToString("R", CultureInfo.InvariantCulture) : "")
                + (n.DoubleHigh is double dh ? " double <= " + dh.ToString("R", CultureInfo.InvariantCulture) : "") + But(n.Except),
            Pair p => "(" + p.Left.Text + ") x (" + p.Right.Text + ")" + (p.Order is int o ? " " + OrderNames[o + 1] : "")
                + (p.Doubled is int d && d != p.Order ? ", doubles " + OrderNames[d + 1] : ""),
            _ => "unknown",
        };

        static string But(ValueSet<string> except) => except.Count == 0 ? "" : " but " + string.Join(", ", except.Select(SqlValue.Quote));

        static string Number(decimal value) => JsonValues.Of(value).Substring(JsonValues.Of(value).IndexOf('|') + 1);

        /// <inheritdoc />
        public int CompareTo(PathCell? other) => other is null ? 1 : string.CompareOrdinal(Text, other.Text);

        /// <inheritdoc />
        public sealed override string ToString() => Text;

        /// <summary>Whether the cell holds a value, spelled as the remarks say.</summary>
        public bool Contains(string? value) => value is null ? this is Absent : this switch
        {
            Null => value == NullValue,
            Structure s => value == s.Type + "|",
            Point p => value == p.Value,
            Strings s => IsString(value) && s.Holds(StringOf(value)) && s.Except.Contains(value) == false,
            Numbers n => IsNumber(value) && TypeOf(value) == (n.Integral ? IntegerType : FractionType) && Within(value, n.Lower, n.Upper) && n.Rounds(value) && n.Except.Contains(value) == false,
            Unknown => AllTypes.Contains(TypeOf(value)) == false,
            _ => false,
        };

        /// <summary>
        /// Where the cell's numbers lie against a number as a box holds it: a whole number within a long by its value, its
        /// double, or both, as the caller's row reads one, anywhere by neither, and any other by its double, by value. A side
        /// for each reading, <c>null</c> where not every number lies one way; none for a cell of no number; and <c>null</c>
        /// for a number neither a long nor a double, which no box holds as itself.
        /// </summary>
        public int?[]? SidesOf(decimal c, bool byValue, bool byDouble)
        {
            static bool IsLong(decimal x) => x == decimal.Truncate(x) && x >= long.MinValue && x <= long.MaxValue;

            var d = DoubleBound.Of(c);
            if (IsLong(c) == false && DoubleBound.Compare(d, c) != 0)
                return null;

            int?[] Whole(int? exact, int? rounded) => (byValue, byDouble) switch { (true, true) => [exact, rounded], (true, false) => [exact], (false, true) => [rounded], _ => [null] };
            return this switch
            {
                Point { Value: var v } when TryNumberOf(v, out var x) && IsLong(x) => Whole(x.CompareTo(c), new Numbers(true, Bound.AtLeast(x), Bound.AtMost(x), ValueSet<string>.Empty).RoundedSide(c)),
                Point { Value: var v } when IsNumber(v) => [DoubleBound.Of(v).CompareTo(d) is var side && side == 0 ? DoubleBound.Compare(d, c) : Math.Sign(side)],
                Numbers n when n.Integral && (n.Upper is not Bound u || u.Value >= long.MinValue) && (n.Lower is not Bound l || l.Value <= long.MaxValue) => Whole(n.Side(c), n.RoundedSide(c)),
                Numbers n => [n.RoundedSide(c)],
                _ => [],
            };
        }

        /// <summary>One value the cell holds: <c>null</c> for the absent path, and for an interval nothing lies in.</summary>
        public string? Witness() => this switch
        {
            Absent => null,
            Null => NullValue,
            Structure s => s.Type + "|",
            Point p => p.Value,
            Strings s => s.Affixed ? Matching(s) : LeastString(s),
            Numbers n when (n.DoubleLow ?? n.DoubleHigh) is not null => Rounded(n),
            Numbers { Integral: true } n => LeastInteger(n),
            Numbers n => SomeFraction(n),
            _ => throw new InvalidOperationException("Nothing is known of a kind the theory does not know, not a value of it either."),
        };

        /// <summary>
        /// Marks the cells a narrower value of the path admits nothing of — what the facts the atom's conjunct was rendered
        /// from say it holds, which only a document an earlier round's conjunct drops is outside — by cutting that value where
        /// the import was cut: a cell holding no inhabitant of the narrower value's cells. The import's cells are kept whole,
        /// and anything marks nothing.
        /// </summary>
        /// <remarks>
        /// Each of the narrower value's cells lies within one of the import's, since it is cut at the same points and admits
        /// no more, so a cell its inhabitants miss holds none of its values.
        /// </remarks>
        public static CellPartition SetAside(CellPartition cells, PathValues assumed, ValueSet<string> classes, ValueSet<CutPoint> cuts)
        {
            if (assumed == PathValues.Anything)
                return cells;

            // A cell an affix cut may be cut otherwise inside, where a witness was not found, so it holds what any string cell may.
            static bool Holds(List<PathCell> inside, PathCell cell) => inside.Any(c => c is Unknown ? cell is Unknown
                : cell.Contains(c.Witness()) || c is Strings a && cell is Strings b && (a.Affixed || b.Affixed));

            // A pair's cell holds nothing of a product where a side of it holds nothing of that side's value.
            if (assumed.Pair is { } narrower)
            {
                var (left, right) = (Split("", narrower.Left, narrower.LeftClasses, cuts).Cells.ToList(), Split("", narrower.Right, narrower.RightClasses, cuts).Cells.ToList());
                return ValueSet.From(cells.Cells.Where(cell => cell is Pair p && (Holds(left, p.Left) == false || Holds(right, p.Right) == false))) is { Count: > 0 } apart
                    ? cells with { Outside = apart } : cells;
            }

            var inside = Split(cells.Path, assumed, classes, cuts).Cells.ToList();
            return ValueSet.From(cells.Cells.Where(cell => Holds(inside, cell) == false)) is { Count: > 0 } outside ? cells with { Outside = outside } : cells;
        }

        /// <summary>
        /// Cuts a path's import into cells at the cut points. A string or a number cut at is a point where the import
        /// admits it and a boundary where not, and an interval between two is kept where something lies in it.
        /// </summary>
        /// <param name="path">The path, spelled as <c>SqlValue.Spell</c> spells it.</param>
        /// <param name="x">What it may hold, as imported whole.</param>
        /// <param name="classes">The classes its strings' characters may be in.</param>
        /// <param name="cuts">Where to cut it.</param>
        public static CellPartition Split(string path, PathValues x, ValueSet<string> classes, ValueSet<CutPoint> cuts)
        {
            if (x.Pair is { } pair)
                return Product(path, pair, cuts);

            bool Admits(string value) => x.Admits(value) && Within(value, x.Lower, x.Upper) && CharactersOf(value).IsSubsetOf(classes);

            var cells = new List<PathCell>();
            foreach (var kind in x.Kinds)
            {
                switch (kind)
                {
                    case PathValues.AbsentKind:
                        cells.Add(new Absent());
                        break;

                    case NullType:
                        if (x.Admits(NullValue))
                            cells.Add(new Null());
                        break;

                    case ObjectType or ArrayType:
                        // A domain is a set of scalars, so a path with one holds no structure.
                        if (x.Values is null)
                            cells.Add(new Structure(kind));
                        break;

                    case BooleanType:
                        cells.AddRange(new[] { JsonValues.Of(true), JsonValues.Of(false) }.Where(Admits).Select(v => new Point(v)));
                        break;

                    case StringType or IntegerType or FractionType when x.Values is not null:
                        cells.AddRange(x.Values.Where(v => TypeOf(v) == kind && Admits(v)).Select(v => new Point(v)));
                        break;

                    case StringType:
                    {
                        string? low = null;
                        var strings = new List<PathCell>();
                        foreach (var high in cuts.Where(c => c.Kind != CutKind.Affix).Select(c => c.Value).Where(IsString).Distinct().OrderBy(v => v, StringComparer.Ordinal).Append<string?>(null))
                        {
                            var between = new Strings(low, high, ValueSet<string>.Empty, classes);
                            strings.Add(between with { Except = x.Excluded.Where(between.Contains) });
                            if (high is not null && Admits(high))
                                strings.Add(new Point(high));
                            low = high;
                        }

                        cells.AddRange(ByAffix(strings, cuts.Where(c => c.Kind == CutKind.Affix).Select(c => StringOf(c.Value))));
                        break;
                    }

                    case IntegerType or FractionType:
                    {
                        var doubles = cuts.Where(c => c.Kind == CutKind.Double && IsExactNumber(c.Value)).Select(c => DoubleBound.Of(c.Value)).Distinct().Order().ToList();
                        var lower = x.Lower;
                        foreach (var cut in cuts.Where(c => c.Kind != CutKind.Affix).Select(c => c.Value).Where(IsExactNumber).Select(NumberOf).Distinct().OrderBy(n => n).Select(n => (decimal?)n).Append(null))
                        {
                            var upper = cut is decimal below ? (x.Upper is Bound u ? Bound.StricterUpper(Bound.Below(below), u) : Bound.Below(below)) : x.Upper;
                            foreach (var between in Slots(new Numbers(kind == IntegerType, lower, upper, ValueSet<string>.Empty), doubles))
                                cells.Add(between with { Except = x.Excluded.Where(between.Contains) });
                            if (cut is not decimal point)
                                break;

                            if (TypeOf(JsonValues.Of(point)) == kind && Admits(JsonValues.Of(point)))
                                cells.Add(new Point(JsonValues.Of(point)));
                            lower = x.Lower is Bound l ? Bound.StricterLower(Bound.Above(point), l) : Bound.Above(point);
                        }

                        break;
                    }

                    default:
                        cells.Add(new Unknown());
                        break;
                }
            }

            return new CellPartition(path, ValueSet.From(cells.Where(c => c is not (Strings or Numbers) || c.Witness() is not null)));
        }

        /// <summary>
        /// A pair's product: each side cut as its own import is, and every two cells paired, two strings parted by how the
        /// left lies against the right where that may be either way, and a place paired with itself on its diagonal alone,
        /// where it equals itself. A pair is kept where an inhabitant may lie in it.
        /// </summary>
        static CellPartition Product(string path, PathPair pair, ValueSet<CutPoint> cuts)
        {
            var sides = PlaceSpellings.Sides(path);
            var left = Split(sides?.Left ?? path, pair.Left, pair.LeftClasses, cuts).Cells;
            if (sides is (var l, var r) && l == r)
                return new CellPartition(path, ValueSet.From(left.Select(cell => (PathCell)new Pair(cell, cell, 0))));

            var right = Split(sides?.Right ?? path, pair.Right, pair.RightClasses, cuts).Cells;
            return new CellPartition(path, ValueSet.From(left.SelectMany(a => right.SelectMany(b => Orders(a, b).Select(order => (PathCell)new Pair(a, b, order.Order, order.Doubled))))));
        }

        /// <summary>
        /// How two cells may lie: two of strings by UTF-16 unit, one way for two strings, the ways an inhabitant may take for
        /// an interval; two of numbers by value and by double together (<see cref="NumberOrders"/>); two booleans as false
        /// below true; and none of these for any other two, which are not parted.
        /// </summary>
        static IEnumerable<(int? Order, int? Doubled)> Orders(PathCell a, PathCell b)
        {
            if (a is Point { Value: var p } && b is Point { Value: var q } && TypeOf(p) == BooleanType && TypeOf(q) == BooleanType)
                return [(p == q ? 0 : p == JsonValues.Of(false) ? -1 : 1, null)];

            if (IsNumberCell(a) && IsNumberCell(b))
                return NumberOrders(a, b);

            // An affix's cell has no least string the interval's is.
            if (a is Strings { Affixed: true } || b is Strings { Affixed: true } || Least(a) is not { } x || Least(b) is not { } y)
                return [(null, null)];

            if (a is Point && b is Point)
                return [(Math.Sign(string.CompareOrdinal(x, y)), null)];

            var equal = a is Point { Value: var u } ? b.Contains(u) : b is Point { Value: var v } ? a.Contains(v)
                : Meet((Strings)a, (Strings)b) is { } meet && meet.Witness() is not null;
            return new int?[] { -1, 0, 1 }.Where(o => o == 0 ? equal : o < 0 ? Rises(b, x) : Rises(a, y)).Select(o => (o, (int?)null));
        }

        /// <summary>A cell of numbers, or a point holding one whose value is known.</summary>
        static bool IsNumberCell(PathCell cell) => cell is Numbers || cell is Point { Value: var v } && IsExactNumber(v);

        /// <summary>
        /// How two cells of numbers may lie, by value and by double at once (3B): one way for two points; for any other two,
        /// each of below, level and above by value an inhabitant may take, and beside below and above, whether the doubles lie
        /// so too or are level, which a number past 2^53 or a fraction may be with one apart from it. Rounding never falls as
        /// a number rises, so the doubles lie no other way. A way is kept where an inhabitant may lie in it, read off the
        /// cells' bounds, their double bounds and a witness found: a way kept that none lies in is answered as any other, and
        /// costs a proof, never a wrong one.
        /// </summary>
        static IEnumerable<(int? Order, int? Doubled)> NumberOrders(PathCell a, PathCell b)
        {
            if (a is Point { Value: var u } && b is Point { Value: var v })
                return [(NumberOf(u).CompareTo(NumberOf(v)), Math.Sign(DoubleBound.Of(NumberOf(u)).CompareTo(DoubleBound.Of(NumberOf(v)))))];

            var orders = new List<(int?, int?)>();
            if (MayLieBelow(a, b))
            {
                if (DoublesOf(a).Low < DoublesOf(b).High)
                    orders.Add((-1, -1));
                if (MayTie(a, b))
                    orders.Add((-1, 0));
            }

            if (MayMeet(a, b))
                orders.Add((0, 0));

            if (MayLieBelow(b, a))
            {
                if (DoublesOf(b).Low < DoublesOf(a).High)
                    orders.Add((1, 1));
                if (MayTie(b, a))
                    orders.Add((1, 0));
            }

            return orders.Count > 0 ? orders : [(null, null)];
        }

        /// <summary>The bounds every number of a cell lies within: a point's its value, an interval's held bounds.</summary>
        static (Bound? Lower, Bound? Upper) BoundsOf(PathCell cell) => cell switch
        {
            Point { Value: var v } => (Bound.AtLeast(NumberOf(v)), Bound.AtMost(NumberOf(v))),
            Numbers n => n.Held,
            _ => (null, null),
        };

        /// <summary>
        /// The least and the greatest double a cell's numbers' doubles may be: a point's its own, an interval's its bounds'
        /// doubles within its double bounds, rounding never falling as a number rises.
        /// </summary>
        static (double Low, double High) DoublesOf(PathCell cell)
        {
            if (cell is Point { Value: var v })
                return (DoubleBound.Of(NumberOf(v)), DoubleBound.Of(NumberOf(v)));

            var n = (Numbers)cell;
            var (lower, upper) = n.Held;
            return (Math.Max(lower is Bound l ? DoubleBound.Of(l.Value) : double.NegativeInfinity, n.DoubleLow ?? double.NegativeInfinity),
                Math.Min(upper is Bound u ? DoubleBound.Of(u.Value) : double.PositiveInfinity, n.DoubleHigh ?? double.PositiveInfinity));
        }

        /// <summary>Whether a number of one cell may lie below one of another: by their bounds, and by their doubles, which never part the other way.</summary>
        static bool MayLieBelow(PathCell a, PathCell b) =>
            (BoundsOf(a).Lower is not Bound low || BoundsOf(b).Upper is not Bound high || low.Value < high.Value) && DoublesOf(a).Low <= DoublesOf(b).High;

        /// <summary>Whether two cells of numbers may hold one number: a point the other holds, or two intervals of one kind that meet.</summary>
        static bool MayMeet(PathCell a, PathCell b) => (a, b) switch
        {
            (Point { Value: var u }, _) => b.Contains(u),
            (_, Point { Value: var v }) => a.Contains(v),
            (Numbers m, Numbers n) => m.Integral == n.Integral && new Numbers(m.Integral, Stricter(m.Lower, n.Lower, Bound.StricterLower), Stricter(m.Upper, n.Upper, Bound.StricterUpper),
                m.Except.Union(n.Except), Tighter(m.DoubleLow, n.DoubleLow, Math.Max), Tighter(m.DoubleHigh, n.DoubleHigh, Math.Min)).Witness() is not null,
            _ => false,
        };

        /// <summary>
        /// Whether a number of one cell may lie below a number of another whose double is its own: never where both cells hold
        /// only values their doubles are, nor where their doubles do not meet; a point against the other cell by a witness of
        /// the numbers past it of its double; and two intervals wherever their doubles meet, but where those are integers
        /// within 2^53 of zero, which no other integer shares a double with.
        /// </summary>
        static bool MayTie(PathCell a, PathCell b)
        {
            if (Representable(a) && Representable(b))
                return false;

            var (low, high) = (Math.Max(DoublesOf(a).Low, DoublesOf(b).Low), Math.Min(DoublesOf(a).High, DoublesOf(b).High));
            if (low > high)
                return false;

            return (a, b) switch
            {
                (Point { Value: var u }, Point { Value: var v }) => NumberOf(u) < NumberOf(v) && DoubleBound.Of(NumberOf(u)) == DoubleBound.Of(NumberOf(v)),
                (Point { Value: var u }, Numbers n) => AtDouble(n with { Lower = Stricter(n.Lower, Bound.Above(NumberOf(u)), Bound.StricterLower) }, DoubleBound.Of(NumberOf(u))),
                (Numbers m, Point { Value: var v }) => AtDouble(m with { Upper = Stricter(m.Upper, Bound.Below(NumberOf(v)), Bound.StricterUpper) }, DoubleBound.Of(NumberOf(v))),
                (Numbers m, Numbers n) => m.Integral == false || n.Integral == false || low <= -OwnDoubles || high >= OwnDoubles,
                _ => true,
            };

            static bool AtDouble(Numbers n, double d) => n with { DoubleLow = Tighter(n.DoubleLow, d, Math.Max), DoubleHigh = Tighter(n.DoubleHigh, d, Math.Min) } is var at
                && (at.DoubleLow > at.DoubleHigh == false) && at.Witness() is not null;
        }

        /// <summary>
        /// Whether every number of a cell is the value its double is, so that read by its value or by its double it is one
        /// number: a point whose double is it, and integers within 2^53 of zero.
        /// </summary>
        static bool Representable(PathCell cell) => cell switch
        {
            Point { Value: var v } => TryNumberOf(v, out var x) && DoubleBound.Compare(DoubleBound.Of(x), x) == 0,
            Numbers { Integral: true } n => n.Side(-OwnDoubles - 1) == 1 && n.Side(OwnDoubles + 1) == -1,
            _ => false,
        };

        /// <summary>2^53: every integer from its negative to it is its own double, and the next one past it is not.</summary>
        internal const long OwnDoubles = 1L << 53;

        static Bound? Stricter(Bound? a, Bound? b, Func<Bound, Bound, Bound> stricter) => a is Bound x ? b is Bound y ? stricter(x, y) : x : b;

        static double? Tighter(double? a, double? b, Func<double, double, double> tighter) => a is double x ? b is double y ? tighter(x, y) : x : b;

        /// <summary>A string cell's least string, or <c>null</c> for any other cell.</summary>
        static string? Least(PathCell cell) => cell switch
        {
            Point { Value: var v } when IsString(v) => StringOf(v),
            Strings s => LeastString(s) is { } least ? StringOf(least) : null,
            _ => null,
        };

        /// <summary>Whether a string cell may hold a string above another: a point above it, or an interval reaching past it.</summary>
        static bool Rises(PathCell cell, string least) => cell switch
        {
            Point { Value: var v } => string.CompareOrdinal(StringOf(v), least) > 0,
            Strings s => s.High is not { } high || string.CompareOrdinal(least, StringOf(high)) < 0,
            _ => false,
        };

        /// <summary>The strings two intervals both hold.</summary>
        static Strings? Meet(Strings a, Strings b)
        {
            var low = a.Low is null ? b.Low : b.Low is null ? a.Low : string.CompareOrdinal(StringOf(a.Low), StringOf(b.Low)) >= 0 ? a.Low : b.Low;
            var high = a.High is null ? b.High : b.High is null ? a.High : string.CompareOrdinal(StringOf(a.High), StringOf(b.High)) <= 0 ? a.High : b.High;
            return new Strings(low, high, a.Except.Union(b.Except), a.Classes.Intersect(b.Classes));
        }

        /// <summary>
        /// An interval parted at each double a literal rounds to that its values' doubles may reach: the values whose double
        /// lies below it, at it and above it, so that a reading or the service comparing doubles answers one way on each.
        /// </summary>
        static IEnumerable<Numbers> Slots(Numbers interval, List<double> doubles)
        {
            double? low = null;
            foreach (var d in doubles.Where(d => (interval.Lower is not Bound l || d >= DoubleBound.Of(l.Value)) && (interval.Upper is not Bound u || d <= DoubleBound.Of(u.Value))))
            {
                yield return interval with { DoubleLow = low, DoubleHigh = Math.BitDecrement(d) };
                yield return interval with { DoubleLow = d, DoubleHigh = d };
                low = Math.BitIncrement(d);
            }

            yield return interval with { DoubleLow = low };
        }

        /// <summary>
        /// Whether a value lies within bounds, which bind numbers alone: by its value, or where a decimal does not hold it,
        /// by its double.
        /// </summary>
        static bool Within(string value, Bound? lower, Bound? upper)
        {
            if (IsNumber(value) == false)
                return true;

            if (TryNumberOf(value, out var x))
                return (lower is not Bound l || l.AdmitsAbove(x)) && (upper is not Bound u || u.AdmitsBelow(x));

            var d = ApproximateOf(value) ?? double.NaN;
            return (lower is not Bound lo || (lo.Open ? d > (double)lo.Value : d >= (double)lo.Value))
                && (upper is not Bound hi || (hi.Open ? d < (double)hi.Value : d <= (double)hi.Value));
        }

        /// <summary>
        /// Interval cells cut by each affix's pattern into the strings it matches and those it misses (spec §4.2 h07), a cell
        /// cut only where each half holds a witness found or is shown empty: one neither is left whole, which says less and
        /// nothing false, since a search that misses shows nothing empty.
        /// </summary>
        static IEnumerable<PathCell> ByAffix(List<PathCell> cells, IEnumerable<string> patterns)
        {
            foreach (var pattern in patterns.Where(p => AffixPattern.Universal(p) == false))
                cells = [.. cells.SelectMany(cell => cell is Strings s ? Parted(s, pattern) : [cell])];

            return cells;
        }

        /// <summary>A cell as the strings a pattern matches and those it misses, a half a literal unit its classes forbid empty.</summary>
        static IEnumerable<PathCell> Parted(Strings s, string pattern)
        {
            if (s.Like?.Contains(pattern) == true || s.NotLike?.Contains(pattern) == true)
                return [s];

            var matching = s with { Like = (s.Like ?? ValueSet<string>.Empty).Union(ValueSet.Of(pattern)) };
            var missing = s with { NotLike = (s.NotLike ?? ValueSet<string>.Empty).Union(ValueSet.Of(pattern)) };
            var allowed = Allowed(s.Classes);
            var empty = AffixPattern.LiteralUnits(pattern).Any(unit => allowed[unit] == false);
            return (empty ? false : matching.Witness() is not null ? true : (bool?)null, missing.Witness() is not null) switch
            {
                (true, true) => [matching, missing],
                (false, true) => [missing],
                _ => [s],
            };
        }

        /// <summary>
        /// A string of an affix's cell, searched for: the patterns it must match, their runs joined in each order, each
        /// <c>_</c> a unit the classes allow, between fillers of a unit or none, after the interval's least string where it
        /// has a low end. Every candidate is checked against the cell whole; <c>null</c> where none holds, which shows nothing
        /// empty.
        /// </summary>
        static string? Matching(Strings s)
        {
            var allowed = Allowed(s.Classes);
            var fillers = new List<string> { "" };
            fillers.AddRange(new[] { 'x', 'a', '0', ' ' }.Where(u => allowed[u]).Select(u => u.ToString()));
            if (Array.IndexOf(allowed, true) is var least and >= 0 && fillers.Contains(((char)least).ToString()) == false)
                fillers.Add(((char)least).ToString());

            var one = fillers.Count > 1 ? fillers[1] : "x";
            var like = s.Like?.AsEnumerable().ToList() ?? [];
            var seeds = new List<string>();
            foreach (var order in like.Count <= 3 ? Orderings(like) : [like])
                seeds.Add(string.Concat(order.Select(p => AffixPattern.Filled(p, one))));
            seeds.AddRange(like.Select(p => AffixPattern.Filled(p, one)));
            if (seeds.Count == 0)
                seeds.Add("");

            var bases = new List<string> { "" };
            if (s.Low is not null && LeastString(new Strings(s.Low, s.High, ValueSet<string>.Empty, s.Classes)) is { } above)
                bases.Add(StringOf(above));

            foreach (var start in bases)
                foreach (var seed in seeds.Distinct())
                    foreach (var before in fillers)
                        foreach (var after in fillers)
                            if (JsonValues.Of(start + before + seed + after) is var candidate && s.Contains(candidate))
                                return candidate;

            return null;
        }

        static IEnumerable<List<string>> Orderings(List<string> items) => items.Count <= 1 ? [items]
            : items.SelectMany((item, i) => Orderings([.. items.Take(i), .. items.Skip(i + 1)]).Select(rest => (List<string>)[item, .. rest]));

        // A unit's own classes: a lone surrogate's unpaired class is a whole string's, which Contains asks of a candidate.
        static bool[] Allowed(ValueSet<string> classes) =>
            Units.GetOrAdd(classes, k => Enumerable.Range(0, char.MaxValue + 1).Select(u => ClassSet(MaskOf((char)u)).IsSubsetOf(k)).ToArray());

        /// <summary>Which UTF-16 units each set of classes allows, read once a set.</summary>
        static readonly ConcurrentDictionary<ValueSet<string>, bool[]> Units = new();

        /// <summary>
        /// The least string of an interval that is not excepted: the least above its low end whose units its classes allow,
        /// then each next in order — the last with the least unit allowed appended, nothing lying between — until one is
        /// not excepted, or one reaches the high end.
        /// </summary>
        static string? LeastString(Strings s)
        {
            var allowed = Allowed(s.Classes);
            var least = Array.IndexOf(allowed, true);
            for (var text = s.Low is null ? "" : Above(StringOf(s.Low), allowed, least); text is not null; text = least < 0 ? null : text + (char)least)
            {
                if (s.High is not null && string.CompareOrdinal(text, StringOf(s.High)) >= 0)
                    return null;

                if (s.Except.Contains(JsonValues.Of(text)) == false)
                    return JsonValues.Of(text);
            }

            return null;
        }

        /// <summary>
        /// The least string above another whose units are all allowed: the other and the least unit, where its own units
        /// are allowed; otherwise a greater unit in place of the last of them one can stand in for.
        /// </summary>
        static string? Above(string low, bool[] allowed, int least)
        {
            var kept = 0;
            while (kept < low.Length && allowed[low[kept]])
                kept++;

            if (kept == low.Length && least >= 0)
                return low + (char)least;

            for (var i = Math.Min(kept, low.Length - 1); i >= 0; i--)
                for (var unit = low[i] + 1; unit <= char.MaxValue; unit++)
                    if (allowed[unit])
                        return low.Substring(0, i) + (char)unit;

            return null;
        }

        /// <summary>The integer of an interval nearest its lower bound, or else its upper, or else zero, that is not excepted.</summary>
        static string? LeastInteger(Numbers n)
        {
            if (n.Lower is Bound l && n.Upper is Bound h && Bound.NoIntegerBetween(l, h))
                return null;

            try
            {
                var (from, step) = n.Lower is Bound lo ? (Math.Ceiling(lo.Value) + (lo.Open && Math.Ceiling(lo.Value) == lo.Value ? 1 : 0), 1m)
                    : n.Upper is Bound hi ? (Math.Floor(hi.Value) - (hi.Open && Math.Floor(hi.Value) == hi.Value ? 1 : 0), -1m)
                    : (0m, 1m);

                for (var x = from; ; x += step)
                {
                    if (n.Contains(JsonValues.Of(x)))
                        return JsonValues.Of(x);

                    // Out of the interval, and not for being excepted: past its far end.
                    if (n.Except.Contains(JsonValues.Of(x)) == false)
                        return null;
                }
            }
            catch (OverflowException)
            {
                // Past a decimal's range: a number the theory holds approximately, as a document may.
                var beyond = JsonValues.Of(n.Lower is null ? -1e30 : 1e30);
                return n.Contains(beyond) ? beyond : null;
            }
        }

        /// <summary>
        /// A value of an interval whose double lies within its double bounds, not excepted. A double never falls as its number
        /// rises, so halving finds the least integer at or past the low double, or a number between the double bounds, beside
        /// which a fraction is stepped to; past a decimal's range, a number held approximately.
        /// </summary>
        static string? Rounded(Numbers n)
        {
            var (low, high) = (n.Lower?.Value ?? decimal.MinValue, n.Upper?.Value ?? decimal.MaxValue);
            var candidates = new List<decimal> { low, high };
            try
            {
                if (n.Integral)
                {
                    // The least integer at or past the low double, and upward; or the greatest within the high, and down.
                    var (a, b, up) = (Math.Ceiling(low), Math.Floor(high), n.DoubleLow is not null);
                    while (a < b)
                    {
                        // Halved from one end, which no rounding carries onto the other: past 28 digits a / 2 + b / 2 may
                        // round to b, and the search would stand still. Zero lies between ends of either sign.
                        var m = a < 0 && b > 0 ? 0 : up ? a + Math.Floor((b - a) / 2) : b - Math.Floor((b - a) / 2);
                        (a, b) = (up ? DoubleBound.Of(m) < n.DoubleLow : DoubleBound.Of(m) > n.DoubleHigh) ? (up ? (m + 1, b) : (a, m - 1)) : (up ? (a, m) : (m, b));
                    }

                    for (var i = 0; i < n.Except.Count + 2; i++)
                        candidates.Add(up ? a + i : a - i);
                }
                else
                {
                    // A value between the double bounds; then the least such past the low double, or the greatest within the
                    // high, near which fractions lie however large the interval; then steps beside it.
                    var (p, q, inside) = (low, high, (decimal?)null);
                    for (var m = p / 2 + q / 2; inside is null && m > p && m < q; m = p / 2 + q / 2)
                    {
                        if (DoubleBound.Of(m) < n.DoubleLow)
                            p = m;
                        else if (DoubleBound.Of(m) > n.DoubleHigh)
                            q = m;
                        else
                            inside = m;
                    }

                    if (inside is decimal edge)
                    {
                        var up = n.DoubleLow is not null;
                        for (var (a, b) = up ? (p, edge) : (edge, q); a / 2 + b / 2 is var m && m > a && m < b;)
                        {
                            if (up ? DoubleBound.Of(m) < n.DoubleLow : DoubleBound.Of(m) > n.DoubleHigh)
                                (a, b) = up ? (m, b) : (a, m);
                            else
                                (a, b, edge) = up ? (a, m, m) : (m, b, m);
                        }

                        candidates.Add(edge);
                        for (var k = (byte)0; k <= 28; k++)
                            candidates.AddRange([edge + new decimal(1, 0, 0, false, k), edge - new decimal(1, 0, 0, false, k)]);
                    }
                }
            }
            catch (OverflowException)
            {
                // Past a decimal's range, where only a number held approximately lies.
            }

            return candidates.Select(JsonValues.Of).Concat(new[] { 1e30, -1e30, 1e-30, -1e-30 }.Select(JsonValues.Of)).FirstOrDefault(n.Contains);
        }

        /// <summary>
        /// A fraction of an interval that is not excepted: halfway from its lower end to the least excepted value above it
        /// or its upper end, halved toward the lower until it is no integer, or until no decimal lies between; and else an
        /// end the interval holds.
        /// </summary>
        /// <remarks>
        /// Each candidate lies below the last, so the halving ends. Past a decimal's last digit, <c>low / 2 + x / 2</c> may
        /// round back onto <c>x</c>: the fractions whose double is zero, from -0.0000000000000000000000000001 to
        /// 0.0000000000000000000000000001 both held as the rounding interval's decimals (<see cref="DoubleBound.Rounding"/>),
        /// halve to 0, an integer, and stood still there forever. Two ends that close are subtracted without overflow, and
        /// half their difference is the decimal between them where one is. The halving tries neither end, so an end the
        /// interval holds is tried last: that interval's only fractions are its two ends.
        /// </remarks>
        static string? SomeFraction(Numbers n)
        {
            // An interval of one value, or of none.
            if (n.Lower is Bound l && n.Upper is Bound h && (Bound.NoNumberBetween(l, h) || l.Value == h.Value))
                return n.Contains(JsonValues.Of(l.Value)) ? JsonValues.Of(l.Value) : null;

            try
            {
                var excepted = n.Except.AsEnumerable().Where(IsExactNumber).Select(NumberOf).ToList();
                var low = n.Lower?.Value ?? excepted.Append(n.Upper?.Value ?? 1m).Min() - 1;
                var high = excepted.Where(e => e > low).Append(n.Upper?.Value ?? low + 1).Min();
                for (var x = low / 2 + high / 2; x > low;)
                {
                    if (n.Contains(JsonValues.Of(x)))
                        return JsonValues.Of(x);

                    var next = low / 2 + x / 2;
                    if (next >= x)
                        next = low + (x - low) / 2;
                    if (next >= x)
                        break;

                    x = next;
                }
            }
            catch (OverflowException)
            {
                // No decimal lies there, and no double past 2^53 is a fraction.
            }

            return new[] { n.Lower?.Value, n.Upper?.Value }.OfType<decimal>().Select(JsonValues.Of).FirstOrDefault(n.Contains);
        }

    }

}
