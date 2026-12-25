using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus.ProviderShaped;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Planning;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>The census's tests (<see cref="OccurrenceCensus"/>).</summary>
    public class OccurrenceCensusTests
    {

        /// <summary>The answers by which a site accepts an expression, as the census writes them.</summary>
        static readonly string[] Acceptances = ["the graph: proved", "filter: written by the translator", "translator: written", "aggregate: pushed", "sort: ordered by the service", "lookup join: restricted"];

        /// <summary>
        /// The census at the pull request's size, the digests' statements, the partition run's first 200, the statements with
        /// parameters planned with no values and the provider corpus, equals <c>occurrence-decisions.tsv</c>, and no
        /// occurrence's reason is a decline by the oracle's wait: a decision a commit changes for any occurrence, what the
        /// loader dropped and the translator refused among them, shows in its diff.
        /// </summary>
        [Fact]
        public void EveryOccurrenceIsRecorded()
        {
            var occurrences = OccurrenceCensus.PullRequest();
            occurrences.Where(o => o.Reason.Contains(OccurrenceCensus.WaitDecline, StringComparison.Ordinal)).Select(o => $"{o.Input}: {o.Reason}")
                .Should().BeEmpty("the graph's generation is built before anything plans");
            occurrences.Where(o => o.Decision == OccurrenceCensus.ComputedInCalcite && Acceptances.Any(a => o.Reason == a || o.Reason.StartsWith(a + ", ", StringComparison.Ordinal)))
                .Select(o => $"{o.Input} {o.Key}: {o.Reason}").Should().BeEmpty("an acceptance is no reason an expression is computed in Calcite");
            OccurrenceCensus.Table(occurrences).Should().Equal(Snapshot.Read("Coverage/occurrence-decisions.tsv", OccurrenceCensus.Header));
        }

        /// <summary>
        /// A ranked search records its score, a traversal its array and a window its calls, none of which Calcite's own
        /// shuttle visits: the corpus's search ranked by score, its traversal and its row number each record their function.
        /// </summary>
        [Fact]
        public void ARankATraversalAndAWindowRecordTheirFunctions()
        {
            var statements = RenderingInputs.Corpus(TestReasoning.Own()).Where(s => s.Name is "Search.RankedByScore" or "Unnest.Traversal" or "Window.RowNumber").ToDictionary(s => s.Name);
            OccurrenceCensus.Planned("a", "corpus", statements["Search.RankedByScore"].Plan).Should().Contain(o =>
                o.Position == OccurrenceCensus.RankedBy && o.Key == "FULLTEXTSCORE" && o.Depth == 0 && o.Decision == OccurrenceCensus.WrittenByTheTranslator);
            OccurrenceCensus.Planned("a", "corpus", statements["Unnest.Traversal"].Plan).Should().Contain(o =>
                o.Position == OccurrenceCensus.Traversal && o.Key == "StringToArray" && o.Depth == 0 && o.Decision == OccurrenceCensus.WrittenByTheTranslator);
            OccurrenceCensus.Planned("a", "corpus", statements["Window.RowNumber"].Plan).Should().Contain(o =>
                o.Position == OccurrenceCensus.WindowCall && o.Key == "ROW_NUMBER" && o.Decision == OccurrenceCensus.ComputedInCalcite && o.Reason == OccurrenceCensus.NoWindowNode);
        }

        /// <summary>
        /// A weakening the split pushes is no conjunct of the statement: where the provider compares a view's text with a cast
        /// parameter, the comparison is rechecked in process and the definedness test the split sends beside it is recorded
        /// nowhere, so the statement holds no <c>IS_DEFINED</c>.
        /// </summary>
        [Fact]
        public void ASplitsWeakeningIsNoConjunctOfTheStatement()
        {
            var statement = ProviderStatements.All.Single(s => s.Name.StartsWith("1: text equal to a cast parameter,", StringComparison.Ordinal) && s.Way == ProviderSchema.View);
            var occurrences = OccurrenceCensus.Planned("q", "provider", () => ProviderSchema.Plan(statement.Sql, TestReasoning.Own()));
            occurrences.Should().Contain(o => o.Position == OccurrenceCensus.Conjunct && o.Key == "=" && o.Depth == 0 && o.Decision == OccurrenceCensus.Rechecked);
            occurrences.Should().NotContain(o => o.Key == "IS_DEFINED");
        }

        /// <summary>
        /// A weakening equal to the conjunct the plan rechecks is that conjunct's sent half and counted once, where the plan
        /// keeps it: a view's text unequal to a literal is compared in process, and the split sends beside its presence, its
        /// type and the inequality itself, kept from a weakening's disjunct, so the statement holds one inequality, rechecked,
        /// and no test of a type.
        /// </summary>
        [Fact]
        public void AWeakeningEqualToTheConjunctRecheckedIsCountedOnce()
        {
            var containers = RenderingInputs.Built([.. Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.CosmosDifferentialTests.Containers.Select(c => c.WithReasoning(TestReasoning.Own()))]);
            var statement = RenderingInputs.Differential("differential", ["SELECT c.\"id\" FROM typed AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') <> '30'"], containers).Single();
            var occurrences = OccurrenceCensus.Planned("a", "differential", statement.Plan).Where(o => o.Depth == 0).Select(o => (o.Position, o.Key, o.Decision)).ToList();
            occurrences.Should().Equal((OccurrenceCensus.Conjunct, "<>", OccurrenceCensus.Rechecked));
        }

        /// <summary>
        /// A conjunct whose weakening the split sent is read as rechecked however planning left its residual: a path equal to
        /// itself, which the simplifier writes as a test that it is not null; and a condition over a view's column, whose
        /// residual stands above the projection the split was asked beneath.
        /// </summary>
        [Fact]
        public void AResidualPlanningRewroteIsReadAsRechecked()
        {
            var containers = RenderingInputs.Built([.. Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.CosmosDifferentialTests.Containers.Select(c => c.WithReasoning(TestReasoning.Own()))]);
            foreach (var (sql, key) in new[]
            {
                ("SELECT c.\"id\" FROM ordering AS c WHERE JSON_VALUE(c.\"DOC\", '$.t') = JSON_VALUE(c.\"DOC\", '$.t')", "IS NOT NULL"),
                ("SELECT p.\"id\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.label') AS \"Label\" FROM typed AS c) AS p WHERE p.\"Label\" >= '30'", ">="),
            })
            {
                var occurrences = OccurrenceCensus.Planned("a", "differential", RenderingInputs.Differential("differential", [sql], containers).Single().Plan);
                occurrences.Where(o => o.Position == OccurrenceCensus.Conjunct && o.Decision != OccurrenceCensus.Rechecked).Should().BeEmpty(sql);
                occurrences.Should().Contain(o => o.Position == OccurrenceCensus.Conjunct && o.Key == key, sql);
            }
        }

        /// <summary>
        /// A site's acceptance is no reason an expression is computed in Calcite: where every site that asked accepted it, the
        /// reason is its node's. The corpus's scalar subquery counts over a filter Calcite computes; its deep paths are written
        /// by the translator beside a key known only once the row is read, which it refuses; and the join by key projects the
        /// key's cast, which the translator writes, over the scan, where nothing beside it is refused.
        /// </summary>
        [Fact]
        public void AnExpressionEverySiteAcceptedGivesItsNodesReason()
        {
            var statements = RenderingInputs.Corpus(TestReasoning.Own()).Where(s => s.Name is "Subquery.ScalarCorrelated" or "Project.DeepPaths" or "Join.LookupByKey").ToDictionary(s => s.Name);
            OccurrenceCensus.Planned("a", "corpus", statements["Subquery.ScalarCorrelated"].Plan).Should().Contain(o =>
                o.Position == OccurrenceCensus.AggregateCall && o.Key == "COUNT" && o.Decision == OccurrenceCensus.ComputedInCalcite && o.Reason == OccurrenceCensus.InputComputed + "ClrCursorFilter");
            OccurrenceCensus.Planned("a", "corpus", statements["Project.DeepPaths"].Plan).Where(o => o.Position == OccurrenceCensus.Projection && o.Depth == 0).Select(o => o.Reason)
                .Should().HaveCount(4).And.OnlyContain(r => r.StartsWith("beside JSON_VALUE, the translator's refusal: ", StringComparison.Ordinal) || r.StartsWith("the translator's refusal: ", StringComparison.Ordinal));
            OccurrenceCensus.Planned("a", "corpus", statements["Join.LookupByKey"].Plan).Should().Contain(o =>
                o.Position == OccurrenceCensus.Projection && o.Key == "CAST" && o.Depth == 0 && o.Decision == OccurrenceCensus.ComputedInCalcite && o.Reason == OccurrenceCensus.NoneRefused);
        }

        /// <summary>
        /// The suite's capture reads a conjunct whose weakening the split sent as rechecked, as the census's own passes read
        /// it: where kind is 5 the label is a string, but the facts graph reads the typed kind coarsely, so the label's
        /// equality stays in process and its weakening is sent beside the kind (<c>AStratumAConjunctReadCoarselyRestsOnIsNotRead</c>).
        /// </summary>
        [Fact]
        public void TheSuitesCaptureReadsAWeakenedConjunctAsRechecked()
        {
            var container = new CosmosContainerMetadata("t", ["/kind"])
                .WithFacts([OracleFixture.Outright(ProbeRows.KindPath, OracleFixture.Present), OracleFixture.When(ProbeRows.KindPath, 5m, ProbeRows.LabelPath, OracleFixture.Type(Apache.Calcite.Cosmos.Facts.JsonType.String))])
                .WithReasoning(TestReasoning.Own());
            var statement = RenderingInputs.Differential("stratum", [
                "SELECT c.\"id\" FROM t AS c WHERE JSON_VALUE(c.\"DOC\", '$.kind' RETURNING INTEGER) = 5 AND JSON_VALUE(c.\"DOC\", '$.label') = '7'"], [container]).Single();

            var sink = new StringWriter();
            using (org.apache.calcite.runtime.Hook.PLANNER.addThread(OccurrenceSuiteCapture.For(sink)))
                statement.Plan();
            var captured = sink.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => System.Text.Json.JsonSerializer.Deserialize<Occurrence>(l)!).Where(o => o.Position == OccurrenceCensus.Conjunct && o.Depth == 0).ToList();
            var walked = OccurrenceCensus.Planned("t", "stratum", statement.Plan).Where(o => o.Position == OccurrenceCensus.Conjunct && o.Depth == 0).ToList();

            walked.Should().Contain(o => o.Decision == OccurrenceCensus.Rechecked, "the label's weakening is sent beside the kind");
            captured.Select(o => (o.Key, o.Decision)).Should().BeEquivalentTo(walked.Select(o => (o.Key, o.Decision)));
        }

        /// <summary>
        /// A conjunct a residual holds with a safe cast Calcite's simplifier dropped is read as the site was asked of it with
        /// the cast: each date cast's condition, compared with a parameter bare, cast or safely cast, gives the graph's verdict,
        /// and none reads as not asked.
        /// </summary>
        [Fact]
        public void AConditionWhoseSafeCastTheSimplifierDroppedIsReadAsItWasAsked()
        {
            var conditions = OccurrenceCensus.DateCasts.Value.Where(o => o.Position == OccurrenceCensus.Conjunct && o.Depth == 0).ToList();
            conditions.Should().HaveCount(PlanDigests.DateCastStatements(null, CosmosServiceTarget.Azure).Count());
            conditions.Should().OnlyContain(o => o.Reason.StartsWith("the graph: ", StringComparison.Ordinal));
        }

        /// <summary>
        /// The provider corpus's gap counts the conditions that compare with a cast parameter and nothing beside them: no
        /// presence test or type test the planner adds, which holds none, and, each statement read apart, no condition of a
        /// statement that holds no cast parameter.
        /// </summary>
        [Fact]
        public void TheGapCountsTheConditionsThatCompareWithACastParameter()
        {
            var counted = OccurrenceCensus.ProviderByStatement.Value
                .SelectMany(p => p.Occurrences.Where(o => o.Position == OccurrenceCensus.Conjunct && o.Parameterised).Select(o => (p.Statement, Occurrence: o))).ToList();
            counted.Should().NotBeEmpty();
            counted.Where(c => c.Statement.Cast == false || c.Occurrence.Depth != 0 || c.Occurrence.Key is "IS_DEFINED" or "IS NOT NULL")
                .Select(c => $"{c.Statement.Name}: {c.Occurrence.Key}").Should().BeEmpty();
            OccurrenceCensus.Gap(OccurrenceCensus.Provider.Value).Should().StartWith($"the provider corpus: {counted.Count} conditions compare with a cast parameter; ");
        }

        /// <summary>
        /// Writes the census to the file <c>COSMOS_OCCURRENCE_DECISIONS</c> names, or <c>TestResults/coverage/occurrence-decisions.tsv</c>,
        /// with its counts and the provider corpus's gap beside it; and where <c>COSMOS_PARTITION_GATE=1</c>, the full sources
        /// too: the partition run's 1,000, the suite's capture files <c>COSMOS_OCCURRENCE_SUITE</c> names, separated by
        /// <c>;</c>, and the provider corpus explained through a connection, beside the table the pull request's size asserts.
        /// </summary>
        [Fact(Explicit = true)]
        public void WriteOccurrenceDecisions()
        {
            var path = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_OCCURRENCE_DECISIONS") ?? Path.Combine("TestResults", "coverage", "occurrence-decisions.tsv"));
            var occurrences = OccurrenceCensus.PullRequest();
            Snapshot.Write(path, OccurrenceCensus.Header, OccurrenceCensus.Table(occurrences));

            var report = new List<string> { "the pull request's size:" };
            report.AddRange(OccurrenceCensus.Counts(occurrences));
            report.Add(OccurrenceCensus.Gap(occurrences));
            if (Environment.GetEnvironmentVariable("COSMOS_PARTITION_GATE") == "1")
            {
                var suite = (Environment.GetEnvironmentVariable("COSMOS_OCCURRENCE_SUITE") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Where(File.Exists).SelectMany(OccurrenceSuiteCapture.Read).ToList();
                var connected = OccurrenceCensus.ThroughAConnection();
                var full = RenderingCheckRun.PerPullRequest.Value.Occurrences.Select(o => o.Occurrence).Concat(OccurrenceCensus.Parameterised()).Concat(OccurrenceCensus.Provider.Value).Concat(suite).Concat(connected).ToList();
                Snapshot.Write(Path.ChangeExtension(path, ".full.tsv"), OccurrenceCensus.Header, OccurrenceCensus.Table(full));
                report.Add("the gate's full sources:");
                report.AddRange(OccurrenceCensus.Counts(full));
                report.Add("through a connection: " + OccurrenceCensus.Gap(connected.Select(o => o with { Source = "q" })));
                full.Where(o => o.Reason.Contains(OccurrenceCensus.WaitDecline, StringComparison.Ordinal)).Should().BeEmpty();
            }

            File.WriteAllLines(Path.ChangeExtension(path, ".report.txt"), report);
            OccurrenceCensus.Table(occurrences).Should().Equal(Snapshot.Read("Coverage/occurrence-decisions.tsv", OccurrenceCensus.Header));
        }

    }

}
