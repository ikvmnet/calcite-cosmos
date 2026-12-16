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
    /// its calls built by <see cref="OperatorProbe"/>, delivered as a connection delivers them (<see cref="OperatorConnection"/>),
    /// and the delivered calls placed at the positions a filter gives a call, each read by the production loader and asked of
    /// the rendering graph and the translator through the production statement of the planning form the filter rule asks,
    /// under a declaration that types each path the probe's row reads; every aggregate's delivered calls asked of
    /// <c>CosmosAggregate</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>At the pull request's size</b> each scalar operator's sample is delivered and placed as a whole conjunct where it
    /// answers a boolean, beneath a <c>NOT</c>, as a comparand against a literal of its type, and beneath <c>IS NULL</c>; each
    /// aggregate's first sample is delivered grouped and ungrouped. <b>At the gate's</b> every call the probe builds, at every
    /// arity, type and profile, is delivered and placed there and also as a <c>CASE</c>'s condition and arms, as a comparand
    /// against a parameter, beneath an <c>OR</c> beside a call of no Cosmos form, and nested one level past the place depth
    /// and past the narrow depth; and every aggregate sample with each modifier written as SQL writes it, <c>FILTER</c>,
    /// <c>DISTINCT</c>, <c>WITHIN GROUP</c> and <c>WITHIN DISTINCT</c>.
    /// </para>
    /// <para>
    /// <b>What is placed</b> is the delivered call: what conversion wrote, read back over the probe's row. A call conversion
    /// writes none of the probe's row reads, folded into a field or a literal or refused, is placed as built and marked
    /// <see cref="Undelivered"/>, and one whose statement the probe's own writer could not write is placed as built and
    /// marked <see cref="Unwritten"/>, each asserted only by the snapshot. <b>What is recorded</b> is today's path, for each
    /// conjunct of the planning form (<see cref="Ask"/>): the loader's term (read, or opaque where any of its subterms is), the
    /// rendering graph's answer (proved, its verdict, not owned, or not asked, and the weakening it gives of one the filter
    /// keeps in process), the translator's (written, refused with its message, or not asked), and the decision that
    /// survived, rechecked where a weakening is sent; and beside the placed calls what conversion and planning
    /// wrote. The graph's generation is built before anything is asked, and a decline by its wait fails the test rather than
    /// enter the table.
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

        /// <summary>What a position says of a call placed as built, which no connection delivers.</summary>
        public const string Undelivered = ", a call no connection delivers";

        /// <summary>What a position says of a call placed as built, whose statement the probe's own writer could not write, so that no connection was asked.</summary>
        public const string Unwritten = ", a call the probe wrote no statement of";

        /// <summary>What a position says of an aggregate call conversion wrote, asked where planning chose no aggregate call.</summary>
        public const string Converted = ", conversion's call";

        /// <summary>What a position says of an aggregate call planning wrote over an expression the probe's row does not hold, which is not asked.</summary>
        public const string Computed = ", a call planning writes over an expression the probe's row does not hold";

        /// <summary>The mark of a call placed as built: whether a connection was asked, by what its delivery says.</summary>
        static string MarkOf(OperatorDelivery delivery) => delivery.Unwritten ? Unwritten : Undelivered;

        /// <summary>
        /// The call a scalar's delivery places, and the mark its positions carry: the call conversion wrote, read back over the
        /// probe's row, unmarked; or where it wrote none, the call as the probe built it, marked by why.
        /// </summary>
        internal static (RexCall Call, string Mark) Placement(OperatorDelivery delivery) =>
            delivery.Delivered is RexCall made ? (made, "") : ((RexCall)delivery.Call!, MarkOf(delivery));

        /// <summary>The modifier an aggregate's distinct keys write, which the call's own SQL does not.</summary>
        public const string WithinDistinct = ", within distinct";

        /// <summary>What the declaration says of each path the probe's row reads, as the rules a container's facts take.</summary>
        public static IReadOnlyList<JsonFactRule> Rules { get; } =
            [.. OperatorProbe.Row.Where(f => f.Path.Length > 0).SelectMany(f => f.Claims.Select(claim => JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property(f.Path), claim))))];

        /// <summary>Runs the probe at the pull request's size or the gate's: every placed call's line, and the reasons a decline by wait gave.</summary>
        public static (IReadOnlyList<Placed> Lines, IReadOnlyList<string> Declines) Run(bool full)
        {
            var reasoning = TestReasoning.Own();
            var container = new CosmosContainerMetadata("probe").WithFacts(Rules).WithReasoning(reasoning);
            var deliveries = full ? null : OperatorConnection.Deliveries.Value;
            var decided = new (List<Placed> Lines, List<string> Declines)[CosmosOperatorUniverse.All.Count];
            OperatorConnection.Pool.ForEach(reasoning, (op, place, pool) => decided[place] = Decided(op, container, deliveries, pool));
            return ([.. decided.SelectMany(d => d.Lines)], [.. decided.SelectMany(d => d.Declines)]);
        }

        /// <summary>One operator's placed calls' lines and declines, its samples delivered already at the pull request's size and its calls through the pool at the gate's.</summary>
        static (List<Placed> Lines, List<string> Declines) Decided(SqlOperator op, CosmosContainerMetadata container, IReadOnlyDictionary<string, IReadOnlyList<OperatorDelivery>>? deliveries, OperatorConnection.Pool pool)
        {
            var probe = pool.Probe;
            var readings = OperatorProbe.Row.Select(f => f.Reading).ToList();
            var full = deliveries is null;
            var key = CosmosOperatorKey.Of(op);
            if (op.requiresOver())
                return ([new(key, 0, "", "window", "", "", "", "computed in Calcite: the adapter has no window node")], []);

            if (op is SqlAggFunction aggregate)
                return ([.. Aggregates(probe, pool, deliveries, key, aggregate, readings)], []);

            var lines = new List<Placed>();
            var declines = new List<string>();
            IReadOnlyList<OperatorDelivery> delivered = deliveries is null
                ? [.. probe.Calls(op).Select(call => pool.Deliver(op, call))]
                : [.. deliveries[key].Where(d => d.Call is not null)];
            if (delivered.Count == 0)
                lines.Add(new(key, 0, "", "probe owed", "", "", "", probe.Unbuilt(op) ?? (full ? "no call builds" : OperatorProbe.NoSample)));

            var placed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var delivery in delivered)
            {
                var (call, mark) = Placement(delivery);
                if (placed.Add(call.toString() + mark))
                    foreach (var (position, condition, beside) in Positions(probe, call, full, nested: placed.Count == 1))
                        lines.Add(Ask(probe, container, readings, key, ((RexCall)delivery.Call!).getOperands().size(), call, position + mark, condition, beside, declines));
            }

            foreach (var delivery in deliveries?[key].Take(1) ?? delivered)
                lines.AddRange(Delivery(key, "", delivery));

            return (lines, declines);
        }

        /// <summary>What conversion and planning wrote of a delivered call, two lines, under a position's suffix.</summary>
        static IEnumerable<Placed> Delivery(string key, string suffix, OperatorDelivery delivery)
        {
            yield return new(key, 0, "", "a connection's conversion" + suffix, "", "", "", Cell(delivery.Converted.Length > 0 ? delivery.Converted : delivery.Sql));
            yield return new(key, 0, "", "a connection's planning" + suffix, "", "", "", Cell(delivery.Planned));
        }

        /// <summary>The pull request's table: one line a placed call, in the universe's order.</summary>
        public static IReadOnlyList<string> Table(IEnumerable<Placed> lines) =>
            [.. lines.Select(l => string.Join('\t', l.Key, l.Arity.ToString(CultureInfo.InvariantCulture), Cell(l.Call), l.Position, l.Term, Cell(l.Graph), Cell(l.Translator), Cell(l.Decision)))];

        /// <summary>The gate's table: one line an operator, position and outcome, with its count, ordered.</summary>
        public static IReadOnlyList<string> FullTable(IEnumerable<Placed> lines) =>
            [.. lines.GroupBy(l => (l.Key, l.Position, l.Term, Graph: Cell(Uncounted(l.Graph)), Translator: Cell(l.Translator), Decision: Cell(l.Decision)))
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
        /// its arm at either polarity, a comparand against a parameter, beneath an <c>OR</c> beside a call of no Cosmos form,
        /// and for an operator's first call nested one level past each search budget (<see cref="Nested"/>), whose search
        /// costs the graph a fifth of a second a call. Each with the row's boolean a <c>CASE</c> places beside the call, which
        /// the planning form makes a conjunct of its own where it takes the <c>CASE</c> apart.
        /// </summary>
        internal static IEnumerable<(string Position, RexNode Condition, RexNode? Beside)> Positions(OperatorProbe probe, RexCall call, bool full, bool nested)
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

            var placed = new List<(string, RexNode?, RexNode?)>();
            if (boolean)
            {
                placed.Add(("conjunct", call, null));
                placed.Add(("NOT", Make(() => rex.makeCall(SqlStdOperatorTable.NOT, call)), null));
            }

            placed.Add(("comparand, a literal", Make(() => rex.makeCall(SqlStdOperatorTable.EQUALS, call, rex.makeZeroLiteral(call.getType()))), null));
            placed.Add(("IS NULL", Make(() => rex.makeCall(SqlStdOperatorTable.IS_NULL, call)), null));
            if (full)
            {
                var flag = probe.Ref(OperatorProbe.Boolean);
                if (boolean)
                {
                    placed.Add(("CASE condition", Make(() => rex.makeCall(SqlStdOperatorTable.CASE, call, flag, rex.makeLiteral(false))), flag));
                    placed.Add(("CASE arm, Pos", Make(() => rex.makeCall(SqlStdOperatorTable.CASE, flag, call, rex.makeLiteral(false))), flag));
                    placed.Add(("CASE arm, Neg", Make(() => rex.makeCall(SqlStdOperatorTable.NOT, rex.makeCall(SqlStdOperatorTable.CASE, flag, call, rex.makeLiteral(true)))), flag));
                }

                placed.Add(("comparand, a parameter", Make(() => rex.makeCall(SqlStdOperatorTable.EQUALS, call, rex.makeDynamicParam(call.getType(), 0))), null));
                placed.Add(("beneath an OR", Make(() => rex.makeCall(SqlStdOperatorTable.OR, boolean ? call : rex.makeCall(SqlStdOperatorTable.IS_NULL, call), NoForm(probe))), null));
                if (nested)
                    placed.AddRange(Nested(probe, call).Select(n => (n.Position, Make(() => n.Condition), (RexNode?)null)));
            }

            return placed.Where(p => p.Item2 is not null).Select(p => (p.Item1, p.Item2!, p.Item3));
        }

        /// <summary>What a line's graph says before the weakening the split sends of a conjunct, which the gate's table, whose lines count their calls, leaves unwritten.</summary>
        public const string Weakened = ", weakened: ";

        /// <summary>A graph's cell as the gate's table writes it, each weakening's text left out.</summary>
        static string Uncounted(string graph) =>
            string.Join(" | ", graph.Split(" | ").Select(g => g.IndexOf(Weakened, StringComparison.Ordinal) is >= 0 and var at ? g[..(at + Weakened.Length - 2)] : g));

        /// <summary>What a line's term says of a conjunct that is the row's boolean a <c>CASE</c> placed beside the call.</summary>
        public const string Flag = ", the placement's flag";

        /// <summary>
        /// The nested profile, one level past each search budget, so that each budget's cut is seen: the call as the operand of
        /// <see cref="RenderingTheory.PlaceDepth"/> calls of its result type, a text's <c>UPPER</c> and a number's <c>ABS</c>,
        /// compared with a literal of its type, its own call one level deeper than the graph images a place; and the call, or
        /// its comparison with a literal, in the else of <c>CASE</c>s one more deep than the narrow else is rooted beneath
        /// (<see cref="RenderingBundle.NarrowDepth"/>), each condition comparing the first integer with a number of its own.
        /// </summary>
        internal static IEnumerable<(string Position, RexNode Condition)> Nested(OperatorProbe probe, RexCall call)
        {
            var rex = probe.Rex;
            var family = call.getType().getSqlTypeName().getFamily();
            var wrapper = family == SqlTypeFamily.CHARACTER ? SqlStdOperatorTable.UPPER : family == SqlTypeFamily.NUMERIC ? SqlStdOperatorTable.ABS : null;
            if (wrapper is not null)
            {
                RexNode nested = call;
                for (var level = 0; level < RenderingTheory.PlaceDepth; level++)
                    nested = rex.makeCall(wrapper, nested);

                yield return ("nested past the place depth", rex.makeCall(SqlStdOperatorTable.EQUALS, nested, rex.makeZeroLiteral(nested.getType())));
            }

            RexNode? leaf = call.getType().getSqlTypeName() == SqlTypeName.BOOLEAN ? call : null;
            if (leaf is null)
            {
                try
                {
                    leaf = rex.makeCall(SqlStdOperatorTable.EQUALS, call, rex.makeZeroLiteral(call.getType()));
                }
                catch (Exception)
                {
                    // A type with no literal to compare with: the call is tested for null beneath the conditions instead.
                    leaf = rex.makeCall(SqlStdOperatorTable.IS_NULL, call);
                }
            }

            var choice = leaf;
            for (var depth = RenderingBundle.NarrowDepth + 1; depth >= 1; depth--)
                choice = rex.makeCall(SqlStdOperatorTable.CASE, rex.makeCall(SqlStdOperatorTable.EQUALS, probe.Ref(OperatorProbe.Integer), rex.makeExactLiteral(new java.math.BigDecimal(depth))), rex.makeLiteral(false), choice);

            yield return ("nested past the narrow depth", choice);
        }

        /// <summary>A condition of an operator with no Cosmos form over the row's first text: <c>SOUNDEX(t0) = 'A000'</c>.</summary>
        static RexNode NoForm(OperatorProbe probe) =>
            probe.Rex.makeCall(SqlStdOperatorTable.EQUALS, probe.Rex.makeCall(SqlLibraryOperators.SOUNDEX, probe.Ref(0)), probe.Rex.makeLiteral("A000"));

        /// <summary>
        /// Reads and asks one placed call through the production statement, the occurrence capture armed, as the filter rule
        /// asks a filter's condition (<c>CosmosFilterRule.IsTranslatable</c>): of its planning form
        /// (<see cref="CosmosFactRewriter.Planned"/>), which takes apart a <c>CASE</c> whose arm raises nowhere and lifts a
        /// comparison over a <c>CASE</c> whose else is null. For each conjunct the planning form splits into, the loader's
        /// term, the graph's answer, the translator's, and the decision; the row's boolean the placement put beside the call,
        /// <paramref name="beside"/>, is marked in its term (<see cref="Flag"/>).
        /// </summary>
        internal static Placed Ask(OperatorProbe probe, CosmosContainerMetadata container, IReadOnlyList<CosmosReading> readings, string key, int arity, RexCall call, string position, RexNode condition, RexNode? beside, List<string> declines)
        {
            var heard = new OccurrenceRecorder();
            CosmosFilterStatement statement;
            List<bool> admitted;
            try
            {
                using (heard.Arm())
                {
                    // A statement is read and asked once a node: where the planning form is a node this placement did not
                    // build, the flag its CASE placements share, an operand of the call or the FALSE Calcite's builder
                    // shares, a copy of it is this placement's own, as each condition placed is.
                    var planned = CosmosFactRewriter.Planned(condition, OperatorProbe.Paths, container, CosmosImplementor.DefaultRootAlias, probe.Rex, readings);
                    statement = CosmosFilterStatement.Of(ReferenceEquals(planned, condition) ? condition : probe.Rex.copy(planned), OperatorProbe.Paths, readings, container, probe.Rex);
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
                terms.Add((conjunct.Subterms.OfType<SqlPredicate.Opaque>().Any() ? "opaque" : "read") + (beside is not null && statement.Conjuncts[i].equals(beside) ? Flag : ""));

                var graph = told.LastOrDefault(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome is not ("written by the translator" or "refused by the translator"));
                graphs.Add(RenderingFamily.Owns(conjunct) == false ? "not owned"
                    : graph is null ? "not asked"
                    : graph.Outcome + (graph.Reason is { } why ? ": " + why : ""));
                if (graph?.Reason?.Contains(OccurrenceCensus.WaitDecline, StringComparison.Ordinal) == true)
                    declines.Add($"{key} at {position}: {graph.Reason}");

                // What the split sends of a conjunct no answer admits: the graph's weakening of it, as the split asks it.
                var weakening = admitted[i] ? null : statement.WeakeningOf(i).Rex;
                if (weakening is not null)
                    graphs[i] += Weakened + (statement.PrintWeakening(i, new CosmosParameterList()) ?? weakening.ToString());

                var refusal = told.LastOrDefault(h => h.Site == CosmosOccurrenceCapture.Translator && h.Outcome == "refused");
                translators.Add(told.Any(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome == "written by the translator") ? "written"
                    : told.Any(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome == "refused by the translator") ? "refused: " + (refusal?.Reason ?? "")
                    : "not asked");

                decisions.Add(admitted[i] ? statement.Form(i) is not null ? OccurrenceCensus.Sent : OccurrenceCensus.WrittenByTheTranslator
                    : weakening is not null ? OccurrenceCensus.Rechecked : OccurrenceCensus.ComputedInCalcite);
            }

            return new(key, arity, call.toString(), position, string.Join(" | ", terms), string.Join(" | ", graphs), string.Join(" | ", translators), string.Join(" | ", decisions));
        }

        /// <summary>
        /// An aggregate's samples, delivered grouped and ungrouped, each call planning chose asked of <c>CosmosAggregate.CanImplement</c>
        /// over the row the statement reads, as the connection's derived table types it: its first at the pull request's size,
        /// and at the gate each with every modifier beside it (<see cref="Modified"/>). Where planning chose no aggregate call,
        /// conversion's calls are asked and marked <see cref="Converted"/>; where conversion wrote none either, the
        /// sample is asked as built and marked <see cref="Undelivered"/>, or <see cref="Unwritten"/> where the probe could not
        /// write its statement. A call planning wrote over an expression the row does not hold is marked <see cref="Computed"/>,
        /// with what planning chose for it and the aggregate rule's refusal as planning heard it, or that the rule asked none.
        /// </summary>
        static IEnumerable<Placed> Aggregates(OperatorProbe probe, OperatorConnection.Pool pool, IReadOnlyDictionary<string, IReadOnlyList<OperatorDelivery>>? deliveries,
            string key, SqlAggFunction aggregate, IReadOnlyList<CosmosReading> readings)
        {
            var samples = probe.AggregateSamples(aggregate);
            if (samples.Count == 0)
            {
                yield return new(key, 0, "", "probe owed", "", "", "", "no fields of the probe's row give a call Calcite's checker admits and its inference types");
                yield break;
            }

            var asked = (deliveries is null ? samples.SelectMany(Modified) : [("", samples[0])]).SelectMany(m => new[] { true, false }.Select(grouped => (m.Item1, m.Item2, grouped)));
            foreach (var (modifier, call, grouped) in asked)
            {
                var delivery = deliveries is null ? pool.Deliver(aggregate, call, grouped, modifier) : deliveries[key][grouped ? 1 : 0];
                var position = (grouped ? "aggregate, grouped" : "aggregate, ungrouped") + modifier;
                var placed = delivery.Planning.Count > 0 ? delivery.Planning.Select(p => (p.Call, p.Written, p.Pushed, p.Refusal, Mark: p.Call is null ? Computed : ""))
                    : delivery.Aggregates.Count > 0 ? delivery.Aggregates.Select(c => ((AggregateCall?)c, c.toString(), false, (string?)null, Mark: Converted))
                    : [((AggregateCall?)call, call.toString(), false, (string?)null, Mark: MarkOf(delivery))];
                foreach (var (made, written, pushed, told, mark) in placed)
                {
                    string decision;
                    try
                    {
                        decision = made is null ? pushed ? OccurrenceCensus.Pushed : OccurrenceCensus.ComputedInCalcite + ": " + (told ?? OccurrenceCensus.NotAsked)
                            : CosmosAggregate.RefusalOf(made, delivery.Input ?? throw new InvalidOperationException("the delivery holds no row"), OperatorProbe.Paths, readings, OperatorProbe.Facts, grouped, CosmosServiceTarget.Azure) is { } refusal
                            ? OccurrenceCensus.ComputedInCalcite + ": " + refusal
                            : OccurrenceCensus.Pushed;
                    }
                    catch (Exception e)
                    {
                        decision = "throws: " + e.GetType().Name + ": " + e.Message;
                    }

                    yield return new(key, call.getArgList().size(), made?.toString() ?? written, position + mark, "", "", "", decision);
                }

                foreach (var line in Delivery(key, ", " + position, delivery))
                    yield return line;
            }
        }

        /// <summary>
        /// An aggregate sample as it stands and with each modifier SQL writes of one, where Calcite builds the call: a filter by
        /// the row's boolean, <c>DISTINCT</c>, an ordering by the first integer, written <c>WITHIN GROUP</c>, and <c>WITHIN
        /// DISTINCT</c> by the row's first text.
        /// </summary>
        internal static IEnumerable<(string Modifier, AggregateCall Call)> Modified(AggregateCall call)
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
                (WithinDistinct, () => AggregateCall.create(aggregation, call.isDistinct(), false, false, none, call.getArgList(), -1, org.apache.calcite.util.ImmutableBitSet.of(0),
                    call.getCollation(), call.getType(), call.getName())),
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
