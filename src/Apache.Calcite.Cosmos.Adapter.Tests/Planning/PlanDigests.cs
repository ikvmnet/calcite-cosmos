using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;

using FluentAssertions;

using org.apache.calcite.rel;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning
{

    /// <summary>
    /// Plans every statement the rendering check reads, executes none, and digests each plan: the planner corpus, the
    /// differential's statements without parameters, ternary logic partitioning's, and the one kind probe the
    /// differential leaves out; and after them the statements with parameters the check does not read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each is planned as the test that runs it plans it: the corpus through <see cref="PlannerHarness"/>, the
    /// differential's and the partitions' as <c>CosmosDifferentialTests.Run</c> plans them over every container it
    /// seeds, and the probe as <see cref="CosmosPushdownProbeTests"/> does. The order is fixed, so two runs compare line
    /// by line.
    /// </para>
    /// <para>
    /// <b>A statement with parameters is planned with no values</b>, as a prepared statement is planned before its values
    /// arrive, so a commit that claims to change no plan is compared over those too: the differential's, and a calendar
    /// date read through a cast and compared with a parameter (<see cref="DateCasts"/>), which the check does not read.
    /// They come after every statement it does, so the lines before them compare with a digest taken without them.
    /// </para>
    /// </remarks>
    internal static class PlanDigests
    {

        /// <summary>
        /// Every digest, one line a statement: the input, the statement's name or index, its text, and its digest.
        /// </summary>
        /// <param name="partitionedPredicates">How many of the partition run's predicates to plan the statements of.</param>
        /// <param name="reasoning">The reasoning every container is bound to, or <c>null</c> for the suite's shared one.</param>
        /// <param name="target">The service every container's statements are planned for.</param>
        public static IEnumerable<string> All(int partitionedPredicates, CosmosReasoning? reasoning = null, CosmosServiceTarget target = CosmosServiceTarget.Azure) =>
            Lines(RenderingInputs.All(partitionedPredicates, reasoning, target).Concat(Parameterised(reasoning, target)));

        /// <summary>
        /// The statements with parameters, each planned with no values: the differential's, over its containers, then the
        /// date casts over <see cref="Dates"/>.
        /// </summary>
        /// <param name="reasoning">The reasoning every container is bound to, or <c>null</c> for the suite's shared one.</param>
        /// <param name="target">The service every container's statements are planned for.</param>
        static IEnumerable<RenderingInputs.Statement> Parameterised(CosmosReasoning? reasoning, CosmosServiceTarget target)
        {
            var containers = CosmosDifferentialTests.Containers.Select(c => (reasoning is null ? c : c.WithReasoning(reasoning)).WithServiceTarget(target)).ToArray();
            foreach (var statement in RenderingInputs.Differential("parameters", CosmosDifferentialTests.ParameterisedStatements, containers))
                yield return statement;

            foreach (var statement in DateCastStatements(reasoning, target))
                yield return statement;
        }

        /// <summary>The date casts over <see cref="Dates"/>, each planned with no values, which the census plans too.</summary>
        /// <param name="reasoning">The reasoning the container is bound to, or <c>null</c> for the suite's shared one.</param>
        /// <param name="target">The service the statements are planned for.</param>
        internal static IEnumerable<RenderingInputs.Statement> DateCastStatements(CosmosReasoning? reasoning, CosmosServiceTarget target) =>
            RenderingInputs.Differential("dates", DateCasts, [(reasoning is null ? Dates : Dates.WithReasoning(reasoning)).WithServiceTarget(target)]);

        /// <summary>
        /// A container of its own for the date casts, declaring <c>d</c> a calendar date spelled <c>YYYY-MM-DD</c>: the
        /// stored form a date compared with a parameter is written in.
        /// </summary>
        static readonly CosmosContainerMetadata Dates = new CosmosContainerMetadata("dates", new[] { "/category" })
            .WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(
                """{ "type": "object", "properties": { "d": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } } }""")!));

        /// <summary>
        /// <c>d</c> read as a <c>DATE</c> and as a <c>TIMESTAMP</c>, compared with a parameter bare, cast to the cast's
        /// type and safely cast to it, under each comparison and <c>IN</c>: forty-two statements.
        /// </summary>
        /// <remarks>
        /// The cast reads day <c>00</c> as the month before's last day, where the stored text compares as itself, so what
        /// the comparison is written as at the service is a plan worth holding whichever writes it.
        /// </remarks>
        static IReadOnlyList<string> DateCasts =>
        [
            .. new[] { "DATE", "TIMESTAMP" }.SelectMany(type =>
            {
                var read = $"CAST(JSON_VALUE(c.\"DOC\", '$.d') AS {type})";
                return new[] { "?", $"CAST(? AS {type})", $"SAFE_CAST(? AS {type})" }.SelectMany(parameter =>
                    Comparisons.Select(op => $"{read} {op} {parameter}").Append($"{read} IN ({parameter}, {parameter})"));
            }).Select(predicate => "SELECT c.\"id\" FROM dates AS c WHERE " + predicate),
        ];

        /// <summary>The comparisons each date cast is planned under, before its <c>IN</c>.</summary>
        static readonly string[] Comparisons = ["=", "<>", "<", "<=", ">", ">="];

        /// <summary>
        /// The planner corpus's digests, one line a statement.
        /// </summary>
        /// <param name="reasoning">The reasoning every container is bound to, or <c>null</c> for the suite's shared one.</param>
        public static IEnumerable<string> Corpus(CosmosReasoning? reasoning = null) => Lines(RenderingInputs.Corpus(reasoning));

        /// <summary>
        /// The digests of the statements given, one line a statement.
        /// </summary>
        public static IEnumerable<string> Lines(IEnumerable<RenderingInputs.Statement> statements) =>
            statements.Select(s => Line(s.Input, s.Name, s.Sql, Of(s.Plan)));

        /// <summary>
        /// Plans the statements twice, each time in a reasoning of their own, the second under a switch and in the reasoning
        /// given, if one is; holds that the switch reached the planner, and that every digest is the same.
        /// </summary>
        /// <remarks>
        /// Every reasoning it plans in has its S build awaited first, the one given by whoever made it: a decline leaves its
        /// conjunct residual with no weakening, so a first question that waited past its bound on one side alone would change
        /// a digest no switch changed.
        /// </remarks>
        public static void Unchanged(Func<IDisposable> arm, Func<CosmosReasoning, IEnumerable<RenderingInputs.Statement>> statements, Action<CosmosReasoning> reached, CosmosReasoning? armed = null)
        {
            var off = Lines(statements(TestReasoning.Own())).ToList();
            armed ??= TestReasoning.Own();
            List<string> on;
            using (arm())
                on = Lines(statements(armed)).ToList();

            reached(armed);
            on.Should().Equal(off);
        }

        static string Line(string input, string name, string sql, PlanDigest digest) =>
            $"{input}\t{name}\t{PlanDigest.Escape(sql)}\t{digest}";

        /// <summary>
        /// Plans a statement and digests the plan: its text, each Cosmos subtree implemented, and each pushed filter's
        /// conjuncts as the statement the implementor renders from reads them.
        /// </summary>
        static PlanDigest Of(Func<RelNode> plan)
        {
            RelNode planned;
            try { planned = plan(); }
            catch (Exception e) { return new PlanDigest("fails: " + Failure(e), [], []); }

            var statements = new List<string>();
            var conjuncts = new List<string>();
            var filters = 0;

            foreach (var cosmos in Subtrees(planned, n => n is CosmosRel))
            {
                if (PlannerHarness.TableOf(cosmos) is not CosmosTable table)
                    continue;

                try
                {
                    statements.Add(Spell(PlannerHarness.Implement(cosmos, table.Container)));

                    foreach (CosmosFilter filter in Subtrees(cosmos, n => n is CosmosFilter, descend: true))
                        conjuncts.AddRange(ConjunctsOf(filter, cosmos.getCluster().getRexBuilder(), table.Container, filters++));
                }
                catch (Exception e)
                {
                    statements.Add("implements: " + Failure(e));
                }
            }

            return new PlanDigest(PlannerHarness.Explain(planned), statements, conjuncts);
        }

        static List<string> ConjunctsOf(CosmosFilter filter, RexBuilder rexBuilder, CosmosContainerMetadata container, int index)
        {
            // The statement the implementor rendered the filter from, remembered against the condition and the binding it
            // holds once the filter's input is implemented. A binding walked off the plan instead leaves an array's element
            // unbound, which the implementor binds to its alias, and reads another statement. The condition as it is sent,
            // the rendering form of the one the node holds.
            var implementor = new CosmosImplementor(rexBuilder, container);
            implementor.Visit(filter.getInput());

            var statement = CosmosFilterStatement.Of(filter.Sent(implementor), implementor.Fields, implementor.Readings, container, rexBuilder, implementor.RootAlias);
            var lines = Enumerable.Range(0, statement.Conjuncts.Count)
                .Select(i => $"{index}.{i} {statement.StratumOf(i)} {(statement.IsAdmitted(i) ? "admitted" : "residual")} {statement.Statement.Conjuncts[i].Digest}")
                .ToList();

            GC.KeepAlive(statement);
            return lines;
        }

        /// <summary>
        /// Whether a plan holds a condition a filter statement could be read off: a filter, or a join, correlate or unnest,
        /// which may carry one. What "no filter" means to the cost lines (line 27), read off the plan, never off what S was asked.
        /// </summary>
        internal static bool Filters(RelNode planned) => Subtrees(planned, n => n is org.apache.calcite.rel.core.Filter or org.apache.calcite.rel.core.Join
            or org.apache.calcite.rel.core.Correlate or CosmosUnnest).Any();

        /// <summary>
        /// The nodes a predicate holds of, in a walk from the root, left to right; beneath one only where asked.
        /// </summary>
        internal static IEnumerable<RelNode> Subtrees(RelNode node, Func<RelNode, bool> match, bool descend = false)
        {
            if (match(node))
            {
                yield return node;
                if (descend == false)
                    yield break;
            }

            for (var i = 0; i < node.getInputs().size(); i++)
                foreach (var found in Subtrees((RelNode)node.getInputs().get(i), match, descend))
                    yield return found;
        }

        /// <summary>
        /// A built statement: its text, its parameters in order, and where it is sent, a stored 30 and a stored "30"
        /// being two partitions; or that it is not sent at all.
        /// </summary>
        static string Spell(CosmosQuery query)
        {
            var text = query.Sql + " | " + string.Join(", ", query.Parameters.Select(p => p.Name + " = " + Spell(p.Value)));

            if (query.SendsNothing)
                text += " | sends nothing";

            if (query.PartitionKeyValues is { } key)
                text += " | routes " + string.Join(", ", key.Select(Spell)) + (query.PartitionKeyIsComplete ? "" : " (a prefix)");
            if (query.PointReadId is { } id)
                text += " | reads " + id;
            if (query.PointReadIds is { } ids)
                text += " | reads many " + string.Join(", ", ids);

            foreach (var slot in query.Unsent ?? [])
                text += " | converts " + Spell(slot);

            // What is sent where a value cannot be: each conjunct sent as true, and the fallback statement the reader then
            // reads, so that a listing sees both.
            foreach (var entry in query.Fallbacks ?? [])
                text += " | true for " + entry.Text + " where " + string.Join(", ", entry.Slots) + " cannot be sent" + (entry.Recheck is null ? "" : ", rechecked");
            if (query.Fallback is { } fallback)
                text += " | falls back to " + fallback.Unpaged;

            return text;
        }

        static string Spell(object? value) => value switch
        {
            null => "null",
            string s => JsonSerializer.Serialize(s),
            bool b => b ? "true" : "false",
            IFormattable f => value.GetType().Name + " " + f.ToString(null, CultureInfo.InvariantCulture),
            IDictionary d => "{" + string.Join(", ", d.Cast<DictionaryEntry>().Select(e => Spell(e.Key) + ": " + Spell(e.Value))) + "}",
            IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Select(Spell)) + "]",
            _ => value.GetType().Name + " " + value,
        };

        internal static string Failure(Exception e) => e.GetType().Name + ": " + e.Message.Split('\n')[0].TrimEnd('\r');

    }

}
