using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Saturation;

using FluentAssertions;

using Xunit;

using org.apache.calcite.jdbc;
using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.OracleFixture;

using JsonFact = Apache.Calcite.Cosmos.Facts.JsonFact;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Metadata
{

    /// <summary>
    /// Reading a filter into the IR: each spelling of a path Calcite produces becomes the reading it means, and what is not
    /// read is opaque.
    /// </summary>
    public sealed class CosmosPredicateLoaderTests
    {

        static readonly JsonDocumentPath Label = P("label");
        static readonly JsonDocumentPath Kind = P("kind");
        static readonly JsonDocumentPath Category = P("category");
        static readonly JsonDocumentPath N = P("n");

        readonly JavaTypeFactoryImpl _types = new();
        readonly RexBuilder _rex;
        readonly List<CosmosPath?> _fields;
        readonly List<CosmosReading> _readings;

        public CosmosPredicateLoaderTests()
        {
            _rex = new RexBuilder(_types);
            _fields = new List<CosmosPath?>
            {
                CosmosPath.Root("c"),                       // 0: DOC
                CosmosPath.Root("c").Property("category"),  // 1: a promoted VARIANT column
                CosmosPath.Root("c").Property("label"),     // 2: a projection of JSON_VALUE, read as text
            };
            _readings = new List<CosmosReading> { CosmosReading.Typed, CosmosReading.Typed, CosmosReading.Text };
        }

        org.apache.calcite.rel.type.RelDataType Sql(SqlTypeName name) => _types.createSqlType(name);

        RexNode Doc => _rex.makeInputRef(Sql(SqlTypeName.VARCHAR), 0);

        RexNode Variant => _rex.makeInputRef(_types.createTypeWithNullability(Sql(SqlTypeName.VARIANT), true), 1);

        RexNode TextField => _rex.makeInputRef(Sql(SqlTypeName.VARCHAR), 2);

        /// <summary>The text field's reading, written apart as a field (h15b).</summary>
        static SqlValue LabelField => new SqlValue.Text(Label) { Form = PredicateAtom.FieldForm };

        static java.util.List Nodes(params RexNode[] nodes)
        {
            var list = new java.util.ArrayList();
            foreach (var node in nodes)
                list.add(node);
            return list;
        }

        RexNode JsonValue(string path, SqlTypeName? type = null) =>
            _rex.makeCall(Sql(type ?? SqlTypeName.VARCHAR), SqlStdOperatorTable.JSON_VALUE, Nodes(Doc, Str("$." + path)));

        RexNode Str(string value) => _rex.makeLiteral(value);

        RexNode Num(long value) => _rex.makeExactLiteral(new java.math.BigDecimal(value));

        RexNode Call(org.apache.calcite.sql.SqlOperator op, params RexNode[] operands) => _rex.makeCall(op, operands);

        PredicateStatement Load(RexNode condition) =>
            new CosmosPredicateLoader.Loading(_fields, _readings, "c").Statement(CosmosFilterStatement.ConjunctsOf(condition));

        SqlPredicate One(RexNode condition) => Load(condition).Conjuncts.Should().ContainSingle().Subject;

        /// <summary>
        /// Checked arithmetic is no plain operator: Calcite raises where a checked sum leaves its type and wraps where a plain
        /// one does. Each call is read by its operator's key, so the plain sum is the place its typed rows answer for and the
        /// service spells, and the checked one is a call no row names and no spelling writes, compared, an opaque term.
        /// </summary>
        [Fact]
        public void CheckedArithmeticIsNotThePlainOperator()
        {
            var n = JsonValue("n", SqlTypeName.INTEGER);
            var plain = One(Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.PLUS, n, Num(1)), Num(2))).Should().BeOfType<SqlPredicate.Compare>()
                .Which.Left.Should().BeOfType<SqlValue.Call>().Subject;
            plain.Function.Should().Be(CosmosAxioms.Plus);
            plain.Spelled.Should().NotBeNull("the service spells the plain sum");
            CosmosRendering.Definition.FunctionNames.Should().Contain(name => name.Operator == plain.Function);

            var statement = Load(Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.CHECKED_PLUS, n, Num(1)), Num(2)));
            statement.Conjuncts.Should().Equal(Opaque(0));
            var @checked = statement.Opaques[0].Should().BeOfType<SqlValue.Call>().Which.Operands[0].Should().BeOfType<SqlValue.Call>().Subject;
            @checked.Function.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.CHECKED_PLUS)).And.NotBe(plain.Function);
            @checked.Spelled.Should().BeNull("no spelling writes a checked sum");
            CosmosRendering.Definition.FunctionNames.Should().NotContain(name => name.Operator == @checked.Function, "no row is of the checked sum");
        }

        /// <summary>
        /// A remainder is read by the rows measured as the service's <c>%</c>. Calcite converts SQL's <c>%</c>, which a
        /// conformance such as <c>LENIENT</c> admits, into <c>MOD</c> before any Rex is read, and the rows were measured of
        /// <c>MOD</c> written as the service's <c>%</c>, so they are filed under <c>MOD</c>'s key at each type they measured,
        /// and none under the key of <c>%</c>, which no plan carries. <c>MOD</c> over a typed reading is a place of its own,
        /// spelled as the service's <c>%</c>, whose typed rows the rendering graph reads; compared, it is a comparison the
        /// graph owns rather than an opaque term. A call of <c>%</c> built by hand, which no conversion makes, is spelled
        /// alike, so its comparison is the graph's too, which no row licenses, and never an opaque term the translator writes
        /// whole as the service's <c>%</c>.
        /// </summary>
        [Fact]
        public void ModIsReadByTheRowsMeasuredForPercent()
        {
            CosmosAxioms.Mod.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.MOD));
            var builder = new Apache.Calcite.Data.CalciteConnectionStringBuilder { Conformance = "LENIENT" };
            using (var connection = new Apache.Calcite.Data.CalciteConnection(builder.ConnectionString))
            {
                connection.Open();
                var name = Measurements.MaterialisedTable.Of(SqlTypeName.INTEGER, ["7"]).AddTo(connection);
                using var explain = connection.CreateCommand();
                explain.CommandText = $"EXPLAIN PLAN FOR SELECT \"v\" % 2 FROM \"{name}\"";
                ((string?)explain.ExecuteScalar()).Should().Contain("MOD(").And.NotContain("%", "SQL's % is planned as MOD");
            }

            var names = CosmosRendering.Definition.FunctionNames;
            names.Where(name => name.Operator == CosmosAxioms.Mod).Select(name => (name.Type, name.Name)).Should().BeEquivalentTo(
                new[] { "INTEGER", "BIGINT", "DECIMAL", "DOUBLE" }.Select(type => ((string?)type, CosmosAxioms.Mod + ":" + type)));
            names.Should().NotContain(name => name.Operator == CosmosOperatorKey.Of(SqlStdOperatorTable.PERCENT_REMAINDER), "no plan carries %, which Calcite converts into MOD");

            var mod = One(Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.MOD, JsonValue("n", SqlTypeName.INTEGER), Num(3)), Num(1))).Should().BeOfType<SqlPredicate.Compare>()
                .Which.Left.Should().BeOfType<SqlValue.Call>().Subject;
            mod.Function.Should().Be(CosmosAxioms.Mod);
            mod.Type.Should().Be("INTEGER");
            mod.Spelled.Should().Be("($[\"n\"] % integer|3)", "the service spells MOD as its infix %");

            var percent = One(Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.PERCENT_REMAINDER, JsonValue("n", SqlTypeName.INTEGER), Num(3)), Num(1))).Should().BeOfType<SqlPredicate.Compare>()
                .Which.Left.Should().BeOfType<SqlValue.Call>().Subject;
            percent.Function.Should().Be(CosmosOperatorKey.Of(SqlStdOperatorTable.PERCENT_REMAINDER));
            percent.Spelled.Should().Be("($[\"n\"] % integer|3)", "a call of % is a place no row names, not an opaque term written whole");
        }

        /// <summary>
        /// An item is read at its own operator's base and safety. <c>ITEM</c> counts from one, so <c>ITEM(tags, 1)</c> is the
        /// path's first element and <c>ITEM(tags, 0)</c> no path at all.
        /// BigQuery's <c>OFFSET</c>, <c>ORDINAL</c>, <c>SAFE_OFFSET</c> and <c>SAFE_ORDINAL</c> share its kind and class, each
        /// at a base of its own, and each raises where a path reads undefined: over a value that is not an array,
        /// <c>OFFSET</c> and <c>ORDINAL</c> past either end, and <c>SAFE_OFFSET</c> at the array's length and one past it,
        /// whatever its flag says (<c>CosmosOperatorUniverseTests.AnItemOperatorsBaseAndSafetyAreItsOwn</c>). So none is
        /// read as a path at any index: each is a call keyed by its own operator, which no spelling writes, a type test over
        /// it a test of that call, and its <c>IS NOT NULL</c> an opaque term.
        /// </summary>
        [Fact]
        public void AnItemIsReadAtItsOwnBase()
        {
            var tags = _rex.makeCall(Sql(SqlTypeName.ANY), CosmosOperators.RawAccessor, Nodes(Doc, Str("$.tags")));
            var paths = new CosmosRexPaths(_fields, spelled: false, _readings);
            RexNode Item(org.apache.calcite.sql.SqlOperator op, long index) => Call(op, tags, Num(index));

            One(Call(CosmosOperators.IsString, Item(SqlStdOperatorTable.ITEM, 1)))
                .Should().Be(new SqlPredicate.TypeTest("IS_STRING", new SqlValue.Raw(P("tags").Element(0)) { Form = PredicateAtom.ItemForm }));
            One(Call(CosmosOperators.IsString, Item(SqlStdOperatorTable.ITEM, 2)))
                .Should().Be(new SqlPredicate.TypeTest("IS_STRING", new SqlValue.Raw(P("tags").Element(1)) { Form = PredicateAtom.ItemForm }));
            paths.TryResolvePath(Item(SqlStdOperatorTable.ITEM, 1), out var first).Should().BeTrue();
            first.Should().Be(CosmosPath.Root("c").Property("tags").Index(0));
            paths.TryResolvePath(Item(SqlStdOperatorTable.ITEM, 0), out _).Should().BeFalse("ITEM names no element 0");

            foreach (var op in new[] { SqlLibraryOperators.OFFSET, SqlLibraryOperators.ORDINAL, SqlLibraryOperators.SAFE_OFFSET, SqlLibraryOperators.SAFE_ORDINAL })
                foreach (var index in new[] { 0L, 1L, 2L })
                {
                    var item = Item(op, index);
                    paths.TryResolvePath(item, out _).Should().BeFalse("{0} raises where a path reads undefined", item);

                    var tested = One(Call(CosmosOperators.IsString, item)).Should().BeOfType<SqlPredicate.TypeTest>().Which.Value.Should().BeOfType<SqlValue.Call>().Subject;
                    tested.Function.Should().Be(CosmosOperatorKey.Of(op), "{0} is read as its own operator", item);
                    tested.Spelled.Should().BeNull("no spelling writes {0}", op.getName());

                    var statement = Load(Call(SqlStdOperatorTable.IS_NOT_NULL, item));
                    statement.Conjuncts.Should().Equal(Opaque(0));
                    statement.Opaques[0].Should().BeOfType<SqlValue.Call>().Which.Operands[0].Should().BeOfType<SqlValue.Call>()
                        .Which.Function.Should().Be(CosmosOperatorKey.Of(op));
                }
        }

        /// <summary>
        /// <c>StringToArray</c> resolves to a path only over a <c>JSON_QUERY</c> read as text, whose text is the fragment's.
        /// There a test of its value is read as the path's: over a scalar and an object, where the composition is null, its
        /// <c>IS NOT NULL</c> keeps them and its <c>IS NULL</c> drops them, and a member of it is the object's, as
        /// <c>TODO.md</c> records. Over a <c>JSON_VALUE</c>, read as text or as the raw value, it is the service's function,
        /// which parses a string the path holds and is <c>undefined</c> over an array, where <c>JSON_VALUE</c> is null; and
        /// so it is over a <c>JSON_QUERY</c> returning an array type, which is the array itself, over which the function is
        /// <c>undefined</c>. Over either it addresses no path, and a test of it is an opaque term. By both operators'
        /// identities, wherever <c>StringToArray</c> was declared: the schema's own declaration of it is the adapter's
        /// operator, and a function merely named <c>StringToArray</c> or <c>JSON_QUERY</c> is the host's. While any accessor
        /// beneath it was elided, <c>StringToArray(JSON_VALUE(…))</c> traversed the array a text names nothing of, and its
        /// <c>IS NOT NULL</c> held where the path held an array.
        /// </summary>
        [Fact]
        public void StringToArrayOverATextIsNoPath()
        {
            var paths = new CosmosRexPaths(_fields, spelled: false, _readings);
            var query = _rex.makeCall(Sql(SqlTypeName.VARCHAR), SqlStdOperatorTable.JSON_QUERY, Nodes(Doc, Str("$.tags")));
            var raw = _rex.makeCall(Sql(SqlTypeName.ANY), CosmosOperators.RawAccessor, Nodes(Doc, Str("$.tags")));
            var tags = CosmosPath.Root("c").Property("tags");

            paths.TryResolvePath(Call(CosmosOperators.StringToArray, query), out var path).Should().BeTrue();
            path.Should().Be(tags);
            One(Call(SqlStdOperatorTable.IS_NOT_NULL, Call(CosmosOperators.StringToArray, query)))
                .Should().Be(new SqlPredicate.Not(new SqlPredicate.IsNull(new SqlValue.Raw(P("tags")) { Form = PredicateAtom.ItemForm })),
                    "over a JSON_QUERY a test of it is read as the path's, whose presence keeps a scalar and an object, where the composition is null");
            One(Call(SqlStdOperatorTable.IS_NULL, Call(CosmosOperators.StringToArray, query)))
                .Should().Be(new SqlPredicate.IsNull(new SqlValue.Raw(P("tags")) { Form = PredicateAtom.ItemForm }),
                    "over a JSON_QUERY a test of it is read as the path's, whose absence or null drops a scalar and an object, where the composition is null");
            paths.TryResolvePath(Call(SqlStdOperatorTable.ITEM, Call(CosmosOperators.StringToArray, query), Str("k")), out var member).Should().BeTrue("a member of it is read as the path's too, which an object holds");
            member.Should().Be(tags.Property("k"));

            foreach (var text in new[] { JsonValue("tags"), raw })
            {
                var parsed = Call(CosmosOperators.StringToArray, text);
                paths.TryResolvePath(parsed, out _).Should().BeFalse("{0} parses the string the path holds", parsed);
                One(Call(SqlStdOperatorTable.IS_NOT_NULL, parsed)).Should().BeOfType<SqlPredicate.Opaque>();
            }

            var array = _rex.makeCall(_types.createArrayType(Sql(SqlTypeName.VARCHAR), -1), SqlStdOperatorTable.JSON_QUERY, Nodes(Doc, Str("$.tags")));
            var listed = Call(CosmosOperators.StringToArray, array);
            paths.TryResolvePath(listed, out _).Should().BeFalse("a JSON_QUERY returning an array is the array, over which the service's function is undefined");
            One(Call(SqlStdOperatorTable.IS_NOT_NULL, listed)).Should().BeOfType<SqlPredicate.Opaque>();

            org.apache.calcite.sql.SqlOperator Wrapped(org.apache.calcite.schema.Function function) =>
                new org.apache.calcite.sql.validate.SqlUserDefinedFunction(new org.apache.calcite.sql.SqlIdentifier("StringToArray", org.apache.calcite.sql.parser.SqlParserPos.ZERO),
                    org.apache.calcite.sql.SqlKind.OTHER_FUNCTION, ReturnTypes.@explicit(SqlTypeName.ANY), null, null, function);

            var declared = CosmosSchemaFunctions.Instance.get("StringToArray");
            declared.size().Should().Be(1);
            paths.TryResolvePath(Call(Wrapped((org.apache.calcite.schema.Function)declared.iterator().next()), query), out var schemas).Should().BeTrue("the schema's own declaration is the adapter's operator");
            schemas.Should().Be(tags);
            paths.TryResolvePath(Call(Wrapped(new CosmosSchemaFunction(CosmosOperators.StringToArray, 1)), query), out _).Should().BeFalse("a declaration this table does not hold is no schema's own");
            var named = new org.apache.calcite.sql.SqlFunction("StringToArray", org.apache.calcite.sql.SqlKind.OTHER_FUNCTION, ReturnTypes.@explicit(SqlTypeName.ANY), null, OperandTypes.ANY,
                org.apache.calcite.sql.SqlFunctionCategory.USER_DEFINED_FUNCTION);
            paths.TryResolvePath(Call(named, query), out _).Should().BeFalse("a function merely named StringToArray may mean anything");
            var hostQuery = new org.apache.calcite.sql.SqlFunction("JSON_QUERY", org.apache.calcite.sql.SqlKind.OTHER_FUNCTION, ReturnTypes.@explicit(SqlTypeName.VARCHAR), null, OperandTypes.ANY_ANY,
                org.apache.calcite.sql.SqlFunctionCategory.USER_DEFINED_FUNCTION);
            paths.TryResolvePath(Call(CosmosOperators.StringToArray, Call(hostQuery, Doc, Str("$.tags"))), out _).Should().BeFalse("a function merely named JSON_QUERY may answer anything");
        }

        [Fact]
        public void AnEqualityOverTheAccessorComparesItsText()
        {
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), Str("x"))).Should().Be(Eq(Text(Label), "x"));
        }

        [Fact]
        public void ALiteralOnTheLeftIsReadAsTheMirroredComparison()
        {
            One(Call(SqlStdOperatorTable.LESS_THAN, Str("m"), JsonValue("label"))).Should().Be(Cmp(Text(Label), ">", Lit("m")));
        }

        [Fact]
        public void AnInIsOneMembership()
        {
            One(_rex.makeIn(JsonValue("kind"), Nodes(Str("a"), Str("b")))).Should().Be(In(Text(Kind), "a", "b"));
        }

        [Fact]
        public void ANotInSaysEachValueIsNotHeld()
        {
            var statement = Load(Call(SqlStdOperatorTable.NOT, _rex.makeIn(JsonValue("kind"), Nodes(Str("a"), Str("b")))));
            var facts = Oracle(Theory()).Admit(statement, (_, _) => true).Facts(OracleLicence.Select);

            facts.Knows(new JsonFact(Kind, new JsonClaim.NotEqualTo("a"))).Should().BeTrue();
            facts.Knows(new JsonFact(Kind, new JsonClaim.NotEqualTo("b"))).Should().BeTrue();
            facts.Knows(new JsonFact(Kind, new JsonClaim.Present())).Should().BeTrue();
        }

        [Fact]
        public void IsNotNullIsTheNegationOfANullTest()
        {
            One(Call(SqlStdOperatorTable.IS_NOT_NULL, JsonValue("label"))).Should().Be(IsNotNull(Text(Label)));
            One(Call(SqlStdOperatorTable.IS_NULL, JsonValue("label"))).Should().Be(IsNull(Text(Label)));
        }

        /// <summary>
        /// A field's raw value names the column its declared type is (rawtyped): a promoted path's <c>VARIANT</c>, and the
        /// string it is compared with the box Calcite casts it to (G8), one reading for both graphs since the switch (h15).
        /// </summary>
        [Fact]
        public void ARawFieldNamesItsColumn()
        {
            var equal = Call(SqlStdOperatorTable.EQUALS, Variant, _rex.makeAbstractCast(_types.createTypeWithNullability(Sql(SqlTypeName.VARIANT), false), Str("b")));
            Load(equal).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(new SqlValue.Raw(Category) { Column = "VARIANT" }, "=", new SqlValue.Box("CHAR", Lit("b"))));
        }

        /// <summary>
        /// A number Calcite wrote cast is read as the casts' terms (G8), whatever the reading it is compared with:
        /// what it denotes, and whether the reading takes it, are S's rules and rows, so the 2.5 a cast to <c>DECIMAL(19, 0)</c>
        /// truncates is read as written, and S's row for <c>RETURNING DOUBLE</c> takes no constant a cast moved (audit item 2).
        /// </summary>
        [Fact]
        public void ANumberCalciteWroteCastIsReadAsTheCasts()
        {
            var price = Call(SqlStdOperatorTable.GREATER_THAN, JsonValue("price", SqlTypeName.DOUBLE),
                _rex.makeAbstractCast(Sql(SqlTypeName.DOUBLE), _rex.makeExactLiteral(new java.math.BigDecimal("10.0"))));
            Load(price).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(Typed(P("price"), "DOUBLE"), ">", Cast("DOUBLE", Lit(10m))));

            var truncated = _rex.makeCast(Sql(SqlTypeName.DOUBLE), _rex.makeCast(_types.createSqlType(SqlTypeName.DECIMAL, 19, 0), _rex.makeExactLiteral(new java.math.BigDecimal("2.5"))));
            Load(Call(SqlStdOperatorTable.EQUALS, JsonValue("n", SqlTypeName.DOUBLE), truncated)).Conjuncts.Should().ContainSingle().Which.Should().Be(
                Cmp(Typed(N, "DOUBLE"), "=", Cast("DOUBLE", new SqlValue.DecimalCast(19, 0, Lit(2.5m)))), "the truncation is S's to read");
        }

        /// <summary>
        /// A <c>JSON_QUERY</c> with no clause is its own reading of the path (G8), tested for null as written:
        /// what it answers of each class is its row's (<c>Calcite.JsonQueryAnswersStructureOnly</c>), the structure test its
        /// template's. So is one <c>RETURNING ANY</c> or <c>VARIANT</c>, null over a scalar as text is, and never the value
        /// stored: read as it, a comparison of it was sent as the service's over a stored scalar, which Calcite keeps nowhere.
        /// </summary>
        [Fact]
        public void AJsonQueryIsItsOwnReading()
        {
            foreach (var type in new[] { SqlTypeName.VARCHAR, SqlTypeName.ANY, SqlTypeName.VARIANT })
            {
                var query = _rex.makeCall(_types.createTypeWithNullability(Sql(type), true), SqlStdOperatorTable.JSON_QUERY, Nodes(Doc, Str("$.label")));
                Load(Call(SqlStdOperatorTable.IS_NOT_NULL, query)).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.Not(new SqlPredicate.IsNull(new SqlValue.Query(Label))));
                Load(Call(SqlStdOperatorTable.IS_NULL, query)).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.IsNull(new SqlValue.Query(Label)));
            }
        }

        /// <summary>
        /// A comparison with SQL's null is read as written (G8): what it answers is the shared vocabulary's rule over the
        /// operator's row (<c>strictop</c>), not a refusal of the null literal.
        /// </summary>
        [Fact]
        public void AComparisonWithANullIsReadAsWritten()
        {
            var compared = Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), _rex.makeNullLiteral(Sql(SqlTypeName.VARCHAR)));
            Load(compared).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(Text(Label), "=", new SqlValue.Null("VARCHAR")));
        }

        /// <summary>
        /// A value cast to <c>VARIANT</c> is the box it is (G8), by the SQL type of what it holds, a reading, a
        /// literal or a parameter, compared and tested for null as written: what each comparison of it means is S's rules' over
        /// <c>Calcite.VariantEqualsOnlyItsOwnBox</c>' rows, which read no atom of its order.
        /// </summary>
        [Fact]
        public void AValueCastToAVariantIsTheBox()
        {
            var boxed = _rex.makeAbstractCast(Sql(SqlTypeName.VARIANT), JsonValue("label"));
            var (text, bikes) = (new SqlValue.Box("VARCHAR", Text(Label)), new SqlValue.Box("CHAR", Lit("bikes")));
            var equal = Call(SqlStdOperatorTable.EQUALS, boxed, _rex.makeAbstractCast(Sql(SqlTypeName.VARIANT), Str("bikes")));
            Load(equal).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(text, "=", bikes));
            Load(Call(SqlStdOperatorTable.IS_NULL, boxed)).Conjuncts.Should().ContainSingle().Which.Should().Be(IsNull(text));
            Load(Call(SqlStdOperatorTable.LESS_THAN, boxed, _rex.makeAbstractCast(Sql(SqlTypeName.VARIANT), Str("bikes"), false))).Conjuncts.Should().ContainSingle()
                .Which.Should().Be(Cmp(text, "<", bikes), "whether a VARIANT's order reads what it holds is the row's to say, and it says not");
            Load(Call(SqlStdOperatorTable.EQUALS, Variant, _rex.makeAbstractCast(Sql(SqlTypeName.VARIANT), _rex.makeLiteral(true), false))).Conjuncts.Should().ContainSingle()
                .Which.Should().Be(Cmp(new SqlValue.Raw(Category) { Column = "VARIANT" }, "=", new SqlValue.Box("BOOLEAN", Lit(true))));
            Load(Call(SqlStdOperatorTable.EQUALS, Variant, _rex.makeAbstractCast(Sql(SqlTypeName.VARIANT), _rex.makeDynamicParam(Sql(SqlTypeName.VARCHAR), 0), false))).Conjuncts
                .Should().ContainSingle().Which.Should().Be(Cmp(new SqlValue.Raw(Category) { Column = "VARIANT" }, "=", new SqlValue.Box("VARCHAR", new SqlValue.Parameter(0, "VARCHAR"))),
                    "a box is a comparand whatever it holds, what it equals the box rules' to say");
        }

        [Fact]
        public void ATruthReadingAsAWholeConditionIsItsEqualityWithTrue()
        {
            var flag = JsonValue("flag", SqlTypeName.BOOLEAN);
            Load(flag).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(Typed(P("flag"), "BOOLEAN"), "=", Lit(true)));
            Load(Call(SqlStdOperatorTable.NOT, flag)).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.Not(Cmp(Typed(P("flag"), "BOOLEAN"), "=", Lit(true))));
        }

        [Fact]
        public void TheTextCastToBooleanIsItsParse()
        {
            var flag = P("flag");
            var parsed = new SqlValue.Cast("BOOLEAN", Text(flag));
            var cast = _rex.makeAbstractCast(Sql(SqlTypeName.BOOLEAN), JsonValue("flag"));
            Load(cast).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(parsed, "=", Lit(true)));
            Load(Call(SqlStdOperatorTable.NOT, cast)).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.Not(Cmp(parsed, "=", Lit(true))));
            Load(Call(SqlStdOperatorTable.EQUALS, cast, _rex.makeLiteral(false))).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(parsed, "=", Lit(false)));
            Load(Call(SqlStdOperatorTable.IS_NULL, cast)).Conjuncts.Should().ContainSingle().Which.Should().Be(IsNull(parsed));
            Load(Call(SqlStdOperatorTable.IS_NOT_TRUE, cast)).Conjuncts.Should().ContainSingle()
                .Which.Should().Be(new SqlPredicate.Case(Cmp(parsed, "=", Lit(true)), new SqlPredicate.Constant(false), new SqlPredicate.Constant(true)));

            // A text field cast is the same parse; a raw value's cast is read as the conversion it is, which no row measures,
            // so the shared cast rule reads nothing of it (measuredcast, h15b).
            Load(_rex.makeAbstractCast(Sql(SqlTypeName.BOOLEAN), TextField, false)).Conjuncts.Should().ContainSingle().Which.Should().Be(Cmp(new SqlValue.Cast("BOOLEAN", LabelField), "=", Lit(true)));
            Load(_rex.makeAbstractCast(Sql(SqlTypeName.BOOLEAN), Variant, false)).Conjuncts.Should().ContainSingle()
                .Which.Should().Be(Cmp(new SqlValue.Cast("BOOLEAN", new SqlValue.Raw(Category) { Column = "VARIANT" }), "=", Lit(true)));
        }

        /// <summary>
        /// A schema's own <c>IS_DEFINED</c>, Calcite's wrapping of the declaration <see cref="CosmosSchemaFunctions"/> holds, is
        /// the operator's test, of the reading as it stands, which the body takes apart as the rows say (G8); a function
        /// merely named so, or a declaration of it this table does not hold, is no test, but a call S's rows key nothing of,
        /// so a place with no image (G6).
        /// </summary>
        [Fact]
        public void ASchemasOwnIsDefinedIsTheTest()
        {
            org.apache.calcite.sql.SqlOperator Wrapped(org.apache.calcite.schema.Function function) =>
                new org.apache.calcite.sql.validate.SqlUserDefinedFunction(new org.apache.calcite.sql.SqlIdentifier("IS_DEFINED", org.apache.calcite.sql.parser.SqlParserPos.ZERO),
                    org.apache.calcite.sql.SqlKind.OTHER_FUNCTION, ReturnTypes.BOOLEAN, null, null, function);

            var declared = CosmosSchemaFunctions.Instance.get("IS_DEFINED");
            declared.size().Should().Be(1);
            var schema = Call(Wrapped((org.apache.calcite.schema.Function)declared.iterator().next()), JsonValue("label"));
            Load(schema).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.IsDefined(Text(Label)));
            Load(Call(SqlStdOperatorTable.NOT, schema)).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.Not(new SqlPredicate.IsDefined(Text(Label))));

            var unheld = Call(Wrapped(new CosmosSchemaFunction(CosmosOperators.IsDefined, 1)), JsonValue("label"));
            Load(unheld).Conjuncts.Should().ContainSingle().Which.Should().NotBeOfType<SqlPredicate.IsDefined>("a declaration this table does not hold is no schema's own");
            var named = new org.apache.calcite.sql.SqlFunction("IS_DEFINED", org.apache.calcite.sql.SqlKind.OTHER_FUNCTION, ReturnTypes.BOOLEAN, null, OperandTypes.ANY,
                org.apache.calcite.sql.SqlFunctionCategory.USER_DEFINED_FUNCTION);
            Load(Call(named, JsonValue("label"))).Conjuncts.Should().ContainSingle().Which.Should().NotBeOfType<SqlPredicate.IsDefined>("a function merely named IS_DEFINED may mean anything");
            Load(Call(CosmosOperators.IsString, JsonValue("label"))).Conjuncts.Should().ContainSingle().Which.Should().BeOfType<SqlPredicate.TypeTest>();
        }

        /// <summary>
        /// A one-place test over a cast of the text to <c>VARCHAR</c> is asked over the cast written apart as its form, whose
        /// <c>testreads</c> row says the body raises (review 3), the schema's own <c>IS_DEFINED</c> and a type test alike; a
        /// comparison over the same cast reads it as the text it renders.
        /// </summary>
        [Fact]
        public void ATestOverACastOfTheTextIsAskedOverTheCastWrittenApart()
        {
            var cast = _rex.makeAbstractCast(Sql(SqlTypeName.VARCHAR), JsonValue("label"), false);
            var apart = new SqlValue.Text(Label) { Form = PredicateAtom.TextCastForm };
            Load(Call(CosmosOperators.IsDefined, cast)).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.IsDefined(apart));
            Load(Call(CosmosOperators.IsString, cast)).Conjuncts.Should().ContainSingle().Which.Should().Be(new SqlPredicate.TypeTest("IS_STRING", apart));
            Load(Call(SqlStdOperatorTable.EQUALS, cast, Str("x"))).Conjuncts.Should().ContainSingle().Which.Should().Be(Eq(Text(Label), "x"));
        }

        [Fact]
        public void ANumericCastIsACastOfTheReadingItConverts()
        {
            One(Call(SqlStdOperatorTable.GREATER_THAN, _rex.makeCast(Sql(SqlTypeName.INTEGER), JsonValue("n")), Num(500)))
                .Should().Be(Cmp(Cast("INTEGER", Text(N)), ">", Lit(500m)));
        }

        [Fact]
        public void AReturningIsATypedReading()
        {
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("n", SqlTypeName.INTEGER), Num(30))).Should().Be(Eq(Typed(N, "INTEGER"), 30m));
        }

        /// <summary>
        /// <c>RETURNING DECIMAL</c> addresses no path to the translator — <see cref="CosmosRexShapes.IsParsingJsonValue"/> —
        /// and is read as the accessor's own reading of the path it parses the rendering of, <c>typed:DECIMAL</c>, with the
        /// literal cast to its scale read as the casts' terms (G8), what each denotes the shared vocabulary's: one its whole
        /// digits do not fit denotes nothing.
        /// </summary>
        [Fact]
        public void ADecimalReturningIsTheParseOfTheText()
        {
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("n", SqlTypeName.DECIMAL), Num(2))).Should().Be(Eq(Typed(N, "DECIMAL"), 2m));

            var truncated = _rex.makeCast(_types.createSqlType(SqlTypeName.DECIMAL, 19, 0), _rex.makeExactLiteral(new java.math.BigDecimal("2.5")));
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("n", SqlTypeName.DECIMAL), truncated)).Should().Be(Cmp(Typed(N, "DECIMAL"), "=", new SqlValue.DecimalCast(19, 0, Lit(2.5m))));

            var overflowing = _rex.makeCast(_types.createSqlType(SqlTypeName.DECIMAL, 19, 18), Num(50));
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("n", SqlTypeName.DECIMAL), overflowing)).Should().Be(Cmp(Typed(N, "DECIMAL"), "=", new SqlValue.DecimalCast(19, 18, Lit(50m))),
                "fifty has two whole digits and DECIMAL(19, 18) one: the cast raises, which the vocabulary reads as no constant");
        }

        /// <summary>
        /// A number compared with a cast to a number is read as the casts' terms (G8) — to <c>DOUBLE</c> and to
        /// <c>DECIMAL</c> — over the value the translator sends: past 2^53, the whole number it is. What a cast that drops
        /// scale denotes, and which readings take it, are the shared vocabulary's rules and rows (<c>denotes</c>,
        /// <c>takesconstant</c>), never the loader's.
        /// </summary>
        [Fact]
        public void ANumberComparedWithACastIsReadAsTheWindowReadsIt()
        {
            var widened = _rex.makeCast(Sql(SqlTypeName.DOUBLE), _rex.makeExactLiteral(new java.math.BigDecimal("30.5")));
            One(Call(SqlStdOperatorTable.LESS_THAN_OR_EQUAL, _rex.makeCast(Sql(SqlTypeName.DOUBLE), JsonValue("n")), widened))
                .Should().Be(Cmp(Cast("DOUBLE", Text(N)), "<=", Cast("DOUBLE", Lit(30.5m))));

            var big = _rex.makeExactLiteral(new java.math.BigDecimal("1152921504606846977"));
            One(Call(SqlStdOperatorTable.EQUALS, _rex.makeCast(Sql(SqlTypeName.BIGINT), JsonValue("n")), big))
                .Should().Be(Cmp(Cast("BIGINT", Text(N)), "=", Lit(1152921504606846977m)));

            var truncated = _rex.makeCast(_types.createSqlType(SqlTypeName.DECIMAL, 19, 0), _rex.makeExactLiteral(new java.math.BigDecimal("2.5")));
            One(Call(SqlStdOperatorTable.EQUALS, _rex.makeCast(Sql(SqlTypeName.INTEGER), JsonValue("n")), truncated)).Should().Be(
                Cmp(Cast("INTEGER", Text(N)), "=", new SqlValue.DecimalCast(19, 0, Lit(2.5m))), "what the truncation denotes is the vocabulary's to read");
        }

        [Fact]
        public void APromotedColumnIsTheRawValueAndItsLiteralTheBoxedOne()
        {
            var boxed = _rex.makeCast(_types.createTypeWithNullability(Sql(SqlTypeName.VARIANT), true), Str("bikes"));

            One(Call(SqlStdOperatorTable.EQUALS, Variant, boxed)).Should().Be(Cmp(new SqlValue.Raw(Category) { Column = "VARIANT" }, "=", new SqlValue.Box("CHAR", Lit("bikes"))));
        }

        /// <summary>
        /// The adapter's raw accessor is the raw value at its path. A statement's <c>RETURNING ANY</c>, Calcite's operator typed
        /// alike, whatever its nullability, is the scalar Calcite reads there, null over an array or an object, which the raw
        /// value is not: it is read as the reading of its own that no row reads, <c>typed(p, ANY)</c>.
        /// </summary>
        [Fact]
        public void TheRawAccessorIsTheRawValueAndAnAnyReturningIsNot()
        {
            var raw = _rex.makeCall(Sql(SqlTypeName.ANY), CosmosOperators.RawAccessor, Nodes(Doc, Str("$.label")));

            One(Call(SqlStdOperatorTable.EQUALS, raw, Str("x"))).Should().Be(Eq(Raw(Label), "x"));

            foreach (var type in new[] { Sql(SqlTypeName.ANY), _types.createTypeWithNullability(Sql(SqlTypeName.ANY), true) })
            {
                var any = _rex.makeCall(type, SqlStdOperatorTable.JSON_VALUE, Nodes(Doc, Str("$.label")));
                One(Call(SqlStdOperatorTable.EQUALS, any, Num(1))).Should().Be(Eq(Typed(Label, "ANY"), 1m));
                One(Call(SqlStdOperatorTable.IS_NULL, any)).Should().Be(IsNull(Typed(Label, "ANY")));
            }
        }

        /// <summary>
        /// A <c>JSON_QUERY</c> typed <c>VARIANT</c> holds the structure in no box, and an item of it the member so held, which
        /// every cast raises over: so neither is a stored value a conversion reads, and a cast of either is an opaque term,
        /// where under <c>ANY</c> an item is the member stored and its cast to text a reading of it. While the type was taken
        /// for the stored member, a cast to text of an item at <c>id</c> compared was read as the stored id.
        /// </summary>
        [Fact]
        public void ACastOverAJsonQueryTypedVariantIsOpaque()
        {
            RexNode Query(SqlTypeName type, string path) => _rex.makeCall(_types.createTypeWithNullability(Sql(type), true), SqlStdOperatorTable.JSON_QUERY, Nodes(Doc, Str(path)));
            RexNode Item(RexNode container, string name) => _rex.makeCall(SqlStdOperatorTable.ITEM, container, Str(name));
            RexNode As(SqlTypeName type, RexNode value) => _rex.makeCast(_types.createTypeWithNullability(Sql(type), true), value);

            var item = Item(Query(SqlTypeName.VARIANT, "$"), "label");
            One(Call(SqlStdOperatorTable.EQUALS, As(SqlTypeName.VARCHAR, item), Str("x"))).Should().BeOfType<SqlPredicate.Opaque>();
            One(Call(SqlStdOperatorTable.EQUALS, As(SqlTypeName.INTEGER, item), Num(5))).Should().BeOfType<SqlPredicate.Opaque>();
            One(Call(SqlStdOperatorTable.IS_NOT_NULL, As(SqlTypeName.VARCHAR, Query(SqlTypeName.VARIANT, "$.label")))).Should().BeOfType<SqlPredicate.Opaque>();

            One(Call(SqlStdOperatorTable.EQUALS, As(SqlTypeName.VARCHAR, Item(Query(SqlTypeName.ANY, "$"), "label")), Str("x"))).Should().NotBeOfType<SqlPredicate.Opaque>(
                "under ANY the item is the member stored, which its cast to text reads");
        }

        /// <summary>
        /// <c>RETURNING VARIANT</c> is a <c>RETURNING</c> of its own type, not the raw value: it holds what it reads in no box
        /// (<c>Calcite.VariantEqualsOnlyItsOwnBox</c>), so beside a boxed literal it is no comparison the box rules read, an
        /// element's as a path's.
        /// </summary>
        [Fact]
        public void AReturningVariantIsATypedReadingAndNoRawValue()
        {
            var boxed = _rex.makeCast(_types.createTypeWithNullability(Sql(SqlTypeName.VARIANT), true), Str("bikes"));
            foreach (var (path, read) in new[] { ("$.label", Label), ("$.tags[0]", P("tags").Element(0)) })
            {
                var returned = _rex.makeCall(_types.createTypeWithNullability(Sql(SqlTypeName.VARIANT), true), SqlStdOperatorTable.JSON_VALUE, Nodes(Doc, Str(path)));
                One(Call(SqlStdOperatorTable.EQUALS, returned, boxed)).Should().Be(Cmp(Typed(read, "VARIANT"), "=", new SqlValue.Box("CHAR", Lit("bikes"))), path);
            }
        }

        /// <summary>
        /// Every type <c>JSON_VALUE</c> may be typed, Calcite's or the adapter's raw accessor, whose accessor the
        /// loader reads as the text, a <c>RETURNING</c> or the raw value is one the in-process measurement of an index
        /// asks so, and every one it asks the loader reads so: the cell names the text, every <c>RETURNING</c> and the
        /// raw value under one name each, so a type read and not measured would be named unmeasured.
        /// </summary>
        [Fact]
        public void EachAccessorTheLoaderReadsIsOneAnIndexIsMeasuredUnder()
        {
            var (texts, returnings, raws) = (new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
            foreach (var type in SqlTypeName.values())
            {
                org.apache.calcite.rel.type.RelDataType typed;
                try
                {
                    typed = _types.createTypeWithNullability(Sql(type), true);
                }
                catch (System.Exception)
                {
                    continue;
                }

                var accessors = new[] { SqlStdOperatorTable.JSON_VALUE, CosmosOperators.RawAccessor }.Select(op => _rex.makeCall(typed, op, Nodes(Doc, Str("$.tags[0]"))));
                foreach (var read in accessors.SelectMany(accessor => Load(Call(SqlStdOperatorTable.IS_NULL, accessor)).Conjuncts.OfType<SqlPredicate.IsNull>().Select(n => n.Value)))
                {
                    if (read is SqlValue.Text)
                        texts.Add(type.getName());
                    else if (read is SqlValue.Typed returning)
                        returnings.Add(returning.Type);
                    else if (read is SqlValue.Raw { Form: null, Column: null })
                        raws.Add(type.getName());
                }
            }

            texts.Should().BeEquivalentTo(Measurements.CalciteItemMeasurementTests.Characters.Select(c => c.Type.getName()).Distinct());
            returnings.Should().BeEquivalentTo(Measurements.CalciteItemMeasurementTests.Returnings);
            raws.Should().BeEquivalentTo(Measurements.CalciteItemMeasurementTests.Raws.Select(t => t.getName()), "the types the measurement executes as the raw value");
        }

        [Fact]
        public void AFieldReadAsTextIsTheRendering()
        {
            One(Call(SqlStdOperatorTable.EQUALS, TextField, Str("x"))).Should().Be(Eq(LabelField, "x"));
        }

        /// <summary>
        /// A field read back as the JSON the service sent is its text, a reading of its own whatever it is compared with:
        /// the document column, the document itself its path, and a field bound to a property so read. Where it was read as
        /// nothing, each comparison was opaque, and the older writer sent the document object.
        /// </summary>
        [Fact]
        public void AFieldReadBackAsJsonIsItsText()
        {
            var json = new CosmosPredicateLoader.Loading([CosmosPath.Root("c"), CosmosPath.Root("c").Property("loc"), CosmosPath.Root("c").Property("s")],
                [CosmosReading.Json, CosmosReading.Json, CosmosReading.Typed], "c");
            var (document, loc, s) = (_rex.makeInputRef(Sql(SqlTypeName.VARCHAR), 0), _rex.makeInputRef(Sql(SqlTypeName.VARCHAR), 1), _rex.makeInputRef(Sql(SqlTypeName.VARCHAR), 2));
            SqlPredicate Read(RexNode node) => json.Statement(CosmosFilterStatement.ConjunctsOf(node)).Conjuncts.Should().ContainSingle().Subject;

            var text = new SqlValue.Json(JsonDocumentPath.Root);
            Read(Call(SqlStdOperatorTable.GREATER_THAN, document, _rex.makeDynamicParam(Sql(SqlTypeName.VARCHAR), 0))).Should().Be(Cmp(text, ">", Param(0)));
            Read(Call(SqlStdOperatorTable.EQUALS, document, Str("x"))).Should().Be(Eq(text, "x"));
            Read(Call(SqlStdOperatorTable.LESS_THAN, document, s)).Should().Be(Cmp(text, "<", new SqlValue.Raw(P("s")) { Column = "VARCHAR" }));
            Read(Call(SqlStdOperatorTable.LIKE, document, Str("{%"))).Should().Be(new SqlPredicate.Affix(PredicateAtom.LikeTest, text, "{%"));
            Read(Call(SqlStdOperatorTable.EQUALS, loc, Str("x"))).Should().Be(Eq(new SqlValue.Json(P("loc")), "x"));
        }

        /// <summary>
        /// A field read as text or as a scalar type, an item chain and a cast to <c>ANY</c> are each written apart as its
        /// form (h15b), which a test's body cannot take apart; the accessor re-typed <c>ANY</c> is the raw value itself, and a
        /// path holding an element is read as any other, the element reading being the shared vocabulary's.
        /// </summary>
        [Fact]
        public void EachReadingAFieldAnItemOrACastHoldsIsWrittenApart()
        {
            var ts = new CosmosPredicateLoader.Loading([CosmosPath.Root("c"), CosmosPath.Root("c").Property("_ts")], [CosmosReading.Typed, CosmosReading.Typed], "c");
            ts.Statement(CosmosFilterStatement.ConjunctsOf(Call(SqlStdOperatorTable.EQUALS, _rex.makeInputRef(Sql(SqlTypeName.BIGINT), 1), Num(3)))).Conjuncts.Should().ContainSingle()
                .Which.Should().Be(Eq(new SqlValue.Typed(P("_ts"), "BIGINT") { Form = PredicateAtom.FieldForm }, 3L));

            var raw = _rex.makeCall(Sql(SqlTypeName.ANY), CosmosOperators.RawAccessor, Nodes(Doc, Str("$.label")));
            One(Call(CosmosOperators.IsString, _rex.makeAbstractCast(Sql(SqlTypeName.ANY), JsonValue("label"), false))).Should()
                .Be(new SqlPredicate.TypeTest("IS_STRING", new SqlValue.Raw(Label) { Form = PredicateAtom.AnyCastForm }));
            One(Call(CosmosOperators.IsString, raw)).Should().Be(new SqlPredicate.TypeTest("IS_STRING", Raw(Label)));

            var tags = _rex.makeCall(Sql(SqlTypeName.ANY), CosmosOperators.RawAccessor, Nodes(Doc, Str("$.tags")));
            var item = _rex.makeCall(SqlStdOperatorTable.ITEM, tags, _rex.makeExactLiteral(java.math.BigDecimal.ONE));
            One(Call(CosmosOperators.IsString, item)).Should().Be(new SqlPredicate.TypeTest("IS_STRING", new SqlValue.Raw(P("tags").Element(0)) { Form = PredicateAtom.ItemForm }),
                "ITEM counts from one");
            One(Call(SqlStdOperatorTable.EQUALS, _rex.makeCall(Sql(SqlTypeName.ANY), CosmosOperators.RawAccessor, Nodes(Doc, Str("$.tags[0]"))), Str("x")))
                .Should().Be(Eq(Raw(P("tags").Element(0)), "x"));
        }

        [Fact]
        public void AParameterHasATypeAndNoValue()
        {
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), _rex.makeDynamicParam(Sql(SqlTypeName.VARCHAR), 0)))
                .Should().Be(Cmp(Text(Label), "=", Param(0, "VARCHAR")));
        }

        /// <summary>
        /// A <c>CAST</c>, <c>SAFE_CAST</c> or <c>TRY_CAST</c> between two precisions of one temporal type over a parameter, nested
        /// or not, is the parameter, which types and kinds of cast its row says (<c>Calcite.APrecisionCastKeepsATemporalParameter</c>,
        /// 3B): so a calendar date read through a cast and compared with one is the comparison with the parameter it denotes,
        /// either way round. A cast of a parameter to another type, a text's and a <c>UUID</c>'s among them, a cast between a <c>DATE</c> and a
        /// <c>TIMESTAMP</c>, and a <c>SAFE_CAST</c> of the stored date read as before.
        /// </summary>
        [Fact]
        public void ACastBetweenTwoPrecisionsOfOneTemporalTypeOverAParameterIsTheParameter()
        {
            var d = P("d");
            var (dateType, stampType) = (Sql(SqlTypeName.DATE), _types.createSqlType(SqlTypeName.TIMESTAMP, 3));
            var (date, stamp) = (_rex.makeCast(dateType, JsonValue("d")), _rex.makeCast(stampType, JsonValue("d")));
            var (onDate, onStamp) = (_rex.makeDynamicParam(dateType, 0), _rex.makeDynamicParam(_types.createSqlType(SqlTypeName.TIMESTAMP, 0), 0));
            RexNode Converted(org.apache.calcite.sql.SqlOperator cast, org.apache.calcite.rel.type.RelDataType type, RexNode operand) =>
                ReferenceEquals(cast, SqlStdOperatorTable.CAST) ? _rex.makeCast(type, operand) : _rex.makeCall(type, cast, Nodes(operand));

            One(Call(SqlStdOperatorTable.EQUALS, date, onDate)).Should().Be(Cmp(Cast("DATE", Text(d)), "=", Param(0, "DATE")));
            foreach (var cast in new org.apache.calcite.sql.SqlOperator[] { SqlStdOperatorTable.CAST, SqlLibraryOperators.SAFE_CAST, SqlLibraryOperators.TRY_CAST })
            {
                foreach (var parameter in new[] { Converted(cast, dateType, onDate), Converted(cast, dateType, Converted(cast, dateType, onDate)) })
                {
                    One(Call(SqlStdOperatorTable.EQUALS, date, parameter)).Should().Be(Cmp(Cast("DATE", Text(d)), "=", Param(0, "DATE")), parameter.ToString());
                    One(Call(SqlStdOperatorTable.LESS_THAN, parameter, date)).Should().Be(Cmp(Cast("DATE", Text(d)), ">", Param(0, "DATE")), "mirrored: " + parameter);
                }

                foreach (var parameter in new[] { Converted(cast, stampType, onStamp), Converted(cast, stampType, Converted(cast, _types.createSqlType(SqlTypeName.TIMESTAMP, 6), onStamp)) })
                    One(Call(SqlStdOperatorTable.GREATER_THAN_OR_EQUAL, stamp, parameter)).Should().Be(Cmp(Cast("TIMESTAMP", Text(d)), ">=", Param(0, "TIMESTAMP")), parameter.ToString());
            }

            var text = _rex.makeDynamicParam(Sql(SqlTypeName.VARCHAR), 0);
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("d"), _rex.makeCast(_types.createSqlType(SqlTypeName.VARCHAR, 3), text))).Should().BeOfType<SqlPredicate.Opaque>("a cast to text is no precision of a temporal type");
            One(Call(SqlStdOperatorTable.EQUALS, stamp, _rex.makeCast(stampType, onDate))).Should().BeOfType<SqlPredicate.Opaque>("a DATE cast to a TIMESTAMP is another type");
            One(Call(SqlStdOperatorTable.EQUALS, _rex.makeCall(dateType, SqlLibraryOperators.SAFE_CAST, Nodes(JsonValue("d"))), onDate)).Should().BeOfType<SqlPredicate.Opaque>("the stored date's SAFE_CAST reads as before");
            var uuidType = Sql(SqlTypeName.UUID);
            var (uuid, onUuid) = (_rex.makeCast(uuidType, JsonValue("d")), _rex.makeDynamicParam(uuidType, 0));
            One(Call(SqlStdOperatorTable.EQUALS, uuid, onUuid)).Should().Be(Cmp(Cast("UUID", Text(d)), "=", Param(0, "UUID")), "a UUID cast compared with a bare parameter reads as before");
            foreach (var cast in new org.apache.calcite.sql.SqlOperator[] { SqlStdOperatorTable.CAST, SqlLibraryOperators.SAFE_CAST, SqlLibraryOperators.TRY_CAST })
                One(Call(SqlStdOperatorTable.EQUALS, uuid, ReferenceEquals(cast, SqlStdOperatorTable.CAST) ? _rex.makeAbstractCast(uuidType, onUuid) : Converted(cast, uuidType, onUuid)))
                    .Should().BeOfType<SqlPredicate.Opaque>($"a {cast.getName()} of a UUID parameter is no precision of a temporal type, and reads as before");
            CosmosAxiomRows.ReadKeptCasts(CosmosAxioms.All).Should().BeEquivalentTo([("DATE", "CAST"), ("DATE", "SAFE_CAST"), ("TIMESTAMP", "CAST"), ("TIMESTAMP", "SAFE_CAST")]);
        }

        [Fact]
        public void WhatIsNotReadIsOpaqueAndNumberedByWhatItIs()
        {
            var like = Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a%"), Str("!"));
            var other = Call(SqlStdOperatorTable.LIKE, JsonValue("kind"), Str("b%"), Str("!"));
            var statement = Load(_rex.makeCall(SqlStdOperatorTable.AND, like, Call(SqlStdOperatorTable.OR, other, like)));

            statement.Conjuncts.Should().Equal(Opaque(0), Or(Opaque(1), Opaque(0)));
        }

        /// <summary>
        /// Two predicates that print alike and are not alike are two terms: the text accessor and <c>RETURNING DECIMAL</c>
        /// both print <c>JSON_VALUE($0, '$.a')</c>, and a predicate of either is a different predicate, the one of renderings
        /// and the other of the numbers they parse as: since h11 a comparison of two of either a comparison of two readings,
        /// of its own, and an opaque one over either a term of its own.
        /// </summary>
        [Fact]
        public void WhatIsNotReadIsNumberedByItsTypeAsWellAsItsSpelling()
        {
            var texts = Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), JsonValue("n"));
            var numbers = Call(SqlStdOperatorTable.EQUALS, JsonValue("label", SqlTypeName.DECIMAL), JsonValue("n", SqlTypeName.DECIMAL));
            texts.toString().Should().Be(numbers.toString(), "Calcite's digest prints no call's type");

            var (label, n) = (JsonDocumentPath.Root.Property("label"), JsonDocumentPath.Root.Property("n"));
            var pairs = Load(_rex.makeCall(SqlStdOperatorTable.AND, numbers, Call(SqlStdOperatorTable.NOT, texts)));
            pairs.Conjuncts.Should().Equal(
                new SqlPredicate.Compare(SqlPredicate.Compare.Equal, new SqlValue.Typed(label, "DECIMAL"), new SqlValue.Typed(n, "DECIMAL")),
                new SqlPredicate.Not(new SqlPredicate.Compare(SqlPredicate.Compare.Equal, new SqlValue.Text(label), new SqlValue.Text(n))));
            Oracle(Theory()).Admit(pairs).IsContradictory(OracleLicence.Kept).Should().BeFalse(
                "a stored \" 2 \" and a stored 2 are one number and two texts");

            RexNode Escaped(RexNode subject) => Call(SqlStdOperatorTable.LIKE, _rex.makeAbstractCast(Sql(SqlTypeName.VARCHAR), subject, false), Str("2%"), Str("!"));
            var (textLike, numberLike) = (Escaped(JsonValue("label")), Escaped(JsonValue("label", SqlTypeName.DECIMAL)));
            textLike.toString().Should().Be(numberLike.toString(), "Calcite's digest prints no call's type");
            var statement = Load(_rex.makeCall(SqlStdOperatorTable.AND, numberLike, Call(SqlStdOperatorTable.NOT, textLike)));
            statement.Conjuncts.Should().Equal(Opaque(0), new SqlPredicate.Not(Opaque(1)));
            Oracle(Theory()).Admit(statement).IsContradictory(OracleLicence.Kept).Should().BeFalse();

            // And two nodes that are one predicate are one term, however they were built: a weakening spelled as a
            // conjunct beneath is that conjunct.
            var again = Load(_rex.makeCall(SqlStdOperatorTable.AND,
                Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a%"), Str("!")), Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a%"), Str("!"))));
            again.Conjuncts.Should().Equal(Opaque(0), Opaque(0));
        }

        /// <summary>
        /// An opaque conjunct is read as a value beside its term (spec g04): its top call with every operand the loader
        /// reads, at every depth; a predicate compared with a boolean that is no literal as that comparison, whose
        /// strictness is the rows'; and an operand that is no value left out. Neither the conjuncts nor the digest move.
        /// Each is over <c>SOUNDEX</c>, which the service cannot spell: a call it spells is a computed place (h10), and
        /// compared, no opaque term.
        /// </summary>
        [Fact]
        public void AnOpaqueConjunctIsReadAsAValueBesideItsTerm()
        {
            var soundex = Call(SqlStdOperatorTable.EQUALS, Call(SqlLibraryOperators.SOUNDEX, JsonValue("label")), Str("X"));
            var compared = Call(SqlStdOperatorTable.NOT_EQUALS, soundex, JsonValue("flag", SqlTypeName.BOOLEAN));
            var unread = Call(SqlStdOperatorTable.EQUALS, Call(SqlLibraryOperators.SOUNDEX, JsonValue("label")), _rex.makeNullLiteral(Sql(SqlTypeName.VARCHAR)));
            var statement = Load(_rex.makeCall(SqlStdOperatorTable.AND, soundex, compared, unread));

            statement.Conjuncts.Should().Equal(Opaque(0), Opaque(1), Opaque(2));
            Load(Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.UPPER, JsonValue("label")), Str("X"))).Conjuncts.Should().ContainSingle().Which.Should().BeOfType<SqlPredicate.Compare>();
            var read = new SqlValue.Call("=", [new SqlValue.Call(CosmosOperatorKey.Of(SqlLibraryOperators.SOUNDEX), [Text(Label)]), Lit("X")]);
            Enumerable.Range(0, 3).Select(i => statement.Opaques[i]).Should().Equal(read, new SqlValue.Call("<>", [read, Typed(P("flag"), "BOOLEAN")]),
                new SqlValue.Call("=", [new SqlValue.Call(CosmosOperatorKey.Of(SqlLibraryOperators.SOUNDEX), [Text(Label)])]));
            statement.Digest.Should().Be(new PredicateStatement(statement.Conjuncts).Digest);
        }

        /// <summary>
        /// A predicate over another relation, a conjunct a filter beneath a projection applies, is read through a reader of
        /// that relation in the numbering of the loading that asks (<see cref="CosmosPredicateLoader.Loading.Through"/>): a
        /// path it reads is the term the loading reads, and what it cannot read is numbered beside the relation that read
        /// it, so one node over two relations is two terms even where their bindings are equal as lists, and over one
        /// relation one. The reader is never the loading itself, and each statement reads its opaque terms through the
        /// reader that numbered them, the loading's own as before.
        /// </summary>
        [Fact]
        public void ThroughAReaderOfAnotherRelationReadsAPathAsOneTermAndWhatIsOpaqueApart()
        {
            var loading = new CosmosPredicateLoader.Loading(_fields, _readings, "c");
            var soundex = Call(SqlStdOperatorTable.EQUALS, Call(SqlLibraryOperators.SOUNDEX, JsonValue("label")), Str("X"));
            var statement = loading.Statement(CosmosFilterStatement.ConjunctsOf(soundex));
            statement.Conjuncts.Should().Equal(Opaque(0));

            // Two relations of the document alone, whose bindings are equal as lists and which are not one relation.
            var (scan, view) = (new object(), new object());
            IReadOnlyList<CosmosPath?> document = [CosmosPath.Root("c")];
            IReadOnlyList<CosmosReading> typed = [CosmosReading.Typed];
            var overScan = loading.Through(scan, document, typed);
            var overView = loading.Through(view, document, typed);
            overView.Should().NotBeSameAs(overScan, "two relations whose bindings are equal as lists are two relations");
            loading.Through(scan, document, typed).Should().BeSameAs(overScan, "one relation has one reader");

            // A path is one term through any reader.
            var label = Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), Str("x"));
            overScan.Read(label).Should().Be(Eq(Text(Label), "x"));
            overScan.Read(label).Should().Be(loading.Read(label));

            // What is opaque is numbered beside the relation that read it: over two relations two terms, over one one.
            var like = Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a%"), Str("!"));
            loading.Read(like).Should().Be(Opaque(1));
            overScan.Read(like).Should().Be(Opaque(2), "over another relation the node is another term");
            overView.Read(like).Should().Be(Opaque(3), "over a third relation, its binding equal to the second's, a third");
            overScan.Read(like).Should().Be(Opaque(2), "read again over one relation, the node is one term");
            loading.Read(like).Should().Be(Opaque(1));

            // Never the loading itself, even for a binding equal to its own.
            var alike = loading.Through(new object(), _fields, _readings);
            alike.Should().NotBeSameAs(loading);
            alike.Read(like).Should().Be(Opaque(4));

            // Each statement reads its opaque terms through the reader that numbered them.
            var read = new SqlValue.Call("=", [new SqlValue.Call(CosmosOperatorKey.Of(SqlLibraryOperators.SOUNDEX), [Text(Label)]), Lit("X")]);
            statement.Opaques.Keys.Should().Equal(0L);
            statement.Opaques[0].Should().Be(read);
            var scanned = overScan.Statement(CosmosFilterStatement.ConjunctsOf(soundex));
            scanned.Conjuncts.Should().Equal(Opaque(5));
            scanned.Opaques.Keys.Should().Equal(5L);
            scanned.Opaques[5].Should().Be(read);
        }

        /// <summary>
        /// The shapes the facts graph reads from h07: a boolean literal, the truth tests, <c>COALESCE(p, FALSE)</c>, the null
        /// test of a predicate and a boolean <c>CASE</c> as cases of what they define (<c>Calcite.TruthTestsAreCases</c>,
        /// <c>Calcite.CoalesceIsACase</c>), <c>LIKE</c> of text against a literal pattern, the type tests of the reading as it stands,
        /// a reading of an element, and a value <c>CASE</c> with its conditions.
        /// </summary>
        [Fact]
        public void EachNewShapeIsRead()
        {
            var x = Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), Str("x"));
            var y = Call(SqlStdOperatorTable.EQUALS, JsonValue("kind"), Str("y"));
            var (px, py) = (Eq(Text(Label), "x"), Eq(Text(Kind), "y"));
            SqlPredicate T = new SqlPredicate.Constant(true), F = new SqlPredicate.Constant(false);

            One(_rex.makeLiteral(true)).Should().Be(T);
            One(Call(SqlStdOperatorTable.IS_TRUE, x)).Should().Be(new SqlPredicate.Case(px, T, F));
            One(Call(SqlStdOperatorTable.IS_NOT_TRUE, x)).Should().Be(new SqlPredicate.Case(px, F, T));
            One(Call(SqlStdOperatorTable.IS_FALSE, x)).Should().Be(new SqlPredicate.Case(Not(px), T, F));
            One(Call(SqlStdOperatorTable.IS_NOT_FALSE, x)).Should().Be(new SqlPredicate.Case(Not(px), F, T));
            One(Call(SqlStdOperatorTable.EQUALS, x, _rex.makeLiteral(true))).Should().Be(px);
            One(Call(SqlStdOperatorTable.NOT_EQUALS, x, _rex.makeLiteral(false))).Should().Be(px);
            One(Call(SqlStdOperatorTable.EQUALS, x, _rex.makeLiteral(false))).Should().Be(Not(px));
            One(Call(SqlStdOperatorTable.COALESCE, x, _rex.makeLiteral(false))).Should().Be(new SqlPredicate.Case(px, T, F));
            One(Call(SqlStdOperatorTable.IS_NULL, x)).Should().Be(new SqlPredicate.Case(px, F, new SqlPredicate.Case(Not(px), F, T)));
            One(Call(SqlStdOperatorTable.IS_NOT_NULL, x)).Should().Be(new SqlPredicate.Case(px, T, new SqlPredicate.Case(Not(px), T, F)));
            One(Call(SqlStdOperatorTable.CASE, x, y, _rex.makeLiteral(false))).Should().Be(new SqlPredicate.Case(px, py, F));

            One(Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a%"))).Should().Be(new SqlPredicate.Affix(PredicateAtom.LikeTest, Text(Label), "a%"));
            One(Call(SqlStdOperatorTable.NOT_LIKE, JsonValue("label"), Str("a%"))).Should().Be(Not(new SqlPredicate.Affix(PredicateAtom.LikeTest, Text(Label), "a%")));
            One(Call(CosmosOperators.IsString, JsonValue("label"))).Should().Be(new SqlPredicate.TypeTest("IS_STRING", Text(Label)));
            One(Call(CosmosOperators.IsArray, Variant)).Should().Be(new SqlPredicate.TypeTest("IS_ARRAY", new SqlValue.Raw(Category) { Column = "VARIANT" }));
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("tags[0]"), Str("x"))).Should().Be(Eq(Text(P("tags").Element(0)), "x"));

            var chosen = Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.CASE, x, JsonValue("label"), JsonValue("kind")), Str("z"));
            var statement = Load(chosen);
            statement.Conjuncts.Should().Equal(Opaque(0));
            statement.Opaques[0].Should().Be(new SqlValue.Call("=", [new SqlValue.Case([px], [Text(Label), Text(Kind)]), Lit("z")]));
        }

        /// <summary>
        /// <c>LIKE</c> is read as two operands over a place against a literal pattern: an <c>ESCAPE</c> and a computed
        /// pattern stay opaque. A bracket is a unit of the pattern like any, which each side's rows read (G8), a subject a
        /// call the service spells a computed place's (h10), and a type test is of the reading as it stands, over a call too.
        /// </summary>
        [Fact]
        public void EachRefusedLikeStaysOpaque()
        {
            Load(Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a[b]%"))).Conjuncts.Should().ContainSingle()
                .Which.Should().Be(new SqlPredicate.Affix(PredicateAtom.LikeTest, Text(Label), "a[b]%"));
            Load(Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a%"), Str("!"))).Conjuncts.Should().ContainSingle().Which.Should().BeOfType<SqlPredicate.Opaque>();
            Load(Call(CosmosOperators.IsString, JsonValue("label"))).Conjuncts.Should().ContainSingle().Which.Should().BeOfType<SqlPredicate.TypeTest>().Which.Value.Should().Be(Text(Label));
            Load(Call(CosmosOperators.IsString, Variant)).Conjuncts.Should().ContainSingle().Which.Should().BeOfType<SqlPredicate.TypeTest>()
                .Which.Value.Should().Be(new SqlValue.Raw(Category) { Column = "VARIANT" });

            One(Call(SqlStdOperatorTable.LIKE, JsonValue("label"), Str("a%"), Str("!"))).Should().Be(Opaque(0));
            One(Call(SqlStdOperatorTable.LIKE, JsonValue("label"), JsonValue("kind"))).Should().Be(Opaque(0));
            One(Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, JsonValue("label")), Str("A%"))).Should().BeOfType<SqlPredicate.Affix>()
                .Which.Value.Should().BeOfType<SqlValue.Call>().Which.Spelled.Should().Be("UPPER(" + SqlValue.Spell(Label) + ")");
            One(Call(CosmosOperators.IsString, Call(SqlStdOperatorTable.UPPER, JsonValue("label")))).Should().BeOfType<SqlPredicate.TypeTest>()
                .Which.Value.Should().BeOfType<SqlValue.Call>();
        }

        /// <summary>
        /// The recall cases P8 and P18 of spec §3.1, opaque before h07: the null test of a comparison and <c>NOT COALESCE</c>
        /// of one are read with nothing opaque in them.
        /// </summary>
        [Fact]
        public void RecallP8AndP18AreRead()
        {
            var compared = Call(SqlStdOperatorTable.NOT_EQUALS, JsonValue("category"), Str("bikes"));
            var p8 = One(Call(SqlStdOperatorTable.IS_NULL, compared));
            var p18 = One(Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.COALESCE, compared, _rex.makeLiteral(false))));

            p8.Subterms.Should().NotContain(t => t is SqlPredicate.Opaque);
            p18.Subterms.Should().NotContain(t => t is SqlPredicate.Opaque);
            p18.Should().Be(Not(new SqlPredicate.Case(Cmp(Text(Category), "<>", Lit("bikes")), new SqlPredicate.Constant(true), new SqlPredicate.Constant(false))));
        }

        [Fact]
        public void ADisjunctionOverTwoPathsIsNoMembership()
        {
            One(Call(SqlStdOperatorTable.OR, Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), Str("x")), Call(SqlStdOperatorTable.EQUALS, JsonValue("kind"), Str("y"))))
                .Should().Be(Or(Eq(Text(Label), "x"), Eq(Text(Kind), "y")));
        }

        /// <summary>
        /// A number literal is read as the value Calcite evaluates it as, exactly, or its conjunct is opaque: against a typed
        /// reading and boxed for a <c>VARIANT</c> alike. An approximate one is its double's own value, never the fifteen digits
        /// .NET's cast keeps, which read 1.0000000000000002 as 1 and so let S prove <c>c.category != 1</c> of a row Calcite drops;
        /// one past a decimal keeps its approximate spelling, as before.
        /// </summary>
        [Theory]
        [InlineData("DOUBLE", "1.0000000000000002", "opaque")]
        [InlineData("DOUBLE", "9007199254740993", "exact")]
        [InlineData("DOUBLE", "1234567890123456789", "exact")]
        [InlineData("DOUBLE", "1.5", "exact")]
        [InlineData("DOUBLE", "0.1", "opaque")]
        [InlineData("DOUBLE", "1E30", "approximate")]
        [InlineData("REAL", "0.1", "exact")]
        [InlineData("REAL", "2.5", "exact")]
        [InlineData("DECIMAL", "0.1", "exact")]
        public void ANumberLiteralIsReadAsCalcitesValueOrNotAtAll(string type, string written, string read)
        {
            var value = new java.math.BigDecimal(written);
            var (literal, evaluated) = type switch
            {
                "DECIMAL" => (_rex.makeExactLiteral(value), value),
                "REAL" => (_rex.makeApproxLiteral(value, Sql(SqlTypeName.REAL)), new java.math.BigDecimal((double)value.floatValue())),
                _ => (_rex.makeApproxLiteral(value), new java.math.BigDecimal(value.doubleValue())),
            };

            var boxed = _rex.makeCast(_types.createTypeWithNullability(Sql(SqlTypeName.VARIANT), true), literal);
            foreach (var conjunct in new[] { One(Call(SqlStdOperatorTable.LESS_THAN, JsonValue("n", SqlTypeName.DOUBLE), literal)), One(Call(SqlStdOperatorTable.EQUALS, Variant, boxed)) })
            {
                if (read == "opaque")
                {
                    conjunct.Should().BeOfType<SqlPredicate.Opaque>($"no decimal holds the {type} {written} Calcite evaluates");
                    continue;
                }

                // Boxed for a VARIANT, the literal is what its box holds (G8).
                var right = conjunct.Should().BeOfType<SqlPredicate.Compare>().Subject.Right;
                var held = (right is SqlValue.Box box ? box.Value : right).Should().BeOfType<SqlValue.Literal>().Subject.Value;
                if (read == "exact")
                    JsonValues.NumberOf(held).ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be(evaluated.stripTrailingZeros().toPlainString(), $"{conjunct} holds the {type} {written} Calcite evaluates");
                else
                    JsonValues.ApproximateOf(held).Should().Be(value.doubleValue(), $"{conjunct} holds the double no decimal holds, approximately");
            }
        }

        /// <summary>
        /// Read as 1, the literal below made the facts graph prune to nothing a statement Calcite keeps a stored
        /// 1.0000000000000002 for: the raw value equal to 1 and its text to <c>'1.0000000000000002'</c>. It is sent.
        /// </summary>
        [Fact]
        public void AnApproximateLiteralPrunesNoPlanItsDoubleKeeps()
        {
            var sql = """SELECT c."id" FROM typed AS c WHERE c."$.category" = CAST(1.0000000000000002E0 AS VARIANT) AND JSON_VALUE(c."DOC", '$.category') = '1.0000000000000002'""";
            org.apache.calcite.plan.RelOptUtil.toString(Facts.Rendering.RenderingInputs.Differential("loader", [sql], Facts.Rendering.RenderingInputs.Containers).Single().Plan())
                .Should().NotContain("sends=[nothing]").And.Contain("CosmosFilter");
        }

        [Fact]
        public void ALiteralOfAKindTheReadingIsNeverComparedWithIsOpaque()
        {
            One(Call(SqlStdOperatorTable.EQUALS, JsonValue("n", SqlTypeName.INTEGER), Str("30"))).Should().BeOfType<SqlPredicate.Opaque>();
        }

        [Fact]
        public void TheDigestDoesNotDependOnTheOrderOfTheConjuncts()
        {
            var a = Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), Str("x"));
            var b = Call(SqlStdOperatorTable.IS_NOT_NULL, JsonValue("kind"));

            Load(_rex.makeCall(SqlStdOperatorTable.AND, a, b)).Digest.Should().Be(Load(_rex.makeCall(SqlStdOperatorTable.AND, b, a)).Digest);
            Load(_rex.makeCall(SqlStdOperatorTable.AND, a, b)).Sources.Should().Equal(a, b);
        }

        const string StringLabel = """{ "properties": { "label": { "type": "string" } } }""";

        /// <summary>
        /// A filter as the planner reads it, its conjuncts loaded as these tests load them and rendered by today's
        /// translator.
        /// </summary>
        CosmosFilterStatement Admit(RexNode condition, string? schema)
        {
            var container = schema is null
                ? TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }))
                : TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" })).WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(schema)));

            return CosmosFilterStatement.Of(condition, _fields, _readings, container, _rex);
        }

        /// <summary>
        /// #117 through today's translator. The equality with text a number renders as is not exact over an undeclared
        /// path, and the strata never hand the translator the facts it establishes, so nothing can make it so; a declared
        /// string makes it exact from the declaration, in the first stratum.
        /// </summary>
        [Fact]
        public void TheTranslatorRendersALabelEqualityFromTheDeclarationAndNeverFromItself()
        {
            var thirty = Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), Str("30"));

            var undeclared = Admit(thirty, null);
            undeclared.IsAdmitted(0).Should().BeFalse();
            undeclared.FactsFor(0).Knows(new JsonFact(Label, new JsonClaim.OfType(JsonType.String, OrNull: true))).Should().BeFalse();

            Admit(thirty, StringLabel).StratumOf(0).Should().Be(1);
        }

        [Fact]
        public void TheTranslatorAdmitsWhatRendersUnaidedInTheFirstStratum()
        {
            var scope = Admit(_rex.makeCall(SqlStdOperatorTable.AND,
                Call(SqlStdOperatorTable.EQUALS, JsonValue("label"), Str("bikes")),
                Call(SqlStdOperatorTable.LIKE, JsonValue("kind"), Str("%a%"))), null);

            scope.StratumOf(0).Should().Be(1);
            scope.After(OracleLicence.Select).Knows(new JsonFact(Label, new JsonClaim.EqualTo("bikes"))).Should().BeTrue();
        }

        // ── The element a traversal yields, and a lateral's columns ─────────────────

        /// <summary>The element the first traversal of <c>tags</c> yields, read as <c>VARCHAR</c>.</summary>
        static readonly JsonDocumentPath Yielded = P("tags").Yielded("VARCHAR", "ARRAY", 0);

        /// <summary>The element's text, written apart as a field.</summary>
        static SqlValue YieldedField => new SqlValue.Text(Yielded) { Form = PredicateAtom.FieldForm };

        /// <summary>
        /// The fields above and the element of <c>tags</c> three times over, as the correlate rule's question binds it: 3 a
        /// <c>VARCHAR</c> read as text, 4 an <c>ANY</c> read as text, 5 a <c>VARCHAR</c> read as typed.
        /// </summary>
        CosmosPredicateLoader.Loading ElementLoading()
        {
            var element = CosmosPath.Root("c").Property("tags").Append(CosmosPathSegment.Yielded("VARCHAR", "ARRAY", 0));
            return new([.. _fields, element, element, element], [.. _readings, CosmosReading.Text, CosmosReading.Text, CosmosReading.Typed], "c");
        }

        RexNode Element(int index, SqlTypeName? type = null) => _rex.makeInputRef(_types.createTypeWithNullability(Sql(type ?? SqlTypeName.VARCHAR), true), index);

        RexNode Accessor(RexNode document, string path) => _rex.makeCall(Sql(SqlTypeName.VARCHAR), SqlStdOperatorTable.JSON_VALUE, Nodes(document, Str(path)));

        /// <summary>
        /// A field bound to the element a traversal yields loads as its text written apart as a field, which its traversal's
        /// row reads (<c>Calcite.AVarcharArrayYieldsItsStringsAndNullsAsTheText</c>).
        /// </summary>
        [Fact]
        public void AFieldBoundToTheElementATraversalYieldsLoadsAsItsTextWrittenApart()
        {
            var loading = ElementLoading();

            loading.Read(Call(SqlStdOperatorTable.EQUALS, Element(3), Str("x"))).Should().Be(Eq(YieldedField, "x"));
            loading.Read(Call(SqlStdOperatorTable.IS_NULL, Element(3))).Should().Be(IsNull(YieldedField));
        }

        /// <summary>
        /// The element is read as its text and nothing else: a field typed as a raw value, and an accessor over the element,
        /// which reads its text parsed, are opaque, whether the path reaches a step beneath the element or the element
        /// itself.
        /// </summary>
        [Fact]
        public void TheElementIsReadAsItsTextAloneAndAnAccessorOverItIsOpaque()
        {
            var loading = ElementLoading();

            loading.Read(Call(SqlStdOperatorTable.EQUALS, Element(5), Str("x"))).Should().BeOfType<SqlPredicate.Opaque>();
            loading.Read(Call(SqlStdOperatorTable.EQUALS, Accessor(Element(3), "$.a"), Str("x"))).Should().BeOfType<SqlPredicate.Opaque>();
            loading.Read(Call(SqlStdOperatorTable.EQUALS, Accessor(Element(4, SqlTypeName.ANY), "$"), Str("x"))).Should().BeOfType<SqlPredicate.Opaque>();
            loading.Read(Call(SqlStdOperatorTable.EQUALS, Accessor(Element(4, SqlTypeName.ANY), "$.a"), Str("x"))).Should().BeOfType<SqlPredicate.Opaque>();
        }

        /// <summary>The conjuncts of the <c>WHERE</c> above a statement's correlate, read through the correlate rule's question's binding.</summary>
        static IReadOnlyList<SqlPredicate> AboveTheCorrelate(string sql)
        {
            var members = Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure.RegisteredMembers.Of(sql);
            var correlate = members.OfType<org.apache.calcite.rel.core.Correlate>().First();
            var filter = members.OfType<org.apache.calcite.rel.core.Filter>().First();

            CosmosImplementor.TryBindElements(correlate, out var fields, out var readings, out _).Should().BeTrue();
            return new CosmosPredicateLoader.Loading(fields, readings, "c").Statement(CosmosFilterStatement.ConjunctsOf(filter.getCondition())).Conjuncts;
        }

        /// <summary>
        /// Above a planned traversal, the element loads as its text written apart, beside the document's own conjunct.
        /// </summary>
        [Fact]
        public void AConditionOverAPlannedTraversalLoadsTheElement()
        {
            AboveTheCorrelate("""
                SELECT c."id", u.t FROM products AS c, UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)
                WHERE JSON_VALUE(c."DOC", '$.kind') = 'A' AND u.t = '1'
                """).Should().Equal(Eq(Text(Kind), "A"), Eq(YieldedField, "1"));
        }

        /// <summary>
        /// The element of a traversal of a type no row names loads as its text written apart too, as the binding reads every
        /// element: what it reads is the rows' to say, and with no row it reads nothing.
        /// </summary>
        [Fact]
        public void AnElementOfATypeNoRowNamesLoadsAsItsTextWrittenApart()
        {
            AboveTheCorrelate("""
                SELECT c."id", u.t FROM products AS c, UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING INTEGER ARRAY)) AS u(t)
                WHERE u.t IS NULL
                """).Should().Equal(IsNull(new SqlValue.Text(P("tags").Yielded("INTEGER", "ARRAY", 0)) { Form = PredicateAtom.FieldForm }));
        }

        /// <summary>
        /// Above a planned lateral, an accessor column loads its document path with the reading its accessor gives it, the
        /// text written apart or a <c>RETURNING</c> written apart, and a computed column is opaque.
        /// </summary>
        [Fact]
        public void ALateralsAccessorColumnLoadsItsPathAndAComputedOneIsOpaque()
        {
            AboveTheCorrelate("""
                SELECT c."id" FROM products AS c CROSS JOIN LATERAL (SELECT JSON_VALUE(c."DOC", '$.kind') AS k2,
                JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER) AS n2, UPPER(JSON_VALUE(c."DOC", '$.body')) AS b2 FROM (VALUES (1)) AS v(x0)) AS l
                WHERE l.k2 = 'A' AND l.n2 = 3 AND l.b2 = 'X'
                """).Should().Equal(
                    Eq(new SqlValue.Text(Kind) { Form = PredicateAtom.FieldForm }, "A"),
                    Eq(new SqlValue.Typed(N, "INTEGER") { Form = PredicateAtom.FieldForm }, 3L),
                    Opaque(0));
        }

        /// <summary>
        /// Each kind of expression a view projects beside the document: the document, the id, <c>_ts</c> and the
        /// promoted column passed through, the text of a path and of an element, every scalar <c>RETURNING</c>,
        /// <c>RETURNING DECIMAL</c> and <c>RETURNING VARIANT</c> of a path and of an element, <c>RETURNING ANY</c> and
        /// a cast of it to text, a behaviour clause, <c>JSON_QUERY</c>, one returning an <c>INTEGER ARRAY</c> and one
        /// returning a map, an item of one returning an <c>INTEGER ARRAY</c>, a <c>VARCHAR ARRAY</c> and a map, item
        /// chains over the promoted column, two casts, a call and a constant.
        /// </summary>
        public static readonly TheoryData<string, string> ProjectedColumns = new()
        {
            { "doc", "c.\"DOC\"" },
            { "id", "c.\"id\"" },
            { "ts", "c.\"_ts\"" },
            { "promoted", "c.\"$.category\"" },
            { "text", "JSON_VALUE(c.\"DOC\", '$.name')" },
            { "text-element", "JSON_VALUE(c.\"DOC\", '$.tags[0]')" },
            { "returning-varchar", "JSON_VALUE(c.\"DOC\", '$.name' RETURNING VARCHAR(20))" },
            { "returning-integer", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER)" },
            { "returning-bigint", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING BIGINT)" },
            { "returning-double", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING DOUBLE)" },
            { "returning-boolean", "JSON_VALUE(c.\"DOC\", '$.flag' RETURNING BOOLEAN)" },
            { "returning-decimal", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL(10, 2))" },
            { "returning-variant", "JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)" },
            { "returning-variant-element", "JSON_VALUE(c.\"DOC\", '$.tags[0]' RETURNING VARIANT)" },
            { "returning-any", "JSON_VALUE(c.\"DOC\", '$.x' RETURNING ANY)" },
            { "cast-varchar-of-returning-any", "CAST(JSON_VALUE(c.\"DOC\", '$.x' RETURNING ANY) AS VARCHAR)" },
            { "returning-integer-null-on-empty", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER NULL ON EMPTY)" },
            { "json-query", "JSON_QUERY(c.\"DOC\", '$.obj')" },
            { "json-query-integer-array", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING INTEGER ARRAY)" },
            { "item-of-json-query-integer-array", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING INTEGER ARRAY)[1]" },
            { "item-of-json-query-varchar-array", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING VARCHAR ARRAY)[1]" },
            { "json-query-map", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, VARCHAR>)" },
            { "item-of-json-query-map", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, VARCHAR>)['a']" },
            { "item-of-json-query-boolean-map", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, BOOLEAN>)['a']" },
            { "item-of-promoted", "c.\"$.category\"['a']" },
            { "item-of-promoted-index", "c.\"$.category\"[1]" },
            { "item-of-item", "c.\"$.category\"['a']['b']" },
            { "cast-integer", "CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER)" },
            { "cast-varchar-of-promoted", "CAST(c.\"$.category\" AS VARCHAR)" },
            { "upper", "UPPER(JSON_VALUE(c.\"DOC\", '$.name'))" },
            { "constant", "'k'" },
        };

        /// <summary>
        /// Every column a projection binds whose field reads anything reads through it as its expression reads through the
        /// projection's input: the same kind of reading, of the same path and of the same type, a raw reading's column naming
        /// the expression's type, and the form a field is written apart in set aside. A <c>RETURNING VARIANT</c> bound to its
        /// path read through its field as the raw value, where the expression is a <c>RETURNING</c> of its own, null over an
        /// array or an object; it binds nothing, as <c>RETURNING DECIMAL</c> binds nothing. An item of a <c>JSON_QUERY</c>
        /// returning an array or a map binds nothing too: bound to the member's path, it read through its field as the value
        /// stored there, where Calcite converts that value to the element type.
        /// </summary>
        [Theory]
        [MemberData(nameof(ProjectedColumns))]
        public void EveryColumnAProjectionBindsReadsThroughItsFieldAsItsExpressionReads(string name, string expression)
        {
            var project = new EndToEnd.Corpus.PlannerHarness().ToLogical($"SELECT {expression} AS \"e\", c.\"DOC\" AS \"d\" FROM products AS c")
                .Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;
            CosmosImplementor.TryBindOutput(project, out var fields, out var readings, out _).Should().BeTrue();
            CosmosImplementor.TryBindOutput(project.getInput(), out var inputFields, out var inputReadings, out _).Should().BeTrue();

            var projected = (RexNode)project.getProjects().get(0);
            var throughField = new CosmosPredicateLoader.Loading(fields, readings, CosmosImplementor.DefaultRootAlias).ReadValue(new RexInputRef(0, projected.getType()));
            if (throughField is null)
                return;

            var itself = new CosmosPredicateLoader.Loading(inputFields, inputReadings, CosmosImplementor.DefaultRootAlias).ReadValue(projected);
            ReadingOf(throughField, (throughField as SqlValue.Raw)?.Column).Should().Be(ReadingOf(itself, projected.getType().getSqlTypeName().getName()),
                $"{name}: {projected} bound to {fields[0]?.ToString() ?? "nothing"} reads through its field as {throughField} and itself as {itself?.ToString() ?? "nothing"}");
        }

        /// <summary>
        /// A column a projection binds over a filtered view reads through its field as its expression, written onto the scan
        /// through the view, reads there: an item of the view's array or map column, the column passed through, and accessors
        /// over the view's document and its promoted column. The filter between the two keeps them apart, so the walk binds
        /// the projection over the view's binding. An item of an array or a map column bound to the member's path read
        /// through its field as the value stored there, where Calcite converts that value to the element type, so it binds
        /// nothing.
        /// </summary>
        [Theory]
        [InlineData("item-of-varchar-array", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING VARCHAR ARRAY)", "t.\"m\"[1]")]
        [InlineData("item-of-integer-array", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING INTEGER ARRAY)", "t.\"m\"[1]")]
        [InlineData("item-of-map", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, VARCHAR>)", "t.\"m\"['a']")]
        [InlineData("item-of-double-map", "JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, DOUBLE>)", "t.\"m\"['a']")]
        [InlineData("text", "JSON_VALUE(c.\"DOC\", '$.name')", "t.\"m\"")]
        [InlineData("returning-integer", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER)", "t.\"m\"")]
        [InlineData("text-over-the-document", "c.\"DOC\"", "JSON_VALUE(t.\"m\", '$.name')")]
        [InlineData("returning-integer-over-the-document", "c.\"DOC\"", "JSON_VALUE(t.\"m\", '$.price' RETURNING INTEGER)")]
        [InlineData("item-of-promoted", "c.\"$.category\"", "t.\"m\"['a']")]
        public void AColumnAProjectionOverAFilteredViewBindsReadsThroughItsFieldAsItsExpressionReadsOverTheScan(string name, string column, string expression)
        {
            var project = new EndToEnd.Corpus.PlannerHarness().ToLogical(
                    $"SELECT {expression} AS \"e\", t.\"DOC\" AS \"d\" FROM (SELECT c.\"DOC\", {column} AS \"m\" FROM products AS c) AS t WHERE JSON_VALUE(t.\"DOC\", '$.k') = 'a'")
                .Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;
            var view = project.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Filter>().Subject
                .getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;
            CosmosImplementor.TryBindOutput(project, out var fields, out var readings, out _).Should().BeTrue();
            CosmosImplementor.TryBindOutput(view.getInput(), out var scanFields, out var scanReadings, out _).Should().BeTrue();
            fields[1].Should().NotBeNull("the document beside it is bound");

            var projected = (RexNode)project.getProjects().get(0);
            var throughField = new CosmosPredicateLoader.Loading(fields, readings, CosmosImplementor.DefaultRootAlias).ReadValue(new RexInputRef(0, projected.getType()));
            if (throughField is null)
                return;

            var onTheScan = org.apache.calcite.plan.RelOptUtil.pushPastProject(projected, view);
            var itself = new CosmosPredicateLoader.Loading(scanFields, scanReadings, CosmosImplementor.DefaultRootAlias).ReadValue(onTheScan);
            ReadingOf(throughField, (throughField as SqlValue.Raw)?.Column).Should().Be(ReadingOf(itself, projected.getType().getSqlTypeName().getName()),
                $"{name}: {projected} bound to {fields[0]?.ToString() ?? "nothing"} reads through its field as {throughField} and {onTheScan} over the scan as {itself?.ToString() ?? "nothing"}");
        }

        /// <summary>
        /// A projection binds no path for a <c>RETURNING VARIANT</c> or a <c>RETURNING ANY</c>, nor for what reads
        /// through one: an item of it, an item of that, an accessor over it, <c>StringToArray</c> over it, or a cast of
        /// it to text. Calcite reads each through the accessor, which is null where the path holds an array or an
        /// object, and so wherever a path beneath it is defined; a field of that path reads the value the document
        /// holds there.
        /// </summary>
        [Theory]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)['a']")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)['a']['b']")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)[1]")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x[0]' RETURNING VARIANT)['a']")]
        [InlineData("JSON_VALUE(JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT), '$.a')")]
        [InlineData("JSON_VALUE(JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT), '$.a' RETURNING INTEGER)")]
        [InlineData("JSON_QUERY(JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT), '$.a')")]
        [InlineData("StringToArray(JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT))")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING ANY)")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING ANY)['a']")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING ANY)[1]")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.x' RETURNING ANY) AS VARCHAR)")]
        public void AProjectionBindsNoPathForWhatReadsThroughAReturningVariantOrAny(string expression)
        {
            var project = new EndToEnd.Corpus.PlannerHarness().ToLogical($"SELECT {expression} AS \"e\", c.\"DOC\" AS \"d\" FROM products AS c")
                .Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;
            CosmosImplementor.TryBindOutput(project, out var fields, out _, out _).Should().BeTrue();

            fields[0].Should().BeNull($"{project.getProjects().get(0)} reads through the accessor");
            fields[1].Should().NotBeNull("the document beside it is bound");
        }

        /// <summary>A reading's kind, path and type, a raw reading's type the column given, and its form left out.</summary>
        static string? ReadingOf(SqlValue? value, string? column) => value switch
        {
            null => null,
            SqlValue.Raw raw => $"raw {SqlValue.Spell(raw.Path)} {column}",
            SqlValue.Typed typed => $"typed {SqlValue.Spell(typed.Path)} {typed.Type}",
            SqlValue.Text text => $"text {SqlValue.Spell(text.Path)}",
            _ => (value with { Form = null }).ToString(),
        };

    }

}
