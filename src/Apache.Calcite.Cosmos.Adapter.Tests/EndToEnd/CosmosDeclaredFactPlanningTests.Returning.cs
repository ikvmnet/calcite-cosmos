using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;

using FluentAssertions;
using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// What a declaration may conclude from a comparison through a typed <c>RETURNING</c>: what the path holds where the
    /// clause asserts its type, and only what a cast to a number would say where it parses.
    /// </summary>
    /// <remarks>
    /// <c>RETURNING DECIMAL</c> is the one that parses, and over a path declared a string it was read as the stored number
    /// and the filter rewritten to <c>FALSE</c>. Found by the review of the predicate oracle's gate, and reproduced on the
    /// emulator: over a container declared <c>{ body: string }</c> holding <c>"2"</c>, <c>" 2 "</c>, <c>"3"</c> and
    /// <c>"2.0"</c>, <c>= 2</c> returned nothing where Calcite returns three documents, and <c>&gt; 2</c> nothing where
    /// it returns one.
    /// </remarks>
    public partial class CosmosDeclaredFactPlanningTests
    {

        const string Bodies = """{ "type": "object", "properties": { "body": { "type": "string" } } }""";

        const string WholeBodies = """{ "type": "object", "properties": { "body": { "type": "integer" } } }""";

        const string Body = """JSON_VALUE(c."DOC", '$.body' RETURNING DECIMAL)""";

        /// <summary>
        /// Over a path declared a string, a comparison through <c>RETURNING DECIMAL</c> is no contradiction: it is
        /// rechecked in process over every string, above the path's presence, which is all S sends of a comparison
        /// through a parse (O7's listed loss until Stage 3's guarded spelling).
        /// </summary>
        [Theory]
        [InlineData("= 2")]
        [InlineData("> 2")]
        [InlineData("= 2.5")]
        public void ADecimalReturningOverADeclaredStringIsNoContradiction(string comparison)
        {
            var container = Declaring(Bodies);
            var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {Body} {comparison}""", container, out _);

            PlanText(best).Should().NotContain(KeepsNothing, "a stored \"2\" is 2 to the clause: " + PlanText(best));
            PlanText(best).Should().Contain("ClrCursorFilter", "and the comparison is Calcite's: " + PlanText(best));

            Query(FindCosmos(best), container).Sql.Should().EndWith("WHERE IS_DEFINED(c.body)",
                "a string passes to the recheck, the declaration saying nothing of a number");
        }

        /// <summary>
        /// The same through a view's column, which a host transposing the filter writes as the accessor; and the same
        /// over the partition key, where a literal 2 must not route to the partition named for the number.
        /// </summary>
        [Fact]
        public void ADecimalReturningIsNoClaimThroughAViewOrOnThePartitionKey()
        {
            var container = Declaring(Bodies);
            var view = PlanToCosmos($"""SELECT p."id" FROM (SELECT c."id", {Body} AS "B" FROM items AS c) AS p WHERE p."B" = 2""", container, out _);

            PlanText(view).Should().NotContain(KeepsNothing, PlanText(view));

            var keyed = Declaring("""{ "type": "object", "properties": { "ref": { "type": "string" } } }""");
            var routed = Query(FindCosmos(PlanToCosmos("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.ref' RETURNING DECIMAL) = 2""", keyed, out _)), keyed);

            routed.PartitionKeyValues.Should().BeNull("documents storing \"2\" live in the partition named for the string");
        }

        /// <summary>
        /// Over a path declared an integer, the parse is the integer, and the comparison is sent exactly: the service
        /// does all the narrowing, where the translator pushed its window beneath a recheck.
        /// </summary>
        [Fact]
        public void ADecimalReturningOverADeclaredIntegerIsSentExactly()
        {
            var container = Declaring(WholeBodies);
            var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {Body} = 2""", container, out _);
            var query = Query(FindCosmos(best), container);

            query.Sql.Should().Be("SELECT VALUE { \"id\": c.id } FROM items c WHERE (c.body = @p0)");
            query.Parameters.Select(p => p.Value?.ToString()).Should().Equal("2");
            PlanText(best).Should().NotContain("ClrCursorFilter", PlanText(best));
        }

        /// <summary>
        /// A literal cast down to a <c>DECIMAL</c> its whole digits do not fit raises in Calcite on every row, and the
        /// window it would have stated is no fact: over a path declared at most 10, <c>&gt; 50</c> is not rewritten to
        /// <c>FALSE</c>.
        /// </summary>
        /// <remarks>
        /// The comparison's common type would pass nineteen digits, so Calcite casts the literal to the clause's type,
        /// <c>CAST(50):DECIMAL(19, 18)</c>, which has one whole digit. Read as 50, the window said the path holds a number
        /// above 49, which the maximum contradicts, and the statement answered nothing where the engine raises whatever
        /// the data. Found by the review of the <c>RETURNING DECIMAL</c> fix.
        /// </remarks>
        [Fact]
        public void ALiteralCastDownToADecimalItDoesNotFitIsNoFact()
        {
            var container = Declaring("""{ "type": "object", "properties": { "body": { "type": "integer", "maximum": 10 } } }""");
            var best = PlanToCosmos("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.body' RETURNING DECIMAL(19, 18)) > 50""", container, out _);

            PlanText(best).Should().NotContain(KeepsNothing, "the engine raises rather than answering nothing: " + PlanText(best));
            Query(FindCosmos(best), container).Sql.Should().NotContain("c.body >", "and no bound is read from the literal");

            var fits = PlanToCosmos("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.body' RETURNING DECIMAL(19, 18)) > 5""", container, out _);
            Query(FindCosmos(fits), container).Sql.Should().Contain("c.body > @p0", "a literal the type holds still bounds");
        }

        /// <summary>
        /// A <c>RETURNING</c> that asserts its type is a claim about what the path holds, and a declared string
        /// contradicts it; but Calcite fails on every stored string, so the filter is not answered with no rows. It is
        /// planned as any filter is, and fails where Calcite fails.
        /// </summary>
        /// <remarks>
        /// Calcite raises on every stored string under <c>RETURNING INTEGER</c>, so the rows it answers for hold a
        /// number, and with the path declared a string there are none. The rewrite kept nothing here, answering where
        /// the engine raises; it no longer does. Where the path may be missing, a document without it answers UNKNOWN
        /// beside the strings' failure, so the comparison is sent and the service finds nothing. Where it is required
        /// every document fails, nothing is sent, and the comparison stays in Calcite, which fails on the first. The same
        /// holds of <c>RETURNING DOUBLE</c> (<c>docs/07</c>, 7.4).
        /// </remarks>
        [Theory]
        [InlineData("INTEGER")]
        [InlineData("DOUBLE")]
        public void AnAssertingReturningOverADeclaredStringFailsAsCalciteDoes(string type)
        {
            var compared = $"""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.body' RETURNING {type}) = 2""";

            var optional = Declaring(Bodies);
            var sent = PlanToCosmos(compared, optional, out _);
            PlanText(sent).Should().NotContain(KeepsNothing, $"RETURNING {type} fails on a stored string: " + PlanText(sent));
            PlanText(sent).Should().NotContain("ClrCursorFilter", PlanText(sent));
            Query(FindCosmos(sent), optional).Sql.Should().EndWith("WHERE (c.body = @p0)", "a document may lack body, and the service finds nothing");

            var required = Declaring("""{ "type": "object", "required": ["body"], "properties": { "body": { "type": "string" } } }""");
            var kept = PlanToCosmos(compared, required, out _);
            PlanText(kept).Should().NotContain(KeepsNothing, $"RETURNING {type} fails on every document: " + PlanText(kept));
            PlanText(kept).Should().Contain("ClrCursorFilter", "and the comparison is Calcite's, which fails as it does: " + PlanText(kept));
            Query(FindCosmos(kept), required).Sql.Should().Be("SELECT VALUE c FROM items c", "nothing of it is sent");
        }

        /// <summary>
        /// A comparison of two numbers <c>RETURNING DECIMAL</c> parses beside the negated comparison of the same two
        /// renderings is no contradiction: <c>" 2 "</c> and <c>2</c> are one number and two texts. The two print alike,
        /// Calcite's digest naming no call's type, and read as one opaque term they were <c>X AND NOT X</c>, a filter
        /// keeping rows made the empty relation.
        /// </summary>
        [Theory]
        [InlineData("""JSON_VALUE(c."DOC", '$.body' RETURNING DECIMAL) = JSON_VALUE(c."DOC", '$.n' RETURNING DECIMAL) AND NOT (JSON_VALUE(c."DOC", '$.body') = JSON_VALUE(c."DOC", '$.n'))""")]
        [InlineData("""NOT (JSON_VALUE(c."DOC", '$.body') = JSON_VALUE(c."DOC", '$.n')) AND JSON_VALUE(c."DOC", '$.body' RETURNING DECIMAL) = JSON_VALUE(c."DOC", '$.n' RETURNING DECIMAL)""")]
        public void TwoPredicatesThatPrintAlikeAreTwo(string where)
        {
            var container = Declaring(Bodies);
            var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {where}""", container, out _);

            PlanText(best).Should().NotContain(KeepsNothing, "a stored \" 2 \" beside a stored 2 is kept: " + PlanText(best));
        }

        /// <summary>
        /// <c>RETURNING ANY</c> written in a statement is Calcite's own accessor, null over an object or an array, and not
        /// the raw value the adapter's accessor re-typed <c>ANY</c> stands for: a null test of it stays Calcite's, and
        /// nothing of it is sent, no row reading it.
        /// </summary>
        [Theory]
        [InlineData("IS NULL")]
        [InlineData("IS NOT NULL")]
        public void AnAccessorReturningAnyIsNotTheRawValue(string test)
        {
            var container = Declaring("""{ "type": "object" }""");
            var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.a' RETURNING ANY) {test}""", container, out _);

            PlanText(best).Should().Contain("ClrCursorFilter", "the null test is Calcite's: " + PlanText(best));
            Query(FindCosmos(best), container).Sql.Should().Be("SELECT VALUE c FROM items c", "no row reads RETURNING ANY, so nothing of the test is sent");
        }

        /// <summary>
        /// Documents holding at <c>a</c> an object whose <c>k</c> is a number, null, absent, a string or an object, an array,
        /// an array of such an object, null and nothing, numbered by their <c>id</c> in order.
        /// </summary>
        static readonly string[] ThroughAny =
        [
            """{"id":"1","ref":"r","a":{"k":1}}""", """{"id":"2","ref":"r"}""", """{"id":"3","ref":"r","a":{"k":null}}""",
            """{"id":"4","ref":"r","a":{}}""", """{"id":"5","ref":"r","a":{"k":"x"}}""", """{"id":"6","ref":"r","a":[1]}""",
            """{"id":"7","ref":"r","a":null}""", """{"id":"8","ref":"r","a":{"k":{"m":1}}}""", """{"id":"9","ref":"r","a":[{"k":1}]}""",
        ];

        /// <summary>
        /// Nothing reads a path through <c>RETURNING ANY</c> written in a statement, which is null wherever the path holds a
        /// structure: a comparison of it, an item of it, an accessor over it and <c>JSON_QUERY</c> over it are Calcite's, and
        /// nothing of them is sent. Each answers as Calcite answers it in process, under both targets.
        /// </summary>
        [Theory]
        [InlineData("JSON_VALUE({d}, '$.a' RETURNING ANY) <> 'x'")]
        [InlineData("JSON_VALUE({d}, '$.a' RETURNING ANY)['k'] IS NULL")]
        [InlineData("JSON_VALUE({d}, '$.a' RETURNING ANY)['k'] IS NOT NULL")]
        [InlineData("JSON_VALUE({d}, '$.a' RETURNING ANY)['k'] = 'x'")]
        [InlineData("JSON_VALUE({d}, '$' RETURNING ANY)['a'] IS NULL")]
        [InlineData("JSON_VALUE(JSON_VALUE({d}, '$.a' RETURNING ANY), '$.k') IS NULL")]
        [InlineData("JSON_VALUE(JSON_VALUE({d}, '$' RETURNING ANY), '$.a') IS NOT NULL")]
        [InlineData("JSON_QUERY(JSON_VALUE({d}, '$' RETURNING ANY), '$.a') IS NULL")]
        [InlineData("JSON_QUERY(JSON_VALUE({d}, '$' RETURNING ANY), '$.a') IS NOT NULL")]
        public async Task NothingReadsAPathThroughAnAccessorReturningAny(string condition)
        {
            using var calcite = Measurements.MaterialisedTable.Open();
            var kept = Measurements.MaterialisedTable.Of(ThroughAny).Keeps(calcite, condition.Replace("{d}", "\"d\"")).Select(k => (k + 1).ToString(CultureInfo.InvariantCulture));
            var sql = $"""SELECT c."id" FROM items AS c WHERE {condition.Replace("{d}", "c.\"DOC\"")}""";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Declaring("""{ "type": "object" }""").WithServiceTarget(target);
                Query(FindCosmos(PlanToCosmos(sql, container, out _)), container).Sql.Should().Be("SELECT VALUE c FROM items c", $"nothing of it is sent under {target}");

                var (rows, raised, plan) = await Answer(sql, container, ThroughAny);
                raised.Should().BeNull(plan);
                rows.Should().BeEquivalentTo(kept, $"Calcite's rows under {target}: {plan}");
            }
        }

        /// <summary>
        /// A view's column of <c>RETURNING ANY</c> written in a statement is bound to no path, so a null test of it is
        /// Calcite's; and a projection of it is Calcite's, null where the path holds an array or an object, under both
        /// targets.
        /// </summary>
        [Fact]
        public async Task AColumnReturningAnyIsBoundToNoPath()
        {
            string[] documents =
            [
                """{"id":"1","ref":"r","a":"x"}""", """{"id":"2","ref":"r","a":30}""", """{"id":"3","ref":"r","a":{"k":1}}""",
                """{"id":"4","ref":"r","a":[1]}""", """{"id":"5","ref":"r","a":null}""", """{"id":"6","ref":"r"}""",
            ];
            using var calcite = Measurements.MaterialisedTable.Open();
            Measurements.MaterialisedTable.Of(documents).Values(calcite, "JSON_VALUE(\"d\", '$.a' RETURNING ANY)").Select(v => v is null)
                .Should().Equal(false, false, true, true, true, true);

            const string view = """SELECT p."id" FROM (SELECT c."id", JSON_VALUE(c."DOC", '$.a' RETURNING ANY) AS "A" FROM items AS c) AS p WHERE p."A" IS NULL""";
            const string projection = """SELECT c."id", JSON_VALUE(c."DOC", '$.a' RETURNING ANY) AS "A" FROM items AS c""";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Declaring("""{ "type": "object" }""").WithServiceTarget(target);
                var (rows, raised, plan) = await Answer(view, container, documents);
                raised.Should().BeNull(plan);
                rows.Should().BeEquivalentTo(["3", "4", "5", "6"], $"Calcite keeps every structure under {target}: {plan}");

                (rows, raised, plan) = await Answer(projection, container, documents);
                raised.Should().BeNull(plan);
                rows.Should().BeEquivalentTo(["1,x", "2,30", "3,", "4,", "5,", "6,"], $"and projects null over a structure under {target}: {plan}");
            }
        }

    }

}
