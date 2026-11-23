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
        /// equality beside it read back from a member as the service answered it.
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
            recheck.Operands.Select(o => o.Kind).Should().Equal(Adapter.Sql.CosmosRecheckKind.Comparison, Adapter.Sql.CosmosRecheckKind.Predicate);
            recheck.Operands[1].Member.Should().Be("$b0", "the equality is selected to be read back");
        }

        /// <summary>
        /// The keyset chapter 9.5 recommends where <c>id</c> is unique only within a partition: an equality on the
        /// partition key beside the seek pushes whole, the seek and the sort checked as the rows arrive.
        /// </summary>
        [Fact]
        public void AKeysetInsideOnePartitionPushesWhole()
        {
            var container = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/category" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""{ "type": "object", "properties": { "category": { "type": "string" } } }""")!));

            var seek = PlanToCosmos("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.category') = ? AND c."id" > ? ORDER BY c."id" FETCH NEXT 50 ROWS ONLY""", container, out _);

            PlanText(seek).Should().StartWith("CosmosToClrCursorConverter", "the whole statement is the service's: " + PlanText(seek));
            var query = Query(FindCosmos(seek), container);
            query.Sql.Should().Contain("(NOT IS_NULL(@p1) AND (c.category = @p0))").And.Contain("(c.id > @p2)").And.EndWith("ORDER BY c.id ASC OFFSET 0 LIMIT 50");
            query.Order!.Comparisons.Should().ContainSingle();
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

    }

}
