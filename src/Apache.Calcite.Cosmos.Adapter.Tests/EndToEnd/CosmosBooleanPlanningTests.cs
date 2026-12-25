using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;

using FluentAssertions;
using Xunit;

using org.apache.calcite.avatica.util;
using org.apache.calcite.config;
using org.apache.calcite.jdbc;
using org.apache.calcite.plan;
using org.apache.calcite.plan.volcano;
using org.apache.calcite.prepare;
using org.apache.calcite.rel;
using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.parser;
using org.apache.calcite.sql.validate;
using org.apache.calcite.sql2rel;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// What a declared boolean does to a plan whose boolean column is a cast of the text accessor —
    /// the way a view gives a column the type. #181.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Without a declaration the cast is a parse, and nothing about it reaches the service.</b>
    /// Calcite reads <c>"TRUE"</c> as true and the service reads it as a string, so the comparison was
    /// weakened to a definedness test and every document with the flag was read to test it in process.
    /// Where the schema says the path holds a boolean the cast is the stored value, and the cast, the
    /// comparisons against a boolean, <c>NOT</c> and the truth tests are each written over the path.
    /// </para>
    /// <para>
    /// Planned with a bare Volcano planner; <c>CosmosSelfJoinTests</c> asks the same questions of a
    /// connection and compares the rows.
    /// </para>
    /// </remarks>
    public class CosmosBooleanPlanningTests
    {

        const string Unconditional = """
        { "properties": { "flag": { "type": "boolean" }, "kind": { "type": "string" } } }
        """;

        const string Discriminated = """
        {
          "oneOf": [
            { "properties": { "kind": { "const": "A" } } },
            { "properties": { "kind": { "const": "B" }, "flag": { "type": "boolean" } } }
          ]
        }
        """;

        const string AsString = """
        { "properties": { "flag": { "type": "string" } } }
        """;

        const string Flag = """CAST(JSON_VALUE(c."DOC", '$.flag' RETURNING VARCHAR) AS BOOLEAN)""";

        const string Kind = """JSON_VALUE(c."DOC", '$.kind')""";

        static CosmosContainerMetadata Container(string? schema) =>
            schema is null
                ? TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }))
                : TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/pk" }))
                    .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(schema)));

        static RelNode PlanToCosmos(string sql, CosmosContainerMetadata container)
        {
            var typeFactory = new JavaTypeFactoryImpl();
            var table = new CosmosTable(container);

            var rootSchema = CalciteSchema.createRootSchema(false);
            rootSchema.add("items", table);

            var properties = new java.util.Properties();
            properties.setProperty("caseSensitive", "true");

            var catalogReader = new CalciteCatalogReader(rootSchema, java.util.Collections.emptyList(), typeFactory, new CalciteConnectionConfigImpl(properties));
            var parsed = SqlParser.create(sql, SqlParser.config().withUnquotedCasing(Casing.UNCHANGED)).parseQuery();

            var operators = org.apache.calcite.sql.util.SqlOperatorTables.chain(
                SqlStdOperatorTable.instance(), Adapter.Sql.CosmosOperators.Instance);

            var validator = SqlValidatorUtil.newValidator(operators, catalogReader, typeFactory, SqlValidator.Config.DEFAULT);

            var planner = new VolcanoPlanner();
            planner.addRelTraitDef(ConventionTraitDef.INSTANCE);

            var cluster = RelOptCluster.create(planner, new RexBuilder(typeFactory));
            var converter = new SqlToRelConverter(null, validator, catalogReader, cluster, StandardConvertletTable.INSTANCE, SqlToRelConverter.config());
            var logical = converter.convertQuery(validator.validate(parsed), false, true).project();

            foreach (var rule in CosmosRules.GetRules(table.Convention))
                planner.addRule(rule);

            // To the CLR convention, so that a test the service cannot make is a plannable query
            // rather than a failure -- the case this class exists to tell apart.
            foreach (var rule in Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorRules.Rules())
                planner.addRule(rule);

            var desired = logical.getTraitSet().replace(Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorConvention.Instance).simplify();
            planner.setRoot(planner.changeTraits(logical, desired));

            return planner.findBestExp();
        }

        static RelNode FindCosmos(RelNode node)
        {
            if (node is CosmosRel)
                return node;

            var inputs = node.getInputs();
            for (var i = 0; i < inputs.size(); i++)
                if (FindCosmos((RelNode)inputs.get(i)) is RelNode found)
                    return found;

            return null!;
        }

        static (CosmosQuery Query, string Plan) Plan(string predicate, string? schema, string view = Flag)
        {
            var container = Container(schema);
            var best = PlanToCosmos($"""SELECT v."id" FROM (SELECT c."id", {view} AS f, {Kind} AS k FROM items AS c) AS v WHERE {predicate}""", container);

            var implementor = new CosmosImplementor(best.getCluster().getRexBuilder(), container);
            implementor.Visit(FindCosmos(best));

            return (implementor.Build(), RelOptUtil.toString(best).Trim().Replace("\r\n", "\n"));
        }

        /// <summary>
        /// Every test the issue names, written over the path, and nothing left in process.
        /// </summary>
        /// <remarks>
        /// Written as S proves them since the switch (h15). The bare column, the positive tests and <c>NOT</c>
        /// compare the path with a bound boolean — <c>c.flag = true</c>, <c>NOT (c.flag = true)</c> — which is
        /// undefined over an absent flag, where SQL's is unknown and keeps nothing either. The negative truth
        /// tests keep the absent path as SQL does, through the service's ternary, which takes its else over an
        /// undefined condition: <c>(c.flag = true) ? false : true</c>. <c>CosmosBooleanLogicMeasurementTests</c>
        /// measures the service's logic.
        /// </remarks>
        [Theory]
        [InlineData("v.f", "WHERE (c.flag = @p0)", true)]
        [InlineData("v.f IS TRUE", "(c.flag = @p0)", true)]
        [InlineData("v.f = TRUE", "(c.flag = @p0)", true)]
        [InlineData("v.f IS FALSE", "(NOT (c.flag = @p0))", true)]
        [InlineData("v.f = FALSE", "(c.flag = @p0)", false)]
        [InlineData("NOT v.f", "(NOT (c.flag = @p0))", true)]
        [InlineData("v.f IS NOT TRUE", "((c.flag = @p0) ? false : true)", true)]
        [InlineData("v.f IS NOT FALSE", "((NOT (c.flag = @p0)) ? false : true)", true)]
        [InlineData("v.f IS NULL", "(NOT IS_DEFINED(c.flag) OR IS_NULL(c.flag))", null)]
        public void ADeclaredBooleanIsTestedAtTheService(string predicate, string rendered, bool? bound)
        {
            var (query, plan) = Plan(predicate, Unconditional);

            query.Sql.Should().Contain(rendered, "the test is written over the stored boolean: " + query.Sql);
            plan.Should().NotContain("ClrCursorFilter", "and nothing is left to test in process: " + plan);

            if (bound is bool value)
                query.Parameters.Should().ContainSingle().Which.Value.Should().Be(value);
        }

        /// <summary>
        /// Under a <c>NOT</c> a positive truth test takes the absent path into account, where alone it
        /// need not.
        /// </summary>
        /// <remarks>
        /// <c>NOT (f IS TRUE AND k = 'x')</c> keeps a document with no flag — <c>IS TRUE</c> is false
        /// there, so the conjunction is — and the service's <c>NOT</c> over a bare comparison would be
        /// undefined there and keep nothing. Written inside a conjunction so that nothing folds the
        /// negation into the test before it reaches S, which writes the test as its two-valued ternary
        /// since the switch (h15): false over an absent flag, so the conjunction is.
        /// </remarks>
        [Fact]
        public void UnderANegationATruthTestStaysTwoValued()
        {
            var (query, plan) = Plan("NOT (v.f IS TRUE AND v.k = 'x')", Unconditional);

            query.Sql.Should().Contain("((c.flag = @p1) ? true : false)", query.Sql);
            plan.Should().NotContain("ClrCursorFilter", plan);
        }

        /// <summary>
        /// Without the declaration the cast is a parse of the text, which is not the service's value, and
        /// the test stays in process.
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData(AsString)]
        public void WithoutABooleanDeclarationTheTestStaysInProcess(string? schema)
        {
            foreach (var predicate in new[] { "v.f", "v.f IS TRUE", "v.f = TRUE", "NOT v.f", "v.f IS NOT TRUE" })
            {
                var (query, plan) = Plan(predicate, schema);

                query.Sql.Should().NotContain("c.flag = @", $"nothing says the path holds a boolean, for {predicate}: " + query.Sql);
                query.Sql.Should().NotContain("NOT c.flag", $"for {predicate}: " + query.Sql);
                plan.Should().Contain("ClrCursorFilter", $"so Calcite makes the test, for {predicate}: " + plan);
            }
        }

        /// <summary>
        /// A boolean declared only under a discriminator pushes beside the discriminator, and not without
        /// it.
        /// </summary>
        [Fact]
        public void AGuardedBooleanPushesBesideItsGuard()
        {
            var (guarded, guardedPlan) = Plan("v.k = 'B' AND v.f IS TRUE", Discriminated);

            guarded.Sql.Should().Contain("(c.flag = @", "the guard proves the type: " + guarded.Sql);
            guardedPlan.Should().NotContain("ClrCursorFilter", guardedPlan);

            var (bare, barePlan) = Plan("v.f IS TRUE", Discriminated);

            bare.Sql.Should().NotContain("c.flag = @", "with no guard nothing proves it: " + bare.Sql);
            barePlan.Should().Contain("ClrCursorFilter", barePlan);

            var (other, otherPlan) = Plan("v.k = 'A' AND v.f IS TRUE", Discriminated);

            other.Sql.Should().NotContain("c.flag = @", "and a guard proving another branch proves nothing about it: " + other.Sql);
            otherPlan.Should().Contain("ClrCursorFilter", otherPlan);
        }

        /// <summary>
        /// A behaviour clause substitutes a value the path does not hold, so a cast over one is not the
        /// stored value however the path is declared.
        /// </summary>
        [Fact]
        public void ABehaviourClauseIsNotTheStoredValue()
        {
            var (query, plan) = Plan("v.f IS TRUE", Unconditional,
                view: """CAST(JSON_VALUE(c."DOC", '$.flag' DEFAULT 'true' ON EMPTY) AS BOOLEAN)""");

            query.Sql.Should().NotContain("c.flag = @", query.Sql);
            plan.Should().Contain("ClrCursorFilter", plan);
        }

        /// <summary>
        /// Projected, the column is the stored boolean too, read back as one.
        /// </summary>
        /// <remarks>
        /// Guarded as the accessor is wherever it sits inside an expression, so a document holding an
        /// object at the path reads null, which is what the accessor — and so the cast — answers there.
        /// </remarks>
        [Fact]
        public void AProjectedBooleanIsTheStoredBoolean()
        {
            var container = Container(Unconditional);
            var best = PlanToCosmos($"""SELECT {Flag} AS f FROM items AS c""", container);

            var implementor = new CosmosImplementor(best.getCluster().getRexBuilder(), container);
            implementor.Visit(FindCosmos(best));

            implementor.Build().Sql.Should().Contain("(IS_PRIMITIVE(c.flag) ? c.flag : null)");
            RelOptUtil.toString(best).Should().NotContain("ClrCursorProject", "the cast is not left in process")
                .And.NotContain("ClrCursorCalc");
        }

        /// <summary>
        /// Projected, a truth test is two-valued, as SQL's is.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Written bare, <c>c.flag = true</c> is undefined over an absent flag, and the service leaves the
        /// property out of the row, which reads back null where SQL's <c>IS TRUE</c> answers false. The
        /// form the test takes under a <c>NOT</c> names the absent path and is two-valued by
        /// construction, and a value takes it for the same reason.
        /// </para>
        /// <para>
        /// The stored boolean is written as the guarded accessor here, as it is projected alone, and the
        /// form holds over it: the guard answers null or nothing where the path is absent or holds an
        /// object, and the comparison with <c>true</c> is false over either, whatever the service says
        /// of a type test over an absent path.
        /// </para>
        /// </remarks>
        [Fact]
        public void AProjectedTruthTestIsTwoValued()
        {
            var container = Container(Unconditional);
            var best = PlanToCosmos($"""SELECT {Flag} IS TRUE AS t FROM items AS c""", container);

            var implementor = new CosmosImplementor(best.getCluster().getRexBuilder(), container);
            implementor.Visit(FindCosmos(best));

            implementor.Build().Sql.Should().Be("SELECT VALUE { \"t\": (IS_DEFINED((IS_PRIMITIVE(c.flag) ? c.flag : null)) AND ((IS_PRIMITIVE(c.flag) ? c.flag : null) = @p0)) } FROM items c");
            RelOptUtil.toString(best).Should().NotContain("ClrCursorProject", "the test is not left in process")
                .And.NotContain("ClrCursorCalc");
        }

        /// <summary>
        /// A cast to a boolean of a <c>JSON_QUERY</c> typed <c>ANY</c> or <c>VARIANT</c> is no stored boolean, however the path
        /// is declared: the accessor is null over every scalar, a stored boolean among them, so Calcite makes the test, and of
        /// the path no more is sent than its kind.
        /// </summary>
        /// <remarks>
        /// Its type is the stored value's, which <c>TryStoredBoolean</c> took for the value: the cast was sent as
        /// <c>c.flag</c> and kept a stored <c>true</c>, where Calcite's cast is null.
        /// </remarks>
        [Theory]
        [InlineData("ANY")]
        [InlineData("VARIANT")]
        public void AJsonQueryTypedAsADocumentValueIsNoStoredBoolean(string returning)
        {
            foreach (var predicate in new[] { "v.f", "v.f IS TRUE", "v.f = TRUE", "v.f = FALSE", "NOT v.f", "v.f IS NOT FALSE" })
            {
                var (query, plan) = Plan(predicate, Unconditional, view: $"""CAST(JSON_QUERY(c."DOC", '$.flag' RETURNING {returning}) AS BOOLEAN)""");
                var where = query.Sql.Contains(" WHERE ", System.StringComparison.Ordinal) ? query.Sql[(query.Sql.IndexOf(" WHERE ", System.StringComparison.Ordinal) + 7)..] : "";

                System.Text.RegularExpressions.Regex.Replace(where, @"IS_(ARRAY|OBJECT|DEFINED|NULL)\(c\.flag\)", "").Should().NotContain("c.flag", $"for {predicate}: " + query.Sql);
                plan.Should().Contain("ClrCursorFilter", $"so Calcite makes the test, for {predicate}: " + plan);
            }
        }

    }

}
