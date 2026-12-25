using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;

using Apache.Calcite.Extensions.Adapter.Cursor;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using org.apache.calcite;
using org.apache.calcite.adapter.java;
using org.apache.calcite.avatica.util;
using org.apache.calcite.config;
using org.apache.calcite.jdbc;
using org.apache.calcite.plan;
using org.apache.calcite.plan.volcano;
using org.apache.calcite.prepare;
using org.apache.calcite.rel;
using org.apache.calcite.rex;
using org.apache.calcite.schema;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.parser;
using org.apache.calcite.sql.validate;
using org.apache.calcite.sql2rel;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Rel
{

    /// <summary>
    /// Runs a lookup join: a real plan, compiled, against stub executors.
    /// </summary>
    /// <remarks>
    /// The planner tests say the shape is chosen and the runtime tests say the batching is right. This
    /// is what says the two are connected — that the statement the rule's node renders is the statement
    /// the service is given, carrying the keys the build side actually had.
    /// </remarks>
    public class CosmosLookupJoinTests
    {

        static readonly CosmosContainerMetadata Products = TestReasoning.Bind(new CosmosContainerMetadata("products", new[] { "/category" }));
        static readonly CosmosContainerMetadata Orders = TestReasoning.Bind(new CosmosContainerMetadata("orders", new[] { "/customer" }));

        /// <summary>
        /// The products, declaring <c>n</c> a number within 2^53 of zero: a <c>DOUBLE</c> or <c>FLOAT</c> column reads each
        /// such number as the service holds it, so the rendering graph takes a restriction over it.
        /// </summary>
        static readonly CosmosContainerMetadata Fractions = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
            { "type": "object", "properties": { "n": { "type": "number", "minimum": -9007199254740992, "maximum": 9007199254740992 } } }
            """)!));

        /// <summary>The products, declaring <c>n</c> an integer, which a <c>TINYINT</c> equality is proven over.</summary>
        static readonly CosmosContainerMetadata Integers = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
            { "type": "object", "properties": { "n": { "type": "integer" } } }
            """)!));

        /// <summary>
        /// Answers with documents and records every statement it was given.
        /// </summary>
        sealed class StubExecutor : ICosmosQueryExecutor
        {

            readonly string[] _documents;

            public StubExecutor(params string[] documents)
            {
                _documents = documents;
            }

            public List<CosmosQuery> Executed { get; } = new();

            public async ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                Executed.Add(query);

                await Task.Yield();
                return ListCursor.Documents(_documents);
            }

        }

        sealed class TestDataContext : DataContext
        {

            readonly SchemaPlus _rootSchema;
            readonly JavaTypeFactory _typeFactory;
            readonly IReadOnlyDictionary<string, object> _values;

            public TestDataContext(SchemaPlus rootSchema, JavaTypeFactory typeFactory, IReadOnlyDictionary<string, object>? values = null)
            {
                _rootSchema = rootSchema;
                _typeFactory = typeFactory;
                _values = values ?? new Dictionary<string, object>();
            }

            public SchemaPlus getRootSchema() => _rootSchema;

            public JavaTypeFactory getTypeFactory() => _typeFactory;

            public org.apache.calcite.linq4j.QueryProvider getQueryProvider() => null!;

            public object get(string name) => _values.TryGetValue(name, out var value) ? value : null!;

        }

        CosmosTable _products = null!;
        CosmosTable _orders = null!;
        StubExecutor _productsExecutor = null!;
        StubExecutor _ordersExecutor = null!;
        CalciteSchema _rootSchema = null!;
        JavaTypeFactoryImpl _typeFactory = null!;

        void Given(string[] orders, string[] products, CosmosContainerMetadata? declared = null, CosmosLookupCache? cache = null)
        {
            _typeFactory = new JavaTypeFactoryImpl();

            _ordersExecutor = new StubExecutor(orders);
            _productsExecutor = new StubExecutor(products);

            _orders = new CosmosTable(Orders, _ordersExecutor);
            _products = new CosmosTable(declared ?? Products, _productsExecutor, cache);

            _rootSchema = CalciteSchema.createRootSchema(false);
            _rootSchema.add("orders", _orders);
            _rootSchema.add("products", _products);
        }

        /// <summary>
        /// Plans a statement as the adapter does, or, where <paramref name="lookup"/> is <c>false</c>, without the lookup
        /// join, which leaves the join to Calcite's own plan in process; where <paramref name="hosted"/> is set, as a host
        /// plans it, an <c>IN</c> longer than Calcite inlines expanded into a join against its values, and the join rules a
        /// host's standard set carries putting that on the build side, as <c>CosmosLookupJoinRuleTests</c> plans one.
        /// </summary>
        RelNode Plan(string sql, bool lookup = true, bool hosted = false)
        {
            var logical = PlanLogical(sql, expand: hosted);
            var planner = (VolcanoPlanner)logical.getCluster().getPlanner();

            if (hosted)
            {
                planner.addRule(org.apache.calcite.rel.rules.CoreRules.JOIN_COMMUTE);
                planner.addRule(org.apache.calcite.rel.rules.CoreRules.PROJECT_TO_SEMI_JOIN);
                planner.addRule(org.apache.calcite.rel.rules.CoreRules.JOIN_TO_SEMI_JOIN);
            }

            foreach (var rule in CosmosRules.GetRules(_orders.Convention))
                planner.addRule(rule);

            foreach (var rule in CosmosRules.GetRules(_products.Convention))
                planner.addRule(rule);

            if (lookup == false)
                planner.setRuleDescExclusionFilter(java.util.regex.Pattern.compile(java.util.regex.Pattern.quote(global::Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.Create().ToString())));

            foreach (var rule in ClrCursorRules.Rules())
                planner.addRule(rule);

            var desired = logical.getTraitSet().replace(ClrCursorConvention.Instance).simplify();
            planner.setRoot(planner.changeTraits(logical, desired));

            return ToCalc(planner.findBestExp());
        }

        RelNode PlanLogical(string sql, bool expand = false)
        {
            var properties = new java.util.Properties();
            properties.setProperty("caseSensitive", "true");

            var catalogReader = new CalciteCatalogReader(_rootSchema, java.util.Collections.emptyList(), _typeFactory, new CalciteConnectionConfigImpl(properties));
            var parsed = SqlParser.create(sql, SqlParser.config().withUnquotedCasing(Casing.UNCHANGED)).parseQuery();
            var validator = SqlValidatorUtil.newValidator(
                org.apache.calcite.sql.util.SqlOperatorTables.chain(SqlStdOperatorTable.instance(), Apache.Calcite.Cosmos.Adapter.Sql.CosmosOperators.Instance), catalogReader, _typeFactory, SqlValidator.Config.DEFAULT);

            var planner = new VolcanoPlanner();
            planner.addRelTraitDef(ConventionTraitDef.INSTANCE);
            planner.addRelTraitDef(org.apache.calcite.rel.RelCollationTraitDef.INSTANCE);

            var cluster = RelOptCluster.create(planner, new RexBuilder(_typeFactory));
            var converter = new SqlToRelConverter(null, validator, catalogReader, cluster, StandardConvertletTable.INSTANCE, expand ? SqlToRelConverter.config().withExpand(true) : SqlToRelConverter.config());
            return converter.convertQuery(validator.validate(parsed), false, true).project();
        }

        /// <summary>
        /// Turns whatever projections and filters survived the cost-based phase into calcs.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is Calcite's <c>Programs.CALC_PROGRAM</c>, and it is a pass <em>after</em> the planner
        /// rather than rules given to it. That distinction is the whole of it:
        /// <c>ClrCursorProject</c> throws when implemented — as
        /// <c>EnumerableProject.implement()</c> does upstream, saying "EnumerableCalcRel is always
        /// better" — and it is also the cheaper node, since <c>Calc</c>'s inherited cost counts one
        /// unit per expression and <c>Project</c>'s does not. Handed to Volcano, the two compete and
        /// the throwing one wins on cost. Run afterwards, there is no competition: every projection
        /// left standing becomes a calc.
        /// </para>
        /// <para>
        /// Invisible until there is a join, because until then every projection is pushed into the
        /// container and none survives to be implemented.
        /// </para>
        /// </remarks>
        static RelNode ToCalc(RelNode rel)
        {
            var program = new org.apache.calcite.plan.hep.HepProgramBuilder();

            foreach (var rule in ClrCursorRules.CalcRules())
                program.addRuleInstance(rule);

            var hep = new org.apache.calcite.plan.hep.HepPlanner(program.build());
            hep.setRoot(rel);

            return hep.findBestExp();
        }

        static ClrCursorFactory Implement(RelNode rel)
        {
            var implementor = new ClrCursorRelImplementor(rel.getCluster().getRexBuilder(), new java.util.HashMap());
            return implementor.ImplementRoot((ClrCursorRel)rel, ClrCursorPrefer.Array);
        }

        async Task<List<object>> Execute(RelNode rel, IReadOnlyDictionary<string, object>? values = null)
        {
            var context = new TestDataContext(_rootSchema.plus(), _typeFactory, values);

            var rows = new List<object>();

            await using (var cursor = await Implement(rel).OpenAsync(context, CancellationToken.None))
                while (await cursor.ReadAsync(CancellationToken.None))
                    rows.Add(cursor.Current!);

            return rows;
        }

        /// <summary>
        /// Opens the plan synchronously and reads it with synchronous advances, which is the join's other
        /// body: the build side read with <c>Read</c>, and each batch's fetch waited for.
        /// </summary>
        List<object> ExecutePulled(RelNode rel)
        {
            var context = new TestDataContext(_rootSchema.plus(), _typeFactory);

            var rows = new List<object>();

            using (var cursor = Implement(rel).Open(context))
                while (cursor.Read())
                    rows.Add(cursor.Current!);

            return rows;
        }

        static object?[] Keys(CosmosQuery query) =>
            query.Parameters.Where(p => p.Name.StartsWith(CosmosLookupJoin.KeyPrefix)).Select(p => p.Value).ToArray();

        // ── The whole path ────────────────────────────────────────────────────────

        /// <remarks>
        /// Three orders and three products, matching on two of them. What is being checked is not only
        /// that two rows come back, but that the container was asked for the two keys the orders had —
        /// which is the difference between this feature working and it being an expensive no-op.
        /// </remarks>
        [Fact]
        public async Task AJoinFetchesOnlyTheKeysTheOtherSideHas()
        {
            Given(
                orders: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}""",
                    """{"DOC":{"id":"b"},"id":"b","_ts":1,"_etag":"e","customer":"c2"}""",
                },
                products: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","category":"bikes"}""",
                    """{"DOC":{"id":"b"},"id":"b","_ts":1,"_etag":"e","category":"shoes"}""",
                });

            var plan = Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN products p ON o.id = p.id");

            var rows = await Execute(plan);
            rows.Should().HaveCount(2);

            // The orders side is read whole, as the build side must be.
            _ordersExecutor.Executed.Should().ContainSingle();

            // The products side is asked once, for exactly the keys the orders had — padded to the
            // statement's fixed parameter count with a key it already carries.
            _productsExecutor.Executed.Should().ContainSingle();

            var statement = _productsExecutor.Executed[0];
            statement.Sql.Should().Contain($"IN ({CosmosLookupJoin.KeyPrefix}0, ");

            var keys = Keys(statement);
            keys.Should().HaveCount(CosmosLookupJoin.DefaultBatchSize);
            keys.Distinct().Should().BeEquivalentTo(new object?[] { "a", "b" });
        }

        /// <remarks>
        /// A filter on the container's side compares with a parameter, and the statement the lookup sends
        /// carries the parameter's value rather than the slot the plan left for it. The slot was sent as
        /// itself, an object no path is greater than, and the join returned nothing without saying so
        /// (#219).
        /// </remarks>
        [Fact]
        public async Task AParameterInTheLookedUpSidesFilterIsBound()
        {
            Given(
                orders: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}""",
                    """{"DOC":{"id":"b"},"id":"b","_ts":1,"_etag":"e","customer":"c2"}""",
                },
                products: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":5,"_etag":"e","category":"bikes"}""",
                    """{"DOC":{"id":"b"},"id":"b","_ts":5,"_etag":"e","category":"shoes"}""",
                });

            var plan = Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN (SELECT * FROM products WHERE \"_ts\" > ?) p ON o.id = p.id");

            var rows = await Execute(plan, new Dictionary<string, object> { ["?0"] = java.lang.Long.valueOf(2) });
            rows.Should().HaveCount(2);

            _productsExecutor.Executed.Should().ContainSingle();

            var statement = _productsExecutor.Executed[0];
            statement.Parameters.Should().NotContain(p => p.Value is Apache.Calcite.Cosmos.Adapter.Sql.CosmosDynamicValue, "every slot is closed before the statement is sent");
            statement.Parameters.Where(p => p.Name.StartsWith(CosmosLookupJoin.KeyPrefix) == false).Select(p => p.Value).Should().Contain(2L);
        }

        /// <remarks>
        /// <para>
        /// A text parameter in the looked-up side's filter, <c>"id" = ?</c> (the soundness review's P5): planned as a lookup
        /// join whose probe carries no order program, implemented without a throw and answering for a value that can be
        /// sent. Neither statement the lookup writes carries what a value no target can be sent sends instead: the lookup
        /// binds each batch's statement itself, so a lone surrogate fails it by name, as before (spec §3.6, review S3).
        /// </para>
        /// </remarks>
        [Fact]
        public async Task ATextParameterInTheLookedUpSidesFilterIsBoundAndALoneSurrogateFailsByName()
        {
            string[] orders =
            [
                """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}""",
                """{"DOC":{"id":"b"},"id":"b","_ts":1,"_etag":"e","customer":"c2"}""",
            ];
            string[] products =
            [
                """{"DOC":{"id":"a"},"id":"a","_ts":5,"_etag":"e","category":"bikes"}""",
                """{"DOC":{"id":"b"},"id":"b","_ts":5,"_etag":"e","category":"shoes"}""",
            ];
            const string Sql = "SELECT o.id, p.\"$.category\" FROM orders o JOIN (SELECT * FROM products WHERE \"id\" = ?) p ON o.id = p.id";

            Given(orders, products);
            var plan = Plan(Sql);
            var join = FindLookup(plan);
            join.Should().NotBeNull(RelOptUtil.toString(plan));

            (await Execute(plan, new Dictionary<string, object> { ["?0"] = "a" })).Should().NotBeEmpty();
            var statement = _productsExecutor.Executed.Should().ContainSingle().Subject;
            (statement.Order, statement.Fallbacks, statement.Fallback).Should().Be((null, null, null));
            statement.Parameters.Where(p => p.Name.StartsWith(CosmosLookupJoin.KeyPrefix) == false).Select(p => p.Value).Should().Contain("a");

            Given(orders, products);
            plan = Plan(Sql);
            await FluentActions.Awaiting(() => Execute(plan, new Dictionary<string, object> { ["?0"] = "a\uD83D" })).Should().ThrowAsync<CosmosExecutionException>()
                .WithMessage("Parameter ?0 holds a lone surrogate*");
            _productsExecutor.Executed.Should().BeEmpty("nothing is sent");
        }

        /// <remarks>
        /// A parameter the looked-up side's condition reads and the text of its statement leaves out, a conjunct the
        /// declaration implies taking it along, is converted when the join is opened and not sent: a value Calcite cannot
        /// convert fails the join by name, with nothing sent to the container, and one it can is answered.
        /// </remarks>
        [Fact]
        public async Task AParameterTheLookedUpSidesTextLeavesOutIsConverted()
        {
            string[] orders = ["""{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}"""];
            string[] products = ["""{"DOC":{"id":"a"},"id":"a","_ts":5,"_etag":"e","category":"bikes"}"""];
            const string Sql = "SELECT o.id, p.\"$.category\" FROM orders o JOIN (SELECT * FROM products WHERE CAST(JSON_VALUE(\"DOC\", '$.n') AS INTEGER) = ? OR JSON_VALUE(\"DOC\", '$.s') IS NOT NULL) p ON o.id = p.id";
            var declared = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
                """{ "type": "object", "required": ["s"], "properties": { "s": { "type": "string" }, "n": { "type": "integer", "minimum": -100, "maximum": 100 } } }""")!));

            Given(orders, products, declared);
            var plan = Plan(Sql);
            FindLookup(plan).Should().NotBeNull(RelOptUtil.toString(plan));
            (await Execute(plan, new Dictionary<string, object> { ["?0"] = java.lang.Integer.valueOf(1) })).Should().ContainSingle();
            var statement = _productsExecutor.Executed.Should().ContainSingle().Subject;
            statement.Sql.Should().NotContain("c.n", "the text leaves the comparison out");

            Given(orders, products, declared);
            plan = Plan(Sql);
            await FluentActions.Awaiting(() => Execute(plan, new Dictionary<string, object> { ["?0"] = "abc" })).Should().ThrowAsync<CosmosExecutionException>()
                .WithMessage("Parameter ?0 cannot be converted to its type, INTEGER, *");
            _productsExecutor.Executed.Should().BeEmpty("nothing is sent");
        }

        /// <remarks>
        /// Beside the restricted statement the lookup is handed the same statement without the restriction, which a batch
        /// holding a key that cannot be sent is fetched by (<c>CosmosLookup.Sent</c>): the probe's own
        /// <c>WHERE</c> alone, with its parameters and everything else the statement carries.
        /// </remarks>
        [Fact]
        public void TheStatementWithoutTheRestrictionIsTheProbesOwn()
        {
            Given(orders: System.Array.Empty<string>(), products: System.Array.Empty<string>());

            var plan = Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN (SELECT * FROM products WHERE \"_ts\" > ?) p ON o.id = p.id");
            var join = FindLookup(plan);
            join.Should().NotBeNull(RelOptUtil.toString(plan));

            global::Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.TryProbeKey(join!.getRight(), join.ProbeKey, global::Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.ComparisonType(join)!, _ => join.Facts!, out var key)
                .Should().BeTrue();
            var (query, unrestricted, _, _) = global::Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosConverters.GenerateLookupQuery(join.getRight(), join.getCluster().getRexBuilder(), join.ProbeKey, "@k", 3, key.Restricted);

            unrestricted.Sql.Should().NotContain("@k");
            var where = unrestricted.Sql[(unrestricted.Sql.IndexOf(" WHERE ", System.StringComparison.Ordinal) + " WHERE ".Length)..];
            where.Should().Contain("c._ts > ");
            query.Sql.Should().Be(unrestricted.Sql.Replace(" WHERE " + where, $" WHERE ({where} AND c.id IN (@k0, @k1, @k2))"));
            unrestricted.Should().Be(query with { Sql = unrestricted.Sql });
        }

        /// <remarks>
        /// A probe whose restriction the rendering graph declines when the plan is implemented is handed no restriction
        /// (<c>CosmosLookupJoin.Prepare</c>), and its statement is then the probe's own, naming no key, which the lookup
        /// fetches every batch by (<c>CosmosLookupTests.ALookupNamingNoKeyFetchesEveryBatchWithoutTheRestriction</c>).
        /// </remarks>
        [Fact]
        public void AProbeHandedNoRestrictionSendsItsOwnStatement()
        {
            Given(orders: System.Array.Empty<string>(), products: System.Array.Empty<string>());

            var plan = Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN (SELECT * FROM products WHERE \"_ts\" > ?) p ON o.id = p.id");
            var join = FindLookup(plan);
            join.Should().NotBeNull(RelOptUtil.toString(plan));

            var (query, unrestricted, _, _) = global::Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosConverters.GenerateLookupQuery(join!.getRight(), join.getCluster().getRexBuilder(), join.ProbeKey, "@k", 3, null);

            query.Sql.Should().NotContain("@k").And.Contain("c._ts > ");
            query.Should().Be(unrestricted);
        }

        /// <remarks>
        /// Two statements, the build side's and the lookup's, and each reaches <c>Hook.QUERY_PLAN</c>
        /// once though the plan is implemented for both ways of opening it (#211).
        /// </remarks>
        [Fact]
        public void EachStatementIsAnnouncedOncePerPlan()
        {
            Given(orders: System.Array.Empty<string>(), products: System.Array.Empty<string>());

            var plan = Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN products p ON o.id = p.id");

            var announced = new List<string>();
            using (org.apache.calcite.runtime.Hook.QUERY_PLAN.addThread(new Collect(announced)))
                Implement(plan);

            announced.Should().HaveCount(2).And.OnlyHaveUniqueItems();
            announced.Should().ContainSingle(x => x.Contains($"IN ({CosmosLookupJoin.KeyPrefix}0, "));
        }

        /// <summary>
        /// Collects every value a hook is run with as text.
        /// </summary>
        sealed class Collect(List<string> values) : java.util.function.Consumer
        {

            public void accept(object o) => values.Add(o?.ToString() ?? "");

            public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        }

        /// <summary>
        /// A join on a pushed <c>JSON_QUERY</c>, which stays in process, pairs the rows whose text is the one Calcite writes.
        /// </summary>
        [Fact]
        public async Task AJoinOnAJsonQueryPairsTheTextCalciteWrites()
        {
            Given(
                orders: ["""{"DOC":{"id":"a","f":"{\"t\":\"é\"}"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}"""],
                products: ["""{"o":{"t":"é"}}""", """{"o":{"t":"z"}}"""]);

            var rows = await Execute(Plan("SELECT o.id FROM orders o JOIN (SELECT JSON_QUERY(c.\"DOC\", '$.o') AS o FROM products AS c) p ON JSON_VALUE(o.\"DOC\", '$.f') = p.o"));

            _productsExecutor.Executed.Should().ContainSingle().Which.Sql.Should().Contain("\"o\": (IS_OBJECT(c.o) OR IS_ARRAY(c.o) ? c.o : null)", "the fragment is a column of its own");
            rows.Should().Equal("a");
        }

        /// <summary>
        /// A <c>VARIANT</c> of a fetched row, cast to a whole number, rounds as the plan's type system does.
        /// </summary>
        [Theory]
        [InlineData("2.5", false, 2L)]
        [InlineData("2.1", true, 3L)]
        public async Task AVariantOfAFetchedRowRoundsAsThePlansTypeSystemDoes(string stored, bool up, long whole)
        {
            Given(
                orders: ["""{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","$.customer":"c1"}"""],
                products: [$$"""{"DOC":{"id":"a","category":{{stored}}},"id":"a","_ts":1,"_etag":"e","$.category":{{stored}}}"""]);
            if (up)
                _typeFactory = new JavaTypeFactoryImpl(new RoundingUpTypeSystem());

            var plan = Plan("SELECT o.id, CAST(p.\"$.category\" AS BIGINT) AS n FROM orders o JOIN products p ON o.id = p.id");
            FindLookup(plan).Should().NotBeNull("the products are fetched by the orders' keys");

            (await Execute(plan)).Should().ContainSingle().Which.Should().BeOfType<object[]>().Which.Should().Equal("a", java.lang.Long.valueOf(whole));
        }

        /// <remarks>
        /// The join's synchronous body is its own code rather than a wait on the awaiting one: it reads the
        /// build side with <c>Read</c> and waits only for each batch's fetch. So it is held to the same
        /// answer, and to the same single request carrying the same keys.
        /// </remarks>
        [Fact]
        public void AJoinReadSynchronouslyFetchesTheSameKeysAndPairsTheSameRows()
        {
            Given(
                orders: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}""",
                    """{"DOC":{"id":"b"},"id":"b","_ts":1,"_etag":"e","customer":"c2"}""",
                },
                products: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","category":"bikes"}""",
                    """{"DOC":{"id":"b"},"id":"b","_ts":1,"_etag":"e","category":"shoes"}""",
                });

            var rows = ExecutePulled(Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN products p ON o.id = p.id"));

            rows.Should().HaveCount(2);
            _productsExecutor.Executed.Should().ContainSingle();
            Keys(_productsExecutor.Executed[0]).Distinct().Should().BeEquivalentTo(new object?[] { "a", "b" });
        }

        /// <remarks>
        /// The join is still a join: a build row whose key no document has contributes nothing, and a
        /// document no build row asked for is not returned to begin with.
        /// </remarks>
        [Fact]
        public async Task OnlyMatchingPairsAreProduced()
        {
            Given(
                orders: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}""",
                    """{"DOC":{"id":"missing"},"id":"missing","_ts":1,"_etag":"e","customer":"c2"}""",
                },
                products: new[] { """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","category":"bikes"}""" });

            var rows = await Execute(Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN products p ON o.id = p.id"));

            rows.Should().ContainSingle();
        }

        /// <remarks>
        /// A build side with no rows never asks the container anything at all, which is the extreme case
        /// of the saving and the one a rendered predicate could not have reached.
        /// </remarks>
        [Fact]
        public async Task AnEmptyBuildSideAsksTheContainerNothing()
        {
            Given(orders: System.Array.Empty<string>(), products: new[] { """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","category":"bikes"}""" });

            var rows = await Execute(Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN products p ON o.id = p.id"));

            rows.Should().BeEmpty();
            _productsExecutor.Executed.Should().BeEmpty();
        }

        /// <remarks>
        /// A numeric key reaches the batch in the box Calcite holds it in — a container row is read as
        /// a <see cref="java.lang.Integer"/> — and was bound as that box, which the SDK writes as an
        /// object the service matches nothing against; nor did it equal the build side's key of
        /// another width in process. Measured on the emulator, this join returned no rows where the
        /// in-process join returned two (review probe I4). The keys go down as numbers now, of the join's comparison
        /// type, <c>INTEGER</c> here and so a long, and the rows fetched are paired.
        /// </remarks>
        [Fact]
        public async Task ANumericKeyIsBoundAsANumberAndPairsWhatItFetched()
        {
            Given(
                orders: System.Array.Empty<string>(),
                products: new[]
                {
                    """{"id":"1","p":120}""",
                    """{"id":"3","p":80}""",
                });

            var plan = Plan("SELECT t.\"id\" FROM (VALUES (120), (80)) AS v(k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) AS \"p\" FROM products AS c) AS t ON v.k = t.\"p\"");

            var text = RelOptUtil.toString(plan);
            text.Should().Contain("CosmosLookupJoin", "the container side is fetched by key: " + text);

            var rows = await Execute(plan);
            rows.Should().BeEquivalentTo(new object[] { "1", "3" });

            var keys = Keys(_productsExecutor.Executed.Should().ContainSingle().Which);
            keys.Should().AllBeOfType<long>("a key is bound as a number of the join's comparison type, which the SDK writes as a JSON number");
            keys.Distinct().Should().BeEquivalentTo(new object?[] { 120L, 80L });
        }

        /// <remarks>
        /// A <c>BIGINT</c> key over a path that may hold an integer past 2^53 is no lookup: the rendering graph keeps no
        /// spelling of a whole number there, so it proves no restriction, and the join is Calcite's own, at a cost in request
        /// units alone. That join compares keys after its cast to the comparison type, <c>BIGINT</c> here: 2^53 + 1 matches
        /// the document holding 2^53 + 1 and not the one holding 2^53, which one double holds alike, and so does the lookup's
        /// own match (<c>CosmosLookup.Normalize</c>), where it fetches.
        /// </remarks>
        [Fact]
        public async Task AKeyPastTwoTo53OverAPathThatMayHoldOneIsJoinedAsCalcitesOwnJoinJoinsIt()
        {
            var products = new[]
            {
                """{"id":"low","n":9007199254740992}""",
                """{"id":"high","n":9007199254740993}""",
            };
            const string Sql = "SELECT t.\"id\" FROM (VALUES (7), (9007199254740993)) AS v(k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING BIGINT) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"";

            Given(orders: System.Array.Empty<string>(), products: products);
            var plan = Plan(Sql);
            var text = RelOptUtil.toString(plan);
            text.Should().NotContain("CosmosLookupJoin", "the graph proves no restriction over a path that may hold an integer past 2^53: " + text);
            (await Execute(plan)).Should().BeEquivalentTo(new object[] { "high" });
            Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Should().BeEmpty("the container is read whole");

            Given(orders: System.Array.Empty<string>(), products: products);
            (await Execute(Plan(Sql, lookup: false))).Should().BeEquivalentTo(new object[] { "high" }, "Calcite's own join answers the same");
        }

        /// <remarks>
        /// Calcite holds a <c>TINYINT</c> as a Java byte, which IKVM surfaces as a CLR byte, so a small side Calcite computes
        /// hands the join <c>-1</c> as <c>0xFF</c>. Read as unsigned, it was sent and matched as 255, and <c>-128</c> as 128,
        /// and the join lost both rows Calcite's own join answers. Over a path the container declares an integer, where the
        /// rendering graph proves a <c>TINYINT</c> equality.
        /// </remarks>
        [Fact]
        public async Task ATinyintKeyOfAComputedSideIsSigned()
        {
            Given(
                orders: System.Array.Empty<string>(),
                products: new[]
                {
                    """{"id":"pm1","n":-1}""",
                    """{"id":"p127","n":127}""",
                    """{"id":"pm128","n":-128}""",
                },
                declared: Integers);

            var plan = Plan("SELECT t.\"id\" FROM (VALUES (1, CAST(-1 AS TINYINT)), (2, CAST(127 AS TINYINT)), (3, CAST(-128 AS TINYINT))) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING TINYINT) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"");

            var text = RelOptUtil.toString(plan);
            text.Should().Contain("CosmosLookupJoin", "the container side is fetched by key: " + text);

            var rows = await Execute(plan);
            rows.Should().BeEquivalentTo(new object[] { "pm1", "p127", "pm128" });

            Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Distinct().Should().BeEquivalentTo(new object?[] { -1L, 127L, -128L });
        }

        /// <remarks>
        /// The declarations Chapter 12 names a <c>TINYINT</c> key restricted over: an integer, an <c>enum</c> or
        /// <c>const</c>, or a number bounded below so that none is read as a whole number under 0, Calcite comparing two
        /// <c>TINYINT</c> values as unsigned bytes; elsewhere the join is the ordinary one.
        /// </remarks>
        [Theory]
        [InlineData("""{ "type": "integer", "minimum": -5 }""", true)]
        [InlineData("""{ "enum": [-1, 2] }""", true)]
        [InlineData("""{ "const": -7 }""", true)]
        [InlineData("""{ "type": "number", "minimum": 0 }""", true)]
        [InlineData("""{ "type": "number", "exclusiveMinimum": -0.5 }""", true)]
        [InlineData("""{ "type": "number", "exclusiveMinimum": -1 }""", false)]
        [InlineData("""{ "type": "number", "minimum": -1 }""", false)]
        [InlineData("""{ "type": "number" }""", false)]
        public void ATinyintKeyIsRestrictedOverTheDeclarationsTheManualNames(string declaration, bool restricted)
        {
            var container = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
                "{ \"type\": \"object\", \"properties\": { \"n\": " + declaration + " } }")!));
            Given(orders: System.Array.Empty<string>(), products: System.Array.Empty<string>(), declared: container);

            var plan = Plan("SELECT t.\"id\" FROM (VALUES (1, CAST(1 AS TINYINT)), (2, CAST(2 AS TINYINT))) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING TINYINT) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"");
            (FindLookup(plan) is not null).Should().Be(restricted, RelOptUtil.toString(plan));
        }

        /// <remarks>
        /// <c>IS NOT DISTINCT FROM</c> matches a null key with a null one, which no fetch by key finds: taken as an equality,
        /// the lookup answered the 7 alone and lost the two documents Calcite's own join pairs with the null key, one holding
        /// null and one holding nothing. It is joined in process, over the container read whole.
        /// </remarks>
        [Fact]
        public async Task IsNotDistinctFromIsJoinedInProcess()
        {
            Given(
                orders: System.Array.Empty<string>(),
                products: new[]
                {
                    """{"id":"pnull","n":null}""",
                    """{"id":"pabsent"}""",
                    """{"id":"p7","n":7}""",
                    """{"id":"p8","n":8}""",
                });

            var plan = Plan("SELECT t.\"id\" FROM (VALUES (1, CAST(NULL AS BIGINT)), (2, CAST(7 AS BIGINT))) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING BIGINT) AS \"n\" FROM products AS c) AS t ON v.k IS NOT DISTINCT FROM t.\"n\"");

            var text = RelOptUtil.toString(plan);
            text.Should().NotContain("CosmosLookupJoin", "a fetch by key finds no null key: " + text);

            var rows = await Execute(plan);
            rows.Should().BeEquivalentTo(new object[] { "pnull", "pabsent", "p7" });

            Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Should().BeEmpty("the container is read whole");
        }

        /// <remarks>
        /// A <c>FLOAT</c> or <c>DOUBLE</c> <c>-0.0</c> on the small side matches the container's <c>0</c> as <c>=</c> does,
        /// alone, beside a <c>0.0</c> or in a left join, where the lookup takes the restriction, over a path the container
        /// declares a number within 2^53 of zero; Calcite's own join of the same statement, a hash join once the lookup is not
        /// offered, leaves it unmatched: a row the lookup answers and Calcite's own join does not (<c>TODO.md</c>). A
        /// <c>REAL</c> key, and a <c>FLOAT</c> or <c>DOUBLE</c> one over a path that may hold an integer past 2^53, is no
        /// lookup, the rendering graph proving no restriction, and the join is Calcite's own, which answers as it does.
        /// </remarks>
        [Theory]
        [InlineData("REAL", false)]
        [InlineData("REAL", true)]
        [InlineData("FLOAT", false)]
        [InlineData("FLOAT", true)]
        [InlineData("DOUBLE", false)]
        [InlineData("DOUBLE", true)]
        public async Task ANegativeZeroKeyMatchesAStoredZeroWhereCalcitesOwnJoinDoesNot(string type, bool declared)
        {
            var products = new[] { """{"id":"p0","n":0}""", """{"id":"p15","n":1.5}""" };
            var restricted = declared && type != "REAL";

            string Sql(string join, string values) => $"SELECT t.\"id\" FROM (VALUES {values}) AS v(i, k) {join} (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING {type}) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"";

            foreach (var (join, values, matched, calcites) in new (string, string, object?[], object?[])[]
            {
                ("JOIN", $"(1, CAST('-0.0' AS {type})), (2, CAST(1.5 AS {type}))", ["p0", "p15"], ["p15"]),
                ("JOIN", $"(1, CAST('-0.0' AS {type})), (2, CAST('0.0' AS {type})), (3, CAST(1.5 AS {type}))", ["p0", "p0", "p15"], ["p0", "p15"]),
                // In a left join the row matched to the 0 stands where Calcite's own join keeps the -0.0 unmatched.
                ("LEFT JOIN", $"(1, CAST('-0.0' AS {type})), (2, CAST(1.5 AS {type}))", ["p0", "p15"], [null, "p15"]),
            })
            {
                Given(orders: System.Array.Empty<string>(), products: products, declared: declared ? Fractions : null);
                var plan = Plan(Sql(join, values));
                RelOptUtil.toString(plan).Contains("CosmosLookupJoin").Should().Be(restricted, RelOptUtil.toString(plan));
                (await Execute(plan)).Should().BeEquivalentTo(restricted ? matched : calcites, values);
                if (restricted)
                    Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Select(k => BitConverter.DoubleToInt64Bits((double)k!)).Distinct()
                        .Should().BeEquivalentTo(new[] { BitConverter.DoubleToInt64Bits(0d), BitConverter.DoubleToInt64Bits(1.5d) }, "the minus zero is sent as the 0 the service reads back");

                Given(orders: System.Array.Empty<string>(), products: products, declared: declared ? Fractions : null);
                var own = Plan(Sql(join, values), lookup: false);
                RelOptUtil.toString(own).Should().Contain("ClrCursorHashJoin").And.NotContain("CosmosLookupJoin");
                (await Execute(own)).Should().BeEquivalentTo(calcites, values);
            }
        }

        /// <remarks>
        /// A <c>REAL</c> column reads a negative number too small for a float, a stored <c>-1e-50</c>, as <c>-0.0</c>, and a
        /// stored <c>0.1</c> as the float nearest it, so the container side can hold one. Calcite's own join of the same
        /// statement, a hash join once the lookup is not offered, matches a small side's <c>-0.0</c> with that document, a
        /// <c>0.0</c> with the <c>0</c> alone, and a <c>REAL</c> <c>0.1</c> with the document holding <c>0.1</c>. The
        /// restriction sent <c>0</c> and the double of the float, which a service does not find <c>-1e-50</c> or <c>0.1</c>
        /// equal to, so the documents were never fetched (<c>TODO.md</c>). The rendering graph places no comparison of a
        /// <c>REAL</c>, so a <c>REAL</c> key is no lookup, and the join answers as Calcite's own does.
        /// </remarks>
        [Fact]
        public async Task ARealKeyIsJoinedAsCalcitesOwnJoinJoinsIt()
        {
            var products = new[] { """{"id":"p0","n":0}""", """{"id":"pm1em50","n":-1e-50}""", """{"id":"p01","n":0.1}""" };

            string Sql(string zero) => $"SELECT t.\"id\" FROM (VALUES (1, CAST('{zero}' AS REAL))) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING REAL) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"";

            foreach (var (key, calcites) in new (string, object[])[] { ("-0.0", ["pm1em50"]), ("0.0", ["p0"]), ("0.1", ["p01"]) })
            {
                Given(orders: System.Array.Empty<string>(), products: products);
                var own = Plan(Sql(key), lookup: false);
                RelOptUtil.toString(own).Should().Contain("ClrCursorHashJoin").And.NotContain("CosmosLookupJoin");
                (await Execute(own)).Should().BeEquivalentTo(calcites, key);

                Given(orders: System.Array.Empty<string>(), products: products);
                var plan = Plan(Sql(key));
                RelOptUtil.toString(plan).Should().NotContain("CosmosLookupJoin", "no restriction of a REAL key is proven");
                (await Execute(plan)).Should().BeEquivalentTo(calcites, key);
                Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Should().BeEmpty("the container is read whole");
            }
        }

        /// <remarks>
        /// A <c>DOUBLE</c> or <c>FLOAT</c> column reads a stored integer past 2^53 as its double, so a key 2^53 matches the
        /// document holding <c>9007199254740993</c> in Calcite's own join, a hash join once the lookup is not offered. The
        /// restriction named the key's number, which the service does not find the stored one equal to, so the document was
        /// never fetched (<c>TODO.md</c>); by an <c>IN</c> list of twenty or more numbers too, which Calcite turns into a join
        /// with its values. Over a path that may hold such an integer the rendering graph proves no restriction, so the join
        /// is Calcite's own and answers as it does.
        /// </remarks>
        [Theory]
        [InlineData("DOUBLE")]
        [InlineData("FLOAT")]
        public async Task ADoubleKeyOverAPathThatMayHoldAnIntegerPastTwoTo53IsJoinedAsCalcitesOwnJoinJoinsIt(string type)
        {
            var products = new[] { """{"id":"high","n":9007199254740993}""", """{"id":"one","n":1}""" };
            var joined = $"SELECT t.\"id\" FROM (VALUES (1, CAST(9007199254740992e0 AS {type}))) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING {type}) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"";
            var listed = $"SELECT t.\"id\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING {type}) AS \"n\" FROM products AS c) AS t WHERE t.\"n\" IN ("
                + string.Join(", ", Enumerable.Range(0, 20).Select(i => i == 0 ? $"CAST(9007199254740992e0 AS {type})" : $"CAST({i + 1}e0 AS {type})")) + ")";

            foreach (var (sql, hosted) in new[] { (joined, false), (listed, true) })
            {
                Given(orders: System.Array.Empty<string>(), products: products);
                var plan = Plan(sql, hosted: hosted);
                RelOptUtil.toString(plan).Should().NotContain("CosmosLookupJoin", "no restriction is proven over a path that may hold an integer past 2^53: " + sql);
                (await Execute(plan)).Should().Contain("high", sql);

                Given(orders: System.Array.Empty<string>(), products: products);
                (await Execute(Plan(sql, lookup: false, hosted: hosted))).Should().Contain("high", "Calcite's own join answers the same: " + sql);
            }
        }

        /// <remarks>
        /// A <c>DOUBLE</c> key that is an infinity has no number the restriction could name, so the batch holding one is
        /// fetched by the statement without the key restriction, and the lookup answers what Calcite's own join answers, a
        /// hash join once the lookup is not offered: a <c>DOUBLE</c> column reads no stored number as an infinity, so the
        /// infinite keys match nothing. Over a path the container declares a number within 2^53 of zero, where the rendering
        /// graph takes the restriction. Sent restricted, as the string the SDK writes for it, an infinity lost every document
        /// it should have matched on the emulator.
        /// </remarks>
        [Fact]
        public async Task AnInfiniteKeysBatchIsFetchedWithoutTheRestriction()
        {
            var products = new[] { """{"id":"p7","n":7}""", """{"id":"p15","n":1.5}""", """{"id":"p0","n":0}""" };
            const string sql = "SELECT t.\"id\" FROM (VALUES (1, CAST('Infinity' AS DOUBLE)), (2, CAST('-Infinity' AS DOUBLE)), (3, 1.5e0)) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING DOUBLE) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"";

            Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions);
            var own = Plan(sql, lookup: false);
            RelOptUtil.toString(own).Should().Contain("ClrCursorHashJoin").And.NotContain("CosmosLookupJoin");
            (await Execute(own)).Should().BeEquivalentTo(new object[] { "p15" });

            Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions);
            var plan = Plan(sql);
            RelOptUtil.toString(plan).Should().Contain("CosmosLookupJoin");
            (await Execute(plan)).Should().BeEquivalentTo(new object[] { "p15" });

            var sent = _productsExecutor.Executed.Should().ContainSingle().Which;
            sent.Sql.Should().NotContain(CosmosLookupJoin.KeyPrefix, "an infinity has no number the restriction could name");
            Keys(sent).Should().BeEmpty();
        }

        /// <remarks>
        /// A batch fetched without the restriction reads every document the probe side keeps, as Calcite's own join reads
        /// them, so it fails where that join fails on one of them: here a column the probe side projects, which reads a
        /// stored <c>2.5</c> as an <c>INTEGER</c>. A restricted batch reads only the documents its keys fetch, and answers
        /// where such a document is not among them (<c>TODO.md</c>).
        /// </remarks>
        [Fact]
        public async Task AnInfiniteKeysBatchFailsWhereCalcitesOwnJoinFailsOnADocument()
        {
            var products = new[] { """{"id":"p7","n":7,"q":1}""", """{"id":"p15","n":1.5,"q":2}""", """{"id":"pfrac","n":7,"q":2.5}""" };
            const string sql = "SELECT t.\"id\", t.\"q\" FROM (VALUES (1, CAST('Infinity' AS DOUBLE)), (2, 1.5e0)) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING DOUBLE) AS \"n\", JSON_VALUE(c.\"DOC\", '$.q' RETURNING INTEGER) AS \"q\" FROM products AS c) AS t ON v.k = t.\"n\"";

            Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions);
            var own = Plan(sql, lookup: false);
            RelOptUtil.toString(own).Should().Contain("ClrCursorHashJoin").And.NotContain("CosmosLookupJoin");
            var calcites = await FluentActions.Awaiting(() => Execute(own)).Should().ThrowAsync<CosmosMaterializationException>();

            Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions);
            var plan = Plan(sql);
            RelOptUtil.toString(plan).Should().Contain("CosmosLookupJoin");
            (await FluentActions.Awaiting(() => Execute(plan)).Should().ThrowAsync<CosmosMaterializationException>())
                .Which.Message.Should().Be(calcites.Which.Message);
            Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Should().BeEmpty("the batch holds an infinity, which the restriction cannot name");
        }

        /// <remarks>
        /// A small side's key bound to a string holding a lone surrogate, which the SDK's UTF-8 encoder refuses while it
        /// writes a statement (<c>Service.LoneSurrogateParameterIsNeverSent</c>), is matched with nothing by Calcite's own
        /// join of the same statement, a hash join once the lookup is not offered. The batch holding it is fetched by the
        /// statement without the key restriction, so the lookup answers what Calcite's own join answers, and nothing it
        /// sends holds a value the encoder refuses. Sent restricted, it failed with the encoder's unnamed
        /// <c>EncoderFallbackException</c> on the emulator.
        /// </remarks>
        [Fact]
        public async Task AKeyBoundToALoneSurrogateIsFetchedWithoutTheRestriction()
        {
            var products = new[] { """{"id":"p7"}""", """{"id":"p7 "}""", """{"id":"x"}""" };
            const string sql = "SELECT t.\"id\" FROM (VALUES ('l1', CAST(? AS VARCHAR(5))), ('l2', CAST('p7' AS VARCHAR(5)))) AS v(l, k) LEFT JOIN (SELECT c.\"id\" FROM products AS c) AS t ON v.k = t.\"id\"";

            foreach (var value in new[] { "\uD800", "a\uDC00" })
            {
                var values = new Dictionary<string, object> { ["?0"] = value };

                Given(orders: System.Array.Empty<string>(), products: products);
                var own = Plan(sql, lookup: false);
                RelOptUtil.toString(own).Should().Contain("ClrCursorHashJoin").And.NotContain("CosmosLookupJoin");
                (await Execute(own, values)).Should().BeEquivalentTo(new object?[] { null, "p7" });

                Given(orders: System.Array.Empty<string>(), products: products);
                var plan = Plan(sql);
                RelOptUtil.toString(plan).Should().Contain("CosmosLookupJoin");
                (await Execute(plan, values)).Should().BeEquivalentTo(new object?[] { null, "p7" });

                var sent = _productsExecutor.Executed.Should().ContainSingle().Which;
                Keys(sent).Should().BeEmpty("a lone surrogate cannot be sent, so the restriction cannot name it");
                sent.Parameters.Should().OnlyContain(p => CosmosEncodable.IsEncodable(p.Value));
            }
        }

        /// <remarks>
        /// A batch fetched without the restriction pairs every document the probe keeps with a key by its own plan's
        /// reading, so what it fetched is remembered for its own execution alone. Plans of one probe render one restricted
        /// statement, and a cache across executions is keyed by it: remembered under it, a batch an infinity sent
        /// unrestricted would answer a later plan's keys from documents its own restriction never asked for. Here the
        /// <c>DOUBLE</c> and <c>FLOAT</c> plans of one probe over a path declared a number within 2^53 of zero, the one batch
        /// holding an infinity, the other answered from its own request, as a fresh cache and Calcite's own join answer it.
        /// The <c>REAL</c> plan of the same probe, whose column reads a stored number as its float, is no lookup: the
        /// rendering graph proves no restriction of a <c>REAL</c> key.
        /// </remarks>
        [Fact]
        public async Task ABatchFetchedWithoutTheRestrictionIsRememberedForItsOwnExecutionAlone()
        {
            var products = new[]
            {
                """{"id":"p2p24","n":16777216}""", """{"id":"p2p24p1","n":16777217}""", """{"id":"p01","n":0.1}""", """{"id":"p0","n":0}""",
                """{"id":"pm1em50","n":-1e-50}""", """{"id":"p1em50","n":1e-50}""",
            };

            string Sql(string values, string type) => $"SELECT t.\"id\" FROM (VALUES {values}) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING {type}) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"";

            foreach (var (first, second, answer) in new (string, string, object[])[]
            {
                (Sql("(1, CAST('Infinity' AS DOUBLE)), (2, 16777216e0), (3, 0.1e0)", "DOUBLE"),
                    Sql("(2, CAST(16777217 AS FLOAT)), (3, CAST(0.1e0 AS FLOAT)), (4, CAST(0 AS FLOAT))", "FLOAT"), ["p2p24p1", "p01", "p0"]),
                (Sql("(1, CAST('Infinity' AS FLOAT)), (2, CAST(16777216 AS FLOAT)), (3, CAST(1e-50 AS FLOAT))", "FLOAT"),
                    Sql("(2, 16777217e0), (3, 1e-50), (4, -1e-50)", "DOUBLE"), ["p2p24p1", "p1em50", "pm1em50"]),
            })
            {
                var cache = new CosmosLookupCache(1000, TimeSpan.FromMinutes(10));

                Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions, cache: cache);
                var plan = Plan(first);
                RelOptUtil.toString(plan).Should().Contain("CosmosLookupJoin");
                await Execute(plan);
                Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Should().BeEmpty("the batch holds an infinity, which the restriction cannot name");
                var remembered = cache.Rows;

                Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions, cache: cache);
                plan = Plan(second);
                RelOptUtil.toString(plan).Should().Contain("CosmosLookupJoin");
                (await Execute(plan)).Should().BeEquivalentTo(answer, second);
                _productsExecutor.Executed.Should().ContainSingle("the first execution left nothing to answer it from");
                remembered.Should().Be(0, "what a batch fetched without the restriction pairs is its own plan's reading");

                Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions, cache: new CosmosLookupCache(1000, TimeSpan.FromMinutes(10)));
                (await Execute(Plan(second)))
                    .Should().BeEquivalentTo(answer, "a fresh cache answers the same: " + second);

                Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions);
                var own = Plan(second, lookup: false);
                RelOptUtil.toString(own).Should().Contain("ClrCursorHashJoin").And.NotContain("CosmosLookupJoin");
                (await Execute(own)).Should().BeEquivalentTo(answer, "Calcite's own join answers the same: " + second);
            }

            Given(orders: System.Array.Empty<string>(), products: products, declared: Fractions);
            RelOptUtil.toString(Plan(Sql("(1, CAST('Infinity' AS REAL)), (2, CAST(16777216 AS REAL))", "REAL"))).Should().NotContain("CosmosLookupJoin", "no restriction of a REAL key is proven");
        }

        /// <remarks>
        /// A key not yet cast to the join's integer comparison type, as a direct caller may hand one over, is read as
        /// Calcite's cast to that type reads the same value: the value Calcite's cast gives, or, where the cast fails on a
        /// number outside the type's range, a failure by name.
        /// </remarks>
        [Theory]
        [InlineData("300", "TINYINT")]
        [InlineData("127", "TINYINT")]
        [InlineData("CAST(-32769 AS INTEGER)", "SMALLINT")]
        [InlineData("CAST(4294967303 AS BIGINT)", "INTEGER")]
        [InlineData("CAST(9223372036854775808 AS DECIMAL(19, 0))", "BIGINT")]
        [InlineData("CAST(9223372036854775807 AS DECIMAL(19, 0))", "BIGINT")]
        [InlineData("1e20", "BIGINT")]
        [InlineData("7.9e0", "BIGINT")]
        [InlineData("-7.9e0", "BIGINT")]
        public async Task AKeyIsReadAsCalcitesCastToTheIntegerComparisonTypeReadsIt(string value, string type)
        {
            Given(orders: System.Array.Empty<string>(), products: System.Array.Empty<string>());

            var key = (await Execute(Plan($"SELECT t.x FROM (VALUES ({value})) AS t(x)", lookup: false))).Single();

            object? cast;
            try
            {
                cast = (await Execute(Plan($"SELECT CAST(t.x AS {type}) FROM (VALUES ({value})) AS t(x)", lookup: false))).Single();
            }
            catch (Exception e)
            {
                cast = e;
            }

            var comparison = org.apache.calcite.sql.type.SqlTypeName.valueOf(type);
            if (cast is Exception failure)
                FluentActions.Invoking(() => CosmosLookup.Normalize(key, comparison)).Should().Throw<CosmosExecutionException>($"Calcite's cast fails: {failure.Message}");
            else
                CosmosLookup.Normalize(key, comparison).Should().Be(cast switch
                {
                    java.lang.Number number => number.longValue(),
                    byte held => unchecked((sbyte)held),
                    _ => System.Convert.ToInt64(cast, System.Globalization.CultureInfo.InvariantCulture),
                });
        }

        /// <remarks>
        /// No container column reads a <c>DECIMAL</c>: the translator leaves <c>RETURNING DECIMAL</c> to the engine, which
        /// parses what the path holds. So no key is ever compared as a <c>DECIMAL</c> by a planned lookup, and a small side's
        /// <c>DECIMAL</c> key meets a container's number cast to the container's type, a <c>DOUBLE</c> here, over a path the
        /// container declares a number within 2^53 of zero, where the rendering graph takes the restriction.
        /// </remarks>
        [Fact]
        public void NoPlannedLookupComparesADecimalKey()
        {
            Given(orders: System.Array.Empty<string>(), products: new[] { """{"id":"p1","n":1}""" }, declared: Fractions);

            var text = RelOptUtil.toString(Plan("SELECT t.\"id\" FROM (VALUES (1, 1.00), (2, 2.5)) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING DECIMAL) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\""));
            text.Should().NotContain("CosmosLookupJoin", "no container column reads a DECIMAL: " + text);

            var plan = Plan("SELECT t.\"id\" FROM (VALUES (1, 1.00), (2, 1.0)) AS v(i, k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING DOUBLE) AS \"n\" FROM products AS c) AS t ON v.k = t.\"n\"");
            var join = FindLookup(plan);
            join.Should().NotBeNull("the container side is fetched by key: " + RelOptUtil.toString(plan));
            global::Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.ComparisonType(join!)!.getSqlTypeName().Should().Be(org.apache.calcite.sql.type.SqlTypeName.DOUBLE);
        }

        static CosmosLookupJoin? FindLookup(RelNode node)
        {
            if (node is CosmosLookupJoin join)
                return join;

            foreach (RelNode input in node.getInputs().toArray())
                if (FindLookup(input) is CosmosLookupJoin found)
                    return found;

            return null;
        }

        // ── Over a traversal ──────────────────────────────────────────────────────

        /// <summary>
        /// A lookup whose container side traverses an array restricts the documents and keeps every
        /// element of each.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The rule asks the logical subtree, where the traversal is a <c>Correlate</c> the binding walk
        /// knows; the node asks again at implementation, where it is a <see cref="CosmosUnnest"/>, which
        /// is a <c>SingleRel</c> and not a <c>Correlate</c>. The walk had no case for it, so the rule
        /// fired and <c>Prepare</c> threw "The lookup key can no longer be restricted." — after the
        /// planner had chosen the plan (soundness review, cause K).
        /// </para>
        /// <para>
        /// Restricting the document is sound: the <c>WHERE</c> runs after the <c>JOIN</c> and names a
        /// property of the document, so it keeps or drops every element of a document together, which
        /// is what the join on the document's key does.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task ALookupOverATraversalRestrictsTheDocumentAndKeepsItsElements()
        {
            Given(
                orders: new[]
                {
                    """{"DOC":{"id":"a"},"id":"a","_ts":1,"_etag":"e","customer":"c1"}""",
                },
                products: new[]
                {
                    """{"id":"a","name":"Trail Blazer"}""",
                    """{"id":"a","name":"Trail Blazer"}""",
                });

            // The container side projects document columns only. The element binds no path where a
            // rule decides (TODO.md, section 5), so a projection naming it is not pushed and the
            // container side is then not a statement to restrict. And no column list on the alias:
            // one puts a projection between the correlate and the uncollect, which is not the
            // traversal shape, and the array is unnested in process.
            var plan = Plan("SELECT o.id, p.\"name\" FROM orders o JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.name') AS \"name\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS t) p ON o.id = p.\"id\"");

            var text = RelOptUtil.toString(plan);
            text.Should().Contain("CosmosLookupJoin", "the container side is fetched by key: " + text);
            text.Should().Contain("CosmosUnnest", "and traversed at the service: " + text);

            var rows = await Execute(plan);
            rows.Should().HaveCount(2, "one row per element of the one document the key names");

            _productsExecutor.Executed.Should().ContainSingle();

            var statement = _productsExecutor.Executed[0];
            statement.Sql.Should().Contain("JOIN t0 IN c.tags");
            statement.Sql.Should().Contain($"c.id IN ({CosmosLookupJoin.KeyPrefix}0, ");
        }

        /// <summary>
        /// A container declaring <c>label</c> a string: the text key over it is the stored value.
        /// </summary>
        static readonly CosmosContainerMetadata Labelled = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
            { "type": "object", "properties": { "label": { "type": "string" } } }
            """)!));

        /// <summary>
        /// A container declaring <c>data.id</c> a canonical UUID: one spelling per value.
        /// </summary>
        static readonly CosmosContainerMetadata Parks = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
            { "type": "object",
              "properties": {
                "data": { "type": "object",
                  "properties": {
                    "id": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$" } } } } }
            """)!));

        /// <summary>
        /// A key whose restriction depends on what the container declares, over a traversal: a text
        /// key over a declared string, and a <c>UUID</c> key over a declared form.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Cause K, a second time.</b> The binding walk learned the converted traversal, and the
        /// lookup join rule's own walks did not: the container whose facts decide a text key, and the
        /// cast a <c>UUID</c> key is restricted through, were found by walks that knew the
        /// <c>Correlate</c> and not the <see cref="CosmosUnnest"/>. So the rule fired on the logical
        /// subtree and <c>Prepare</c> threw "The lookup key can no longer be restricted." on the
        /// converted one (review of the K fix, reproduced on the stub executor). A key on
        /// <c>id</c>, which needs neither, is the case the first fix covered.
        /// </para>
        /// <para>
        /// The rows are canned in the shape the pushed statement returns; what is asserted is that the
        /// plan implements and restricts, and that the rule and the node answer the key alike.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("text", "SELECT v.k, p.\"id\" FROM (VALUES ('x'), ('y')) AS v(k) JOIN (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.label') AS \"Label\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS t) AS p ON v.k = p.\"Label\"", "c.label IN ")]
        [InlineData("uuid", "SELECT o.\"id\", p.\"Id\" FROM (SELECT CAST(JSON_VALUE(o.\"DOC\", '$.parkId') AS UUID) AS \"ParkId\", o.\"id\" FROM orders AS o) AS o JOIN (SELECT CAST(JSON_VALUE(c.\"DOC\", '$.data.id') AS UUID) AS \"Id\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS t) AS p ON o.\"ParkId\" = p.\"Id\"", "c.data.id IN ")]
        public async Task ADeclaredKeyOverATraversalIsRestrictedAsTheRuleDecided(string kind, string sql, string restriction)
        {
            const string uuid = "0f8fad5b-d9cb-469f-a165-70867728950e";

            if (kind == "text")
                Given(
                    orders: System.Array.Empty<string>(),
                    products: new[] { """{"id":"1","Label":"x"}""", """{"id":"1","Label":"x"}""" },
                    declared: Labelled);
            else
                Given(
                    orders: new[] { """{"$f0":"o1","$f1":"0F8FAD5B-D9CB-469F-A165-70867728950E","id":"o1","ParkId":"0F8FAD5B-D9CB-469F-A165-70867728950E"}""" },
                    products: new[] { $$"""{"Id":"{{uuid}}"}""", $$"""{"Id":"{{uuid}}"}""" },
                    declared: Parks);

            var plan = Plan(sql);

            var text = RelOptUtil.toString(plan);
            text.Should().Contain("CosmosLookupJoin", "the container side is fetched by key: " + text);
            text.Should().Contain("CosmosUnnest", "and traversed at the service: " + text);

            // The rule asked the logical subtree; Prepare asks the converted one, of the facts the rule
            // decided under. Both must say the key is restricted, and restricted the same way.
            var logical = Find<org.apache.calcite.rel.core.Join>(PlanLogical(sql))!;
            var probe = ((java.lang.Integer)logical.analyzeCondition().rightKeys.get(0)).intValue();
            Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.TryProbeKey(logical.getRight(), probe, Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.ComparisonType(logical)!, container => CosmosRowFacts.Of(logical.getRight(), container, Apache.Calcite.Cosmos.Facts.OracleLicence.Key), out var ruleKey).Should().BeTrue("the rule restricts the logical subtree");

            var lookup = Find<CosmosLookupJoin>(plan)!;
            lookup.Facts.Should().NotBeNull("the rule hands the join the facts it decided under");
            Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.TryProbeKey(lookup.getRight(), lookup.ProbeKey, Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.ComparisonType(lookup)!, _ => lookup.Facts!, out var nodeKey).Should().BeTrue("the node restricts the converted one: " + RelOptUtil.toString(lookup.getRight()));
            nodeKey.Should().Be(ruleKey);

            var rows = await Execute(plan);
            rows.Should().HaveCount(2, "one row per element of the one document the key names");

            var statement = _productsExecutor.Executed.Should().ContainSingle().Which;
            statement.Sql.Should().Contain("JOIN t0 IN c.tags");
            statement.Sql.Should().Contain(restriction + "(" + CosmosLookupJoin.KeyPrefix + "0, ");
        }

        /// <summary>
        /// A text key is sent in the stored spelling of the container's target where it has one, read off the container the
        /// probe reads: under the emulator, which stores U+0000 and U+FDD0 escaped, a key holding either is bound as it is
        /// stored, so the restriction finds the document it names; on Azure as written.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Emulator)]
        [InlineData(CosmosServiceTarget.Azure)]
        public async Task ATextKeyIsBoundInTheStoredSpellingOfTheContainersTarget(CosmosServiceTarget target)
        {
            Given(
                orders: new[]
                {
                    """{"DOC":{"id":"a\u0000b"},"id":"a\u0000b","_ts":1,"_etag":"e","customer":"c1"}""",
                    """{"DOC":{"id":"\uFDD0"},"id":"\uFDD0","_ts":1,"_etag":"e","customer":"c2"}""",
                },
                products: new[] { """{"id":"1","Label":"a"}""" },
                declared: Labelled.WithServiceTarget(target));

            var plan = Plan("SELECT o.id, p.\"$.category\" FROM orders o JOIN products p ON o.id = p.id");
            RelOptUtil.toString(plan).Should().Contain("CosmosLookupJoin", "the container side is fetched by key");

            await Execute(plan);
            var keys = Keys(_productsExecutor.Executed.Should().ContainSingle().Which).Where(k => k is not null).Distinct().ToList();
            var expected = new[] { "a\u0000b", "\uFDD0" }.Select(k => target == CosmosServiceTarget.Emulator ? Apache.Calcite.Cosmos.Facts.EmulatorStoredText.Of(k) : k);
            keys.Should().BeEquivalentTo(expected, $"the keys are bound as {target} stores them");
        }

        /// <summary>
        /// A <c>UUID</c> key on a member whose name holds U+0000 is restricted only where the name is stored as it is
        /// spelled: under the emulator, which stores it escaped, <c>c["k\u0000"] IN (…)</c> would read nothing and the
        /// join would lose every row, so the key is no key there.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, true)]
        [InlineData(CosmosServiceTarget.Emulator, false)]
        public void AUuidKeyNamedWithAnEscapeIsRestrictedOnlyWhereItsNameIsStoredAsSpelled(CosmosServiceTarget target, bool restricted)
        {
            var declared = Products.WithServiceTarget(target).WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
                { "type": "object",
                  "properties": {
                    "k\u0000": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$" } } }
                """)!));
            Given(orders: System.Array.Empty<string>(), products: System.Array.Empty<string>(), declared: declared);

            var sql = "SELECT o.\"id\", p.\"Id\" FROM (SELECT CAST(JSON_VALUE(o.\"DOC\", '$.parkId') AS UUID) AS \"ParkId\", o.\"id\" FROM orders AS o) AS o JOIN (SELECT CAST(JSON_VALUE(c.\"DOC\", U&'$[\"k\\0000\"]') AS UUID) AS \"Id\" FROM products AS c) AS p ON o.\"ParkId\" = p.\"Id\"";
            var logical = Find<org.apache.calcite.rel.core.Join>(PlanLogical(sql))!;
            var probe = ((java.lang.Integer)logical.analyzeCondition().rightKeys.get(0)).intValue();

            Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.TryProbeKey(logical.getRight(), probe, Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosLookupJoinRule.ComparisonType(logical)!, container => CosmosRowFacts.Of(logical.getRight(), container, Apache.Calcite.Cosmos.Facts.OracleLicence.Key), out _).Should().Be(restricted);
        }

        /// <summary>
        /// Finds the first node of a type in a tree, looking through a Volcano subset to the node it
        /// was built from, or <c>null</c> where there is none.
        /// </summary>
        static T? Find<T>(RelNode node) where T : class
        {
            if (node is RelSubset subset)
                node = subset.getOriginal() ?? subset.getBest();

            if (node is T found)
                return found;

            var inputs = node.getInputs();
            for (var i = 0; i < inputs.size(); i++)
                if (Find<T>((RelNode)inputs.get(i)) is T inner)
                    return inner;

            return null;
        }

    }

}
