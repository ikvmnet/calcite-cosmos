using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;

using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The completeness probe (<c>DESIGN.md</c>, <i>An operator is known by what it is</i>): every operator the universe holds,
    /// its calls built by <see cref="OperatorProbe"/> and placed at the positions a filter gives a call, each read by the
    /// production loader and asked of the rendering graph and the translator through the production statement, under a
    /// declaration that types each path the probe's row reads; every aggregate asked of <c>CosmosAggregate</c>; and each
    /// operator's sample converted and planned as a connection does (<see cref="OperatorConnection"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>At the pull request's size</b> each scalar operator's smallest-arity sample is placed as a whole conjunct where it
    /// answers a boolean, beneath a <c>NOT</c>, as a comparand against a literal of its type, and beneath <c>IS NULL</c>; each
    /// aggregate's first sample is asked grouped and ungrouped. <b>At the gate's</b> every call the probe builds, at every
    /// arity and profile, is placed there and also as a <c>CASE</c>'s condition and arms, as a comparand against a parameter,
    /// and beneath an <c>OR</c> beside a call of no Cosmos form; and every aggregate sample with each modifier, a filter, a
    /// <c>DISTINCT</c> and an ordering of its own.
    /// </para>
    /// <para>
    /// <b>What is recorded</b> is today's path: the loader's term (read, or opaque where any of its subterms is), the
    /// rendering graph's answer (proved, its verdict, not owned, or not asked), the translator's (written, refused with its
    /// message, or not asked), and the decision that survived. The graph's generation is built before anything is asked, and
    /// a decline by its wait fails the test rather than enter the table.
    /// </para>
    /// </remarks>
    internal static class OperatorCompleteness
    {

        /// <summary>One placed call's line: its key, arity, call, position, and what each reader decided.</summary>
        internal sealed record Placed(string Key, int Arity, string Call, string Position, string Term, string Graph, string Translator, string Decision);

        /// <summary>The pull request's table's header.</summary>
        public const string Header = "key\tarity\tcall\tposition\tterm\tgraph\ttranslator\tdecision";

        /// <summary>The gate's table's header.</summary>
        public const string FullHeader = "key\tposition\tterm\tgraph\ttranslator\tdecision\tcount";

        /// <summary>What the declaration says of each path the probe's row reads, as the rules a container's facts take.</summary>
        public static IReadOnlyList<JsonFactRule> Rules { get; } =
            [.. OperatorProbe.Row.Where(f => f.Path.Length > 0).SelectMany(f => f.Claims.Select(claim => JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property(f.Path), claim))))];

        /// <summary>Runs the probe at the pull request's size or the gate's: every placed call's line, and the reasons a decline by wait gave.</summary>
        public static (IReadOnlyList<Placed> Lines, IReadOnlyList<string> Declines) Run(bool full)
        {
            var probe = new OperatorProbe();
            var reasoning = TestReasoning.Own();
            var container = new CosmosContainerMetadata("probe").WithFacts(Rules).WithReasoning(reasoning);
            var readings = OperatorProbe.Row.Select(f => f.Reading).ToList();
            var deliveries = OperatorConnection.Deliveries.Value;
            var lines = new List<Placed>();
            var declines = new List<string>();
            foreach (var op in CosmosOperatorUniverse.All)
            {
                var key = CosmosOperatorKey.Of(op);
                if (op.requiresOver())
                {
                    lines.Add(new(key, 0, "", "window", "", "", "", "computed in Calcite: the adapter has no window node"));
                    continue;
                }

                if (op is SqlAggFunction aggregate)
                    lines.AddRange(Aggregates(probe, key, aggregate, readings, full));
                else
                {
                    IReadOnlyList<RexNode> calls = full ? probe.Calls(op) : probe.Sample(op) is { } sample ? [sample] : [];
                    if (calls.Count == 0)
                        lines.Add(new(key, 0, "", "probe owed", "", "", "", probe.Unbuilt(op) ?? "no call builds"));

                    foreach (var call in calls)
                        foreach (var (position, condition) in Positions(probe, (RexCall)call, full))
                            lines.Add(Ask(probe, container, readings, key, (RexCall)call, position, condition, declines));
                }

                if (deliveries.TryGetValue(key, out var delivery))
                {
                    lines.Add(new(key, 0, "", "a connection's conversion", "", "", "", Cell(delivery.Converted.Length > 0 ? delivery.Converted : delivery.Sql)));
                    lines.Add(new(key, 0, "", "a connection's planning", "", "", "", Cell(delivery.Planned)));
                }
            }

            return (lines, declines);
        }

        /// <summary>The pull request's table: one line a placed call, in the universe's order.</summary>
        public static IReadOnlyList<string> Table(IEnumerable<Placed> lines) =>
            [.. lines.Select(l => string.Join('\t', l.Key, l.Arity.ToString(CultureInfo.InvariantCulture), Cell(l.Call), l.Position, l.Term, Cell(l.Graph), Cell(l.Translator), Cell(l.Decision)))];

        /// <summary>The gate's table: one line an operator, position and outcome, with its count, ordered.</summary>
        public static IReadOnlyList<string> FullTable(IEnumerable<Placed> lines) =>
            [.. lines.GroupBy(l => (l.Key, l.Position, l.Term, Graph: Cell(l.Graph), Translator: Cell(l.Translator), Decision: Cell(l.Decision)))
                .Select(g => string.Join('\t', g.Key.Key, g.Key.Position, g.Key.Term, g.Key.Graph, g.Key.Translator, g.Key.Decision, g.Count().ToString(CultureInfo.InvariantCulture)))
                .Order(StringComparer.Ordinal)];

        /// <summary>
        /// The measurement list (<c>operator-measurements.tsv</c>), computed from the crossing: for each key, what its rows
        /// need, Calcite's alone where the crossing gives it no Cosmos form, and otherwise the rows of each function a
        /// candidate names, and of the value itself where a candidate names none, with the pull request that measures them.
        /// </summary>
        public static IReadOnlyList<string> Measurements() =>
            [.. CosmosFunctionCrossing.Rows.Where(r => r.Key.Length > 0).GroupBy(r => r.Key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
            {
                var candidates = g.Where(r => r.Candidate != CosmosFunctionCrossing.None).ToList();
                var functions = candidates.SelectMany(r => r.Functions).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                if (candidates.Any(r => r.Functions.Count == 0))
                    functions.Add(ValueItself);
                var needs = candidates.Count == 0 ? "Calcite's alone: no Cosmos form" : "Calcite's, the emulator's and the probe account's rows of " + string.Join(", ", functions);
                var closers = string.Join(", ", candidates.Select(r => r.Closer).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
                return string.Join('\t', g.Key, string.Join(", ", g.Select(r => r.Candidate).Distinct(StringComparer.Ordinal)), needs, closers);
            })];

        /// <summary>What a candidate that names no function needs rows of: the operand the service returns as it holds it, a row for each kind a document stores.</summary>
        const string ValueItself = "the value itself, a row for each kind a document stores";

        /// <summary>The measurement list's header.</summary>
        public const string MeasurementsHeader = "key\tcandidates\tneeds\tcloser";

        /// <summary>
        /// The positions a call is placed at: a whole conjunct and beneath a <c>NOT</c> where it answers a boolean, a comparand
        /// against a literal of its type, and the operand of <c>IS NULL</c>; at the gate also a <c>CASE</c>'s condition and
        /// its arm at either polarity, a comparand against a parameter, and beneath an <c>OR</c> beside a call of no Cosmos form.
        /// </summary>
        static IEnumerable<(string Position, RexNode Condition)> Positions(OperatorProbe probe, RexCall call, bool full)
        {
            var rex = probe.Rex;
            var boolean = call.getType().getSqlTypeName() == SqlTypeName.BOOLEAN;
            RexNode? Make(Func<RexNode> make)
            {
                try
                {
                    return make();
                }
                catch (Exception)
                {
                    return null;
                }
            }

            var placed = new List<(string, RexNode?)>();
            if (boolean)
            {
                placed.Add(("conjunct", call));
                placed.Add(("NOT", Make(() => rex.makeCall(SqlStdOperatorTable.NOT, call))));
            }

            placed.Add(("comparand, a literal", Make(() => rex.makeCall(SqlStdOperatorTable.EQUALS, call, rex.makeZeroLiteral(call.getType())))));
            placed.Add(("IS NULL", Make(() => rex.makeCall(SqlStdOperatorTable.IS_NULL, call))));
            if (full)
            {
                var flag = probe.Ref(OperatorProbe.Boolean);
                if (boolean)
                {
                    placed.Add(("CASE condition", Make(() => rex.makeCall(SqlStdOperatorTable.CASE, call, flag, rex.makeLiteral(false)))));
                    placed.Add(("CASE arm, Pos", Make(() => rex.makeCall(SqlStdOperatorTable.CASE, flag, call, rex.makeLiteral(false)))));
                    placed.Add(("CASE arm, Neg", Make(() => rex.makeCall(SqlStdOperatorTable.NOT, rex.makeCall(SqlStdOperatorTable.CASE, flag, call, rex.makeLiteral(true))))));
                }

                placed.Add(("comparand, a parameter", Make(() => rex.makeCall(SqlStdOperatorTable.EQUALS, call, rex.makeDynamicParam(call.getType(), 0)))));
                placed.Add(("beneath an OR", Make(() => rex.makeCall(SqlStdOperatorTable.OR, boolean ? call : rex.makeCall(SqlStdOperatorTable.IS_NULL, call), NoForm(probe)))));
            }

            return placed.Where(p => p.Item2 is not null).Select(p => (p.Item1, p.Item2!));
        }

        /// <summary>A condition of an operator with no Cosmos form over the row's first text: <c>SOUNDEX(t0) = 'A000'</c>.</summary>
        static RexNode NoForm(OperatorProbe probe) =>
            probe.Rex.makeCall(SqlStdOperatorTable.EQUALS, probe.Rex.makeCall(SqlLibraryOperators.SOUNDEX, probe.Ref(0)), probe.Rex.makeLiteral("A000"));

        /// <summary>
        /// Reads and asks one placed call through the production statement, the occurrence capture armed: for each conjunct the
        /// condition splits into, the loader's term, the graph's answer, the translator's, and the decision.
        /// </summary>
        static Placed Ask(OperatorProbe probe, CosmosContainerMetadata container, IReadOnlyList<CosmosReading> readings, string key, RexCall call, string position, RexNode condition, List<string> declines)
        {
            var heard = new OccurrenceRecorder();
            var arity = call.getOperands().size();
            CosmosFilterStatement statement;
            List<bool> admitted;
            try
            {
                using (heard.Arm())
                {
                    statement = CosmosFilterStatement.Of(condition, OperatorProbe.Paths, readings, container, probe.Rex);
                    admitted = [.. Enumerable.Range(0, statement.Conjuncts.Count).Select(statement.IsAdmitted)];
                }
            }
            catch (Exception e)
            {
                return new(key, arity, call.toString(), position, "", "", "", "throws: " + e.GetType().Name + ": " + e.Message);
            }

            var said = heard.Heard.ToLookup(h => h.Digest, StringComparer.Ordinal);
            var terms = new List<string>();
            var graphs = new List<string>();
            var translators = new List<string>();
            var decisions = new List<string>();
            for (var i = 0; i < statement.Conjuncts.Count; i++)
            {
                var conjunct = statement.Statement.Conjuncts[i];
                var digest = statement.Conjuncts[i].toString();
                var told = said[digest].ToList();
                terms.Add(conjunct.Subterms.OfType<SqlPredicate.Opaque>().Any() ? "opaque" : "read");

                var graph = told.LastOrDefault(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome is not ("written by the translator" or "refused by the translator"));
                graphs.Add(RenderingFamily.Owns(conjunct) == false ? "not owned"
                    : graph is null ? "not asked"
                    : graph.Outcome + (graph.Reason is { } why ? ": " + why : ""));
                if (graph?.Reason?.Contains(OccurrenceCensus.WaitDecline, StringComparison.Ordinal) == true)
                    declines.Add($"{key} at {position}: {graph.Reason}");

                var refusal = told.LastOrDefault(h => h.Site == CosmosOccurrenceCapture.Translator && h.Outcome == "refused");
                translators.Add(told.Any(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome == "written by the translator") ? "written"
                    : told.Any(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome == "refused by the translator") ? "refused: " + (refusal?.Reason ?? "")
                    : "not asked");

                decisions.Add(admitted[i] ? statement.Form(i) is not null ? OccurrenceCensus.Sent : OccurrenceCensus.WrittenByTheTranslator : OccurrenceCensus.ComputedInCalcite);
            }

            return new(key, arity, call.toString(), position, string.Join(" | ", terms), string.Join(" | ", graphs), string.Join(" | ", translators), string.Join(" | ", decisions));
        }

        /// <summary>
        /// An aggregate's samples asked of <c>CosmosAggregate.CanImplement</c>, grouped and ungrouped: its first at the pull
        /// request's size, and at the gate each with a filter, a <c>DISTINCT</c> and an ordering of its own beside it.
        /// </summary>
        static IEnumerable<Placed> Aggregates(OperatorProbe probe, string key, SqlAggFunction aggregate, IReadOnlyList<CosmosReading> readings, bool full)
        {
            var samples = probe.AggregateSamples(aggregate);
            if (samples.Count == 0)
            {
                yield return new(key, 0, "", "probe owed", "", "", "", "no fields of the probe's row give a call Calcite's checker admits and its inference types");
                yield break;
            }

            var input = probe.InputRowType();
            foreach (var (modifier, call) in (full ? samples : samples.Take(1)).SelectMany(s => full ? Modified(s) : [("", s)]))
                foreach (var grouped in new[] { true, false })
                {
                    string decision;
                    try
                    {
                        decision = CosmosAggregate.CanImplement(call, input, OperatorProbe.Paths, readings, OperatorProbe.Facts, grouped, CosmosServiceTarget.Azure) ? OccurrenceCensus.Pushed : "computed in process";
                    }
                    catch (Exception e)
                    {
                        decision = "throws: " + e.GetType().Name + ": " + e.Message;
                    }

                    yield return new(key, call.getArgList().size(), call.toString(), (grouped ? "aggregate, grouped" : "aggregate, ungrouped") + modifier, "", "", "", decision);
                }
        }

        /// <summary>An aggregate sample as it stands and with each modifier Calcite builds it with: a filter by the row's boolean, <c>DISTINCT</c>, and an ordering by the first integer.</summary>
        static IEnumerable<(string, AggregateCall)> Modified(AggregateCall call)
        {
            yield return ("", call);
            var aggregation = call.getAggregation();
            var none = com.google.common.collect.ImmutableList.of();
            var modified = new List<(string, Func<AggregateCall>)>
            {
                (", filtered", () => AggregateCall.create(aggregation, call.isDistinct(), false, false, none, call.getArgList(), OperatorProbe.Boolean, null, call.getCollation(), call.getType(), call.getName())),
                (", distinct", () => AggregateCall.create(aggregation, true, false, false, none, call.getArgList(), -1, null, call.getCollation(), call.getType(), call.getName())),
                (", ordered", () => AggregateCall.create(aggregation, call.isDistinct(), false, false, none, call.getArgList(), -1, null,
                    org.apache.calcite.rel.RelCollations.of(new RelFieldCollation(OperatorProbe.Integer)), call.getType(), call.getName())),
            };
            foreach (var (name, make) in modified)
            {
                if (name == ", filtered" && aggregation.allowsFilter() == false || name == ", distinct" && call.getArgList().size() == 0)
                    continue;

                AggregateCall? built;
                try
                {
                    built = make();
                }
                catch (Exception)
                {
                    // Calcite builds no call of this aggregate with this modifier.
                    built = null;
                }

                if (built is not null)
                    yield return (name, built);
            }
        }

        /// <summary>A cell of a table: one line, its tabs spaces, at most 300 characters.</summary>
        public static string Cell(string text)
        {
            var line = text.Replace('\t', ' ').Replace("\r", "").Replace('\n', ' ');
            return line.Length <= 300 ? line : line[..300];
        }

        /// <summary>A message's first line, at most 200 characters.</summary>
        public static string Line(string text)
        {
            var line = text.Split('\n')[0].TrimEnd('\r').Replace('\t', ' ');
            return line.Length <= 200 ? line : line[..200];
        }

    }

}
