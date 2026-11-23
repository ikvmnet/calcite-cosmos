using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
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
                var placed = right.Overlaps(ValueSet.Of(PredicateAtom.Itself, PredicateAtom.ExactValue, PredicateAtom.DoubleValue, PredicateAtom.BooleanValue));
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
        /// No predicate the loader builds has a parameter for its subject (review m6): a comparison stands with its place on
        /// the left, mirrored where the parameter was written first; and a parameter's null test, its equality with a literal,
        /// a membership of it and a <c>LIKE</c> of it are opaque. So no template's left reader is a parameter's reading
        /// (<see cref="RenderingTemplatesTests"/>).
        /// </summary>
        [Fact]
        public void NoPredicateTheLoaderBuildsHasAParameterForItsSubject()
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
