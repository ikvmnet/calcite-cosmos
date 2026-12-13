using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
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

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The shape a connection delivers each operator's sample call as (<c>DESIGN.md</c>, <i>An operator is known by what it
    /// is</i>): the call written as SQL over the probe's row, read off a Cosmos table as a model's view reads a document,
    /// then converted and planned by a real connection, with each function library its operator comes from, Calcite's
    /// geography functions and the adapter's own; what conversion wrote is read off <c>Hook.CONVERTED</c>, and what planning
    /// chose off the nodes Volcano chose (<see cref="ChosenNodes"/>). The statement is explained, never run.
    /// </summary>
    /// <remarks>
    /// Each expression is written as a template over operator keys, a field <c>$</c>, a literal <c>lit</c> and a parameter
    /// <c>?</c>; a reading of the probe's row, which conversion writes beneath the call and planning may merge into it, is a
    /// field. The completeness probe and the crossing's <c>delivered</c> column read the same deliveries, computed once a
    /// process.
    /// </remarks>
    internal sealed class OperatorConnection : IDisposable
    {

        /// <summary>The deliveries of every operator the universe holds, by key, computed once a process.</summary>
        public static Lazy<IReadOnlyDictionary<string, OperatorDelivery>> Deliveries { get; } = new(DeliverAll, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>The probe's table in a connection's root.</summary>
        const string Table = "probe";

        readonly DbConnection _connection;
        readonly ChosenNodes _chosen = new();
        readonly List<RelNode> _converted = [];
        readonly HashSet<string> _readers;

        OperatorConnection(string? fun, CosmosReasoning reasoning)
        {
            var builder = new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
                Conformance = "LENIENT",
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

            // The readings of the probe's row as this connection converts the derived table alone: conversion merges a
            // projection into the one beneath, so a reading is told by its expression, wherever it stands.
            using (org.apache.calcite.runtime.Hook.CONVERTED.addThread(new Converted(_converted)))
            {
                using var command = _connection.CreateCommand();
                command.CommandText = $"EXPLAIN PLAN FOR SELECT * FROM {From}";
                command.ExecuteScalar();
            }

            _readers = [.. Walk(_converted[0]).OfType<Project>().SelectMany(p => p.getProjects().toArray().Cast<RexNode>()).Where(e => e is RexCall).Select(e => e.toString())];
        }

        /// <summary>
        /// Delivers each operator's sample: a scalar's smallest-arity call, an aggregate's first, ungrouped; a window
        /// function and an operator with no sample deliver nothing, which says why. One connection is opened for each
        /// function library an operator is found in, the standard operators' with none.
        /// </summary>
        static IReadOnlyDictionary<string, OperatorDelivery> DeliverAll()
        {
            var probe = new OperatorProbe();
            var reasoning = TestReasoning.Own();
            var libraries = Libraries();
            var connections = new Dictionary<string, OperatorConnection>(StringComparer.Ordinal);
            var deliveries = new Dictionary<string, OperatorDelivery>(StringComparer.Ordinal);
            try
            {
                foreach (var op in CosmosOperatorUniverse.All)
                {
                    var key = CosmosOperatorKey.Of(op);
                    var fun = libraries.TryGetValue(op, out var library) ? library : null;
                    OperatorConnection Connection() => connections.TryGetValue(fun ?? "", out var open) ? open : connections[fun ?? ""] = new OperatorConnection(fun, reasoning);
                    deliveries[key] = op switch
                    {
                        _ when op.requiresOver() => new OperatorDelivery("not written: a window function, which the probe places nowhere", "", ""),
                        SqlAggFunction aggregate => probe.AggregateSamples(aggregate) is [var call, ..]
                            ? Connection().Deliver(probe, Statement(probe, call))
                            : new OperatorDelivery("not written: no aggregate sample builds", "", ""),
                        _ => probe.Sample(op) is { } sample
                            ? Connection().Deliver(probe, Statement(probe, sample))
                            : new OperatorDelivery("not written: " + (probe.Unbuilt(op) ?? "no sample builds"), "", ""),
                    };
                }
            }
            finally
            {
                foreach (var connection in connections.Values)
                    connection.Dispose();
            }

            return deliveries;
        }

        /// <summary>The function library each operator Calcite's library tables hold is found in, the first in Calcite's order; none for a standard operator.</summary>
        static Dictionary<SqlOperator, string> Libraries()
        {
            var standard = SqlStdOperatorTable.instance().getOperatorList().toArray().Cast<SqlOperator>().ToHashSet(ReferenceEqualityComparer.Instance);
            var found = new Dictionary<SqlOperator, string>(ReferenceEqualityComparer.Instance);
            foreach (var library in org.apache.calcite.sql.fun.SqlLibrary.values())
            {
                if (library == org.apache.calcite.sql.fun.SqlLibrary.STANDARD || library.fun is null || library.fun == "all")
                    continue;

                org.apache.calcite.sql.SqlOperatorTable table;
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
        }

        /// <summary>The name of a field of the probe's row as the derived table names it.</summary>
        static string Name(int ordinal) => OperatorProbe.Row[ordinal].Path.Length == 0 ? "doc" : OperatorProbe.Row[ordinal].Path;

        /// <summary>How the derived table reads each field of the probe's row off the document, as a model's view reads it.</summary>
        static string Read(int ordinal)
        {
            var field = OperatorProbe.Row[ordinal];
            var type = field.Type.getName();
            return ordinal switch
            {
                OperatorProbe.Document => "c.\"DOC\"",
                OperatorProbe.Array => $"JSON_QUERY(c.\"DOC\", '$.{field.Path}' RETURNING VARCHAR ARRAY)",
                OperatorProbe.Geometry => $"CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c.\"DOC\", '$.{field.Path}'))",
                _ when field.Type == org.apache.calcite.sql.type.SqlTypeName.VARCHAR => $"JSON_VALUE(c.\"DOC\", '$.{field.Path}')",
                _ => $"JSON_VALUE(c.\"DOC\", '$.{field.Path}' RETURNING {type})",
            };
        }

        /// <summary>The derived table reading the probe's row, every field in its ordinal's place.</summary>
        static string From { get; } = "(SELECT " + string.Join(", ", Enumerable.Range(0, OperatorProbe.Row.Count).Select(i => $"{Read(i)} AS \"{Name(i)}\"")) + $" FROM \"{Table}\" AS c) AS \"p\"";

        /// <summary>A context that writes a field of the probe's row as the derived table's column.</summary>
        static SqlImplementor.SimpleContext Context { get; } = new(CalciteSqlDialect.DEFAULT, new Field());

        /// <summary>A scalar call as a statement: the condition of a filter where it answers a boolean, the projected value otherwise; or why it cannot be written.</summary>
        static string Statement(OperatorProbe probe, RexNode call)
        {
            try
            {
                var text = Context.toSql(null, call).toSqlString(CalciteSqlDialect.DEFAULT).getSql();
                return call.getType().getSqlTypeName() == org.apache.calcite.sql.type.SqlTypeName.BOOLEAN
                    ? $"SELECT 1 FROM {From} WHERE {text}"
                    : $"SELECT {text} AS \"v\" FROM {From}";
            }
            catch (Exception e)
            {
                return "no SQL: " + OperatorCompleteness.Line(Message(e));
            }
        }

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

        /// <summary>An aggregate call as an ungrouped statement over the probe's row; or why it cannot be written.</summary>
        static string Statement(OperatorProbe probe, AggregateCall call)
        {
            try
            {
                return $"SELECT {Context.toSql(call).toSqlString(CalciteSqlDialect.DEFAULT).getSql()} AS \"v\" FROM {From}";
            }
            catch (Exception e)
            {
                return "no SQL: " + OperatorCompleteness.Line(Message(e));
            }
        }

        /// <summary>Converts and plans a statement through the connection, explaining it, and reads what each wrote.</summary>
        OperatorDelivery Deliver(OperatorProbe probe, string sql)
        {
            if (sql.StartsWith("no SQL: ", StringComparison.Ordinal))
                return new OperatorDelivery(sql, "", "");

            _converted.Clear();
            _chosen.Clear();
            string? failure = null;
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

            if (_converted.Count == 0)
                return new OperatorDelivery(sql, "fails to convert: " + failure, "");

            var converted = Shapes(Walk(_converted[0]), _readers);
            var planned = _chosen.Nodes.Count > 0 ? Shapes(_chosen.Nodes, _readers) : "fails to plan: " + failure;
            return new OperatorDelivery(sql, converted, planned);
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
        /// The templates of the calls the nodes hold at the top of their expressions, but the readings, each once, ordered;
        /// where they hold none, that they hold no call, as a call conversion folds into a field or a literal leaves.
        /// </summary>
        static string Shapes(IEnumerable<RelNode> nodes, HashSet<string> readers)
        {
            var shapes = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                var top = new TopLevel();
                node.accept(top);
                foreach (var expression in top.Expressions.Where(e => readers.Contains(e.toString()) == false))
                    shapes.Add(Template(expression, readers));
                if (node is Aggregate aggregate)
                    foreach (var call in aggregate.getAggCallList().toArray().Cast<AggregateCall>())
                        shapes.Add(CosmosOperatorKey.Of(call.getAggregation()) + "(" + string.Join(", ", Enumerable.Repeat("$", call.getArgList().size())) + ")"
                            + (call.isDistinct() ? " distinct" : "") + (call.filterArg >= 0 ? " filtered" : ""));
            }

            return shapes.Count > 0 ? string.Join("; ", shapes) : NoCall;
        }

        /// <summary>What a statement's expressions are where they hold no call but a reading's.</summary>
        const string NoCall = "no call";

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

        /// <summary>An executor that is never asked: the probe's statements are explained, not run.</summary>
        sealed class NoExecutor : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default) =>
                throw new InvalidOperationException("The probe's statements are explained, not run.");

        }

    }

}
