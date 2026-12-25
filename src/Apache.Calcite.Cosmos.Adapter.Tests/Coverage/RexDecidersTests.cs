using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;

using FluentAssertions;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The decider inventory, <c>rex-deciders.tsv</c>: every member of the adapter assembly that reads a Rex node or a plan
    /// object a push branches on, and every decision point it registers, found by <see cref="RexDeciderScan"/> from the
    /// method bodies and classed by hand, read by read.
    /// </summary>
    public class RexDecidersTests
    {

        /// <summary>The fixture's type key.</summary>
        const string Fixture = "Adapter.Tests.Coverage.RexDeciderFixture";

        /// <summary>The equality fixture's type key.</summary>
        const string Equalities = "Adapter.Tests.Coverage.RexDeciderEqualityFixture";

        /// <summary>The plan fixture's type key.</summary>
        const string Plans = "Adapter.Tests.Coverage.RexDeciderPlanFixture";

        /// <summary>
        /// Every member the scan flags is listed, with each of its reads named in one row and classed, a defect naming the
        /// pull request that removes it; and every listed member is flagged, its reads as the scan finds them, so a row
        /// cannot outlive its site and a read added beside a classed one is seen. The scan reads calls of the members the
        /// file marks readers, so a member that calls one of them is flagged too; and the file marks a reader exactly each
        /// flagged member that another member calls, whatever its result, so the readers are closed under the calls and a
        /// helper that hands its answer back in a record, a scope or a tuple of lists leaves no caller unlisted.
        /// </summary>
        [Fact]
        public void EveryRexDeciderIsClassed()
        {
            var rows = Snapshot.Read("Coverage/rex-deciders.tsv", RexDeciderRow.Header).Select(RexDeciderRow.Parse).ToList();
            var problems = new List<string>();

            foreach (var row in rows)
            {
                if (RexDeciderRow.Classes.Contains(row.Class) == false)
                    problems.Add($"{row.Member}: its class \"{row.Class}\" is none of {string.Join(", ", RexDeciderRow.Classes)}");
                if (row.Class == "defect" && row.NamesAPullRequest == false)
                    problems.Add($"{row.Member}: a defect names the pull request that removes it, not \"{row.Goes}\"");
                if (row.Goes.Length > 0 && row.NamesAPullRequest == false)
                    problems.Add($"{row.Member}: \"{row.Goes}\" is no pull request");
                if (row.Reads.IsEmpty)
                    problems.Add($"{row.Member}: a row names the reads it classes");
                if (string.IsNullOrWhiteSpace(row.Why))
                    problems.Add($"{row.Member}: a row says what its reads decide");
            }

            var listed = rows.GroupBy(r => r.Member).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var (member, its) in listed)
                if (its.Select(r => r.Reader).Distinct().Count() > 1)
                    problems.Add($"{member}: its rows disagree on whether it is a reader");

            var readers = listed.Where(p => p.Value[0].Reader).Select(p => p.Key).ToHashSet();
            var sites = RexDeciderScan.Scan(typeof(CosmosJson).Assembly, readers);

            foreach (var reader in readers.Where(r => sites.ContainsKey(r) == false))
                problems.Add($"{reader}: marked a reader, but the scan flags it for nothing it reads");

            foreach (var (member, site) in sites)
            {
                if (listed.TryGetValue(member, out var its) == false)
                {
                    problems.Add($"{member} ({site.File}): flagged and not listed, reading {string.Join(", ", site.Reads)}");
                    continue;
                }

                var named = its.SelectMany(r => r.Reads).ToList();
                foreach (var read in named.GroupBy(r => r, StringComparer.Ordinal).Where(g => g.Count() > 1))
                    problems.Add($"{member}: {read.Key} is named in more than one row");
                foreach (var read in site.Reads.Except(named, StringComparer.Ordinal))
                    problems.Add($"{member}: reads {read}, which no row names");
                foreach (var read in named.Except(site.Reads, StringComparer.Ordinal))
                    problems.Add($"{member}: a row names {read}, which it no longer reads");
                foreach (var row in its.Where(r => r.File != site.File))
                    problems.Add($"{member}: is in {site.File}, not {row.File}");
                if (site.Called && readers.Contains(member) == false)
                    problems.Add($"{member}: another member calls it, and it is not marked a reader");
                if (site.Called == false && readers.Contains(member))
                    problems.Add($"{member}: marked a reader, and no member calls it");
            }

            foreach (var member in listed.Keys.Where(m => sites.ContainsKey(m) == false))
                problems.Add($"{member}: listed, but the scan flags it for nothing");

            var output = TestContext.Current.TestOutputHelper;
            output?.WriteLine($"{sites.Count} members flagged, {sites.Values.Sum(s => s.Reads.Length)} reads, {rows.Count} rows, {readers.Count} readers");
            foreach (var group in rows.GroupBy(r => r.Class).OrderBy(g => g.Key, StringComparer.Ordinal))
                output?.WriteLine($"class {group.Key}: {group.Count()} rows, {group.Select(r => r.Member).Distinct().Count()} members");
            foreach (var group in rows.Where(r => r.Class == "defect" && r.NamesAPullRequest).GroupBy(r => r.Goes).OrderBy(g => int.Parse(g.Key.AsSpan(3))))
                output?.WriteLine($"defects removed in {group.Key}: {group.Count()} rows, {group.Select(r => r.Member).Distinct().Count()} members");

            string.Join(Environment.NewLine, problems).Should().BeEmpty("every decider the scan finds is listed and classed read by read, and every row is one it finds");
        }

        /// <summary>
        /// The deciders whose fate is already set are filed so, by the row naming one of their reads: the choice of which
        /// proven answers are sent and which admissions stand together, the loader's choice of a
        /// comparand's reading by type tests and its opaque branches, the spelling table bounding what may be sent, the
        /// traversal's left-join refusal, the aggregate modifiers' refusal, the lookup join's <c>UUID</c> key branch and the
        /// order family are defects of the pull request that removes each; the split rule's reach and its reading of what can
        /// refuse, the row reader's limit, the cost charge, the traversal's ordinality refusal and the bodiless rows' reader
        /// stay as legality; and the census's hook decides no push. A row filing one under another class or another pull
        /// request, or a member left out, fails.
        /// </summary>
        [Fact]
        public void EveryDeciderWhoseFateIsSetIsFiledSo()
        {
            (string Member, string Read, string Class, string Goes)[] set =
            [
                ("Metadata.CosmosFilterRendering::Standing", "reader: Adapter.Metadata.CosmosFilterStatement::Prints", "defect", "PR 2"),
                ("Metadata.CosmosFilterRendering::Answer", "reader: Adapter.Metadata.CosmosFilterStatement::Prints", "defect", "PR 2"),
                ("Metadata.CosmosPredicateLoader+Loading::Comparand", "is RexDynamicParam", "defect", "PR 3"),
                ("Metadata.CosmosPredicateLoader+Loading::Cast", "is RexDynamicParam", "defect", "PR 4"),
                ("Metadata.CosmosPredicateLoader+Loading::Field", "RexSlot.getIndex", "defect", "PR 4"),
                ("Metadata.CosmosPredicateLoader+Loading::Like", "reader: Adapter.Sql.CosmosRexShapes::IsCallOf", "defect", "PR 4"),
                ("Metadata.CosmosPredicateLoader+Loading::Literal", "reader: Adapter.Sql.CosmosRexLiterals::GetLiteralValue", "defect", "PR 4"),
                ("Metadata.CosmosPredicateLoader+Loading::Computed", "reader: Adapter.Sql.CosmosOperators::ReferencesServiceOnlyFunction", "defect", "PR 4"),
                ("Sql.CosmosRexTranslator::WriteNamedFunction", "RexCall.getOperator", "defect", "PR 6"),
                ("Rel.Convert.CosmosUnnestRule::IsTranslatable", "Correlate.getJoinType", "defect", "PR 5"),
                ("Rel.CosmosAggregate::RefusalOf", "AggregateCall.isDistinct", "defect", "PR 12"),
                ("Rel.CosmosAggregate::RefusalOf", "AggregateCall.hasFilter", "defect", "PR 12"),
                ("Rel.Convert.CosmosLookupJoinRule::IsUuid", "RelDataType.getSqlTypeName", "defect", "PR 8"),
                ("Rel.Convert.CosmosLookupJoinRule::TryProbeKey", "reader: Adapter.Rel.Convert.CosmosLookupJoinRule::TryUuidPath", "defect", "PR 8"),
                ("Metadata.CosmosServiceOrder::Direction", "RelFieldCollation.getDirection", "defect", "PR 12"),
                ("Metadata.CosmosServiceOrder::OrderBy", "reader: Adapter.Metadata.CosmosServiceOrder::Direction", "defect", "PR 12"),
                ("Rel.Convert.CosmosRankRule::Analyse", "reader: Adapter.Sql.CosmosSearchFunctions::IsBestFirstDescending", "defect", "PR 12"),
                ("Rel.Convert.CosmosFilterSplitRule::Reaches", "reader: Adapter.Rel.Convert.CosmosFilterSplitRule::IsStatement", "b", ""),
                ("Rel.Convert.CosmosFilterSplitRule::ReadsWhatCanRefuse", "reader: Adapter.Client.CosmosJson::CanRefuse", "b", ""),
                ("Rel.Convert.CosmosFilterSplitRule::AlreadyApplied", "visitor: Columns.Unread", "b", ""),
                ("Client.CosmosJson::CanRefuse", "RelDataType.getSqlTypeName", "b", ""),
                ("Rel.CosmosRelMetadataQuery::getNonCumulativeCost", "reader: Adapter.Sql.CosmosOperators::HoldsServiceForm", "b", ""),
                ("Rel.Convert.CosmosUnnestRule::GetUncollect", "Uncollect.withOrdinality", "b", ""),
                ("Sql.CosmosOperators::ReferencesServiceOnlyFunction", "reader: Adapter.Sql.CosmosOperators::ReferencesBodiless", "b", ""),
                ("Rel.CosmosSort::TellKeys", "RelCollation.getFieldCollations", "a", ""),
            ];

            var rows = Snapshot.Read("Coverage/rex-deciders.tsv", RexDeciderRow.Header).Select(RexDeciderRow.Parse).ToList();
            var filed = set.Select(s => (s.Member, s.Read, Row: rows.SingleOrDefault(r => r.Member.ToString() == "Adapter." + s.Member && r.Reads.Contains(s.Read))))
                .ToDictionary(p => $"{p.Member} {p.Read}", p => p.Row is { } row ? $"{row.Class} {row.Goes}".TrimEnd() : "not listed");

            filed.Should().BeEquivalentTo(set.ToDictionary(s => $"{s.Member} {s.Read}", s => $"{s.Class} {s.Goes}".TrimEnd()));
        }

        /// <summary>
        /// The scan reads each body the compiler moves out of a member as that member's: an iterator's and an async method's
        /// state machine, a lambda, a local function, a lambda inside an iterator and a property's accessor; and a call of a
        /// reader, or a delegate made over one, as a read of it.
        /// </summary>
        [Fact]
        public void TheScanReadsAGeneratedBodyAsItsMembers()
        {
            var sites = Fixtures();

            sites.Where(p => p.Key.Type == Fixture).ToDictionary(p => p.Key.Name, p => string.Join(", ", p.Value.Reads)).Should().BeEquivalentTo(new Dictionary<string, string>
            {
                [nameof(RexDeciderFixture.Literals)] = "is RexLiteral",
                [nameof(RexDeciderFixture.Later)] = "RexNode.isAlwaysFalse",
                [nameof(RexDeciderFixture.Calls)] = "RexNode.getKind",
                [nameof(RexDeciderFixture.Local)] = "RexNode.isAlwaysTrue",
                [nameof(RexDeciderFixture.Each)] = "reader: " + Local,
                [nameof(RexDeciderFixture.Over)] = "reader: " + Local,
                [nameof(RexDeciderFixture.IsLiteral)] = "is RexLiteral",
            });
        }

        /// <summary>
        /// The scan reads a decision no call on a Rex type makes: an equality of nodes, a lookup by a node, a lookup by a
        /// record whose equality the compiler wrote over a node's, and a visitor's flag read once its walk is done; and
        /// neither an identity nor a list's add, nor a member the compiler writes, a record's equality among them.
        /// </summary>
        [Fact]
        public void TheScanReadsEqualitiesAndAVisitorsFlag()
        {
            var sites = Fixtures();

            sites.Keys.Where(k => k.Type.StartsWith(Equalities + "+", StringComparison.Ordinal)).Should().BeEmpty("the record's and the visitor's members decide nothing a push branches on");
            sites.Where(p => p.Key.Type == Equalities).ToDictionary(p => p.Key.Name, p => string.Join(", ", p.Value.Reads)).Should().BeEquivalentTo(new Dictionary<string, string>
            {
                [nameof(RexDeciderEqualityFixture.Same)] = "RexNode.equals",
                [nameof(RexDeciderEqualityFixture.Seen)] = "RexNode.equals",
                [nameof(RexDeciderEqualityFixture.Held)] = "RexNode.equals",
                [nameof(RexDeciderEqualityFixture.Blocked)] = "visitor: Walk.Blocked",
            }, "an identity and a list's add compare no node with another");
        }

        /// <summary>
        /// The scan reads what a plan object answers that a push branches on, an aggregate's grouping, whether a join's
        /// condition is an equality of keys, and a key's direction and placement of nulls; a test of the class of each node
        /// of a sequence; and a call of a helper that answers in a record as a read of it, as of any other reader.
        /// </summary>
        [Fact]
        public void TheScanReadsPlanObjectsAndASequencesClassTest()
        {
            var sites = Fixtures();

            sites.Keys.Where(k => k.Type.StartsWith(Plans + "+", StringComparison.Ordinal)).Should().BeEmpty("the record's members decide nothing a push branches on");
            sites.Where(p => p.Key.Type == Plans).ToDictionary(p => p.Key.Name, p => string.Join(", ", p.Value.Reads)).Should().BeEquivalentTo(new Dictionary<string, string>
            {
                [nameof(RexDeciderPlanFixture.Simple)] = "Aggregate.getGroupType",
                [nameof(RexDeciderPlanFixture.Equi)] = "JoinInfo.isEqui",
                [nameof(RexDeciderPlanFixture.Descending)] = "RelFieldCollation.getDirection",
                [nameof(RexDeciderPlanFixture.NullsFirst)] = "RelFieldCollation.nullDirection",
                [nameof(RexDeciderPlanFixture.Locals)] = "is RexLocalRef",
                [nameof(RexDeciderPlanFixture.Admit)] = "RexNode.isAlwaysTrue",
                [nameof(RexDeciderPlanFixture.Kept)] = "reader: " + Admit,
            });
        }

        /// <summary>
        /// The scan says which flagged members another member calls or makes a delegate over, whatever their result: a helper
        /// answering in a boolean and one answering in a record alike.
        /// </summary>
        [Fact]
        public void TheScanSaysWhichMembersAreCalled()
        {
            var sites = Fixtures();

            sites.Where(p => p.Key.Type is Fixture or Equalities or Plans && p.Value.Called).Select(p => p.Key.Name).Should().BeEquivalentTo([nameof(RexDeciderFixture.Local), nameof(RexDeciderPlanFixture.Admit)]);
        }

        /// <summary>The fixtures' helper answering in a boolean.</summary>
        static readonly RexDeciderMember Local = new(Fixture, nameof(RexDeciderFixture.Local));

        /// <summary>The fixtures' helper answering in a record.</summary>
        static readonly RexDeciderMember Admit = new(Plans, nameof(RexDeciderPlanFixture.Admit));

        /// <summary>The scan of this assembly, the fixtures' members among it, with their two helpers marked readers.</summary>
        static IReadOnlyDictionary<RexDeciderMember, RexDeciderSite> Fixtures() =>
            RexDeciderScan.Scan(typeof(RexDeciderFixture).Assembly, new HashSet<RexDeciderMember> { Local, Admit });

    }

}
