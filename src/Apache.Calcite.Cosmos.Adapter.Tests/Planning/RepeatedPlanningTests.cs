using System.Linq;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning
{

    /// <summary>
    /// A5's bundle half: a statement planned again opens no bundle in its schema's oracle and is declined nothing, read off
    /// the oracle's own counts rather than off what a plan's cost samples say it paid.
    /// </summary>
    public class RepeatedPlanningTests
    {

        /// <summary>
        /// Each corpus statement planned a second time over one harness schema, its first generation built before either
        /// pass (<see cref="CorpusPasses"/>), leaves the oracle's bundles and declines where they stood before it: the
        /// bundles count only a miss that opened one, so a repeat that opened one into a full memo, or whose question
        /// declined again, moves them where the memo's own count would not.
        /// </summary>
        [Fact]
        public void ARepeatedStatementOpensNoBundle()
        {
            var again = CorpusPasses.Twice.Value.Passes[1];
            again.Should().NotBeEmpty();
            again.Where(s => s.After.Bundles != s.Before.Bundles || s.After.Declines != s.Before.Declines)
                .Select(s => $"bundles {s.Before.Bundles} to {s.After.Bundles}, declines {s.Before.Declines} to {s.After.Declines}: {s.Sql}")
                .Should().BeEmpty("a statement planned again asks its schema's oracle only what it remembers");
            CorpusPasses.Twice.Value.Passes[0].Sum(s => s.After.Bundles - s.Before.Bundles).Should().BePositive("the first pass opened bundles");
        }

    }

}
