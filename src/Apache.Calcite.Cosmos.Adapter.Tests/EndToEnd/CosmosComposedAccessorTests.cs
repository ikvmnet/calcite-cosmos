using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// A <c>JSON_VALUE</c> that adds no step to what it reads through answers as Calcite's own plan answers over the same
    /// documents: over a plain <c>JSON_QUERY</c> it is null whatever is stored, the query being null over a scalar and the
    /// value null over an object or an array, and over <c>id</c> or an element Calcite parses the text. So does a cast to
    /// text of a <c>JSON_QUERY</c> in a <c>VARIANT</c> box, which holds the query's text.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The path reader composed the accessor through its base, so <c>JSON_VALUE(JSON_QUERY(DOC, '$.p'), '$')</c> read as
    /// <c>c.p</c>. With <c>p</c> required as <c>"abc"</c> or <c>"x"</c>, <c>= 'abc'</c> returned the documents holding
    /// <c>"abc"</c> where Calcite returns none and <c>IS NULL</c> none where Calcite returns all; selected it read the
    /// member where Calcite's column is null, grouped it made a group of each value where Calcite makes one, and on the
    /// emulator <c>DELETE … WHERE … IS NOT NULL</c> removed every document, all of which Calcite's plan keeps. Through a
    /// view's or a lateral's column holding the query, over <c>id</c> and over an element <c>UNNEST</c> yields it was the
    /// same. The comparison writer read such a query as <c>c.p</c> too, beneath a box cast to text: <c>= 'abc'</c> and
    /// <c>IN</c> returned the document storing <c>"abc"</c>, over which the query is null, and a <c>DELETE</c> removed it.
    /// </para>
    /// <para>
    /// Beneath a step the composition is Calcite's, the composed path being absent at the service wherever the member is
    /// no object or array, and it is still sent (<see cref="AStepBeneathTheQueryIsStillSent"/>). Over <c>id</c> or an
    /// element it is not, neither being a document: with a step too Calcite parses the text, where the service has the
    /// string, so <c>JSON_VALUE(c."id", '$.a')</c> over the id <c>{"a":"x"}</c> is <c>'x'</c>. Calcite's answer is its own
    /// plan over a table of the same documents, which no rule of the adapter reads. Offline each request is answered over
    /// the documents as the service answers it on the target (<see cref="DocumentRequests"/>); on an account the service
    /// answers, and every read that model does not answer is asked too, with a <c>DELETE</c> and an <c>UPDATE</c>.
    /// </para>
    /// </remarks>
    public class CosmosComposedAccessorTests : IClassFixture<CosmosComposedAccessorTests.Fixture>
    {

        /// <summary>
        /// The class's one-time setup and teardown.
        /// </summary>
        public sealed class Fixture : IAsyncLifetime
        {

            public async ValueTask InitializeAsync() => await ClassInitialize();

            public ValueTask DisposeAsync() { ClassCleanup(); return default; }

        }

        /// <summary>A <c>k</c> of <c>"x"</c> or <c>"y"</c> and a <c>p</c> as given, both required, and the rest as given.</summary>
        static string Declaring(string p, string rest = "", string required = "") =>
            $$"""{ "type": "object", "required": ["k", "p"{{required}}], "properties": { "k": { "enum": ["x", "y"] }, "p": {{p}}{{rest}} } }""";

        /// <summary>The two texts <c>p</c> and the members beside it hold.</summary>
        static readonly string[] Texts = ["abc", "x"];

        /// <summary>Documents of the given members, each given an id <c>d0</c>, <c>d1</c> and on in order.</summary>
        static string[] Numbered(IEnumerable<string> members) => members.Select((m, i) => $$"""{"id":"d{{i}}",{{m}}}""").ToArray();

        /// <summary>
        /// Each case: its schema, or none, and its documents, each under a <c>k</c>. A case's name is its container's too.
        /// </summary>
        /// <remarks>
        /// <c>nested</c> holds <c>p</c> required as <c>"abc"</c> or <c>"x"</c> beside an object <c>o</c> holding the same and a
        /// text <c>s</c> holding JSON, in every combination; <c>enumerated</c> holds <c>p</c> so declared alone; <c>classes</c>
        /// holds a <c>p</c> of every class, absent, null, a text, a number, a boolean, objects and arrays, and declares
        /// nothing; <c>declared</c> holds a <c>p</c> declared a required string; <c>columns</c> holds ids that parse as JSON and
        /// ids that do not, and texts in <c>tags</c>; <c>stepped</c> holds ids and texts in <c>tags</c> that parse as an
        /// object, an array or neither, for a step beneath <c>id</c> or an element; <c>unique</c> holds a <c>p</c> so declared
        /// and unique (<see cref="UniqueKeys"/>).
        /// </remarks>
        static readonly IReadOnlyDictionary<string, (string? Schema, string[] Documents)> Cases = new Dictionary<string, (string?, string[])>
        {
            ["nested"] = (Declaring("""{ "enum": ["abc", "x"] }""",
                """, "o": { "type": "object", "properties": { "p": { "enum": ["abc", "x"] } }, "required": ["p"] }, "s": { "enum": ["{\"p\":\"abc\"}", "{\"p\":\"x\"}"] }""",
                """, "o", "s" """),
                Numbered(new[] { "x", "y" }.SelectMany(k => Texts.SelectMany(p => Texts.SelectMany(o => Texts.Select(s => $$"""
                    "k":"{{k}}","p":"{{p}}","o":{"p":"{{o}}"},"s":"{\"p\":\"{{s}}\"}"
                    """)))))),
            ["enumerated"] = (Declaring("""{ "enum": ["abc", "x"] }"""), Numbered(new[] { "x", "y" }.SelectMany(k => Texts.Select(p => $"\"k\":\"{k}\",\"p\":\"{p}\"")))),
            ["classes"] = (null, Numbered(
            [
                "\"k\":\"x\"", "\"k\":\"x\",\"p\":null", "\"k\":\"x\",\"p\":\"abc\"", "\"k\":\"x\",\"p\":5", "\"k\":\"x\",\"p\":true",
                "\"k\":\"y\",\"p\":{\"q\":\"abc\"}", "\"k\":\"y\",\"p\":[\"abc\"]", "\"k\":\"y\",\"p\":{\"q\":{\"r\":1}}", "\"k\":\"y\",\"p\":\"x\"",
                "\"k\":\"y\",\"p\":[{\"q\":\"abc\"}]",
            ])),
            ["declared"] = (Declaring("""{ "type": "string" }"""), Numbered(new[] { "x", "y" }.SelectMany(k => Texts.Select(p => $"\"k\":\"{k}\",\"p\":\"{p}\"")))),
            ["columns"] = (null,
            [
                """{"id":"0","k":"x","p":"abc","tags":["a","b"]}""",
                """{"id":"abc","k":"x","p":5,"tags":["abc"]}""",
                """{"id":"true","k":"y","p":{"q":"abc"},"tags":["a"]}""",
                """{"id":"x1","k":"y","p":["abc"],"tags":[]}""",
                """{"id":"n1","k":"y","p":null,"tags":["1"]}""",
                """{"id":"a1","k":"x","p":true,"tags":["true"]}""",
            ]),
            ["stepped"] = (null,
            [
                """{"id":"{\"a\":\"x\"}","k":"x","tags":["{\"a\":\"x\"}"]}""",
                """{"id":"[\"x\"]","k":"x","tags":["[\"x\"]"]}""",
                """{"id":"plain","k":"y","tags":["plain"]}""",
                """{"id":"0","k":"y","tags":["0"]}""",
            ]),
            ["unique"] = (Declaring("""{ "type": "string" }"""), Numbered(["\"k\":\"x\",\"p\":\"abc\"", "\"k\":\"x\",\"p\":\"x\"", "\"k\":\"y\",\"p\":\"y\""])),
        };

        /// <summary>The unique key of each case's container that has one.</summary>
        static readonly IReadOnlyDictionary<string, string> UniqueKeys = new Dictionary<string, string> { ["unique"] = "/p" };

        /// <summary>The accessor with no step over a plain <c>JSON_QUERY</c> of <c>p</c>.</summary>
        const string Root = "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$')";

        /// <summary>The same over alias <c>b</c>'s document.</summary>
        const string RootOfB = "JSON_VALUE(JSON_QUERY({D:b}, '$.p'), '$')";

        /// <summary>The accessor with no step over a plain <c>JSON_QUERY</c> of the partition key <c>k</c>.</summary>
        const string KeyRoot = "JSON_VALUE(JSON_QUERY({D}, '$.k'), '$')";

        /// <summary>A plain <c>JSON_QUERY</c> of <c>p</c> in a <c>VARIANT</c> box, cast to text.</summary>
        const string Boxed = "CAST(CAST(JSON_QUERY({D}, '$.p') AS VARIANT) AS VARCHAR)";

        /// <summary>A view whose column <c>q</c> holds a plain <c>JSON_QUERY</c> of <c>p</c>.</summary>
        const string View = "SELECT t.\"id\" FROM (SELECT {id} AS \"id\", JSON_QUERY({D}, '$.p') AS q FROM {T} AS c) AS t WHERE ";

        /// <summary>A view whose columns hold the document and <c>id</c>.</summary>
        const string Columns = "SELECT t.\"id\" FROM (SELECT {id} AS \"id\", {D} AS d2, {id} AS i2 FROM {T} AS c) AS t WHERE ";

        /// <summary>A lateral whose columns hold a plain <c>JSON_QUERY</c> of <c>p</c> and <c>id</c>.</summary>
        const string Lateral = "SELECT {id} FROM {T} AS c CROSS JOIN LATERAL (SELECT JSON_QUERY({D}, '$.p') AS q, {id} AS i2 FROM (VALUES (1)) AS v(x0)) AS l WHERE ";

        /// <summary>The elements of <c>tags</c>, each a text.</summary>
        const string Elements = "SELECT {id}, u.t FROM {T} AS c, UNNEST(JSON_QUERY({D}, '$.tags' RETURNING VARCHAR ARRAY)) AS u(t) WHERE ";

        /// <summary>Rows where a condition holds.</summary>
        const string Rows = "SELECT {id} FROM {T} AS c WHERE ";

        /// <summary>
        /// Each statement, <c>{T}</c> its table, <c>{D}</c> the document, <c>{id}</c> the document's id, <c>{D:b}</c> and
        /// <c>{id:b}</c> those of alias <c>b</c>, and <c>{k}</c> its key: rows, a count, a group, an order, a join, a
        /// <c>DELETE</c> or an <c>UPDATE</c>.
        /// </summary>
        /// <remarks>
        /// The labels are the measurements': <c>Q</c> over <c>nested</c>, its <c>Q1</c> and <c>Q2</c> being <c>S1</c> and
        /// <c>S2</c>; <c>S</c>, <c>W</c> and <c>D1</c> to <c>D3</c> over <c>classes</c> and <c>declared</c>, the six over
        /// <c>enumerated</c> being <c>S1</c>, <c>S2</c>, <c>S21</c>, <c>D1</c>, <c>D2</c> and <c>Q3</c>; <c>K</c> over
        /// <c>declared</c>, <c>J</c> over <c>unique</c>, <c>I5</c> to <c>I8</c>, <c>U3</c> and <c>D6</c> over <c>stepped</c>,
        /// <c>B</c> over <c>classes</c>, <c>enumerated</c> and <c>declared</c>, and the rest over <c>columns</c>. Left out:
        /// those over which Calcite fails on every document, a cast of a text beside a pin.
        /// </remarks>
        static readonly IReadOnlyDictionary<string, string> Statements = new Dictionary<string, string>
        {
            ["Q3"] = Rows + $"CAST({Root} AS INTEGER) = 1 AND {{k}} = 'z'",
            ["Q4"] = Rows + $"CAST({Root} AS INTEGER) = 1",
            ["Q5"] = Rows + $"NOT (CAST({Root} AS INTEGER) = 1) AND {{k}} = 'z'",
            ["Q6"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.o'), '$.p') = 'abc'",
            ["Q8"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p' WITH WRAPPER), '$[0]') = 'abc'",
            ["Q10"] = Rows + "JSON_VALUE(JSON_VALUE({D}, '$.s'), '$.p') = 'abc'",
            ["S1"] = Rows + $"{Root} = 'abc'",
            ["S2"] = Rows + $"{Root} IS NULL",
            ["S3"] = Rows + $"{Root} IS NOT NULL",
            ["S4"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$' RETURNING INTEGER) = 5",
            ["S5"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$.q') = 'abc'",
            ["S6"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$.q') IS NULL",
            ["S7"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$[0]') = 'abc'",
            ["S8"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$[0]') IS NULL",
            ["S9"] = Rows + "JSON_QUERY(JSON_QUERY({D}, '$.p'), '$') IS NULL",
            ["S10"] = Rows + "JSON_QUERY(JSON_QUERY({D}, '$.p'), '$.q') IS NOT NULL",
            ["S11"] = View + "JSON_VALUE(t.q, '$') = 'abc'",
            ["S12"] = View + "JSON_VALUE(t.q, '$') IS NULL",
            ["S13"] = View + "JSON_VALUE(t.q, '$.q') = 'abc'",
            ["S14"] = $"SELECT {{id}}, {Root} AS v FROM {{T}} AS c",
            ["S15"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$'), '$') IS NULL",
            ["S16"] = Rows + $"{Root} = 'abc' OR {{k}} = 'z'",
            ["S17"] = Rows + $"COALESCE({Root}, 'none') = 'abc'",
            ["S18"] = Rows + $"CASE WHEN {Root} = 'abc' THEN 1 ELSE 0 END = 1",
            ["S19"] = Rows + $"NOT ({Root} = 'abc')",
            ["S20"] = Rows + $"{Root} IN ('abc', 'x')",
            ["S21"] = $"SELECT COUNT(*) FROM {{T}} AS c WHERE {Root} IS NOT NULL",
            ["S22"] = $"SELECT {Root} AS v, COUNT(*) AS n FROM {{T}} AS c GROUP BY {Root}",
            ["S23"] = Rows + $"{Root} = 'abc' AND {{k}} = 'x'",
            ["S25"] = Rows + $"CHAR_LENGTH({Root}) = 3",
            ["D1"] = $"DELETE FROM {{T}} AS c WHERE {Root} = 'abc'",
            ["D2"] = $"DELETE FROM {{T}} AS c WHERE {Root} IS NOT NULL",
            ["D3"] = "DELETE FROM {T} AS c WHERE JSON_VALUE(JSON_QUERY({D}, '$.p'), '$.q') = 'abc'",
            ["I1"] = Rows + "JSON_VALUE({id}, '$') = 'abc'",
            ["I2"] = Rows + "JSON_VALUE({id}, '$') IS NULL",
            ["I3"] = Rows + "JSON_VALUE({id}, '$') = '0'",
            ["I4"] = "SELECT {id}, JSON_VALUE({id}, '$') AS v FROM {T} AS c",
            ["I5"] = Rows + "JSON_VALUE({id}, '$.a') = 'x'",
            ["I6"] = Rows + "JSON_VALUE({id}, '$.a') IS NULL",
            ["I7"] = Rows + "JSON_VALUE({id}, '$[0]') = 'x'",
            ["I8"] = Rows + "JSON_QUERY({id}, '$') IS NULL",
            ["L1"] = Lateral + "JSON_VALUE(l.q, '$') = 'abc'",
            ["L2"] = Lateral + "JSON_VALUE(l.q, '$') IS NULL",
            ["L3"] = Lateral + "JSON_VALUE(l.q, '$.q') = 'abc'",
            ["L4"] = Lateral + "JSON_VALUE(l.i2, '$') = 'abc'",
            ["U1"] = Elements + "JSON_VALUE(u.t, '$') = 'a'",
            ["U2"] = Elements + "JSON_VALUE(u.t, '$') IS NULL",
            ["U3"] = Elements + "JSON_VALUE(u.t, '$.a') = 'x'",
            ["V1"] = Columns + "JSON_VALUE(t.d2, '$') IS NULL",
            ["V2"] = Columns + "JSON_VALUE(t.d2, '$.p') = 'abc'",
            ["V3"] = Columns + "JSON_VALUE(t.i2, '$') = 'abc'",
            ["R1"] = Rows + "JSON_VALUE({D}, '$') IS NULL",
            ["R2"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$'), '$.p') = 'abc'",
            ["T1"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$' RETURNING INTEGER) IS NOT NULL",
            ["T2"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$' RETURNING DOUBLE) = 5",
            ["T3"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$' RETURNING BOOLEAN) IS NOT NULL",
            ["T4"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$' RETURNING VARCHAR) = 'abc'",
            ["T5"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$.p'), '$[''q'']') = 'abc'",
            ["O1"] = Rows + $"{Root} <> 'abc'",
            ["O2"] = Rows + $"{Root} LIKE 'a%'",
            ["O3"] = Rows + $"CAST({Root} AS INTEGER) = 5",
            ["O4"] = $"SELECT {{id}} FROM {{T}} AS c ORDER BY {Root} DESC, {{id}}",
            ["O5"] = "SELECT {id} FROM {T} AS c ORDER BY JSON_VALUE(JSON_QUERY({D}, '$.p'), '$.q'), {id}",
            ["D4"] = "DELETE FROM {T} AS c WHERE JSON_VALUE({id}, '$') = 'abc'",
            ["D5"] = "DELETE FROM {T} AS c WHERE JSON_VALUE(JSON_QUERY({D}, '$.p'), '$' RETURNING INTEGER) IS NOT NULL",
            ["D6"] = "DELETE FROM {T} AS c WHERE JSON_VALUE({id}, '$.a') IS NULL",
            ["B1"] = Rows + $"{Boxed} = 'abc'",
            ["B2"] = Rows + $"{Boxed} IN ('abc', 'x') OR {{k}} = 'z'",
            ["B3"] = Rows + $"'abc' = {Boxed} AND {{k}} = 'x'",
            ["B4"] = View + "CAST(CAST(t.q AS VARIANT) AS VARCHAR) = 'abc'",
            ["B5"] = "SELECT t.\"id\" FROM (SELECT DISTINCT {id} AS \"id\", JSON_QUERY({D}, '$.p') AS q FROM {T} AS c) AS t WHERE CAST(CAST(t.q AS VARIANT) AS VARCHAR) = 'abc'",
            ["B6"] = $"SELECT COUNT(*) FROM {{T}} AS c WHERE {Boxed} = 'abc'",
            ["B7"] = $"DELETE FROM {{T}} AS c WHERE {Boxed} = 'abc'",
            ["B8"] = Rows + "CAST(CAST(JSON_VALUE({D}, '$.p') AS VARIANT) AS VARCHAR) = 'abc'",
            ["K1"] = Rows + $"{KeyRoot} = 'x'",
            ["K2"] = Rows + $"{KeyRoot} = 'x' AND {{id}} = 'd0'",
            ["K3"] = Rows + "{k} = 'x' AND JSON_VALUE(JSON_QUERY({D}, '$.id'), '$') = 'd0'",
            ["K4"] = $"DELETE FROM {{T}} AS c WHERE {KeyRoot} = 'x'",
            ["K5"] = $"DELETE FROM {{T}} AS c WHERE {KeyRoot} = 'x' AND {{id}} = 'd0'",
            ["K6"] = $"DELETE FROM {{T}} AS c WHERE {KeyRoot} IS NULL",
            ["K7"] = Rows + "JSON_VALUE(JSON_QUERY({D}, '$'), '$.k') = 'x'",
            ["K8"] = "DELETE FROM {T} AS c WHERE JSON_VALUE(JSON_QUERY({D}, '$'), '$.k') = 'x'",
            ["W1"] = $"UPDATE {{T}} AS c SET \"DOC\" = {{D}} WHERE {Root} IS NOT NULL",
            ["W2"] = $"UPDATE {{T}} AS c SET \"DOC\" = {{D}} WHERE {Root} IS NULL",
            ["J1"] = $"SELECT {{id}}, {{id:b}} FROM {{T}} AS c JOIN {{T}} AS b ON {Root} = {RootOfB}",
            ["J2"] = $"SELECT {{id}}, {{id:b}} FROM {{T}} AS c LEFT JOIN {{T}} AS b ON {Root} = {RootOfB}",
            ["J3"] = Rows + $"{Root} IN (SELECT {RootOfB} FROM {{T}} AS b)",
            ["J4"] = Rows + $"EXISTS (SELECT 1 FROM {{T}} AS b WHERE {RootOfB} = {Root})",
            ["J5"] = "SELECT {id}, {id:b} FROM {T} AS c JOIN {T} AS b ON JSON_VALUE(JSON_QUERY({D}, '$'), '$.p') = JSON_VALUE(JSON_QUERY({D:b}, '$'), '$.p')",
        };

        /// <summary>The statements asked offline, by case: every read the model of the service answers.</summary>
        public static TheoryData<string, string> Offline =>
        [
            .. new[] { "Q3", "Q4", "Q5", "Q6", "Q8", "Q10", "S1", "S2" }.Select(s => ("nested", s)),
            .. new[] { "S1", "S2", "S21", "Q3" }.Select(s => ("enumerated", s)),
            .. new[] { "S1", "S2", "S3", "S4", "S5", "S6", "S7", "S8", "S9", "S10", "S13", "S16", "S17", "S18", "S19", "S20", "S21", "S23", "S25" }.Select(s => ("classes", s)),
            .. new[] { "S1", "S2", "S3", "S17", "S19", "S20", "S21", "K1", "K2", "K3", "K7" }.Select(s => ("declared", s)),
            .. new[] { "I1", "I2", "I3", "I4", "V2", "V3", "R2", "T1", "T2", "T3", "T4", "T5", "O1", "O2", "O3", "O5", "U1", "U2" }.Select(s => ("columns", s)),
            .. new[] { "I5", "I6", "I7", "I8", "U3" }.Select(s => ("stepped", s)),
            .. new[] { "classes", "enumerated", "declared" }.SelectMany(n => new[] { "B1", "B2", "B3", "B6", "B8" }.Select(s => (n, s))),
        ];

        /// <summary>The statements asked of an account, by case.</summary>
        public static TheoryData<string, string> Live =>
        [
            .. new[] { "S1", "S2", "S21", "D1", "D2", "Q3" }.Select(s => ("enumerated", s)),
            .. new[] { "S1", "S2", "S3", "S5", "S11", "S12", "S14", "S15", "S17", "S21", "S22", "D1", "D2", "D3" }.Select(s => ("classes", s)),
            .. new[] { "S1", "S2", "S3", "S11", "S12", "S14", "S17", "S21", "S22", "D1", "D2", "W1", "W2" }.Select(s => ("declared", s)),
            .. new[] { "K1", "K2", "K3", "K4", "K5", "K6", "K7", "K8" }.Select(s => ("declared", s)),
            .. new[] { "W1", "W2" }.Select(s => ("classes", s)),
            .. new[] { "I1", "I2", "I4", "L1", "L2", "L3", "L4", "U1", "U2", "V1", "V3", "R1", "T1", "O4", "O5", "D4", "D5" }.Select(s => ("columns", s)),
            .. new[] { "J1", "J2", "J3", "J4", "J5" }.Select(s => ("unique", s)),
            .. new[] { "I5", "I6", "I7", "I8", "U3", "D6" }.Select(s => ("stepped", s)),
            .. new[] { "classes", "enumerated", "declared" }.SelectMany(n => new[] { "B1", "B2", "B3", "B4", "B5", "B6", "B7", "B8" }.Select(s => (n, s))),
        ];

        /// <summary>
        /// The statements with a step beneath the query, and the one over a box of a <c>JSON_VALUE</c>, by case, and what
        /// their request holds: each is sent, as it was.
        /// </summary>
        public static TheoryData<string, string, string> Steps => new()
        {
            { "classes", "S5", "WHERE (c.p.q = @p0)" },
            { "classes", "S7", "WHERE (c.p[0] = @p0)" },
            { "classes", "S13", "WHERE (c.p.q = @p0)" },
            { "nested", "Q6", "WHERE (c.o.p = @p0)" },
            { "columns", "T5", "WHERE (c.p.q = @p0)" },
            { "columns", "R2", "WHERE (c.p = @p0)" },
            { "columns", "V2", "WHERE (c.p = @p0)" },
            { "classes", "B8", "WHERE (c.p = @p0)" },
        };

        /// <summary>
        /// A statement written over a table, the documents of alias <c>c</c>, or of the alias a placeholder names, read
        /// through their column <paramref name="d"/> and their ids by <paramref name="id"/> of the alias.
        /// </summary>
        static string Written(string statement, string table, string d, Func<string, string> id) => Regex.Replace(
            statement.Replace("{k}", "JSON_VALUE({D}, '$.k')", StringComparison.Ordinal).Replace("{T}", table, StringComparison.Ordinal),
            @"\{(D|id)(?::(\w+))?\}",
            m => m.Groups[1].Value == "id" ? id(AliasOf(m)) : $"{AliasOf(m)}.{d}");

        /// <summary>The alias a placeholder names, <c>c</c> where it names none.</summary>
        static string AliasOf(Match placeholder) => placeholder.Groups[2].Success ? placeholder.Groups[2].Value : "c";

        /// <summary>Whether a statement's rows are in an order it asks for.</summary>
        static bool Ordered(string statement) => statement.Contains(" ORDER BY ", StringComparison.Ordinal);

        /// <summary>Whether a statement removes documents.</summary>
        static bool Deletes(string statement) => statement.StartsWith("DELETE ", StringComparison.Ordinal);

        /// <summary>Whether a statement writes: a <c>DELETE</c> or an <c>UPDATE</c>.</summary>
        static bool Writes(string statement) => Deletes(statement) || statement.StartsWith("UPDATE ", StringComparison.Ordinal);

        /// <summary>
        /// What a statement answered: its rows, each its columns' text and a null <c>∅</c>, in the order asked for or else
        /// sorted, or the exception it raised.
        /// </summary>
        static (List<string>? Rows, Exception? Raised) Run(DbConnection connection, string sql, bool ordered)
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
                var rows = new List<string>();
                while (reader.Read())
                    rows.Add(string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "∅" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));

                if (ordered == false)
                    rows.Sort(StringComparer.Ordinal);

                return (rows, null);
            }
            catch (Exception e)
            {
                DocumentRequests.IsRefusal(e).Should().BeFalse("the model answers every request of {0}: {1}", sql, e.Message);
                return (null, e);
            }
        }

        /// <summary>
        /// Calcite's own plan of a statement over a table of the documents; of a <c>DELETE</c> or an <c>UPDATE</c>, the ids
        /// its condition selects.
        /// </summary>
        static (List<string>? Rows, Exception? Raised) Calcite(string[] documents, string statement)
        {
            using var calcite = MaterialisedTable.Open();
            var table = MaterialisedTable.Of(documents).AddTo(calcite);
            if (Writes(statement))
                statement = Regex.Replace(statement, @"^(DELETE FROM \{T\} AS c|UPDATE \{T\} AS c SET ""DOC"" = \{D\}) WHERE ", "SELECT {id} FROM {T} AS c WHERE ");

            return Run(calcite, Written(statement, $"\"{table}\"", "\"d\"", alias => $"JSON_VALUE({alias}.\"d\", '$.id')"), Ordered(statement));
        }

        /// <summary>
        /// An executor that answers every request over the documents it holds as the service answers it on a target, its
        /// <c>WHERE</c> evaluated on each document (<see cref="DocumentRequests"/>), and keeps what it was sent.
        /// </summary>
        sealed class ServiceExecutor(CosmosServiceTarget target, string[] documents) : ICosmosQueryExecutor
        {

            public List<string> Sent { get; } = [];

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                Sent.Add(query.Sql);
                return new(ListCursor.Documents(DocumentRequests.Answer(query, partitionKey, documents, target)));
            }

        }

        /// <summary>A statement's rows through the adapter over the model of the service, and the requests it sent.</summary>
        static ((List<string>? Rows, Exception? Raised) Answer, List<string> Sent) Modelled(string name, string statement, CosmosServiceTarget target)
        {
            var (schema, documents) = Cases[name];
            var executor = new ServiceExecutor(target, documents);
            var metadata = TestReasoning.Bind(new CosmosContainerMetadata(name, ["/pk"]));
            if (schema is not null)
                metadata = metadata.WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(schema)!));

            var table = new CosmosTable(metadata.WithServiceTarget(target), executor);
            using var source = new CalciteDataSourceBuilder(new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
            }.ConnectionString).ConfigureRootSchema(root => root.add(name, table)).Build();
            using var connection = source.OpenConnection();

            return (Run(connection, Written(statement, $"\"{name}\"", "\"DOC\"", alias => $"{alias}.\"id\""), Ordered(statement)), executor.Sent);
        }

        /// <summary>
        /// Each statement answers as Calcite's own plan answers over the same documents, offline, under both targets.
        /// </summary>
        [Theory]
        [MemberData(nameof(Offline))]
        public void AnAccessorWithNoStepAnswersAsCalcitesPlan(string name, string label)
        {
            var statement = Statements[label];
            var expected = Calcite(Cases[name].Documents, statement);
            expected.Raised.Should().BeNull("Calcite answers {0} over {1}", label, name);

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var because = $"{label} over {name} under {target}";
                var (answered, _) = Modelled(name, statement, target);
                answered.Raised.Should().BeNull(because);
                answered.Rows.Should().Equal(expected.Rows, because);
            }
        }

        /// <summary>
        /// A <c>JSON_VALUE</c> with a step beneath a plain <c>JSON_QUERY</c>, or beneath the document's own query or a view's
        /// column holding the document, still addresses the composed path and is sent, under both targets: the composition
        /// is Calcite's there, and only a value at the query's root names no path. An equality of a box over a
        /// <c>JSON_VALUE</c>, cast to text, with a text no other value reads as is Calcite's over the path, and is sent too.
        /// </summary>
        [Theory]
        [MemberData(nameof(Steps))]
        public void AStepBeneathTheQueryIsStillSent(string name, string label, string sent)
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var (answered, requests) = Modelled(name, Statements[label], target);
                answered.Raised.Should().BeNull();
                requests.Should().Contain(r => r.Contains(sent, StringComparison.Ordinal), "{0} over {1} under {2} sends the composed path", label, name, target);
            }
        }

        static string Endpoint => CosmosEmulator.Endpoint!;
        static string Key => CosmosEmulator.Key!;

        static bool IsEmulator => CosmosEmulator.IsEmulator;

        /// <summary>
        /// The database this fixture builds, named per target framework, since every framework may run at once against
        /// one account.
        /// </summary>
        static readonly string DatabaseName = "calcite_cosmos_composed_" +
            Regex.Replace(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, "[^A-Za-z0-9]", "_");

        static CosmosClient? _client;
        static string? _initializationFailure;

        static async Task ClassInitialize()
        {
            // A model names its schema factory by type name, resolved through IKVM, and only finds it if the assembly is
            // loaded.
            _ = new CosmosSchemaFactory();

            var options = new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
                RequestTimeout = TimeSpan.FromSeconds(IsEmulator ? 5 : 30),
                MaxRetryAttemptsOnRateLimitedRequests = 0,
            };

            if (IsEmulator)
            {
                options.LimitToEndpoint = true;
                options.ServerCertificateCustomValidationCallback = (_, _, _) => true;
            }

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(IsEmulator ? 60 : 300));
                var client = new CosmosClient(Endpoint, Key, options);

                // What an earlier run left goes first: every container is seeded afresh.
                try { await client.GetDatabase(DatabaseName).DeleteAsync(cancellationToken: cts.Token); } catch (CosmosException) { }
                var database = (await client.CreateDatabaseIfNotExistsAsync(DatabaseName, cancellationToken: cts.Token)).Database;
                foreach (var name in Cases.Keys)
                {
                    var properties = new ContainerProperties(name, "/k");
                    if (UniqueKeys.TryGetValue(name, out var unique))
                        properties.UniqueKeyPolicy = new UniqueKeyPolicy { UniqueKeys = { new UniqueKey { Paths = { unique } } } };

                    await database.CreateContainerIfNotExistsAsync(properties, cancellationToken: cts.Token);
                    await Seed(database.GetContainer(name), Cases[name].Documents, cts.Token);
                }

                _client = client;
            }
            catch (Exception e)
            {
                _initializationFailure = e.Message;
                _client = null;
            }
        }

        /// <summary>Writes the documents, each under its <c>k</c>, over whatever holds its id.</summary>
        static async Task Seed(Container container, string[] documents, CancellationToken cancellationToken)
        {
            foreach (var json in documents)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                using var doc = JsonDocument.Parse(json);
                var key = new PartitionKey(doc.RootElement.GetProperty("k").GetString());
                using var written = await container.UpsertItemStreamAsync(stream, key, cancellationToken: cancellationToken);
                written.EnsureSuccessStatusCode();
            }
        }

        static void ClassCleanup()
        {
            try { _client?.GetDatabase(DatabaseName).DeleteAsync().GetAwaiter().GetResult(); } catch (CosmosException) { }

            _client?.Dispose();
            _client = null;
        }

        static void RequireService()
        {
            if (_client is null)
                Assert.Skip("These need a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));
        }

        /// <summary>Every case's container, declared its schema where it has one.</summary>
        static string Model => $$"""
        {
          "version": "1.0",
          "defaultSchema": "COSMOS",
          "schemas": [
            {
              "name": "COSMOS",
              "type": "custom",
              "factory": "Apache.Calcite.Cosmos.Adapter.CosmosSchemaFactory, Apache.Calcite.Cosmos.Adapter",
              "operand": {
                "endpoint": "{{Endpoint}}",
                "key": "{{Key}}",
                "serviceTarget": "{{CosmosEmulator.ServiceTargetOperand}}",
                "database": "{{DatabaseName}}",
                "containers": [ {{string.Join(", ", Cases.Select(c => c.Value.Schema is { } schema ? $$"""{ "name": "{{c.Key}}", "schema": {{schema}} }""" : $$"""{ "name": "{{c.Key}}" }"""))}} ],
                "connectionMode": "gateway"
              }
            }
          ]
        }
        """;

        /// <summary>The ids a container holds, read through the SDK.</summary>
        static async Task<List<string>> Held(Container container)
        {
            var ids = new List<string>();
            using var feed = container.GetItemQueryIterator<string>("SELECT VALUE c.id FROM c");
            while (feed.HasMoreResults)
                ids.AddRange(await feed.ReadNextAsync(TestContext.Current.CancellationToken));

            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        /// <summary>
        /// Each statement answers on the account as Calcite's own plan answers over the same documents: the same rows, in
        /// the same order where one is asked for, the same count and group, a <c>DELETE</c> removes exactly the documents
        /// Calcite's plan selects, every other one kept, and an <c>UPDATE</c> counts them, the container filled again after
        /// either.
        /// </summary>
        [Theory]
        [MemberData(nameof(Live))]
        public async Task AnAccessorWithNoStepAnswersAsCalcitesPlanOnTheService(string name, string label)
        {
            RequireService();

            var statement = Statements[label];
            var documents = Cases[name].Documents;
            var expected = Calcite(documents, statement);
            expected.Raised.Should().BeNull("Calcite answers {0} over {1}", label, name);

            await using var connection = new CalciteConnection(new CalciteConnectionStringBuilder { Model = "inline:" + Model, CaseSensitive = true }.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await TestReasoning.Ready(connection, "COSMOS", name);

            var sql = Written(statement, $"\"COSMOS\".\"{name}\"", "\"DOC\"", alias => $"{alias}.\"id\"");
            var because = $"{label} over {name}";
            if (Writes(statement))
            {
                var container = _client!.GetDatabase(DatabaseName).GetContainer(name);
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = sql;
                    var changed = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

                    var ids = documents.Select(d => JsonNode.Parse(d)!["id"]!.GetValue<string>());
                    (await Held(container)).Should().Equal((Deletes(statement) ? ids.Except(expected.Rows!) : ids).Order(StringComparer.Ordinal),
                        because + " removes the documents Calcite's plan selects and keeps every other one");
                    changed.Should().Be(expected.Rows!.Count, because);
                }
                finally
                {
                    await Seed(container, documents, TestContext.Current.CancellationToken);
                }
            }
            else
            {
                var answered = Run(connection, sql, Ordered(statement));
                answered.Raised.Should().BeNull(because);
                answered.Rows.Should().Equal(expected.Rows, because);
            }
        }

    }

}
