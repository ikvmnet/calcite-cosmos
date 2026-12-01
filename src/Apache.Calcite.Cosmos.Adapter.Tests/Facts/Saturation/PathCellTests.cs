using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using Xunit;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

using Import = (string Path, Apache.Calcite.Cosmos.Facts.Saturation.PathValues Values, Eggnog.ValueSet<string> Classes);

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// The cells an import is cut into (<see cref="PathCell.Split"/>): every value the import admits lies in exactly one,
    /// and every cell holds one the import admits.
    /// </summary>
    /// <remarks>
    /// Imports are drawn from population D's values and edges, with classes of characters, and cut at its literals, at
    /// strings where the two orders part, and at the doubles numbers round to, rounding boundaries among them. A cell is
    /// asked of population D's values, the strings of every band, and what lies either side of each cut.
    /// </remarks>
    public sealed class PathCellTests
    {

        const int Trials = 1000;

        static readonly string[] Scalars = Declaration.Values.Where(v => v.IsScalar).Select(v => v.Encoded).Concat(Declaration.BandedStrings.Select(Of)).ToArray();

        static readonly decimal[] Edges = { -1m, 0m, 2.5m, 7m, 10m, 30m };

        static readonly string[] Cuts =
        {
            Of(""), Of("30"), Of("bikes"), Of("x"), Of("true"), Of(""), Of("😀"), Of("�"),
            Of(-1m), Of(0m), Of(2.5m), Of(7m), Of(30m), Of(1e30), Of(true), NullValue, Of(0.1m), Of(9007199254740993m), Of(9007199254740994.4m),
        };

        /// <summary>Every value an import admits lies in exactly one of its cells, and a value it refuses in none.</summary>
        [Fact]
        public void CellsCoverTheImportAndDoNotOverlap()
        {
            var faults = new List<string>();
            foreach (var (facts, cuts) in Cases())
            {
                var cells = PathCell.Split(facts.Path, facts.Values, facts.Classes, cuts).Cells;
                foreach (var value in Values(cuts))
                {
                    var holding = cells.Where(c => c.Contains(Encode(value))).ToList();
                    if (holding.Count != (Admitted(facts, value) ? 1 : 0))
                        faults.Add($"{Show(value)} lies in [{string.Join("; ", holding)}] of {Show(facts, cuts)}");
                }
            }

            faults.Should().BeEmpty();
        }

        /// <summary>A split keeps a cell for every value the import admits; the plant drops the absent path's.</summary>
        [Fact]
        public void SplitDropsNothingTheImportAdmits()
        {
            static List<string> Dropped(Func<string, PathValues, ValueSet<string>, ValueSet<CutPoint>, CellPartition> split) => Cases().SelectMany(c =>
            {
                var cells = split(c.Facts.Path, c.Facts.Values, c.Facts.Classes, c.Cuts).Cells;
                return Values(c.Cuts).Where(v => Admitted(c.Facts, v) && cells.Any(cell => cell.Contains(Encode(v))) == false).Select(v => $"{Show(v)} of {Show(c.Facts, c.Cuts)}");
            }).ToList();

            Dropped(PathCell.Split).Should().BeEmpty();
            Dropped((path, values, classes, cuts) =>
            {
                var planted = PathCell.Split(path, values, classes, cuts);
                return planted with { Cells = planted.Cells.Where(c => c is not PathCell.Absent) };
            }).Should().NotBeEmpty("the plant drops the absent path's cell");
        }

        /// <summary>Every cell's witness lies in it, and the import admits it; the plant keeps the strings below <c>""</c>.</summary>
        [Fact]
        public void EveryCellIsInhabited()
        {
            static List<string> Uninhabited(Func<string, PathValues, ValueSet<string>, ValueSet<CutPoint>, CellPartition> split) => Cases()
                .SelectMany(c => split(c.Facts.Path, c.Facts.Values, c.Facts.Classes, c.Cuts).Cells.Where(cell => cell.Contains(cell.Witness()) == false || Admitted(c.Facts, Decode(cell.Witness())) == false)
                    .Select(cell => $"{cell}'s witness {cell.Witness() ?? "absent"}, of {Show(c.Facts, c.Cuts)}"))
                .ToList();

            Uninhabited(PathCell.Split).Should().BeEmpty();
            Uninhabited((path, values, classes, cuts) =>
            {
                var planted = PathCell.Split(path, values, classes, cuts);
                return values.Kinds.Contains(StringType) && values.Values is null
                    ? planted with { Cells = planted.Cells.Add(new PathCell.Strings(null, Of(""), ValueSet<string>.Empty, classes)) }
                    : planted;
            }).Should().NotBeEmpty("the plant keeps the interval below the empty string");
        }

        /// <summary>
        /// A fraction cell's witness search ends at a decimal's last digit, and finds what the interval holds there: the
        /// fractions whose double is zero, as their rounding interval holds them, at the end it holds, where the halving
        /// reached 0, an integer, and stood still forever; nothing where both ends are left out; and the one decimal between
        /// two ends two apart at the last digit.
        /// </summary>
        [Fact]
        public async Task AFractionsWitnessEndsAtTheLastDigit()
        {
            var tiny = new decimal(1, 0, 0, false, 28);
            var cases = new (PathCell.Numbers Cell, decimal? Witness)[]
            {
                (Fractions(Bound.AtLeast(-tiny), Bound.AtMost(tiny)), -tiny),
                (Fractions(Bound.Above(-tiny), Bound.AtMost(tiny)), tiny),
                (Fractions(Bound.Above(-tiny), Bound.Below(tiny)), null),
                (Fractions(Bound.Above(0.1000000000000000000000000001m), Bound.Below(0.1000000000000000000000000003m)), 0.1000000000000000000000000002m),
            };

            foreach (var (cell, witness) in cases)
            {
                var search = Task.Run(cell.Witness, TestContext.Current.CancellationToken);
                (await Task.WhenAny(search, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken))).Should().BeSameAs(search, $"{cell}'s witness search ends");
                var found = await search;
                (found is null ? null : (decimal?)NumberOf(found)).Should().Be(witness, $"{cell} holds {witness?.ToString() ?? "nothing"}");
                if (found is not null)
                    cell.Contains(found).Should().BeTrue($"{cell} holds its witness {found}");
            }
        }

        static PathCell.Numbers Fractions(Bound lower, Bound upper) => new(false, lower, upper, ValueSet<string>.Empty);

        /// <summary>The numbers a pair is asked of: 0, ±2^31, ±2^53 and ±(2^53 + 1) beside, 2^63 - 1, -2^63, and fractions two of which share a double.</summary>
        static readonly decimal[] Boundaries =
        [
            0m, 1m, -1m, 2147483647m, 2147483648m, -2147483648m, -2147483649m, 9007199254740991m, 9007199254740992m, 9007199254740993m, 9007199254740994m,
            -9007199254740992m, -9007199254740993m, 9223372036854775807m, -9223372036854775808m, 0.1m, 0.10000000000000001m, 1.5m, 2.5m, -2.5m, 6m,
            6.0000000000000001m, 9007199254740992.5m, 9007199254740993.5m, 9007199254740991.5m, -9007199254740992.5m,
        ];

        /// <summary>The imports a pair's sides are drawn from: every integer, every fraction, every number, integers within 2^53 of zero, a few about 2^53, and two points.</summary>
        static readonly PathValues[] NumberImports =
        [
            PathValues.OfKinds(ValueSet.Of(IntegerType)),
            PathValues.OfKinds(ValueSet.Of(FractionType)),
            PathValues.OfKinds(Numbers),
            PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)), PathValues.Meet(PathValues.Above(Bound.AtLeast(-9007199254740992m)), PathValues.Below(Bound.AtMost(9007199254740992m)))),
            PathValues.Meet(PathValues.OfKinds(Numbers), PathValues.Meet(PathValues.Above(Bound.AtLeast(9007199254740990m)), PathValues.Below(Bound.AtMost(9007199254740995m)))),
            PathValues.Meet(PathValues.OfKinds(Numbers), PathValues.OneOf(ValueSet.Of(Of(9007199254740992m), Of(9007199254740993m)))),
        ];

        /// <summary>
        /// A pair of numbers is parted by value and by double at once (3B): over every two imports of numbers, cut at the
        /// boundaries or at none, each two numbers both sides admit lie in exactly one cell, the one whose order is how the
        /// left lies against the right and whose doubles' order is how their doubles lie; and each cell's comparison, where
        /// it gives one way, is the way every inhabitant lies however each side is read, by value, by double or either.
        /// </summary>
        [Fact]
        public void APairOfNumbersIsPartedByValueAndByDouble()
        {
            (bool, bool)[] ways = [(true, false), (false, true), (true, true)];
            var cutsets = new[] { ValueSet<CutPoint>.Empty, ValueSet.From(Boundaries.Select(b => new CutPoint(Of(b), CutKind.Literal))) };
            var (faults, pairs, placed) = (new List<string>(), 0, 0);
            foreach (var left in NumberImports)
                foreach (var right in NumberImports)
                    foreach (var cuts in cutsets)
                    {
                        var cells = PathCell.Split(PlaceSpellings.Of("$[\"a\"]", "$[\"b\"]"), PathValues.Product(left, AllBands, right, AllBands), AllBands, cuts).Cells.Cast<PathCell.Pair>().ToList();
                        foreach (var x in Boundaries.Where(x => PopulationD.Admits(left, new J.Num(x))))
                            foreach (var y in Boundaries.Where(y => PopulationD.Admits(right, new J.Num(y))))
                            {
                                pairs++;
                                var (order, doubled) = (x.CompareTo(y), Math.Sign(DoubleBound.Of(x).CompareTo(DoubleBound.Of(y))));
                                var holding = cells.Where(c => c.Left.Contains(Of(x)) && c.Right.Contains(Of(y)) && c.Order == order && c.Doubled == doubled).ToList();
                                if (holding.Count != 1)
                                {
                                    faults.Add($"{x} against {y} lies in [{string.Join("; ", cells.Where(c => c.Left.Contains(Of(x)) && c.Right.Contains(Of(y))))}] of {left} x {right}");
                                    continue;
                                }

                                foreach (var l in ways)
                                    foreach (var r in ways)
                                        if (holding[0].Compared(l, r) is int sign)
                                        {
                                            placed++;
                                            foreach (var a in Read(x, l))
                                                foreach (var b in Read(y, r))
                                                    if (a.CompareTo(b) != sign)
                                                        faults.Add($"{holding[0]} read {l} against {r} lies {sign}, where {x} read as {a} lies {a.CompareTo(b)} against {y} read as {b}");
                                        }
                            }
                    }

            TestContext.Current.TestOutputHelper?.WriteLine($"{pairs} pairs, {placed} placed readings");
            faults.Should().BeEmpty();
            placed.Should().BePositive();

            // A number read by value is itself, and by double its double, exactly.
            static IEnumerable<decimal> Read(decimal x, (bool Value, bool Double) way) =>
                new[] { way.Value ? x : (decimal?)null, way.Double && JsonValues.TryExactly(DoubleBound.Of(x), out var d) ? (decimal?)d : null }.OfType<decimal>();
        }

        /// <summary>
        /// Where two numbers' doubles are level and the side read by its value is a point, the other side read by its double
        /// is the point's own double, so the cell lies as the point's rounding does: fractions from 2^53 - 1 to 2^53, whose
        /// doubles reach 2^53, against 2^53 + 1, which rounds down onto it, lie below, read by double against value; against
        /// 2^53, its own double, level; and 2^53 + 1 read by value against them lies above. Where the side read by value is a
        /// cell, of integers past 2^53, the cell lies no one way.
        /// </summary>
        [Fact]
        public void ALevelPairWhoseValueSideIsAPointLiesAsThePointsRounding()
        {
            var fractions = new PathCell.Numbers(false, Bound.AtLeast(9007199254740991m), Bound.AtMost(9007199254740992m), ValueSet<string>.Empty);
            var (byDouble, byValue) = ((false, true), (true, false));
            new PathCell.Pair(fractions, new PathCell.Point(Of(9007199254740993m)), -1, 0).Compared(byDouble, byValue).Should().Be(-1, "2^53 + 1 rounds down onto 2^53");
            new PathCell.Pair(fractions, new PathCell.Point(Of(9007199254740992m)), -1, 0).Compared(byDouble, byValue).Should().Be(0, "2^53 is its own double");
            new PathCell.Pair(new PathCell.Point(Of(9007199254740993m)), fractions, 1, 0).Compared(byValue, byDouble).Should().Be(1, "read by value, 2^53 + 1 lies above the double 2^53");
            var past = new PathCell.Numbers(true, Bound.Above(9007199254740992m), Bound.Below(9007199254740996m), ValueSet<string>.Empty);
            new PathCell.Pair(fractions, past, -1, 0).Compared(byDouble, byValue).Should().BeNull("a cell of integers past 2^53 is no point, and its values round either way");
        }

        /// <summary>
        /// Two integers within 2^53 of zero are never level by double where they are not by value, so a pair of them is parted
        /// three ways; two past it, or a fraction beside them, may be, and is parted five: below and above each with its doubles
        /// apart or level.
        /// </summary>
        [Fact]
        public void TwoNumbersArePartedLevelByDoubleOnlyWhereTheirDoublesMayTie()
        {
            static ValueSet<(int?, int?)> Orders(PathValues left, PathValues right) => ValueSet.From(PathCell.Split(PlaceSpellings.Of("$[\"a\"]", "$[\"b\"]"),
                PathValues.Product(left, AllBands, right, AllBands), AllBands, ValueSet<CutPoint>.Empty).Cells.Cast<PathCell.Pair>().Select(c => (c.Order, c.Doubled)));

            Orders(NumberImports[3], NumberImports[3]).Should().BeEquivalentTo(new (int?, int?)[] { (-1, -1), (0, 0), (1, 1) });
            Orders(NumberImports[0], NumberImports[0]).Should().BeEquivalentTo(new (int?, int?)[] { (-1, -1), (-1, 0), (0, 0), (1, 0), (1, 1) });
            Orders(NumberImports[3], NumberImports[1]).Should().BeEquivalentTo(new (int?, int?)[] { (-1, -1), (-1, 0), (1, 0), (1, 1) });
            Orders(NumberImports[5], NumberImports[5]).Should().BeEquivalentTo(new (int?, int?)[] { (-1, 0), (0, 0), (1, 0) }, "2^53 and 2^53 + 1 share a double");
        }

        /// <summary>
        /// A fraction's double is whole only where the fraction rounds onto it, which none does onto 0: a cell of fractions an
        /// open bound at 0 holds, from 0 to 0.5, from -0.5 to 0, from -0.5 to 0.5 or from 0 to 0.9, holds no whole double
        /// within an <c>INTEGER</c>'s range, though its bound's double is the one its values' doubles reach
        /// (<see cref="PathCell.Numbers.WholeDoubles"/>, which reads the bound's double inclusive for the truths it feeds); from
        /// 0.5 to 1 it holds 0.99999999999999999, whose double is 1, and beside 2^31 - 1 one rounding onto it; a cell of
        /// integers is read as before.
        /// </summary>
        [Fact]
        public void AFractionsDoubleIsWholeOnlyWhereOneRoundsOntoIt()
        {
            static PathCell.Numbers Fractions(Bound lower, Bound upper) => new(false, lower, upper, ValueSet<string>.Empty);
            var (least, most) = ((double)int.MinValue, Math.BitDecrement((double)int.MaxValue + 1));
            foreach (var (cell, holds) in new (PathCell.Numbers Cell, bool Holds)[]
            {
                (Fractions(Bound.Above(0m), Bound.Below(0.5m)), false),
                (Fractions(Bound.Above(-0.5m), Bound.Below(0m)), false),
                (Fractions(Bound.Above(-0.5m), Bound.Below(0.5m)), false),
                (Fractions(Bound.Above(0m), Bound.AtMost(0.9m)), false),
                (Fractions(Bound.AtLeast(0.25m), Bound.AtMost(0.75m)), false),
                (Fractions(Bound.Above(2147483647.5m), Bound.Below(2147483648m)), false),
                (Fractions(Bound.Above(0.5m), Bound.Below(1m)), true),
                (Fractions(Bound.Above(-1m), Bound.Below(-0.5m)), true),
                (Fractions(Bound.Above(1m), Bound.Below(1.5m)), true),
                (Fractions(Bound.Above(-0.5m), Bound.Below(1.5m)), true),
                (Fractions(Bound.Above(2147483647m), Bound.Below(2147483648m)), true),
                (new PathCell.Numbers(true, Bound.AtLeast(1m), Bound.AtMost(10m), ValueSet<string>.Empty), true),
                (new PathCell.Numbers(true, Bound.AtLeast(3000000000m), Bound.AtMost(4000000000m), ValueSet<string>.Empty), false),
            })
                cell.HoldsWholeDouble(least, most).Should().Be(holds, $"{cell}");

            Fractions(Bound.Above(0m), Bound.Below(0.5m)).WholeDoubles(least, most).Should().Be((0d, 0d), "the open bound's double is read inclusive");
            Fractions(Bound.Above(0.5m), Bound.Below(1m)).Contains(Of(0.99999999999999999m)).Should().BeTrue();
            DoubleBound.Of(0.99999999999999999m).Should().Be(1d);
            DoubleBound.Of(2147483647.0000001m).Should().Be(2147483647d);
        }

        /// <summary>Two booleans are parted equal or unequal, false below true; a place against itself lies on its diagonal, one value both sides.</summary>
        [Fact]
        public void TwoBooleansArePartedEqualOrUnequal()
        {
            var booleans = PathValues.OfKinds(ValueSet.Of(BooleanType));
            var cells = PathCell.Split(PlaceSpellings.Of("$[\"a\"]", "$[\"b\"]"), PathValues.Product(booleans, AllBands, booleans, AllBands), AllBands, ValueSet<CutPoint>.Empty).Cells
                .Cast<PathCell.Pair>().ToList();
            cells.Select(c => (((PathCell.Point)c.Left).Value, ((PathCell.Point)c.Right).Value, c.Order)).Should().BeEquivalentTo(new[]
            {
                (Of(true), Of(true), (int?)0), (Of(true), Of(false), 1), (Of(false), Of(true), -1), (Of(false), Of(false), 0),
            });
            cells.Should().OnlyContain(c => c.Doubled == null);
            cells.Where(c => c.Order == 0).Should().OnlyContain(c => c.OneValue, "two equal booleans are one value");

            var diagonal = PathCell.Split(PlaceSpellings.Of("$[\"a\"]", "$[\"a\"]"), PathValues.Product(NumberImports[0], AllBands, NumberImports[0], AllBands), AllBands, ValueSet<CutPoint>.Empty).Cells;
            diagonal.Cast<PathCell.Pair>().Should().OnlyContain(c => c.OneValue, "a place against itself is one value on both sides");
            PathCell.Split(PlaceSpellings.Of("$[\"a\"]", "$[\"b\"]"), PathValues.Product(NumberImports[0], AllBands, NumberImports[0], AllBands), AllBands, ValueSet<CutPoint>.Empty).Cells
                .Cast<PathCell.Pair>().Should().OnlyContain(c => c.OneValue == false, "two numbers off the diagonal may be written apart");
        }

        /// <summary>Imports, classes and cuts, drawn as population D draws a declaration: from its values and edges.</summary>
        static IEnumerable<(Import Facts, ValueSet<CutPoint> Cuts)> Cases()
        {
            var random = new Random(20261020);
            T[] Some<T>(T[] from, int about) => from.Where(_ => random.Next(from.Length) < about).ToArray();

            for (var i = 0; i < Trials; i++)
            {
                var x = PathValues.OfKinds(ValueSet.From(PathValues.AllKinds.Where(_ => random.Next(4) > 0)));
                if (random.Next(4) == 0)
                    x = PathValues.Meet(x, PathValues.OneOf(ValueSet.From(Some(Scalars, 3))));
                if (random.Next(2) == 0)
                    x = PathValues.Meet(x, PathValues.Not(Scalars[random.Next(Scalars.Length)]));
                if (random.Next(3) == 0)
                    x = PathValues.Meet(x, PathValues.Above(new Bound(Edges[random.Next(Edges.Length)], random.Next(2) == 0)));
                if (random.Next(3) == 0)
                    x = PathValues.Meet(x, PathValues.Below(new Bound(Edges[random.Next(Edges.Length)], random.Next(2) == 0)));

                var classes = ValueSet.From(AllBands.Where(_ => random.Next(2) == 0));
                yield return (("$[\"a\"]", x, classes), ValueSet.From(Some(Cuts, 4).SelectMany(c => IsExactNumber(c) && random.Next(2) == 0
                    ? new[] { new CutPoint(c, CutKind.Literal), new CutPoint(c, CutKind.Double) } : [new CutPoint(c, CutKind.Literal)])));
            }
        }

        /// <summary>
        /// The values a case's cells are asked of: an absent path, population D's, the strings of every band, and each
        /// cut with what lies beside it — a unit more or less, U+0000 or a letter appended, a number one, two, a half or a
    /// rounding's width away.
        /// </summary>
        static IEnumerable<J?> Values(ValueSet<CutPoint> cuts)
        {
            var values = new List<J?> { null };
            values.AddRange(Declaration.Values);
            values.AddRange(Declaration.BandedStrings.Select(s => new J.Str(s)));
            foreach (var cut in cuts.Select(c => c.Value))
            {
                if (IsString(cut) && StringOf(cut) is var t)
                    values.AddRange(new[] { t, t + "\0", t + "a" }.Concat(t.Length == 0 ? Array.Empty<string>() : new[] { t[..^1], t[..^1] + (char)(t[^1] + 1), t[..^1] + (char)(t[^1] - 1) })
                        .Select(s => new J.Str(s)));

                if (TryNumberOf(cut, out var c))
                    values.AddRange(new[] { c, c - 1, c + 1, c - 2, c + 2, c - 0.5m, c + 0.5m, c + 0.0m, c - 0.00000000000000001m, c + 0.00000000000000001m }.Select(n => new J.Num(n)));
            }

            return values;
        }

        /// <summary>A value as a cell holds it: in <c>JsonValues</c>' spelling, a structure as its type, absent as null.</summary>
        internal static string? Encode(J? value) => value switch
        {
            null => null,
            J.Obj => ObjectType + "|",
            J.Arr => ArrayType + "|",
            _ => value.Encoded,
        };

        /// <summary>A value back from a cell's spelling, a structure empty.</summary>
        internal static J? Decode(string? value) => value is null ? null : TypeOf(value) switch
        {
            ObjectType => new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal)),
            ArrayType => new J.Arr(new List<J>()),
            NullType => new J.Null(),
            BooleanType => new J.Bool(value == Of(true)),
            StringType => new J.Str(StringOf(value)),
            _ => TryNumberOf(value, out var x) ? new J.Num(x) : new J.Huge(ApproximateOf(value)!.Value),
        };

        /// <summary>Whether an import admits a value: one its path may hold, and a string whose characters its classes allow.</summary>
        internal static bool Admitted(Import facts, J? value) =>
            PopulationD.Admits(facts.Values, value) && (value is not J.Str s || BandsOfText(s.Value).IsSubsetOf(facts.Classes));

        internal static string Show(J? value) => value is null ? "absent" : value.ToString();

        static string Show(Import facts, ValueSet<CutPoint> cuts) =>
            $"{facts.Values} in [{string.Join(",", facts.Classes.AsEnumerable())}] cut at {string.Join(", ", cuts.Select(c => c.Value))}";

    }

}
