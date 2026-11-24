using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using org.apache.calcite.sql.type;

using Xunit;

using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.OracleFixture;
using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// Numbers in S, under the asserted set: a typed ordering exact under decision 2, its value beside the raise; a wrong
    /// bound not proven, as it would be were the raise alone; a double's ordering exact on its double slots; and the parse
    /// of a string point a definite cell.
    /// </summary>
    public sealed class RenderingNumberTests
    {

        static readonly JsonDocumentPath TsPath = P("_ts"), NumberPath = P("p"), BodyPath = P("body");

        static readonly string Ts = SqlValue.Spell(TsPath), Number = SqlValue.Spell(NumberPath), Body = SqlValue.Spell(BodyPath);

        const decimal Stamp = 1700000000m;

        static readonly SqlPredicate Later = Cmp(Typed(TsPath, "BIGINT"), ">", SqlValue.Of(Stamp));

        static readonly PathValues NonNegative = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)), PathValues.Above(Bound.AtLeast(0m)));

        /// <summary>
        /// Typed <c>_ts &gt; 1700000000</c> over the integers from 0 is proven Equal: on the cells below, at and above the
        /// literal Calcite answers FALSE, FALSE and TRUE, each beside the raise <c>RETURNING</c> makes, and the service
        /// false, false and true.
        /// </summary>
        [Fact]
        public void ATypedOrderingIsExactUnderDecisionTwo()
        {
            var (verdict, outcomes) = Check(Later, ServiceForm.CompareOf(CosmosServiceTest.Greater, Ts, Of(Stamp)), TsPath, NonNegative);
            verdict.Kind.Should().Be(RenderingVerdictKind.Proven);
            new[] { 1m, Stamp, Stamp + 1 }.Select(x => outcomes!.Cells.Single(c => c.Cell.Contains(Of(x))).Class).Should().Equal(
                new CellClass(Truths.False | Truths.Raises, ServiceOutcomes.False), new CellClass(Truths.False | Truths.Raises, ServiceOutcomes.False),
                new CellClass(Truths.True | Truths.Raises, ServiceOutcomes.True));
        }

        /// <summary>
        /// <c>_ts &gt; 1700000001</c>, written for <c>_ts &gt; 1700000000</c>, is not proven: at 1700000001 the column reads
        /// TRUE and the service answers false. <c>RETURNING</c> raises there, so the cell is no definite refutation (the
        /// column's own reading is decision D12's); the plant that answers the raise alone on an int-sized <c>BIGINT</c>
        /// proves the wrong bound.
        /// </summary>
        [Fact]
        public void AnOffByOneIsNotProvenWhereTheRaiseAloneWouldProveIt()
        {
            var wrong = ServiceForm.CompareOf(CosmosServiceTest.Greater, Ts, Of(Stamp + 1));
            var (verdict, outcomes) = Check(Later, wrong, TsPath, NonNegative);
            verdict.Kind.Should().Be(RenderingVerdictKind.Unproven);
            outcomes!.Cells.Single(c => c.Cell.Contains(Of(Stamp + 1))).Class.Should().Be(new CellClass(Truths.True | Truths.Raises, ServiceOutcomes.False));
            IrEval.Truth(Later, new J.Obj(new SortedDictionary<string, J>(System.StringComparer.Ordinal) { ["_ts"] = new J.Num(Stamp + 1) }), new World(0), IrEval.TypedAs.Column)
                .Should().Be(Truths.True);

            var planted = RenderingTheory.Define(ProbeRows.Measured with
            {
                Pair = (atom, columns, vector, readings) =>
                {
                    var real = CellOutcomes.Of(atom, columns, vector, readings);
                    var cells = ValueSet.From(real.Cells.Select(c => atom.Reader == "typed:BIGINT" && IntSized(c.Cell) ? c with { Class = c.Class with { Calcite = Truths.Raises } } : c));
                    return real with { Cells = cells, Classes = ValueSet.From(cells.Select(c => c.Class)) };
                },
            });
            Check(Later, wrong, TsPath, NonNegative, planted).Verdict.Kind.Should().Be(RenderingVerdictKind.Proven, "the plant answers the raise alone where the column reads the value");

            static bool IntSized(PathCell cell) => cell is PathCell.Numbers { Integral: true } n && n.Side(int.MaxValue + 1m) == -1
                || cell is PathCell.Point { Value: var v } && TryNumberOf(v, out var x) && x <= int.MaxValue;
        }

        /// <summary><c>RETURNING DOUBLE &lt; 100.0</c> over an undeclared path is proven Equal: each double slot is one way.</summary>
        [Fact]
        public void ADoubleOrderingIsExact() =>
            Check(Cmp(Typed(NumberPath, "DOUBLE"), "<", SqlValue.Of(100.0m)), ServiceForm.CompareOf(CosmosServiceTest.Less, Number, Of(100m)), NumberPath, PathValues.Anything)
                .Verdict.Kind.Should().Be(RenderingVerdictKind.Proven);

        /// <summary>
        /// A number Calcite wrote cast is the constant a reading compares with where that reading's row takes it (G8):
        /// <c>RETURNING DOUBLE &lt; CAST(100.0 AS DOUBLE)</c> is proven Equal as the literal is. The 2.5 a cast to
        /// <c>DECIMAL(19, 0)</c> truncates is a constant of <c>RETURNING DECIMAL</c> alone, whose parse rescales the literal
        /// itself, and of no reading that compares the double exactly; and a cast to a <c>DECIMAL</c> its whole digits do not
        /// fit, which raises, denotes nothing, so its comparison is no atom.
        /// </summary>
        [Fact]
        public void ANumberCalciteWroteCastIsTheConstantItsReadingTakes()
        {
            var below = Cmp(Typed(NumberPath, "DOUBLE"), "<", Cast("DOUBLE", SqlValue.Of(100.0m)));
            Check(below, ServiceForm.CompareOf(CosmosServiceTest.Less, Number, Of(100m)), NumberPath, PathValues.Anything).Verdict.Kind.Should().Be(RenderingVerdictKind.Proven);
            Atoms(below).Should().Equal(PredicateAtom.Compare(PredicateAtom.TypedReader("DOUBLE"), "<", Of(100m)));
            Atoms(Cmp(Cast("DOUBLE", Text(BodyPath)), "<=", Cast("DOUBLE", SqlValue.Of(30.5m)))).Should().Equal(
                PredicateAtom.Compare(PredicateAtom.CastReader("DOUBLE", PredicateAtom.TextReader), "<=", Of(30.5m)));

            var moved = new SqlValue.DecimalCast(19, 0, SqlValue.Of(2.5m));
            Atoms(Cmp(Typed(NumberPath, "DOUBLE"), "=", Cast("DOUBLE", moved))).Should().BeEmpty("RETURNING DOUBLE compares the 2 Calcite truncated to, which is not 2.5");
            Atoms(Cmp(Cast("DOUBLE", Text(BodyPath)), "=", Cast("DOUBLE", moved))).Should().BeEmpty("and so does a cast of the accessor");
            Atoms(Cmp(Typed(BodyPath, "DECIMAL"), "=", moved)).Should().Equal([PredicateAtom.Compare(PredicateAtom.TypedReader("DECIMAL"), "=", Of(2.5m))],
                "RETURNING DECIMAL's parse rescales the literal itself");

            Atoms(Cmp(Typed(BodyPath, "DECIMAL"), "=", new SqlValue.DecimalCast(19, 18, SqlValue.Of(50m)))).Should().BeEmpty("50 has two whole digits, DECIMAL(19, 18) one");
            Atoms(Cmp(Typed(BodyPath, "DECIMAL"), "=", new SqlValue.DecimalCast(19, 18, SqlValue.Of(5m)))).Should().Equal(PredicateAtom.Compare(PredicateAtom.TypedReader("DECIMAL"), "=", Of(5m)));
            Atoms(Cmp(Typed(BodyPath, "DECIMAL"), "=", new SqlValue.DecimalCast(1, 1, SqlValue.Of(0.05m)))).Should().Equal([PredicateAtom.Compare(PredicateAtom.TypedReader("DECIMAL"), "=", Of(0.05m))],
                "0.05 has no whole digit, and DECIMAL(1, 1) holds it, moved to 0.0");
        }

        /// <summary>
        /// A reading's row takes a number a cast that drops scale moved only where its atom reads the move: over a stored 2,
        /// <c>= 2.5</c> may be TRUE, as Calcite's 2.5 cast to scale zero is 2
        /// (<c>CalciteJsonValueMeasurementTests.ReturningDecimalReadsAStoredFractionExactlyAndTruncatesItsLiteral</c>).
        /// </summary>
        [Fact]
        public void AReadingTakesAMovedNumberOnlyWhereItsAtomReadsTheMove()
        {
            var moved = ProbeRows.Measured.Comparands.Where(r => r.Moved).ToList();
            moved.Should().NotBeEmpty();
            foreach (var (reading, _, row) in moved)
                PredicateAtom.Compare(reading, "=", Of(2.5m)).OnCell(new PathCell.Point(Of(2m)), ProbeRows.Columns, ProbeRows.ReaderRows).Should().HaveFlag(Truths.True, $"{row} says {reading} takes a moved number");

            PredicateAtom.Compare(PredicateAtom.TypedReader("DOUBLE"), "=", Of(2.5m)).OnCell(new PathCell.Point(Of(2m)), ProbeRows.Columns, ProbeRows.ReaderRows).Should().NotHaveFlag(Truths.True,
                "RETURNING DOUBLE reads no move, and no row says it takes one");
        }

        /// <summary>Each atom S's own analysis reads of a conjunct.</summary>
        static IReadOnlyList<PredicateAtom> Atoms(SqlPredicate conjunct) => [.. RenderingTemplatesTests.AtomsOf([conjunct]).Select(a => a.Atom)];

        /// <summary>
        /// <c>typed:DECIMAL = 2</c> is <c>RETURNING DECIMAL</c>'s parse and a <c>DECIMAL</c> column at once (decision D12): over
        /// a declared string the cell <c>"2"</c>, the literal's rendering, is TRUE to the clause, which parses it, beside the
        /// column's raise, so the path written for the accessor, as M10 writes it, is not refuted there; and a fraction whose
        /// double is 2, which the clause reads as 2 and the column as itself, is TRUE or FALSE beside the service's true.
        /// </summary>
        [Fact]
        public void ADecimalReadsTheClausesParseBesideTheColumns()
        {
            var form = ServiceForm.CompareOf(CosmosServiceTest.Equal, Body, Of(2m));
            var (verdict, outcomes) = Check(Cmp(Typed(BodyPath, "DECIMAL"), "=", SqlValue.Of(2m)), form, BodyPath, PathValues.OfKinds(ValueSet.Of(StringType)));
            outcomes!.Cells.Single(c => c.Cell == new PathCell.Point(Of("2"))).Class.Calcite.Should().Be(Truths.True | Truths.Raises);
            verdict.Kind.Should().Be(RenderingVerdictKind.Unproven);

            (verdict, outcomes) = Check(Cmp(Typed(BodyPath, "DECIMAL"), "=", SqlValue.Of(2m)), form, BodyPath, PathValues.OfKinds(ValueSet.Of(FractionType)));
            outcomes!.Cells.Single(c => c.Cell.Contains(Of(2.0000000000000001m))).Class.Should().Be(new CellClass(Truths.True | Truths.False, ServiceOutcomes.True));
            verdict.Kind.Should().Be(RenderingVerdictKind.Unproven);
        }

        /// <summary>
        /// A cast's parse trims as Java does, every character up to U+0020: <c>CAST(… AS INTEGER) = 12</c> is TRUE of the string
        /// U+0001 then 12, so its path compared with <c>"12"</c> is refuted there; and <c>BIGINT</c> reads text shaped as a
        /// timestamp as one, which no cell says.
        /// </summary>
        [Fact]
        public void ACastsParseTrimsAsJavaDoes()
        {
            var padded = Of("\u000112");
            var (verdict, outcomes) = Check(Cmp(Cast("INTEGER", Text(BodyPath)), "=", SqlValue.Of(12m)), ServiceForm.CompareOf(CosmosServiceTest.Equal, Body, Of("12")), BodyPath,
                PathValues.OneOf(ValueSet.Of(padded, Of("5"))));
            outcomes!.Cells.Single(c => c.Cell == new PathCell.Point(padded)).Class.Should().Be(new CellClass(Truths.True, ServiceOutcomes.False));
            verdict.Kind.Should().Be(RenderingVerdictKind.Refuted);

            var stamp = Of("1990-01-01 00:00:05");
            Check(Cmp(Cast("BIGINT", Text(BodyPath)), "=", SqlValue.Of(5m)), ServiceForm.CompareOf(CosmosServiceTest.Equal, Body, Of("5")), BodyPath, PathValues.OneOf(ValueSet.Of(stamp)))
                .Outcomes!.Cells.Single(c => c.Cell == new PathCell.Point(stamp)).Class.Calcite.Should().Be(Truths.True | Truths.False | Truths.Raises);
        }

        static readonly JsonDocumentPath OtherPath = P("q");

        static readonly string[] Boundaries = ["0", "-0.0", "1", "-1", "2147483648", "-2147483649", "9007199254740992", "-9007199254740992", "9007199254740991"];

        static readonly PathValues WithinOwnDoubles = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)),
            PathValues.Meet(PathValues.Above(Bound.AtLeast(-9007199254740992m)), PathValues.Below(Bound.AtMost(9007199254740992m))));

        static readonly PathValues WithinInteger = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)),
            PathValues.Meet(PathValues.Above(Bound.AtLeast(int.MinValue)), PathValues.Below(Bound.AtMost(int.MaxValue))));

        static readonly string[] Comparisons = [PredicateAtom.Equal, PredicateAtom.NotEqual, PredicateAtom.Less, PredicateAtom.LessOrEqual, PredicateAtom.Greater, PredicateAtom.GreaterOrEqual];

        static SqlPredicate Pair(string op, string type) => new SqlPredicate.Compare(op, Typed(NumberPath, type), Typed(OtherPath, type));

        /// <summary>
        /// Two numbers of one type are parted by the value both readings compare them by (3B): over integers within 2^53 of
        /// zero, every comparison of two <c>BIGINT</c> readings, and of two <c>DOUBLE</c> ones, is Proven under both sets as
        /// the two paths' comparison, of two <c>INTEGER</c> ones within its range too, and so is every comparison of two
        /// <c>DOUBLE</c> readings over fractions, each held as its double; each Proven form keeps on documents at the
        /// boundaries, -0.0 beside 0 among them, exactly what Calcite's column keeps there. Over
        /// every integer neither equality is: past 2^53 a whole number written with a point is read as its double, which a
        /// cell keeps no spelling of, while Azure holds it as the int64 it is, and two doubles may be level where two int64s
        /// are not.
        /// </summary>
        [Fact]
        public void TwoNumbersOfOneTypeAreProvenWhereEveryInhabitantLiesOneWay()
        {
            using var connection = Measurements.MaterialisedTable.Open();
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                foreach (var op in Comparisons)
                {
                    foreach (var (type, values, column, witnesses) in new[]
                    {
                        ("BIGINT", WithinOwnDoubles, SqlTypeName.BIGINT, Boundaries), ("INTEGER", WithinInteger, SqlTypeName.INTEGER, ["0", "-0.0", "1", "-1", "2147483647", "-2147483648"]),
                        ("DOUBLE", WithinOwnDoubles, SqlTypeName.DOUBLE, Boundaries), ("DOUBLE", PathValues.OfKinds(ValueSet.Of(FractionType)), SqlTypeName.DOUBLE, ["0.1", "0.10000000000000001", "1.5", "-2.5", "2.5"]),
                    })
                    {
                        var (answer, run) = Generate(Pair(op, type), set, values);
                        (answer.Kind, run.StopReason).Should().Be((RenderingVerdictKind.Proven, RunStopReason.Completed), $"{type} {op} over {values} under {set}: {answer.Reason}");
                        answer.Best.Should().Be(ServiceForm.ComparePathsOf(TestOf(op), Number, SqlSpelled(OtherPath)));
                        Agrees(connection, op, column, answer.Best!, set, witnesses);
                    }
                }

            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                foreach (var type in new[] { "BIGINT", "DOUBLE" })
                    Generate(Pair(PredicateAtom.Equal, type), set, PathValues.OfKinds(ValueSet.Of(IntegerType))).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{type} = over every integer under {set}");
        }

        /// <summary>
        /// Calcite's <c>DOUBLE</c> reads a stored 2^53 + 1 as the double 2^53, so two <c>DOUBLE</c> readings of 2^53 + 1 and
        /// 2^53 are equal in process (<c>Calcite.ScalarsCompareByValue</c>), where a service holding each as the int64 it is
        /// finds them apart: the spec's witness of a placement by exact value under a double's claim. Over those two points
        /// the cell reads TRUE beside the service's false, so <c>=</c> is not Proven, under the shipped readings or under a
        /// service planted to hold every whole number by its value; and G24's plant, placing it by the exact values, proves it
        /// there, which <see cref="RenderingGateFaultTests.G24_ADoubleClaimPlacedByExactValueIsFoundOnItsWitness"/> catches on
        /// this witness.
        /// </summary>
        [Fact]
        public void TheDoubleOfAStoredIntegerPast2To53IsNotProvenEqualToAnotherWhoseInt64Differs()
        {
            var points = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)), PathValues.OneOf(ValueSet.Of(Of(9007199254740993m), Of(9007199254740992m))));
            var byValue = ProbeRows.Measured with { WholeReadings = [(CosmosAnswer.Numeric, "value"), (CosmosAnswer.NumericPointedAsDouble, "value")] };
            var equal = Pair(PredicateAtom.Equal, "DOUBLE");
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
            {
                Generate(equal, set, points).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, set.ToString());
                var (answer, _) = Generate(equal, set, points, RenderingTheory.Define(byValue));
                answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"held by value under {set}");
                Generate(equal, set, points, RenderingTheory.Define(RenderingGateFaultTests.G24(byValue))).Answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"G24's plant under {set}");
            }

            var witness = new PathCell.Pair(new PathCell.Point(Of(9007199254740993m)), new PathCell.Point(Of(9007199254740992m)), 1, 0);
            Compared(PredicateAtom.Equal, "DOUBLE").OnCell(witness, ProbeRows.Columns, ProbeRows.ReaderRows).Should().Be(Truths.True | Truths.Raises,
                "Calcite's column compares their doubles, and RETURNING DOUBLE raises over digits");
            Compared(PredicateAtom.Equal, "BIGINT").OnCell(witness, ProbeRows.Columns, ProbeRows.ReaderRows).Should().Be(Truths.True | Truths.False,
                "2^53 + 1 written with a point is read as 2^53 by an integer type's column, and as itself written without one");
        }

        /// <summary>
        /// Two <c>TINYINT</c> values compare as unsigned bytes in process, a value below 0 above every other
        /// (<c>Calcite.ScalarsCompareByValue</c>), where the service compares them by value: over integers within ±100, <c>=</c>
        /// and <c>&lt;&gt;</c> of two <c>TINYINT</c> readings are Proven under both sets, each keeping on documents what
        /// Calcite's column keeps there, and an ordering is not, its cell of a value from 0 against one below 0 answered TRUE
        /// in process and false by the service; over integers from 0 to 100, every ordering is Proven too, and keeps what the
        /// column keeps.
        /// </summary>
        [Fact]
        public void TwoTinyintsCompareAsUnsignedBytes()
        {
            using var connection = Measurements.MaterialisedTable.Open();
            PathValues Within(decimal least, decimal most) => PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)), PathValues.Meet(PathValues.Above(Bound.AtLeast(least)), PathValues.Below(Bound.AtMost(most))));
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                foreach (var op in Comparisons)
                {
                    var (answer, _) = Generate(Pair(op, "TINYINT"), set, Within(-100, 100));
                    if (op is PredicateAtom.Equal or PredicateAtom.NotEqual)
                    {
                        answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op} under {set}: {answer.Reason}");
                        Agrees(connection, op, SqlTypeName.TINYINT, answer.Best!, set, ["0", "1", "-1", "5", "-5", "100", "-100"]);
                    }
                    else
                        answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{op} under {set} over integers within ±100");

                    var (natural, _) = Generate(Pair(op, "TINYINT"), set, Within(0, 100));
                    natural.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op} under {set} over integers from 0 to 100: {natural.Reason}");
                    Agrees(connection, op, SqlTypeName.TINYINT, natural.Best!, set, ["0", "1", "5", "100"]);
                }

            var apart = new PathCell.Pair(new PathCell.Point(Of(5m)), new PathCell.Point(Of(-1m)), 1, 1);
            Compared(PredicateAtom.Less, "TINYINT").OnCell(apart, ProbeRows.Columns, ProbeRows.ReaderRows).Should().Be(Truths.True | Truths.Raises,
                "the column reads -1 as the byte 255, above 5, and RETURNING TINYINT raises over every number");
            Compared(PredicateAtom.Less, "TINYINT").OnCell(apart with { Left = new PathCell.Point(Of(-5m)), Order = -1, Doubled = -1 }, ProbeRows.Columns, ProbeRows.ReaderRows)
                .Should().Be(Truths.True | Truths.Raises, "two values below 0 compare by value");
        }

        /// <summary>
        /// Two booleans of one reading compare as booleans, equal exactly where they are the same boolean and false below true
        /// (<c>Calcite.ScalarsCompareByValue</c>), as the service compares them (<c>Service.ComparisonWithinAType</c>, measured
        /// on both targets against a parameter): every comparison of two <c>BOOLEAN</c> readings over booleans is Proven under
        /// both sets, each keeping on documents what Calcite's column keeps, false against false among them. A double's
        /// reading of one path against itself is level, a stored number's double being no NaN: <c>p &lt; p</c> over numbers
        /// is Proven.
        /// </summary>
        [Fact]
        public void TwoBooleansCompareAsBooleans()
        {
            using var connection = Measurements.MaterialisedTable.Open();
            var booleans = PathValues.OfKinds(ValueSet.Of(BooleanType));
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
            {
                foreach (var op in new[] { PredicateAtom.Equal, PredicateAtom.NotEqual, PredicateAtom.Less, PredicateAtom.LessOrEqual, PredicateAtom.Greater, PredicateAtom.GreaterOrEqual })
                {
                    var (answer, _) = Generate(Pair(op, "BOOLEAN"), set, booleans);
                    answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op} under {set}: {answer.Reason}");
                    Agrees(connection, op, SqlTypeName.BOOLEAN, answer.Best!, set, ["true", "false"]);
                }

                Generate(new SqlPredicate.Compare(PredicateAtom.Less, Typed(NumberPath, "DOUBLE"), Typed(NumberPath, "DOUBLE")), set, PathValues.OfKinds(Numbers)).Answer.Kind
                    .Should().Be(RenderingVerdictKind.Proven, $"p < p under {set}");
            }
        }

        /// <summary>
        /// An integer type's reading reads a number by its value only within the type's range, and by its double only where
        /// that is whole within it (<c>Calcite.ColumnReadsWholeNumbersAsItsType</c>, <c>Calcite.CastOfTheAccessorParsesTheRendering</c>),
        /// as against a literal, so a pair cell a side of which it reads no number of raises alone, whatever the other side
        /// holds: two <c>INTEGER</c> readings, the column's with <c>RETURNING</c> and the text's cast, of 3,000,000,001 and
        /// 3,000,000,002 and of a cell of integers past 2^31, and the text cast to <c>BIGINT</c> or <c>INTEGER</c> of 0.5 and
        /// 1.5, a null or an absent path beside each among them, as Calcite fails on each in process. So does each of them,
        /// with <c>RETURNING BIGINT</c>, over a cell of fractions an open bound at 0 holds, from 0 to 0.5 or from -0.5 to 0,
        /// whose bound's double is the one whole double its values' may reach and none does; from 0.5 to 1 the cell holds
        /// 0.99999999999999999, whose double is 1 and which an <c>INTEGER</c> column reads so, and is read. Within the range
        /// the cell lies one way as before; and -2^63 - 1, whose double a <c>BIGINT</c> column reads, is read.
        /// </summary>
        [Fact]
        public void APairSideAnIntegerTypeReadsNoNumberOfRaisesAlone()
        {
            using var connection = Measurements.MaterialisedTable.Open();
            string[] pastDocuments = ["""{"n":3000000001,"m":3000000002}""", """{"n":3000000001}""", """{"n":3000000001,"m":null}""", """{"m":3000000001}""", """{"n":null,"m":3000000001}"""];
            string[] fractionDocuments = ["""{"n":0.5,"m":1.5}""", """{"n":1.5,"m":0.5}""", """{"n":0.5}""", """{"n":0.5,"m":null}""", """{"m":1.5}"""];
            string[] besideZeroDocuments = ["""{"n":0.25,"m":5}""", """{"n":0.0001,"m":1}""", """{"n":-0.25,"m":5}""", """{"n":-0.4999,"m":10}""", """{"n":0.25}""", """{"n":-0.25,"m":null}"""];
            foreach (var op in new[] { "=", "<>", "<", "<=", ">", ">=" })
            {
                foreach (var reading in new[] { "JSON_VALUE(\"d\", '$.{0}' RETURNING INTEGER)", "CAST(JSON_VALUE(\"d\", '$.{0}') AS INTEGER)" })
                    RaisesOnEvery(connection, pastDocuments, string.Format(reading, "n") + $" {op} " + string.Format(reading, "m"));

                foreach (var type in new[] { "BIGINT", "INTEGER" })
                {
                    RaisesOnEvery(connection, fractionDocuments, $"CAST(JSON_VALUE(\"d\", '$.n') AS {type}) {op} CAST(JSON_VALUE(\"d\", '$.m') AS {type})");
                    foreach (var reading in new[] { "JSON_VALUE(\"d\", '$.{0}' RETURNING " + type + ")", "CAST(JSON_VALUE(\"d\", '$.{0}') AS " + type + ")" })
                        RaisesOnEvery(connection, besideZeroDocuments, string.Format(reading, "n") + $" {op} " + string.Format(reading, "m"));
                }

                foreach (var (a, b) in new[] { ("3000000001", "3000000002"), ("3000000001", (string?)null), (null, "3000000001") })
                    new Measurements.MaterialisedTable([("a", SqlTypeName.INTEGER), ("b", SqlTypeName.INTEGER)], [("{}", new[] { a, b })])
                        .Invoking(t => t.Keeps(connection, $"\"a\" {op} \"b\"")).Should().Throw<System.Exception>($"an INTEGER column holding {a ?? "null"} and {b ?? "null"} under {op}");
            }

            var (past, next) = (new PathCell.Point(Of(3000000001m)), new PathCell.Point(Of(3000000002m)));
            var pastInts = new PathCell.Numbers(true, Bound.AtLeast(3000000000m), Bound.AtMost(4000000000m), ValueSet<string>.Empty);
            var (half, oneAndHalf) = (new PathCell.Point(Of(0.5m)), new PathCell.Point(Of(1.5m)));
            PathCell[] nothing = [new PathCell.Null(), new PathCell.Absent()];
            var integerReadings = new[] { PredicateAtom.TypedReader("INTEGER"), PredicateAtom.CastReader("INTEGER", PredicateAtom.TextReader) };
            var casts = new[] { PredicateAtom.CastReader("BIGINT", PredicateAtom.TextReader), PredicateAtom.CastReader("INTEGER", PredicateAtom.TextReader) };
            var integerTypes = integerReadings.Concat(casts).Append(PredicateAtom.TypedReader("BIGINT")).Distinct().ToArray();
            var ones = new PathCell.Numbers(true, Bound.AtLeast(1m), Bound.AtMost(10m), ValueSet<string>.Empty);
            PathCell.Numbers[] besideZero = [new(false, Bound.Above(0m), Bound.Below(0.5m), ValueSet<string>.Empty), new(false, Bound.Above(-0.5m), Bound.Below(0m), ValueSet<string>.Empty)];
            var belowOne = new PathCell.Numbers(false, Bound.Above(0.5m), Bound.Below(1m), ValueSet<string>.Empty);
            foreach (var op in Comparisons)
            {
                foreach (var reader in integerReadings)
                {
                    var atom = Compared(op, reader, reader);
                    foreach (var cell in new[] { new PathCell.Pair(past, next, -1, -1), new PathCell.Pair(next, past, 1, 1), new PathCell.Pair(pastInts, pastInts, -1, -1), new PathCell.Pair(pastInts, pastInts, 0, 0) }
                        .Concat(nothing.SelectMany(n => new[] { new PathCell.Pair(past, n), new PathCell.Pair(n, past) })))
                        atom.OnCell(cell, ProbeRows.Columns, ProbeRows.ReaderRows).Should().Be(Truths.Raises, $"{reader} {op} on {cell}");

                    atom.OnCell(new PathCell.Pair(new PathCell.Point(Of(5m)), new PathCell.Point(Of(7m)), -1, -1), ProbeRows.Columns, ProbeRows.ReaderRows)
                        .Should().Be(Ordered(op, -1), $"{reader} {op} within its range");
                }

                foreach (var reader in casts)
                    foreach (var cell in new[] { new PathCell.Pair(half, oneAndHalf, -1, -1), new PathCell.Pair(oneAndHalf, half, 1, 1) }
                        .Concat(nothing.SelectMany(n => new[] { new PathCell.Pair(half, n), new PathCell.Pair(n, half) })))
                        Compared(op, reader, reader).OnCell(cell, ProbeRows.Columns, ProbeRows.ReaderRows).Should().Be(Truths.Raises, $"{reader} {op} on {cell}");

                Compared(op, PredicateAtom.TypedReader("BIGINT"), PredicateAtom.TypedReader("BIGINT"))
                    .OnCell(new PathCell.Pair(new PathCell.Point(Of(-9223372036854775809m)), new PathCell.Point(Of(0m)), -1, -1), ProbeRows.Columns, ProbeRows.ReaderRows)
                    .Should().HaveFlag(Ordered(op, -1), $"BIGINT {op} reads -2^63 - 1 as its double -2^63");

                foreach (var reader in integerTypes)
                {
                    var atom = Compared(op, reader, reader);
                    foreach (var cell in besideZero.SelectMany(f => new[] { new PathCell.Pair(f, ones, -1, -1), new PathCell.Pair(ones, f, 1, 1) }.Concat(nothing.Select(n => new PathCell.Pair(f, n))))
                        .Append(new PathCell.Pair(besideZero[0], besideZero[1], 1, 1)))
                        atom.OnCell(cell, ProbeRows.Columns, ProbeRows.ReaderRows).Should().Be(Truths.Raises, $"{reader} {op} on {cell}");

                    atom.OnCell(new PathCell.Pair(belowOne, ones, -1, 0), ProbeRows.Columns, ProbeRows.ReaderRows).Should().NotBe(Truths.Raises, $"{reader} {op} reads 0.99999999999999999 as 1");
                }
            }

            new Measurements.MaterialisedTable([("a", SqlTypeName.INTEGER), ("b", SqlTypeName.INTEGER)], [("{}", new[] { "0.99999999999999999", "1" })]).Values(connection, "\"a\" = \"b\"")
                .Should().Equal(new object?[] { true }, "an INTEGER column reads 0.99999999999999999 as its double, 1");

            static Truths Ordered(string op, int order) => op switch
            {
                PredicateAtom.Equal => order == 0,
                PredicateAtom.NotEqual => order != 0,
                PredicateAtom.Less => order < 0,
                PredicateAtom.LessOrEqual => order <= 0,
                PredicateAtom.Greater => order > 0,
                _ => order >= 0,
            } ? Truths.True : Truths.False;
        }

        /// <summary>Holds that Calcite fails on every document, a comparison projected and as a <c>WHERE</c>.</summary>
        static void RaisesOnEvery(System.Data.Common.DbConnection connection, string[] documents, string comparison)
        {
            foreach (var document in documents)
            {
                var table = Measurements.MaterialisedTable.Of([document]);
                table.Values(connection, comparison).Should().AllBeAssignableTo<System.Exception>($"{comparison} projected over {document}");
                table.Invoking(t => t.Keeps(connection, comparison)).Should().Throw<System.Exception>($"{comparison} over {document}");
            }
        }

        /// <summary>A comparison of two readings of a type, with what each one's order holds as S's rows give it.</summary>
        static PredicateAtom Compared(string op, string type) => Compared(op, PredicateAtom.TypedReader(type), PredicateAtom.TypedReader(type));

        /// <summary>A comparison of two readings, with what each one's order holds as S's rows give it.</summary>
        static PredicateAtom Compared(string op, string left, string right) => PredicateAtom.OrderedBy(PredicateAtom.CompareReadings(left, op, right),
            ProbeRows.ProbeTheory.Theory.Get(ProbeRows.ProbeTheory.ReaderOrder.Of(left)), ProbeRows.ProbeTheory.Theory.Get(ProbeRows.ProbeTheory.ReaderOrder.Of(right)));

        static string SqlSpelled(JsonDocumentPath path) => SqlValue.Spell(path);

        static CosmosServiceTest TestOf(string op) => op switch
        {
            PredicateAtom.Equal => CosmosServiceTest.Equal,
            PredicateAtom.NotEqual => CosmosServiceTest.NotEqual,
            PredicateAtom.Less => CosmosServiceTest.Less,
            PredicateAtom.LessOrEqual => CosmosServiceTest.LessOrEqual,
            PredicateAtom.Greater => CosmosServiceTest.Greater,
            _ => CosmosServiceTest.GreaterOrEqual,
        };

        /// <summary>What S generates for a predicate under a set, each place imported as the values given over every band.</summary>
        static (RenderingAnswer Answer, RenderingRun Run) Generate(SqlPredicate root, RenderingSet set, PathValues values, RenderingTheory? theory = null)
        {
            theory ??= ProbeRows.ProbeTheory;
            using var bundle = theory.Open(set);
            var term = bundle.Write(root);
            foreach (var path in root.Places)
                bundle.Import(ProbeRows.Source, path, values, AllBands);
            bundle.Generate(term);
            var run = bundle.RunGenerate(RenderingBundle.WidthOf([root]));
            bundle.Failure.Should().BeNull();
            return (bundle.ReadBest(term), run);
        }

        /// <summary>
        /// Holds a form proven of two readings of a column's type to Calcite's own column in process: on every two values,
        /// each a JSON text, where Calcite answers, the service keeps the document exactly where Calcite's comparison is TRUE.
        /// </summary>
        static void Agrees(System.Data.Common.DbConnection connection, string op, SqlTypeName column, ServiceForm form, RenderingSet set, string[] values)
        {
            var target = set == RenderingSet.Emulator ? RenderingTarget.Emulator : RenderingTarget.Azure;
            var pairs = values.SelectMany(l => values.Select(r => (Left: l, Right: r))).ToList();
            var table = new Measurements.MaterialisedTable([("a", column), ("b", column)], [.. pairs.Select(p => ("{}", new string?[] { p.Left, p.Right }))]);
            var kept = table.Values(connection, $"\"a\" {op} \"b\"");
            for (var i = 0; i < pairs.Count; i++)
            {
                if (kept[i] is System.Exception)
                    continue;

                var document = new J.Obj(new SortedDictionary<string, J>(System.StringComparer.Ordinal) { ["p"] = Parse(pairs[i].Left), ["q"] = Parse(pairs[i].Right) });
                (CosmosEval.On(form, document, target) == ServiceOutcomes.True).Should().Be(kept[i] is true, $"{form} under {set} on {pairs[i].Left}, {pairs[i].Right}");
            }

            static J Parse(string json) => json is "true" or "false" ? new J.Bool(json == "true") : new J.Num(decimal.Parse(json, System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Checks a claim of a form for a conjunct over one path, imported whole, under the asserted set.</summary>
        static (RenderingVerdict Verdict, CellOutcomes? Outcomes) Check(SqlPredicate conjunct, ServiceForm form, JsonDocumentPath path, PathValues values, RenderingTheory? theory = null)
        {
            theory ??= ProbeRows.ProbeTheory;
            using var bundle = theory.Open(RenderingCheckRun.AssertedSet);
            var root = bundle.Write(conjunct);
            bundle.Import(ProbeRows.Source, path, values, AllBands);
            bundle.Claim(root, form);
            bundle.Run().Should().Be(new RenderingRun(RunStopReason.Completed, true, false));
            return (bundle.Read(root, form, Verdict.Equal), bundle.Scope.TryGet(theory.Outcomes.Of(root, form), out var outcomes) ? outcomes : null);
        }

    }

}
