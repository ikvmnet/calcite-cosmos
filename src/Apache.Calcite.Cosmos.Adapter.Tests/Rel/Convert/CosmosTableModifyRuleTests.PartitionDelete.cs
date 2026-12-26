using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;

using Apache.Calcite.Extensions.Adapter.Cursor;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using org.apache.calcite.avatica.util;
using org.apache.calcite.config;
using org.apache.calcite.jdbc;
using org.apache.calcite.plan;
using org.apache.calcite.plan.volcano;
using org.apache.calcite.prepare;
using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rel.logical;
using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.parser;
using org.apache.calcite.sql.type;
using org.apache.calcite.sql.validate;
using org.apache.calcite.sql2rel;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Rel.Convert
{

    public partial class CosmosTableModifyRuleTests
    {

        /// <summary>
        /// Whether a <c>DELETE</c> that empties one logical partition is planned as the single request
        /// the service offers, and — more importantly — whether it declines to be where the account
        /// cannot do it.
        /// </summary>
        /// <remarks>
        /// The probe is stubbed on both answers: no Azure account the tests reach allows the request, and
        /// the emulator always does (<see cref="EndToEnd.CosmosPartitionDeleteTests"/>). That is the point
        /// of the gate: the recovery must be invisible where the answer is no.
        /// </remarks>
        public class PartitionDelete
        {

            static CosmosContainerMetadata Container(bool supported) =>
                TestReasoning.Bind(new CosmosContainerMetadata("products", new[] { "/category" })).WithPartitionKeyDeleteProbe(() => supported);

            /// <summary>
            /// A container the account allows the request over, whose documents a schema declares: a <c>kind</c> of <c>A</c> or
            /// <c>B</c>, and a <c>body</c> of any text or of the texts given.
            /// </summary>
            static CosmosTable Declared(string body = """{ "type": "string" }""") => new(Container(supported: true).WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(
                $$"""{ "type": "object", "required": ["kind", "body"], "properties": { "kind": { "enum": ["A", "B"] }, "body": {{body}}, "tags": { "type": "array", "items": { "type": "string" } } } }""")!)));

            /// <summary>
            /// Plans a statement as Chapter 21 has a host plan it, its sub-queries removed first.
            /// </summary>
            /// <param name="table">The container.</param>
            /// <param name="sql">The statement.</param>
            /// <param name="beneath">What to put beneath the statement's filter in place of the scan it reads, or <c>null</c>. No
            /// rule then moves the filter through it, so that the walk meets it.</param>
            static RelNode Plan(CosmosTable table, string sql, Func<RelNode, RelNode>? beneath = null)
            {
                var typeFactory = new JavaTypeFactoryImpl();

                var rootSchema = CalciteSchema.createRootSchema(false);
                rootSchema.add("products", table);

                var properties = new java.util.Properties();
                properties.setProperty("caseSensitive", "true");

                var catalogReader = new CalciteCatalogReader(rootSchema, java.util.Collections.emptyList(), typeFactory, new CalciteConnectionConfigImpl(properties));
                var parsed = SqlParser.create(sql, SqlParser.config().withUnquotedCasing(Casing.UNCHANGED)).parseStmt();
                var validator = SqlValidatorUtil.newValidator(
                    org.apache.calcite.sql.util.SqlOperatorTables.chain(SqlStdOperatorTable.instance(), Apache.Calcite.Cosmos.Adapter.Sql.CosmosOperators.Instance), catalogReader, typeFactory, SqlValidator.Config.DEFAULT);

                var planner = new VolcanoPlanner();
                planner.addRelTraitDef(ConventionTraitDef.INSTANCE);
                planner.addRelTraitDef(RelCollationTraitDef.INSTANCE);

                var cluster = RelOptCluster.create(planner, new RexBuilder(typeFactory));
                var converter = new SqlToRelConverter(null, validator, catalogReader, cluster, StandardConvertletTable.INSTANCE, SqlToRelConverter.config());
                var logical = EndToEnd.Corpus.PlannerHarness.Rewrite(converter.convertQuery(validator.validate(parsed), false, true).rel);
                if (beneath is not null)
                {
                    logical = Beneath(logical, beneath);
                    planner.setRuleDescExclusionFilter(java.util.regex.Pattern.compile("FilterProjectTransposeRule"));
                }

                foreach (var rule in CosmosRules.GetRules(table.Convention))
                    planner.addRule(rule);

                foreach (var rule in ClrCursorRules.Rules())
                    planner.addRule(rule);

                var desired = logical.getTraitSet().replace(ClrCursorConvention.Instance).simplify();
                planner.setRoot(planner.changeTraits(logical, desired));

                return planner.findBestExp();
            }

            /// <summary>
            /// A tree with the input of its one filter replaced.
            /// </summary>
            static RelNode Beneath(RelNode rel, Func<RelNode, RelNode> beneath)
            {
                var input = rel is Filter filter ? beneath(filter.getInput()) : Beneath(rel.getInput(0), beneath);
                return rel.copy(rel.getTraitSet(), java.util.Collections.singletonList(input));
            }

            static CosmosWriteOperation Write(RelNode plan)
            {
                var modify = Find<CosmosTableModify>(plan);
                modify.Should().NotBeNull();
                return modify!.Write;
            }

            static T? Find<T>(RelNode rel) where T : class
            {
                if (rel is T found)
                    return found;

                var inputs = rel.getInputs();
                for (var i = 0; i < inputs.size(); i++)
                    if (Find<T>((RelNode)inputs.get(i)) is T inner)
                        return inner;

                return null;
            }

            /// <remarks>
            /// The predicate names the partition and nothing else, so every row the scan would have
            /// read is a row the service will remove — which is what makes the single request faithful
            /// rather than merely cheaper.
            /// </remarks>
            [Fact]
            public void APartitionKeyOnlyDeleteBecomesOneRequestWhereTheAccountAllowsIt()
            {
                var modify = Find<CosmosTableModify>(Plan(new CosmosTable(Container(supported: true)), "DELETE FROM products WHERE \"$.category\" = 'bikes'"));

                modify.Should().NotBeNull();
                modify!.Write.Should().Be(CosmosWriteOperation.DeletePartition);
            }

            /// <remarks>
            /// The gate, and the reason it exists: the operation is a per-account preview, and an
            /// account without it answers 400. Planning the fast path there would turn a working
            /// statement into a failing one, which is the one thing a pushdown must never do.
            /// </remarks>
            [Fact]
            public void TheSameDeleteStaysARowAtATimeWhereTheAccountCannot()
            {
                var modify = Find<CosmosTableModify>(Plan(new CosmosTable(Container(supported: false)), "DELETE FROM products WHERE \"$.category\" = 'bikes'"));

                modify.Should().NotBeNull();
                modify!.Write.Should().Be(CosmosWriteOperation.Delete);
            }

            /// <remarks>
            /// A residual conjunct means the statement asked for some of the partition, and the service
            /// would empty all of it — data loss rather than a slow plan.
            /// </remarks>
            [Fact]
            public void AResidualPredicateStaysARowAtATime()
            {
                var modify = Find<CosmosTableModify>(Plan(new CosmosTable(Container(supported: true)), "DELETE FROM products WHERE \"$.category\" = 'bikes' AND \"_ts\" > 5"));

                modify.Should().NotBeNull();
                modify!.Write.Should().Be(CosmosWriteOperation.Delete);
            }

            /// <remarks>
            /// An <c>id</c> alongside the key is a single-document delete, which the per-row path
            /// already does with a point operation.
            /// </remarks>
            [Fact]
            public void ADeleteNamingAnIdStaysARowAtATime()
            {
                var modify = Find<CosmosTableModify>(Plan(new CosmosTable(Container(supported: true)), "DELETE FROM products WHERE \"$.category\" = 'bikes' AND \"id\" = 'x'"));

                modify.Should().NotBeNull();
                modify!.Write.Should().Be(CosmosWriteOperation.Delete);
            }

            const string MayFail = "NOT (CAST(JSON_VALUE(c.\"DOC\", '$.body') AS INTEGER) = 1 AND JSON_VALUE(c.\"DOC\", '$.kind') = 'C')";

            const string MayFailOr = "(CAST(JSON_VALUE(c.\"DOC\", '$.body') AS INTEGER) = 1 OR JSON_VALUE(c.\"DOC\", '$.kind') <> 'C')";

            /// <summary>
            /// A sub-query beside the key keeps some of the partition, and Calcite's removal of it leaves the key alone in the
            /// filter, over the correlate that does the keeping.
            /// </summary>
            [Theory]
            [InlineData("EXISTS (SELECT 1 FROM UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS t(v) WHERE t.v = 'old')")]
            [InlineData("EXISTS (SELECT 1 FROM products AS d WHERE JSON_VALUE(d.\"DOC\", '$.ref') = c.\"id\")")]
            [InlineData("JSON_VALUE(c.\"DOC\", '$.label') IN (SELECT t.v FROM UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS t(v))")]
            public void ASubQueryBesideTheKeyStaysARowAtATime(string condition)
            {
                Write(Plan(Declared(), $"DELETE FROM products AS c WHERE c.\"$.category\" = 'bikes' AND {condition}"))
                    .Should().Be(CosmosWriteOperation.Delete);
            }

            /// <summary>
            /// What stands beneath the key's filter keeps fewer rows, or may fail on one, and the single request would drop it;
            /// a projection that passes the columns along does neither.
            /// </summary>
            [Theory]
            [InlineData("nothing", CosmosWriteOperation.DeletePartition)]
            [InlineData("a projection of its columns", CosmosWriteOperation.DeletePartition)]
            [InlineData("a second condition", CosmosWriteOperation.Delete)]
            [InlineData("a page of one", CosmosWriteOperation.Delete)]
            [InlineData("a projection that computes", CosmosWriteOperation.Delete)]
            public void OnlyTheScanAndItsColumnsStandBeneathTheKeysFilter(string beneath, CosmosWriteOperation write)
            {
                Write(Plan(Declared(), "DELETE FROM products AS c WHERE c.\"$.category\" = 'bikes'", scan => Over(scan, beneath)))
                    .Should().Be(write, "beneath the key's filter stands {0}", beneath);
            }

            static RelNode Over(RelNode scan, string beneath)
            {
                var rex = scan.getCluster().getRexBuilder();
                var columns = new java.util.ArrayList();
                for (var i = 0; i < scan.getRowType().getFieldCount(); i++)
                    columns.add(rex.makeInputRef(scan, i));

                var names = new java.util.ArrayList(scan.getRowType().getFieldNames());
                switch (beneath)
                {
                    case "nothing":
                        return scan;
                    case "a projection of its columns":
                        // Two of them swapped, so that it is no identity, which a planner may remove.
                        java.util.Collections.swap(columns, 1, 3);
                        return LogicalProject.create(scan, java.util.Collections.emptyList(), columns, names, java.util.Collections.emptySet());
                    case "a second condition":
                        return LogicalFilter.create(scan, rex.makeCall(SqlStdOperatorTable.EQUALS, rex.makeInputRef(scan, 1), rex.makeLiteral("x")));
                    case "a page of one":
                        return LogicalSort.create(scan, RelCollations.EMPTY, null, rex.makeExactLiteral(java.math.BigDecimal.ONE));
                    case "a projection that computes":
                        var body = rex.makeCall(SqlStdOperatorTable.JSON_VALUE, rex.makeInputRef(scan, 0), rex.makeLiteral("$.body"));
                        columns.add(rex.makeAbstractCast(rex.getTypeFactory().createSqlType(SqlTypeName.INTEGER), body, false));
                        names.add("n");
                        return LogicalProject.create(scan, java.util.Collections.emptyList(), columns, names, java.util.Collections.emptySet());
                    default:
                        throw new ArgumentOutOfRangeException(nameof(beneath), beneath, null);
                }
            }

            /// <summary>
            /// A condition the schema makes true wherever it does not fail is still one Calcite fails on, and the single request
            /// would evaluate it on no document.
            /// </summary>
            [Theory]
            [InlineData(MayFail)]
            [InlineData(MayFailOr)]
            public void AConditionThatMayFailBesideTheKeyStaysARowAtATime(string condition)
            {
                Write(Plan(Declared(), $"DELETE FROM products AS c WHERE c.\"$.category\" = 'bikes' AND {condition}"))
                    .Should().Be(CosmosWriteOperation.Delete);
            }

            /// <summary>
            /// The key's own equality is not asked whether it can fail: each of these fails only on a document of another
            /// partition.
            /// </summary>
            [Theory]
            [InlineData("""{ "type": "integer" }""", "RETURNING INTEGER) = 5")]
            [InlineData("{ }", "RETURNING BOOLEAN) = TRUE")]
            public void AKeyReadAsItsTypeIsStillOneRequest(string key, string equals)
            {
                Write(Plan(Keyed(key), $"DELETE FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.category' {equals}"))
                    .Should().Be(CosmosWriteOperation.DeletePartition);
            }

            /// <summary>
            /// A container the account allows the request over, whose documents each hold a key as declared.
            /// </summary>
            static CosmosTable Keyed(string key) => new(Container(supported: true).WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(
                $$"""{ "type": "object", "required": ["category"], "properties": { "category": {{key}} } }""")!)));

            /// <summary>
            /// An equality on the key that names a partition may hold of none of its documents: a declared integer's text
            /// <c>'007'</c> names 7, whose text is <c>'7'</c>, and beside the key's own equality stands one with another value.
            /// </summary>
            [Theory]
            [InlineData("""{ "type": "integer" }""", "JSON_VALUE(c.\"DOC\", '$.category') = '007'", CosmosWriteOperation.Delete)]
            [InlineData("""{ "type": "integer" }""", "JSON_VALUE(c.\"DOC\", '$.category') IN ('7.0')", CosmosWriteOperation.Delete)]
            [InlineData("""{ "enum": [5.5, 7.25] }""", "JSON_VALUE(c.\"DOC\", '$.category') = '5.50'", CosmosWriteOperation.Delete)]
            [InlineData("{ }", "c.\"$.category\" = 'a' AND JSON_VALUE(c.\"DOC\", '$.category' RETURNING ANY) = 5", CosmosWriteOperation.Delete)]
            [InlineData("{ }", "c.\"$.category\" = 'a' AND JSON_VALUE(c.\"DOC\", '$.category' RETURNING VARIANT) = 'b'", CosmosWriteOperation.Delete)]
            [InlineData("{ }", "JSON_VALUE(c.\"DOC\", '$.category' RETURNING DECIMAL) = 6 AND c.\"$.category\" = '5'", CosmosWriteOperation.Delete)]
            [InlineData("{ }", "c.\"$.category\" = 'a' AND JSON_VALUE(c.\"DOC\", '$.category') = 'a'", CosmosWriteOperation.DeletePartition)]
            public void AnEqualityOnTheKeyHoldsOfThePartitionItNames(string key, string condition, CosmosWriteOperation write)
            {
                Write(Plan(Keyed(key), $"DELETE FROM products AS c WHERE {condition}")).Should().Be(write);
            }

            /// <summary>
            /// A condition the schema makes true, and that fails on no document the schema allows, says nothing beside the key.
            /// </summary>
            [Theory]
            [InlineData("JSON_VALUE(c.\"DOC\", '$.kind') <> 'C'", """{ "type": "string" }""")]
            [InlineData("JSON_VALUE(c.\"DOC\", '$.kind') IN ('A', 'B')", """{ "type": "string" }""")]
            [InlineData(MayFail, """{ "enum": ["1", "2"] }""")]
            public void AConditionTrueOfEveryDocumentBesideTheKeyIsStillOneRequest(string condition, string body)
            {
                Write(Plan(Declared(body), $"DELETE FROM products AS c WHERE c.\"$.category\" = 'bikes' AND {condition}"))
                    .Should().Be(CosmosWriteOperation.DeletePartition);
            }

            /// <remarks>
            /// The capability is asked at most once, and only where a statement could use it — a plan
            /// with no whole-partition delete in it must not pay for a round trip it cannot spend.
            /// </remarks>
            [Fact]
            public void TheCapabilityIsNotProbedForAStatementThatCannotUseIt()
            {
                var probes = 0;
                var container = TestReasoning.Bind(new CosmosContainerMetadata("products", new[] { "/category" }))
                    .WithPartitionKeyDeleteProbe(() => { probes++; return true; });

                var table = new CosmosTable(container);

                Plan(table, "DELETE FROM products WHERE \"id\" = 'x'");
                probes.Should().Be(0, "the predicate does not pin the partition key, so the capability cannot matter");

                Plan(table, "DELETE FROM products WHERE \"$.category\" = 'bikes'");
                probes.Should().Be(1, "asked once for the statement that could use it");

                Plan(table, "DELETE FROM products WHERE \"$.category\" = 'shoes'");
                probes.Should().Be(1, "and remembered thereafter");
            }

        }

    }

}
