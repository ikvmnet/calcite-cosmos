using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using Microsoft.Azure.Cosmos;

using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rel.rel2sql;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.dialect;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.parser;
using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The shape a connection delivers each of the probe's calls as (<c>DESIGN.md</c>, <i>An operator is known by what it
    /// is</i>): the call written as SQL over the probe's row, read off a Cosmos table as a model's view reads a document,
    /// then converted and planned by a real connection, with each function library its operator comes from, a conformance
    /// that checks arithmetic for a checked operator, Calcite's geography functions and the adapter's own; what
    /// conversion wrote is read off <c>Hook.CONVERTED</c>, and what planning chose off the nodes Volcano chose
    /// (<see cref="ChosenNodes"/>). The statement is explained, never run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The statement.</b> A call that answers a boolean is a filter's condition; any other is projected and compared with
    /// a literal of its type in the filter, so that what planning writes of a comparison is delivered too; and only
    /// projected where its type has no literal to compare with. An aggregate is the
    /// statement's one aggregate, grouped by the row's text or ungrouped, with the modifier the probe asks of it.
    /// </para>
    /// <para>
    /// <b>What is delivered.</b> The expression conversion wrote for the call, read back over the probe's row, is the call
    /// the completeness probe places (<see cref="OperatorDelivery.Delivered"/>); the aggregate calls conversion wrote, read
    /// back over the row as an aggregate's input, are those it asks of the aggregate rule. What planning chose is recorded
    /// beside it, the adapter's own weakenings left out, as the split writes them and no connection hands them over.
    /// </para>
    /// <para>
    /// Each expression is written as a template over operator keys, a field <c>$</c>, a literal <c>lit</c> and a parameter
    /// <c>?</c>; a reading of the probe's row, which conversion writes beneath the call and planning may merge into it, is a
    /// field. A statement the probe's own writer cannot spell, or spells as the parser refuses, is the probe's
    /// (<see cref="OperatorDelivery.NoSql"/>), never a connection's refusal.
    /// </para>
    /// </remarks>
    internal sealed class OperatorConnection : IDisposable
    {

        /// <summary>
        /// The deliveries at the pull request's size, by key, computed once a process: a scalar's sample, the smallest arity
        /// whose call a connection delivers as a call, or the smallest's where none does; an aggregate's first sample,
        /// ungrouped and then grouped. The completeness probe places them, and the crossing's <c>delivered</c> column reads
        /// the first.
        /// </summary>
        public static Lazy<IReadOnlyDictionary<string, IReadOnlyList<OperatorDelivery>>> Deliveries { get; } = new(DeliverAll, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>The probe's table in a connection's root.</summary>
        const string Table = "probe";

        readonly DbConnection _connection;
        readonly ChosenNodes _chosen = new();
        readonly List<RelNode> _converted = [];
        readonly HashSet<string> _readers;
        readonly List<string> _readings;
        readonly Dictionary<string, int> _ordinals;
        readonly org.apache.calcite.rel.type.RelDataType _row;

        OperatorConnection(string? fun, string conformance, CosmosReasoning reasoning)
        {
            var builder = new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
                Conformance = conformance,
            };
            if (fun is not null)
                builder.Fun = fun;

            var table = new CosmosTable(new CosmosContainerMetadata(Table).WithFacts(OperatorCompleteness.Rules).WithReasoning(reasoning), new NoExecutor());
            _connection = new CalciteDataSourceBuilder(builder.ConnectionString)
                .ConfigureRootSchema(root =>
                {
                    root.add(Table, table);
                    Apache.Calcite.Geography.Schema.GeographySchema.AddTo(root);
                    for (var entries = CosmosSchemaFunctions.Instance.entries().iterator(); entries.hasNext();)
                    {
                        var entry = (java.util.Map.Entry)entries.next();
                        root.add((string)entry.getKey(), (org.apache.calcite.schema.Function)entry.getValue());
                    }
                })
                .Build()
                .CreateConnection();
            _connection.Open();

            // The readings of the probe's row as this connection converts the derived table alone, in the row's order: a
            // reading is told by its expression wherever conversion or planning puts it.
            using (org.apache.calcite.runtime.Hook.CONVERTED.addThread(new Converted(_converted)))
            {
                using var command = _connection.CreateCommand();
                command.CommandText = $"EXPLAIN PLAN FOR SELECT * FROM {From}";
                command.ExecuteScalar();
            }

            var derived = Walk(_converted[0]).OfType<Project>().First(p => p.getInput() is TableScan);
            _row = derived.getRowType();
            var readings = derived.getProjects().toArray().Cast<RexNode>().ToList();
            _readings = [.. readings.Select(e => e.toString())];
            _ordinals = new(StringComparer.Ordinal);
            for (var ordinal = 0; ordinal < readings.Count; ordinal++)
                if (readings[ordinal] is not RexLiteral)
                    _ordinals.TryAdd(_readings[ordinal], ordinal);

            // A reading and every call within it, which planning may push apart from the reading's outer call.
            static IEnumerable<RexNode> Within(RexNode e) => e is RexCall call ? call.getOperands().toArray().Cast<RexNode>().SelectMany(Within).Prepend(e) : [];
            _readers = [.. readings.SelectMany(Within).Select(e => e.toString())];
        }

        /// <summary>The connections a run opens, one for each function library an operator is found in, the standard operators' with none.</summary>
        internal sealed class Pool(CosmosReasoning reasoning) : IDisposable
        {

            readonly Dictionary<(string Fun, string Conformance), OperatorConnection> _connections = [];

            /// <summary>The probe that writes the statements' literals.</summary>
            public OperatorProbe Probe { get; } = new();

            /// <summary>The container of the probe's row, whose conditions this pool's reasoning is asked of.</summary>
            public CosmosContainerMetadata Container { get; } = new CosmosContainerMetadata("probe").WithFacts(OperatorCompleteness.Rules).WithReasoning(reasoning);

            /// <summary>
            /// The connection an operator is delivered through: naming the library that holds it, and for an operator of a
            /// checked kind a conformance that checks arithmetic, since under any other conversion writes the plain one.
            /// </summary>
            static (string Fun, string Conformance) Named(SqlOperator op) =>
                (LibraryOf.Value.TryGetValue(op, out var library) ? library : "", op.getKind().name().StartsWith("CHECKED_", StringComparison.Ordinal) ? "BIG_QUERY" : "LENIENT");

            OperatorConnection For(SqlOperator op)
            {
                var named = Named(op);
                return _connections.TryGetValue(named, out var open) ? open : _connections[named] = new OperatorConnection(named.Fun.Length == 0 ? null : named.Fun, named.Conformance, reasoning);
            }

            /// <summary>
            /// Does something for each operator the universe holds, with its place, on every processor the process has, each
            /// thread with a pool of its own, the operators one connection delivers beside one another so that few open twice.
            /// </summary>
            /// <param name="reasoning">A thread's reasoning: one for all, or where each thread asks much, since a reasoning answers one question at a time, one of its own.</param>
            /// <param name="act">What is done.</param>
            public static void ForEach(Func<CosmosReasoning> reasoning, Action<SqlOperator, int, Pool> act) =>
                Parallel.ForEach(Partitioner.Create(CosmosOperatorUniverse.All.Select((op, place) => (Op: op, Place: place)).OrderBy(p => Named(p.Op)).ToList(), loadBalance: true),
                    new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, () => new Pool(reasoning()), (p, _, pool) =>
                    {
                        act(p.Op, p.Place, pool);
                        return pool;
                    }, pool => pool.Dispose());

            /// <summary>Delivers a scalar call through the connection its operator's library opens.</summary>
            public OperatorDelivery Deliver(SqlOperator op, RexNode call) => For(op).DeliverScalar(Probe, call);

            /// <summary>Delivers an aggregate call, grouped or not, with the modifier written as SQL writes it.</summary>
            public OperatorDelivery Deliver(SqlAggFunction aggregate, AggregateCall call, bool grouped, string modifier) =>
                For(aggregate).DeliverAggregate(Probe, call, grouped, modifier);

            public void Dispose()
            {
                foreach (var connection in _connections.Values)
                    connection.Dispose();
            }

        }

        /// <summary>The deliveries at the pull request's size (<see cref="Deliveries"/>).</summary>
        static IReadOnlyDictionary<string, IReadOnlyList<OperatorDelivery>> DeliverAll()
        {
            var deliveries = new ConcurrentDictionary<string, IReadOnlyList<OperatorDelivery>>(StringComparer.Ordinal);
            var reasoning = TestReasoning.Own();
            Pool.ForEach(() => reasoning, (op, _, pool) => deliveries[CosmosOperatorKey.Of(op)] = op switch
            {
                _ when op.requiresOver() => [new OperatorDelivery("not written: a window function, which the probe places nowhere", "", "")],
                SqlAggFunction aggregate => pool.Probe.AggregateSamples(aggregate) is [var call, ..]
                    ? [pool.Deliver(aggregate, call, grouped: false, ""), pool.Deliver(aggregate, call, grouped: true, "")]
                    : [new OperatorDelivery("not written: no aggregate sample builds", "", "")],
                _ => Scalar(pool, op),
            });
            return deliveries;
        }

        /// <summary>
        /// A scalar's delivery at the pull request's size: its smallest arity's sample, or the next arity's where conversion
        /// writes none of the smaller that the probe's row reads, folded into a field or a literal or refused; past the
        /// samples, the first of its other calls whose delivery holds a call of the operator, a profile reading two fields
        /// where the samples read one twice, or failing that the first delivered as any call; the smallest's where none is.
        /// </summary>
        static IReadOnlyList<OperatorDelivery> Scalar(Pool pool, SqlOperator op)
        {
            var key = CosmosOperatorKey.Of(op);
            OperatorDelivery? first = null;
            OperatorDelivery? other = null;
            var tried = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sample in pool.Probe.Samples(op))
            {
                tried.Add(sample.toString());
                var delivery = pool.Deliver(op, sample);
                first ??= delivery;
                if (delivery.Delivered is not null)
                    return [delivery];
            }

            if (first is null)
                return [new OperatorDelivery("not written: " + (pool.Probe.Unbuilt(op) ?? OperatorProbe.NoSample), "", "")];

            foreach (var call in pool.Probe.Calls(op).Where(c => tried.Contains(c.toString()) == false).Take(Unfolded))
            {
                var delivery = pool.Deliver(op, call);
                if (delivery.Delivered is not null && delivery.Holds(key))
                    return [delivery];

                other ??= delivery.Delivered is not null ? delivery : null;
            }

            return [other ?? first];
        }

        /// <summary>How many of an operator's other calls are tried for one conversion does not fold, at most.</summary>
        const int Unfolded = 40;

        /// <summary>The function library each operator Calcite's library tables hold is found in, the first in Calcite's order; none for a standard operator.</summary>
        static readonly Lazy<Dictionary<SqlOperator, string>> LibraryOf = new(() =>
        {
            var standard = SqlStdOperatorTable.instance().getOperatorList().toArray().Cast<SqlOperator>().ToHashSet(ReferenceEqualityComparer.Instance);
            var found = new Dictionary<SqlOperator, string>(ReferenceEqualityComparer.Instance);
            foreach (var library in SqlLibrary.values())
            {
                if (library == SqlLibrary.STANDARD || library.fun is null || library.fun == "all")
                    continue;

                SqlOperatorTable table;
                try
                {
                    table = SqlLibraryOperatorTableFactory.INSTANCE.getOperatorTable(library);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var op in table.getOperatorList().toArray().Cast<SqlOperator>())
                    if (standard.Contains(op) == false && found.ContainsKey(op) == false)
                        found[op] = library.fun;
            }

            return found;
        });

        /// <summary>The name of a field of the probe's row as the derived table names it.</summary>
        static string Name(int ordinal) => OperatorProbe.Row[ordinal].Path.Length == 0 ? "doc" : OperatorProbe.Row[ordinal].Path;

        /// <summary>
        /// How the derived table reads each field of the probe's row off the document, as a model's view reads it: the
        /// accessor typed by its <c>RETURNING</c> clause where the type is one it returns, a cast of its text where a
        /// provider reads the type so, an untyped value as Cosmos's <c>StringToNumber</c> of its text, which the adapter
        /// types <c>ANY</c>, and the null type as a null; none for a type no SQL spells, <c>OTHER</c>'s.
        /// </summary>
        static string? Read(int ordinal)
        {
            var field = OperatorProbe.Row[ordinal];
            var path = $"'$.{field.Path}'";
            return ordinal switch
            {
                OperatorProbe.Document => "c.\"DOC\"",
                OperatorProbe.Array => $"JSON_QUERY(c.\"DOC\", {path} RETURNING VARCHAR ARRAY)",
                OperatorProbe.Geometry => $"CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c.\"DOC\", {path}))",
                _ => field.Type.getName() switch
                {
                    "VARCHAR" => $"JSON_VALUE(c.\"DOC\", {path})",
                    "DECIMAL" => $"JSON_VALUE(c.\"DOC\", {path} RETURNING DECIMAL(19, 4))",
                    "CHAR" => $"CAST(JSON_VALUE(c.\"DOC\", {path}) AS CHAR(1))",
                    "TIMESTAMP_TZ" => $"CAST(JSON_VALUE(c.\"DOC\", {path}) AS TIMESTAMP WITH TIME ZONE)",
                    "BINARY" => $"CAST(JSON_VALUE(c.\"DOC\", {path}) AS BINARY(1))",
                    "VARBINARY" or "UUID" or "VARIANT" => $"CAST(JSON_VALUE(c.\"DOC\", {path}) AS {field.Type.getName()})",
                    "ANY" => $"\"StringToNumber\"(JSON_VALUE(c.\"DOC\", {path}))",
                    "NULL" => "NULL",
                    "OTHER" => null,
                    var type => $"JSON_VALUE(c.\"DOC\", {path} RETURNING {type})",
                },
            };
        }

        /// <summary>The fields of the probe's row the derived table reads: every one SQL spells a reading of.</summary>
        static readonly int[] Spelled = [.. Enumerable.Range(0, OperatorProbe.Row.Count).Where(ordinal => Read(ordinal) is not null)];

        /// <summary>The derived table reading the probe's row, every field SQL spells in its ordinal's place and a null where SQL spells none.</summary>
        static string From { get; } = "(SELECT " + string.Join(", ", Enumerable.Range(0, OperatorProbe.Row.Count).Select(i => $"{Read(i) ?? "NULL"} AS \"{Name(i)}\"")) + $" FROM \"{Table}\" AS c) AS \"p\"";

        /// <summary>A context that writes a field of the probe's row as the derived table's column.</summary>
        static SqlImplementor.SimpleContext Context { get; } = new(CalciteSqlDialect.DEFAULT, new Field());

        /// <summary>
        /// A scalar call as a statement: the condition of a filter where it answers a boolean; otherwise projected and, where its
        /// type has a literal and the comparison is asked, compared with that literal in the filter; or why the probe cannot
        /// write it. A subtraction of two datetimes is written with the unit its interval names, <c>(a - b) DAY</c>, which the
        /// SQL writer leaves out.
        /// </summary>
        static string Statement(OperatorProbe probe, RexNode call, bool functionSyntax, bool compared)
        {
            if (Unspelled(call) is { } field)
                return OperatorDelivery.NoSql + $"the call reads {Name(field)}, a field of type {OperatorProbe.Row[field].Type.getName()}, which no SQL type spells";

            try
            {
                var text = call is RexCall { op: var op } subtraction && op == SqlStdOperatorTable.MINUS_DATE
                    ? $"({Sql(subtraction.getOperands().get(0) as RexNode)} - {Sql(subtraction.getOperands().get(1) as RexNode)}) DAY"
                    : Sql(functionSyntax ? AsFunction(probe, call) : call);
                if (call.getType().getSqlTypeName() == SqlTypeName.BOOLEAN)
                    return $"SELECT 1 FROM {From} WHERE {text}";

                string? literal = null;
                if (compared)
                {
                    try
                    {
                        literal = Sql(Comparand(probe, call.getType()));
                    }
                    catch (Exception)
                    {
                        // A type with no literal to compare with: a geometry, an array, a variant, an untyped value.
                        literal = null;
                    }
                }

                return literal is null ? $"SELECT {text} AS \"v\" FROM {From}" : $"SELECT {text} AS \"v\" FROM {From} WHERE {text} = {literal}";
            }
            catch (Exception e)
            {
                return OperatorDelivery.NoSql + OperatorCompleteness.Line(Message(e));
            }
        }

        /// <summary>
        /// The literal a statement compares a call's value with: a value of its type that none of the probe's own literals is,
        /// so that no comparison folds against an operand the call returns, text <c>'c'</c>, a number seven, a day, a time
        /// and a timestamp of 2021; a type's zero otherwise. A zero would let planning prove some comparisons empty, an
        /// <c>EXTRACT</c> of a year zero among them, and plan no call at all.
        /// </summary>
        static RexNode Comparand(OperatorProbe probe, org.apache.calcite.rel.type.RelDataType type)
        {
            var rex = probe.Rex;
            var name = type.getSqlTypeName();
            if (name == SqlTypeName.CHAR || name == SqlTypeName.VARCHAR)
                return rex.makeLiteral("c");
            if (SqlTypeUtil.isApproximateNumeric(type))
                return rex.makeApproxLiteral(java.math.BigDecimal.valueOf(7), type);
            if (SqlTypeUtil.isExactNumeric(type))
                return rex.makeExactLiteral(java.math.BigDecimal.valueOf(7), type);
            if (name == SqlTypeName.DATE)
                return rex.makeDateLiteral(new org.apache.calcite.util.DateString(2021, 3, 4));
            if (name == SqlTypeName.TIME)
                return rex.makeTimeLiteral(new org.apache.calcite.util.TimeString(5, 6, 7), 0);
            if (name == SqlTypeName.TIMESTAMP)
                return rex.makeTimestampLiteral(new org.apache.calcite.util.TimestampString(2021, 3, 4, 5, 6, 7), 0);

            return rex.makeZeroLiteral(type);
        }

        /// <summary>An expression as SQL over the derived table.</summary>
        static string Sql(RexNode node) => Context.toSql(null, node).toSqlString(CalciteSqlDialect.DEFAULT).getSql();

        /// <summary>The first field an expression reads that the derived table holds no reading of; none where it reads only fields SQL spells.</summary>
        static int? Unspelled(RexNode node)
        {
            var finder = new Fields();
            node.accept(finder);
            return finder.Read.Where(ordinal => Spelled.Contains(ordinal) == false).Select(ordinal => (int?)ordinal).FirstOrDefault();
        }

        /// <summary>
        /// The call with its own operator written as a function of its name, quoted, its operands as they are: a position
        /// function's class writes <c>NAME(a IN b)</c>, which the parser reads of <c>POSITION</c> alone, where a statement
        /// writes <c>INSTR(a, b)</c>; and a Cosmos function's name, <c>ToString</c>, is matched by its case.
        /// </summary>
        static RexNode AsFunction(OperatorProbe probe, RexNode call) => call is RexCall root
            ? probe.Rex.makeCall(root.getType(), new SqlUnresolvedFunction(new SqlIdentifier(root.getOperator().getName(), SqlParserPos.QUOTED_ZERO), null, null, null, null, SqlFunctionCategory.USER_DEFINED_FUNCTION), root.getOperands())
            : call;

        /// <summary>Whether a statement failed for how the probe spelled its operator: the parser refused it, or the validator found no function of the name.</summary>
        static bool Respelled(string failure) =>
            failure.StartsWith(nameof(SqlParseException), StringComparison.Ordinal) || failure.Contains("No match found for function signature", StringComparison.Ordinal);

        /// <summary>What a failure says at its root: the innermost cause's type and message, which a validator's position-only message wraps.</summary>
        static string Message(Exception e)
        {
            Exception inner = e;
            while ((inner as java.lang.Throwable)?.getCause() is Exception cause && ReferenceEquals(cause, inner) == false)
                inner = cause;
            while (inner.InnerException is { } next)
                inner = next;

            return inner.GetType().Name + ": " + inner.Message;
        }

        /// <summary>
        /// An aggregate call as a statement over the probe's row, grouped by its first text or ungrouped, its modifier written
        /// as SQL writes it: <c>FILTER</c>, <c>DISTINCT</c> and <c>WITHIN GROUP</c> as the call carries them, <c>WITHIN
        /// DISTINCT</c> by the row's text, and a filter written as a <c>CASE</c> in the argument; or why it cannot be written.
        /// </summary>
        static string Statement(OperatorProbe probe, AggregateCall call, bool grouped, string modifier)
        {
            try
            {
                var text = Context.toSql(call).toSqlString(CalciteSqlDialect.DEFAULT).getSql();
                if (modifier == OperatorCompleteness.WithinDistinct)
                    text += $" WITHIN DISTINCT (\"p\".\"{Name(0)}\")";
                return $"SELECT {text} AS \"v\" FROM {From}" + (grouped ? $" GROUP BY \"p\".\"{Name(0)}\"" : "");
            }
            catch (Exception e)
            {
                return OperatorDelivery.NoSql + OperatorCompleteness.Line(Message(e));
            }
        }

        /// <summary>
        /// Converts and plans a scalar call's statement, explaining it, and reads what each wrote. Where the statement fails
        /// for how the probe spelled the operator (<see cref="Respelled"/>), the operator's own name is tried; and where the
        /// parser refuses it, the call projected alone, since the literal it is compared with may be what is misspelled.
        /// </summary>
        OperatorDelivery DeliverScalar(OperatorProbe probe, RexNode call)
        {
            var sql = Statement(probe, call, functionSyntax: false, compared: true);
            if (sql.StartsWith(OperatorDelivery.NoSql, StringComparison.Ordinal))
                return new OperatorDelivery(sql, "", "") { Call = call };

            var (failure, weakened) = Explain(sql);
            if (_converted.Count == 0 && failure is not null)
            {
                var tried = new HashSet<string>(StringComparer.Ordinal) { sql };
                var parsed = failure.StartsWith(nameof(SqlParseException), StringComparison.Ordinal);
                var respelled = Respelled(failure);
                foreach (var (functionSyntax, compared) in new[] { (true, true), (false, false), (true, false) })
                {
                    if (functionSyntax && respelled == false || compared == false && parsed == false)
                        continue;

                    var retried = Statement(probe, call, functionSyntax, compared);
                    if (retried.StartsWith(OperatorDelivery.NoSql, StringComparison.Ordinal) || tried.Add(retried) == false)
                        continue;

                    var (again, rewritten) = Explain(retried);
                    if (_converted.Count > 0)
                    {
                        (sql, failure, weakened) = (retried, again, rewritten);
                        break;
                    }
                }

                if (_converted.Count == 0)
                    return parsed
                        ? new OperatorDelivery(OperatorDelivery.NoSql + "the parser refuses the probe's spelling: " + failure, "", "") { Call = call }
                        : new OperatorDelivery(sql, "fails to convert: " + failure, "") { Call = call };
            }

            var boolean = call.getType().getSqlTypeName() == SqlTypeName.BOOLEAN;
            var nodes = Walk(_converted[0]).ToList();
            var (expression, input) = boolean
                ? nodes.OfType<Filter>().Select(f => (f.getCondition(), f.getInput())).FirstOrDefault()
                : nodes.OfType<Project>().Select(p => ((RexNode)p.getProjects().get(0), p.getInput())).FirstOrDefault();
            var converted = expression is RexCall && _readers.Contains(expression.toString()) == false ? Template(expression, _readers) : OperatorDelivery.NoCall;
            var delivered = expression is null || converted == OperatorDelivery.NoCall ? null : Rebase(expression, input);
            var planned = _chosen.Nodes.Count > 0 ? Shapes(_chosen.Nodes, _readers, weakened) : "fails to plan: " + failure;
            return new OperatorDelivery(sql, converted, planned) { Call = call, Delivered = delivered };
        }

        /// <summary>Converts and plans an aggregate call's statement, explaining it, and reads what each wrote.</summary>
        OperatorDelivery DeliverAggregate(OperatorProbe probe, AggregateCall call, bool grouped, string modifier)
        {
            var sql = Statement(probe, call, grouped, modifier);
            if (sql.StartsWith(OperatorDelivery.NoSql, StringComparison.Ordinal))
                return new OperatorDelivery(sql, "", "") { Input = _row };

            var heard = new OccurrenceRecorder();
            var (failure, weakened) = Explain(sql, heard);
            if (_converted.Count == 0)
                return new OperatorDelivery(sql, "fails to convert: " + failure, "") { Input = _row };

            var nodes = Walk(_converted[0]).ToList();
            var aggregates = nodes.OfType<Aggregate>().SelectMany(a => a.getAggCallList().toArray().Cast<AggregateCall>().Select(c => Rebase(c, a.getInput()))).OfType<AggregateCall>().ToList();
            var told = heard.Heard.Where(h => h.Site == CosmosOccurrenceCapture.Aggregate).ToList();
            var planning = _chosen.Nodes.OfType<Aggregate>().SelectMany(a => a.getAggCallList().toArray().Cast<AggregateCall>()
                .Select(c => (Rebase(c, a.getInput()), Shape(c), a is Apache.Calcite.Cosmos.Adapter.Rel.CosmosRel, told.LastOrDefault(h => h.Digest == c.toString())?.Reason))).ToList();
            var planned = _chosen.Nodes.Count > 0 ? Shapes(_chosen.Nodes, _readers, weakened) : "fails to plan: " + failure;
            return new OperatorDelivery(sql, Shapes(nodes, _readers, new HashSet<string>()), planned) { Aggregates = aggregates, Planning = planning, Input = _row };
        }

        /// <summary>
        /// Explains a statement, the conversion hook, the chosen nodes and the rendering capture armed: why it failed, if it did,
        /// and the templates of the conjuncts of every weakening the split pushed, which planning's shapes leave out of a
        /// pushed filter.
        /// </summary>
        (string? Failure, IReadOnlySet<string> Weakened) Explain(string sql, OccurrenceRecorder? heard = null)
        {
            _converted.Clear();
            _chosen.Clear();
            string? failure = null;
            var rendering = new RenderingRecorder();
            using (rendering.Arm())
            using (heard?.Arm())
            using (org.apache.calcite.runtime.Hook.CONVERTED.addThread(new Converted(_converted)))
            using (org.apache.calcite.runtime.Hook.PLANNER.addThread(_chosen))
            {
                try
                {
                    using var command = _connection.CreateCommand();
                    command.CommandText = "EXPLAIN PLAN FOR " + sql;
                    command.ExecuteScalar();
                }
                catch (Exception e)
                {
                    failure = OperatorCompleteness.Line(Message(e));
                }
            }

            var weakened = rendering.Records.Where(r => r.Site == 3)
                .SelectMany(r => r.Statement.WeakeningOf(r.Conjunct).Rex is { } rex ? CosmosFilterStatement.ConjunctsOf(rex) : [])
                .Select(c => Template(c, _readers)).ToHashSet(StringComparer.Ordinal);
            return (failure, weakened);
        }

        /// <summary>
        /// An expression conversion wrote over a node's input, read back over the probe's row: a reference to the derived
        /// table's reading of a field is that field, a reading written in place is the field it reads, and anything else the
        /// input computes leaves the expression unread; none then.
        /// </summary>
        RexNode? Rebase(RexNode expression, RelNode input)
        {
            switch (input)
            {
                case Project project when project.getInput() is TableScan && IsReading(project):
                    return expression;
                case Project project:
                {
                    var projects = project.getProjects().toArray().Cast<RexNode>().ToList();
                    var rebased = new RexNode?[projects.Count];
                    var failed = false;
                    var result = expression.accept(new Substitute(i =>
                    {
                        if (failed)
                            return null;

                        var at = rebased[i] ??= Rebase(projects[i], project.getInput());
                        failed |= at is null;
                        return at;
                    }));
                    return failed ? null : (RexNode)result;
                }

                case Calc calc:
                {
                    var program = calc.getProgram();
                    var projects = program.getProjectList().toArray().Cast<RexLocalRef>().Select(p => program.expandLocalRef(p)).ToList();
                    var rebased = new RexNode?[projects.Count];
                    var failed = false;
                    var result = expression.accept(new Substitute(i =>
                    {
                        if (failed)
                            return null;

                        var at = rebased[i] ??= Rebase(projects[i], calc.getInput());
                        failed |= at is null;
                        return at;
                    }));
                    return failed ? null : (RexNode)result;
                }

                case Filter filter:
                    return Rebase(expression, filter.getInput());
                case org.apache.calcite.rel.convert.Converter converter:
                    return Rebase(expression, converter.getInput());
                case org.apache.calcite.plan.volcano.RelSubset subset when (subset.getBest() ?? subset.getOriginal()) is { } chosen:
                    return Rebase(expression, chosen);
                case TableScan:
                {
                    var failed = false;
                    var result = expression.accept(new Readings(_ordinals, () => failed = true));
                    return failed ? null : (RexNode)result;
                }

                default:
                    return null;
            }
        }

        /// <summary>Whether a projection over the probe's scan is the derived table's readings, each in its field's place.</summary>
        bool IsReading(Project project) =>
            project.getProjects().toArray().Cast<RexNode>().Select(e => e.toString()).SequenceEqual(_readings, StringComparer.Ordinal);

        /// <summary>An aggregate call conversion wrote over a node's input, read back over the probe's row; none where an argument, its filter or its ordering is anything but a field of the row.</summary>
        AggregateCall? Rebase(AggregateCall call, RelNode input)
        {
            int? Field(int index) => Rebase(new RexInputRef(index, ((org.apache.calcite.rel.type.RelDataTypeField)input.getRowType().getFieldList().get(index)).getType()), input) is RexInputRef reference
                ? reference.getIndex()
                : null;

            var arguments = call.getArgList().toArray().Cast<java.lang.Integer>().Select(i => Field(i.intValue())).ToList();
            if (arguments.Contains(null))
                return null;

            // A filter conversion writes as IS TRUE of a nullable condition is the condition's field: the aggregate's own
            // filter, which no rule reads but for whether it has one.
            int? filter = call.filterArg < 0 ? -1
                : Rebase(new RexInputRef(call.filterArg, ((org.apache.calcite.rel.type.RelDataTypeField)input.getRowType().getFieldList().get(call.filterArg)).getType()), input) switch
                {
                    RexInputRef reference => reference.getIndex(),
                    RexCall truth when truth.getKind() == SqlKind.IS_TRUE && truth.getOperands().get(0) is RexInputRef reference => reference.getIndex(),
                    _ => null,
                };
            if (filter is null)
                return null;

            var collations = new List<RelFieldCollation>();
            foreach (var collation in call.getCollation().getFieldCollations().toArray().Cast<RelFieldCollation>())
            {
                if (Field(collation.getFieldIndex()) is not { } ordered)
                    return null;

                collations.Add(collation.withFieldIndex(ordered));
            }

            org.apache.calcite.util.ImmutableBitSet? distinctKeys = null;
            if (call.distinctKeys is { } keys)
            {
                var mapped = keys.toList().toArray().Cast<java.lang.Integer>().Select(i => Field(i.intValue())).ToList();
                if (mapped.Contains(null))
                    return null;

                distinctKeys = org.apache.calcite.util.ImmutableBitSet.of(mapped.Select(m => m!.Value).ToArray());
            }

            return AggregateCall.create(call.getAggregation(), call.isDistinct(), call.isApproximate(), call.ignoreNulls(), call.rexList,
                java.util.Arrays.asList([.. arguments.Select(a => (object)java.lang.Integer.valueOf(a!.Value))]), filter.Value, distinctKeys,
                RelCollations.of(java.util.Arrays.asList([.. collations.Cast<object>()])), call.getType(), call.getName());
        }

        /// <summary>Every node of a converted plan, from its root.</summary>
        static IEnumerable<RelNode> Walk(RelNode root)
        {
            yield return root;
            foreach (var input in root.getInputs().toArray().Cast<RelNode>())
                foreach (var node in Walk(input))
                    yield return node;
        }

        /// <summary>
        /// The templates of the calls the nodes hold at the top of their expressions, each once, ordered: but the readings, and
        /// a pushed filter's conjuncts the split wrote as a weakening; where they hold none, that they hold no call, as a call
        /// conversion folds into a field or a literal leaves.
        /// </summary>
        static string Shapes(IEnumerable<RelNode> nodes, HashSet<string> readers, IReadOnlySet<string> weakened)
        {
            var shapes = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                // A pushed filter's weakenings are the split's, left out of its condition, which is then the rest's conjunction.
                if (node is Apache.Calcite.Cosmos.Adapter.Rel.CosmosFilter filter
                    && CosmosFilterStatement.ConjunctsOf(filter.getCondition()) is var conjuncts && conjuncts.Any(c => weakened.Contains(Template(c, readers))))
                {
                    var kept = conjuncts.Where(c => weakened.Contains(Template(c, readers)) == false).Select(c => Template(c, readers)).ToList();
                    if (kept.Count > 1 || kept.Count == 1 && kept[0] != "$")
                        shapes.Add(kept.Count == 1 ? kept[0] : "AND(" + string.Join(", ", kept) + ")");
                    continue;
                }

                var top = new TopLevel();
                node.accept(top);
                foreach (var expression in top.Expressions.Where(e => readers.Contains(e.toString()) == false))
                    shapes.Add(Template(expression, readers));
                if (node is Aggregate aggregate)
                    shapes.UnionWith(aggregate.getAggCallList().toArray().Cast<AggregateCall>().Select(Shape));
            }

            return shapes.Count > 0 ? string.Join("; ", shapes) : OperatorDelivery.NoCall;
        }

        /// <summary>An aggregate call as a template: its key over a field for each argument, and its modifiers.</summary>
        static string Shape(AggregateCall call) =>
            CosmosOperatorKey.Of(call.getAggregation()) + "(" + string.Join(", ", Enumerable.Repeat("$", call.getArgList().size())) + ")"
            + (call.isDistinct() ? " distinct" : "") + (call.filterArg >= 0 ? " filtered" : "") + (call.distinctKeys is null ? "" : " within distinct")
            + (call.getCollation().getFieldCollations().isEmpty() ? "" : " ordered");

        /// <summary>An expression as a template over operator keys: a field or a reading <c>$</c>, a literal <c>lit</c>, a parameter <c>?</c>.</summary>
        public static string Template(RexNode node, IReadOnlySet<string> readers) => node switch
        {
            _ when readers.Contains(node.toString()) => "$",
            RexCall call => CosmosOperatorKey.Of(call.getOperator()) + "(" + string.Join(", ", call.getOperands().toArray().Cast<RexNode>().Select(o => Template(o, readers))) + ")",
            RexInputRef or RexLocalRef => "$",
            RexLiteral => "lit",
            RexDynamicParam => "?",
            RexFieldAccess access => Template(access.getReferenceExpr(), readers) + "." + access.getField().getName(),
            _ => node.getKind().name(),
        };

        public void Dispose() => _connection.Dispose();

        /// <summary>Writes field <c>i</c> as the derived table's column <c>"p"."name"</c>.</summary>
        sealed class Field : java.util.function.IntFunction
        {

            public object apply(int ordinal) => new SqlIdentifier(java.util.Arrays.asList("p", Name(ordinal)), SqlParserPos.ZERO);

        }

        /// <summary>Keeps each plan Calcite's conversion hook hands it.</summary>
        sealed class Converted(List<RelNode> plans) : java.util.function.Consumer
        {

            public void accept(object o)
            {
                if (o is RelNode rel)
                    plans.Add(rel);
            }

            public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        }

        /// <summary>Collects a node's top-level calls, descending into none.</summary>
        sealed class TopLevel : RexShuttle
        {

            public List<RexNode> Expressions { get; } = [];

            public override RexNode visitCall(RexCall call)
            {
                Expressions.Add(call);
                return call;
            }

            public override RexNode visitOver(RexOver over)
            {
                Expressions.Add(over);
                return over;
            }

        }

        /// <summary>Collects the fields an expression reads.</summary>
        sealed class Fields : RexShuttle
        {

            public HashSet<int> Read { get; } = [];

            public override RexNode visitInputRef(RexInputRef inputRef)
            {
                Read.Add(inputRef.getIndex());
                return inputRef;
            }

        }

        /// <summary>Puts in each reference to a projection's column what the column reads, as the function gives it.</summary>
        sealed class Substitute(Func<int, RexNode?> at) : RexShuttle
        {

            public override RexNode visitInputRef(RexInputRef inputRef) => at(inputRef.getIndex()) ?? inputRef;

        }

        /// <summary>Puts a field of the probe's row in place of each reading of it written over the scan; any other reference to the scan fails.</summary>
        sealed class Readings(IReadOnlyDictionary<string, int> ordinals, Action fail) : RexShuttle
        {

            public override RexNode visitCall(RexCall call) =>
                ordinals.TryGetValue(call.toString(), out var ordinal) ? new RexInputRef(ordinal, call.getType()) : base.visitCall(call);

            public override RexNode visitInputRef(RexInputRef inputRef)
            {
                if (ordinals.TryGetValue(inputRef.toString(), out var ordinal))
                    return new RexInputRef(ordinal, inputRef.getType());

                fail();
                return inputRef;
            }

        }

        /// <summary>An executor that is never asked: the probe's statements are explained, not run.</summary>
        sealed class NoExecutor : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default) =>
                throw new InvalidOperationException("The probe's statements are explained, not run.");

        }

    }

}
