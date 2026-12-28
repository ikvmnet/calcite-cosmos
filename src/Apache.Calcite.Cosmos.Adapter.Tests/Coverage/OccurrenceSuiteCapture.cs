using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts;

using org.apache.calcite.plan;
using org.apache.calcite.rel;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The census's capture of the suite, at the gate (sources <c>b</c>, <c>d</c>, <c>p</c> and <c>s</c>): where
    /// <c>COSMOS_OCCURRENCE_CAPTURE</c> names a file, every planner a connection or the harness makes is heard, its flow
    /// armed for the occurrence capture where no test armed it and for the rendering capture beside any observer a test
    /// armed, whose weakenings say which conjuncts the split rechecks, and the nodes Volcano chooses walked once it has
    /// chosen, each occurrence appended to the file as a JSON line with the test it was planned in. The flow is disarmed
    /// once they are walked, the observers before it restored, so that nothing a plan told the capture outlives the plan:
    /// armed until the next planner, the recorders held the statements a schema learned after the schema was let go.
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
                org.apache.calcite.runtime.Hook.PLANNER.add(For(new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true }));
        }

        /// <summary>What the capture hands <c>Hook.PLANNER</c>: each planner heard, its chosen nodes' occurrences written to the sink.</summary>
        internal static java.util.function.Consumer For(TextWriter sink) => new Hooked(sink);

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
                var occurrences = CosmosOccurrenceCapture.Arm(recorder);

                // The rendering capture beside the test's own observer, which is told all it was: one this capture armed for
                // an earlier planner is replaced, and the test's kept beneath it.
                var rendering = new FlowRendering(CosmosRenderingCapture.Observer is FlowRendering earlier ? earlier.Test : CosmosRenderingCapture.Observer);
                var renderings = CosmosRenderingCapture.Arm(rendering);
                planner.addListener(new Chosen(sink, recorder, rendering, [renderings, occurrences]));
            }

            public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        }

        /// <summary>A planning flow's recorder, which the capture tells apart from a test's.</summary>
        sealed class FlowRecorder : ICosmosOccurrenceObserver
        {

            public OccurrenceRecorder Heard { get; } = new();

            public void Asked(string site, string position, org.apache.calcite.rex.RexNode node, string outcome, string? reason) => Heard.Asked(site, position, node, outcome, reason);

            public void Aggregated(string position, org.apache.calcite.rel.core.AggregateCall call, string outcome, string? reason) => Heard.Aggregated(position, call, outcome, reason);

        }

        /// <summary>
        /// A planning flow's rendering observer: a recorder of the planner's own, whose weakenings the walk reads, which tells
        /// the observer a test armed, if any, all it is told.
        /// </summary>
        sealed class FlowRendering(ICosmosRenderingObserver? test) : ICosmosRenderingObserver
        {

            public ICosmosRenderingObserver? Test { get; } = test;

            public RenderingRecorder Recorder { get; } = new();

            public void Admitted(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters)
            {
                Test?.Admitted(statement, conjunct, text, parameters);
                ((ICosmosRenderingObserver)Recorder).Admitted(statement, conjunct, text, parameters);
            }

            public void Written(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters)
            {
                Test?.Written(statement, conjunct, text, parameters);
                ((ICosmosRenderingObserver)Recorder).Written(statement, conjunct, text, parameters);
            }

            public void Weakened(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters)
            {
                Test?.Weakened(statement, conjunct, text, parameters);
                ((ICosmosRenderingObserver)Recorder).Weakened(statement, conjunct, text, parameters);
            }

            public void Read(CosmosFilterStatement statement, AdmissionRound round)
            {
                Test?.Read(statement, round);
                ((ICosmosRenderingObserver)Recorder).Read(statement, round);
            }

        }

        /// <summary>
        /// The nodes a planner chooses, walked once it says it has chosen them all, and then the flow's armings undone, in
        /// the order given.
        /// </summary>
        sealed class Chosen(TextWriter sink, FlowRecorder recorder, FlowRendering rendering, IDisposable[] armings) : RelOptListener
        {

            readonly List<RelNode> _chosen = [];

            public void relChosen(RelOptListener.RelChosenEvent e)
            {
                if (e.getRel() is RelNode node)
                {
                    _chosen.Add(node);
                    return;
                }

                try
                {
                    if (ChosenNodes.Root(e) is { } root)
                        _chosen.Insert(0, root);

                    var test = TestContext.Current.Test?.TestDisplayName ?? "(no test)";
                    var source = SourceOf(test);
                    var said = OccurrenceCensus.Said(recorder.Heard.Take());
                    var weakened = OccurrenceCensus.WeakenedOf(rendering.Recorder);
                    var lines = new List<string>();
                    foreach (var chosen in _chosen)
                    {
                        try
                        {
                            foreach (var occurrence in OccurrenceCensus.Node(source, test, chosen, said, weakened, OccurrenceCensus.Heard))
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
                finally
                {
                    foreach (var arming in armings)
                        arming.Dispose();
                }
            }

            public void relEquivalenceFound(RelOptListener.RelEquivalenceEvent e) { }

            public void ruleAttempted(RelOptListener.RuleAttemptedEvent e) { }

            public void ruleProductionSucceeded(RelOptListener.RuleProductionEvent e) { }

            public void relDiscarded(RelOptListener.RelDiscardedEvent e) { }

        }

    }

}
