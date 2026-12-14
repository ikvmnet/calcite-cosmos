using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The completeness probe's tests (<see cref="OperatorCompleteness"/>): every operator Calcite holds, its calls placed and
    /// asked as a filter asks them, and as a connection delivers it; what today's path decides, held to a snapshot.
    /// </summary>
    public class OperatorCompletenessTests
    {

        /// <summary>Whether the suite runs at the gate's size, <c>COSMOS_PARTITION_GATE=1</c>.</summary>
        static bool Gate => Environment.GetEnvironmentVariable("COSMOS_PARTITION_GATE") == "1";

        /// <summary>
        /// Every operator's placed calls are decided as the snapshot records, <c>operator-decisions.tsv</c> at the pull
        /// request's size and <c>operator-decisions-full.tsv</c> at the gate's, with nothing declined by the oracle's wait:
        /// a decision a commit changes shows in its diff, and an operator the probe cannot build is listed as owed, a list
        /// the snapshot keeps from growing unseen.
        /// </summary>
        [Fact]
        public void EveryOperatorCalciteHoldsIsDecidedByTheGraph()
        {
            var watch = Stopwatch.StartNew();
            var (lines, declines) = OperatorCompleteness.Run(Gate);
            TestContext.Current.TestOutputHelper?.WriteLine($"{lines.Count} lines at the {(Gate ? "gate's" : "pull request's")} size in {watch.Elapsed.TotalSeconds:F1} s");
            declines.Should().BeEmpty("the graph's generation is built before the probe asks, so no question waits past its bound");
            if (Gate)
                OperatorCompleteness.FullTable(lines).Should().Equal(Snapshot.Read("Coverage/operator-decisions-full.tsv", OperatorCompleteness.FullHeader));
            else
                OperatorCompleteness.Table(lines).Should().Equal(Snapshot.Read("Coverage/operator-decisions.tsv", OperatorCompleteness.Header));
        }

        /// <summary>
        /// The measurement list is the one the crossing computes, and every row names what its candidates need rows of: a
        /// candidate whose write names no function, the value itself or a bound value, needs rows of the value as stored.
        /// </summary>
        [Fact]
        public void TheMeasurementListIsTheCrossings()
        {
            var measurements = OperatorCompleteness.Measurements();
            measurements.Where(l => l.Split('\t')[2].EndsWith("rows of ", StringComparison.Ordinal)).Should().BeEmpty();
            measurements.Should().Equal(Snapshot.Read("Coverage/operator-measurements.tsv", OperatorCompleteness.MeasurementsHeader));
        }

        /// <summary>
        /// Every type the probe's row reads a field as is one the adapter reads a document's value as
        /// (<see cref="CosmosReadableTypes"/>), and the readable types it holds no field of are the probe's owed profiles,
        /// which <c>TODO.md</c> lists: a type the reader gains is owed until the probe draws values of it.
        /// </summary>
        [Fact]
        public void TheProbesTypesAreTheReadableTypes()
        {
            var row = OperatorProbe.Row.Select(f => f.Type).Distinct().ToList();
            CosmosReadableTypes.All.Should().Contain(row);
            CosmosReadableTypes.All.Except(row).Select(t => t.getName()).Should().Equal(
                "TINYINT", "SMALLINT", "BIGINT", "DECIMAL", "FLOAT", "REAL", "TIME", "TIMESTAMP_TZ", "CHAR", "BINARY", "VARBINARY", "NULL", "ANY", "MULTISET", "MAP", "OTHER",
                "UUID", "VARIANT");
        }

        /// <summary>
        /// Writes both snapshots and the measurement list to the folder <c>COSMOS_OPERATOR_DECISIONS</c> names, or
        /// <c>TestResults/coverage</c>: the probe at the pull request's size and at the gate's.
        /// </summary>
        [Fact(Explicit = true)]
        public void WriteOperatorDecisions()
        {
            var folder = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_OPERATOR_DECISIONS") ?? Path.Combine("TestResults", "coverage"));
            var watch = Stopwatch.StartNew();
            var small = OperatorCompleteness.Run(false);
            var smallTime = watch.Elapsed;
            small.Declines.Should().BeEmpty();
            Snapshot.Write(Path.Combine(folder, "operator-decisions.tsv"), OperatorCompleteness.Header, OperatorCompleteness.Table(small.Lines));
            Snapshot.Write(Path.Combine(folder, "operator-measurements.tsv"), OperatorCompleteness.MeasurementsHeader, OperatorCompleteness.Measurements());

            watch.Restart();
            var full = OperatorCompleteness.Run(true);
            full.Declines.Should().BeEmpty();
            Snapshot.Write(Path.Combine(folder, "operator-decisions-full.tsv"), OperatorCompleteness.FullHeader, OperatorCompleteness.FullTable(full.Lines));
            File.WriteAllLines(Path.Combine(folder, "operator-decisions.report.txt"),
            [
                $"pull request's size: {small.Lines.Count} lines in {smallTime.TotalSeconds:F1} s, the connection's deliveries among them",
                $"gate's size: {full.Lines.Count} placed lines in {watch.Elapsed.TotalSeconds:F1} s",
                .. small.Lines.Where(l => l.Position == "probe owed").Select(l => $"probe owed: {l.Key}: {l.Decision}"),
            ]);
        }

    }

}
