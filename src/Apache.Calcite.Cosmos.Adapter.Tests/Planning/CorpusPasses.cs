using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;

using org.apache.calcite.rel;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning
{

    /// <summary>
    /// The corpus planned twice over one harness schema, once a process, which the digest tests and the repeated-planning
    /// test read: a reasoning of its own, its build awaited first, and one harness's tables, each statement in a flow S
    /// writes through that schema's oracle, as production does since the switch: admission, and the split's weakenings,
    /// which read the closing bundle where one answers them.
    /// </summary>
    internal static class CorpusPasses
    {

        /// <summary>
        /// One statement's plan in a pass: its text, its digest, the bundles its plan opened, those its filters opened apart
        /// from the questions the translator's bridge asked (<see cref="RenderingCostSample.Bridge"/>), whether its plan holds
        /// a filter, and the harness's counts before and after it.
        /// </summary>
        internal sealed record Planned(string Sql, string Line, int Bundles, int Filters, bool Filtered, (long Hits, long Bundles, long Declines) Before, (long Hits, long Bundles, long Declines) After);

        /// <summary>Both passes, and the harness's counts after both (line 22).</summary>
        public static readonly Lazy<(Planned[][] Passes, (long Hits, long Bundles, long Declines) Counts)> Twice = new(() =>
        {
            var harness = new HarnessReasonings();
            var reasoning = harness.Make();
            using (harness.Planning())
            {
                var corpus = RenderingInputs.Corpus(reasoning).ToList();
                return ([Pass(corpus, harness), Pass(corpus, harness)], harness.Counts);
            }
        });

        static Planned[] Pass(IReadOnlyList<RenderingInputs.Statement> corpus, HarnessReasonings harness) => [.. corpus.Select(statement =>
        {
            RelNode? planned = null;
            var before = harness.Counts;
            using var cost = CosmosRenderingCost.Measure(out var samples);
            var line = PlanDigests.Lines([statement with { Plan = () => planned = statement.Plan() }]).Single();
            return new Planned(statement.Sql, line, samples.Sum(s => s.Cost.Bundles), samples.Where(s => s.Bridge == false).Sum(s => s.Cost.Bundles), planned is not null && PlanDigests.Filters(planned),
                before, harness.Counts);
        })];

    }

}
