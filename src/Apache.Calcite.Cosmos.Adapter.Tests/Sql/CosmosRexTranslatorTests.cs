using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;

using FluentAssertions;

using org.apache.calcite.jdbc;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;
using org.apache.calcite.util;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Sql
{

    public partial class CosmosRexTranslatorTests
    {

        readonly JavaTypeFactoryImpl _types = new();
        readonly RexBuilder _rex;
        readonly List<CosmosPath> _fields;
        CosmosParameterList _parameters = null!;

        public CosmosRexTranslatorTests()
        {
            _rex = new RexBuilder(_types);
            _fields = new List<CosmosPath>
            {
                CosmosPath.Root("c").Property("name"),     // 0
                CosmosPath.Root("c").Property("price"),    // 1
                CosmosPath.Root("c"),                      // 2 — the whole document
            };
        }

        CosmosRexTranslator Translator() => Translator(JsonFactSet.Empty);

        CosmosRexTranslator Translator(JsonFactSet facts)
        {
            _parameters = new CosmosParameterList();
            return TranslatorRendering.Translator(_rex, _fields, _parameters, facts);
        }

        /// <summary>
        /// A translator told that field 0 is a text rendering — a view's column, bound to the path by
        /// the projection beneath and read as text.
        /// </summary>
        CosmosRexTranslator TranslatorOverARendering() => TranslatorOverARendering(JsonFactSet.Empty);

        CosmosRexTranslator TranslatorOverARendering(JsonFactSet facts)
        {
            _parameters = new CosmosParameterList();
            return TranslatorRendering.Translator(_rex, _fields, _parameters, facts, readings: new[] { CosmosReading.Text, CosmosReading.Typed, CosmosReading.Json });
        }

        /// <summary>
        /// What a declaration says of field 0's path, <c>name</c>: that its strings hold characters of these classes
        /// alone, which is what a string function over it asks (<c>CosmosStringFunctions</c>).
        /// </summary>
        static JsonFactSet Holding(JsonCharacterBand characters) =>
            new JsonFactTheory(new[] { JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property("name"), new JsonClaim.Characters(characters))) }).Derive(null);

        /// <summary>What a declaration says of field 0's path, <c>name</c>: these claims, outright.</summary>
        static JsonFactSet Declaring(params JsonClaim[] claims) =>
            new JsonFactTheory(claims.Select(claim => JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property("name"), claim))).ToArray()).Derive(null);

        /// <summary>A declaration of ASCII strings holding nothing the service trims beside a space.</summary>
        static readonly JsonFactSet Ascii = Holding(JsonCharacterBand.None);

        /// <summary>
        /// A translator over a container that declares these of field 0's path, <c>name</c>, bound to the shared reasoning
        /// and handed its declaration's facts as a statement's root is: a function the rows name keys its operand by what
        /// the declaration leaves the path, as S imports it, every kind where it says nothing of the kinds.
        /// </summary>
        CosmosRexTranslator Declared(params JsonClaim[] claims) => Declared(null, claims);

        /// <summary>As <see cref="Declared(JsonClaim[])"/>, field 0 read as a text rendering is.</summary>
        CosmosRexTranslator DeclaredOverARendering(params JsonClaim[] claims) => Declared([CosmosReading.Text, CosmosReading.Typed, CosmosReading.Json], claims);

        CosmosRexTranslator Declared(IReadOnlyList<CosmosReading>? readings, JsonClaim[] claims)
        {
            _parameters = new CosmosParameterList();
            var container = TestReasoning.Bind(new CosmosContainerMetadata("names").WithFacts(claims.Select(claim => JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property("name"), claim)))));
            return TranslatorRendering.Translator(_rex, _fields, _parameters, container.Facts.Declared, null, container, readings);
        }

        /// <summary>That field 0's path holds strings, of characters of these classes alone.</summary>
        static JsonClaim[] StringsOf(JsonCharacterBand characters) => [new JsonClaim.OfType(JsonType.String), new JsonClaim.Characters(characters)];

        RexNode Any(RexNode node) => _rex.makeCast(_types.createSqlType(SqlTypeName.ANY), node);

        /// <summary>The raw value at a path as S's Rex builder names it: the adapter's raw accessor over the document, field 2.</summary>
        RexNode RawOf(string path) => _rex.makeCall(_types.createSqlType(SqlTypeName.ANY), CosmosOperators.RawAccessor, java.util.Arrays.asList(Ref(2, SqlTypeName.VARCHAR), Str(path)));

        RexNode Ref(int index, SqlTypeName type) => _rex.makeInputRef(_types.createSqlType(type), index);

        RexNode Str(string value) => _rex.makeLiteral(value, _types.createSqlType(SqlTypeName.VARCHAR, System.Math.Max(1, value.Length)));

        RexNode Num(int value) => _rex.makeExactLiteral(new java.math.BigDecimal(value));

        // ── A column that could not be read back ────────────────────────────────────

        /// <summary>
        /// A projection whose type has no Cosmos JSON reading is declined, however well it renders.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The statement and the reader are one contract.</b> Pushed, such a column would render, go
        /// to the service, come back, and fail as the first row was built — and by then a caller over
        /// HTTP has had its <c>200</c> and its headers, so what arrives is a truncated body rather than
        /// an error. That is #149, and what it cost was <em>when</em> it failed. Declining is the
        /// ordinary refusal this class is built out of: the column stays in process, Calcite computes
        /// it, and the query answers.
        /// </para>
        /// <para>
        /// A column passed straight through is the shape that makes the point: it renders as its path,
        /// which is the simplest thing this translates, so nothing but the type decides. The type is
        /// <c>INTERVAL DAY</c> because it is representative and unreachable — nothing composes such a
        /// column today, which is the point: the guard is for the next one rather than for a live one.
        /// <c>GEOMETRY</c> was the live one and now has a reading.
        /// </para>
        /// </remarks>
        [Fact]
        public void AProjectionWithNoReadingForItsTypeIsDeclined()
        {
            var interval = Ref(1, SqlTypeName.INTERVAL_DAY);

            Translator().TryTranslateProjection(interval, out _, out _).Should().BeFalse();

            var act = () => Translator().TranslateProjection(interval, out _);
            act.Should().Throw<CosmosTranslationException>().WithMessage("*no Cosmos JSON reading*");

            Translator().TryTranslateProjection(Ref(1, SqlTypeName.BIGINT), out var rendered, out _)
                .Should().BeTrue("and it is the type deciding, the same reference rendering the same way");
            rendered.Should().Be("c.price");
        }

        /// <summary>
        /// The same expression is <em>not</em> refused in a predicate, which never materializes.
        /// </summary>
        /// <remarks>
        /// The gate is on the projection alone, and deliberately: a <c>WHERE</c> renders an expression
        /// the service evaluates and returns nothing of, so what this adapter can read back is not a
        /// question about it. Refusing there would decline pushdowns for a reason that does not apply
        /// — which is the same distinction <c>CLR_ST_GEOG_ASGEOJSON</c> is a projection only for.
        /// </remarks>
        [Fact]
        public void APredicateIsNotAskedWhatItsTypeReadsAs()
        {
            var comparison = _rex.makeCall(SqlStdOperatorTable.IS_NOT_NULL, Ref(1, SqlTypeName.INTERVAL_DAY));

            Translator().TryTranslate(comparison, out var rendered).Should().BeTrue();
            rendered.Should().Be("(IS_DEFINED(c.price) AND NOT IS_NULL(c.price))");
        }

        /// <summary>
        /// A reading that does not consult the declared type is not gated on it.
        /// </summary>
        /// <remarks>
        /// The <c>DOC</c> column is an object in a column declared <c>VARCHAR</c>, and a projected
        /// <c>JSON_QUERY</c> is a fragment in one — both read what the service sent rather than what
        /// the plan called it. Asking the reader about the declared type there would refuse the row
        /// model itself, so only a <c>Typed</c> reading is asked.
        /// </remarks>
        [Fact]
        public void ARenderedColumnIsNotGatedOnItsDeclaredType()
        {
            var fragment = _rex.makeCall(SqlStdOperatorTable.JSON_QUERY,
                Ref(2, SqlTypeName.VARCHAR),
                Str("$.tags"),
                _rex.makeFlag(org.apache.calcite.sql.SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY),
                _rex.makeFlag(org.apache.calcite.sql.SqlJsonQueryEmptyOrErrorBehavior.NULL),
                _rex.makeFlag(org.apache.calcite.sql.SqlJsonQueryEmptyOrErrorBehavior.NULL));

            Translator().TryTranslateProjection(fragment, out _, out var reading).Should().BeTrue();
            reading.Should().Be(CosmosReading.JsonText);
        }

        RexNode Call(SqlOperator op, params RexNode[] operands) => _rex.makeCall(op, operands);

        string Translate(RexNode node) => Translator().Translate(node);

        static bool CanTranslate(CosmosRexTranslator translator, RexNode node) => translator.TryTranslate(node, out _);

        // ── Field references ──────────────────────────────────────────────────────

        [Fact]
        public void InputRefResolvesToItsPath()
        {
            Translate(Ref(0, SqlTypeName.VARCHAR)).Should().Be("c.name");
        }

        [Fact]
        public void UnboundOrdinalIsDeclined()
        {
            CanTranslate(Translator(), Ref(99, SqlTypeName.VARCHAR)).Should().BeFalse();
        }

        // ── Literals ──────────────────────────────────────────────────────────────

        [Fact]
        public void LiteralsAreBoundNotInlined()
        {
            var t = Translator();
            t.Translate(Str("abc")).Should().Be("@p0");
            _parameters.Parameters.Should().ContainSingle().Which.Value.Should().Be("abc");
        }

        [Fact]
        public void IntegerLiteralBindsAsLong()
        {
            var t = Translator();
            t.Translate(Num(42));
            _parameters.Parameters[0].Value.Should().Be(42L);
        }

        [Fact]
        public void BooleanLiteralBinds()
        {
            var t = Translator();
            t.Translate(_rex.makeLiteral(true));
            _parameters.Parameters[0].Value.Should().Be(true);
        }

        [Fact]
        public void ApproximateLiteralBindsAsDouble()
        {
            var t = Translator();
            t.Translate(_rex.makeApproxLiteral(new java.math.BigDecimal("1.5")));
            _parameters.Parameters[0].Value.Should().Be(1.5d);
        }

        /// <summary>
        /// An exact number is sent as a value the service compares as that number: a decimal where its double is it, or
        /// is no whole number; a long where its double is another whole number; and nothing where neither serves.
        /// </summary>
        /// <remarks>
        /// The service reads a decimal as a double and compares it with a stored integer exactly, so a decimal is wrong
        /// only where its double is a whole number other than the literal — 2^53 + 1 reads as 2^53, and
        /// <c>1.9999999999999999</c> as 2, either matching a document holding that. Measured against the emulator in the
        /// differential corpus, over <c>declared</c>.
        /// </remarks>
        [Theory]
        [InlineData("30")]
        [InlineData("0.1")]
        [InlineData("2.5")]
        [InlineData("9007199254740992")]
        [InlineData("1152921504606846976")]
        [InlineData("10000000000000000000")]
        public void AnExactNumberItsDoubleServesIsSentAsADecimal(string number)
        {
            CosmosRexLiterals.TryGetExactNumberValue(new java.math.BigDecimal(number)).Should().BeOfType<decimal>()
                .Which.Should().Be(decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture));
        }

        [Theory]
        [InlineData("9007199254740993", 9007199254740993L)]
        [InlineData("1152921504606846977", 1152921504606846977L)]
        [InlineData("-1152921504606846975", -1152921504606846975L)]
        public void AWholeNumberItsDoubleMisreadsIsSentAsALong(string number, long exact)
        {
            CosmosRexLiterals.TryGetExactNumberValue(new java.math.BigDecimal(number)).Should().BeOfType<long>().Which.Should().Be(exact);

            var t = Translator();
            t.Translate(_rex.makeExactLiteral(new java.math.BigDecimal(number)));
            _parameters.Parameters[0].Value.Should().BeOfType<long>().Which.Should().Be(exact);
        }

        [Theory]
        [InlineData("1.9999999999999999")]
        [InlineData("-2.9999999999999999")]
        [InlineData("10000000000000000001")]
        public void ANumberNoValueServesIsNotSent(string number)
        {
            CosmosRexLiterals.TryGetExactNumberValue(new java.math.BigDecimal(number)).Should().BeNull();
            CanTranslate(Translator(), _rex.makeExactLiteral(new java.math.BigDecimal(number))).Should().BeFalse();
        }

        /// <remarks>
        /// Cosmos has no date type and nothing declares whether a container stores dates as ISO
        /// strings or epoch numbers, so a temporal literal must not be guessed.
        /// </remarks>
        [Fact]
        public void TemporalLiteralIsDeclined()
        {
            CanTranslate(Translator(), _rex.makeDateLiteral(new DateString("2020-01-01"))).Should().BeFalse();
        }

        // ── Operators ─────────────────────────────────────────────────────────────

        [Fact]
        public void ComparisonRenders()
        {
            Translate(Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("abc")))
                .Should().Be("(c.name = @p0)");
        }

        /// <remarks>
        /// Guarded, where the equality beside it is not, and the asymmetry is the service's rather than
        /// a choice: its <c>!=</c> over a null is true where SQL's is unknown, and a row SQL discards
        /// would be kept. Its <c>=</c> over a null is already false, which is what SQL's unknown does
        /// here. See <c>CosmosRexTranslator.WriteComparison</c>.
        /// </remarks>
        [Fact]
        public void NotEqualsUsesCosmosSpellingAndGuardsAgainstNull()
        {
            Translate(Call(SqlStdOperatorTable.NOT_EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("abc")))
                .Should().Be("(IS_DEFINED(c.name) AND NOT IS_NULL(c.name) AND (c.name != @p0))");
        }

        [Fact]
        public void ConjunctionChainsWithoutNesting()
        {
            var a = Call(SqlStdOperatorTable.GREATER_THAN, Ref(1, SqlTypeName.INTEGER), Num(5));
            var b = Call(SqlStdOperatorTable.LESS_THAN, Ref(1, SqlTypeName.INTEGER), Num(10));

            Translate(Call(SqlStdOperatorTable.AND, a, b))
                .Should().Be("((c.price > @p0) AND (c.price < @p1))");
        }

        [Fact]
        public void ArithmeticRenders()
        {
            Translate(Call(SqlStdOperatorTable.MULTIPLY, Ref(1, SqlTypeName.INTEGER), Num(2)))
                .Should().Be("(c.price * @p0)");
        }

        /// <remarks>
        /// Calcite divides in the type of its operands, truncating an integer quotient toward zero,
        /// and the service divides in doubles. Measured, <c>price / 2 = 2</c> over an integer price
        /// lost the document priced 5, and the same quotient projected failed the read as a fraction
        /// where the plan declared an integer. Only an approximate quotient is the same at both ends.
        /// </remarks>
        [Fact]
        public void OnlyAnApproximateQuotientRenders()
        {
            CanTranslate(Translator(), Call(SqlStdOperatorTable.DIVIDE, Ref(1, SqlTypeName.INTEGER), Num(2))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.DIVIDE, Ref(1, SqlTypeName.DECIMAL), Num(2))).Should().BeFalse();

            Translate(Call(SqlStdOperatorTable.DIVIDE, Ref(1, SqlTypeName.DOUBLE), _rex.makeApproxLiteral(new java.math.BigDecimal("2.0"))))
                .Should().Be("(c.price / @p0)");
        }

        /// <remarks>
        /// Under the negation the equality has to be <em>true</em> over a null, so that the <c>NOT</c>
        /// above makes it false and the row is discarded -- which is what SQL's unknown does in either
        /// position. The service's equality over a null is false, so <c>NOT</c> alone would have kept
        /// exactly the row SQL discards; measured, it did.
        /// </remarks>
        [Fact]
        public void NotOverAComparisonGuardsInTheOppositeDirection()
        {
            var inner = Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("x"));

            Translate(Call(SqlStdOperatorTable.NOT, inner))
                .Should().Be("(NOT ((c.name = @p0) OR IS_NULL(c.name) OR NOT IS_DEFINED(c.name)))");
        }

        /// <remarks>
        /// <para>
        /// Over a rendering the comparison is unknown wherever the rendering is null, and that is more
        /// than an absent path and a JSON null: <c>JSON_VALUE</c> is null for an object and an array,
        /// where the service's equality is false and its negation true. Measured over the typed
        /// container, <c>NOT (label = 'bikes')</c> kept the array and the object, which Calcite does
        /// not. So the guard the negated position takes is the reading's null set, which is what
        /// <c>NOT IS_PRIMITIVE</c> adds.
        /// </para>
        /// <para>
        /// The same comparison against the raw value, the accessor re-typed <c>ANY</c> naming it,
        /// takes the path's null set alone: the raw object is a value the service compares, and it
        /// is the value the comparison is about.
        /// </para>
        /// </remarks>
        [Fact]
        public void NotOverAComparisonOfARenderingGuardsItsReadingsNullSet()
        {
            var inner = Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("bikes"));

            TranslatorOverARendering().Translate(Call(SqlStdOperatorTable.NOT, inner))
                .Should().Be("(NOT ((c.name = @p0) OR IS_NULL(c.name) OR NOT IS_DEFINED(c.name) OR NOT IS_PRIMITIVE(c.name)))");

            var raw = Call(SqlStdOperatorTable.EQUALS, RawOf("$.name"), Str("bikes"));

            TranslatorOverARendering().Translate(Call(SqlStdOperatorTable.NOT, raw))
                .Should().Be("(NOT ((c.name = @p0) OR IS_NULL(c.name) OR NOT IS_DEFINED(c.name)))");
        }

        /// <remarks>
        /// Two negations return the position to where it started, so the comparison is written plainly
        /// again. A guard applied to every negation rather than to the position made this keep both the
        /// null-valued document and the absent one, and the corpus said so.
        /// </remarks>
        [Fact]
        public void ADoubleNegationWritesTheComparisonPlainly()
        {
            var inner = Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("x"));
            var once = Call(SqlStdOperatorTable.NOT, inner);

            Translate(Call(SqlStdOperatorTable.NOT, once)).Should().Be("(NOT (NOT (c.name = @p0)))");
        }

        /// <remarks>
        /// <para>
        /// A <c>CASE</c> under a negation has its arms written negated, its value being theirs, and its
        /// conditions written in the positive position, because a condition selects an arm and SQL and
        /// the service both take the next arm for one that is not true. The condition here was written
        /// as though the <c>NOT</c> applied to it: the inequality unguarded, true over a null, so the
        /// then arm was taken where SQL takes the else. Measured, it kept a document SQL discards.
        /// </para>
        /// <para>
        /// The equality beside it the same way round: under the <c>NOT</c> it took the guard that makes
        /// it true over a null, which selected the then arm for a null where SQL selects the else.
        /// </para>
        /// </remarks>
        [Fact]
        public void ACaseConditionIsWrittenInThePositivePositionUnderANegation()
        {
            var condition = Call(SqlStdOperatorTable.NOT_EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("bikes"));
            var then = Call(SqlStdOperatorTable.EQUALS, Ref(1, SqlTypeName.INTEGER), Num(1));
            var otherwise = Call(SqlStdOperatorTable.EQUALS, Ref(1, SqlTypeName.INTEGER), Num(6));

            Translate(Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.CASE, condition, then, otherwise)))
                .Should().Be("(NOT ((IS_DEFINED(c.name) AND NOT IS_NULL(c.name) AND (c.name != @p0)) ? ((c.price = @p1) OR IS_NULL(c.price) OR NOT IS_DEFINED(c.price)) : ((c.price = @p2) OR IS_NULL(c.price) OR NOT IS_DEFINED(c.price))))");

            var equality = Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("bikes"));

            Translate(Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.CASE, equality, then, otherwise)))
                .Should().StartWith("(NOT ((c.name = @p0) ? ");
        }

        /// <remarks>
        /// <para>
        /// The guard says SQL's comparison is unknown exactly where a path it reads is null, and through
        /// a <c>CASE</c> that is not so: <c>CASE WHEN name = 'a' THEN 1 ELSE 0 END</c> is 0 where
        /// <c>name</c> is absent, and its comparison is false there, not unknown. Guarded, the negated
        /// equality was true over the absent path and the <c>NOT</c> discarded a row SQL keeps; the
        /// guarded inequality was false there and discarded it too. So a comparison that needs the
        /// guard declines over an expression that observes absence.
        /// </para>
        /// <para>
        /// The equality in the positive position needs no guard and is untouched, which is the shape
        /// the corpus has always carried.
        /// </para>
        /// </remarks>
        [Fact]
        public void AGuardedComparisonOverACaseIsDeclined()
        {
            var selected = Call(SqlStdOperatorTable.CASE,
                Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("a")), Num(1), Num(0));

            var equality = Call(SqlStdOperatorTable.EQUALS, selected, Num(1));

            CanTranslate(Translator(), Call(SqlStdOperatorTable.NOT, equality)).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.NOT_EQUALS, selected, Num(1))).Should().BeFalse();

            Translate(equality).Should().Be("(((c.name = @p0) ? @p1 : @p2) = @p3)");
        }

        /// <remarks>
        /// A conjunction under a negation has both arms written negated, which is what lets
        /// <c>NOT (x = 1 AND y = 2)</c> keep its row where <c>x</c> is null and <c>y</c> is not 2 --
        /// unknown AND false is false, and its negation is true. Guarding the negation as a whole
        /// would have discarded it.
        /// </remarks>
        [Fact]
        public void NegationReachesThroughAConjunctionToBothArms()
        {
            var a = Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("x"));
            var b = Call(SqlStdOperatorTable.EQUALS, Ref(1, SqlTypeName.INTEGER), Num(2));

            var sql = Translate(Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.AND, a, b)));

            sql.Should().Contain("IS_NULL(c.name)");
            sql.Should().Contain("IS_NULL(c.price)");
        }

        /// <remarks>
        /// <para>
        /// A function over a rendering reads the rendering's text in Calcite and the stored value at
        /// the service, which differ for a number and a boolean: <c>UPPER</c> of the text <c>true</c>
        /// is <c>TRUE</c>, and of the boolean is undefined. Where nothing says the path holds a string
        /// the function is declined, in a comparison as much as alone — the comparison asks of its own
        /// operands whether they are renderings, and the rendering was one call further down.
        /// </para>
        /// <para>
        /// The raw value, named by the cast to <c>ANY</c>, is the value and no rendering, but the function's rows were
        /// read through the text, a <c>VARCHAR</c> column and the text cast to <c>VARCHAR</c>, not through it: S has no
        /// image of the call (<c>RenderingImage.Keys</c>), and it stays in process however the path is declared.
        /// </para>
        /// </remarks>
        [Fact]
        public void AFunctionOverARenderingIsDeclined()
        {
            var fold = Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR));

            CanTranslate(TranslatorOverARendering(), fold).Should().BeFalse();
            CanTranslate(TranslatorOverARendering(), Call(SqlStdOperatorTable.EQUALS, fold, Str("TRUE"))).Should().BeFalse();
            CanTranslate(TranslatorOverARendering(), Call(SqlStdOperatorTable.CHAR_LENGTH, Ref(0, SqlTypeName.VARCHAR))).Should().BeFalse();

            CanTranslate(DeclaredOverARendering(StringsOf(JsonCharacterBand.None)), Call(SqlStdOperatorTable.UPPER, RawOf("$.name")))
                .Should().BeFalse("no row of UPPER was read through the raw value");

            Declared(StringsOf(JsonCharacterBand.None)).Translate(fold).Should().Be("UPPER(c.name)", "and a field read as its own type is not a rendering");
        }

        /// <remarks>
        /// SQL has one null; Cosmos distinguishes absent from present-and-null. Both states must
        /// be tested or a filter would miss documents that simply lack the property.
        /// </remarks>
        [Fact]
        public void IsNullTestsBothUndefinedAndNull()
        {
            Translate(Call(SqlStdOperatorTable.IS_NULL, Ref(0, SqlTypeName.VARCHAR)))
                .Should().Be("(NOT IS_DEFINED(c.name) OR IS_NULL(c.name))");
        }

        [Fact]
        public void IsNotNullTestsBothUndefinedAndNull()
        {
            Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, Ref(0, SqlTypeName.VARCHAR)))
                .Should().Be("(IS_DEFINED(c.name) AND NOT IS_NULL(c.name))");
        }

        /// <remarks>
        /// <c>IS NULL</c> over a predicate asks where it is unknown, and nothing at the service says.
        /// The comparison written positively is guarded to be false wherever SQL's is unknown, which
        /// leaves the test nothing to find, and written bare its <c>!=</c> is true over a null.
        /// Measured, <c>(category &lt;&gt; 'bikes') IS NULL</c> kept neither the null category nor the
        /// absent one. So it is declined, and Calcite answers it.
        /// </remarks>
        [Fact]
        public void IsNullOverAPredicateIsDeclined()
        {
            var inequality = Call(SqlStdOperatorTable.NOT_EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("bikes"));
            var equality = Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("bikes"));

            CanTranslate(Translator(), Call(SqlStdOperatorTable.IS_NULL, inequality)).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.IS_NOT_NULL, equality)).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.IS_NULL, equality))).Should().BeFalse();
        }

        [Fact]
        public void LikeRenders()
        {
            Translate(Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("b_ke%")))
                .Should().Be("(c.name LIKE @p0)");
            Translator(Ascii).Translate(Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("%bike%")))
                .Should().Be("(c.name LIKE @p0)");
        }

        /// <remarks>
        /// <para>
        /// Azure answers one run of text between two <c>%</c> as a <c>CONTAINS</c>, which reads a string only up to its
        /// first U+0000: measured on the probe account, <c>LIKE '%b%'</c> loses <c>a</c>U+0000<c>b</c>, and so does the
        /// case-insensitive <c>CONTAINS</c> a fold beneath one is written as, where Calcite keeps it; and a pattern holding
        /// U+0000 there keeps every string. Every other shape measured reads past it, so only that one asks the string,
        /// and the pattern, to hold none.
        /// </para>
        /// <para>
        /// Over a path nothing is declared of, a contains is computed in process; over one declared free of U+0000 it
        /// pushes, as every other shape does over either.
        /// </para>
        /// </remarks>
        [Fact]
        public void ALikeTheServiceAnswersAsAContainsAsksThatTheStringHoldNoNul()
        {
            foreach (var pattern in new[] { "%bike%", "%%bike%", "%bike%%" })
            {
                CanTranslate(Translator(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str(pattern))).Should().BeFalse(pattern + " over a string that may hold U+0000");
                CanTranslate(Translator(Holding(JsonCharacterBand.Nul)), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str(pattern))).Should().BeFalse(pattern);
                CanTranslate(Translator(Holding(JsonCharacterBand.Any & ~JsonCharacterBand.Nul)), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str(pattern))).Should().BeTrue(pattern + " over a string holding no U+0000");
            }

            foreach (var pattern in new[] { "%a%b%", "%_ke%", "%ke", "bi%", "b_ke", "bi%ke" })
                CanTranslate(Translator(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str(pattern))).Should().BeTrue(pattern + " reads past U+0000");

            CanTranslate(Declared(StringsOf(JsonCharacterBand.Nul)), Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str("%SS%")))
                .Should().BeFalse("the case-insensitive CONTAINS reads up to U+0000 as the LIKE it stands for does");
            Declared(StringsOf(JsonCharacterBand.Nul)).Translate(Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str("SS%")))
                .Should().Be("STARTSWITH(c.name, @p0, true)", "STARTSWITH reads past it");
        }

        /// <remarks>
        /// A single trailing <c>%</c> is a prefix match, which the index serves as
        /// <c>STARTSWITH</c> where <c>LIKE</c> is a scan. The bound parameter is the prefix, not
        /// the pattern.
        /// </remarks>
        [Fact]
        public void PrefixLikeRendersAsStartsWith()
        {
            var t = Translator();
            t.Translate(Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("bike%")))
                .Should().Be("STARTSWITH(c.name, @p0)");

            _parameters.Parameters.Should().ContainSingle().Which.Value.Should().Be("bike");
        }

        [Fact]
        public void LikeWithAnInnerWildcardStaysLike()
        {
            Translate(Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("bi%ke%")))
                .Should().Be("(c.name LIKE @p0)");

            Translate(Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("bi_e%")))
                .Should().Be("(c.name LIKE @p0)");
        }

        /// <remarks>
        /// Cosmos <c>LIKE</c> reads <c>[…]</c> as a character range; SQL matches the brackets
        /// literally. Pushing such a pattern would change which rows match, so it is declined.
        /// </remarks>
        [Fact]
        public void LikeWithABracketIsDeclined()
        {
            CanTranslate(Translator(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("[b]ike%")))
                .Should().BeFalse();
        }

        /// <remarks>
        /// U+0000 is Calcite's escape where no <c>ESCAPE</c> is written (<c>Calcite.LikeEscapesByNul</c>), and its rows read
        /// every other unit (<c>Calcite.LikeReadsItsPatternsUnits</c>): a pattern holding one is unread, so neither
        /// <c>STARTSWITH</c> nor <c>LIKE</c> is written for it, over a string that holds no U+0000 either.
        /// </remarks>
        [Fact]
        public void LikeWithAPatternCalcitesRowsLeaveUnreadIsDeclined()
        {
            foreach (var pattern in new[] { "B\0%", "B\0_", "B\0", "%\0%" })
            {
                CanTranslate(Translator(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str(pattern))).Should().BeFalse(pattern.Replace("\0", "<U+0000>"));
                CanTranslate(Translator(Holding(JsonCharacterBand.Any & ~JsonCharacterBand.Nul)), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str(pattern)))
                    .Should().BeFalse(pattern.Replace("\0", "<U+0000>") + " over a string holding no U+0000");
            }

            CanTranslate(Translator(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("B%"))).Should().BeTrue("a pattern its rows read");
        }

        /// <remarks>
        /// A computed pattern cannot be checked for the bracket divergence, so it is declined whole
        /// rather than pushed on the hope that no value contains one.
        /// </remarks>
        [Fact]
        public void LikeWithAComputedPatternIsDeclined()
        {
            CanTranslate(Translator(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Ref(0, SqlTypeName.VARCHAR)))
                .Should().BeFalse();
        }

        /// <summary>
        /// PostgreSQL's <c>ILIKE</c> and <c>NOT ILIKE</c> are never written, as a filter, a column or a value, under a
        /// <c>NOT</c> or over a case fold, at any pattern the <c>LIKE</c> writer has a form for. They share <c>LIKE</c>'s
        /// kind and match an ASCII letter without regard to case, and none of those forms does: written as <c>LIKE</c>
        /// is, <c>ILIKE 'bike%'</c> is <c>STARTSWITH(c.name, 'bike')</c>, which loses <c>Bike</c>. So each is computed in
        /// process, where Calcite has an implementor for it. <c>NOT LIKE</c>, <c>LIKE</c>'s negation, which the writer
        /// does not read and Calcite's conversion writes as <c>NOT</c> over <c>LIKE</c>, is refused too where a call of it
        /// is built by hand. <c>LIKE</c> itself is written as before.
        /// </summary>
        [Fact]
        public void ILikeIsNeverWrittenCaseSensitively()
        {
            Translate(Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("bike%"))).Should().Be("STARTSWITH(c.name, @p0)");
            Translator(Ascii).Translate(Call(SqlStdOperatorTable.NOT, Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("%bike%"))))
                .Should().Be("(NOT (c.name LIKE @p0))");

            foreach (var op in new SqlOperator[] { SqlLibraryOperators.ILIKE, SqlLibraryOperators.NOT_ILIKE, SqlStdOperatorTable.NOT_LIKE })
                foreach (var pattern in new[] { "bike%", "%bike", "%bike%", "bike", "b_ke%", "%" })
                {
                    var like = Call(op, Ref(0, SqlTypeName.VARCHAR), Str(pattern));
                    var because = $"{op.getName()} '{pattern}'";

                    Translator(Ascii).Invoking(translator => translator.TranslateValue(like)).Should().Throw<CosmosTranslationException>(because)
                        .WithMessage($"{op.getName()} is not LIKE*computed in process.");
                    CanTranslate(Translator(Ascii), like).Should().BeFalse(because);
                    CanTranslate(Translator(Ascii), Call(SqlStdOperatorTable.NOT, like)).Should().BeFalse(because + " under NOT");
                    Translator(Ascii).TryTranslateConjunct(like, out _).Should().BeFalse(because);
                    Translator(Ascii).TryTranslateProjection(like, out _, out _).Should().BeFalse(because);
                    CanTranslate(Declared(StringsOf(JsonCharacterBand.None)), Call(op, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str(pattern.ToUpperInvariant())))
                        .Should().BeFalse(because + " over a fold");
                }
        }

        // ── A case fold under LIKE ────────────────────────────────────────────────

        /// <remarks>
        /// <c>UPPER(x) LIKE '%ACADIA%'</c> is what an ORM writes for a case-insensitive contains,
        /// and the service has one: the third argument of <c>CONTAINS</c>, <c>STARTSWITH</c> and
        /// <c>ENDSWITH</c>. The text is bound as written, the flag making its case irrelevant.
        /// </remarks>
        [Fact]
        public void ACaseFoldUnderASubstringPatternRendersAsCaseInsensitiveContains()
        {
            var t = Declared(StringsOf(JsonCharacterBand.None));
            t.Translate(Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str("%ACADIA%")))
                .Should().Be("CONTAINS(c.name, @p0, true)");

            _parameters.Parameters.Should().ContainSingle().Which.Value.Should().Be("ACADIA");
        }

        [Fact]
        public void ACaseFoldUnderAPrefixOrSuffixPatternRendersAsCaseInsensitiveStartsOrEndsWith()
        {
            Declared(StringsOf(JsonCharacterBand.None)).Translate(Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.LOWER, Ref(0, SqlTypeName.VARCHAR)), Str("acadia%")))
                .Should().Be("STARTSWITH(c.name, @p0, true)");

            Declared(StringsOf(JsonCharacterBand.None)).Translate(Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str("%PARK")))
                .Should().Be("ENDSWITH(c.name, @p0, true)");
        }

        /// <remarks>
        /// The text has to be in the case the fold produces: <c>UPPER(x)</c> never contains a
        /// lowercase letter, so the pattern matches nothing and is left as written, which answers
        /// the same nothing. A <c>_</c> or an inner <c>%</c> is a pattern rather than a substring,
        /// and text outside ASCII is where the two foldings are not known to agree; both are left as
        /// written too.
        /// </remarks>
        [Fact]
        public void ACaseFoldUnderAnyOtherPatternStaysLike()
        {
            foreach (var pattern in new[] { "%acadia%", "%ACA_IA%", "%ACA%IA%", "%ÄCADIA%", "ACADIA" })
                Declared(StringsOf(JsonCharacterBand.None)).Translate(Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str(pattern)))
                    .Should().Be("(UPPER(c.name) LIKE @p0)", "for the pattern " + pattern);

            Declared(StringsOf(JsonCharacterBand.None)).Translate(Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.LOWER, Ref(0, SqlTypeName.VARCHAR)), Str("%Acadia%")))
                .Should().Be("(LOWER(c.name) LIKE @p0)");
        }

        /// <remarks>
        /// <para>
        /// The case-insensitive match folds under the service's mapping, and so does the service's <c>UPPER</c>; both
        /// agree with Calcite's over ASCII alone. Measured, <c>UPPER(s) LIKE '%SS%'</c> rewritten as
        /// <c>CONTAINS(s, 'SS', true)</c> lost <c>aßb</c>, which Calcite keeps, on both targets. So a fold under a pattern
        /// asks what the fold asks, of the value as of the pattern's text, and over a path whose strings nothing proves
        /// ASCII it is not pushed at all, in either spelling.
        /// </para>
        /// <para>
        /// A tab is ASCII: a string the service would trim differently still folds alike.
        /// </para>
        /// </remarks>
        [Fact]
        public void ACaseFoldUnderAPatternAsksThatTheValueBeAscii()
        {
            var contains = Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str("%SS%"));
            var pattern = Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str("A__B"));

            CanTranslate(Translator(), contains).Should().BeFalse("nothing says what the path holds");
            CanTranslate(Declared(StringsOf(JsonCharacterBand.NonAscii)), contains).Should().BeFalse("ß is below U+D800 and no ASCII");
            CanTranslate(Declared(StringsOf(JsonCharacterBand.NonAscii)), pattern).Should().BeFalse("nor is UPPER(s) LIKE pushed as written");
            CanTranslate(Declared(StringsOf(JsonCharacterBand.HighBmp)), contains).Should().BeFalse();

            Declared(StringsOf(JsonCharacterBand.Trimmed)).Translate(contains).Should().Be("CONTAINS(c.name, @p0, true)");
            Declared(StringsOf(JsonCharacterBand.Trimmed)).Translate(pattern).Should().Be("(UPPER(c.name) LIKE @p0)");
        }

        // ── A field bound to a text rendering ─────────────────────────────────────
        //
        // A view's column: the projection beneath bound it to the path, so it addresses the
        // document, and read it as text, so a comparison over it compares the rendering. It is
        // held to every test the accessor itself is (#83); without the reading it was pushed raw.

        [Fact]
        public void LikeOverARenderedFieldIsDeclined()
        {
            CanTranslate(TranslatorOverARendering(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("bike%")))
                .Should().BeFalse();

            CanTranslate(TranslatorOverARendering(), Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Ref(0, SqlTypeName.VARCHAR)), Str("%BIKE%")))
                .Should().BeFalse("a fold over the rendering folds the rendering");

            CanTranslate(Translator(), Call(SqlStdOperatorTable.LIKE, Ref(0, SqlTypeName.VARCHAR), Str("bike%")))
                .Should().BeTrue("the same field read as its own type is the path");
        }

        [Fact]
        public void AnOrderingComparisonOverARenderedFieldIsDeclined()
        {
            CanTranslate(TranslatorOverARendering(), Call(SqlStdOperatorTable.GREATER_THAN, Ref(0, SqlTypeName.VARCHAR), Str("bikes")))
                .Should().BeFalse();

            CanTranslate(TranslatorOverARendering(), Call(SqlStdOperatorTable.NOT_EQUALS, Str("bikes"), Ref(0, SqlTypeName.VARCHAR)))
                .Should().BeFalse();
        }

        [Fact]
        public void AnEqualityOverARenderedFieldIsHeldToTheAccessorsLiteralTest()
        {
            TranslatorOverARendering().Translate(Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("bikes")))
                .Should().Be("(c.name = @p0)");

            CanTranslate(TranslatorOverARendering(), Call(SqlStdOperatorTable.EQUALS, Ref(0, SqlTypeName.VARCHAR), Str("30")))
                .Should().BeFalse("a stored number renders as 30");
        }

        /// <remarks>
        /// A query's cast of a rendered field to <c>ANY</c> holds the text Calcite renders, which a
        /// string compares with as text: <c>'6'</c> is equal to a stored <c>6</c> through it, where
        /// <c>c.name = "6"</c> is not. It converts, so the translator declines it, a test of it among
        /// them, whose body raises in process. S's Rex builder names the raw value by the accessor
        /// re-typed <c>ANY</c>, which no query writes, and the comparison over that is the raw one. A
        /// case fold of it is not: no row of the fold was read through the raw value, so S has no image
        /// of it and the match stays in process.
        /// </remarks>
        [Fact]
        public void ACastOfARenderedFieldToAnyIsDeclinedAndTheRetypedAccessorIsTheRawValue()
        {
            var t = DeclaredOverARendering(StringsOf(JsonCharacterBand.None));

            foreach (var cast in new[] { Call(SqlStdOperatorTable.GREATER_THAN, Any(Ref(0, SqlTypeName.VARCHAR)), Str("bikes")),
                Call(SqlStdOperatorTable.EQUALS, Any(Ref(0, SqlTypeName.VARCHAR)), Str("6")), Call(CosmosOperators.IsString, Any(Ref(0, SqlTypeName.VARCHAR))) })
                CanTranslate(t, cast).Should().BeFalse($"Calcite holds the text through the cast: {cast}");

            t.Translate(Call(SqlStdOperatorTable.GREATER_THAN, RawOf("$.name"), Str("bikes")))
                .Should().Be("(c.name > @p0)");

            CanTranslate(t, Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, RawOf("$.name")), Str("%BIKE%")))
                .Should().BeFalse("no row of UPPER was read through the raw value");

            t.Translate(Call(CosmosOperators.IsString, RawOf("$.name")))
                .Should().Be("IS_STRING(c.name)");
        }

        // ── Scalar functions ──────────────────────────────────────────────────────

        /// <remarks>
        /// Spelled alike at both ends, and meaning alike where the string holds no surrogate: the count
        /// is a character count and both clamp rather than fail where it exceeds the string. Azure counts
        /// UTF-16 units and sends half a pair as U+FFFD, so a declaration of everything but the surrogates
        /// is what lets them push.
        /// </remarks>
        [Fact]
        public void LeftAndRightRenderUnchanged()
        {
            var noSurrogate = StringsOf(JsonCharacterBand.HighBmp | JsonCharacterBand.NonAscii | JsonCharacterBand.Trimmed);

            Declared(noSurrogate).Translate(Call(SqlLibraryOperators.LEFT, Ref(0, SqlTypeName.VARCHAR), Num(3)))
                .Should().Be("LEFT(c.name, @p0)");

            Declared(noSurrogate).Translate(Call(SqlLibraryOperators.RIGHT, Ref(0, SqlTypeName.VARCHAR), Num(3)))
                .Should().Be("RIGHT(c.name, @p0)");

            CanTranslate(Translator(), Call(SqlLibraryOperators.LEFT, Ref(0, SqlTypeName.VARCHAR), Num(3))).Should().BeFalse();
        }

        /// <remarks>
        /// Over strings: the service's <c>REVERSE</c> of a number or a boolean is undefined, which its rows say, so a path
        /// nothing says holds strings keeps the reversal in process.
        /// </remarks>
        [Fact]
        public void ReverseRendersUnchanged()
        {
            Declared(new JsonClaim.OfType(JsonType.String)).Translate(Call(SqlLibraryOperators.REVERSE, Ref(0, SqlTypeName.VARCHAR)))
                .Should().Be("REVERSE(c.name)");
            CanTranslate(Translator(), Call(SqlLibraryOperators.REVERSE, Ref(0, SqlTypeName.VARCHAR))).Should().BeFalse("nothing says the path holds strings");
        }

        /// <remarks>
        /// The one string function whose name differs: SQL repeats with <c>REPEAT</c> and Cosmos
        /// with <c>REPLICATE</c>, same arguments in the same order. The service repeats no further than 10,000
        /// code points, so S keys the result by its length against that bound, which the facts bound the
        /// string to, and the rows answer within it as Calcite does (G6).
        /// </remarks>
        [Fact]
        public void RepeatBecomesReplicate()
        {
            var bounded = Declared(new JsonClaim.OneOf(new JsonScalar[] { "bikes", "cars" }));
            bounded.Translate(Call(SqlLibraryOperators.REPEAT, Ref(0, SqlTypeName.VARCHAR), Num(0))).Should().Be("REPLICATE(c.name, @p0)");
            bounded.Translate(Call(SqlLibraryOperators.REPEAT, Ref(0, SqlTypeName.VARCHAR), Num(2))).Should().Be("REPLICATE(c.name, @p1)");
            CanTranslate(Declared(new JsonClaim.OfType(JsonType.String)), Call(SqlLibraryOperators.REPEAT, Ref(0, SqlTypeName.VARCHAR), Num(2)))
                .Should().BeFalse("nothing bounds the string's length, so its result may be past the bound");
        }

        /// <summary>
        /// A cast to text is an identity over an accessor read as text alone: over a <c>RETURNING INTEGER</c> it converts a
        /// number, which no path reads as a string. The loader reads through both, and reads the number as the cast writes it.
        /// </summary>
        [Fact]
        public void ACastToTextOverATypedAccessorIsNoIdentity()
        {
            RexNode Cast(SqlTypeName type) => _rex.makeAbstractCast(_types.createSqlType(SqlTypeName.VARCHAR),
                _rex.makeCall(_types.createSqlType(type), SqlStdOperatorTable.JSON_VALUE, java.util.Arrays.asList(Ref(2, SqlTypeName.VARCHAR), Str("$.n"))), false);

            CosmosRexShapes.IsJsonValue(CosmosRexShapes.StripRedundantTextCast(Cast(SqlTypeName.VARCHAR))).Should().BeTrue();
            CosmosRexShapes.IsJsonValue(CosmosRexShapes.StripRedundantTextCast(Cast(SqlTypeName.INTEGER))).Should().BeFalse();
            CosmosRexShapes.IsJsonValue(CosmosRexShapes.StripTextCast(Cast(SqlTypeName.INTEGER))).Should().BeTrue();
        }

        /// <remarks>
        /// Over a window that passes the array's end Calcite's answers an empty array, where the service's clips the
        /// window: <c>ARRAY_SLICE(ARRAY['k', 'v'], 1, 2)</c> is <c>[]</c> in Calcite and <c>["v"]</c> at the service.
        /// Over a negative start or length Calcite's fails, where the service's answers. So it is computed in process under
        /// every target, as a value and inside a condition.
        /// </remarks>
        [Fact]
        public void ArraySliceIsComputedInProcess()
        {
            CanTranslate(Translator(), Call(SqlLibraryOperators.ARRAY_SLICE, Ref(2, SqlTypeName.ANY), Num(1), Num(2))).Should().BeFalse();

            var held = _rex.makeInputRef(_types.createArrayType(_types.createSqlType(SqlTypeName.VARCHAR), -1), 2);
            var slice = Call(SqlLibraryOperators.ARRAY_SLICE, held, Num(1), Num(5));
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var asked in new[] { slice, Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.CARDINALITY, slice), Num(2)) })
                    CanTranslate(For(target), asked).Should().BeFalse($"{asked} under {target}");
        }

        /// <remarks>
        /// SQL's <c>SUBSTRING</c> really does count from one, so its adjustment stays. Pinned beside
        /// the slice so the two are not taken for the same question again.
        /// </remarks>
        [Fact]
        public void SubstringIsStillShifted()
        {
            Declared(StringsOf(JsonCharacterBand.None)).Translate(Call(SqlStdOperatorTable.SUBSTRING, Ref(0, SqlTypeName.VARCHAR), Num(1), Num(3)))
                .Should().Be("SUBSTRING(c.name, (@p0 - 1), @p1)");
        }

        /// <remarks>
        /// Calcite clips a window that starts before the string — <c>SUBSTRING('abc' FROM 0 FOR 2)</c> is <c>'a'</c> — and
        /// the service answers a negative start with the empty string, projected on both targets and against
        /// <c>''</c> in a <c>WHERE</c> on Azure for nothing but the empty string. So a start not proved at least one is
        /// written with the clip: from 0, for <c>start + length - 1</c> and no less than 0. A literal start of one or
        /// more is shifted alone. A start S gathers nothing of, a parameter, or reads through a reader no row of
        /// <c>SUBSTRING</c> was measured through, a <c>POSITION</c>'s <c>typed:INTEGER</c>, leaves the call no image, and
        /// it is computed in process, as S's image rule leaves it.
        /// </remarks>
        [Fact]
        public void ASubstringStartNotProvedAtLeastOneIsClippedAsCalciteClipsIt()
        {
            var t = Declared(StringsOf(JsonCharacterBand.None));
            var zero = t.Translate(Call(SqlStdOperatorTable.SUBSTRING, Ref(0, SqlTypeName.VARCHAR), Num(0), Num(2)));
            zero.Should().Be("SUBSTRING(c.name, (@p0 < 1 ? 0 : (@p0 - 1)), (@p0 < 1 ? (((@p0 + @p1) < 1) ? 0 : ((@p0 + @p1) - 1)) : @p1))",
                "the start and the length are written once each and read where the clip needs them");
            _parameters.Parameters.Select(p => p.Value).Should().Equal(0L, 2L);

            var parameter = _rex.makeDynamicParam(_types.createSqlType(SqlTypeName.INTEGER), 0);
            CanTranslate(Declared(StringsOf(JsonCharacterBand.None)), Call(SqlStdOperatorTable.SUBSTRING, Ref(0, SqlTypeName.VARCHAR), parameter, Num(2)))
                .Should().BeFalse("a parameter is no value S gathers until it is bound");
            CanTranslate(Declared(StringsOf(JsonCharacterBand.None)), Call(SqlStdOperatorTable.SUBSTRING, Ref(0, SqlTypeName.VARCHAR), Num(1), parameter))
                .Should().BeFalse("nor as the last operand, which leaves the gathering short of the call's arity");

            var position = Call(SqlStdOperatorTable.POSITION, Str("x"), Ref(0, SqlTypeName.VARCHAR));
            CanTranslate(Declared(StringsOf(JsonCharacterBand.None)), Call(SqlStdOperatorTable.SUBSTRING, Ref(0, SqlTypeName.VARCHAR), position, Num(2)))
                .Should().BeFalse("a POSITION is read through typed:INTEGER, which no row of SUBSTRING was measured through");
        }

        [Fact]
        public void TheSetFunctionsMapFromTheirSqlCounterparts()
        {
            Translate(Call(SqlLibraryOperators.ARRAY_CONCAT, Ref(2, SqlTypeName.ANY), Ref(2, SqlTypeName.ANY)))
                .Should().Be("ARRAY_CONCAT(c, c)");

            Translate(Call(SqlLibraryOperators.ARRAY_UNION, Ref(2, SqlTypeName.ANY), Ref(2, SqlTypeName.ANY)))
                .Should().Be("SETUNION(c, c)");
        }

        /// <remarks>
        /// Calcite's intersection keeps the first array's order and its element of two equal, where the service's keeps the
        /// shorter array's: over <c>["c", "a", "b"]</c> and <c>["b", "a"]</c> Calcite answers <c>["a", "b"]</c> and the
        /// service <c>["b", "a"]</c>. So it is computed in process under every target, as a value and inside a condition.
        /// </remarks>
        [Fact]
        public void ArrayIntersectIsComputedInProcess()
        {
            var held = _rex.makeInputRef(_types.createArrayType(_types.createSqlType(SqlTypeName.VARCHAR), -1), 2);
            var intersection = Call(SqlLibraryOperators.ARRAY_INTERSECT, held, held);
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var asked in new[] { intersection, Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.CARDINALITY, intersection), Num(1)) })
                    CanTranslate(For(target), asked).Should().BeFalse($"{asked} under {target}");
        }

        /// <remarks>
        /// The emulator prints an integer written in [2^63, 2^64) as its double in the arrays these compute, and compares it
        /// as its double in the set function, where the document holds it as written
        /// (<see cref="Measurements.CosmosStoredValueMeasurementTests"/>). So they are refused for an emulator's container,
        /// as a value and inside a condition, and translate for Azure's. <c>ARRAY_INTERSECT</c> and <c>ARRAY_SLICE</c> are
        /// refused for both (<see cref="ArrayIntersectIsComputedInProcess"/>, <see cref="ArraySliceIsComputedInProcess"/>).
        /// </remarks>
        [Fact]
        public void TheArrayFunctionsAreComputedInProcessUnderTheEmulatorAlone()
        {
            var held = _rex.makeInputRef(_types.createArrayType(_types.createSqlType(SqlTypeName.VARCHAR), -1), 2);
            RexNode[] arrays =
            [
                Call(SqlLibraryOperators.ARRAY_CONCAT, held, held),
                Call(SqlLibraryOperators.ARRAY_UNION, held, held),
            ];

            foreach (var array in arrays)
                foreach (var asked in new[] { array, Call(SqlStdOperatorTable.EQUALS, Call(SqlStdOperatorTable.CARDINALITY, array), Num(1)) })
                {
                    var act = () => For(CosmosServiceTarget.Emulator).Translate(asked);
                    act.Should().Throw<CosmosTranslationException>(asked.ToString()).WithMessage("*computed in process under the emulator*");
                    CanTranslate(For(CosmosServiceTarget.Azure), asked).Should().BeTrue(asked.ToString());
                }
        }

        /// <remarks>
        /// The emulator compares such an integer as its double inside an array too: <c>c.tags = c.more</c> is true over
        /// <c>[9223372036854775808]</c> beside <c>[9223372036854775809]</c>, which Calcite holds apart
        /// (<see cref="Measurements.CosmosStoredValueMeasurementTests"/>). So a comparison of two arrays is refused for an
        /// emulator's container, in a condition and in a value, and the inequality translates for Azure's.
        /// </remarks>
        [Fact]
        public void AComparisonOfTwoArraysIsComputedInProcessUnderTheEmulatorAlone()
        {
            RexNode Held(string path) => _rex.makeCall(
                _types.createTypeWithNullability(_types.createArrayType(_types.createSqlType(SqlTypeName.BIGINT), -1), true),
                SqlStdOperatorTable.JSON_QUERY,
                Of(Ref(2, SqlTypeName.VARCHAR), Str(path),
                    _rex.makeFlag(SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL)));

            var unequal = Call(SqlStdOperatorTable.NOT_EQUALS, Held("$.tags"), Held("$.more"));
            var equal = Call(SqlStdOperatorTable.EQUALS, Held("$.tags"), Held("$.more"));
            var chosen = Call(SqlStdOperatorTable.CASE, unequal, Str("y"), Str("n"));

            foreach (var condition in new[] { unequal, equal })
            {
                var act = () => For(CosmosServiceTarget.Emulator).Translate(condition);
                act.Should().Throw<CosmosTranslationException>(condition.ToString()).WithMessage("*between arrays is computed in process under the emulator*");
            }

            var value = () => For(CosmosServiceTarget.Emulator).TranslateValue(chosen);
            value.Should().Throw<CosmosTranslationException>().WithMessage("*between arrays is computed in process under the emulator*");

            For(CosmosServiceTarget.Azure).Translate(unequal).Should().EndWith("(c.tags != c.more))");
            For(CosmosServiceTarget.Azure).TryTranslateValue(chosen, out _).Should().BeTrue();
        }

        /// <remarks>
        /// <para>
        /// Calcite's box keeps the collection's declared type, which the service does not see: <c>[1]</c> boxed as an
        /// <c>INTEGER ARRAY</c> and as a <c>BIGINT ARRAY</c> are unequal in Calcite and equal at the service, and a box
        /// written as the array beneath it is read back with no declared type. Nor is whether the box is null whether the
        /// collection is: Calcite fails every statement that boxes a collection whose type holds <c>ANY</c>, and a nested
        /// collection's box raises over a stored element that is neither null nor a collection. So a cast of an array, a
        /// multiset or a map to <c>VARIANT</c> is written under no target, and whatever holds the box is not sent either: the
        /// box alone in a value, boxed again, in a <c>COALESCE</c> or in a <c>CASE</c>, a null test of it, and every
        /// comparison of one, as a condition and in a value. A box of a number is still written as the number, and a null test of an array or a
        /// multiset with no box is still sent, as its <c>IS_ARRAY</c> guard.
        /// </para>
        /// <para>
        /// The comparisons: two boxes, by <c>&lt;&gt;</c>, by <c>=</c>, and by the <c>NOT IN</c> and the <c>IN</c> Calcite plans
        /// as two of them; the collection's box on one side alone, on the right and on the left, beside the box of a plain
        /// <c>JSON_QUERY</c> or of a number; each with the boxes boxed again as <c>VARIANT NOT NULL</c>, as Calcite writes a
        /// <c>COALESCE</c> of a box; two <c>COALESCE</c>s of boxes compared whole, as Calcite leaves them in a value, and one
        /// beside a number's box; the box of a <c>CASE</c> whose arm holds a box, as Calcite writes a <c>COALESCE</c> over a
        /// <c>CASE</c>; and the box of a <c>COALESCE</c> of two boxes, as Calcite writes a <c>COALESCE</c> nested in another.
        /// The null tests: <c>IS NOT NULL</c> and <c>IS NULL</c> of the box, and <c>IS NOT NULL</c> of the box boxed again.
        /// </para>
        /// </remarks>
        [Fact]
        public void ACollectionInAVariantBoxIsComputedInProcess()
        {
            RexNode Held(org.apache.calcite.rel.type.RelDataType type, string path) => _rex.makeCall(
                _types.createTypeWithNullability(type, true),
                SqlStdOperatorTable.JSON_QUERY,
                Of(Ref(2, SqlTypeName.VARCHAR), Str(path),
                    _rex.makeFlag(SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL)));

            RexNode Boxed(RexNode node) => _rex.makeCast(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARIANT), true), node);
            RexNode Coalesced(RexNode box, RexNode fallback) => Call(SqlStdOperatorTable.CASE, Call(SqlStdOperatorTable.IS_NOT_NULL, box), VariantCast(box), fallback);

            var fragment = Boxed(_rex.makeCall(SqlStdOperatorTable.JSON_QUERY,
                Ref(2, SqlTypeName.VARCHAR), Str("$.more"),
                _rex.makeFlag(SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY),
                _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL),
                _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL)));
            RexNode[] otherBoxes = [fragment, VariantCast(Num(1))];
            var known = Call(SqlStdOperatorTable.IS_NOT_NULL, Held(_types.createArrayType(_types.createSqlType(SqlTypeName.VARCHAR), -1), "$.id"));
            var none = _rex.makeNullLiteral(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARIANT), true));
            SqlOperator[] comparisons = [SqlStdOperatorTable.NOT_EQUALS, SqlStdOperatorTable.EQUALS];

            org.apache.calcite.rel.type.RelDataType TypeOf(SqlTypeName element) => _types.createSqlType(element);
            (org.apache.calcite.rel.type.RelDataType Tags, org.apache.calcite.rel.type.RelDataType More)[] collections =
            [
                .. new[] { SqlTypeName.INTEGER, SqlTypeName.BIGINT, SqlTypeName.DOUBLE, SqlTypeName.VARCHAR, SqlTypeName.BOOLEAN, SqlTypeName.ANY }
                    .Select(element => (_types.createArrayType(TypeOf(element), -1), _types.createArrayType(TypeOf(SqlTypeName.BIGINT), -1))),
                (_types.createArrayType(_types.createArrayType(TypeOf(SqlTypeName.INTEGER), -1), -1), _types.createArrayType(_types.createArrayType(TypeOf(SqlTypeName.BIGINT), -1), -1)),
                (_types.createMultisetType(TypeOf(SqlTypeName.INTEGER), -1), _types.createMultisetType(TypeOf(SqlTypeName.BIGINT), -1)),
                (_types.createMultisetType(TypeOf(SqlTypeName.ANY), -1), _types.createMultisetType(TypeOf(SqlTypeName.BIGINT), -1)),
                (_types.createMapType(TypeOf(SqlTypeName.VARCHAR), TypeOf(SqlTypeName.INTEGER)), _types.createMapType(TypeOf(SqlTypeName.VARCHAR), TypeOf(SqlTypeName.BIGINT))),
                (_types.createMapType(TypeOf(SqlTypeName.VARCHAR), TypeOf(SqlTypeName.ANY)), _types.createMapType(TypeOf(SqlTypeName.VARCHAR), TypeOf(SqlTypeName.BIGINT))),
            ];

            foreach (var (tagsType, moreType) in collections)
            {
                var tags = Boxed(Held(tagsType, "$.tags"));
                var more = Boxed(Held(moreType, "$.more"));
                var unequal = Call(SqlStdOperatorTable.NOT_EQUALS, tags, more);
                var notIn = Call(SqlStdOperatorTable.AND, unequal, Call(SqlStdOperatorTable.NOT_EQUALS, tags, Boxed(Held(moreType, "$.o"))));
                var equal = Call(SqlStdOperatorTable.EQUALS, tags, more);
                var isIn = Call(SqlStdOperatorTable.OR, equal, Call(SqlStdOperatorTable.EQUALS, tags, Boxed(Held(moreType, "$.o"))));
                var oneSided = comparisons.SelectMany(comparison => otherBoxes.SelectMany(other => new[] { Call(comparison, other, tags), Call(comparison, tags, other) }));
                var reboxed = comparisons.SelectMany(comparison => new[]
                {
                    Call(comparison, VariantCast(tags), VariantCast(more)),
                    Call(comparison, VariantCast(Num(1)), VariantCast(tags)),
                    Call(comparison, VariantCast(tags), VariantCast(Num(1))),
                });
                var wrapped = comparisons.SelectMany(comparison => new[]
                {
                    Call(comparison, Coalesced(tags, VariantCast(Num(1))), Coalesced(more, VariantCast(Num(2)))),
                    Call(comparison, Coalesced(tags, VariantCast(Num(1))), VariantCast(Num(1))),
                    Call(comparison, VariantCast(Call(SqlStdOperatorTable.CASE, known, tags, none)), VariantCast(Call(SqlStdOperatorTable.CASE, known, more, none))),
                    Call(comparison, VariantCast(Coalesced(tags, more)), VariantCast(Coalesced(more, tags))),
                });
                RexNode[] nullTests = [Call(SqlStdOperatorTable.IS_NOT_NULL, tags), Call(SqlStdOperatorTable.IS_NULL, tags), Call(SqlStdOperatorTable.IS_NOT_NULL, VariantCast(tags))];
                RexNode[] boxes = [tags, VariantCast(tags)];
                RexNode[] holders = [Coalesced(tags, VariantCast(Num(1))), Call(SqlStdOperatorTable.CASE, known, tags, more)];

                foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                {
                    foreach (var box in boxes)
                    {
                        var act = () => For(target).TranslateValue(box);
                        act.Should().Throw<CosmosTranslationException>($"{box} under {target}").WithMessage("*to VARIANT is computed in process*");
                    }

                    foreach (var holder in holders)
                        For(target).TryTranslateValue(holder, out _).Should().BeFalse($"{holder} under {target}");

                    foreach (var condition in new[] { unequal, notIn, equal, isIn }.Concat(oneSided).Concat(reboxed).Concat(wrapped).Concat(nullTests))
                    {
                        var act = () => For(target).Translate(condition);
                        act.Should().Throw<CosmosTranslationException>($"{condition} under {target}");
                        For(target).TryTranslateValue(Call(SqlStdOperatorTable.CASE, condition, Str("y"), Str("n")), out _).Should().BeFalse($"{condition} in a value under {target}");
                    }

                    For(target).TryTranslateValue(VariantCast(Num(1)), out _).Should().BeTrue($"a number's box is the number under {target}");

                    if (SqlTypeUtil.isCollection(tagsType))
                        For(target).Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, Held(tagsType, "$.tags"))).Should().Contain("IS_ARRAY(c.tags)", $"a null test of {tagsType} with no box is sent under {target}");
                }
            }
        }

        /// <remarks>
        /// Calcite has no <c>VARIANT</c> box for <c>ANY</c>, and fails every statement that boxes an <c>ANY</c> it computes
        /// (<i>Unexpected type ANY</i>): an element of an <c>ANY ARRAY</c> taken apart, a field typed <c>ANY</c>, an item of
        /// an <c>ANY ARRAY</c>. Written as the value beneath it, the box answered there: over <c>UNNEST</c> of an <c>ANY
        /// ARRAY</c>, <c>CAST(u.t AS VARIANT) IS NOT NULL</c> was sent as <c>(IS_DEFINED(t0) AND NOT IS_NULL(t0))</c> and
        /// <c>CAST(u.t AS VARIANT) = CAST(1 AS VARIANT)</c> as <c>(t0 = @p0)</c>. So under neither target is such a box
        /// written: alone, boxed again, tested for null, or compared with a number's box on either side, as a condition and in
        /// a value. The box of a value only the service computes, <c>StringToNumber</c>'s, typed <c>ANY</c> too, is still
        /// the value, beside a number's box and beside a promoted <c>VARIANT</c> column.
        /// </remarks>
        [Fact]
        public void AnAnyCalciteComputesInAVariantBoxIsComputedInProcess()
        {
            RexNode Boxed(RexNode node) => _rex.makeCast(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARIANT), true), node);

            var array = _rex.makeCall(_types.createTypeWithNullability(_types.createArrayType(_types.createSqlType(SqlTypeName.ANY), -1), true), SqlStdOperatorTable.JSON_QUERY,
                Of(Ref(2, SqlTypeName.VARCHAR), Str("$.tags"),
                    _rex.makeFlag(SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL)));
            RexNode[] values = [Ref(1, SqlTypeName.ANY), Call(SqlStdOperatorTable.ITEM, array, Num(1))];

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var value in values)
                {
                    var box = Boxed(value);
                    value.getType().getSqlTypeName().Should().Be(SqlTypeName.ANY);

                    foreach (var boxes in new[] { box, VariantCast(box) })
                    {
                        var act = () => For(target).TranslateValue(boxes);
                        act.Should().Throw<CosmosTranslationException>($"{boxes} under {target}").WithMessage("*to VARIANT is computed in process*");
                    }

                    RexNode[] conditions =
                    [
                        Call(SqlStdOperatorTable.IS_NOT_NULL, box),
                        Call(SqlStdOperatorTable.IS_NULL, box),
                        Call(SqlStdOperatorTable.IS_NOT_NULL, VariantCast(box)),
                        Call(SqlStdOperatorTable.EQUALS, box, VariantCast(Num(1))),
                        Call(SqlStdOperatorTable.EQUALS, VariantCast(Num(1)), box),
                        Call(SqlStdOperatorTable.NOT_EQUALS, box, VariantCast(Num(1))),
                        Call(SqlStdOperatorTable.NOT_EQUALS, VariantCast(Num(1)), box),
                    ];

                    foreach (var condition in conditions)
                    {
                        var act = () => For(target).Translate(condition);
                        act.Should().Throw<CosmosTranslationException>($"{condition} under {target}");
                        For(target).TryTranslateValue(Call(SqlStdOperatorTable.CASE, condition, Str("y"), Str("n")), out _).Should().BeFalse($"{condition} in a value under {target}");
                    }
                }

                var number = Call(CosmosOperators.StringToNumber, Str("1"));
                For(target).Translate(Call(SqlStdOperatorTable.EQUALS, Boxed(number), VariantCast(Num(1)))).Should().Be("(StringToNumber(@p0) = @p1)", $"the service's value is the only one under {target}");
                For(target).Translate(Call(SqlStdOperatorTable.EQUALS, Variant(0), Boxed(number))).Should().Be("(c.name = StringToNumber(@p0))", $"beside a promoted column under {target}");
            }
        }

        /// <remarks>
        /// The service orders no two arrays as Calcite compares two lists: under a declaration of two arrays,
        /// <c>CASE WHEN tags &lt; more</c> was sent, and over <c>["a","b"]</c> beside <c>["b","a"]</c> the service took
        /// the else arm where Calcite takes the then arm. So an ordering comparison of an array, of text or of numbers, with
        /// another or with a constant one, is refused under every target, in a value and in a condition, and the inequality
        /// still translates for Azure's.
        /// </remarks>
        [Fact]
        public void AnOrderingOfTwoArraysIsComputedInProcess()
        {
            RexNode Held(SqlTypeName element, RexNode document, string path) => _rex.makeCall(
                _types.createTypeWithNullability(_types.createArrayType(_types.createSqlType(element), -1), true),
                SqlStdOperatorTable.JSON_QUERY,
                Of(document, Str(path),
                    _rex.makeFlag(SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL),
                    _rex.makeFlag(SqlJsonQueryEmptyOrErrorBehavior.NULL)));

            CosmosRexTranslator Arrays(CosmosServiceTarget target)
            {
                _parameters = new CosmosParameterList();
                var declared = new[] { "tags", "more" }.Select(name => JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property(name), new JsonClaim.OfType(JsonType.Array))));
                var container = TestReasoning.Bind(new CosmosContainerMetadata("names").WithFacts(declared).WithServiceTarget(target));
                return TranslatorRendering.Translator(_rex, _fields, _parameters, container.Facts.Declared, null, container);
            }

            SqlOperator[] orderings = [SqlStdOperatorTable.LESS_THAN, SqlStdOperatorTable.LESS_THAN_OR_EQUAL, SqlStdOperatorTable.GREATER_THAN, SqlStdOperatorTable.GREATER_THAN_OR_EQUAL];

            foreach (var element in new[] { SqlTypeName.VARCHAR, SqlTypeName.BIGINT })
            {
                var tags = Held(element, Ref(2, SqlTypeName.VARCHAR), "$.tags");
                RexNode[] others = [Held(element, Ref(2, SqlTypeName.VARCHAR), "$.more"), Held(element, Str("[\"b\"]"), "$")];

                foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                    foreach (var ordering in orderings)
                        foreach (var other in others)
                        {
                            var compared = Call(ordering, tags, other);
                            CanTranslate(Arrays(target), compared).Should().BeFalse($"{compared} under {target}");
                            Arrays(target).TryTranslateValue(Call(SqlStdOperatorTable.CASE, compared, Str("y"), Str("n")), out _).Should().BeFalse($"{compared} in a value under {target}");
                        }

                Arrays(CosmosServiceTarget.Azure).TryTranslateValue(Call(SqlStdOperatorTable.CASE, Call(SqlStdOperatorTable.NOT_EQUALS, tags, others[0]), Str("y"), Str("n")), out _)
                    .Should().BeTrue($"the service's inequality of two {element} arrays is Calcite's");
            }
        }

        /// <summary>A translator over a container served by this target, its declaration empty.</summary>
        CosmosRexTranslator For(CosmosServiceTarget target)
        {
            _parameters = new CosmosParameterList();
            var container = TestReasoning.Bind(new CosmosContainerMetadata("names").WithServiceTarget(target));
            return TranslatorRendering.Translator(_rex, _fields, _parameters, container.Facts.Declared, null, container);
        }

        /// <remarks>
        /// Under its own name deliberately: regular expression dialects differ in ways a query
        /// cannot see, and the <c>LIKE</c> measurement is the argument for not quietly equating two.
        /// </remarks>
        [Fact]
        public void RegexMatchRendersUnderItsOwnName()
        {
            Translate(Call(CosmosOperators.RegexMatch, Ref(0, SqlTypeName.VARCHAR), Str("^Tr")))
                .Should().Be("REGEXMATCH(c.name, @p0)");

            Translate(Call(CosmosOperators.RegexMatch, Ref(0, SqlTypeName.VARCHAR), Str("^tr"), Str("i")))
                .Should().Be("REGEXMATCH(c.name, @p0, @p1)");
        }

        [Fact]
        public void TheJsonConversionsRender()
        {
            Translate(Call(CosmosOperators.ToStringFunction, Ref(1, SqlTypeName.ANY)))
                .Should().Be("ToString(c.price)");

            Translate(Call(CosmosOperators.StringToNumber, Str("42")))
                .Should().Be("StringToNumber(@p0)");

            Translate(Call(CosmosOperators.ObjectToArray, Ref(2, SqlTypeName.ANY)))
                .Should().Be("ObjectToArray(c)");
        }

        [Fact]
        public void CaseBecomesNestedTernary()
        {
            var cond = Call(SqlStdOperatorTable.GREATER_THAN, Ref(1, SqlTypeName.INTEGER), Num(5));
            Translate(Call(SqlStdOperatorTable.CASE, cond, Num(1), Num(0)))
                .Should().Be("((c.price > @p0) ? @p1 : @p2)");
        }

        // ── ITEM, which reaches into a value typed ANY ────────────────────────────

        [Fact]
        public void ItemBecomesAPathExtension()
        {
            Translate(Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Str("city")))
                .Should().Be("c.city");
        }

        [Fact]
        public void NestedItemChainsThePath()
        {
            var inner = Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Str("address"));
            Translate(Call(SqlStdOperatorTable.ITEM, inner, Str("city")))
                .Should().Be("c.address.city");
        }

        [Fact]
        public void ItemQuotesAwkwardPropertyNames()
        {
            Translate(Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Str("odd name")))
                .Should().Be("c[\"odd name\"]");
        }

        [Fact]
        public void ItemWithIntegerAccessorIndexesTheArrayFromTheServiceOrigin()
        {
            // SQL subscripts from one and Cosmos from zero. Passed through unchanged this read one
            // element early, and the differential corpus had no subscript in it to say so.
            Translate(Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Num(1)))
                .Should().Be("c[0]");

            Translate(Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Num(3)))
                .Should().Be("c[2]");
        }

        /// <remarks>
        /// A subscript below one names no element in SQL. Shifting it produces a negative subscript
        /// whose reading by the service has not been measured, so the operator is refused and Calcite
        /// answers it.
        /// </remarks>
        [Fact]
        public void ItemWithASubscriptBelowOneIsDeclined()
        {
            CanTranslate(Translator(), Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Num(0))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Num(-1))).Should().BeFalse();
        }

        // The translator also refuses ITEM whose base is not a path, since appending a segment
        // would emit nonsense such as "@p0.name". That guard is not exercised here: Calcite's own
        // SqlItemOperator.inferReturnType rejects such a call at construction, so the node cannot
        // be built to test against. The guard remains as defence against operand shapes Calcite
        // does admit.

        [Fact]
        public void ItemWithNonConstantAccessorIsDeclined()
        {
            var node = Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Ref(0, SqlTypeName.VARCHAR));
            CanTranslate(Translator(), node).Should().BeFalse();
        }

        /// <summary>
        /// BigQuery's <c>OFFSET</c>, <c>ORDINAL</c>, <c>SAFE_OFFSET</c> and <c>SAFE_ORDINAL</c> are never written as a
        /// subscript, at any index, as a value, a test or a column. They share <c>ITEM</c>'s kind, each at a base of its own,
        /// and each raises where a path reads undefined: over a value that is not an array, <c>OFFSET</c> and
        /// <c>ORDINAL</c> past either end, and <c>SAFE_OFFSET</c> at the array's length and one past it, whatever its flag
        /// says (<c>CosmosOperatorUniverseTests.AnItemOperatorsBaseAndSafetyAreItsOwn</c>).
        /// So each is computed in process. While every item call was written from one, <c>OFFSET(c, 1)</c> was <c>c[0]</c>,
        /// the element <c>OFFSET</c> names <c>0</c>. <c>ITEM</c> itself is still the path's subscript, from one.
        /// </summary>
        [Fact]
        public void AnOffsetIsNeverWrittenAsAnItem()
        {
            Translate(Call(SqlStdOperatorTable.ITEM, Ref(2, SqlTypeName.ANY), Num(1))).Should().Be("c[0]");

            foreach (var op in new[] { SqlLibraryOperators.OFFSET, SqlLibraryOperators.ORDINAL, SqlLibraryOperators.SAFE_OFFSET, SqlLibraryOperators.SAFE_ORDINAL })
                foreach (var index in new[] { 0, 1, 2 })
                {
                    var item = Call(op, Ref(2, SqlTypeName.ANY), Num(index));
                    Translator().Invoking(translator => translator.TranslateValue(item)).Should().Throw<CosmosTranslationException>()
                        .WithMessage($"{op.getName()} *computed in process.");
                    Translator().TryTranslateConjunct(Call(SqlStdOperatorTable.IS_NOT_NULL, item), out _).Should().BeFalse("{0} is no path to test", item);
                    Translator().TryTranslateProjection(item, out _, out _).Should().BeFalse("{0} is no path to project", item);
                }
        }

        /// <summary>
        /// <c>StringToArray</c> over a <c>JSON_VALUE</c> read as text is the service's function over the text, no path, so it
        /// is held to what every function over a rendering is: written where the container declares the path a string,
        /// whose text is the value the service hands the function, and refused where nothing does, since a stored number
        /// renders as text the service never sees. A <c>JSON_VALUE</c> with a <c>RETURNING</c> of another type is no
        /// rendering, so the call over it is written wherever that accessor is, with nothing declared. While any accessor
        /// beneath it was elided, the call was taken for an address and written past that check.
        /// </summary>
        [Fact]
        public void StringToArrayOverATextIsWrittenOnlyOverADeclaredString()
        {
            var text = _rex.makeCall(_types.createSqlType(SqlTypeName.VARCHAR), SqlStdOperatorTable.JSON_VALUE, java.util.Arrays.asList(Ref(2, SqlTypeName.VARCHAR), Str("$.name")));
            var parsed = Call(CosmosOperators.StringToArray, text);

            Declared(new JsonClaim.OfType(JsonType.String)).TranslateValue(parsed).Should().Be("StringToArray(c.name)");
            Translator().Invoking(translator => translator.TranslateValue(parsed)).Should().Throw<CosmosTranslationException>()
                .WithMessage("JSON_VALUE read as text is the rendering of the value at the path*");

            var typed = _rex.makeCall(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.INTEGER), true), SqlStdOperatorTable.JSON_VALUE, java.util.Arrays.asList(Ref(2, SqlTypeName.VARCHAR), Str("$.name")));
            var overTyped = Call(CosmosOperators.StringToArray, typed);

            Translator().TranslateValue(overTyped).Should().Be("StringToArray(c.name)", "a typed accessor is no rendering");
            Translator().Translate(Call(SqlStdOperatorTable.IS_NOT_NULL, overTyped))
                .Should().Be("(IS_DEFINED(StringToArray(c.name)) AND NOT IS_NULL(StringToArray(c.name)))", "a typed accessor is no rendering");
        }

        // ── Refusal ───────────────────────────────────────────────────────────────

        /// <remarks>
        /// Cosmos SUBSTRING is zero-based where SQL is one-based. Declining is correct until the
        /// offset adjustment is implemented and tested; approximating it would silently return
        /// wrong values.
        /// </remarks>
        [Fact]
        public void UnsupportedFunctionIsDeclined()
        {
            CanTranslate(Translator(), Call(SqlStdOperatorTable.INITCAP, Ref(0, SqlTypeName.VARCHAR))).Should().BeFalse();
        }

        [Fact]
        public void DecliningLeavesNoPartialExpression()
        {
            var t = Translator();
            t.TryTranslate(Call(SqlStdOperatorTable.INITCAP, Ref(0, SqlTypeName.VARCHAR)), out var expression).Should().BeFalse();
            expression.Should().BeNull();
        }

        // ── SEARCH expansion ──────────────────────────────────────────────────────

        /// <remarks>
        /// Calcite rewrites comparison chains and IN lists into SEARCH over a Sarg. Without
        /// expanding them first, ordinary range and set predicates would never push down.
        /// </remarks>
        [Fact]
        public void SearchIsExpandedRatherThanDeclined()
        {
            var node = _rex.makeIn(Ref(1, SqlTypeName.INTEGER), java.util.Arrays.asList(Num(1), Num(2), Num(3)));

            var t = Translator();
            t.TryTranslate(node, out var expression).Should().BeTrue();
            expression.Should().Contain("c.price");
        }

        /// <remarks>
        /// Calcite folds a null test into the range it sits beside: <c>x IS NULL OR x = 1</c> becomes
        /// <c>SEARCH(x, Sarg[1; NULL AS TRUE])</c>, which is true where <c>x</c> is null as the test was.
        /// It observes absence as the test does, and the split rule, which weakens the folded form as
        /// the planner hands it over, read it as strict. A <c>SEARCH</c> that answers unknown over a
        /// null, which is what an <c>IN</c> builds, is the comparisons it stands for.
        /// </remarks>
        [Fact]
        public void ASearchThatDecidesNullObservesAbsence()
        {
            var price = _rex.makeInputRef(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.INTEGER), true), 1);

            var folded = new RexSimplify(_rex, org.apache.calcite.plan.RelOptPredicateList.EMPTY, RexUtil.EXECUTOR).simplifyUnknownAs(
                Call(SqlStdOperatorTable.OR, Call(SqlStdOperatorTable.IS_NULL, price), Call(SqlStdOperatorTable.EQUALS, price, Num(1))),
                RexUnknownAs.UNKNOWN);

            folded.getKind().name().Should().Be("SEARCH", "Calcite folds the null test into the range: " + folded);
            CosmosRexTranslator.ObservesAbsence(folded).Should().BeTrue();

            CosmosRexTranslator.ObservesAbsence(_rex.makeIn(price, java.util.Arrays.asList(Num(1), Num(2)))).Should().BeFalse();
        }

        // ── Equality against text, through a cast ─────────────────────────────────

        RexNode Any(int index) => _rex.makeInputRef(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.ANY), true), index);

        RexNode Cast(RexNode operand, SqlTypeName type) => _rex.makeAbstractCast(_types.createSqlType(type), operand, false);

        RexNode EqText(RexNode left, string text) => Call(SqlStdOperatorTable.EQUALS, left, Str(text));

        /// <summary>
        /// The one shape in which a cast over a document value is dropped.
        /// </summary>
        /// <remarks>
        /// A view can only give a column a SQL type by wrapping the document access in a cast, and a
        /// cast is otherwise opaque — so a predicate over a typed view column reads the container
        /// whole. This shape is exempt because the two forms select the same documents: Calcite renders
        /// the stored value as text and compares, a stored string renders as itself, and no other JSON
        /// value renders as text this restrictive.
        /// </remarks>
        [Fact]
        public void EqualityAgainstTextDropsTheCast()
        {
            Translate(EqText(Cast(Any(0), SqlTypeName.VARCHAR), "bikes")).Should().Be("(c.name = @p0)");
        }

        [Fact]
        public void TheCastIsDroppedWhicheverSideItIsOn()
        {
            Translate(Call(SqlStdOperatorTable.EQUALS, Str("bikes"), Cast(Any(0), SqlTypeName.VARCHAR)))
                .Should().Be("(@p0 = c.name)");
        }

        /// <summary>
        /// Text some other JSON value renders as, which is where dropping the cast would lose rows.
        /// </summary>
        /// <remarks>
        /// Measured, not supposed. Against the differential container, <c>= '30'</c> matches the
        /// document storing the <em>number</em> 30 and <c>= 'true'</c> the one storing the boolean, and
        /// the service's comparison matches neither. Each of these is a row that would have gone
        /// missing.
        /// </remarks>
        [Fact]
        public void EqualityAgainstAmbiguousTextKeepsTheCast()
        {
            foreach (var text in new[] { "30", "-4", "30.7", "1e3", " 30 ", "true", "TRUE", "false", "null", "[bikes]", "{\"v\":1}", "\"bikes\"" })
                CanTranslate(Translator(), EqText(Cast(Any(0), SqlTypeName.VARCHAR), text))
                    .Should().BeFalse("'{0}' is text some other value renders as", text);
        }

        /// <remarks>
        /// The argument is about equality against a constant and does not carry to another operator, so
        /// nothing else looks through a cast.
        /// </remarks>
        [Fact]
        public void OnlyEqualityDropsTheCast()
        {
            CanTranslate(Translator(), Call(SqlStdOperatorTable.GREATER_THAN, Cast(Any(0), SqlTypeName.VARCHAR), Str("bikes"))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.NOT_EQUALS, Cast(Any(0), SqlTypeName.VARCHAR), Str("bikes"))).Should().BeFalse();
            CanTranslate(Translator(), Call(SqlStdOperatorTable.UPPER, Cast(Any(0), SqlTypeName.VARCHAR))).Should().BeFalse();
            CanTranslate(Translator(), Cast(Any(0), SqlTypeName.VARCHAR)).Should().BeFalse();
        }

        /// <remarks>
        /// A cast to a number converts rather than renders — Calcite turns both <c>"30"</c> and
        /// <c>30.7</c> into 30 and the service compares neither as 30 — so there is no equivalent form
        /// and the operator is declined.
        /// </remarks>
        [Fact]
        public void EqualityThroughANumericCastKeepsTheCast()
        {
            CanTranslate(Translator(), Call(SqlStdOperatorTable.EQUALS, Cast(Any(1), SqlTypeName.INTEGER), Num(30))).Should().BeFalse();
        }

        /// <remarks>
        /// Dropping a cast reinterprets an untyped document value; it does not convert one that already
        /// has a type. Over the <c>VARCHAR</c> ordinal the cast is Calcite's own conversion and stays.
        /// </remarks>
        [Fact]
        public void EqualityThroughACastOverATypedColumnKeepsTheCast()
        {
            CanTranslate(Translator(), EqText(Cast(Ref(0, SqlTypeName.VARCHAR), SqlTypeName.VARCHAR), "bikes")).Should().BeFalse();
        }

        // ── A promoted VARIANT partition-key column (ikvmnet/calcite-cosmos#163) ───────

        RexNode Variant(int index) => _rex.makeInputRef(_types.createTypeWithNullability(_types.createSqlType(SqlTypeName.VARIANT), true), index);

        RexNode VariantCast(RexNode operand) => _rex.makeAbstractCast(_types.createSqlType(SqlTypeName.VARIANT), operand, false);

        /// <remarks>
        /// A promoted declared-path column is typed <c>VARIANT</c>, so an equality against it coerces
        /// the literal to <c>CAST(… AS VARIANT)</c> where an <c>ANY</c> column left it bare. The box
        /// carries the value — the service compares the raw document value against it — and the rendered
        /// statement is the one the <c>ANY</c> column produced, <c>c.name = @p0</c>. See
        /// <c>CosmosRexShapes.StripVariantCoercion</c> and the <c>VARIANT</c> arm of
        /// <c>WriteCast</c>.
        /// </remarks>
        [Fact]
        public void EqualityOverAVariantColumnRendersAgainstTheRawValue()
        {
            Translate(Call(SqlStdOperatorTable.EQUALS, Variant(0), VariantCast(Str("bikes"))))
                .Should().Be("(c.name = @p0)");
            Translate(Call(SqlStdOperatorTable.EQUALS, VariantCast(Str("bikes")), Variant(0)))
                .Should().Be("(@p0 = c.name)");
        }

        /// <remarks>
        /// The rendered-text rule holds for a <c>VARIANT</c> column too. An <em>explicit</em>
        /// <c>CAST(pk AS VARCHAR)</c> renders the value as text, and against text some other JSON value
        /// renders as — <c>'30'</c> for the number 30 — dropping the cast would push an equality the
        /// service does not make, so it is declined; unambiguous text still drops the cast. This is the
        /// case the raw-value coercion above must not be mistaken for.
        /// </remarks>
        [Fact]
        public void EqualityThroughAnExplicitTextCastOverAVariantColumnFollowsTheSameRule()
        {
            CanTranslate(Translator(), EqText(Cast(Variant(0), SqlTypeName.VARCHAR), "30")).Should().BeFalse();
            Translate(EqText(Cast(Variant(0), SqlTypeName.VARCHAR), "bikes")).Should().Be("(c.name = @p0)");
        }

        /// <remarks>
        /// <c>LIKE</c> over a <c>VARIANT</c> column is over the raw path, as it was over the bare
        /// <c>ANY</c> column: the coercion to <c>VARCHAR</c> the operator forces is unwrapped and the
        /// prefix pushes as <c>STARTSWITH</c>, the case-folded suffix as <c>ENDSWITH</c>, needing no
        /// rendering guard. See <c>CosmosRexTranslator.StripTextCoercion</c>. The case fold is not:
        /// its rows were read through the text, a <c>VARCHAR</c> column and the text cast to
        /// <c>VARCHAR</c>, not through a <c>VARIANT</c> column cast to text, which casts a number to
        /// null where the service's fold is undefined, so S has no image of it and it stays in process
        /// however the path is declared.
        /// </remarks>
        [Fact]
        public void LikeOverAVariantColumnPushesOverTheRawPath()
        {
            Translate(Call(SqlStdOperatorTable.LIKE, Cast(Variant(0), SqlTypeName.VARCHAR), Str("bi%")))
                .Should().Be("STARTSWITH(c.name, @p0)");

            var fold = Call(SqlStdOperatorTable.LIKE, Call(SqlStdOperatorTable.UPPER, Cast(Variant(0), SqlTypeName.VARCHAR)), Str("%KES"));
            CanTranslate(Declared(new JsonClaim.Characters(JsonCharacterBand.None), new JsonClaim.OfType(JsonType.String, OrNull: true)), fold)
                .Should().BeFalse("no row of UPPER was read through a VARIANT column cast to text");
            CanTranslate(Translator(Ascii), fold).Should().BeFalse();
        }

    }

}
