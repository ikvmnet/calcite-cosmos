using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Facts;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// What the service is asked to order, planned: each site that asks <see cref="CosmosServiceOrder"/> — the sort, the
    /// extreme, the comparison — beside what the service accepts, the indexed path and the composite index.
    /// </summary>
    public partial class CosmosDeclaredFactPlanningTests
    {

        /// <summary>
        /// A container declaring the paths the order tests read: <c>s</c> a string of unknown characters, <c>a</c> one of a
        /// few below U+D800, <c>n</c> an integer, every one required; with the indexing policy given.
        /// </summary>
        static CosmosContainerMetadata Orderable(string[]? included = null, string[]? excluded = null, string[]? computed = null) =>
            TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }, null, included, excluded, computedProperties: computed))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
                    { "type": "object", "required": ["s", "a", "n", "x", "cp_lower", "cp_neg"],
                      "properties": { "s": { "type": "string" }, "a": { "enum": ["a", "b", "c"] }, "n": { "type": "integer" },
                                      "x": { "enum": ["p", "q"] }, "cp_lower": { "enum": ["p", "q"] }, "cp_neg": { "type": "integer" } } }
                    """)));

        static string Sent(string sql, CosmosContainerMetadata container) => Query(FindCosmos(PlanToCosmos(sql, container, out _)), container).Sql;

        /// <summary>
        /// What the reader of a statement checks as the rows arrive, or <c>null</c> where the plan proved everything.
        /// </summary>
        static CosmosOrderProgram? Program(string sql, CosmosContainerMetadata container) => Query(FindCosmos(PlanToCosmos(sql, container, out _)), container).Order;

        /// <summary>
        /// The statement as the converter renders it, its projection forced, which a statement whose rows the reader checks
        /// needs: the reader reads the values it checks from members of the rows the statement constructs.
        /// </summary>
        static string Converted(string sql, CosmosContainerMetadata container)
        {
            var cosmos = FindCosmos(PlanToCosmos(sql, container, out _));
            return Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosConverters.GenerateQuery(cosmos, cosmos.getCluster().getRexBuilder()).Query.Sql;
        }

        /// <summary>
        /// A sort over a path the indexing policy excludes stays in process, its order proved or not: measured on the probe
        /// account, the service answers it with a 400.
        /// </summary>
        [Fact]
        public void ASortOverAnExcludedPathStaysInProcess()
        {
            var excluding = Orderable(new[] { "/*" }, new[] { "/x/?" });

            Sent("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.x')""", excluding).Should().NotContain("ORDER BY");
            Sent("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.a')""", excluding).Should().EndWith("ORDER BY c.a ASC", "a path the policy indexes is the control");
        }

        /// <summary>
        /// So does one over <c>_etag</c>, whose characters the service states and which every policy it hands back
        /// excludes; its <c>MAX</c> pushes, an aggregate scanning where an <c>ORDER BY</c> is refused.
        /// </summary>
        [Fact]
        public void TheEntityTagIsExtremedAndNotSorted()
        {
            var container = Declared(false);

            Sent("""SELECT c."id" FROM items AS c ORDER BY c."_etag" FETCH NEXT 3 ROWS ONLY""", container).Should().NotContain("ORDER BY");
            Sent("""SELECT MAX(c."_etag") FROM items AS c""", container).Should().Contain("MAX(c._etag)");
        }

        /// <summary>
        /// A computed property orders only where an included path names it: measured on the probe account, one the
        /// policy does not name is a 400, as an excluded path is.
        /// </summary>
        [Fact]
        public void AnUnindexedComputedPropertyStaysInProcess()
        {
            var computing = Orderable(new[] { "/*", "/cp_lower/?" }, new string[0], new[] { "cp_lower", "cp_neg" });

            Sent("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.cp_lower')""", computing).Should().EndWith("ORDER BY c.cp_lower ASC");
            Sent("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.cp_neg' RETURNING INTEGER)""", computing).Should().NotContain("ORDER BY");
        }

        /// <summary>
        /// <c>MAX</c> of <c>id</c> pushes where a filter pins its characters, and where nothing does pushes anchored: the
        /// service's maximum of U+FFFF and U+1F600 is the second, Calcite's the first, so an answer at or above U+D800 is
        /// read again, in order, to the first anchor. Grouped, there is no one row to check, and it stays in process.
        /// </summary>
        [Fact]
        public void AnExtremeOfAnIdIsProvedByItsCharactersOrAnchored()
        {
            var container = Declared(false);

            Sent("""SELECT MAX(c."id") FROM items AS c""", container).Should().Contain("MAX(c.id)");
            var extreme = Program("""SELECT MAX(c."id") FROM items AS c""", container)!.Extremes.Should().ContainSingle().Subject;
            extreme.Anchor.Should().Be(CosmosOrderAnchor.Text);
            extreme.Reread.Should().Be("SELECT VALUE c.id FROM items c ORDER BY c.id DESC");
            extreme.Ordered.Should().BeTrue();

            Sent("""SELECT MAX(c."id") FROM items AS c WHERE c."id" IN ('a', 'b')""", container).Should().Contain("MAX(c.id)");
            Program("""SELECT MAX(c."id") FROM items AS c WHERE c."id" IN ('a', 'b')""", container).Should().BeNull();

            Sent("""SELECT JSON_VALUE(c."DOC", '$.category'), MAX(c."id") FROM items AS c GROUP BY JSON_VALUE(c."DOC", '$.category')""", container).Should().NotContain("MAX(");
        }

        /// <summary>
        /// An extreme of a declared integer pushes, which it did not while the argument's row type was what was asked:
        /// the service skips the absent path as Calcite skips the null.
        /// </summary>
        [Fact]
        public void AnExtremeOfADeclaredIntegerPushes()
        {
            Sent("""SELECT MIN(JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER)) FROM items AS c""", Orderable()).Should().Contain("MIN(c.n)");
        }

        /// <summary>
        /// A comparison of <c>id</c> with a literal pushes exactly, and with a parameter anchored: a parameter may be bound
        /// to any character, and the service compares strings by code point where Calcite compares them by UTF-16 code
        /// unit, so the reader sends it as it is where the value lies below U+D800 and weakened and rechecked otherwise.
        /// Under an <c>OR</c> too: a weaker comparison there makes a weaker conjunct, which the reader rechecks whole, the
        /// equality beside it read back from a member as the service answered it. Since 3B's switch the anchored form is the
        /// rendering graph's, whose recheck tree lists the disjuncts in the order of the form it proved.
        /// </summary>
        [Fact]
        public void AnIdComparesWithALiteralExactlyAndWithAParameterAnchored()
        {
            var container = Declared(false);

            Sent("""SELECT c."id" FROM items AS c WHERE c."id" > 'a'""", container).Should().Contain("c.id > @");
            Program("""SELECT c."id" FROM items AS c WHERE c."id" > 'a'""", container).Should().BeNull();

            var seek = PlanToCosmos("""SELECT c."id" FROM items AS c WHERE c."id" > ?""", container, out _);
            PlanText(seek).Should().NotContain("ClrCursorFilter", "the comparison is the service's, checked by the reader: " + PlanText(seek));

            var comparison = Query(FindCosmos(seek), container).Order!.Comparisons.Should().ContainSingle().Subject;
            comparison.Should().BeEquivalentTo(new { Operator = ">", Expression = "c.id", Exact = "(c.id > @p0)", Weakened = "(c.id >= @p1)", Guarded = "IS_STRING(c.id)", Member = "$c0" });

            var either = PlanToCosmos("""SELECT c."id" FROM items AS c WHERE c."id" > ? OR c."id" = 'x'""", container, out _);
            PlanText(either).Should().NotContain("ClrCursorFilter", "a disjunct is rechecked with its conjunct: " + PlanText(either));

            var recheck = Query(FindCosmos(either), container).Order!.Rechecks.Should().ContainSingle().Subject;
            recheck.Kind.Should().Be(Adapter.Sql.CosmosRecheckKind.Any);
            recheck.Operands.Select(o => o.Kind).Should().BeEquivalentTo([Adapter.Sql.CosmosRecheckKind.Comparison, Adapter.Sql.CosmosRecheckKind.Predicate]);
            recheck.Operands.Single(o => o.Kind == Adapter.Sql.CosmosRecheckKind.Predicate).Member.Should().Be("$b0", "the equality is selected to be read back");
        }

        /// <summary>
        /// The keyset chapter 9.5 recommends where <c>id</c> is unique only within a partition: an equality on the
        /// partition key beside the seek pushes whole, the seek and the sort checked as the rows arrive. The equality is
        /// sent with no test of its parameter's null since 3B's switch: the key, declared a string, never holds a JSON null,
        /// so the service keeps no document for a null bound to it, as Calcite keeps none.
        /// </summary>
        [Fact]
        public void AKeysetInsideOnePartitionPushesWhole()
        {
            var container = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/category" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""{ "type": "object", "properties": { "category": { "type": "string" } } }""")!));

            var seek = PlanToCosmos("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.category') = ? AND c."id" > ? ORDER BY c."id" FETCH NEXT 50 ROWS ONLY""", container, out _);

            PlanText(seek).Should().StartWith("CosmosToClrCursorConverter", "the whole statement is the service's: " + PlanText(seek));
            var query = Query(FindCosmos(seek), container);
            query.Sql.Should().Contain("((c.category = @p0) AND (c.id > @p1))").And.EndWith("ORDER BY c.id ASC OFFSET 0 LIMIT 50");
            query.Order!.Comparisons.Should().ContainSingle();
        }

        /// <summary>
        /// The seek past two keys chapter 9.5 recommends, over a partition key and an <c>id</c> whose characters nothing
        /// declares, selects each key the reader checks once, whichever check reads it: beneath its sort under the key's own
        /// member, which its comparisons are read from too, and without one under the first comparison's, which the equality
        /// is read from.
        /// </summary>
        [Fact]
        public void ASeekPastTwoKeysSelectsEachKeyOnce()
        {
            var index = new CosmosCompositeIndex(new[] { new CosmosCompositeIndexPath("/category", false), new CosmosCompositeIndexPath("/id", false) });
            var container = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/category" }, new[] { index }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""{ "type": "object", "required": ["category"], "properties": { "category": { "type": "string" } } }""")!));

            const string Category = """JSON_VALUE(c."DOC", '$.category')""";
            const string Seek = $"SELECT c.\"id\" FROM items AS c WHERE {Category} > ? OR ({Category} = ? AND c.\"id\" > ?)";

            var sorted = PlanToCosmos($"{Seek} ORDER BY {Category}, c.\"id\" FETCH NEXT 50 ROWS ONLY", container, out _);
            PlanText(sorted).Should().NotContain("ClrCursorFilter", "the seek is sent whole: " + PlanText(sorted)).And.NotContain("ClrCursorSort");
            var page = Query(FindCosmos(sorted), container);
            page.Sql.Should().EndWith("ORDER BY c.category ASC, c.id ASC OFFSET 0 LIMIT 50");
            page.Order!.Keys.Select(k => k.Member).Should().Equal("$k0", "$k1");
            page.Order.Comparisons.Select(c => (c.Expression, c.Member)).Distinct().Should().BeEquivalentTo([("c.category", "$k0"), ("c.id", "$k1")]);
            page.Sql.Should().Contain("\"$k0\": c.category, \"$k1\": c.id").And.NotContain("\"$c");

            var unsorted = PlanToCosmos(Seek, container, out _);
            PlanText(unsorted).Should().NotContain("ClrCursorFilter", "the seek is sent whole: " + PlanText(unsorted));
            var seek = Query(FindCosmos(unsorted), container);
            seek.Order!.Comparisons.Should().HaveCount(3);
            seek.Order.Comparisons.Select(c => (c.Expression, c.Member)).Distinct().Should().BeEquivalentTo([("c.category", "$c0"), ("c.id", "$c1")]);
            seek.Sql.Should().Contain("\"$c0\": c.category, \"$c1\": c.id").And.NotContain("\"$c2\"");
        }

        /// <summary>
        /// A comparison the reader may recheck is the rows the <c>WHERE</c> kept, one each: a grouping or a
        /// <c>DISTINCT</c> over it leaves none to recheck, and stays in process while the filter pushes.
        /// </summary>
        [Fact]
        public void AComparisonTheReaderRechecksIsNotGroupedAtTheService()
        {
            var container = Declared(false);

            Converted("""SELECT COUNT(*) FROM items AS c WHERE c."id" > ?""", container).Should().NotContain("COUNT(").And.Contain("c.id > @");
            Converted("""SELECT DISTINCT JSON_VALUE(c."DOC", '$.category') FROM items AS c WHERE c."id" > ?""", container).Should().NotContain("DISTINCT");
            Sent("""SELECT COUNT(*) FROM items AS c WHERE c."id" > 'a'""", container).Should().Contain("COUNT(1)", "against a literal the comparison is exact");
        }

        /// <summary>
        /// A key the filter pins orders nothing and is not written, which also keeps it out of the composite index
        /// question: <c>WHERE category = 'bikes' ORDER BY category, _ts DESC</c> is a sort on <c>_ts</c>, which needs
        /// none.
        /// </summary>
        [Fact]
        public void APinnedKeyIsNotWritten()
        {
            Sent("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.a') = 'a' ORDER BY JSON_VALUE(c."DOC", '$.a'), c."_ts" DESC""", Orderable())
                .Should().EndWith("ORDER BY c._ts DESC");
        }

        /// <summary>
        /// A key repeated is written once: the second ties wherever the first does, and Azure refuses
        /// <c>ORDER BY c.a, c.a</c> without a composite index.
        /// </summary>
        [Fact]
        public void ARepeatedKeyIsWrittenOnce()
        {
            Sent("""SELECT JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER) AS "x", JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER) AS "y" FROM items AS c ORDER BY 1, 2 DESC""", Orderable())
                .Should().EndWith("ORDER BY c.n ASC");
        }

        /// <summary>
        /// A text key whose characters nothing states pushes anchored, the reader checking each value for a unit at or
        /// above U+D800 and the statement selecting the key for it; one a domain keeps below U+D800 pushes proved, and is
        /// read as it comes.
        /// </summary>
        [Fact]
        public void ATextKeyOrdersByItsCharacters()
        {
            const string ByS = """SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.s')""";

            Sent(ByS, Orderable()).Should().Be("SELECT VALUE { \"id\": c.id, \"EXPR$1\": (IS_PRIMITIVE(c.s) ? c.s : null), \"$k0\": c.s } FROM items c ORDER BY c.s ASC");
            Program(ByS, Orderable())!.Keys.Should().Equal(new CosmosOrderedKey("$k0", CosmosOrderedKeyKind.Text, false, false, CosmosOrderAnchor.Text));

            Sent("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.a')""", Orderable()).Should().EndWith("ORDER BY c.a ASC");
            Program("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.a')""", Orderable()).Should().BeNull();
        }

        /// <summary>
        /// A container declaring the characters of <c>id</c> by a <c>pattern</c>, an identifier's; of <c>s</c> and
        /// <c>u</c> every character below U+D800, and of <c>w</c> the basic plane without the surrogates; and of
        /// <c>x</c> a string of any character.
        /// </summary>
        static CosmosContainerMetadata Patterned() =>
            TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
                    { "type": "object", "required": ["s", "u", "w", "x"],
                      "properties": { "id": { "type": "string", "pattern": "^[A-Za-z0-9_-]+$" },
                                      "s": { "type": "string", "pattern": "^[\\u0000-\\uD7FF]*$" },
                                      "u": { "type": "string", "pattern": "^[\\u0000-\\uD7FF]*$" },
                                      "w": { "type": "string", "pattern": "^[\\u0000-\\uD7FF\\uE000-\\uFFFF]*$" },
                                      "x": { "type": "string" } } }
                    """)!));

        /// <summary>
        /// An id whose characters a <c>pattern</c> declares orders at the service, and its page with it: the declaration
        /// is the proof, made when the plan is, and nothing is checked when the rows arrive.
        /// </summary>
        [Fact]
        public void AnIdDeclaredByAPatternOrdersAtTheService()
        {
            const string Page = """SELECT c."id" FROM items AS c ORDER BY c."id" OFFSET 40 ROWS FETCH NEXT 20 ROWS ONLY""";

            Sent(Page, Patterned()).Should().EndWith("ORDER BY c.id ASC OFFSET 40 LIMIT 20");
            Program(Page, Patterned()).Should().BeNull("the declaration proves it");
            Sent(Page, Declared(false)).Should().EndWith("ORDER BY c.id ASC OFFSET 40 LIMIT 20");
            Program(Page, Declared(false))!.Name.Should().Be("page", "an id nothing declares may hold any character, and its page is checked at its edges");
            Sent("""SELECT MAX(c."id") FROM items AS c""", Patterned()).Should().Contain("MAX(c.id)");
            Program("""SELECT MAX(c."id") FROM items AS c""", Patterned()).Should().BeNull();
        }

        /// <summary>
        /// And so does its keyset seek, the paging chapter 9 recommends: the parameter may hold any character, and against
        /// strings below U+D800 any character compares alike by code point and by code unit. Where nothing declares the
        /// characters the seek still pushes, anchored: the reader checks the parameter and the page's edges.
        /// </summary>
        [Fact]
        public void AnIdDeclaredByAPatternSeeksAtTheService()
        {
            const string Seek = """SELECT c."id" FROM items AS c WHERE c."id" > ? ORDER BY c."id" FETCH NEXT 20 ROWS ONLY""";

            var seek = PlanToCosmos(Seek, Patterned(), out _);
            PlanText(seek).Should().NotContain("ClrCursorFilter").And.NotContain("EnumerableSort").And.Contain("CosmosSort", "the whole statement is the service's: " + PlanText(seek));
            Query(FindCosmos(seek), Patterned()).Sql.Should().Contain("c.id > @").And.EndWith("ORDER BY c.id ASC OFFSET 0 LIMIT 20");
            Query(FindCosmos(seek), Patterned()).Order.Should().BeNull();

            var anchored = PlanToCosmos(Seek, Declared(false), out _);
            PlanText(anchored).Should().NotContain("ClrCursorFilter").And.Contain("order=[anchored]", "the whole statement is the service's, checked as it arrives: " + PlanText(anchored));
            var program = Query(FindCosmos(anchored), Declared(false)).Order!;
            program.Keys.Should().ContainSingle().Which.Anchor.Should().Be(CosmosOrderAnchor.Text);
            program.Comparisons.Should().ContainSingle();
            program.Unpaged.Should().NotContain("OFFSET");
        }

        /// <summary>
        /// A container declaring <c>id</c> a UUID in either case by a <c>pattern</c>, or, for the control, in lowercase
        /// alone.
        /// </summary>
        static CosmosContainerMetadata UuidIds(bool mixedCase) =>
            TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
                    "{ \"type\": \"object\", \"properties\": { \"id\": { \"type\": \"string\", \"pattern\": \""
                    + (mixedCase ? "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$" : "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")
                    + "\" } } }")!));

        /// <summary>
        /// An <c>id</c> declared a UUID in either case is ASCII, which is all its text order needs: its sort, its
        /// <c>MAX</c> and its keyset seek push proved when the plan is made, with nothing for the reader to check.
        /// </summary>
        /// <remarks>
        /// The pattern is no stored form — two spellings of one value, <c>a</c> and <c>A</c>, are no one spelling — so it
        /// is read for its characters alone, by the pattern reader.
        /// </remarks>
        [Fact]
        public void AnIdDeclaredAUuidInEitherCaseOrdersAsText()
        {
            var container = UuidIds(mixedCase: true);

            const string Page = """SELECT c."id" FROM items AS c ORDER BY c."id" FETCH NEXT 20 ROWS ONLY""";
            Sent(Page, container).Should().EndWith("ORDER BY c.id ASC OFFSET 0 LIMIT 20");
            Program(Page, container).Should().BeNull("the declaration proves the order");

            const string Extreme = """SELECT MAX(c."id") FROM items AS c""";
            Sent(Extreme, container).Should().Contain("MAX(c.id)");
            Program(Extreme, container).Should().BeNull("and the extreme");

            const string Seek = """SELECT c."id" FROM items AS c WHERE c."id" > ? ORDER BY c."id" FETCH NEXT 20 ROWS ONLY""";
            var seek = PlanToCosmos(Seek, container, out _);
            PlanText(seek).Should().StartWith("CosmosToClrCursorConverter", "the whole statement is the service's: " + PlanText(seek));
            Query(FindCosmos(seek), container).Sql.Should().Contain("(c.id > @").And.EndWith("ORDER BY c.id ASC OFFSET 0 LIMIT 20");
            Query(FindCosmos(seek), container).Order.Should().BeNull("and the seek, the parameter compared with ASCII alone");
        }

        /// <summary>
        /// But not its order as a UUID: only a stored form of one case proves that the text orders as the values do, and
        /// a mixed case spells one value two ways that order apart. The lowercase pattern is the control.
        /// </summary>
        [Fact]
        public void AnIdDeclaredAUuidInEitherCaseDoesNotOrderAsAUuid()
        {
            const string ByUuid = """SELECT CAST(c."id" AS UUID) AS "u" FROM items AS c ORDER BY 1""";

            var mixed = UuidIds(mixedCase: true);
            var refused = PlanToCosmos(ByUuid, mixed, out _);
            Query(FindCosmos(refused), mixed).Sql.Should().NotContain("ORDER BY", "no stored form proves the UUID order: " + PlanText(refused));
            PlanText(refused).Should().Contain("Sort", "the sort is Calcite's to make: " + PlanText(refused));

            var lower = UuidIds(mixedCase: false);
            Sent(ByUuid, lower).Should().EndWith("ORDER BY c.id ASC", "a canonical lowercase form proves it");
        }

        /// <summary>
        /// Two paths compare at the service unless one may hold a surrogate and the other a high unit: a path below U+D800
        /// compares alike against anything, and one of the basic plane against one of any character does not. A sort over
        /// the basic plane without the surrogates orders alike too, a high unit against a high unit being one comparison
        /// in both orders.
        /// </summary>
        [Fact]
        public void TwoDeclaredPathsCompareAtTheService()
        {
            Sent("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.s') < JSON_VALUE(c."DOC", '$.u')""", Patterned()).Should().Contain("c.s < c.u");
            Sent("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.s') < JSON_VALUE(c."DOC", '$.x')""", Patterned()).Should().Contain("c.s < c.x");
            Sent("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.w') < JSON_VALUE(c."DOC", '$.x')""", Patterned()).Should().NotContain("c.w < c.x");
            Sent("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.w')""", Patterned()).Should().EndWith("ORDER BY c.w ASC");
            Program("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.w')""", Patterned()).Should().BeNull();
            Program("""SELECT c."id" FROM items AS c ORDER BY JSON_VALUE(c."DOC", '$.x')""", Patterned())!.Keys.Single().Anchor.Should().Be(CosmosOrderAnchor.Text, "a string of any character is ordered anchored");
        }

        /// <summary>
        /// A container of three kinds whose <c>label</c> a <c>pattern</c> declares in each kind's branch: below U+D800 in
        /// <c>k1</c>, the basic plane without the surrogates in <c>k2</c>, and nothing in <c>k3</c>.
        /// </summary>
        static CosmosContainerMetadata Labelled() =>
            TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
                    { "type": "object", "required": ["kind", "label"],
                      "properties": { "kind": { "enum": ["k1", "k2", "k3"] }, "label": { "type": "string" } },
                      "oneOf": [
                        { "properties": { "kind": { "const": "k1" }, "label": { "pattern": "^[a-z]+$" } } },
                        { "properties": { "kind": { "const": "k2" }, "label": { "pattern": "^[\\u0000-\\uD7FF\\uE000-\\uFFFF]*$" } } },
                        { "properties": { "kind": { "const": "k3" } } } ] }
                    """)!));

        /// <summary>
        /// The characters a kind's branch declares hold where a filter picks the kind, and a filter picking two holds what
        /// either may: they are the theory's fact, split per kind and per arm and joined, and the sort reads it. A high
        /// unit against a high unit is one comparison in both orders, so two kinds of which one may hold U+E000 sort
        /// proved; one that may hold anything leaves the sort to be checked as the rows arrive.
        /// </summary>
        [Fact]
        public void AKindsCharactersHoldUnderTheFilterThatPicksIt()
        {
            const string Sort = """SELECT c."id" FROM items AS c WHERE {0} ORDER BY JSON_VALUE(c."DOC", '$.label')""";
            CosmosOrderProgram? Of(string where) => Program(string.Format(System.Globalization.CultureInfo.InvariantCulture, Sort, where), Labelled());

            Of("""JSON_VALUE(c."DOC", '$.kind') = 'k1'""").Should().BeNull("k1's labels hold nothing at or above U+D800");
            Of("""JSON_VALUE(c."DOC", '$.kind') IN ('k1', 'k2')""").Should().BeNull("neither kind's labels hold a surrogate");
            Of("""(JSON_VALUE(c."DOC", '$.kind') = 'k1' OR JSON_VALUE(c."DOC", '$.kind') = 'k2')""").Should().BeNull("per arm, as per kind");
            Of("""JSON_VALUE(c."DOC", '$.kind') IN ('k1', 'k3')""")!.Keys.Single().Anchor.Should().Be(CosmosOrderAnchor.Text, "k3's labels may hold any character");
        }

        /// <summary>
        /// A container whose <c>u</c> holds a planted stored form and whose <c>k</c> a string below U+0080, both required,
        /// with the composite index a sort by the two needs.
        /// </summary>
        static CosmosContainerMetadata Planted(CosmosRepresentation form)
        {
            var (u, k) = (JsonDocumentPath.Root.Property("u"), JsonDocumentPath.Root.Property("k"));
            var index = new CosmosCompositeIndex(new[] { new CosmosCompositeIndexPath("/u", false), new CosmosCompositeIndexPath("/k", false) });
            return TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }, new[] { index })).WithFacts(new[]
            {
                new JsonFact(u, new JsonClaim.Represents(form)), new JsonFact(u, new JsonClaim.Present()), new JsonFact(u, new JsonClaim.OfType(JsonType.String)),
                new JsonFact(u, new JsonClaim.Characters(JsonCharacterBand.None)),
                new JsonFact(k, new JsonClaim.Present()), new JsonFact(k, new JsonClaim.OfType(JsonType.String)), new JsonFact(k, new JsonClaim.Characters(JsonCharacterBand.None)),
            }.Select(JsonFactRule.Unconditional));
        }

        /// <summary>
        /// A sort keyed by a stored form's conversion moves beneath the projection that converts it, ordering the stored
        /// text, on the last key where the form keeps the order and not equality, and before another only where it keeps
        /// both: a form that spells one value two ways orders the two spellings apart, which Calcite ties for the next key
        /// to order. The form is planted by its two flags; no registered one keeps the order without equality.
        /// </summary>
        [Fact]
        public void AFormThatSpellsAValueTwoWaysIsSortedBeneathItsConversionOnTheLastKeyOnly()
        {
            var planted = Planted(new CosmosRepresentation("two-spellings-in-order", PreservesEquality: false, PreservesOrder: true));
            var registered = Planted(CosmosUuidForms.CanonicalLowerSortable);
            const string Last = """SELECT JSON_VALUE(c."DOC", '$.k') AS "k", CAST(JSON_VALUE(c."DOC", '$.u') AS UUID) AS "u" FROM items AS c ORDER BY 2 NULLS FIRST FETCH NEXT 2 ROWS ONLY""";
            const string Leading = """SELECT JSON_VALUE(c."DOC", '$.k') AS "k", CAST(JSON_VALUE(c."DOC", '$.u') AS UUID) AS "u" FROM items AS c ORDER BY 2 NULLS FIRST, 1 NULLS FIRST FETCH NEXT 2 ROWS ONLY""";

            Sent(Last, planted).Should().Contain("ORDER BY c.u ASC", "on the last key a finer order is one Calcite allows");
            Sent(Leading, planted).Should().NotContain("ORDER BY", "two spellings of one value would be ordered apart before the next key orders them");
            Sent(Leading, registered).Should().Contain("ORDER BY c.u ASC, c.k ASC", "one spelling a value ties both ways");
        }

        /// <summary>
        /// <c>id</c>, a field Calcite types <c>VARCHAR</c>, read raw through its column, is of the column's type, so its
        /// comparison with the accessor's text is a pair, sent as the two paths' comparison where the declarations prove it:
        /// here as the order differential's <c>orders_ascii</c> declares them, <c>id</c> an identifier and <c>e</c> an
        /// <c>enum</c> of strings below U+D800 free of U+0000, under both targets (DESIGN.md, <i>A raw value read through a
        /// column is of the column's type</i>).
        /// </summary>
        [Fact]
        public void ARawFieldComparedWithATextIsSentWhereTheDeclarationsProveIt()
        {
            var declared = Declaring("""
                { "type": "object", "required": ["e"],
                  "properties": { "id": { "type": "string", "pattern": "^[A-Za-z0-9_-]+$" }, "e": { "enum": ["a", "B", "é", "一"] } } }
                """);
            const string Compared = """SELECT c."id" FROM items AS c WHERE c."id" <= JSON_VALUE(c."DOC", '$.e')""";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = declared.WithServiceTarget(target);
                var best = PlanToCosmos(Compared, container, out _);
                PlanText(best).Should().NotContain("ClrCursorFilter", $"the comparison is sent under {target}: {PlanText(best)}").And.NotContain("$condition");
                Query(FindCosmos(best), container).Sql.Should().EndWith("WHERE (c.id <= c.e)", $"under {target}");
            }
        }

        /// <summary>
        /// Two typed accessors of one type compared are a pair parted by the value both read (3B): two <c>RETURNING BIGINT</c>
        /// readings of integers the declarations bound past an <c>INTEGER</c>'s range and within 2^53 of zero, and two
        /// <c>RETURNING DOUBLE</c> readings of fractions, are sent as the two paths' comparison under both targets, Calcite in
        /// process reading every document they allow; over integers no declaration bounds, two <c>RETURNING BIGINT</c>
        /// readings' equality is made in process, past 2^53 a whole number written with a point being read as its double,
        /// while two <c>RETURNING INTEGER</c> readings are sent, reading none past an <c>INTEGER</c>'s range, where Calcite
        /// fails and the service answers (DESIGN.md, <i>Two scalars are parted by the value both readings compare them by</i>).
        /// </summary>
        [Fact]
        public void TwoTypedAccessorsAreSentWhereEveryNumberTheyMayHoldCompares()
        {
            var pastAnInt = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": "integer", "minimum": 2147483648, "maximum": 9007199254740992 }, "m": { "type": "integer", "minimum": 2147483648, "maximum": 9007199254740992 } } }
                """);
            var fractions = Declaring("""
                { "type": "object", "required": ["n", "m"], "properties": { "n": { "enum": [0.5, 1.5, 2.25] }, "m": { "enum": [0.25, 1.5, 3.5] } } }
                """);
            var unbounded = Declaring("""
                { "type": "object", "required": ["n", "m"], "properties": { "n": { "type": "integer" }, "m": { "type": "integer" } } }
                """);
            string[] pastAnIntDocuments = ["""{"n":2147483648,"m":9007199254740992}""", """{"n":3000000000,"m":3000000000}""", """{"n":9007199254740992,"m":2147483648}"""];
            string[] fractionDocuments = ["""{"n":0.5,"m":0.25}""", """{"n":1.5,"m":1.5}""", """{"n":2.25,"m":3.5}"""];
            using var calcite = Measurements.MaterialisedTable.Open();
            foreach (var (type, op, declared, documents) in new[] { ("BIGINT", "<", pastAnInt, pastAnIntDocuments), ("BIGINT", "=", pastAnInt, pastAnIntDocuments), ("DOUBLE", ">=", fractions, fractionDocuments) })
            {
                Measurements.MaterialisedTable.Of(documents).Failure(calcite, $"JSON_VALUE(\"d\", '$.n' RETURNING {type}) {op} JSON_VALUE(\"d\", '$.m' RETURNING {type})")
                    .Should().BeNull($"Calcite reads every document {type} {op} is sent over");
                foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                {
                    var compared = $"""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.n' RETURNING {type}) {op} JSON_VALUE(c."DOC", '$.m' RETURNING {type})""";
                    var container = declared.WithServiceTarget(target);
                    var best = PlanToCosmos(compared, container, out _);
                    PlanText(best).Should().NotContain("ClrCursorFilter", $"{type} {op} is sent under {target}: {PlanText(best)}").And.NotContain("$condition");
                    Query(FindCosmos(best), container).Sql.Should().EndWith($"WHERE (c.n {op} c.m)", $"{type} {op} under {target}");
                }
            }

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var equal = """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.n' RETURNING BIGINT) = JSON_VALUE(c."DOC", '$.m' RETURNING BIGINT)""";
                PlanText(PlanToCosmos(equal, unbounded.WithServiceTarget(target), out _)).Should().Contain("ClrCursorFilter", $"over every integer under {target}");

                var integers = """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.n' RETURNING INTEGER) < JSON_VALUE(c."DOC", '$.m' RETURNING INTEGER)""";
                var plan = PlanToCosmos(integers, unbounded.WithServiceTarget(target), out _);
                PlanText(plan).Should().NotContain("ClrCursorFilter", $"INTEGER over every integer under {target}: {PlanText(plan)}");
                Query(FindCosmos(plan), unbounded.WithServiceTarget(target)).Sql.Should().EndWith("WHERE (c.n < c.m)", $"INTEGER over every integer under {target}");
            }
        }

        /// <summary>
        /// A <c>RETURNING</c> is read as the column of its type, which reads what the <c>RETURNING</c> does not box, so two
        /// typed accessors compared are sent though Calcite fails on every document the declaration allows, as the service
        /// returns it, a whole number as its digits: two <c>RETURNING BIGINT</c> over integers within an <c>INTEGER</c>'s
        /// range, two <c>RETURNING DOUBLE</c> over integers bounded within 2^53 of zero, two <c>RETURNING SMALLINT</c>, and
        /// one <c>RETURNING DOUBLE</c> of an integer compared with itself, under both targets (DESIGN.md, <i>Two scalars are
        /// parted by the value both readings compare them by</i>; <c>docs/23</c>, a filter Calcite fails on for every one;
        /// <c>TODO.md</c>, <i>The column reader has no reading of its own in the IR</i>).
        /// </summary>
        [Fact]
        public void TwoTypedAccessorsCalciteFailsOnForEveryDocumentAreSentAsTheirColumnsCompare()
        {
            var bounded = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": "integer", "minimum": -1000, "maximum": 1000 }, "m": { "type": "integer", "minimum": 0, "maximum": 9007199254740992 } } }
                """);
            var small = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": "integer", "minimum": -1000, "maximum": 1000 }, "m": { "type": "integer", "minimum": -1000, "maximum": 1000 } } }
                """);
            var integer = Declaring("""
                { "type": "object", "required": ["n", "m"], "properties": { "n": { "type": "integer" }, "m": { "type": "integer" } } }
                """);
            string[] boundedDocuments = ["""{"n":5,"m":7}""", """{"n":-1000,"m":9007199254740992}""", """{"n":1000,"m":0}""", """{"n":0,"m":3000000000}"""];
            string[] smallDocuments = ["""{"n":5,"m":7}""", """{"n":-1000,"m":1000}""", """{"n":0,"m":0}"""];
            string[] integerDocuments = ["""{"n":5,"m":7}""", """{"n":-7,"m":0}""", """{"n":9007199254740993,"m":1}"""];
            var cases = new[]
            {
                ("BIGINT", "<", "m", bounded, boundedDocuments),
                ("BIGINT", "=", "m", bounded, boundedDocuments),
                ("DOUBLE", ">=", "m", bounded, boundedDocuments),
                ("BIGINT", "=", "m", small, smallDocuments),
                ("SMALLINT", "<", "m", small, smallDocuments),
                ("DOUBLE", "=", "n", integer, integerDocuments),
            };
            using var calcite = Measurements.MaterialisedTable.Open();
            foreach (var (type, op, right, declared, documents) in cases)
            {
                var condition = $"JSON_VALUE({{d}}, '$.n' RETURNING {type}) {op} JSON_VALUE({{d}}, '$.{right}' RETURNING {type})";
                Measurements.MaterialisedTable.Of(documents).Values(calcite, condition.Replace("{d}", "\"d\""))
                    .Should().OnlyContain(v => v is System.Exception, $"Calcite fails on every document of {condition}");
                foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                {
                    var container = declared.WithServiceTarget(target);
                    var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {condition.Replace("{d}", "c.\"DOC\"")}""", container, out _);
                    PlanText(best).Should().NotContain("ClrCursorFilter", $"{condition} is sent under {target}: {PlanText(best)}").And.NotContain("$condition");
                    Query(FindCosmos(best), container).Sql.Should().EndWith($"WHERE (c.n {op} c.{right})", $"{condition} under {target}");
                }
            }
        }

        /// <summary>
        /// Two readings of an integer type compared where neither reads a number either property holds are made in process,
        /// where Calcite fails on every document: <c>RETURNING INTEGER</c> and the text cast to <c>INTEGER</c> over integers
        /// declared from 3,000,000,000 to 4,000,000,000, the text cast to <c>BIGINT</c> or <c>INTEGER</c> over an <c>enum</c>
        /// of fractions, and <c>RETURNING INTEGER</c> or <c>BIGINT</c> and the text casts to them over fractions an open bound
        /// at 0 holds, from 0 to 0.5 or from -0.5 to 0, no one of which has a whole double, as over an <c>enum</c> of such
        /// fractions, under both targets (DESIGN.md, <i>Two scalars are parted by the value both readings compare them by</i>).
        /// </summary>
        [Fact]
        public void TwoReadingsOfAnIntegerTypeAreMadeInProcessWhereNeitherReadsANumber()
        {
            var past = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": "integer", "minimum": 3000000000, "maximum": 4000000000 }, "m": { "type": "integer", "minimum": 3000000000, "maximum": 4000000000 } } }
                """);
            var fractions = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "enum": [0.5, 1.5, 0.1] }, "m": { "enum": [0.10000000000000001, 2.5, 0.5] } } }
                """);
            var aboveZero = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 0.5 }, "m": { "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 0.5 } } }
                """);
            var belowZero = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": "number", "exclusiveMinimum": -0.5, "exclusiveMaximum": 0 }, "m": { "type": "number", "exclusiveMinimum": -0.5, "exclusiveMaximum": 0 } } }
                """);
            var enumerated = Declaring("""
                { "type": "object", "required": ["n", "m"], "properties": { "n": { "enum": [0.25, 0.4] }, "m": { "enum": [-0.25, -0.4] } } }
                """);
            string[] besideZeroDocuments = ["""{"n":0.25,"m":0.4}""", """{"n":0.0001,"m":0.4999}""", """{"n":-0.25,"m":-0.4}""", """{"n":-0.4999,"m":-0.0001}""", """{"n":0.4,"m":-0.25}"""];
            var besideZero = new[] { "<", "=", "<>" }.SelectMany(op => new[] { "INTEGER", "BIGINT" }.SelectMany(type => new[]
            {
                $"JSON_VALUE({{d}}, '$.n' RETURNING {type}) {op} JSON_VALUE({{d}}, '$.m' RETURNING {type})",
                $"CAST(JSON_VALUE({{d}}, '$.n') AS {type}) {op} CAST(JSON_VALUE({{d}}, '$.m') AS {type})",
            })).ToList();
            using var calcite = Measurements.MaterialisedTable.Open();
            foreach (var condition in besideZero)
                Measurements.MaterialisedTable.Of(besideZeroDocuments).Values(calcite, condition.Replace("{d}", "\"d\""))
                    .Should().OnlyContain(v => v is System.Exception, $"Calcite fails on every document of {condition}");

            var cases = new[] { "<", "=", "<>" }.SelectMany(op => new[] { (past, $"JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) {op} JSON_VALUE(c.\"DOC\", '$.m' RETURNING INTEGER)") }
                .Concat(new[] { (past, "INTEGER"), (fractions, "INTEGER"), (fractions, "BIGINT") }
                    .Select(c => (c.Item1, $"CAST(JSON_VALUE(c.\"DOC\", '$.n') AS {c.Item2}) {op} CAST(JSON_VALUE(c.\"DOC\", '$.m') AS {c.Item2})"))))
                .Concat(besideZero.SelectMany(condition => new[] { aboveZero, belowZero, enumerated }.Select(declared => (declared, condition.Replace("{d}", "c.\"DOC\"")))));
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var (declared, condition) in cases)
                    PlanText(PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {condition}""", declared.WithServiceTarget(target), out _))
                        .Should().Contain("ClrCursorFilter", $"{condition} under {target}");
        }

        /// <summary>
        /// A side whose reading reads none of the numbers its property holds raises alone on every cell but one where the
        /// property is null or absent, which Calcite reads as unknown and the service keeps no document of, so where the
        /// property may be null or absent the comparison takes decision 2's box and is sent, the service answering the
        /// documents Calcite fails on: <c>RETURNING INTEGER</c> and the text cast to <c>INTEGER</c> of fractions declared
        /// from 0 to 0.5 against integers from 1 to 10, under <c>&lt;</c>, <c>=</c>, <c>&lt;&gt;</c> and <c>&gt;=</c> where
        /// the fraction may be absent and under <c>&lt;</c>, <c>=</c> and <c>&gt;=</c> where it may be null, under both
        /// targets, Calcite failing on every document holding a fraction and answering unknown on the rest; and made in
        /// process under each of the four where every document holds a fraction, Calcite failing on every one (DESIGN.md,
        /// <i>Two scalars are parted by the value both readings compare them by</i>; <c>docs/23</c>, comparing two paths'
        /// numbers).
        /// </summary>
        [Fact]
        public void TwoReadingsOfAnIntegerTypeAreSentWhereTheSideReadingNoNumberMayBeNullOrAbsent()
        {
            var required = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 0.5 }, "m": { "type": "integer", "minimum": 1, "maximum": 10 } } }
                """);
            var absent = Declaring("""
                { "type": "object", "required": ["m"],
                  "properties": { "n": { "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 0.5 }, "m": { "type": "integer", "minimum": 1, "maximum": 10 } } }
                """);
            var nullable = Declaring("""
                { "type": "object", "required": ["n", "m"],
                  "properties": { "n": { "type": ["number", "null"], "exclusiveMinimum": 0, "exclusiveMaximum": 0.5 }, "m": { "type": "integer", "minimum": 1, "maximum": 10 } } }
                """);
            string[] absentDocuments = ["""{"n":0.25,"m":5}""", """{"m":5}""", """{"n":0.4999,"m":10}"""];
            string[] nullDocuments = ["""{"n":0.25,"m":5}""", """{"n":null,"m":5}""", """{"n":0.4999,"m":10}"""];
            var readings = new[] { "JSON_VALUE({d}, '$.{p}' RETURNING INTEGER)", "CAST(JSON_VALUE({d}, '$.{p}') AS INTEGER)" };
            var cases = readings.SelectMany(reading => new[] { "<", "=", "<>", ">=" }.Select(op => (reading, op, absent, absentDocuments))
                .Concat(new[] { "<", "=", ">=" }.Select(op => (reading, op, nullable, nullDocuments))));
            using var calcite = Measurements.MaterialisedTable.Open();
            foreach (var (reading, op, declared, documents) in cases)
            {
                var condition = $"{reading.Replace("{p}", "n")} {op} {reading.Replace("{p}", "m")}";
                var values = Measurements.MaterialisedTable.Of(documents).Values(calcite, condition.Replace("{d}", "\"d\""));
                values.Where((v, i) => documents[i].Contains("\"n\":0")).Should().OnlyContain(v => v is System.Exception, $"Calcite fails on every document holding a fraction of {condition}");
                values.Where((v, i) => !documents[i].Contains("\"n\":0")).Should().ContainSingle().Which.Should().BeNull($"Calcite reads {condition} as unknown where the fraction is null or absent");
                foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                {
                    var container = declared.WithServiceTarget(target);
                    var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {condition.Replace("{d}", "c.\"DOC\"")}""", container, out _);
                    PlanText(best).Should().NotContain("ClrCursorFilter", $"{condition} is sent under {target}: {PlanText(best)}").And.NotContain("$condition");
                    Query(FindCosmos(best), container).Sql.Should().EndWith($"WHERE (c.n {(op == "<>" ? "!=" : op)} c.m)", $"{condition} under {target}");
                }
            }

            string[] requiredDocuments = ["""{"n":0.25,"m":5}""", """{"n":0.4999,"m":10}"""];
            foreach (var condition in readings.SelectMany(reading => new[] { "<", "=", "<>", ">=" }.Select(op => $"{reading.Replace("{p}", "n")} {op} {reading.Replace("{p}", "m")}")))
            {
                Measurements.MaterialisedTable.Of(requiredDocuments).Values(calcite, condition.Replace("{d}", "\"d\""))
                    .Should().OnlyContain(v => v is System.Exception, $"Calcite fails on every document of {condition}");
                foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                    PlanText(PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {condition.Replace("{d}", "c.\"DOC\"")}""", required.WithServiceTarget(target), out _))
                        .Should().Contain("ClrCursorFilter", $"{condition} where every document holds a fraction, under {target}");
            }
        }

    }

}
