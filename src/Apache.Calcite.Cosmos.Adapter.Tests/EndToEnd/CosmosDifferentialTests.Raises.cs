using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    public partial class CosmosDifferentialTests
    {

        // ── What Calcite fails on fails pushed too ──────────────────────────────────────────────────────────────────────

        /// <summary><c>kind</c> is never <c>C</c> or <c>Z</c>, <c>body</c> is any string, and <c>n</c> is 1 or 2.</summary>
        const string RaisesSchema = """{ "type": "object", "required": ["kind", "body", "n"], "properties": { "kind": { "enum": ["A", "B"] }, "body": { "type": "string" }, "n": { "enum": [1, 2] } } }""";

        static readonly CosmosContainerMetadata RaisesListed = new CosmosContainerMetadata("raises_listed", ["/category"])
            .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(RaisesSchema)!));

        /// <summary>One <c>body</c> that is no number, which a cast to <c>INTEGER</c> fails on, beside two that are.</summary>
        static readonly string[] RaisesDocuments =
        [
            """{ "id": "r1", "category": "a", "kind": "A", "body": "abc", "n": 1 }""",
            """{ "id": "r2", "category": "a", "kind": "B", "body": "1", "n": 2 }""",
            """{ "id": "r3", "category": "b", "kind": "A", "body": "1", "n": 2 }""",
        ];

        static readonly Lazy<Task<IReadOnlyList<(CosmosContainerMetadata Metadata, Container Container)>>> RaisesContainers = new(() => SeededOnce(async (database, token) =>
        [
            (RaisesListed, await Seed(database, RaisesListed.Name, RaisesDocuments, token)),
        ]));

        /// <summary>
        /// Each statement casts the text <c>body</c> to <c>INTEGER</c> where Calcite evaluates it on every document, so
        /// Calcite fails on <c>"abc"</c>, and beside it something the declaration contradicts: a projected <c>CASE</c>'s
        /// conditions compared with the cast above (the plan holds the <c>CASE</c> as written, and only the text sent
        /// answers them), a filter over the filter that casts, a window ordered or summed by the cast under a contradicted
        /// filter, a projected deletion beside a never-read arm, a stack over a lateral that casts beneath it, and a filter on
        /// a <c>DISTINCT</c>'s keys over the cast; and a null test Calcite's types say is never true, over a cast of the
        /// <c>id</c> or a division by zero, which Calcite still evaluates. Each fails pushed too, never answering no rows,
        /// and the controls, where nothing raises or where Calcite's simplifier reads a stack of filters over the cast as
        /// <c>FALSE</c> before evaluating any of it, a stack on a grouping's keys among them, answer as Calcite does. A
        /// Calcite error refines to anything in <see cref="Refines"/>, so this asks the failure itself. Its container is its
        /// own, outside the corpus.
        /// </summary>
        [Fact]
        public async Task WhatCalciteFailsOnFailsPushedToo()
        {
            if (_client is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            var containers = await RaisesContainers.Value;
            const string Kind = "JSON_VALUE(c.\"DOC\", '$.kind')";
            const string Body = "CAST(JSON_VALUE(c.\"DOC\", '$.body') AS INTEGER)";
            const string N = "CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER)";
            var never = $"CASE WHEN {Kind} = 'C' THEN {N} = 1 ELSE FALSE END";
            var arms = $"SELECT c.\"id\", CASE WHEN {Kind} = 'C' THEN 1 WHEN {Kind} = 'Z' THEN 2 END AS v, {Body} AS w FROM raises_listed AS c";
            var lateral = $"SELECT c.\"id\", l.k2 FROM raises_listed AS c CROSS JOIN LATERAL (SELECT {Kind} AS k2 FROM (VALUES (1)) AS v(x0)) AS l WHERE {Body} = 1";
            var distinct = $"SELECT DISTINCT c.\"id\", {Kind} AS k FROM raises_listed AS c WHERE {Body} = 1";

            var failing = new[]
            {
                $"SELECT x.\"id\" FROM ({arms}) AS x WHERE x.w = x.v",
                $"SELECT COUNT(*) AS n FROM ({arms}) AS x WHERE x.w = x.v",
                $"SELECT x.\"id\" FROM (SELECT c.\"id\", CASE WHEN {Kind} = 'C' THEN 1 WHEN {Kind} = 'Z' THEN 2 ELSE NULL END AS v, {Body} AS w FROM raises_listed AS c) AS x WHERE x.w > x.v",
                $"SELECT x.\"id\" FROM (SELECT c.\"id\", CASE WHEN {Kind} = 'C' THEN 1 END AS v, {Body} AS w FROM raises_listed AS c) AS x WHERE x.v IS NULL AND x.w = 1",
                $"SELECT x.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM raises_listed AS c WHERE {Body} = 1) AS x WHERE JSON_VALUE(x.\"DOC\", '$.kind') = 'C'",
                $"SELECT COUNT(*) AS n FROM (SELECT c.\"id\", c.\"DOC\" FROM raises_listed AS c WHERE {Body} = 1) AS x WHERE JSON_VALUE(x.\"DOC\", '$.kind') = 'C'",
                $"SELECT x.\"id\", x.r FROM (SELECT c.\"id\", {Kind} AS k, ROW_NUMBER() OVER (ORDER BY {Body}) AS r FROM raises_listed AS c) AS x WHERE x.k = 'C'",
                $"SELECT x.\"id\", x.s FROM (SELECT c.\"id\", {Kind} AS k, SUM({Body}) OVER () AS s FROM raises_listed AS c) AS x WHERE x.k = 'C'",
                $"SELECT c.\"id\", CASE WHEN NOT ({Body} = 1 AND {Kind} = 'C') AND {never} THEN 1 ELSE 0 END AS v FROM raises_listed AS c",
                $"SELECT z.\"id\" FROM (SELECT y.\"id\", y.k2 FROM (SELECT x.\"id\", x.k2 FROM ({lateral}) AS x WHERE x.k2 IN ('A', 'B')) AS y WHERE y.k2 = 'C') AS z",
                $"SELECT COUNT(*) AS n FROM (SELECT x.\"id\", x.k2 FROM ({lateral}) AS x WHERE x.k2 = 'A') AS y WHERE y.k2 = 'B'",
                $"SELECT x.\"id\" FROM ({distinct}) AS x WHERE x.k = 'C'",
                "SELECT c.\"id\" FROM raises_listed AS c WHERE CAST(c.\"id\" AS INTEGER) IS NULL",
                "SELECT c.\"id\" FROM raises_listed AS c WHERE (c.\"_ts\" / 0 > 1) IS NULL",
            };

            var answering = new[]
            {
                $"SELECT c.\"id\", CASE WHEN {Kind} = 'C' THEN 2 ELSE 1 END AS v FROM raises_listed AS c",
                $"SELECT x.\"id\" FROM (SELECT c.\"id\", CASE WHEN {Kind} = 'C' THEN 1 WHEN {Kind} = 'Z' THEN 2 END AS v, {N} AS w FROM raises_listed AS c) AS x WHERE x.w = x.v",
                $"SELECT x.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM raises_listed AS c WHERE JSON_VALUE(c.\"DOC\", '$.body') = '1') AS x WHERE JSON_VALUE(x.\"DOC\", '$.kind') = 'C'",
                $"SELECT c.\"id\", CASE WHEN {Kind} = 'A' AND {never} THEN 1 ELSE 0 END AS v FROM raises_listed AS c",
                $"SELECT y.\"id\" FROM (SELECT x.\"id\", x.\"DOC\" FROM (SELECT c.\"id\", c.\"DOC\" FROM raises_listed AS c WHERE {Body} = 1) AS x WHERE JSON_VALUE(x.\"DOC\", '$.kind') IN ('A', 'B')) AS y WHERE JSON_VALUE(y.\"DOC\", '$.kind') = 'C'",
                $"SELECT COUNT(*) AS n FROM (SELECT x.\"id\", x.\"DOC\" FROM (SELECT c.\"id\", c.\"DOC\" FROM raises_listed AS c WHERE {Body} = 1) AS x WHERE JSON_VALUE(x.\"DOC\", '$.kind') IN ('A', 'B')) AS y WHERE JSON_VALUE(y.\"DOC\", '$.kind') = 'C'",
                $"SELECT y.\"id\" FROM (SELECT x.\"id\", x.k FROM ({distinct}) AS x WHERE x.k IN ('A', 'B')) AS y WHERE y.k = 'C'",
                $"SELECT y.k FROM (SELECT x.k, x.n FROM (SELECT {Kind} AS k, COUNT(*) AS n FROM raises_listed AS c WHERE {Body} = 1 GROUP BY {Kind}) AS x WHERE x.k IN ('A', 'B')) AS y WHERE y.k = 'C'",
            };

            var wrong = new List<string>();
            foreach (var sql in failing)
            {
                var oracle = await Attempt(sql, pushdown: false, containers: containers);
                var sent = new List<string>();
                var pushed = await Attempt(sql, pushdown: true, sent, containers: containers);
                if (oracle.Raised is null)
                    wrong.Add($"{sql}\n  Calcite answered [{string.Join("; ", oracle.Rows!)}], so this asks nothing");
                else if (pushed.Raised is null)
                    wrong.Add($"{sql}\n  pushed: [{string.Join("; ", pushed.Rows!)}] where Calcite fails: {oracle.Raised.Message.Split('\n')[0]}\n  sent: {string.Join(" || ", sent)}");
            }

            foreach (var sql in answering)
            {
                var oracle = await Attempt(sql, pushdown: false, containers: containers);
                if (oracle.Raised is Exception e)
                {
                    wrong.Add($"{sql}\n  Calcite failed, so this compares nothing: {e.Message.Split('\n')[0]}");
                    continue;
                }

                var sent = new List<string>();
                if (Refines(sql, false, oracle, await Attempt(sql, pushdown: true, sent, containers: containers)) is string failure)
                    wrong.Add($"{failure}\n  sent: {string.Join(" || ", sent)}");
            }

            wrong.Should().BeEmpty();
        }

        /// <summary>
        /// A parameter the text sent leaves out, in a conjunct its siblings imply, an aggregate above it or not, or in a
        /// condition of a projected <c>CASE</c>, the first, a later one, one of a <c>CASE</c> in an arm or one whose own
        /// <c>CASE</c> reads it in an arm, bound to a value Calcite cannot convert to its type fails pushed too, by name and
        /// before anything is sent, where Calcite fails reading it over a row. Bound to a value it can convert, or taken by
        /// Calcite's own simplifier out of what its plan evaluates, beside the same test and beneath a filter above, the
        /// statement answers as Calcite's does, and so does one whose interval's null test Calcite's code answers without
        /// reading the parameter, and one bound to a null of a <c>ROW</c>. A Calcite error refines to anything in
        /// <see cref="Refines"/>, so this asks the failure itself.
        /// </summary>
        [Fact]
        public async Task AParameterTheTextLeavesOutFailsAsCalciteFailsReadingIt()
        {
            if (_container is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            const string Cast = "(CAST(JSON_VALUE(c.\"DOC\", '$.k') AS INTEGER) = ? OR " + T + " IS NOT NULL) AND " + T + " = 'apple'";
            const string Flag = "(JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN) = ? OR " + T + " IS NOT NULL) AND " + T + " = 'apple'";
            const string Arm = "CAST(JSON_VALUE(c.\"DOC\", '$.k') AS INTEGER) = CAST(? AS INTEGER)";
            const string Later = "SELECT c.\"id\", CASE WHEN " + T + " = 'Zebra' THEN 1 WHEN " + Cast + " THEN 2 ELSE 0 END FROM ordering AS c";
            const string Nested = "SELECT c.\"id\", CASE WHEN " + T + " = 'apple' THEN CASE WHEN (" + Arm + " OR " + T + " IS NOT NULL) AND " + T + " = 'apple' THEN 2 ELSE 1 END ELSE 0 END FROM ordering AS c";
            const string Within = "SELECT c.\"id\", CASE WHEN (CASE WHEN JSON_VALUE(c.\"DOC\", '$.s') = 'a' THEN " + Arm + " ELSE TRUE END OR " + T + " IS NOT NULL) AND " + T + " = 'apple' THEN 1 ELSE 0 END FROM ordering AS c";
            var (unspelled, nan) = ((object)"abc", (object)java.lang.Double.valueOf(double.NaN));
            var failing = new (string Sql, object? Value)[]
            {
                (O(Cast), unspelled),
                (O(Cast), nan),
                (O(Flag), unspelled),
                (O(Flag), nan),
                ("SELECT COUNT(*) FROM ordering AS c WHERE " + Cast, unspelled),
                ("SELECT c.\"id\", CASE WHEN " + Cast + " THEN 1 ELSE 0 END FROM ordering AS c", unspelled),
                ("SELECT c.\"id\", CASE WHEN " + Flag + " THEN 1 ELSE 0 END FROM ordering AS c", nan),
                (Later, unspelled),
                (Later, nan),
                ("SELECT SUM(CASE WHEN " + T + " = 'Zebra' THEN 1 WHEN " + Flag + " THEN 2 ELSE 0 END) FROM ordering AS c", unspelled),
                (Nested, unspelled),
                (Within, unspelled),
            };

            var answering = new (string Sql, object? Value)[]
            {
                (O(Cast), java.lang.Integer.valueOf(-1)),
                (O(Cast), null),
                (O(Flag), java.lang.Boolean.TRUE),
                ("SELECT c.\"id\", CASE WHEN " + Cast + " THEN 1 ELSE 0 END FROM ordering AS c", java.lang.Integer.valueOf(1)),
                (Later, java.lang.Integer.valueOf(1)),
                (Later, null),
                (Nested, java.lang.Integer.valueOf(1)),
                (Within, null),
                (Case("CAST(? AS INTERVAL DAY) IS NULL"), null),
                (Case("CAST(? AS INTERVAL DAY) IS NOT NULL"), unspelled),
                (Case("CAST(? AS INTERVAL YEAR) IS NULL"), java.lang.Long.valueOf(1L)),
                (Case("CAST(? AS ROW(a INTEGER)) IS NULL"), null),
                ("SELECT c.\"id\" FROM kinds AS c WHERE (CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER) = ? OR JSON_VALUE(c.\"DOC\", '$.kind') = 'a') AND JSON_VALUE(c.\"DOC\", '$.kind') = 'a'", unspelled),
                ("SELECT c.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM ordering AS c WHERE " + Cast + ") AS c WHERE " + T + " IS NOT NULL", unspelled),
            };

            static string Case(string test) => "SELECT c.\"id\", CASE WHEN (" + test + " OR " + T + " IS NOT NULL) AND " + T + " = 'apple' THEN 1 ELSE 0 END FROM ordering AS c";

            var wrong = new List<string>();
            foreach (var (sql, value) in failing)
            {
                var oracle = await Attempt(sql, pushdown: false, parameters: [value]);
                var sent = new List<string>();
                var pushed = await Attempt(sql, pushdown: true, sent, [value]);
                if (oracle.Raised is null)
                    wrong.Add($"{sql}\n  with: {value}\n  Calcite answered [{string.Join("; ", oracle.Rows!)}], so this asks nothing");
                else if (pushed.Raised?.Message.StartsWith("Parameter ?0 cannot be converted to its type, ", StringComparison.Ordinal) != true || sent.Count > 0)
                    wrong.Add($"{sql}\n  with: {value}\n  pushed: {pushed.Raised?.Message ?? "[" + string.Join("; ", pushed.Rows!) + "]"} where Calcite fails: {oracle.Raised.Message.Split('\n')[0]}\n  sent: {string.Join(" || ", sent)}");
            }

            foreach (var (sql, value) in answering)
                if (await Compare(sql, false, [value]) is string failure)
                    wrong.Add($"{failure}\n  with: {value ?? "null"}");

            wrong.Should().BeEmpty();
        }

        /// <summary>
        /// A <c>SUM</c> with no grouping over no document is <c>NULL</c>, and the service's 0: pushed as Calcite's reduction
        /// of it, a <c>$SUM0</c> beside a <c>COUNT(*)</c> and the <c>CASE</c> above, it answers <c>NULL</c> as Calcite does,
        /// over a <c>WHERE</c> the declaration rules out, which is sent, and over one that matches nothing, and an
        /// <c>AVG</c> reduced to it, a sum plus one, a <c>COALESCE</c> and a <c>HAVING</c> over it read that <c>NULL</c>.
        /// Over documents, and per group, it answers the sum.
        /// </summary>
        [Fact]
        public async Task ASumOverNoDocumentIsNull()
        {
            if (_client is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            var containers = await RaisesContainers.Value;
            const string Kind = "JSON_VALUE(c.\"DOC\", '$.kind')";

            var wrong = new List<string>();
            foreach (var where in new[] { $"{Kind} = 'C'", "c.\"id\" = 'zz'", $"{Kind} = 'A'" })
            {
                foreach (var sql in new[]
                {
                    $"SELECT SUM(c.\"_ts\") AS s FROM raises_listed AS c WHERE {where}",
                    $"SELECT COUNT(*) AS n, SUM(c.\"_ts\") AS s FROM raises_listed AS c WHERE {where}",
                    $"SELECT AVG(c.\"_ts\") AS a FROM raises_listed AS c WHERE {where}",
                    $"SELECT SUM(c.\"_ts\") + 1 AS s FROM raises_listed AS c WHERE {where}",
                    $"SELECT COALESCE(SUM(c.\"_ts\"), -1) AS s FROM raises_listed AS c WHERE {where}",
                    $"SELECT SUM(c.\"_ts\") AS s FROM raises_listed AS c WHERE {where} HAVING SUM(c.\"_ts\") IS NULL",
                    $"SELECT {Kind} AS k, SUM(c.\"_ts\") AS s FROM raises_listed AS c WHERE {where} GROUP BY {Kind}",
                })
                {
                    var oracle = await Attempt(sql, pushdown: false, containers: containers);
                    if (oracle.Raised is Exception e)
                    {
                        wrong.Add($"{sql}\n  Calcite failed, so this compares nothing: {e.Message.Split('\n')[0]}");
                        continue;
                    }

                    var sent = new List<string>();
                    if (Refines(sql, false, oracle, await Attempt(sql, pushdown: true, sent, containers: containers)) is string failure)
                        wrong.Add($"{failure}\n  sent: {string.Join(" || ", sent)}");
                }
            }

            wrong.Should().BeEmpty();
        }

    }

}
