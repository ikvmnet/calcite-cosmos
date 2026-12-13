using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;

using org.apache.calcite.plan;
using org.apache.calcite.rel;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The census's capture of the suite, at the gate (sources <c>b</c>, <c>d</c>, <c>p</c> and <c>s</c>): where
    /// <c>COSMOS_OCCURRENCE_CAPTURE</c> names a file, every planner a connection or the harness makes is heard, its flow
    /// armed for the occurrence capture where no test armed it, and the nodes Volcano chooses walked once it has chosen,
    /// each occurrence appended to the file as a JSON line with the test it was planned in.
    /// </summary>
    internal static class OccurrenceSuiteCapture
    {

        /// <summary>The variable naming the file the suite's occurrences are appended to.</summary>
        public const string Variable = "COSMOS_OCCURRENCE_CAPTURE";

        /// <summary>Hooks every planner of the process where the variable names a file.</summary>
        [ModuleInitializer]
        internal static void ArmForTheSuite()
        {
            if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path)
                org.apache.calcite.runtime.Hook.PLANNER.add(new Hooked(new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true }));
        }

        /// <summary>
        /// The source a test's occurrences count under: the order inventory's and the yardstick's (<c>d</c>), the parameter
        /// planning tests' (<c>p</c>), the declared-fact and temporal tests' (<c>s</c>), and the rest of the suite's (<c>b</c>).
        /// </summary>
        public static string SourceOf(string test) =>
            test.Contains("CosmosSortInventoryTests", StringComparison.Ordinal) || test.Contains("CosmosDifferentialTests", StringComparison.Ordinal) && test.Contains("CalciteAllows", StringComparison.Ordinal) ? "d"
            : test.Contains("ParameterPlanningTests", StringComparison.Ordinal) ? "p"
            : test.Contains("DeclaredFact", StringComparison.Ordinal) || test.Contains("Temporal", StringComparison.Ordinal) || test.Contains("Dates", StringComparison.Ordinal) ? "s"
            : "b";

        /// <summary>Reads the occurrences a capture file holds.</summary>
        public static IEnumerable<Occurrence> Read(string path) =>
            File.ReadLines(path).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<Occurrence>(l)!);

        /// <summary>
        /// Handed each planner the process makes: arms the planning flow with a recorder of its own where no test armed one,
        /// and listens for the nodes the planner chooses.
        /// </summary>
        sealed class Hooked(TextWriter sink) : java.util.function.Consumer
        {

            public void accept(object o)
            {
                if (o is not RelOptPlanner planner)
                    return;

                // A test that armed an observer of its own keeps it; one this capture armed for an earlier planner is replaced.
                if (CosmosOccurrenceCapture.Observer is not (null or FlowRecorder))
                    return;

                var recorder = new FlowRecorder();
                CosmosOccurrenceCapture.Arm(recorder);
                planner.addListener(new Chosen(sink, recorder));
            }

            public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        }

        /// <summary>A planning flow's recorder, which the capture tells apart from a test's.</summary>
        sealed class FlowRecorder : ICosmosOccurrenceObserver
        {

            public OccurrenceRecorder Heard { get; } = new();

            public void Asked(string site, string position, org.apache.calcite.rex.RexNode node, string outcome, string? reason) => Heard.Asked(site, position, node, outcome, reason);

            public void Aggregated(string position, org.apache.calcite.rel.core.AggregateCall call, string outcome) => Heard.Aggregated(position, call, outcome);

        }

        /// <summary>The nodes a planner chooses, walked once it says it has chosen them all.</summary>
        sealed class Chosen(TextWriter sink, FlowRecorder recorder) : RelOptListener
        {

            readonly List<RelNode> _chosen = [];

            public void relChosen(RelOptListener.RelChosenEvent e)
            {
                if (e.getRel() is RelNode node)
                {
                    _chosen.Add(node);
                    return;
                }

                if (ChosenNodes.Root(e) is { } root)
                    _chosen.Insert(0, root);

                var test = TestContext.Current.Test?.TestDisplayName ?? "(no test)";
                var source = SourceOf(test);
                var said = OccurrenceCensus.Said(recorder.Heard.Take());
                var lines = new List<string>();
                foreach (var chosen in _chosen)
                {
                    try
                    {
                        foreach (var occurrence in OccurrenceCensus.Node(source, test, chosen, said, new HashSet<string>(), OccurrenceCensus.Heard))
                            lines.Add(JsonSerializer.Serialize(occurrence));
                    }
                    catch (Exception ex)
                    {
                        lines.Add(JsonSerializer.Serialize(new Occurrence(source, test, chosen.getRelTypeName(), "", 0, 0, "fails to walk", ex.GetType().Name)));
                    }
                }

                _chosen.Clear();
                lock (sink)
                    foreach (var line in lines)
                        sink.WriteLine(line);
            }

            public void relEquivalenceFound(RelOptListener.RelEquivalenceEvent e) { }

            public void ruleAttempted(RelOptListener.RuleAttemptedEvent e) { }

            public void ruleProductionSucceeded(RelOptListener.RuleProductionEvent e) { }

            public void relDiscarded(RelOptListener.RelDiscardedEvent e) { }

        }

    }

}
