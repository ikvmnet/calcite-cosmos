using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

using Xunit;

using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.ProbeRows;
using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.RenderingRexBuilderTests;
using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// A comparison of two readings (h11): the loader reads one outside the legacy reading, S reads it as an atom of the
    /// two places' pair, whose import is the product of theirs parted by order, and proposes the comparison of the two
    /// paths, which the printer writes with a path on each side. What the service answers of two paths is the literal
    /// comparison's rows, mirrored where only that way round is measured (an assumption Azure confirms at h14b).
    /// </summary>
    public sealed class RenderingPairTests
    {

        static readonly JsonDocumentPath NamePath = JsonDocumentPath.Root.Property("name"), OtherPath = JsonDocumentPath.Root.Property("other");

        static readonly CosmosPredicateLoader.Loading Loading = new(Fields, Readings, CosmosImplementor.DefaultRootAlias);

        static readonly PathValues Strings = PathValues.OfKinds(ValueSet.Of(StringType));

        static readonly ValueSet<string> Ascii = ClassSet(JsonCharacterBand.None);

        static readonly string[] Comparisons = [PredicateAtom.Equal, PredicateAtom.NotEqual, PredicateAtom.Less, PredicateAtom.LessOrEqual, PredicateAtom.Greater, PredicateAtom.GreaterOrEqual];

        static SqlPredicate Pair(string op, JsonDocumentPath left, JsonDocumentPath right) => new SqlPredicate.Compare(op, new SqlValue.Text(left), new SqlValue.Text(right));

        static string Spelled(JsonDocumentPath path) => SqlValue.Spell(path);

        /// <summary>
        /// What S generates for a predicate under a set, each path imported as these values and characters; the rows the run
        /// left, and the most cells a partition holds.
        /// </summary>
        internal static (RenderingAnswer Answer, RenderingRun Run, long Rows, int Cells) Generate(SqlPredicate root, RenderingSet set, PathValues values, ValueSet<string> chars, RenderingTheory? theory = null) =>
            Generate(root, set, _ => values, chars, theory);

        /// <summary>What S generates for a predicate under a set, as above, each path imported as the values it is given.</summary>
        static (RenderingAnswer Answer, RenderingRun Run, long Rows, int Cells) Generate(SqlPredicate root, RenderingSet set, Func<JsonDocumentPath, PathValues> values, ValueSet<string> chars, RenderingTheory? theory = null)
        {
            var defined = theory ?? ProbeTheory;
            using var bundle = defined.Open(set);
            var term = bundle.Write(root);
            foreach (var path in root.Places)
                bundle.Import(Source, path, values(path), chars);

            bundle.Generate(term);
            var run = bundle.RunGenerate(RenderingBundle.WidthOf([root]));
            bundle.Failure.Should().BeNull();
            var cells = bundle.Scope.Rows(defined.Partition).Select(row => ((CellPartition)row.Output!).Cells.Count).DefaultIfEmpty().Max();
            return (bundle.ReadBest(term), run, bundle.Rows, cells);
        }

        /// <summary>The atoms S found of a predicate under the emulator, each path imported as these values over ASCII.</summary>
        static int Atoms(SqlPredicate root, PathValues values)
        {
            using var bundle = ProbeTheory.Open(RenderingSet.Emulator);
            var term = bundle.Write(root);
            foreach (var path in root.Places)
                bundle.Import(Source, path, values, Ascii);

            bundle.Generate(term);
            bundle.RunGenerate(RenderingBundle.WidthOf([root]));
            bundle.Failure.Should().BeNull();
            return bundle.Scope.Rows(ProbeTheory.Ir.Atom).Count();
        }

        /// <summary>
        /// Two readings compared are read as such. Whether two readings are a pair is S's, two raw readings among them
        /// (<see cref="APairIsReadByItsReadingsKindsAndOrders"/>). A pair's atom is assumed by the rule, and S owns every pair
        /// since the switch (h15).
        /// </summary>
        [Fact]
        public void TheLoaderReadsTwoReadingsCompared()
        {
            var rex = Rex.makeCall(SqlStdOperatorTable.LESS_THAN, JsonValue("name", SqlTypeName.VARCHAR), JsonValue("other", SqlTypeName.VARCHAR));
            Loading.Read(rex).Should().Be(Pair(PredicateAtom.Less, NamePath, OtherPath));
            Loading.Read(rex).Places.Should().Equal(NamePath, OtherPath);
            Loading.Read(Rex.makeCall(SqlStdOperatorTable.EQUALS, JsonValue("name", SqlTypeName.ANY), JsonValue("other", SqlTypeName.ANY))).Should().BeOfType<SqlPredicate.Compare>()
                .Which.Places.Should().Equal(NamePath, OtherPath);
            RenderingBundle.IsComputed(Pair(PredicateAtom.Equal, NamePath, OtherPath)).Should().BeTrue("a pair's atom is assumed by the rule");
            RenderingFamily.Owns(Pair(PredicateAtom.Equal, NamePath, OtherPath)).Should().BeTrue("S owns every pair since the switch");
        }

        /// <summary>
        /// Text equal to text over ASCII strings is Proven under the emulator, whose rows say two paths compare as a path
        /// and a literal (<c>Service.TwoPathsCompareAsAPathAndALiteral</c>), as the two paths' comparison, which the printer
        /// writes with no literal bound; and under <c>Production</c>, the probe account having measured the row (run 1). The
        /// pair's atom is assumed by the rule, as the product, and its spelling is both places'.
        /// </summary>
        [Fact]
        public void TextEqualToTextIsProvenAsTheTwoPathsComparison()
        {
            var equal = Pair(PredicateAtom.Equal, NamePath, OtherPath);
            var form = ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, Spelled(NamePath), Spelled(OtherPath));
            var (answer, run, rows, _) = Generate(equal, RenderingSet.Emulator, Strings, Ascii);
            (answer.Kind, run.StopReason).Should().Be((RenderingVerdictKind.Proven, RunStopReason.Completed), answer.Reason);
            answer.Best.Should().Be(form);
            rows.Should().BeLessThan(RenderingBundle.RowLimit);
            Generate(equal, RenderingSet.Production, Strings, Ascii).Answer.Best.Should().Be(form, "the probe account measured two paths in run 1");

            var parameters = new CosmosParameterList();
            RenderingPrinter.Print(form, equal.Places.ToDictionary(Spelled), "c", parameters).Should().Be("(c.name = c.other)");
            RenderingPrinter.Print(ServiceForm.NotOf(ServiceForm.ComparePathsOf(CosmosServiceTest.Less, Spelled(NamePath), Spelled(OtherPath))), equal.Places.ToDictionary(Spelled), "c", parameters)
                .Should().Be("(NOT (c.name < c.other))");
            parameters.Count.Should().Be(0, "no literal is bound");

            using var bundle = ProbeTheory.Open(RenderingSet.Emulator);
            var term = bundle.Write(equal);
            foreach (var path in equal.Places)
                bundle.Import(Source, path, Strings, Ascii);
            bundle.Generate(term);
            bundle.RunGenerate(RenderingBundle.WidthOf([equal])).StopReason.Should().Be(RunStopReason.Completed);
            bundle.Scope.TryGet(ProbeTheory.Assumed.Of(term), out PathValues assumed).Should().BeTrue();
            assumed.Pair.Should().NotBeNull();
            var pair = ProbeTheory.Paired.Of(JsonFactEncoding.Path(NamePath).ToTerm(ProbeTheory.Paths), JsonFactEncoding.Path(OtherPath).ToTerm(ProbeTheory.Paths));
            bundle.Scope.Get(ProbeTheory.Spelling.Of(pair)).Should().Be(PlaceSpellings.Of(Spelled(NamePath), Spelled(OtherPath)));
        }

        /// <summary>
        /// An ordering of ASCII strings is Proven, both orders agreeing below U+D800; over every band it is not, where Calcite's
        /// order by UTF-16 unit and the service's by code point part a surrogate pair from a character above U+DFFF. Over the
        /// high band without U+0000 it is Proven on both targets, the emulator's stored spelling keeping code-point order there,
        /// and over U+0000 the emulator's is not. The
        /// rows each run leaves are recorded against <see cref="RenderingBundle.RowLimit"/> (line 39).
        /// </summary>
        [Fact]
        public void AnOrderingIsProvenOverAsciiAndNotAcrossThePartingBands()
        {
            foreach (var op in new[] { PredicateAtom.Less, PredicateAtom.GreaterOrEqual })
            {
                var ordered = Pair(op, NamePath, OtherPath);
                var (answer, _, rows, cells) = Generate(ordered, RenderingSet.Emulator, Strings, Ascii);
                answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op}: {answer.Reason}");
                answer.Best!.Kind.Should().Be(ServiceFormKind.ComparePaths);
                rows.Should().BeLessThan(RenderingBundle.RowLimit);

                var (across, run, most, product) = Generate(ordered, RenderingSet.Emulator, Strings, AllBands);
                (across.Kind, run.StopReason).Should().Be((RenderingVerdictKind.Unproven, RunStopReason.Completed), op);
                most.Should().BeLessThan(RenderingBundle.RowLimit);

                // The high band without U+0000 (planted_free's U+FDD0): the emulator's stored spelling keeps code-point order.
                var high = ClassSet(JsonCharacterBand.NonAscii | JsonCharacterBand.HighBmp);
                foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production })
                    Generate(ordered, set, Strings, high).Answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op} over the high band under {set}");
                Generate(ordered, RenderingSet.Emulator, Strings, ClassSet(JsonCharacterBand.Nul)).Answer.Kind.Should().Be(RenderingVerdictKind.Unproven, $"{op}: U+0000 stored above U+0001");
                TestContext.Current.TestOutputHelper?.WriteLine($"{op}: rows a bundle {rows} over ASCII ({cells} cells), {most} over every band ({product} cells), of {RenderingBundle.RowLimit}");
            }
        }

        /// <summary>
        /// A side read through a raw column is read by the test as that side meets it: a column on the right of
        /// <c>l &lt; r</c> meets <c>r &gt; l</c>, so its key under <c>&gt;</c> beside any class decides whether the pair
        /// fails whatever either side holds, as it does on the left of the mirrored comparison. Under a column whose
        /// <c>&gt;</c> alone fails, the comparison and its mirror answer alike on every cell, a raise alone.
        /// </summary>
        [Fact]
        public void AColumnOnAPairsRightIsReadByTheMirroredTest()
        {
            var column = PredicateAtom.RawIn("VARCHAR");
            var text = PredicateAtom.TextReader;
            foreach (var (left, right) in new[] { (Of("a"), Of("b")), (Of("b"), Of("a")), (Of("a"), Of("a")) })
            {
                var cell = new PathCell.Point(right);
                var failing = RawTruths.Of(RawKey.On(column, cell, PredicateAtom.Greater, null)!.Value, RawAnswer.Fails);
                foreach (var (op, mirror) in new[] { (PredicateAtom.Less, PredicateAtom.Greater), (PredicateAtom.LessOrEqual, PredicateAtom.GreaterOrEqual) })
                {
                    var compared = PredicateAtom.CompareReadings(text, op, column).OnCell(new PathCell.Pair(new PathCell.Point(left), cell), failing, ReaderRows);
                    var mirrored = PredicateAtom.CompareReadings(column, mirror, text).OnCell(new PathCell.Pair(cell, new PathCell.Point(left)), failing, ReaderRows);
                    mirrored.Should().Be(op == PredicateAtom.Less ? Truths.Raises : mirrored, $"{column} {mirror} {text}, its own test failing");
                    compared.Should().Be(mirrored, $"{text} {op} {column} meets the column as {column} {mirror} {text} does, over {left} and {right}");
                }
            }
        }

        /// <summary>
        /// The emulator's stored spelling is one to one, so two strings it stores are equal exactly where Calcite's are
        /// (<c>Service.EmulatorComparesTheSpellingItIsSent</c>'s keeps), though its order moves U+0000
        /// (<c>Service.StringOrderIsCodePoint</c>'s moves): over strings that may hold U+0000 and U+FDD0, an equality and an
        /// inequality of two paths are Proven under the emulator, bare and beneath a <c>NOT</c>, each Proven form keeping on
        /// documents exactly what Calcite keeps, and no ordering is. <c>Production</c>, whose order moves nothing, answers as a
        /// definition with no keeps at all answers; and that definition, its comparator keeping nothing, still moves the band
        /// under every test, so the emulator proves none of them there. The rows each run leaves are recorded (line 39).
        /// </summary>
        [Fact]
        public void TheEmulatorsSpellingKeepsTwoPathsEqualityPastTheBandItsOrderMoves()
        {
            var stored = ClassSet(JsonCharacterBand.Nul | JsonCharacterBand.HighBmp | JsonCharacterBand.Escape);
            var unkept = RenderingTheory.Define(Measured with { Keeps = [] });
            string[] values = ["", "a", "0", "1", "\0", "a\0", "\0a", "\0\0", "\uFDD0", "\uFDD00", "\uFDD01", "\0\uFDD0", "\uFDD0\0", "a\uFDD0b", "\uE000", "\uFFFF"];
            foreach (var op in Comparisons)
            {
                var keeps = op is PredicateAtom.Equal or PredicateAtom.NotEqual;
                foreach (var ir in new[] { Pair(op, NamePath, OtherPath), new SqlPredicate.Not(Pair(op, NamePath, OtherPath)) })
                {
                    var (answer, run, rows, _) = Generate(ir, RenderingSet.Emulator, Strings, stored);
                    (answer.Kind, run.StopReason).Should().Be((keeps ? RenderingVerdictKind.Proven : RenderingVerdictKind.Unproven, RunStopReason.Completed), $"{ir}: {answer.Reason}");
                    rows.Should().BeLessThan(RenderingBundle.RowLimit);
                    if (keeps)
                        KeepsWhatCalciteKeeps(ir, answer.Best!, values);

                    Generate(ir, RenderingSet.Emulator, Strings, stored, unkept).Answer.Kind.Should().Be(RenderingVerdictKind.Unproven, $"{ir}: with no keeps the band moves under every test");

                    var azure = Generate(ir, RenderingSet.Production, Strings, stored).Answer;
                    var without = Generate(ir, RenderingSet.Production, Strings, stored, unkept).Answer;
                    (azure.Kind, azure.Best).Should().Be((without.Kind, without.Best), $"{ir}: Production's order moves nothing");
                    TestContext.Current.TestOutputHelper?.WriteLine($"{ir}: {answer.Kind} {answer.Best?.Text} under Emulator, rows a bundle {rows}; {azure.Kind} {azure.Best?.Text} under Production");
                }
            }

            static void KeepsWhatCalciteKeeps(SqlPredicate ir, ServiceForm form, string[] values)
            {
                foreach (var left in values)
                    foreach (var right in values)
                    {
                        var document = new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["name"] = new J.Str(left), ["other"] = new J.Str(right) });
                        var kept = IrEval.Truth(ir, document, new World(0)) == Truths.True;
                        (CosmosEval.On(form, document, RenderingTarget.Emulator) == ServiceOutcomes.True).Should().Be(kept,
                            $"{form} on {System.Text.Json.JsonSerializer.Serialize(left)}, {System.Text.Json.JsonSerializer.Serialize(right)}");
                    }
            }
        }

        /// <summary>
        /// What makes two readings a pair is S's (G3): each reading's kind, its type's family in Calcite, and what its order
        /// holds. The raw value through no column, the columns' union, has no kind (one through a column has the column's,
        /// <see cref="ARawValueThroughAVarcharColumnPairsAsItsStrings"/>), and a number read against text is two kinds, so S
        /// makes no atom of either and neither is proven; a text place against another is an atom of their pair. A cast of
        /// the text to <c>DOUBLE</c>
        /// reads <c>'NaN'</c> as a NaN, which compares as nothing alike, itself included (<c>Calcite.ANaNComparesAsNothingAlike</c>),
        /// so not even its diagonal is placed, and over strings no comparison of it with itself is proven where the text's
        /// own is; were its order to hold equal values read alike equal, the diagonal would be proven, and wrong on
        /// <c>'NaN'</c>. Nor is the comparison of two paths read so, where a cell holds the one string on both: S's rows give
        /// the reading no order, so a cell holding <c>'NaN'</c> twice may be FALSE (G7).
        /// </summary>
        [Fact]
        public void APairIsReadByItsReadingsKindsAndOrders()
        {
            var raw = new SqlPredicate.Compare(PredicateAtom.Equal, new SqlValue.Raw(NamePath), new SqlValue.Raw(OtherPath));
            var across = new SqlPredicate.Compare(PredicateAtom.Less, new SqlValue.Typed(NamePath, "INTEGER"), new SqlValue.Text(OtherPath));
            foreach (var none in new[] { raw, across })
            {
                Atoms(none, PathValues.Anything).Should().Be(0, $"{none} is no pair");
                Generate(none, RenderingSet.Emulator, PathValues.Anything, Ascii).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, none.ToString());
            }

            Atoms(Pair(PredicateAtom.Less, NamePath, OtherPath), Strings).Should().Be(1);

            var cast = new SqlValue.Cast("DOUBLE", new SqlValue.Text(NamePath));
            var reflexive = RenderingTheory.Define(Measured with { ReaderOrders = [.. Measured.ReaderOrders, (PredicateAtom.CastReader("DOUBLE", PredicateAtom.TextReader), PredicateAtom.Reflexive)] });
            foreach (var op in new[] { PredicateAtom.Equal, PredicateAtom.LessOrEqual })
            {
                var diagonal = new SqlPredicate.Compare(op, cast, cast);
                Atoms(diagonal, Strings).Should().Be(1);
                Generate(diagonal, RenderingSet.Emulator, Strings, Ascii).Answer.Kind.Should().Be(RenderingVerdictKind.Unproven, $"{op}: 'NaN' read as a double is not itself");
                Generate(diagonal, RenderingSet.Emulator, Strings, Ascii, reflexive).Answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op}, the order planted reflexive");
                Generate(Pair(op, NamePath, NamePath), RenderingSet.Emulator, Strings, Ascii).Answer.Kind.Should().Be(RenderingVerdictKind.Proven, op);

                var apart = new SqlPredicate.Compare(op, cast, new SqlValue.Cast("DOUBLE", new SqlValue.Text(OtherPath)));
                Generate(apart, RenderingSet.Emulator, Strings, Ascii).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{op}: 'NaN' on two paths read as doubles is unequal");
            }

            // On a cell of one string on both sides, a reading S's rows give no order is not placed: 'NaN' twice may be FALSE.
            var doubled = PredicateAtom.CastReader("DOUBLE", PredicateAtom.TextReader);
            var orders = ProbeTheory.Theory.Get(ProbeTheory.ReaderOrder.Of(doubled));
            orders.Contains(PredicateAtom.Reflexive).Should().BeFalse("Calcite.ANaNComparesAsNothingAlike gives a double's reading no reflexive order");
            var nan = new PathCell.Pair(new PathCell.Point(Of("NaN")), new PathCell.Point(Of("NaN")), 0);
            PredicateAtom.OrderedBy(PredicateAtom.CompareReadings(doubled, PredicateAtom.Equal, doubled), orders, orders).OnCell(nan, Columns, ReaderRows)
                .Should().HaveFlag(Truths.False, "two NaNs compare as nothing alike");
        }

        /// <summary>A path's raw value read through a column, as the loader reads a field its declared type names (rawtyped).</summary>
        static SqlValue.Raw Through(JsonDocumentPath path, string column) => new(path) { Column = column };

        /// <summary>A comparison of two readings, with what each one's order holds as S's rows give it (G3).</summary>
        static PredicateAtom Compared(string reader, string op, string against) =>
            PredicateAtom.OrderedBy(PredicateAtom.CompareReadings(reader, op, against), OrdersOf(reader), OrdersOf(against));

        static ValueSet<string> OrdersOf(string reader) => ProbeTheory.Theory.TryGet(ProbeTheory.ReaderOrder.Of(reader), out ValueSet<string> orders) ? orders : ValueSet<string>.Empty;

        /// <summary>
        /// A raw value read through a column is of the column's type (3B), as Calcite types a column's value by the column, and
        /// a <c>VARCHAR</c> column orders a string by its UTF-16 units (<c>Calcite.RawNullIsSqlNull</c>), so it reads a string
        /// as itself: its comparison with the text is an atom of their pair, placed on a cell of two strings by the order the
        /// cell parts them by, and over ASCII strings every comparison is Proven under both sets either way round, as the two
        /// paths' comparison, each Proven form keeping on documents exactly what Calcite keeps.
        /// </summary>
        [Fact]
        public void ARawValueThroughAVarcharColumnPairsAsItsStrings()
        {
            var varchar = PredicateAtom.RawIn("VARCHAR");
            ProbeTheory.Theory.Get(ProbeTheory.ReaderOrder.Of(varchar)).AsEnumerable().Should().Equal(PredicateAtom.Itself);
            var below = new PathCell.Pair(new PathCell.Point(Of("a")), new PathCell.Point(Of("b")), -1);
            Compared(varchar, PredicateAtom.Less, PredicateAtom.TextReader).OnCell(below, Columns, ReaderRows).Should().Be(Truths.True);
            Compared(PredicateAtom.TextReader, PredicateAtom.Equal, varchar).OnCell(below, Columns, ReaderRows).Should().Be(Truths.False);

            // Calcite in process: a VARCHAR column holding the raw path's string, and the accessor's text of the other path's in
            // the row's document, as the row's measurement asks them.
            string[] ascii = ["", "a", "ab", "b", "B", "~", "a b"];
            var rows = ascii.SelectMany(column => ascii.Select(accessor => (Column: column, Accessor: accessor))).ToArray();
            var table = new Measurements.MaterialisedTable([("v", SqlTypeName.VARCHAR)],
                rows.Select(r => ($"{{\"w\":{System.Text.Json.JsonSerializer.Serialize(r.Accessor)}}}", new string?[] { System.Text.Json.JsonSerializer.Serialize(r.Column) })).ToArray());
            using var connection = Measurements.MaterialisedTable.Open();
            foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production })
                foreach (var op in Comparisons)
                {
                    var sql = op == PredicateAtom.NotEqual ? "<>" : op;
                    var raw = new SqlPredicate.Compare(op, Through(NamePath, "VARCHAR"), new SqlValue.Text(OtherPath));
                    var text = new SqlPredicate.Compare(op, new SqlValue.Text(NamePath), Through(OtherPath, "VARCHAR"));
                    foreach (var (ir, rawLeft, calcite) in new[] { (raw, true, $"\"v\" {sql} JSON_VALUE(\"d\", '$.w')"), (text, false, $"JSON_VALUE(\"d\", '$.w') {sql} \"v\"") })
                    {
                        Atoms(ir, Strings).Should().Be(1, ir.ToString());
                        var (answer, run, count, _) = Generate(ir, set, Strings, Ascii);
                        (answer.Kind, run.StopReason).Should().Be((RenderingVerdictKind.Proven, RunStopReason.Completed), $"{ir} under {set}: {answer.Reason}");
                        answer.Best!.Kind.Should().Be(ServiceFormKind.ComparePaths);
                        count.Should().BeLessThan(RenderingBundle.RowLimit);

                        // The form keeps on each document what Calcite keeps, either way round; and, the text on the left, what the
                        // reader's IR evaluation keeps, which reads a VARCHAR column's value on a comparison's right side alone.
                        var kept = table.Ask(connection, calcite)[0];
                        var target = set == RenderingSet.Emulator ? RenderingTarget.Emulator : RenderingTarget.Azure;
                        for (var i = 0; i < rows.Length; i++)
                        {
                            var (name, other) = rawLeft ? (rows[i].Column, rows[i].Accessor) : (rows[i].Accessor, rows[i].Column);
                            var document = new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["name"] = new J.Str(name), ["other"] = new J.Str(other) });
                            var sent = CosmosEval.On(answer.Best!, document, target) == ServiceOutcomes.True;
                            sent.Should().Be(kept[i] == 'T', $"{answer.Best} under {set} on {name}, {other}, against Calcite's {calcite}");
                            if (rawLeft == false)
                                sent.Should().Be(IrEval.Truth(ir, document, new World(0)) == Truths.True, $"{answer.Best} under {set} on {name}, {other}");
                        }
                    }
                }
        }

        /// <summary>
        /// A raw value read through any other column is a pair of its kind but placed by no order, so over two strings its
        /// cell is TRUE or FALSE and nothing is proven: an <c>ANY</c> orders across types by raising, a <c>VARIANT</c> has no
        /// ordering, and a <c>CHAR</c> column's row measured it beside a literal and a parameter alone, never beside another
        /// reading (<c>Calcite.ACharColumnComparesTheStringItHolds</c>), so no row orders any of them by the strings it holds.
        /// </summary>
        [Fact]
        public void ARawValueThroughAnyOtherColumnIsUnplaced()
        {
            var below = new PathCell.Pair(new PathCell.Point(Of("a")), new PathCell.Point(Of("b")), -1);
            (string Column, string? Against, string Op)[] pairs =
            [
                ("ANY", "ANY", PredicateAtom.Less), ("ANY", "ANY", PredicateAtom.Equal), ("VARIANT", "VARIANT", PredicateAtom.Equal),
                ("CHAR", null, PredicateAtom.Equal), ("CHAR", null, PredicateAtom.Less),
            ];
            foreach (var (column, against, op) in pairs)
            {
                var reader = PredicateAtom.RawIn(column);
                OrdersOf(reader).Contains(PredicateAtom.Itself).Should().BeFalse(column);
                var other = against is null ? PredicateAtom.TextReader : PredicateAtom.RawIn(against);
                Compared(reader, op, other).OnCell(below, Columns, ReaderRows).Should().Be(Truths.True | Truths.False, $"{reader} {op} {other}");

                var ir = new SqlPredicate.Compare(op, Through(NamePath, column), against is null ? new SqlValue.Text(OtherPath) : Through(OtherPath, against));
                Atoms(ir, Strings).Should().Be(1, $"{ir} is a pair of one kind");
                foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production })
                    Generate(ir, set, Strings, Ascii).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{ir} under {set}");
            }
        }

        /// <summary>
        /// A <c>VARIANT</c> ordering does not compile, whatever either side holds (<c>Calcite.RawNullIsSqlNull</c>), so a pair
        /// of two <c>VARIANT</c> columns ordered raises alone on every cell, a null or an absent side among them, as the column
        /// does against a literal, and is never proven: every class of its cells is one Calcite raises on alone. Its
        /// equality compiles, and its cells read no raise.
        /// </summary>
        [Fact]
        public void ATwoPathVariantOrderingRaisesOnEveryCellAndIsNeverProven()
        {
            var variant = PredicateAtom.RawIn("VARIANT");
            PathCell[] sides = [new PathCell.Point(Of("x")), new PathCell.Point(Of(30m)), new PathCell.Point(Of(true)), new PathCell.Null(), new PathCell.Absent(),
                new PathCell.Strings(null, null, ValueSet<string>.Empty, Ascii), new PathCell.Structure(ObjectType)];
            var cells = sides.SelectMany(left => sides.Select(right => new PathCell.Pair(left, right))).Append(new PathCell.Pair(sides[0], sides[0], 0)).ToList();
            foreach (var op in new[] { PredicateAtom.Less, PredicateAtom.LessOrEqual, PredicateAtom.Greater, PredicateAtom.GreaterOrEqual })
            {
                foreach (var cell in cells)
                    Compared(variant, op, variant).OnCell(cell, Columns, ReaderRows).Should().Be(Truths.Raises, $"{op} on {cell}");

                var ir = new SqlPredicate.Compare(op, Through(NamePath, "VARIANT"), Through(OtherPath, "VARIANT"));
                Atoms(ir, PathValues.Anything).Should().Be(1);
                foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production })
                    foreach (var values in new[] { PathValues.Anything, Strings, PathValues.OfKinds(ValueSet.Of(NullType, PathValues.AbsentKind)) })
                        Generate(ir, set, values, Ascii).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{op} under {set} over {values}");
            }

            foreach (var cell in cells)
                Compared(variant, PredicateAtom.Equal, variant).OnCell(cell, Columns, ReaderRows).Should().NotHaveFlag(Truths.Raises, $"= on {cell}");
        }

        /// <summary>
        /// A <c>VARIANT</c> column ordered against itself is simplified by Calcite before it compiles, and answers
        /// (<c>CalciteVariantMeasurementTests.ARawNullIsSqlNullAndAnotherTypeIsUnequal</c>), where the rendering graph
        /// reads each cell of its pair as a raise alone. That is harmless: no agreement over a raise alone is lifted, so it
        /// is never proven, and it weakens to the path's presence, Calcite's filter above answering it.
        /// </summary>
        [Fact]
        public void AVariantColumnOrderedAgainstItselfIsNeverProvenAndWeakensToPresence()
        {
            foreach (var op in new[] { PredicateAtom.Less, PredicateAtom.LessOrEqual, PredicateAtom.Greater, PredicateAtom.GreaterOrEqual })
            {
                var ir = new SqlPredicate.Compare(op, Through(NamePath, "VARIANT"), Through(NamePath, "VARIANT"));
                foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production })
                    foreach (var values in new[] { PathValues.Anything, Strings })
                    {
                        var answer = Generate(ir, set, values, Ascii).Answer;
                        answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{op} under {set} over {values}");
                        answer.Weakening?.Text.Should().Be("IS_DEFINED($[\"name\"])", $"{op} under {set} over {values} sends the path's presence");
                    }
            }
        }

        /// <summary>
        /// A side whose column fails every comparison over the class it holds raises alone on each cell of it, whatever the
        /// other side holds, a null or an absent one among them, as Calcite raises there (<c>CalciteVariantMeasurementTests</c>):
        /// a <c>VARIANT</c>'s cast to text over a structure (<c>Calcite.CastOfARawValueToText</c>), and a <c>VARCHAR</c> or a
        /// <c>CHAR</c> column over a number, a boolean or a structure, which the reader reads as no string
        /// (<c>Calcite.RawNullIsSqlNull</c>), and its cast to text. A <c>VARIANT</c>'s cast of anything else is a string or
        /// null, and an <c>ANY</c> ordering raises across types alone, so neither raises alone beside a null. So a path holding
        /// only structures, cast from a <c>VARIANT</c> and compared with one holding only null, is never proven: Calcite fails
        /// on every row.
        /// </summary>
        [Fact]
        public void ASideItsColumnFailsRaisesAloneWhateverTheOtherHolds()
        {
            PathCell[] structures = [new PathCell.Structure(ObjectType), new PathCell.Structure(ArrayType)];
            PathCell[] scalars = [new PathCell.Point(Of("x")), new PathCell.Point(Of(30m)), new PathCell.Point(Of(true)), new PathCell.Null(), new PathCell.Absent()];
            PathCell[] others = [.. scalars, .. structures];
            PathCell[] nonStrings = [new PathCell.Point(Of(30m)), new PathCell.Point(Of(true)), .. structures];
            string CastOf(string column) => PredicateAtom.InColumn(PredicateAtom.CastReader("VARCHAR", PredicateAtom.RawReader), column);

            var failing = structures.Select(side => (Reader: CastOf("VARIANT"), Side: side))
                .Concat(new[] { "VARCHAR", "CHAR" }.SelectMany(column => nonStrings.SelectMany(side => new[] { (PredicateAtom.RawIn(column), side), (CastOf(column), side) })))
                .ToList();
            foreach (var op in Comparisons)
            {
                foreach (var (reader, side) in failing)
                    foreach (var other in others)
                    {
                        Compared(reader, op, PredicateAtom.TextReader).OnCell(new PathCell.Pair(side, other), Columns, ReaderRows).Should().Be(Truths.Raises, $"{reader} {op} text on ({side}, {other})");
                        Compared(PredicateAtom.TextReader, op, reader).OnCell(new PathCell.Pair(other, side), Columns, ReaderRows).Should().Be(Truths.Raises, $"text {op} {reader} on ({other}, {side})");
                    }

                foreach (var side in scalars)
                    Compared(CastOf("VARIANT"), op, PredicateAtom.TextReader).OnCell(new PathCell.Pair(side, new PathCell.Null()), Columns, ReaderRows).Should().NotHaveFlag(Truths.Raises, $"{op} on ({side}, null)");

                foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production })
                {
                    SqlPredicate compare = new SqlPredicate.Compare(op, new SqlValue.Cast("VARCHAR", Through(NamePath, "VARIANT")), new SqlValue.Text(OtherPath));
                    foreach (var ir in new[] { compare, new SqlPredicate.Not(compare) })
                        Generate(ir, set, path => PathValues.OfKinds(path == NamePath ? ValueSet.Of(ObjectType, ArrayType) : ValueSet.Of(NullType)), Ascii)
                            .Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{ir} under {set}");
                }
            }

            foreach (var structure in structures)
                Compared(PredicateAtom.RawIn("ANY"), PredicateAtom.Less, PredicateAtom.RawIn("ANY")).OnCell(new PathCell.Pair(structure, new PathCell.Null()), Columns, ReaderRows)
                    .Should().Be(Truths.Unknown, "an ANY ordering of a structure against a null is unknown");
        }

        /// <summary>
        /// A pair's key reads the union of what each way of reading it the set settled answers (G3): the left against a
        /// literal of the right's value, the right against the left's with the comparator mirrored, and a side absent. The
        /// union is what the row choice was, the direct row where measured and the mirrored otherwise, since wherever a set
        /// settled both ways round the shipped rows answer alike; were one to answer otherwise, the pair would read both and
        /// prove less, never more.
        /// </summary>
        [Fact]
        public void BothWaysRoundAnswerAlikeWhereverASetSettledThem()
        {
            var kinds = Enum.GetValues<CosmosValueClass>();
            var both = 0;
            foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production, RenderingSet.Portable })
                foreach (var (test, _, reads) in Measured.PairReadings.Where(r => r.Swapped == false))
                    foreach (var (_, _, mirrored) in Measured.PairReadings.Where(r => r.Swapped && r.Test == test))
                        foreach (var left in kinds)
                            foreach (var right in kinds)
                                if (ProbeTheory.Theory.TryGet(ProbeTheory.Final.Of(MeasuredKey.Of(reads, right, left), set), out ValueSet<CosmosAnswer> direct)
                                    && ProbeTheory.Theory.TryGet(ProbeTheory.Final.Of(MeasuredKey.Of(mirrored, left, right), set), out ValueSet<CosmosAnswer> other))
                                {
                                    both++;
                                    direct.AsEnumerable().Should().Equal(other.AsEnumerable(), $"{test} of {left} and {right} under {set}");
                                }

            both.Should().BeGreaterThan(0);
        }

        /// <summary>
        /// Two integers past 2^53, and two paths that may hold anything, are not proven: S parts a pair of numbers by value and
        /// by double (3B), and two <c>BIGINT</c> readings of two numbers past 2^53 that share a double may be read by value or
        /// by double, a whole number written with a point being read as its double, which a cell keeps no spelling of
        /// (<c>RenderingNumberTests</c> proves them within 2^53 of zero); and a value of one kind against another's is not the
        /// literal's row.
        /// </summary>
        [Fact]
        public void TwoIntegersPast2To53AndTwoAnythingsAreNotProven()
        {
            var numbers = new SqlPredicate.Compare(PredicateAtom.Less, new SqlValue.Typed(NamePath, "BIGINT"), new SqlValue.Typed(OtherPath, "BIGINT"));
            Generate(numbers, RenderingSet.Emulator, PathValues.OfKinds(ValueSet.Of(IntegerType)), Ascii).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven);
            Generate(Pair(PredicateAtom.Equal, NamePath, OtherPath), RenderingSet.Emulator, PathValues.Anything, AllBands).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven);
        }

        /// <summary>
        /// A path against itself is the diagonal: <c>name &lt; name</c> is FALSE wherever it is a string and <c>name = name</c>
        /// TRUE, the service's equal, so both are Proven under the emulator over ASCII strings; over the bands its stored
        /// order reads apart (U+0000) the order row leaves anything, which the emulator's rule keeps.
        /// </summary>
        [Fact]
        public void APathAgainstItselfIsTheDiagonal()
        {
            foreach (var op in new[] { PredicateAtom.Less, PredicateAtom.Equal })
            {
                var (answer, _, _, _) = Generate(Pair(op, NamePath, NamePath), RenderingSet.Emulator, Strings, Ascii);
                answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op}: {answer.Reason}");
            }
        }

        /// <summary>
        /// A side absent is undefined and a right side null reads as the literal null (the two-path row's own outcomes, on
        /// both targets). Over strings that may be absent every comparison of two paths is Proven under both sets; over
        /// strings that may be null, two nulls are equal to the service and unknown to Calcite, so = is not proved there and
        /// &lt; is; a typed integer against itself is the diagonal, null or absent alike. Each Proven form keeps on
        /// documents exactly what Calcite keeps.
        /// </summary>
        [Fact]
        public void APairReadsAnAbsentSideAndANullFromTheRow()
        {
            var absent = PathValues.OfKinds(ValueSet.Of(StringType, PathValues.AbsentKind));
            var nullable = PathValues.OfKinds(ValueSet.Of(StringType, NullType, PathValues.AbsentKind));
            J?[] values = [null, new J.Null(), new J.Str(""), new J.Str("a"), new J.Str("b")];
            foreach (var set in new[] { RenderingSet.Emulator, RenderingSet.Production })
            {
                foreach (var op in Comparisons)
                {
                    var ir = Pair(op, NamePath, OtherPath);
                    var (answer, run, _, _) = Generate(ir, set, absent, Ascii);
                    (answer.Kind, run.StopReason).Should().Be((RenderingVerdictKind.Proven, RunStopReason.Completed), $"{op} under {set}: {answer.Reason}");
                    Agrees(ir, answer.Best!, set, values.Where(v => v is not J.Null));
                    if (Generate(ir, set, nullable, Ascii).Answer is { Kind: RenderingVerdictKind.Proven, Best: { } best })
                        Agrees(ir, best, set, values);
                }

                Generate(Pair(PredicateAtom.Equal, NamePath, OtherPath), set, nullable, Ascii).Answer.Kind.Should().Be(RenderingVerdictKind.Unproven, "two nulls are equal at the service alone");
                Generate(Pair(PredicateAtom.Less, NamePath, OtherPath), set, nullable, Ascii).Answer.Kind.Should().Be(RenderingVerdictKind.Proven, "two nulls are less at neither");
                var diagonal = new SqlPredicate.Compare(PredicateAtom.Less, new SqlValue.Typed(NamePath, "INTEGER"), new SqlValue.Typed(NamePath, "INTEGER"));
                Generate(diagonal, set, PathValues.OfKinds(ValueSet.Of(IntegerType, NullType, PathValues.AbsentKind)), Ascii).Answer.Kind
                    .Should().Be(RenderingVerdictKind.Proven, $"an integer against itself under {set}");
            }

            static void Agrees(SqlPredicate ir, ServiceForm form, RenderingSet set, IEnumerable<J?> values)
            {
                var target = set == RenderingSet.Emulator ? RenderingTarget.Emulator : RenderingTarget.Azure;
                foreach (var left in values)
                    foreach (var right in values)
                    {
                        var fields = new SortedDictionary<string, J>(StringComparer.Ordinal);
                        if (left is not null)
                            fields["name"] = left;
                        if (right is not null)
                            fields["other"] = right;
                        var kept = IrEval.Truth(ir, new J.Obj(fields), new World(0)) == Truths.True;
                        (CosmosEval.On(form, new J.Obj(fields), target) == ServiceOutcomes.True).Should().Be(kept, $"{form} under {set} on {left?.ToString() ?? "absent"}, {right?.ToString() ?? "absent"}");
                    }
            }
        }

        /// <summary>
        /// What S proves of a pair under the emulator, each Proven form judged on documents by the two oracles: Calcite's
        /// truth on each is TRUE exactly where the service keeps it. Over ASCII every comparison is Proven; over every band,
        /// whatever is Proven is held to strings holding U+0000, a surrogate pair, a character above it and one between.
        /// Under <c>Production</c> whatever is Proven over every band is held to the same strings on Azure's model.
        /// </summary>
        [Fact]
        public void EveryProvenPairKeepsWhatCalciteKeeps()
        {
            string[] ascii = ["", "a", "ab", "b", "B", "~", "a b"], wide = [.. ascii, "\0", "a\0", "é", "😀", "～", "￿", "a😀"];
            string[] high = [.. ascii, "é", "～", "￿", "﷐", "a﷐", "﷐0", "﷐1", "﷐~", "﷏", "﷑"];
            foreach (var op in Comparisons)
            {
                var ir = Pair(op, NamePath, OtherPath);
                var (answer, _, _, _) = Generate(ir, RenderingSet.Emulator, Strings, Ascii);
                answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op}: {answer.Reason}");
                Agrees(ir, answer.Best!, RenderingSet.Emulator, ascii);

                var (stored, _, _, _) = Generate(ir, RenderingSet.Emulator, Strings, ClassSet(JsonCharacterBand.NonAscii | JsonCharacterBand.HighBmp));
                stored.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op} over the high band: {stored.Reason}");
                Agrees(ir, stored.Best!, RenderingSet.Emulator, high);

                if (Generate(ir, RenderingSet.Emulator, Strings, AllBands).Answer is { Kind: RenderingVerdictKind.Proven, Best: { } best })
                    Agrees(ir, best, RenderingSet.Emulator, wide);
                if (Generate(ir, RenderingSet.Production, Strings, AllBands).Answer is { Kind: RenderingVerdictKind.Proven, Best: { } azure })
                    Agrees(ir, azure, RenderingSet.Production, wide);
            }

            static void Agrees(SqlPredicate ir, ServiceForm form, RenderingSet set, string[] values)
            {
                var target = set == RenderingSet.Emulator ? RenderingTarget.Emulator : RenderingTarget.Azure;
                foreach (var left in values)
                    foreach (var right in values)
                    {
                        var document = new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["name"] = new J.Str(left), ["other"] = new J.Str(right) });
                        var kept = IrEval.Truth(ir, document, new World(0)) == Truths.True;
                        (CosmosEval.On(form, document, target) == ServiceOutcomes.True).Should().Be(kept, $"{form} under {set} on {Json(left)}, {Json(right)}");
                    }
            }

            static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);
        }

    }

}
