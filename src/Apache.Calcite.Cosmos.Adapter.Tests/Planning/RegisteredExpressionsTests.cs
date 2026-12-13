using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

using Apache.Calcite.Cosmos.Adapter.Tests.Coverage;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning
{

    /// <summary>
    /// A2's baseline: the logical expressions each corpus statement's planner registers, counted as the planning tests'
    /// explanation counts them (<see cref="RegisteredExpressionCounter"/>), against <c>registered-expressions.tsv</c>.
    /// </summary>
    /// <remarks>
    /// The count rides the rendering check's one pass over the corpus (<see cref="RenderingCheckRun.PerPullRequest"/>), which
    /// plans each corpus statement once and alone; no planning pass is added for it.
    /// </remarks>
    public class RegisteredExpressionsTests
    {

        /// <summary>The baseline's header.</summary>
        public const string Header = "statement\tregistered";

        /// <summary>The share past its baseline a statement's registrations may grow before the line fails.</summary>
        const double Growth = 1.10;

        /// <summary>
        /// Every corpus statement registers fewer than a tenth more expressions than its baseline, and the corpus holds the
        /// statements the baseline does: a rule that multiplies the planner's search shows here before it shows as time.
        /// </summary>
        [Fact]
        public void NoCorpusStatementRegistersATenthMore()
        {
            var counted = Counted();
            var baseline = Snapshot.Read("Planning/registered-expressions.tsv", Header).Select(l => l.Split('\t'))
                .ToDictionary(c => c[0], c => int.Parse(c[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);
            counted.Select(c => c.Name).Should().BeEquivalentTo(baseline.Keys, "the baseline holds every corpus statement");
            counted.Where(c => c.Registered >= baseline[c.Name] * Growth).Select(c => $"{c.Name}: {baseline[c.Name]} to {c.Registered}")
                .Should().BeEmpty("no statement registers a tenth more expressions than its baseline (A2)");
        }

        /// <summary>
        /// Writes the baseline to the file <c>COSMOS_REGISTERED_EXPRESSIONS</c> names, or
        /// <c>TestResults/planning/registered-expressions.tsv</c>.
        /// </summary>
        [Fact(Explicit = true)]
        public void WriteRegisteredExpressions()
        {
            var path = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_REGISTERED_EXPRESSIONS") ?? Path.Combine("TestResults", "planning", "registered-expressions.tsv"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Snapshot.Write(path, Header, Counted().Select(c => c.Name + "\t" + c.Registered.ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>Each corpus statement's registrations, by its name, ordered; a statement named twice keeps a count for each, the later numbered.</summary>
        static IReadOnlyList<(string Name, int Registered)> Counted()
        {
            var run = RenderingCheckRun.PerPullRequest.Value;
            run.Registered.Should().NotBeEmpty("the rendering check's pass counted the corpus's registrations");
            return [.. run.Registered.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Sql, StringComparer.Ordinal).GroupBy(r => r.Name)
                .SelectMany(g => g.Select((r, i) => (i == 0 ? r.Name : $"{r.Name} #{i + 1}", r.Registered)))];
        }

    }

}
