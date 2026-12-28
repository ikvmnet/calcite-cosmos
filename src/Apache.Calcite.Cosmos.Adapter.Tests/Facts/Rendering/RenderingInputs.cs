using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus;
using Apache.Calcite.Cosmos.Adapter.Tests.Planning;

using org.apache.calcite.rel;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.util;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// Every statement the rendering check reads, each planned as the test that runs it plans it: the planner corpus, the
    /// differential's statements without parameters, ternary logic partitioning's, and the one kind probe the differential
    /// leaves out. Read off those tests' own lists, in a fixed order; the plan digests (<see cref="PlanDigests"/>) plan the
    /// same.
    /// </summary>
    internal static class RenderingInputs
    {

        /// <summary>
        /// The differential's containers, each in a reasoning of its own: what the plants and the recall plan over. Each
        /// one's S build is awaited here, once, as <see cref="TestReasoning.Shared"/>'s is: the first plan over a container
        /// would otherwise wait for it at most its bound and decline past it, and which test plans over it first is the
        /// run's order.
        /// </summary>
        public static readonly CosmosContainerMetadata[] Containers = Built([.. CosmosDifferentialTests.Containers.Select(c => c.WithReasoning(new CosmosReasoning()))]);

        /// <summary>
        /// The containers, every one's S build started before any is awaited and all of them awaited: for a test that binds
        /// containers to reasonings of its own.
        /// </summary>
        public static CosmosContainerMetadata[] Built(CosmosContainerMetadata[] containers)
        {
            Task.WaitAll(containers.Select(c => c.Reasoning!.Rendering.Ready).ToArray());
            return containers;
        }

        /// <summary>Every input statement.</summary>
        /// <param name="partitionedPredicates">How many of the partition run's predicates to plan the statements of.</param>
        /// <param name="reasoning">The reasoning every container is bound to, or <c>null</c> for the suite's shared one.</param>
        /// <param name="target">The service every container's statements are planned for: Azure, or the emulator, as an emulator leg plans.</param>
        public static IEnumerable<Statement> All(int partitionedPredicates, CosmosReasoning? reasoning = null, CosmosServiceTarget target = CosmosServiceTarget.Azure)
        {
            foreach (var statement in Corpus(reasoning, target))
                yield return statement;

            var containers = CosmosDifferentialTests.Containers.Select(c => (reasoning is null ? c : c.WithReasoning(reasoning)).WithServiceTarget(target)).ToArray();
            foreach (var statement in Differential("differential", CosmosDifferentialTests.Statements, containers))
                yield return statement;

            foreach (var statement in Differential("partitions", CosmosDifferentialTests.PartitionStatements(partitionedPredicates), containers))
                yield return statement;

            var kinds = containers.Single(c => c.Name == "kinds");
            foreach (var (name, where) in CosmosPushdownProbeTests.KindProbes.Where(p => p.Where.Contains("IS_DEFINED", StringComparison.Ordinal)))
            {
                var sql = $"SELECT c.\"id\" FROM kinds AS c WHERE {where}";
                yield return new("probe", name, sql, () => CosmosPushdownProbeTests.Plan(sql, kinds));
            }
        }

        /// <summary>
        /// A comparison with a parameter left residual beside an admitted equality (spec g05), whose weakening is presence
        /// alone: the check run's, beside <see cref="All"/>, which the plan digests plan and so does not grow. A text
        /// inequality over <c>typed</c>'s undeclared label, which the translator does not push against a parameter; over the
        /// accessor, whose text types the parameter, where a raw accessor's <c>ANY</c> leaves it untyped and the statement
        /// fails to plan.
        /// </summary>
        /// <param name="reasoning">The reasoning every container is bound to, or <c>null</c> for the suite's shared one.</param>
        public static Statement Parameterised(CosmosReasoning? reasoning = null)
        {
            var containers = CosmosDifferentialTests.Containers.Select(c => reasoning is null ? c : c.WithReasoning(reasoning)).ToArray();
            return Differential("probe", [ParameterisedSql], containers).Single() with { Name = ParameterisedResidual };
        }

        internal const string ParameterisedResidual = "a parameterised residual",
            ParameterisedSql = "SELECT c.\"id\" FROM typed AS c WHERE c.\"$.category\" = 'a' AND JSON_VALUE(c.\"DOC\", '$.label') <> ?";

        /// <summary>
        /// A typed reading compared with a fraction, residual beside an admitted equality: Calcite compares it through a cast
        /// to <c>DECIMAL</c> the loader reads no reading of, so the conjunct is opaque and S proves no presence, where J
        /// keeps <c>IS_DEFINED</c> (O7's loss 5, the check run's, beside <see cref="All"/>, as <see cref="Parameterised"/> is).
        /// </summary>
        /// <param name="reasoning">The reasoning every container is bound to, or <c>null</c> for the suite's shared one.</param>
        public static Statement CastOfTyped(CosmosReasoning? reasoning = null)
        {
            var containers = CosmosDifferentialTests.Containers.Select(c => reasoning is null ? c : c.WithReasoning(reasoning)).ToArray();
            return Differential("probe", [CastOfTypedSql], containers).Single() with { Name = CastOfTypedResidual };
        }

        internal const string CastOfTypedResidual = "a typed reading compared through a cast",
            CastOfTypedSql = "SELECT c.\"id\" FROM typed AS c WHERE c.\"$.category\" = 'a' AND JSON_VALUE(c.\"DOC\", '$.label' RETURNING INTEGER) >= 2.5";

        /// <summary>The planner corpus, planned through one harness.</summary>
        /// <param name="reasoning">The reasoning every container is bound to, or <c>null</c> for the suite's shared one.</param>
        /// <param name="target">The service every container's statements are planned for.</param>
        public static IEnumerable<Statement> Corpus(CosmosReasoning? reasoning = null, CosmosServiceTarget target = CosmosServiceTarget.Azure)
        {
            var harness = new PlannerHarness(reasoning, target);
            foreach (var query in PlannerQueries.All)
                yield return new("corpus", query.Name, query.Sql, () => harness.PlanToAsync(query.Sql));
        }

        /// <summary>
        /// Statements over the given containers, planned as the differential plans them, each named by its index and carrying
        /// it, so a statement a test renames keeps its place in the input.
        /// </summary>
        internal static IEnumerable<Statement> Differential(string input, IReadOnlyList<string> statements, CosmosContainerMetadata[] containers) =>
            statements.Select((sql, i) => new Statement(input, i.ToString(CultureInfo.InvariantCulture), sql, () => Differential(sql, containers), i));

        /// <summary>
        /// The planning half of <c>CosmosDifferentialTests.Run</c> with the pushdown rules: the same schema, operators,
        /// traits, rules and calc pass, and nothing executed.
        /// </summary>
        static RelNode Differential(string sql, IReadOnlyList<CosmosContainerMetadata> containers) => PlannerHarness.Plan(sql, containers, SqlOperatorTables.chain(SqlStdOperatorTable.instance(),
            SqlLibraryOperatorTableFactory.INSTANCE.getOperatorTable(java.util.EnumSet.of(SqlLibrary.MYSQL, SqlLibrary.SPARK, SqlLibrary.HIVE, SqlLibrary.BIG_QUERY))),
            collations: true, calc: true);

        /// <summary>An input statement: which input, its name or index, its text, how to plan it, and its index within the input, or -1.</summary>
        internal sealed record Statement(string Input, string Name, string Sql, Func<RelNode> Plan, int Index = -1);

    }

}
