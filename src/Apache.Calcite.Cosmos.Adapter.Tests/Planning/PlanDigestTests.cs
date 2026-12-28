using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;

using FluentAssertions;

using org.apache.calcite.rel;

using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning
{

    /// <summary>
    /// The plan digests (<see cref="PlanDigests"/>), which hold a commit that claims to change no plan to the claim.
    /// </summary>
    public class PlanDigestTests
    {

        /// <summary>
        /// Writes every digest to <c>TestResults/rendering/plan-digests.tsv</c>, or to the file
        /// <c>COSMOS_PLAN_DIGESTS</c> names: the partition run's first 200 predicates, or its 1,000 where
        /// <c>COSMOS_PARTITION_GATE=1</c>; every statement planned over one harness schema, its build awaited first,
        /// and no question S was asked declined. Planned for Azure, or for the emulator, as an emulator leg plans, where
        /// <c>COSMOS_PLAN_DIGESTS_TARGET=emulator</c>.
        /// </summary>
        /// <remarks>
        /// Run at a commit's parent and at the commit, with <c>-explicit only</c>. The two files must be byte-equal,
        /// and any difference refutes the claim.
        /// </remarks>
        [Fact(Explicit = true)]
        public void WriteDigests()
        {
            var path = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_PLAN_DIGESTS") ?? Path.Combine("TestResults", "rendering", "plan-digests.tsv"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var harness = new HarnessReasonings();
            var reasoning = harness.Make();
            using (harness.Planning())
                File.WriteAllText(path, string.Join("\n", PlanDigests.All(CosmosDifferentialTests.PartitionedPredicates, reasoning, Target)) + "\n");

            // A decline leaves its conjunct residual with no weakening, a plan changed for a reason no row gives, so a
            // parent's and a commit's digests could differ where neither commit changed a plan. Every statement is planned
            // in the harness's reasoning, which a table that made its own, or was bound to another, would fail.
            TestContext.Current.TestOutputHelper?.WriteLine($"the harness's reasonings: {harness.Counts}");
            harness.Counts.Declines.Should().Be(0, "a decline changes a plan for a reason no row gives");
        }

        static CosmosServiceTarget Target => string.Equals(Environment.GetEnvironmentVariable("COSMOS_PLAN_DIGESTS_TARGET"), "emulator", StringComparison.OrdinalIgnoreCase)
            ? CosmosServiceTarget.Emulator : CosmosServiceTarget.Azure;

        /// <summary>
        /// Line 22: the corpus planned twice in one process digests alike with S writing: what a planning run leaves behind
        /// in the oracle's memory changes no later plan, or a digest compared across two commits would compare the order
        /// they ran in; the memory the harness schema's, both passes over one harness.
        /// </summary>
        [Fact]
        public void TheDigestsAreDeterministic() => CorpusPasses.Twice.Value.Passes[1].Select(s => s.Line).Should().Equal(CorpusPasses.Twice.Value.Passes[0].Select(s => s.Line));

        /// <summary>
        /// Lines 26 and 27, riding the same two passes over one harness schema: the second plan of each statement opens no
        /// bundle, every question a remembered answer, the translator's bridge's among them; a statement whose plan holds no
        /// filter opens none for a filter in either; and no question the harness's reasoning was asked, the bridge's among
        /// them, declined (line 20).
        /// </summary>
        [Fact]
        public void RepeatsOpenNoBundle()
        {
            var (first, again) = (CorpusPasses.Twice.Value.Passes[0], CorpusPasses.Twice.Value.Passes[1]);
            var unfiltered = first.Where(s => s.Filtered == false).Select(s => s.Sql).ToHashSet();
            TestContext.Current.TestOutputHelper?.WriteLine($"{first.Length} statements: {first.Sum(s => s.Bundles)} bundles first, {again.Sum(s => s.Bundles)} again; {unfiltered.Count} with no filter; the harness's reasoning: {CorpusPasses.Twice.Value.Counts}");
            CorpusPasses.Twice.Value.Counts.Declines.Should().Be(0, "no question declines in CI");
            again.Where(s => s.Bundles > 0).Select(s => $"{s.Bundles}: {s.Sql}").Should().BeEmpty("a plan again asks S only what it remembers");
            first.Concat(again).Where(s => unfiltered.Contains(s.Sql) && s.Filters > 0).Select(s => s.Sql).Should().BeEmpty("a statement with no filter asks S of no filter");
            unfiltered.Should().NotBeEmpty();
            first.Sum(s => s.Bundles).Should().BePositive("S was asked");
        }

        /// <summary>
        /// While a harness plans, a table over a fixture that made a reasoning of its own fails, and so does one bound to the
        /// suite's reasoning, which no count of the harness's reads; outside one, the suite's is the fixtures'.
        /// </summary>
        [Fact]
        public void AHarnessFailsATableOutsideItsReasonings()
        {
            var unbound = new CosmosContainerMetadata("apart", ["/pk"]);
            var shared = TestReasoning.Bind(unbound);
            using (new HarnessReasonings().Planning())
            {
                FluentActions.Invoking(() => TestReasoning.Checked(new CosmosTable(unbound), unbound)).Should().Throw<InvalidOperationException>("a table over an unbound fixture makes a reasoning of its own");
                FluentActions.Invoking(() => TestReasoning.Checked(new CosmosTable(shared), shared)).Should().Throw<InvalidOperationException>("the harness counts nothing of the suite's reasoning");
            }

            TestReasoning.Checked(new CosmosTable(shared), shared).Container.Reasoning.Should().BeSameAs(TestReasoning.Shared);
        }

    }

}
