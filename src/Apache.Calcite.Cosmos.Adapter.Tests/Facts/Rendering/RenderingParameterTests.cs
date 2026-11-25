using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

using Xunit;

using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.OracleFixture;
using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.ProbeRows;
using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.RenderingRexBuilderTests;
using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// S reads a parameter as a place of its own (3B, <c>DESIGN.md</c>, <i>S reads a parameter as a place of its own</i>): a
    /// comparison with one is an atom of the pair of the place it is compared with and the parameter's place, which holds its
    /// type's values and null within its type's range and every band its set can send, read by the parameter's own reading,
    /// which raises nowhere; and the gate chooses among the comparison bare, beside the parameter's null test, and with the
    /// path's tests. Until the switch the translator writes every conjunct holding a parameter, so these are asked of S
    /// directly.
    /// </summary>
    public sealed class RenderingParameterTests
    {

        static readonly JsonDocumentPath NamePath = P("name"), IdPath = P("id"), KindPath = P("kind");

        static readonly string[] Comparisons = [PredicateAtom.Equal, PredicateAtom.NotEqual, PredicateAtom.Less, PredicateAtom.LessOrEqual, PredicateAtom.Greater, PredicateAtom.GreaterOrEqual];

        static readonly ValueSet<string> Ascii = ClassSet(JsonCharacterBand.None);

        static readonly PathValues Strings = PathValues.OfKinds(ValueSet.Of(StringType)), NullableStrings = PathValues.OfTypes(ValueSet.Of(StringType, NullType));

        /// <summary>Integers within 2^53 of zero, each of which a double holds.</summary>
        static readonly PathValues Integers = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)),
            PathValues.Meet(PathValues.Above(Bound.AtLeast(-9007199254740992m)), PathValues.Below(Bound.AtMost(9007199254740992m))));

        /// <summary>Each SQL type a parameter's reading is of, and a reading of a path of its kind it is compared with.</summary>
        static readonly (string Type, SqlValue Reading)[] Typed =
        [
            ("VARCHAR", Text(NamePath)), ("CHAR", Text(NamePath)),
            .. new[] { "TINYINT", "SMALLINT", "INTEGER", "BIGINT", "FLOAT", "REAL", "DOUBLE", "DECIMAL", "BOOLEAN" }.Select(type => (type, OracleFixture.Typed(NamePath, type))),
        ];

        /// <summary>The place of a parameter, as the bundle writes it.</summary>
        static Term<JPath> PlaceOf(long ordinal, string type) => ProbeTheory.ParamPlace.Of(ProbeTheory.Ir.Parameter.Of(ordinal, type));

        /// <summary>
        /// What S generates for a predicate under a set, each path imported as these values and characters, the run held under
        /// <see cref="RenderingBundle.RowLimit"/> (kill line 39); and what <paramref name="read"/> reads of the bundle after it.
        /// </summary>
        static (RenderingAnswer Answer, T Read) Generate<T>(SqlPredicate root, RenderingSet set, Func<JsonDocumentPath, PathValues> values, ValueSet<string> chars,
            Func<RenderingBundle, Pred, T> read)
        {
            using var bundle = ProbeTheory.Open(set);
            var term = bundle.Write(root);
            foreach (var path in root.Places)
                bundle.Import(Source, path, values(path), chars);

            bundle.Generate(term);
            var run = bundle.RunGenerate(RenderingBundle.WidthOf([root]));
            (bundle.Failure, run.StopReason).Should().Be((null, RunStopReason.Completed), root.ToString());
            bundle.Rows.Should().BeLessThan(RenderingBundle.RowLimit / 100, "a comparison with a parameter is a small bundle");
            return (bundle.ReadBest(term), read(bundle, term));
        }

        static RenderingAnswer Generate(SqlPredicate root, RenderingSet set, PathValues values, ValueSet<string> chars) =>
            Generate(root, set, _ => values, chars, (_, _) => 0).Answer;

        /// <summary>
        /// Each type's parameter place holds the kinds of value the type holds and SQL's null, an integer type's within its
        /// limits and any other's unbounded, under every set; a string type's every band but those its set sends no string
        /// holding, and a number's or a boolean's none, an empty row the pair's product reads. No <c>UUID</c>, <c>DATE</c>,
        /// <c>TIMESTAMP</c>, <c>VARIANT</c> or <c>ANY</c> parameter has a reading of a kind, so none pairs and none has a
        /// place; and only the types the kinds name have a range.
        /// </summary>
        [Fact]
        public void EachTypesPlaceHoldsItsValuesAndNullWithinItsRange()
        {
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                foreach (var (type, reading) in Typed)
                {
                    var (_, (import, chars)) = Generate(Cmp(reading, PredicateAtom.Equal, Param(0, type)), set, _ => PathValues.Anything, AllBands, (bundle, _) =>
                        (bundle.Scope.TryGet(ProbeTheory.ParamImport.Of(0L, PlaceOf(0, type)), out PathValues held) ? held : null,
                         bundle.Scope.TryGet(ProbeTheory.ImportedChars.Of(PlaceOf(0, type)), out ValueSet<string> classes) ? classes : null));
                    var kinds = ValueSet.From(Measured.TypeKinds.Where(k => k.Type == type).Select(k => k.Kind)).Add(NullType);
                    import.Should().NotBeNull(type);
                    import!.Kinds.Should().BeEquivalentTo(kinds, type);
                    import.IsPresent.Should().BeTrue("a parameter is never absent");
                    (import.Lower, import.Upper).Should().Be(PredicateAtom.IntegerLimits(type) is var (least, most) ? (Bound.AtLeast(least), Bound.AtMost(most)) : ((Bound?)null, (Bound?)null), type);
                    var unsendable = ProbeTheory.Theory.Get(ProbeTheory.Unsendable.Of(set));
                    chars.Should().BeEquivalentTo(kinds.Contains(StringType) ? ValueSet.From(AllBands.Where(b => unsendable.Contains(b) == false)) : ValueSet<string>.Empty, type);
                    unsendable.Should().Contain(UnpairedClass, "no lone surrogate is sent a target");
                }

            var kinded = Measured.ReaderKinds.Select(k => k.Reader).ToHashSet();
            foreach (var type in new[] { "UUID", "DATE", "TIMESTAMP", "VARIANT", "ANY" })
                kinded.Should().NotContain(PredicateAtom.ParameterReader(type), "no typed reading is of " + type);
            foreach (var type in new[] { "UUID", "DATE", "TIMESTAMP" })
                ProbeTheory.Theory.TryGet(ProbeTheory.TypeRange.Of(type), out PathValues _).Should().BeFalse("the kinds name no " + type);
            Measured.TypeKinds.Select(k => k.Type).Distinct().Should().OnlyContain(type => ProbeTheory.Theory.Check(Fact.Exists(ProbeTheory.TypeRange.Of(type))));

            var (_, none) = Generate(Cmp(Cast("DATE", Text(NamePath)), PredicateAtom.Equal, Param(0, "DATE")), RenderingSet.Production, _ => PathValues.Anything, AllBands,
                (bundle, _) => bundle.Scope.Rows(ProbeTheory.ParamImport).Count());
            none.Should().Be(0, "a DATE parameter pairs with nothing at 3B");
        }

        /// <summary>
        /// A parameter's reading reads a value of its type as itself and null as null, and no row says it raises: its null
        /// test is FALSE over each class its type holds and TRUE over null (<c>Calcite.AParameterComparesAsItsComparand</c>),
        /// and on a pair cell its side is not null over a value, UNKNOWN over null, and raises nowhere. Its order is the typed
        /// reading's of its type.
        /// </summary>
        [Fact]
        public void AParametersReadingIsItsValueAndNullAndRaisesNowhere()
        {
            foreach (var (type, reading) in Typed)
            {
                var reader = PredicateAtom.ParameterReader(type);
                var rows = ReaderRows[reader];
                var classes = Measured.CalciteReadings.Where(r => r.Reader == reader && r.Answer == CalciteRead.Itself).Select(r => r.Kind).ToList();
                classes.Should().NotBeEmpty(type);
                foreach (var kind in classes)
                    rows.WholeOf(kind, CosmosServiceTest.IsNull).Should().Be(Truths.False, $"{type} over {kind}");
                rows.WholeOf(CosmosValueClass.Null, CosmosServiceTest.IsNull).Should().Be(Truths.True, type);
                rows.Whole.Should().OnlyContain(w => (w.Truths & Truths.Raises) == 0, type + " raises nowhere");
                rows.Cites.Should().Contain("Calcite.AParameterComparesAsItsComparand");
                ProbeTheory.Theory.Get(ProbeTheory.ReaderOrder.Of(reader)).Should().BeEquivalentTo(ProbeTheory.Theory.Get(ProbeTheory.ReaderOrder.Of(PredicateAtom.TypedReader(type))),
                    "Calcite types the parameter as its comparand, so it orders as the typed reading of its type");

                // On a pair cell of a value of its type and the parameter's null, UNKNOWN; and beside the parameter's own value,
                // TRUE where both orders say how two values compare: beside whatever raise the path's reading makes reading its
                // side, its null test's (a RETURNING BIGINT over an int-sized number, Calcite.ColumnReadsWholeNumbersAsItsType),
                // and no other.
                var path = reading is SqlValue.Text ? PredicateAtom.TextReader : PredicateAtom.TypedReader(type);
                var (left, right) = (ProbeTheory.Theory.Get(ProbeTheory.ReaderOrder.Of(path)), ProbeTheory.Theory.Get(ProbeTheory.ReaderOrder.Of(reader)));
                var atom = PredicateAtom.OrderedBy(PredicateAtom.CompareReadings(path, PredicateAtom.Equal, reader), left, right);
                var held = classes.Contains(CosmosValueClass.String) ? Of("x") : classes.Contains(CosmosValueClass.True) ? Of(true) : Of(type == "BIGINT" ? 5_000_000_000m : PredicateAtom.IntegerLimits(type) is null ? 2.5m : 5m);
                var value = new PathCell.Point(held);
                var raise = PredicateAtom.IsNull(path).OnCell(value, Columns, ReaderRows) & Truths.Raises;
                atom.OnCell(new PathCell.Pair(value, new PathCell.Null()), Columns, ReaderRows).Should().Be(Truths.Unknown | raise, type + " beside the parameter's null");
                var placed = right.Overlaps(ValueSet.Of(PredicateAtom.Itself, PredicateAtom.ExactValue, PredicateAtom.DoubleValue, PredicateAtom.BooleanValue, PredicateAtom.UnsignedValue));
                if (raise == Truths.None)
                    atom.OnCell(new PathCell.Pair(value, value, 0, 0), Columns, ReaderRows).Should().Be(placed ? Truths.True : Truths.True | Truths.False, type + " beside its own value");
            }
        }

        /// <summary>
        /// The guard is the gate's choice (G1): over a path that may be null or absent, the comparison holds bare where SQL's
        /// null at either side is not kept by the service either, beside the parameter's null test where two nulls would be
        /// kept, and with the path's tests where the service keeps a null or an absent path against a value; twelve operators
        /// and positions, as the translator's guard table writes them, and under the emulator's set the equalities alike. Over
        /// a path never null the comparison is bare but where the parameter's own null is kept by the service, under
        /// <c>&lt;&gt;</c> at <c>Pos</c> and <c>=</c> beneath a <c>NOT</c>, where only its null test writes it.
        /// </summary>
        [Fact]
        public void TheGateChoosesTheParametersNullTestAndThePathsTestsWhereSqlsNullNeedsThem()
        {
            var nullable = new Dictionary<(string, RenderPosition), TemplateId>
            {
                [(PredicateAtom.Equal, RenderPosition.Pos)] = TemplateId.ParameterGuarded, [(PredicateAtom.NotEqual, RenderPosition.Pos)] = TemplateId.ParameterRestricted,
                [(PredicateAtom.Less, RenderPosition.Pos)] = TemplateId.ComparePaths, [(PredicateAtom.LessOrEqual, RenderPosition.Pos)] = TemplateId.ParameterGuarded,
                [(PredicateAtom.Greater, RenderPosition.Pos)] = TemplateId.ComparePaths, [(PredicateAtom.GreaterOrEqual, RenderPosition.Pos)] = TemplateId.ParameterGuarded,
                [(PredicateAtom.Equal, RenderPosition.Neg)] = TemplateId.ParameterCompleted, [(PredicateAtom.NotEqual, RenderPosition.Neg)] = TemplateId.ParameterGuarded,
                [(PredicateAtom.Less, RenderPosition.Neg)] = TemplateId.ParameterGuarded, [(PredicateAtom.LessOrEqual, RenderPosition.Neg)] = TemplateId.ComparePaths,
                [(PredicateAtom.Greater, RenderPosition.Neg)] = TemplateId.ParameterGuarded, [(PredicateAtom.GreaterOrEqual, RenderPosition.Neg)] = TemplateId.ComparePaths,
            };
            var present = nullable.Keys.ToDictionary(k => k, k => k is (PredicateAtom.NotEqual, RenderPosition.Pos) or (PredicateAtom.Equal, RenderPosition.Neg) ? TemplateId.ParameterGuarded : TemplateId.ComparePaths);
            var pair = PlaceSpellings.Of(SqlValue.Spell(NamePath), PlaceSpellings.Parameter(0));
            foreach (var (values, expected) in new[] { (NullableStrings, nullable), (Strings, present) })
                foreach (var ((op, pos), template) in expected)
                {
                    var compared = Cmp(Text(NamePath), op, Param(0));
                    var atom = PredicateAtom.OrderedBy(PredicateAtom.CompareReadings(PredicateAtom.TextReader, op, PredicateAtom.ParameterReader("VARCHAR")), ValueSet.Of(PredicateAtom.Itself), ValueSet.Of(PredicateAtom.Itself));
                    var form = Spell(template, pos, atom, pair);
                    var answer = Generate(pos == RenderPosition.Pos ? compared : Not(compared), RenderingSet.Production, values, Ascii);
                    answer.Best.Should().Be(pos == RenderPosition.Pos ? form : ServiceForm.NotOf(form), $"{op} at {pos} over {values}: {answer.Reason}");
                    if (op is PredicateAtom.Equal or PredicateAtom.NotEqual)
                        Generate(pos == RenderPosition.Pos ? compared : Not(compared), RenderingSet.Emulator, values, Ascii).Best.Should().Be(answer.Best, "the stored spelling keeps an equality");
                    else
                        Generate(pos == RenderPosition.Pos ? compared : Not(compared), RenderingSet.Emulator, values, Ascii).Best.Should().BeNull("the emulator's order moves U+0000, which a parameter may hold");
                }
        }

        /// <summary>
        /// <c>id</c>, read through its <c>VARCHAR</c> column, is never null and pairs with a <c>VARCHAR</c> parameter through
        /// its column's kind (§3.2.1): its equality with one is the comparison bare, under both sets, over any band.
        /// </summary>
        [Fact]
        public void AnIdComparedWithAParameterIsTheComparisonBare()
        {
            var id = Cmp(new SqlValue.Raw(IdPath) { Column = "VARCHAR" }, PredicateAtom.Equal, Param(0));
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                Generate(id, set, Strings, AllBands).Best.Should().Be(ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, SqlValue.Spell(IdPath), PlaceSpellings.Parameter(0)), set.ToString());
        }

        /// <summary>
        /// A number compared with a parameter of its type is exact over a path of integers within 2^53 of zero, under every
        /// operator and both sets, the parameter's value read as itself and sent as its type's kind (§3.2.3); a <c>DOUBLE</c>
        /// one over integers past 2^53, which a stored number may part from, is not proven equal (§1 item 4).
        /// </summary>
        [Fact]
        public void ANumberComparedWithAParameterOfItsTypeIsExactOverIntegersWithinTwoToTheFiftyThree()
        {
            foreach (var type in new[] { "INTEGER", "BIGINT", "DOUBLE" })
                foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                    foreach (var op in Comparisons)
                    {
                        var compared = Cmp(OracleFixture.Typed(NamePath, type), op, Param(0, type));
                        var bare = ServiceForm.ComparePathsOf(Spelled(op), SqlValue.Spell(NamePath), PlaceSpellings.Parameter(0));
                        var expected = op == PredicateAtom.NotEqual ? ProbeRows.All(Negated(ServiceForm.TestOf(CosmosServiceTest.IsNull, PlaceSpellings.Parameter(0))), bare) : bare;
                        Generate(compared, set, Integers, Ascii).Best.Should().Be(expected, $"{type} {op} under {set}");
                    }

            Generate(Cmp(OracleFixture.Typed(NamePath, "DOUBLE"), PredicateAtom.Equal, Param(0, "DOUBLE")), RenderingSet.Production, PathValues.OfKinds(ValueSet.Of(IntegerType)), Ascii)
                .Kind.Should().Be(RenderingVerdictKind.Unproven, "a stored integer past 2^53 may part from the double it is compared with");
        }

        /// <summary>
        /// A <c>BIGINT</c> compared with a parameter of its type is exact over numbers within 2^53 of zero, a number written with
        /// a point among them, under every operator and both sets: a column reads such a number as its whole double, and a
        /// parameter whose double is that double is the double itself but for 2^53 + 1, which its places are cut at
        /// (<c>ReaderEdgesTable</c>), so a cell of such numbers against the parameter lies one way read either way. Over every
        /// number it is not: past 2^53 a cell keeps no spelling, so a whole number is read both as itself and as its double on
        /// both sides, and a cell of fractions against the parameter's integers lies one way only where the parameter is its own
        /// double.
        /// </summary>
        [Fact]
        public void ABigintComparedWithAParameterIsExactOverNumbersWithinTwoToTheFiftyThree()
        {
            var numbers = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType)),
                PathValues.Meet(PathValues.Above(Bound.AtLeast(-9007199254740992m)), PathValues.Below(Bound.AtMost(9007199254740992m))));
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                foreach (var op in Comparisons)
                {
                    var compared = Cmp(OracleFixture.Typed(NamePath, "BIGINT"), op, Param(0, "BIGINT"));
                    var bare = ServiceForm.ComparePathsOf(Spelled(op), SqlValue.Spell(NamePath), PlaceSpellings.Parameter(0));
                    var expected = op == PredicateAtom.NotEqual ? ProbeRows.All(Negated(ServiceForm.TestOf(CosmosServiceTest.IsNull, PlaceSpellings.Parameter(0))), bare) : bare;
                    var answer = Generate(compared, set, numbers, Ascii);
                    answer.Best.Should().Be(expected, $"{op} under {set}: {answer.Reason}");
                }

            Generate(Cmp(OracleFixture.Typed(NamePath, "BIGINT"), PredicateAtom.Equal, Param(0, "BIGINT")), RenderingSet.Production, PathValues.OfKinds(ValueSet.Of(IntegerType, FractionType)), Ascii)
                .Kind.Should().Be(RenderingVerdictKind.Unproven, "past 2^53 a whole number is read both as itself and as its double, a cell keeping no spelling");
        }

        /// <summary>
        /// A <c>TINYINT</c> compared with a parameter of its type compares as two unsigned bytes in process, a value below 0
        /// above every other (<c>Calcite.ScalarsCompareByValue</c>, <c>Calcite.AParameterComparesAsItsComparand</c>), where the
        /// service compares the stored number with the signed value the bind sends: <c>=</c> and <c>&lt;&gt;</c> are exact over
        /// integers within ±100 under both sets, as the comparison with an integer of a wider type is; an ordering is not, over
        /// those or over integers from 0 to 100, the parameter's place holding values below 0 whatever the path holds.
        /// </summary>
        [Fact]
        public void ATinyintComparedWithAParameterIsExactUnderEqualityAlone()
        {
            foreach (var (least, most) in new[] { (-100m, 100m), (0m, 100m) })
            {
                var values = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)), PathValues.Meet(PathValues.Above(Bound.AtLeast(least)), PathValues.Below(Bound.AtMost(most))));
                foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                    foreach (var op in Comparisons)
                    {
                        var answer = Generate(Cmp(OracleFixture.Typed(NamePath, "TINYINT"), op, Param(0, "TINYINT")), set, values, Ascii);
                        if (op is PredicateAtom.Equal or PredicateAtom.NotEqual)
                        {
                            var bare = ServiceForm.ComparePathsOf(Spelled(op), SqlValue.Spell(NamePath), PlaceSpellings.Parameter(0));
                            answer.Best.Should().Be(op == PredicateAtom.NotEqual ? ProbeRows.All(Negated(ServiceForm.TestOf(CosmosServiceTest.IsNull, PlaceSpellings.Parameter(0))), bare) : bare,
                                $"{op} under {set} over integers from {least} to {most}: {answer.Reason}");
                        }
                        else
                            answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{op} under {set} over integers from {least} to {most}");
                    }
            }
        }

        /// <summary>
        /// Every form S proves of a <c>TINYINT</c> or <c>BIGINT</c> reading compared with a parameter of its type, by each
        /// operator bare and beneath a <c>NOT</c> under both sets, keeps on every value the path's declaration allows, bound to
        /// every value of the parameter, exactly what Calcite's column of the type keeps in process, the service's answer read
        /// off the form with the parameter written in as the literal the bind sends (<see cref="CosmosEval"/>). Line 35 never
        /// judges these placements: <c>RETURNING TINYINT</c> raises over every number and <c>RETURNING BIGINT</c> over one
        /// written with a point, and it sets aside every document a reading raises over. The stored values are the boundaries,
        /// -1.0, -0.0 and 5.0 beside a <c>TINYINT</c>'s integers and ±9007199254740991.5, 2^53 with and without a point, a
        /// fraction and an int-sized number beside a <c>BIGINT</c>'s; the bound ones each type's limits, -1, 0, 1 and
        /// 2^53 - 1 to 2^53 + 2 either way.
        /// </summary>
        [Fact]
        public void ATinyintOrBigintFormProvenAgainstAParameterKeepsWhatItsColumnKeeps()
        {
            using var connection = Measurements.MaterialisedTable.Open();
            static PathValues Within(ValueSet<string> kinds, decimal least, decimal most) =>
                PathValues.Meet(PathValues.OfKinds(kinds), PathValues.Meet(PathValues.Above(Bound.AtLeast(least)), PathValues.Below(Bound.AtMost(most))));
            ValueSet<string> integers = ValueSet.Of(IntegerType), numbers = ValueSet.Of(IntegerType, FractionType);
            object?[] tiny = [null, -128L, -2L, -1L, 0L, 1L, 5L, 100L, 127L];
            object?[] big = [null, 0L, 1L, -1L, 2147483648L, -2147483649L, 9007199254740991L, 9007199254740992L, 9007199254740993L, 9007199254740994L,
                -9007199254740991L, -9007199254740992L, -9007199254740993L, -9007199254740994L, long.MaxValue, long.MinValue];
            string[] near = ["9007199254740992", "9007199254740992.0", "9007199254740991.5", "9007199254740991.7", "9007199254740991", "9007199254740990.5", "4503599627370495.5",
                "-9007199254740992", "-9007199254740992.0", "-9007199254740991.5", "0", "-0.0", "0.0", "1", "-1", "-1.0", "2.5", "2147483648", "2147483647.0", "-2147483649.0"];
            var cases = new (string Type, SqlTypeName Column, PathValues Values, string?[] Stored, object?[] Bound)[]
            {
                ("TINYINT", SqlTypeName.TINYINT, Within(integers, -100, 100), ["-100", "-5", "-1", "-1.0", "-0.0", "0", "0.0", "1", "5", "5.0", "100"], tiny),
                ("TINYINT", SqlTypeName.TINYINT, Within(integers, 0, 127), ["0", "0.0", "-0.0", "1", "5", "5.0", "126", "127"], tiny),
                ("TINYINT", SqlTypeName.TINYINT, Within(integers.Add(NullType), -128, 127), ["null", null, "-128", "-1", "0", "1", "127"], tiny),
                ("BIGINT", SqlTypeName.BIGINT, Within(numbers, -9007199254740992m, 9007199254740992m), near, big),
                ("BIGINT", SqlTypeName.BIGINT, Within(integers, -9007199254740992m, 9007199254740992m), [.. near.Where(v => v.Contains('.') == false || v.EndsWith(".0", StringComparison.Ordinal))], big),
                ("BIGINT", SqlTypeName.BIGINT, Within(numbers.Add(NullType), -9007199254740992m, 9007199254740992m), ["null", null, "9007199254740991.5", "-9007199254740992", "-1.0", "5"], big),
            };

            var proven = new Dictionary<string, int>();
            var judged = 0;
            var witnesses = new List<string>();
            foreach (var (type, column, values, stored, bound) in cases)
            {
                // What Calcite's column keeps, a letter a stored value, of each predicate under each binding: a value it reads
                // no number of fails, and is set aside, as the gate sets a raise aside.
                var readable = stored.Where(v => Measurements.MaterialisedTable.Of(column, [v is "null" ? null : v]).Failure(connection, "\"v\" IS NULL") is null).ToArray();
                var predicates = Comparisons.SelectMany(op => new[] { $"(\"v\" {op} ?)", $"NOT (\"v\" {op} ?)" }).ToArray();
                var table = Measurements.MaterialisedTable.Of(column, readable.Select(v => v is "null" ? null : v));
                var calcite = bound.ToDictionary(b => b ?? "null", b => table.Ask(connection, [.. predicates.Select(_ => b)], predicates));
                foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                    for (var i = 0; i < predicates.Length; i++)
                    {
                        var compared = Cmp(OracleFixture.Typed(NamePath, type), Comparisons[i / 2], Param(0, type));
                        var answer = Generate(i % 2 == 0 ? compared : new SqlPredicate.Not(compared), set, values, Ascii);
                        if (answer.Kind != RenderingVerdictKind.Proven)
                            continue;

                        proven[type] = proven.GetValueOrDefault(type) + 1;
                        var target = set == RenderingSet.Emulator ? RenderingTarget.Emulator : RenderingTarget.Azure;
                        foreach (var b in bound)
                            for (var s = 0; s < readable.Length; s++, judged++)
                            {
                                var document = new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal));
                                if (readable[s] is { } json)
                                    document.Properties["name"] = json == "null" ? new J.Null() : new J.Num(decimal.Parse(json, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture));
                                var said = CosmosEval.On(Written(answer.Best!, b), document, target);
                                said.Should().NotBeNull($"{answer.Best} over {readable[s] ?? "absent"}");
                                var letter = calcite[b ?? "null"][i][s];
                                if ((letter == 'T') != (said == ServiceOutcomes.True))
                                    witnesses.Add($"{type} over {values} under {set}: {predicates[i]} sent as {answer.Best}, stored {readable[s] ?? "absent"}, bound {b ?? "null"}: Calcite {letter}, the service {said}");
                            }
                    }
            }

            witnesses.Should().BeEmpty();
            (proven.GetValueOrDefault("TINYINT"), proven.GetValueOrDefault("BIGINT"), judged > 0).Should().Be((24, 72, true), "TINYINT's equalities and every BIGINT comparison are proven");

            // The form with the parameter's slot written as the literal the bind sends: its comparison as one with a literal,
            // its null test a constant.
            static ServiceForm Written(ServiceForm form, object? value) => form.Kind switch
            {
                ServiceFormKind.ComparePaths when form.Right == PlaceSpellings.Parameter(0) => ServiceForm.CompareOf(form.Test, form.Path!, value is long l ? Of((decimal)l) : NullValue),
                ServiceFormKind.Test when form.Path == PlaceSpellings.Parameter(0) => ServiceForm.ConstantOf(value is null),
                ServiceFormKind.Not => ServiceForm.NotOf(Written(form.Members[0], value)),
                ServiceFormKind.And or ServiceFormKind.Or => ServiceForm.JunctionOf(form.Test, form.Members.Select(m => Written(m, value))),
                _ when form.Paths.Contains(PlaceSpellings.Parameter(0)) => throw new InvalidOperationException("a form over the parameter not bound: " + form.Text),
                _ => form,
            };
        }

        /// <summary>
        /// A boolean compared with a parameter of its type compares as two booleans, false below true, in process
        /// (<c>Calcite.ScalarsCompareByValue</c>, <c>Calcite.AParameterComparesAsItsComparand</c>) and at the service, which
        /// orders a path against a boolean bound as a parameter so on both targets and every other value it holds undefined
        /// (<c>Service.ComparisonWithinAType</c>, the probe account's run of 2026-11-24): every comparison of a
        /// <c>BOOLEAN</c> reading and of the text cast to <c>BOOLEAN</c> with a parameter is Proven under both sets, over a
        /// path that holds booleans and over one that may hold a null or nothing too, the guard chosen where SQL's null needs it.
        /// </summary>
        [Fact]
        public void ABooleanComparedWithAParameterIsExactUnderEveryComparison()
        {
            var nullable = PathValues.OfTypes(ValueSet.Of(BooleanType, NullType));
            foreach (var reading in new[] { OracleFixture.Typed(NamePath, "BOOLEAN"), Cast("BOOLEAN", Text(NamePath)) })
                foreach (var values in new[] { PathValues.OfKinds(ValueSet.Of(BooleanType)), nullable })
                    foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                        foreach (var op in Comparisons)
                        {
                            var answer = Generate(Cmp(reading, op, Param(0, "BOOLEAN")), set, values, Ascii);
                            answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{reading} {op} ?:BOOLEAN under {set} over {values}: {answer.Reason}");
                        }
        }

        /// <summary>
        /// A <c>VARIANT</c> compared with a parameter, ordered or equal, forms no pair, since a <c>VARIANT</c> parameter's reading
        /// has no kind (§3.1, §8.3 items 1 and 2), so S reads no atom of it and proves nothing; two <c>VARIANT</c> paths ordered
        /// raise on every pair cell (<see cref="RenderingPairTests"/>). So does a <c>DATE</c> or <c>TIMESTAMP</c> cast of a
        /// stored date compared with a parameter under every operator and <c>IN</c> (§8.3 items 15 and 16): no reading of the
        /// cast has a kind.
        /// </summary>
        [Fact]
        public void AVariantOrADateCastComparedWithAParameterIsNoAtom()
        {
            var declined = new List<SqlPredicate>();
            foreach (var op in Comparisons)
            {
                declined.Add(Cmp(new SqlValue.Raw(NamePath) { Column = "VARIANT" }, op, Param(0, "VARIANT")));
                foreach (var type in new[] { "DATE", "TIMESTAMP" })
                    declined.Add(Cmp(Cast(type, Text(NamePath)), op, Param(0, type)));
            }

            foreach (var type in new[] { "DATE", "TIMESTAMP" })
                declined.Add(Or(Cmp(Cast(type, Text(NamePath)), PredicateAtom.Equal, Param(0, type)), Cmp(Cast(type, Text(NamePath)), PredicateAtom.Equal, Param(1, type))));

            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                foreach (var compared in declined)
                {
                    var (answer, atoms) = Generate(compared, set, _ => Strings, Ascii, (bundle, _) => bundle.Scope.Rows(ProbeTheory.Ir.Atom).Count());
                    (atoms, answer.Kind, answer.Best).Should().Be((0, RenderingVerdictKind.Unproven, (ServiceForm?)null), compared.ToString());
                }
        }

        /// <summary>
        /// A comparison with a parameter read beneath a case's arm, or in a later round, is stated as its path's narrowing
        /// there (P6, G4, review m7): its pair's import beneath the arm's or the round's stratum is the product of the path's
        /// narrower values and the parameter's place, which the atom is assumed as.
        /// </summary>
        [Fact]
        public void AParameterComparisonBeneathAnArmOrInALaterRoundImportsItsPathsNarrowing()
        {
            var compared = Cmp(Text(NamePath), PredicateAtom.Equal, Param(0));
            var condition = Eq(Text(KindPath), "a");
            var chosen = new SqlPredicate.Case(condition, compared, new SqlPredicate.Constant(false));
            using (var bundle = ProbeTheory.Open(RenderingSet.Production))
            {
                var root = bundle.Write(chosen);
                foreach (var path in chosen.Places)
                    bundle.Import(Source, path, NullableStrings, Ascii);

                var arm = bundle.ArmOf([condition])!.Value;
                var beneath = new SqlPredicate.Beneath(arm, compared);
                var leaf = bundle.Write(beneath);
                bundle.Assume(Source with { Stratum = arm }, beneath, Strings);
                bundle.Generate(root);
                bundle.RunGenerate(RenderingBundle.WidthOf([chosen])).StopReason.Should().Be(RunStopReason.Completed);
                bundle.Scope.TryGet(ProbeTheory.Assumed.Of(leaf), out PathValues assumed).Should().BeTrue();
                (assumed.Pair!.Left, assumed.Pair.Right.Kinds).Should().Be((Strings, ValueSet.Of(StringType, NullType)), "the arm narrows the path, not the parameter");
            }

            using (var bundle = ProbeTheory.Open(RenderingSet.Production))
            {
                var root = bundle.Write(compared);
                bundle.Import(Source, NamePath, NullableStrings, Ascii);
                RenderingBundle.ReadsAParameter(compared).Should().BeTrue();
                bundle.AssumeComputed(Source with { Round = 1 }, compared, [(NamePath, Strings, null)]);
                bundle.Generate(root);
                bundle.RunGenerate(RenderingBundle.WidthOf([compared])).StopReason.Should().Be(RunStopReason.Completed);
                bundle.Scope.TryGet(ProbeTheory.Assumed.Of(root), out PathValues assumed).Should().BeTrue();
                assumed.Pair!.Left.Should().Be(Strings, "the round narrows the path");
                bundle.ReadBest(root).Best.Should().Be(ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, SqlValue.Spell(NamePath), PlaceSpellings.Parameter(0)),
                    "beneath the round the path is never null, so the comparison is bare");
            }
        }

        /// <summary>
        /// Beneath an arm whose condition the facts graph reads, the importer states a path compared with a parameter as the
        /// path's narrowing there, and reads a computed place compared with a parameter where its case is, as it reads one
        /// compared with a literal: only a path's reading compared with a parameter is narrowed as its path is.
        /// </summary>
        [Fact]
        public void BeneathAnArmAComputedPlaceComparedWithAParameterIsReadWhereItsCaseIs()
        {
            var theory = Theory(When(KindPath, "a", NamePath, Type(JsonType.String)));
            var kind = Eq(Text(KindPath), "a");
            var upper = new SqlValue.Call("UPPER", [Text(NamePath)]) with { Type = "VARCHAR", Spelled = "UPPER(c.name)" };
            var (path, computed, literal) = (Cmp(Text(NamePath), PredicateAtom.Equal, Param(0)), Cmp(upper, PredicateAtom.Equal, Param(1)), Cmp(upper, PredicateAtom.Equal, Lit("A")));
            (RenderingBundle.ReadsAParameter(path), RenderingBundle.ReadsAParameter(computed), RenderingBundle.ReadsAParameter(literal)).Should().Be((true, false, false),
                "a computed place compared with a parameter is a computed atom");

            var root = And([.. new[] { path, computed, literal }.Select(leaf => new SqlPredicate.Case(kind, leaf, new SqlPredicate.Constant(false)))]);
            var scope = Admitted(theory, root);
            var node = RenderingCheckRun.RootOf([scope])!.Value;
            var arm = scope.ContextFor(scope.StratumFor(0, [kind], null)!.Value);
            using (var bundle = ProbeTheory.Open(RenderingSet.Production))
            {
                bundle.Write(root);
                var report = RenderingImporter.Import(bundle, Source, node.Context, node.Rules, theory, root.Paths,
                    [.. new[] { path, computed, literal }.Select(leaf => (leaf, Source with { Arm = [kind] }, (Scope?)arm.Context, (PredicateRules?)arm.Rules))]);
                report.Stated!.Select(s => s.Atom is SqlPredicate.Beneath beneath ? beneath.Leaf : s.Atom).Should().Equal([path], "only the path's comparison is stated beneath the arm");
                report.Stated!.Single().Assumed.Should().Be(PathValues.OfTypes(ValueSet.Of(StringType)), "beneath the arm the name is a string where present");
            }

            GC.KeepAlive(scope);
        }

        /// <summary>
        /// No form S proposes or keeps tests a parameter's presence: a parameter is never absent, its place's import is a
        /// table of its own, never held null where absent, so no strictness makes <c>IS_DEFINED(?0)</c>, and a weakening keeps
        /// the path's presence alone, over every reading, operator and position.
        /// </summary>
        [Fact]
        public void NoFormTestsAParametersPresence()
        {
            foreach (var reading in new SqlValue[] { Text(NamePath), OracleFixture.Typed(NamePath, "BIGINT"), new SqlValue.Raw(NamePath) { Column = "VARCHAR" }, Raw(NamePath) })
                foreach (var op in Comparisons)
                    foreach (var compared in new[] { Cmp(reading, op, Param(0, reading is SqlValue.Typed ? "BIGINT" : "VARCHAR")), Not(Cmp(reading, op, Param(0, reading is SqlValue.Typed ? "BIGINT" : "VARCHAR"))) })
                    {
                        var answer = Generate(compared, RenderingSet.Production, PathValues.Anything, AllBands);
                        new[] { answer.Best, answer.Weakening }.OfType<ServiceForm>().SelectMany(f => f.Subforms)
                            .Should().NotContain(f => f.Kind == ServiceFormKind.Test && f.Test == CosmosServiceTest.IsDefined && f.Path == PlaceSpellings.Parameter(0), compared.ToString());
                    }
        }

        /// <summary>
        /// No comparison the loader builds has a parameter for its subject (review m6): a comparison stands with its place on
        /// the left, mirrored where the parameter was written first; and a parameter's null test, its equality with a literal,
        /// a membership of it and a <c>LIKE</c> of it are opaque. So no template's left reader is a parameter's reading
        /// (<see cref="RenderingTemplatesTests"/>). A type test of a parameter, <c>IS_DEFINED</c> or <c>IS_STRING</c> as the
        /// adapter's operators name them, is read with the parameter for its subject, and S makes no atom of it, no template
        /// fitting a test of a parameter's place: it is unproven, its conjunct computed in process.
        /// </summary>
        [Fact]
        public void OnlyATypeTestTheLoaderBuildsHasAParameterForItsSubject()
        {
            var loading = new CosmosPredicateLoader.Loading(Fields, Readings, CosmosImplementor.DefaultRootAlias);
            var parameter = Rex.makeDynamicParam(RenderingRexBuilderTests.Types.createSqlType(SqlTypeName.VARCHAR), 0);
            var text = JsonValue("t", SqlTypeName.VARCHAR);
            RexNode[] conditions =
            [
                Rex.makeCall(SqlStdOperatorTable.EQUALS, parameter, text), Rex.makeCall(SqlStdOperatorTable.LESS_THAN, parameter, text),
                Rex.makeCall(SqlStdOperatorTable.EQUALS, text, parameter), Rex.makeCall(SqlStdOperatorTable.IS_NULL, parameter),
                Rex.makeCall(SqlStdOperatorTable.IS_NOT_NULL, parameter), Rex.makeCall(SqlStdOperatorTable.EQUALS, parameter, Rex.makeLiteral("x")),
                Rex.makeCall(SqlStdOperatorTable.OR, Rex.makeCall(SqlStdOperatorTable.EQUALS, parameter, Rex.makeLiteral("a")), Rex.makeCall(SqlStdOperatorTable.EQUALS, parameter, Rex.makeLiteral("b"))),
                Rex.makeCall(SqlStdOperatorTable.LIKE, parameter, Rex.makeLiteral("a%")),
            ];
            foreach (var condition in conditions)
                loading.Read(condition).Subterms.Select(SubjectOf).Should().NotContain(subject => subject is SqlValue.Parameter, condition.ToString());
            loading.Read(conditions[0]).Should().Be(Cmp(Text(P("t")), PredicateAtom.Equal, Param(0)), "a comparison is mirrored to stand with its place on the left");

            foreach (var test in new[] { Adapter.Sql.CosmosOperators.IsDefined, Adapter.Sql.CosmosOperators.IsString })
            {
                var read = loading.Read(Rex.makeCall(test, parameter));
                read.Subterms.Select(SubjectOf).Should().Contain(Param(0), $"{test.getName()} of a parameter is read with the parameter for its subject: {read}");
                var answer = Generate(read, RenderingSet.Production, PathValues.Anything, AllBands);
                (answer.Kind, answer.Best).Should().Be((RenderingVerdictKind.Unproven, (ServiceForm?)null), $"{read}: S makes no atom of it");
            }
        }

        static readonly JsonDocumentPath AsciiPath = P("ascii"), BandsPath = P("bands"), MixedPath = P("mixed"), SeekPath = P("s"), CountPath = P("n");

        /// <summary>Every band a stored string may hold: a lone surrogate is stored as U+FFFD, and the emulator refuses it.</summary>
        static readonly ValueSet<string> Stored = ValueSet.From(AllBands.Where(b => b != UnpairedClass));

        /// <summary>What each path of the anchored copy's tests holds, by its name: ASCII strings, strings in every band, strings or numbers.</summary>
        static (PathValues Values, ValueSet<string> Chars) Held(JsonDocumentPath path) =>
            path == AsciiPath ? (Strings, Ascii) : path == MixedPath ? (PathValues.OfKinds(ValueSet.Of(StringType, IntegerType, FractionType)), Ascii)
            : path == CountPath ? (Integers, Ascii) : path == SeekPath ? (NullableStrings, Stored) : (Strings, Stored);

        /// <summary>
        /// What S generates for each root in one bundle under a set, each path imported as <see cref="Held"/> says, the run held
        /// under <see cref="RenderingBundle.RowLimit"/> (kill line 39), with the bundle's answer of each root by its digest and
        /// what <paramref name="read"/> reads of the bundle after it.
        /// </summary>
        static (RenderingOracle.RenderingBundleAnswer Answer, T Read) GenerateAll<T>(IReadOnlyList<SqlPredicate> roots, RenderingSet set, Func<RenderingBundle, IReadOnlyList<Pred>, T> read)
        {
            using var bundle = ProbeTheory.Open(set);
            var asked = roots.DistinctBy(r => r.Digest).ToList();
            var terms = asked.Select(r => bundle.Write(r)).ToList();
            foreach (var path in asked.SelectMany(r => r.Places).Distinct())
                bundle.Import(Source, path, Held(path).Values, Held(path).Chars);

            foreach (var term in terms)
                bundle.Generate(term);

            var run = bundle.RunGenerate(RenderingBundle.WidthOf(asked));
            (bundle.Failure, run.StopReason).Should().Be((null, RunStopReason.Completed), string.Join("; ", asked));
            bundle.Rows.Should().BeLessThan(RenderingBundle.RowLimit / 25, "a statement's two roots are a small bundle");
            var answers = asked.Select((r, i) => (r.Digest, Answer: bundle.ReadBest(terms[i]))).ToDictionary(a => a.Digest, a => a.Answer);
            return (new(answers, null, null, RenderingCost.None), read(bundle, terms));
        }

        static RenderingOracle.RenderingBundleAnswer GenerateAll(IReadOnlyList<SqlPredicate> roots, RenderingSet set) => GenerateAll(roots, set, (_, _) => 0).Answer;

        /// <summary>The anchored root the admission writes beside a conjunct (<see cref="CosmosFilterRendering.AnchoredRootOf"/>).</summary>
        static SqlPredicate? AnchoredOf(SqlPredicate conjunct) => CosmosFilterRendering.AnchoredRootOf(conjunct, CosmosRendering.HoldsStrings);

        /// <summary>A conjunct with every parameter a comparison compares read as an anchor, whatever its type: the anchored root asked anyway.</summary>
        static SqlPredicate AnchoredAnyway(SqlPredicate p) => p switch
        {
            SqlPredicate.And a => new SqlPredicate.And([.. a.Arms.Select(AnchoredAnyway)]),
            SqlPredicate.Or o => new SqlPredicate.Or([.. o.Arms.Select(AnchoredAnyway)]),
            SqlPredicate.Not n => new SqlPredicate.Not(AnchoredAnyway(n.Operand)),
            SqlPredicate.Compare { Right: SqlValue.Parameter parameter } c => new SqlPredicate.Compare(c.Op, c.Left, new SqlValue.Anchored(parameter)),
            _ => p,
        };

        static string Anchor(long ordinal) => PlaceSpellings.Anchor(ordinal);

        /// <summary>
        /// The three verdicts, from one bundle (spec §3.4): an ordering against a parameter over ASCII strings is exact for
        /// every value, its own root proven; over strings in every band its own root is unproven, the pair parting at the
        /// high band and the surrogates, and its anchored copy proven, exact for every value holding neither, its anchored
        /// comparison standing beneath no <c>NOT</c>; over a path that may hold a number neither is, Calcite rendering the
        /// number its text reading compares. The admission's read takes the first's own root, the second's copy, and
        /// neither of the third.
        /// </summary>
        [Fact]
        public void TheThreeVerdictsComeFromOneBundle()
        {
            var (exact, anchored, neither) = (Cmp(Text(AsciiPath), PredicateAtom.Less, Param(0)), Cmp(Text(BandsPath), PredicateAtom.Greater, Param(1)), Cmp(Text(MixedPath), PredicateAtom.Less, Param(2)));
            var copies = new[] { exact, anchored, neither }.Select(c => AnchoredOf(c)!).ToList();
            copies.Should().OnlyContain(c => c != null);
            copies[1].Should().Be(Cmp(Text(BandsPath), PredicateAtom.Greater, new SqlValue.Anchored(new SqlValue.Parameter(1, "VARCHAR"))));
            copies[1].ToString().Should().Contain("?1!:VARCHAR", "an anchored parameter spells its ordinal and type apart from the parameter's");

            var answer = GenerateAll([exact, anchored, neither, .. copies], RenderingSet.Production);
            var bare = ServiceForm.ComparePathsOf(CosmosServiceTest.Less, SqlValue.Spell(AsciiPath), PlaceSpellings.Parameter(0));
            answer.Of(exact).Best.Should().Be(bare, answer.Of(exact).Reason);
            answer.Of(anchored).Kind.Should().Be(RenderingVerdictKind.Unproven, "the pair parts at the high band and the surrogates");
            answer.Of(copies[1]).Best.Should().Be(ServiceForm.ComparePathsOf(CosmosServiceTest.Greater, SqlValue.Spell(BandsPath), Anchor(1)), answer.Of(copies[1]).Reason);
            (answer.Of(neither).Kind, answer.Of(copies[2]).Kind).Should().Be((RenderingVerdictKind.Unproven, RenderingVerdictKind.Unproven), "Calcite renders a number its text reading compares");

            CosmosFilterRendering.Read(exact, copies[0], answer, _ => true).Should().Be((exact, bare));
            CosmosFilterRendering.Read(anchored, copies[1], answer, _ => true).Should().Be((copies[1], answer.Of(copies[1]).Best!));
            CosmosFilterRendering.Read(neither, copies[2], answer, _ => true).Should().BeNull();
            CosmosFilterRendering.Read(anchored, copies[1], answer, _ => false).Should().BeNull("a form the printer does not write is never admitted");
        }

        /// <summary>
        /// An anchored conjunct beside an exact one (review M1): the composite is asked of the roots the admissions stand on,
        /// the exact conjunct's own and the anchored conjunct's copy, and is proven, the join of the two bests; asked of the
        /// two conjuncts' own roots it would be unproven, and would void both admissions.
        /// </summary>
        [Fact]
        public void AnAnchoredConjunctBesideAnExactOneStandsInTheirComposite()
        {
            var (exact, anchored) = (Cmp(Text(AsciiPath), PredicateAtom.LessOrEqual, Param(0)), Cmp(Text(BandsPath), PredicateAtom.GreaterOrEqual, Param(1)));
            var copy = AnchoredOf(anchored)!;
            var (composite, plain) = (And(exact, copy), And(exact, anchored));
            var answer = GenerateAll([exact, anchored, copy, composite, plain], RenderingSet.Production);
            var (own, standing) = (CosmosFilterRendering.Read(exact, AnchoredOf(exact), answer, _ => true), CosmosFilterRendering.Read(anchored, copy, answer, _ => true));
            (own?.Root, standing?.Root).Should().Be((exact, copy));
            answer.Of(composite).Kind.Should().Be(RenderingVerdictKind.Proven, answer.Of(composite).Reason);
            answer.Of(composite).Best!.Flat.Should().BeEquivalentTo(new[] { own!.Value.Form, standing!.Value.Form }.SelectMany(f => f.Kind == ServiceFormKind.And ? f.Flat : [f]),
                "the composite is the conjunction of what is sent");
            answer.Of(plain).Kind.Should().Be(RenderingVerdictKind.Unproven, "the anchored conjunct's own root is unproven");
        }

        /// <summary>
        /// The keyset seek's anchored root (review S6, graph-native G5): its equality is exact for every value, so its leaf in
        /// the anchored copy takes its plain twin's form, agreement and vacuity, and is lifted, so the seek is proven with
        /// the equality written over the parameter's own place, which the printer answers as the service does, and only its
        /// orderings over the anchor place, which carry the bound. Of two forms of one size, the one reading no anchored
        /// spelling is the cheaper.
        /// </summary>
        [Fact]
        public void TheSeeksTwinKeepsItsEqualityPlainAndLifted()
        {
            var id = new SqlValue.Raw(IdPath) { Column = "VARCHAR" };
            var equal = Cmp(Text(SeekPath), PredicateAtom.Equal, Param(1));
            var seek = Or(Cmp(Text(SeekPath), PredicateAtom.Greater, Param(0)), And(equal, Cmp(id, PredicateAtom.Greater, Param(2))));
            var copy = AnchoredOf(seek)!;
            var anchoredEqual = Cmp(Text(SeekPath), PredicateAtom.Equal, new SqlValue.Anchored(new SqlValue.Parameter(1, "VARCHAR")));
            copy.Subterms.Should().Contain(anchoredEqual, "the anchored root reads every character parameter a comparison compares as an anchor");
            RenderingBundle.TwinOf(anchoredEqual)!.Digest.Should().Be(equal.Digest);
            copy.Digest.Should().NotBe(seek.Digest, "the copy spells its anchors, though the seek's arms were spelled before it was made");

            using var bundle = ProbeTheory.Open(RenderingSet.Production);
            var (seekTerm, copyTerm, leaf, plain) = (bundle.Write(seek), bundle.Write(copy), bundle.Write(anchoredEqual), bundle.Write(equal));
            foreach (var path in seek.Places)
                bundle.Import(Source, path, Held(path).Values, Held(path).Chars);

            bundle.Generate(seekTerm);
            bundle.Generate(copyTerm);
            bundle.RunGenerate(RenderingBundle.WidthOf([seek, copy])).StopReason.Should().Be(RunStopReason.Completed);
            var answer = new RenderingOracle.RenderingBundleAnswer(new Dictionary<string, RenderingAnswer> { [seek.Digest] = bundle.ReadBest(seekTerm), [copy.Digest] = bundle.ReadBest(copyTerm) },
                null, null, RenderingCost.None);
            var lifted = bundle.Scope.Rows(ProbeTheory.Lifted).Where(row => leaf.Id.Equals(row.Keys[0]) && RenderPosition.Pos.Equals(row.Keys[1])).Select(row => (ServiceForm)row.Keys[2]).ToList();
            var twin = bundle.Scope.Check(ProbeTheory.Twin.Of(leaf, plain));

            twin.Should().BeTrue("the bundle writes each anchored leaf's plain twin");
            answer.Of(seek).Kind.Should().Be(RenderingVerdictKind.Unproven, "its orderings over every band are not exact for every value");
            var best = answer.Of(copy).Best;
            best.Should().NotBeNull(answer.Of(copy).Reason);
            var guardedEqual = All(Negated(ServiceForm.TestOf(CosmosServiceTest.IsNull, PlaceSpellings.Parameter(1))), ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, SqlValue.Spell(SeekPath), PlaceSpellings.Parameter(1)));
            lifted.Should().Contain(guardedEqual, "the anchored equality takes its twin's guarded form, lifted");
            best!.Subforms.Should().Contain(ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, SqlValue.Spell(SeekPath), PlaceSpellings.Parameter(1)), "the equality is written over the parameter's own place");
            best.Subforms.Where(f => f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.IsAnchor(f.Right)).Select(f => f.Test)
                .Should().BeEquivalentTo(new[] { CosmosServiceTest.Greater, CosmosServiceTest.Greater }, "only the orderings read the anchor place");
            CosmosFilterRendering.AnchorsStand(best).Should().BeTrue("every anchored ordering stands beneath AND and OR alone");

            var (plainForm, anchoredForm) = (ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, SqlValue.Spell(SeekPath), PlaceSpellings.Parameter(1)),
                ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, SqlValue.Spell(SeekPath), Anchor(1)));
            Priced.Of(plainForm).CompareTo(Priced.Of(anchoredForm)).Should().BeNegative("of two forms of one size the plain one is kept");
            var beneathNot = Negated(ServiceForm.ComparePathsOf(CosmosServiceTest.Less, SqlValue.Spell(SeekPath), Anchor(0)));
            CosmosFilterRendering.AnchorsStand(beneathNot).Should().BeFalse("beneath a NOT the reader cannot recheck it");
            CosmosFilterRendering.AnchorsStand(Negated(ServiceForm.TestOf(CosmosServiceTest.IsNull, Anchor(0)))).Should().BeTrue("the guard reads the slot's presence alone");
            CosmosFilterRendering.AnchorsStand(ServiceForm.TestOf(CosmosServiceTest.IsString, Anchor(0))).Should().BeFalse("no other test of an anchor place stands");
            CosmosFilterRendering.AnchorsStand(Negated(ServiceForm.TestOf(CosmosServiceTest.IsString, Anchor(0)))).Should().BeFalse("no other test of an anchor place stands");

            // What is sent of a copy, from the round's bundle or the composite's, is held to the same rule.
            (CosmosFilterRendering.Sent(seek, copy, best, _ => true), CosmosFilterRendering.Sent(seek, copy, beneathNot, _ => true), CosmosFilterRendering.Sent(seek, copy, best, _ => false))
                .Should().Be((true, false, false));
        }

        /// <summary>
        /// Under the emulator's set no anchor place is written (spec §3.4, §7.4): its string order moves U+0000 and has no
        /// bound row, so the set is not bounded, the anchor place has no characters, its pair no import, and the anchored
        /// copy is unproven. Production is bounded, and moves no band; the emulator's moved band is U+0000's.
        /// </summary>
        [Fact]
        public void TheEmulatorWritesNoAnchorPlace()
        {
            var theory = ProbeTheory.Theory;
            (theory.Get(ProbeTheory.MovedBands.Of(RenderingSet.Production)), theory.Get(ProbeTheory.MovedBands.Of(RenderingSet.Emulator)))
                .Should().Be((ValueSet<string>.Empty, ValueSet.Of(NulClass)));
            System.Enum.GetValues<RenderingSet>().Where(set => theory.Check(ProbeTheory.Bounded.Of(set))).Should().Equal(RenderingSet.Production);

            var conjunct = Cmp(Text(BandsPath), PredicateAtom.Greater, Param(1));
            var copy = AnchoredOf(conjunct)!;
            var anchor = ProbeTheory.AnchorPlace.Of(ProbeTheory.Ir.Parameter.Of(1L, "VARCHAR"));
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
            {
                var (answer, (chars, imported)) = GenerateAll([conjunct, copy], set, (bundle, _) =>
                    (bundle.Scope.TryGet(ProbeTheory.ImportedChars.Of(anchor), out ValueSet<string> held) ? held : null,
                     bundle.Scope.TryGet(ProbeTheory.ArmImport.Of(0L, ProbeTheory.Paired.Of(JsonFactEncoding.Path(BandsPath).ToTerm(ProbeTheory.Paths), anchor)), out PathValues pair) ? pair : null));
                if (set == RenderingSet.Production)
                    (chars is not null, imported is not null, answer.Of(copy).Kind).Should().Be((true, true, RenderingVerdictKind.Proven), set.ToString());
                else
                    (chars, imported, answer.Of(copy).Kind).Should().Be(((ValueSet<string>?)null, (PathValues?)null, RenderingVerdictKind.Unproven), set.ToString());
            }
        }

        /// <summary>
        /// The cost cut (review m5): the admission writes no anchored root beside the census's equality-only text conjuncts
        /// nor beside a numeric one, and the anchored root, asked anyway, gives the plain root's verdict and form, an equality
        /// over the anchor place agreeing exactly where it agrees over the parameter's own and the twin keeping the plain form,
        /// and a parameter of a type that holds no string having an anchor place of the parameter's own values.
        /// </summary>
        [Fact]
        public void TheAnchoredRootAskedAnywayGivesThePlainRootsVerdictWhereNoneIsWritten()
        {
            var id = new SqlValue.Raw(IdPath) { Column = "VARCHAR" };
            SqlPredicate[] conjuncts =
            [
                Cmp(Text(SeekPath), PredicateAtom.Equal, Param(0)), Cmp(Text(BandsPath), PredicateAtom.Equal, Param(0)), Cmp(id, PredicateAtom.Equal, Param(0)),
                And(Cmp(Text(SeekPath), PredicateAtom.Equal, Param(0)), Cmp(Text(BandsPath), PredicateAtom.Equal, Param(1))),
                Or(Cmp(Text(BandsPath), PredicateAtom.Equal, Param(0)), Cmp(Text(BandsPath), PredicateAtom.Equal, Param(1))),
                Cmp(Text(SeekPath), PredicateAtom.NotEqual, Param(0)), Not(Cmp(Text(SeekPath), PredicateAtom.Equal, Param(0))), Cmp(Text(MixedPath), PredicateAtom.Equal, Param(0)),
                Cmp(OracleFixture.Typed(CountPath, "BIGINT"), PredicateAtom.Less, Param(0, "BIGINT")), Cmp(OracleFixture.Typed(CountPath, "INTEGER"), PredicateAtom.GreaterOrEqual, Param(0, "INTEGER")),
            ];
            foreach (var conjunct in conjuncts)
            {
                AnchoredOf(conjunct).Should().BeNull(conjunct.ToString());
                var anyway = AnchoredAnyway(conjunct);
                var answer = GenerateAll([conjunct, anyway], RenderingSet.Production);
                (answer.Of(anyway).Kind, answer.Of(anyway).Best).Should().Be((answer.Of(conjunct).Kind, answer.Of(conjunct).Best), conjunct.ToString());
            }

            AnchoredOf(Not(Cmp(Text(SeekPath), PredicateAtom.Less, Param(0)))).Should().BeNull("an ordering beneath a NOT is no row the reader can recheck");
        }

        /// <summary>
        /// The anchored root is written wherever an ordering against a character parameter stands beneath <c>AND</c> and
        /// <c>OR</c> alone, whatever stands beside it: one beneath a <c>NOT</c> or in a <c>CASE</c> keeps its parameter, and
        /// where it is exact for every value, over ASCII strings, the copy is proven though the conjunct's own root is not, so
        /// the copy proves what the root cannot. Over strings in every band the one beneath the <c>NOT</c> is exact for no
        /// anchor either, and neither root is proven.
        /// </summary>
        [Fact]
        public void AnOrderingIsAnchoredBesideOneBeneathANotOrInACase()
        {
            SqlPredicate Standing(SqlValue value) => Cmp(Text(BandsPath), PredicateAtom.Greater, value);
            var anchor = new SqlValue.Anchored(new SqlValue.Parameter(0, "VARCHAR"));
            var (ascii, every) = (Not(Cmp(Text(AsciiPath), PredicateAtom.GreaterOrEqual, Param(1))), Not(Cmp(Text(BandsPath), PredicateAtom.GreaterOrEqual, Param(1))));
            var inCase = new SqlPredicate.Case(Cmp(Text(AsciiPath), PredicateAtom.Greater, Param(1)), Eq(Text(NamePath), "a"), Eq(Text(NamePath), "b"));
            foreach (var (beside, proven) in new (SqlPredicate, bool)[] { (ascii, true), (inCase, true), (every, false) })
            {
                var conjunct = Or(Standing(Param(0)), beside);
                var copy = AnchoredOf(conjunct);
                copy.Should().Be(Or(Standing(anchor), beside), "only the ordering that stands is anchored");
                var answer = GenerateAll([conjunct, copy!], RenderingSet.Production);
                (answer.Of(conjunct).Kind, answer.Of(copy!).Kind).Should().Be((RenderingVerdictKind.Unproven, proven ? RenderingVerdictKind.Proven : RenderingVerdictKind.Unproven), $"{conjunct}: {answer.Of(copy!).Reason}");
                if (proven)
                {
                    CosmosFilterRendering.AnchorsStand(answer.Of(copy!).Best!).Should().BeTrue(conjunct.ToString());
                    CosmosFilterRendering.Read(conjunct, copy, answer, _ => true)!.Value.Root.Should().Be(copy, conjunct.ToString());
                    answer.Of(copy!).Best!.Subforms.Where(f => f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.IsAnchor(f.Right)).Should().ContainSingle(conjunct.ToString())
                        .Which.Path.Should().Be(SqlValue.Spell(BandsPath));
                }
                else
                    CosmosFilterRendering.Read(conjunct, copy, answer, _ => true).Should().BeNull(conjunct.ToString());
            }
        }

        /// <summary>
        /// Under every bounded set, the bands the anchor place leaves out of the parameter's place are exactly those the bound
        /// cuts a value before (review m15): a class is left out where <see cref="Adapter.Metadata.CosmosServiceOrder.LowerBound"/>
        /// cuts a value before its character and <see cref="Adapter.Metadata.CosmosServiceOrder.UpperBound"/> raises the cut,
        /// so a change to the rows cannot part them unnoticed. Under Production those are the high band and the surrogates,
        /// U+FDD0 and U+FFFD within them.
        /// </summary>
        [Fact]
        public void TheAnchorLeavesOutTheBandsTheBoundCutsBefore()
        {
            var samples = new Dictionary<string, string>
            {
                [SurrogateBand] = "\U0001F600", [HighBand] = "\uE000", [NonAsciiBand] = "\u00E9", [TrimmedClass] = "\u0009", [NulClass] = "\u0000",
                [ReplacementClass] = "\uFFFD", [EscapeClass] = "\uFDD0", [UnpairedClass] = "\uD800", [LineTerminatorClass] = "\u2028",
            };
            samples.Keys.Should().BeEquivalentTo(AllBands, "a sample of every class");
            foreach (var (member, sample) in samples)
                BandsOfText(sample).Should().Contain(member, member);

            var conjunct = Cmp(Text(BandsPath), PredicateAtom.Less, Param(0));
            var (place, anchor) = (PlaceOf(0, "VARCHAR"), ProbeTheory.AnchorPlace.Of(ProbeTheory.Ir.Parameter.Of(0L, "VARCHAR")));
            var bounded = System.Enum.GetValues<RenderingSet>().Where(set => ProbeTheory.Theory.Check(ProbeTheory.Bounded.Of(set))).ToList();
            bounded.Should().NotBeEmpty();
            foreach (var set in bounded)
            {
                var (_, (own, anchored)) = GenerateAll([conjunct, AnchoredOf(conjunct)!], set, (bundle, _) =>
                    (bundle.Scope.Get(ProbeTheory.ImportedChars.Of(place)), bundle.Scope.Get(ProbeTheory.ImportedChars.Of(anchor))));
                var left = own.Where(c => anchored.Contains(c) == false).ToHashSet();
                foreach (var member in own)
                {
                    var cut = Adapter.Metadata.CosmosServiceOrder.LowerBound("a" + samples[member]) == "a";
                    (Adapter.Metadata.CosmosServiceOrder.UpperBound("a" + samples[member]) == "b").Should().Be(cut, member);
                    left.Contains(member).Should().Be(cut, $"{member} under {set}");
                }
            }

            ValueSet.From(samples.Keys.Where(m => Adapter.Metadata.CosmosServiceOrder.LowerBound("a" + samples[m]) == "a"))
                .Should().BeEquivalentTo(ClassSet(JsonValues.Closed(JsonCharacterBand.FromD800)), "the bound's line is U+D800's");
        }

        /// <summary>
        /// An anchored parameter spells its ordinal and type apart from the parameter's (<c>?0!:VARCHAR</c>), so the memo's key
        /// tells the two roots apart and holds no value; a path compared with one is read as one compared with the parameter
        /// is, beneath an arm or a later round as its path's narrowing there, its twin the comparison with the parameter; and
        /// the facts graph never reads one, its writer refusing it.
        /// </summary>
        [Fact]
        public void AnAnchoredParameterIsTheRenderingGraphsAlone()
        {
            var anchored = new SqlValue.Anchored(new SqlValue.Parameter(0, "VARCHAR"));
            anchored.ToString().Should().Be("?0!:VARCHAR");
            var compared = Cmp(Text(NamePath), PredicateAtom.Less, anchored);
            (RenderingBundle.IsComputed(compared), RenderingBundle.ReadsAParameter(compared), RenderingBundle.ReadsAParameter(new SqlPredicate.Beneath(1, compared))).Should().Be((true, true, true));
            RenderingBundle.TwinOf(new SqlPredicate.Beneath(1, compared)).Should().Be(new SqlPredicate.Beneath(1, Cmp(Text(NamePath), PredicateAtom.Less, Param(0))));
            RenderingBundle.TwinOf(Cmp(Text(NamePath), PredicateAtom.Less, Param(0))).Should().BeNull("a leaf with no anchor has no twin");
            using (var bundle = ProbeTheory.Open(RenderingSet.Production))
            {
                var root = bundle.Write(compared);
                bundle.Import(Source, NamePath, NullableStrings, Stored);
                bundle.AssumeComputed(Source with { Round = 1 }, compared, [(NamePath, Strings, null)]);
                bundle.Generate(root);
                bundle.RunGenerate(RenderingBundle.WidthOf([compared])).StopReason.Should().Be(RunStopReason.Completed);
                bundle.ReadBest(root).Best.Should().Be(ServiceForm.ComparePathsOf(CosmosServiceTest.Less, SqlValue.Spell(NamePath), Anchor(0)),
                    "beneath the round the path is never null, and over the anchor place it parts from no value");
            }

            var writer = new PredicateWriter(ProbeTheory.Ir, path => JsonFactEncoding.Path(path).ToTerm(ProbeTheory.Paths));
            writer.Invoking(w => w.Value(anchored)).Should().Throw<NotSupportedException>("only the rendering graph reads a parameter as an anchor");
            writer.Value(new SqlValue.Parameter(0, "VARCHAR")).Should().NotBeNull();
        }

        /// <summary>The anchored comparisons of a predicate, each with whether it stands beneath <c>AND</c> and <c>OR</c> alone.</summary>
        static IEnumerable<(SqlPredicate.Compare Compare, bool Standing)> AnchorsOf(SqlPredicate predicate, bool standing = true) => predicate switch
        {
            SqlPredicate.And a => a.Arms.SelectMany(x => AnchorsOf(x, standing)),
            SqlPredicate.Or o => o.Arms.SelectMany(x => AnchorsOf(x, standing)),
            SqlPredicate.Not n => AnchorsOf(n.Operand, false),
            SqlPredicate.Case c => new[] { c.Condition, c.Then, c.Else }.SelectMany(x => AnchorsOf(x, false)),
            SqlPredicate.Beneath b => AnchorsOf(b.Leaf, false),
            SqlPredicate.Compare { Right: SqlValue.Anchored } c => [(c, standing)],
            _ => [],
        };

        /// <summary>
        /// The anchored copy anchors only a comparison standing beneath <c>AND</c> and <c>OR</c> alone, the one place an anchor
        /// can stand: a comparison beneath a <c>NOT</c> or in a <c>CASE</c> keeps its parameter, so no arm's condition, which
        /// the facts graph is asked of, holds an anchor, and the leaf is read as the conjunct's own. Its junctions are in
        /// digest order, which an anchor may change: <c>?1!:</c> sorts before <c>?10!:</c>, where <c>?1:</c> sorts after
        /// <c>?10:</c>.
        /// </summary>
        [Fact]
        public void TheCopyAnchorsOnlyTheComparisonsThatStand()
        {
            SqlValue Anchored(long ordinal) => new SqlValue.Anchored(new SqlValue.Parameter(ordinal, "VARCHAR"));
            var id = new SqlValue.Raw(IdPath) { Column = "VARCHAR" };
            var (beneathNot, inCondition, inArm) = (Not(Cmp(Text(SeekPath), PredicateAtom.Equal, Param(1))), Cmp(Text(SeekPath), PredicateAtom.Equal, Param(2)), Cmp(Text(SeekPath), PredicateAtom.NotEqual, Param(3)));
            var conjunct = Or(Cmp(Text(SeekPath), PredicateAtom.Greater, Param(0)), beneathNot, new SqlPredicate.Case(inCondition, inArm, Eq(id, "a")));
            var copy = AnchoredOf(conjunct)!;

            copy.Should().Be(SqlPredicate.AnyOf([Cmp(Text(SeekPath), PredicateAtom.Greater, Anchored(0)), beneathNot, new SqlPredicate.Case(inCondition, inArm, Eq(id, "a"))]));
            AnchorsOf(copy).Should().OnlyContain(a => a.Standing).And.HaveCount(1);
            RenderingBundle.ArmsOf(copy).SelectMany(a => a.Conditions).SelectMany(c => c.Subterms).OfType<SqlPredicate.Compare>().Should().NotContain(c => c.Right is SqlValue.Anchored,
                "the facts graph is asked of an arm's conditions, and reads no anchor");
            RenderingBundle.ArmsOf(copy).Select(a => (a.Leaf.Digest, RenderingBundle.KeyOf(a.Conditions))).Should().Equal(RenderingBundle.ArmsOf(conjunct).Select(a => (a.Leaf.Digest, RenderingBundle.KeyOf(a.Conditions))),
                "a leaf in a CASE is read as the conjunct's own");

            var tens = Or(Cmp(Text(SeekPath), PredicateAtom.Greater, Param(1)), Cmp(Text(SeekPath), PredicateAtom.Greater, Param(10)));
            ((SqlPredicate.Or)tens).Arms.Select(a => a.Digest).Should().BeInAscendingOrder(StringComparer.Ordinal);
            var anchored = (SqlPredicate.Or)AnchoredOf(tens)!;
            anchored.Arms.Select(a => a.Digest).Should().BeInAscendingOrder(StringComparer.Ordinal, "a junction spells one meaning one way");
            anchored.Arms.Should().Equal(Cmp(Text(SeekPath), PredicateAtom.Greater, Anchored(1)), Cmp(Text(SeekPath), PredicateAtom.Greater, Anchored(10)));
        }

        /// <summary>
        /// Each statement planned from the text over the differential's containers, served by the target, that S was asked of
        /// and that holds a parameter, the first of each text's; none for a text none of whose
        /// statements S opened a bundle for holds one, a text planned before among them, whose answers S remembered.
        /// </summary>
        internal static IReadOnlyList<CosmosFilterStatement?> Planned(IReadOnlyList<string> sql, CosmosServiceTarget target = CosmosServiceTarget.Azure)
        {
            var probe = new StatementsOpened();
            var reasoning = new CosmosReasoning(new JsonFactGenerations(CosmosReasoning.Rows), probe: probe);
            var containers = RenderingInputs.Built([.. EndToEnd.CosmosDifferentialTests.Containers.Select(c => c.WithReasoning(reasoning).WithServiceTarget(target))]);
            var planned = new List<CosmosFilterStatement?>();
            foreach (var text in sql)
            {
                probe.Seen.Clear();
                RenderingInputs.Differential("parameters", [text], containers).Single().Plan();
                planned.Add(probe.Seen.FirstOrDefault(s => s.Conjuncts.Any(c => Adapter.Sql.CosmosParameterSlots.In(c).Count > 0)));
            }

            return planned;
        }

        /// <summary>
        /// A statement's admission with every conjunct S's, under a set: its rounds driven by a scope
        /// of its own as the statement's own scope drives them, the closing call among them, and what it came to.
        /// </summary>
        internal static (CosmosFilterRendering Rendering, CosmosFilterRendering.Resolution Resolution) Owned(CosmosFilterStatement statement, RenderingSet set)
        {
            var rendering = new CosmosFilterRendering(statement, set, null, [.. statement.Statement.Conjuncts.Select(_ => true)], null);
            CosmosStatementScope? scope = null;
            scope = CosmosOracle.For(statement.DeclarationForCheck).Admit(statement.Statement, round => new([], rendering.Answer(round, scope!)));
            _ = scope.Residual;
            return (rendering, rendering.Resolve(scope));
        }

        /// <summary>A schema's probe that keeps each statement whose bundle S opened, and asks no set beside the statement's own.</summary>
        sealed class StatementsOpened : ICosmosRenderingProbe
        {

            public System.Collections.Concurrent.ConcurrentQueue<CosmosFilterStatement> Seen { get; } = new();

            public IReadOnlyList<RenderingSet> Sets => [];

            public Func<SqlPredicate, bool>? ReadExactly => null;

            public Func<CosmosStatementScope, int, (Scope? Context, PredicateRules? Rules)?>? RenderedFrom => null;

            public Func<string, string>? Signature => null;

            void ICosmosRenderingProbe.Opened(CosmosFilterStatement statement, CosmosFilterRendering.Question question, RenderingBundle bundle, IReadOnlyList<Pred> terms,
                ImportReport import, RenderingRun run, TimeSpan elapsed) => Seen.Enqueue(statement);

        }

        /// <summary>
        /// The admission's question beside a planned statement's conjuncts, every one taken as owned:
        /// each conjunct holding a standing ordering against a character parameter is asked with its anchored copy in one
        /// bundle, beside a <c>CASE</c> whose condition compares a character parameter too, whose arms are read beneath the
        /// conditions the facts graph reads exactly and so must hand it no anchor (check b08, round 1, where this failed to
        /// plan). The seek's copy is proven under Production and not under the emulator's set, which writes no anchor
        /// place. What round 1 admits, each on its own root or its copy, is the printer's to write: a conjunct standing on its
        /// copy under Production alone, and under the emulator's set none (<see cref="TheAdmissionStandsOnTheRootsItAdmitted"/>
        /// drives the rounds whole).
        /// </summary>
        [Fact]
        public void TheAdmissionAsksTheCopyAndHandsTheFactsGraphNoAnchor()
        {
            // Which conjuncts round 1 admits on their copy under Production, by statement: the seek; the ordering beside an
            // equality of id; the ordering beside an equality beneath a NOT; the ordering beside a CASE whose condition compares
            // the parameter; and none where the CASE's condition holds a function or a typed accessor, both weakened.
            int[][] onCopies = [[0], [0], [0], [0], [], []];

            const string S = "JSON_VALUE(c.\"DOC\", '$.s')";
            string[] sql =
            [
                $"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR ({S} = ? AND c.\"id\" > ?)",
                $"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? AND c.\"id\" = ?",
                $"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR NOT ({S} = ?)",
                $"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR CASE WHEN {S} = ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END",
                $"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR CASE WHEN CHAR_LENGTH({S}) > 2 AND {S} <> ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END",
                "SELECT c.\"id\" FROM typed AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') > ? OR CASE WHEN CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) > 8E0 AND JSON_VALUE(c.\"DOC\", '$.label') = ? "
                    + "THEN c.\"$.category\" = 'b' ELSE c.\"$.category\" = 'a' END",
            ];
            var probe = new StatementsOpened();
            var reasoning = new CosmosReasoning(new JsonFactGenerations(CosmosReasoning.Rows), probe: probe);
            var containers = RenderingInputs.Built([.. EndToEnd.CosmosDifferentialTests.Containers.Select(c => c.WithReasoning(reasoning))]);
            for (var n = 0; n < sql.Length; n++)
            {
                probe.Seen.Clear();
                RenderingInputs.Differential("anchored", [sql[n]], containers).Single().Plan();
                var statement = probe.Seen.First(s => s.Statement.Conjuncts.Any(c => AnchoredOf(c) is not null));
                var (scope, conjuncts) = (statement.ScopeForCheck, statement.Statement.Conjuncts);
                var copies = conjuncts.Select(AnchoredOf).OfType<SqlPredicate>().ToList();
                foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                {
                    var rendering = new CosmosFilterRendering(statement, set, null, [.. conjuncts.Select(_ => true)], null);
                    var all = Enumerable.Range(0, conjuncts.Count).ToList();
                    var admitted = rendering.Invoking(r => r.Answer(new AdmissionRound(1, scope.Terms.Root, all, _ => scope.Terms.Root), scope)).Should().NotThrow($"{sql[n]} under {set}").Which;
                    var round = rendering.Rounds.Single();
                    admitted.Where(i => rendering.Admissions[i].Root.Digest != conjuncts[i].Digest).Should()
                        .BeEquivalentTo(set == RenderingSet.Production ? onCopies[n] : [], $"{sql[n]} under {set}: which round 1 admits on its copy");
                    admitted.Should().OnlyContain(i => rendering.Admissions[i].Root.Digest == conjuncts[i].Digest || copies.Any(c => c.Digest == rendering.Admissions[i].Root.Digest),
                        $"{sql[n]} under {set}");
                    round.Answer.Declined.Should().BeNull($"{sql[n]} under {set}");
                    round.Question.Roots.Should().Contain(copies, $"{sql[n]} under {set}");
                    copies.Should().OnlyContain(c => round.Answer.Roots.ContainsKey(c.Digest), $"{sql[n]} under {set}");
                    if (n == 0)
                        round.Answer.Roots[copies[0].Digest].Kind.Should().Be(set == RenderingSet.Production ? RenderingVerdictKind.Proven : RenderingVerdictKind.Unproven, set.ToString());

                    rendering.Resolve(scope).Voided.Should().BeFalse($"{sql[n]} under {set}");
                }

                copies.SelectMany(c => AnchorsOf(c)).Should().OnlyContain(a => a.Standing, sql[n]);
            }
        }

        /// <summary>
        /// The admission with every conjunct S's, its rounds driven whole as the statement's own scope drives them (owed by check
        /// b08's two rounds): under Production the keyset seek stands on its copy; an ordering beside an equality of <c>id</c>
        /// stands on its copy and the equality on its own root, their composite standing where the junction of their own
        /// roots is unproven; two orderings of one path stand each on its copy, their composite read from the closing bundle,
        /// since round 1 asked the junction of their own roots; an ordering beside a <c>CASE</c> whose condition
        /// compares the parameter stands on its copy; an ordering of a property a later round proves a string stands on its copy
        /// in that round, beneath its stratum, its composite read from the closing bundle; and a copy admitted in round 1
        /// beside an ordering a later round admits on its own root stands in a composite the last round's own bundle holds.
        /// Under the emulator's set no admission stands on a copy, the equality of <c>id</c> standing on its own root. Nothing
        /// is voided.
        /// </summary>
        [Fact]
        public void TheAdmissionStandsOnTheRootsItAdmitted()
        {
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')", Label = "JSON_VALUE(c.\"DOC\", '$.label')", Kind = "JSON_VALUE(c.\"DOC\", '$.kind')";
            (string Sql, string[] Copies, string[] Own, string Composite)[] cases =
            [
                ($"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR ({S} = ? AND c.\"id\" > ?)", ["seek"], [], "round"),
                ($"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? AND c.\"id\" = ?", ["s >"], ["id ="], "closing"),
                ($"SELECT c.\"id\" FROM ordering AS c WHERE {S} >= ? AND {S} <= ?", ["s >=", "s <="], [], "closing"),
                ($"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR CASE WHEN {S} = ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END", ["case"], [], "round"),
                ($"SELECT c.\"id\" FROM kinds AS c WHERE {Kind} = 'a' AND {Label} > ?", ["label >"], ["kind ="], "closing"),
                ($"SELECT c.\"id\" FROM kinds AS c WHERE {Kind} = 'a' AND {Label} < 'm' AND c.\"id\" > ?", ["id >"], ["kind =", "label <"], "round"),
            ];

            var planned = Planned([.. cases.Select(c => c.Sql)]);
            for (var n = 0; n < cases.Length; n++)
            {
                var statement = planned[n] ?? throw new InvalidOperationException(cases[n].Sql + " asked S nothing");
                var conjuncts = statement.Statement.Conjuncts;
                foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                {
                    var (rendering, resolution) = Owned(statement, set);
                    var shown = $"{cases[n].Sql} under {set}: " + string.Join("; ", rendering.Admissions.OrderBy(a => a.Key).Select(a =>
                        $"#{a.Key} {conjuncts[a.Key]} round {a.Value.Round} on its {(a.Value.Root.Digest == conjuncts[a.Key].Digest ? "own root" : "copy")} as {a.Value.Form}"))
                        + $"; standing {string.Join(", ", resolution.Forms.Keys)}; residual {string.Join(", ", resolution.Residual)}";
                    TestContext.Current.TestOutputHelper?.WriteLine(shown);

                    resolution.Voided.Should().BeFalse(shown);
                    var copies = rendering.Admissions.Where(a => a.Value.Root.Digest != conjuncts[a.Key].Digest).ToList();
                    if (set == RenderingSet.Emulator)
                    {
                        copies.Should().BeEmpty("the emulator's set writes no anchor place: " + shown);
                        continue;
                    }

                    copies.Should().HaveCount(cases[n].Copies.Length, shown);
                    rendering.Admissions.Count(a => a.Value.Root.Digest == conjuncts[a.Key].Digest).Should().Be(cases[n].Own.Length, shown);
                    resolution.Forms.Keys.Should().BeEquivalentTo(rendering.Admissions.Keys, "every admission stands: " + shown);
                    copies.Should().OnlyContain(a => a.Value.Root.Digest == AnchoredOf(conjuncts[a.Key])!.Digest, shown);

                    // Which bundle holds the composite of the admitted roots: the last round's own, or the closing bundle.
                    var junction = SqlPredicate.AllOf(rendering.Admissions.OrderBy(a => a.Key).Select(a => a.Value.Root));
                    var last = rendering.Rounds[^1];
                    var held = rendering.Admissions.Count == 1 ? last.Answer.Roots.ContainsKey(rendering.Admissions.Single().Value.Root.Digest) : last.Answer.Roots.ContainsKey(junction.Digest);
                    (held ? "round" : "closing").Should().Be(cases[n].Composite, shown);
                    if (cases[n].Composite == "closing")
                        resolution.WeakeningQuestion.Should().Match<CosmosFilterRendering.Question>(q => q.Site == CosmosFilterRendering.Admission, shown);
                }
            }
        }

        /// <summary>What a predicate tests: a comparison's left, a one-place test's value; none for a junction or an opaque term.</summary>
        static SqlValue? SubjectOf(SqlPredicate term) => term switch
        {
            SqlPredicate.Compare c => c.Left,
            SqlPredicate.In i => i.Value,
            SqlPredicate.IsNull n => n.Value,
            SqlPredicate.IsDefined d => d.Value,
            SqlPredicate.TypeTest t => t.Value,
            SqlPredicate.Affix a => a.Value,
            _ => null,
        };

        static CosmosServiceTest Spelled(string op) => op switch
        {
            PredicateAtom.Equal => CosmosServiceTest.Equal,
            PredicateAtom.NotEqual => CosmosServiceTest.NotEqual,
            PredicateAtom.Less => CosmosServiceTest.Less,
            PredicateAtom.LessOrEqual => CosmosServiceTest.LessOrEqual,
            PredicateAtom.Greater => CosmosServiceTest.Greater,
            _ => CosmosServiceTest.GreaterOrEqual,
        };

    }

}
