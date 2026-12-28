using Apache.Calcite.Cosmos.Adapter.Sql;

using FluentAssertions;

using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Sql
{

    /// <summary>
    /// Where a value is read rather than a truth, and where what an operator reads is not what it appears to.
    /// </summary>
    public partial class CosmosRexTranslatorTests
    {

        static java.util.List Of(params RexNode[] nodes)
        {
            var list = new java.util.ArrayList();
            foreach (var node in nodes)
                list.add(node);
            return list;
        }

        RexNode Nullable(int index, SqlTypeName type) =>
            _rex.makeInputRef(_types.createTypeWithNullability(_types.createSqlType(type), true), index);

        RexNode Text(string path, RexNode document) => _rex.makeCall(
            _types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true),
            SqlStdOperatorTable.JSON_VALUE,
            Of(document, Str(path)));

        RexNode Variant(RexNode node) => _rex.makeCall(
            _types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARIANT), node.getType().isNullable()),
            SqlStdOperatorTable.CAST,
            Of(node));

        RexNode Cast(RexNode node, SqlTypeName type, int precision) => _rex.makeCall(
            _types.createTypeWithNullability(_types.createSqlType(type, precision), node.getType().isNullable()),
            SqlStdOperatorTable.CAST,
            Of(node));

        /// <remarks>
        /// <para>
        /// Every form a comparison is written in is false somewhere SQL's is unknown — the service's own equality over a
        /// JSON null, and the guard a <c>WHERE</c> puts on the inequality — and a <c>WHERE</c> cannot tell the two
        /// apart. A column and an enclosing comparison can. Measured against the emulator over products, whose
        /// category is null in one document and absent in another: <c>(category &lt;&gt; 'bikes') = FALSE</c> kept
        /// both, and <c>category = 'bikes'</c> projected was false for the null where SQL answers null.
        /// </para>
        /// <para>
        /// So a comparison read as a value is declined where Calcite types it nullable — projected, and as the operand
        /// of another comparison in a <c>WHERE</c>. Typed <c>NOT NULL</c> it is two-valued at both ends and is written
        /// as before, and a <c>CASE</c> condition selects an arm by its truth whatever the <c>CASE</c> is read as.
        /// </para>
        /// </remarks>
        [Fact]
        public void AComparisonReadAsAValueIsDeclinedWhereSqlCanAnswerUnknown()
        {
            var equality = Call(SqlStdOperatorTable.EQUALS, Nullable(0, SqlTypeName.VARCHAR), Str("bikes"));
            var inequality = Call(SqlStdOperatorTable.NOT_EQUALS, Nullable(0, SqlTypeName.VARCHAR), Str("bikes"));

            Translator().TryTranslateValue(equality, out _).Should().BeFalse();
            Translator().TryTranslateValue(Call(SqlStdOperatorTable.NOT, equality), out _).Should().BeFalse();
            Translator().TryTranslateProjection(inequality, out _, out _).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, inequality, _rex.makeLiteral(false))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, equality, Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("3")))).Should().BeFalse();

            Translator().TranslateValue(Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("3")))
                .Should().Be("(c.name = @p0)", "typed NOT NULL, SQL cannot answer it unknown");

            Translator().TranslateValue(Call(SqlStdOperatorTable.CASE, inequality, Str("x"), Str("y")))
                .Should().Be("((IS_DEFINED(c.name) AND NOT IS_NULL(c.name) AND (c.name != @p0)) ? @p1 : @p2)", "a condition is read for its truth");

            Translate(inequality).Should().Be("(IS_DEFINED(c.name) AND NOT IS_NULL(c.name) AND (c.name != @p0))", "and a WHERE reads truth alone");
        }

        /// <remarks>
        /// A width is a conversion on top of the rendering: <c>VARCHAR(3)</c> truncates and <c>CHAR(8)</c> pads.
        /// Taken as an identity it was dropped from the equality, so <c>CAST(label AS VARCHAR(3)) = 'bik'</c> pushed
        /// as <c>c.label = 'bik'</c> and lost the stored <c>bikes</c>, and the partition-key extractor routed the same
        /// statement over the category to a partition named <c>bik</c>. Only the undecorated cast is the rendering.
        /// </remarks>
        [Fact]
        public void ACastToTextWithAWidthIsNotTheRendering()
        {
            var label = Text("$.label", Ref(2, SqlTypeName.VARCHAR));

            CosmosRexShapes.TryTextCastValue(Cast(label, SqlTypeName.VARCHAR, 3)).Should().BeNull();
            CosmosRexShapes.TryTextCastValue(Cast(label, SqlTypeName.CHAR, 8)).Should().BeNull();
            CosmosRexShapes.TryTextCastValue(_rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true), SqlStdOperatorTable.CAST, Of(label)))
                .Should().BeSameAs(label);

            CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, Cast(label, SqlTypeName.VARCHAR, 3), Str("bik"))).Should().BeFalse();
        }

        /// <remarks>
        /// <para>
        /// Calcite boxes the other side of a comparison with a <c>VARIANT</c>, and the box carries the value unchanged,
        /// so a rendering inside one is still a rendering. Asked of the box, the equality saw none: measured over the
        /// typed container, <c>label = CAST('30' AS VARIANT)</c> pushed as <c>c.label = '30'</c> and lost the stored
        /// number 30, which Calcite renders and keeps. Against unambiguous text it is exact, box or no box.
        /// </para>
        /// <para>
        /// The box hid the reading from <c>IS NULL</c> the same way, which tested the path's null set alone and lost
        /// the array and the object.
        /// </para>
        /// </remarks>
        [Fact]
        public void AVariantBoxIsSeenThroughToTheRendering()
        {
            var label = Text("$.label", Ref(2, SqlTypeName.VARCHAR));

            CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, Variant(label), Variant(Str("30")))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.LESS_THAN, Variant(label), Variant(Str("x")))).Should().BeFalse();

            Translate(Call(SqlStdOperatorTable.EQUALS, Variant(label), Variant(Str("bikes"))))
                .Should().Be("(c.label = @p0)");

            Translate(Call(SqlStdOperatorTable.IS_NULL, Variant(label)))
                .Should().Be("(NOT IS_DEFINED(c.label) OR IS_NULL(c.label) OR NOT IS_PRIMITIVE(c.label))");
        }

        /// <remarks>
        /// A box over a <c>JSON_QUERY</c> holds the fragment's text, null over every scalar, so a cast of it to text is no
        /// stored value an equality may read as the path, whatever the literal and on either side, and beneath two boxes.
        /// While the box's type was taken for the stored value's, <c>CAST(CAST(JSON_QUERY(DOC, '$.p') AS VARIANT) AS
        /// VARCHAR) = 'abc'</c> was sent as <c>c.p = 'abc'</c>, returned the document storing <c>"abc"</c> and let a
        /// <c>DELETE</c> remove it. So it is of a field a projection bound to the query. A box over a <c>JSON_VALUE</c>,
        /// over a field bound to one and over a stored value holds what the path holds, and its equality is still sent.
        /// </remarks>
        [Fact]
        public void ACastToTextOfABoxedJsonQueryIsNoStoredText()
        {
            RexNode Rendered(RexNode node) => _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true), SqlStdOperatorTable.CAST, Of(node));
            RexNode Query(RexNode document, string path) => _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true), SqlStdOperatorTable.JSON_QUERY, Of(document, Str(path)));
            CosmosRexTranslator Over(CosmosReading reading) => TranslatorRendering.Translator(_rex, _fields, new CosmosParameterList(), Apache.Calcite.Cosmos.Facts.JsonFactSet.Empty,
                readings: new[] { reading, CosmosReading.Typed, CosmosReading.Json });

            var query = Query(Ref(2, SqlTypeName.VARCHAR), "$.p");
            var field = Nullable(0, SqlTypeName.VARCHAR);
            foreach (var boxed in new[] { Variant(query), Variant(Variant(query)), Variant(Query(query, "$")), Variant(Query(Query(Ref(2, SqlTypeName.VARCHAR), "$.o"), "$.p")) })
            {
                CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, Rendered(boxed), Str("bikes"))).Should().BeFalse("over " + boxed);
                CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, Str("bikes"), Rendered(boxed))).Should().BeFalse("nor with the literal first, over " + boxed);
            }

            CanTranslate(Over(CosmosReading.JsonText), Call(SqlStdOperatorTable.EQUALS, Rendered(Variant(field)), Str("bikes"))).Should().BeFalse("nor over a field bound to a query");

            Translate(Call(SqlStdOperatorTable.EQUALS, Rendered(Variant(Text("$.label", Ref(2, SqlTypeName.VARCHAR)))), Str("bikes"))).Should().Be("(c.label = @p0)");
            Over(CosmosReading.Text).Translate(Call(SqlStdOperatorTable.EQUALS, Rendered(Variant(field)), Str("bikes"))).Should().Be("(c.name = @p0)");
            Translate(Call(SqlStdOperatorTable.EQUALS, Rendered(Nullable(1, SqlTypeName.VARIANT)), Str("bikes"))).Should().Be("(c.price = @p0)");
        }

        /// <remarks>
        /// The document an accessor addresses through has to be a document. A text accessor's value is the rendering,
        /// which Calcite parses as JSON before reading the path out of it; the service has the value. Measured over
        /// products, <c>JSON_VALUE(JSON_VALUE(DOC, '$.name'), '$') IS NOT NULL</c> resolved to <c>c.name</c> and kept
        /// every document, where Calcite cannot parse <c>Trail Blazer</c> and answers null. A <c>JSON_QUERY</c> is the
        /// fragment's text, which parses back to the fragment, and still addresses through beneath a step. At its root
        /// it addresses nothing: the query is null over a scalar and the value null over an object or an array, so
        /// <c>JSON_VALUE(JSON_QUERY(DOC, '$.p'), '$')</c> is null whatever is stored, where read as <c>c.p</c> it kept
        /// the documents holding a scalar. Nor does the root of a column read as stored, as <c>id</c> and an element
        /// are, whose text Calcite parses. The document's own query is an object, null to the service too.
        /// </remarks>
        [Fact]
        public void AnAccessorDoesNotAddressThroughARendering()
        {
            var nested = Text("$", Text("$.name", Ref(2, SqlTypeName.VARCHAR)));

            Translator().Paths.TryResolvePath(nested, out _).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.IS_NOT_NULL, nested)).Should().BeFalse();

            TranslatorOverARendering().Paths.TryResolvePath(Text("$.v", Ref(0, SqlTypeName.VARCHAR)), out _)
                .Should().BeFalse("and nor through a field a projection bound to one");

            var fragment = _rex.makeCall(
                _types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true),
                SqlStdOperatorTable.JSON_QUERY,
                Of(Ref(2, SqlTypeName.VARCHAR), Str("$.metadata")));

            Translator().Paths.TryResolvePath(Text("$.sku", fragment), out var path).Should().BeTrue();
            path!.ToString().Should().Be("c.metadata.sku");

            Translator().Paths.TryResolvePath(Text("$", fragment), out _).Should().BeFalse("a value at a query's root is null whatever is stored");
            CanTranslate(Translator(), Call(SqlStdOperatorTable.IS_NULL, Text("$", fragment))).Should().BeFalse();

            // A field a projection bound to a JSON_QUERY is read back as its text, and reads the same.
            var overAQuery = TranslatorRendering.Translator(_rex, _fields, new CosmosParameterList(), Apache.Calcite.Cosmos.Facts.JsonFactSet.Empty,
                readings: new[] { CosmosReading.JsonText, CosmosReading.Typed, CosmosReading.Json });
            overAQuery.Paths.TryResolvePath(Text("$", Ref(0, SqlTypeName.VARCHAR)), out _).Should().BeFalse("nor at the root of a field bound to one");
            CanTranslate(overAQuery, Call(SqlStdOperatorTable.IS_NULL, Text("$", Ref(0, SqlTypeName.VARCHAR)))).Should().BeFalse();
            overAQuery.Paths.TryResolvePath(Text("$.sku", Ref(0, SqlTypeName.VARCHAR)), out var field).Should().BeTrue();
            field!.ToString().Should().Be("c.name.sku");

            Translator().Paths.TryResolvePath(Text("$", Ref(0, SqlTypeName.VARCHAR)), out _).Should().BeFalse("nor at the root of a column read as stored");
            TranslatorRendering.Translator(_rex, new CosmosPath?[] { CosmosPath.Root("t0") }, new CosmosParameterList(), Apache.Calcite.Cosmos.Facts.JsonFactSet.Empty)
                .Paths.TryResolvePath(Text("$", Ref(0, SqlTypeName.VARCHAR)), out _).Should().BeFalse("nor at an element's, which is no document's root");

            var whole = _rex.makeCall(
                _types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true),
                SqlStdOperatorTable.JSON_QUERY,
                Of(Ref(2, SqlTypeName.VARCHAR), Str("$")));

            Translator().Paths.TryResolvePath(Text("$", whole), out var own).Should().BeTrue("the document's own query is an object, null to the service too");
            own!.ToString().Should().Be("c");
            Translate(Call(SqlStdOperatorTable.IS_NULL, Text("$", whole))).Should().Be("(NOT IS_DEFINED(c) OR IS_NULL(c) OR NOT IS_PRIMITIVE(c))");
        }

        /// <remarks>
        /// Calcite computes a sum, difference, product or remainder it types a decimal fraction exactly, and the
        /// service in doubles. Measured over products, <c>price * 1.1 = 374</c> lost the document priced 340, whose
        /// product the service makes <c>374.00000000000006</c>. A scale of zero is an integer, exact in doubles, and an
        /// approximate result is the service's arithmetic outright.
        /// </remarks>
        [Fact]
        public void ArithmeticInADecimalFractionIsDeclined()
        {
            var tenth = _rex.makeExactLiteral(new java.math.BigDecimal("1.1"));

            CanTranslate(Translator(), Call(SqlStdOperatorTable.MULTIPLY, Ref(1, SqlTypeName.INTEGER), tenth)).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.PLUS, Ref(1, SqlTypeName.INTEGER), tenth)).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.MINUS, Ref(1, SqlTypeName.INTEGER), tenth)).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.MOD, Ref(1, SqlTypeName.INTEGER), tenth)).Should().BeFalse();

            Translate(Call(SqlStdOperatorTable.MULTIPLY, Ref(1, SqlTypeName.INTEGER), Num(2))).Should().Be("(c.price * @p0)");
            Translate(Call(SqlStdOperatorTable.PLUS, Ref(1, SqlTypeName.DOUBLE), _rex.makeApproxLiteral(new java.math.BigDecimal("1.1"))))
                .Should().Be("(c.price + @p0)");
        }

        /// <remarks>
        /// <para>
        /// A field a projection bound to <c>JSON_VALUE(… RETURNING INTEGER)</c> is read as an integer, and is null
        /// wherever the accessor is: for an object, an array, and every value that is not a number. Its reading said
        /// only that it was typed, so <c>IS NOT NULL</c> over it kept an object, and the guard under a <c>NOT</c> kept
        /// the object too. The field's type is the accessor's, and the test is the one the accessor gets.
        /// </para>
        /// <para>
        /// Reached only where a filter stays above the projection: a host that transposes it through writes the
        /// accessor itself, and that was always tested.
        /// </para>
        /// </remarks>
        [Fact]
        public void AFieldBoundToATypedAccessorIsTestedForItsType()
        {
            var price = Nullable(1, SqlTypeName.INTEGER);

            TranslatorOverARendering().Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, price))
                .Should().Be("(IS_DEFINED(c.price) AND NOT IS_NULL(c.price) AND IS_NUMBER(c.price))");

            TranslatorOverARendering().Translate(Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.EQUALS, price, Num(5))))
                .Should().Be("(NOT ((c.price = @p0) OR IS_NULL(c.price) OR NOT IS_DEFINED(c.price) OR NOT IS_NUMBER(c.price)))");

            TranslatorOverARendering().Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, Nullable(1, SqlTypeName.BOOLEAN)))
                .Should().Be("(IS_DEFINED(c.price) AND NOT IS_NULL(c.price) AND IS_BOOL(c.price))");

            Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, price))
                .Should().Be("(IS_DEFINED(c.price) AND NOT IS_NULL(c.price))", "a field nothing says was bound to an accessor is the raw value");
        }

        RexNode Typed(string path, RexNode document, SqlTypeName type, int precision, int scale) => _rex.makeCall(
            _types.createTypeWithNullability(_types.createSqlType(type, precision, scale), true),
            SqlStdOperatorTable.JSON_VALUE,
            Of(document, Str(path)));

        /// <remarks>
        /// <para>
        /// <c>RETURNING DECIMAL</c> parses what the path holds, a stored <c>"2"</c> as 2, where every other numeric
        /// <c>RETURNING</c> asserts. Written as the path, <c>= 2</c> pushed as <c>c.price = 2</c> and lost the string,
        /// and <c>IS NOT NULL</c> and the guard under a <c>NOT</c> took <c>IS_NUMBER</c> as its null set and lost it
        /// too. So it addresses no path, in any clause, and is left to the engine.
        /// </para>
        /// <para>
        /// The oracle's loader reads it as the reading it is of the path, <c>typed:DECIMAL</c>, whose parse of the
        /// rendering is its row's (<c>Calcite.ReturningDecimalParsesTheRendering</c>).
        /// </para>
        /// </remarks>
        [Fact]
        public void ADecimalReturningAddressesNoPathAndIsReadAsACast()
        {
            var price = Typed("$.price", Ref(2, SqlTypeName.VARCHAR), SqlTypeName.DECIMAL, 19, 0);

            CosmosRexShapes.IsParsingJsonValue(price).Should().BeTrue();
            Translator().Paths.TryResolvePath(price, out _).Should().BeFalse("a parse is not the value at the path");
            CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, price, Num(2))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.EQUALS, price, Num(2)))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.IS_NOT_NULL, price)).Should().BeFalse();
            Translator().TryTranslateProjection(price, out _, out _).Should().BeFalse();

            Translator().Paths.TryResolveJsonPath((RexCall)price, out var path).Should().BeTrue("the oracle's loader reads the path it parses the rendering of");
            path!.ToString().Should().Be("c.price");

            CosmosRexShapes.IsParsingJsonValue(Typed("$.price", Ref(2, SqlTypeName.VARCHAR), SqlTypeName.DECIMAL, 10, 2)).Should().BeTrue("at any scale");

            // The control: a RETURNING that asserts is the value where Calcite answers one, and is written as the path.
            var asserted = _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.INTEGER), true), SqlStdOperatorTable.JSON_VALUE, Of(Ref(2, SqlTypeName.VARCHAR), Str("$.price")));

            CosmosRexShapes.IsParsingJsonValue(asserted).Should().BeFalse();
            Translate(Call(SqlStdOperatorTable.EQUALS, asserted, Num(2))).Should().Be("(c.price = @p0)");
        }

        /// <remarks>
        /// <c>RETURNING VARIANT</c> holds what it reads in no box, and it is null where the path holds an array or an object
        /// (<c>Calcite.VariantEqualsOnlyItsOwnBox</c>), so it is not the value at the path. Written as the path, <c>c.x</c>,
        /// a select list read back an array or an object where Calcite's column is null. So it addresses no path, in any
        /// clause, as <c>RETURNING DECIMAL</c> addresses none, and is left to the engine; the oracle's loader reads it as the
        /// reading it is of the path, <c>typed:VARIANT</c>.
        /// </remarks>
        [Fact]
        public void AVariantReturningAddressesNoPathAndIsLeftToTheEngine()
        {
            var x = _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARIANT), true), SqlStdOperatorTable.JSON_VALUE, Of(Ref(2, SqlTypeName.VARCHAR), Str("$.x")));

            CosmosRexShapes.IsVariantReturningJsonValue(x).Should().BeTrue();
            CosmosRexShapes.IsJsonAccessor((RexCall)x).Should().BeFalse("its value is not the value at the path");
            Translator().Paths.TryResolvePath(x, out _).Should().BeFalse();
            Translator().TryTranslateProjection(x, out _, out _).Should().BeFalse("a select list holding it is the engine's to compute");
            ((System.Action)(() => Translate(x))).Should().Throw<CosmosTranslationException>().WithMessage("*RETURNING VARIANT*");

            Translator().Paths.TryResolveJsonPath((RexCall)x, out var path).Should().BeTrue("the oracle's loader reads the path it reads");
            path!.ToString().Should().Be("c.x");
        }

        /// <remarks>
        /// <c>RETURNING ANY</c> is the scalar at the path as Calcite reads it, and null where the path holds an array or an
        /// object, so it is not the value at the path either: it addresses no path, in any clause, nor does a cast of it to
        /// text, and is left to the engine. The adapter's raw accessor, an operator of its own of the same shape, is the value
        /// at the path, and is written as it. While the two were one call, <c>RETURNING ANY</c> was read as the raw value: a
        /// select list rendered an array or an object where Calcite's column is null, and its null test was the raw value's.
        /// </remarks>
        [Fact]
        public void AnAnyReturningAddressesNoPathAndIsLeftToTheEngine()
        {
            var x = _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.ANY), true), SqlStdOperatorTable.JSON_VALUE, Of(Ref(2, SqlTypeName.VARCHAR), Str("$.x")));
            var text = _rex.makeCast(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true), x);

            CosmosRexShapes.IsAnyReturningJsonValue(x).Should().BeTrue();
            CosmosRexShapes.IsJsonAccessor((RexCall)x).Should().BeFalse("its value is not the value at the path");
            Translator().Paths.TryResolvePath(x, out _).Should().BeFalse();
            Translator().TryTranslateProjection(x, out _, out _).Should().BeFalse("a select list holding it is the engine's to compute");
            Translator().TryTranslateProjection(text, out _, out _).Should().BeFalse("nor is a cast of it to text the rendering of the path");
            ((System.Action)(() => Translate(x))).Should().Throw<CosmosTranslationException>().WithMessage("*RETURNING ANY*");
            ((System.Action)(() => Translate(Call(SqlStdOperatorTable.IS_NULL, x)))).Should().Throw<CosmosTranslationException>();
            ((System.Action)(() => Translate(Call(SqlStdOperatorTable.EQUALS, text, Str("bikes"))))).Should().Throw<CosmosTranslationException>();

            var raw = _rex.makeCall(_types.createSqlType(SqlTypeName.ANY), CosmosOperators.RawAccessor, Of(Ref(2, SqlTypeName.VARCHAR), Str("$.x")));
            CosmosRexShapes.IsAnyReturningJsonValue(raw).Should().BeFalse("the adapter's raw accessor is the value at the path");
            Translator().Paths.TryResolvePath(raw, out var path).Should().BeTrue();
            path!.ToString().Should().Be("c.x");
            Translate(Call(SqlStdOperatorTable.IS_NULL, raw)).Should().Be("(NOT IS_DEFINED(c.x) OR IS_NULL(c.x))");
        }

        /// <remarks>
        /// A <c>JSON_QUERY</c> typed <c>ANY</c> or <c>VARIANT</c> is Calcite's accessor, null over every scalar, so it is no
        /// stored value, though its null test reads the path's kind: a cast of it to text is no rendering, compared or
        /// selected, and a comparison of it with a number no bound on the raw value. While its type was taken for the value,
        /// each was sent as the path, keeping a stored scalar Calcite reads as null. The raw value at its path is the
        /// adapter's raw accessor over its document and its path.
        /// </remarks>
        [Fact]
        public void AJsonQueryTypedAsADocumentValueIsNoStoredValue()
        {
            foreach (var type in new[] { SqlTypeName.ANY, SqlTypeName.VARIANT })
            {
                var x = _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(type), true), SqlStdOperatorTable.JSON_QUERY, Of(Ref(2, SqlTypeName.VARCHAR), Str("$.x")));
                var text = _rex.makeCast(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true), x);

                CosmosRexShapes.IsStoredDocumentValue(x).Should().BeFalse(type.getName());
                CosmosRexShapes.TryTextCastValue(text).Should().BeNull("a cast of it to text is no rendering of the path, " + type.getName());
                CosmosRexTranslator.TryRenderedTextOperand(text).Should().BeNull("nor one a projection renders, " + type.getName());
                CosmosRexTranslator.TryTextCastOperand(text, Str("bikes")).Should().BeNull("nor one a comparison reads, " + type.getName());
                ((System.Action)(() => Translate(Call(SqlStdOperatorTable.GREATER_THAN, x, Num(2))))).Should().Throw<CosmosTranslationException>(type.getName());
                Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, x)).Should().Be("(IS_DEFINED(c.x) AND NOT IS_NULL(c.x) AND (IS_OBJECT(c.x) OR IS_ARRAY(c.x)))", "its null test reads the path's kind, " + type.getName());

                var raw = RenderingRexBuilder.RawValue(_rex, x);
                CosmosRexShapes.IsRawAccessor(raw).Should().BeTrue("the raw value at its path is the adapter's, " + type.getName());
                ((RexCall)raw!).getOperands().size().Should().Be(2);
                Translate(Call(SqlStdOperatorTable.IS_NULL, raw)).Should().Be("(NOT IS_DEFINED(c.x) OR IS_NULL(c.x))");
            }

            CosmosRexShapes.IsStoredDocumentValue(RawOf("$.x")).Should().BeTrue();
            CosmosRexShapes.IsStoredDocumentValue(Ref(1, SqlTypeName.VARIANT)).Should().BeTrue();
        }

        /// <remarks>
        /// Calcite's <c>JSON_QUERY … RETURNING VARIANT</c> holds the structure in no box, and an item of it the member so
        /// held, which a cast raises over: so an item of it, at any depth, is no stored value a cast to text reads, and a
        /// cast to text over the accessor itself is no identity the loader reads through, where under <c>ANY</c> both are.
        /// Its null test and an item's still read the path. While the type was taken for the stored member, <c>CAST(… AS
        /// VARCHAR) = 'v00'</c> over an item at <c>id</c> was sent as <c>c.id = @p0</c>, and the accessor's cast tested for
        /// null as the path's kind.
        /// </remarks>
        [Fact]
        public void AnItemOfAJsonQueryTypedVariantIsNoStoredValue()
        {
            RexNode Query(SqlTypeName type, string path) => _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(type), true), SqlStdOperatorTable.JSON_QUERY, Of(Ref(2, SqlTypeName.VARCHAR), Str(path)));
            RexNode Item(RexNode container, string name) => _rex.makeCall(SqlStdOperatorTable.ITEM, container, Str(name));
            RexNode Text(RexNode value) => _rex.makeCast(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARCHAR), true), value);

            foreach (var item in new[] { Item(Query(SqlTypeName.VARIANT, "$"), "id"), Item(Item(Query(SqlTypeName.VARIANT, "$.o"), "p"), "q") })
            {
                CosmosRexShapes.IsStoredDocumentValue(item).Should().BeFalse(item.ToString());
                CosmosRexShapes.TryTextCastValue(Text(item)).Should().BeNull("a cast of it to text is no rendering of the member, " + item);
                CosmosRexTranslator.TryTextCastOperand(Text(item), Str("v00")).Should().BeNull("nor one a comparison reads, " + item);
                Translator().Paths.TryResolvePath(item, out _).Should().BeTrue("the item still addresses its path, " + item);
            }

            var variant = Text(Query(SqlTypeName.VARIANT, "$.x"));
            CosmosRexShapes.StripTextCast(variant).Should().BeSameAs(variant, "a cast over the accessor reads nothing through");
            ((RexCall)variant).getOperands().get(0).Should().Match<RexNode>(x => CosmosRexShapes.IsJsonAccessor((RexCall)x), "its null test reads the path");

            var any = Item(Query(SqlTypeName.ANY, "$"), "id");
            CosmosRexShapes.IsStoredDocumentValue(any).Should().BeTrue("under ANY the item is the member stored");
            CosmosRexShapes.TryTextCastValue(Text(any)).Should().BeSameAs(any);
            CosmosRexShapes.StripTextCast(Text(Query(SqlTypeName.ANY, "$.x"))).Should().Match<RexNode>(x => CosmosRexShapes.IsJsonQuery(x), "and a cast over the accessor reads the accessor");
        }

        /// <remarks>
        /// A <c>JSON_QUERY</c> returning a scalar type casts the structure Calcite's reader built to the type, raising over
        /// every one, and is null over a scalar, so it addresses no path and its null test is no test of the path's kind:
        /// one was sent as <c>(IS_ARRAY(c.x) OR IS_OBJECT(c.x))</c>. A character type, <c>ANY</c> and <c>VARIANT</c> hold
        /// the structure as it stands and address it. An array addresses it too, which pins today's reading and not
        /// Calcite's: Calcite casts an object to the array and raises, so the array's null test answers there where
        /// Calcite fails, which <c>TODO.md</c> records until an array is read with that raise.
        /// </remarks>
        [Fact]
        public void AJsonQueryReturningAScalarTypeIsNoPath()
        {
            RexNode Query(org.apache.calcite.rel.type.RelDataType type) => _rex.makeCall(_types.createTypeWithNullability(type, true), SqlStdOperatorTable.JSON_QUERY, Of(Ref(2, SqlTypeName.VARCHAR), Str("$.x")));

            foreach (var type in new[] { SqlTypeName.INTEGER, SqlTypeName.BIGINT, SqlTypeName.DOUBLE, SqlTypeName.BOOLEAN, SqlTypeName.DATE })
            {
                var query = (RexCall)Query(_types.createSqlType(type));
                CosmosRexShapes.IsJsonAccessor(query).Should().BeFalse(type.getName());
                Translator().Paths.TryResolvePath(query, out _).Should().BeFalse(type.getName());
                ((System.Action)(() => Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, query)))).Should().Throw<CosmosTranslationException>(type.getName());
            }

            foreach (var type in new[] { _types.createSqlType(SqlTypeName.VARCHAR), _types.createSqlType(SqlTypeName.ANY), _types.createSqlType(SqlTypeName.VARIANT), _types.createArrayType(_types.createSqlType(SqlTypeName.VARCHAR), -1) })
                CosmosRexShapes.IsJsonAccessor((RexCall)Query(type)).Should().BeTrue(type.ToString());
        }

    }

}
