using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// Statements that plan through the connection the README opens, its host's planner with Calcite's default rules,
    /// explained and never run: two the reduce once masked, which did not plan once nothing stood for an empty answer, and
    /// the shapes the reading of Calcite's plan answered with no rows and no request where Calcite fails.
    /// </summary>
    /// <remarks>
    /// The same container is planned declared and declared nothing. The table answers no request: nothing here is sent.
    /// </remarks>
    public class CosmosConnectionPlanningTests
    {

        /// <summary>An executor that is never asked: these statements are explained, not run.</summary>
        sealed class NoExecutor : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default) =>
                throw new InvalidOperationException("Nothing here is run.");

        }

        /// <summary><c>kind</c> is <c>A</c> or <c>B</c>, <c>body</c> any string, <c>n</c> 1 or 2.</summary>
        const string Schema = """{ "type": "object", "required": ["kind", "body", "n"], "properties": { "kind": { "enum": ["A", "B"] }, "body": { "type": "string" }, "n": { "enum": [1, 2] } } }""";

        /// <summary>
        /// An executor that answers every request with the same documents, whatever its <c>WHERE</c>, each as the row a
        /// statement reading the document and its id is returned: <c>{ "DOC": c, "id": c.id }</c>; and keeps each request
        /// it is sent in <paramref name="sent"/>, where one is given.
        /// </summary>
        sealed class DocumentsExecutor(string[] documents, System.Collections.Generic.List<CosmosQuery>? sent = null) : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                if (sent is not null)
                    lock (sent)
                        sent.Add(query);

                return new(Infrastructure.ListCursor.Documents(documents.Select(d => new JsonObject { ["DOC"] = JsonNode.Parse(d), ["id"] = JsonNode.Parse(d)!["id"]!.DeepClone() }.ToJsonString())));
            }

        }

        /// <summary>An executor that answers every request with no document, and keeps each request's text and parameters.</summary>
        sealed class RecordingExecutor(System.Collections.Generic.List<string> sent) : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                lock (sent)
                    sent.Add(query.Sql + string.Concat(query.Parameters.Select((p, i) => (i == 0 ? " | " : ", ") + p.Name + "=" + Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture))));

                return new(Infrastructure.ListCursor.Documents([]));
            }

        }

        /// <summary>
        /// Runs a statement over a container that holds no document, with each planner the host makes given to <paramref
        /// name="bound"/>: each request sent, with its parameters, or <c>nothing</c>; through a connection that skips Calcite's
        /// decorrelation where <paramref name="decorrelate"/> is false.
        /// </summary>
        static string Sends(string sql, bool declared, string schema, CosmosServiceTarget? target, java.util.function.Consumer? bound, bool decorrelate = true)
        {
            var sent = new System.Collections.Generic.List<string>();
            using var source = Open(declared ? schema : null, new RecordingExecutor(sent), target, decorrelate: decorrelate);
            using var hook = bound is null ? null : org.apache.calcite.runtime.Hook.PLANNER.addThread(bound);
            using var connection = source.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = sql.Replace(" items AS ", " \"items\" AS ");
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    continue;

            return sent.Count == 0 ? "nothing" : string.Join("; ", sent.Distinct());
        }

        static string Explain(string sql, bool declared, string schema = Schema, CosmosServiceTarget? target = null, java.util.function.Consumer? bound = null, bool decorrelate = true)
        {
            using var source = Open(declared ? schema : null, new NoExecutor(), target, decorrelate: decorrelate);
            using var hook = bound is null ? null : org.apache.calcite.runtime.Hook.PLANNER.addThread(bound);
            using var connection = source.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "EXPLAIN PLAN FOR " + sql.Replace(" items AS ", " \"items\" AS ");
            return ((string?)command.ExecuteScalar() ?? "").Trim().Replace("\r\n", "\n");
        }

        /// <summary>
        /// Runs a statement over a container declared nothing, or declared <paramref name="schema"/>, whose every request
        /// is answered with the same documents: the plan implemented, each <c>?</c> bound in order to a value of
        /// <paramref name="parameters"/>, and its first column read; each request sent is kept in
        /// <paramref name="sent"/>, where one is given.
        /// </summary>
        static System.Collections.Generic.List<string> Answer(string sql, string[] documents, object?[]? parameters = null, System.Collections.Generic.List<CosmosQuery>? sent = null, string? schema = null)
        {
            using var source = Open(schema, new DocumentsExecutor(documents, sent), null);
            using var connection = source.OpenConnection();
            return Rows(connection, sql.Replace(" items AS ", " \"items\" AS "), parameters ?? []);
        }

        /// <summary>A statement's first column, each <c>?</c> bound in order, <c>null</c> as SQL null.</summary>
        static System.Collections.Generic.List<string> Rows(System.Data.Common.DbConnection connection, string sql, object?[] parameters)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var value in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }

            using var reader = command.ExecuteReader();
            var rows = new System.Collections.Generic.List<string>();
            while (reader.Read())
                rows.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);

            return rows;
        }

        /// <summary>
        /// An executor that answers every request with the documents in the order given, which is the order the service
        /// returns them in for a request sorted on the stored text where a test lists them so, each projected as the
        /// request's <c>SELECT VALUE { … }</c> names it: the document, a path, or a path guarded to its scalars. A request
        /// with a <c>WHERE</c>, or projecting anything else, is refused.
        /// </summary>
        sealed class StoredOrderExecutor(string[] documents) : ICosmosQueryExecutor
        {

            static readonly System.Text.RegularExpressions.Regex Shape = new(@"^SELECT VALUE \{ (?<items>.*) \} FROM items c( ORDER BY [^@]*)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

            static readonly System.Text.RegularExpressions.Regex Item = new(@"""(?<name>[^""]+)"": (?:\(IS_PRIMITIVE\((?<guarded>c(?:\.[A-Za-z_][A-Za-z0-9_]*)+)\) \? \k<guarded> : null\)|(?<path>c(?:\.[A-Za-z_][A-Za-z0-9_]*)*))(, |$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                var shape = Shape.Match(query.Sql);
                if (shape.Success == false)
                    throw new InvalidOperationException("Not a request this executor answers: " + query.Sql);

                var items = Item.Matches(shape.Groups["items"].Value);
                if (string.Concat(items.Select(m => m.Value)) != shape.Groups["items"].Value)
                    throw new InvalidOperationException("Not a projection this executor answers: " + query.Sql);

                var rows = documents.Select(d =>
                {
                    var document = JsonNode.Parse(d)!;
                    var row = new JsonObject();
                    foreach (var item in items.Cast<System.Text.RegularExpressions.Match>())
                    {
                        var guarded = item.Groups["guarded"].Success;
                        var value = At(document, guarded ? item.Groups["guarded"].Value : item.Groups["path"].Value);
                        if (value.Found)
                            row[item.Groups["name"].Value] = guarded && value.Node is JsonObject or JsonArray ? null : value.Node?.DeepClone();
                    }

                    return row.ToJsonString();
                });

                return new(Infrastructure.ListCursor.Documents(rows.ToList()));
            }

            static (bool Found, JsonNode? Node) At(JsonNode document, string path)
            {
                JsonNode? at = document;
                foreach (var step in path.Split('.').Skip(1))
                {
                    if (at is not JsonObject o || o.TryGetPropertyValue(step, out at) == false)
                        return (false, null);
                }

                return (true, at);
            }

        }

        /// <summary>
        /// Runs a statement over a container whose every request is answered with the same documents in the order given,
        /// declared <paramref name="schema"/> or nothing, on a target: the plan implemented, and its first column read.
        /// </summary>
        static System.Collections.Generic.List<string> AnswerInStoredOrder(string sql, string? schema, CosmosServiceTarget target, string[] documents)
        {
            using var source = Open(schema, new StoredOrderExecutor(documents), target);
            using var connection = source.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = sql.Replace(" items AS ", " \"items\" AS ");
            using var reader = command.ExecuteReader();
            var rows = new System.Collections.Generic.List<string>();
            while (reader.Read())
                rows.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);

            return rows;
        }

        /// <summary>
        /// A connection over the container <c>items</c>, declared <paramref name="schema"/> or nothing, on a target, each
        /// request answered by <paramref name="executor"/>; with the functions a Cosmos schema names where
        /// <paramref name="functions"/> is set; skipping Calcite's decorrelation, which the README's connection runs, where
        /// <paramref name="decorrelate"/> is false.
        /// </summary>
        static System.Data.Common.DbDataSource Open(string? schema, ICosmosQueryExecutor executor, CosmosServiceTarget? target, bool functions = false, bool decorrelate = true)
        {
            var metadata = TestReasoning.Bind(new CosmosContainerMetadata("items", ["/category"]));
            if (schema is not null)
                metadata = metadata.WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(schema)!));
            if (target is { } t)
                metadata = metadata.WithServiceTarget(t);

            var table = new CosmosTable(metadata, executor);
            var builder = new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
            };
            if (decorrelate == false)
                builder.ForceDecorrelate = false;

            return new CalciteDataSourceBuilder(builder.ConnectionString)
                .ConfigureRootSchema(root =>
                {
                    root.add("items", table);
                    if (functions == false)
                        return;

                    for (var entries = Adapter.Sql.CosmosSchemaFunctions.Instance.entries().iterator(); entries.hasNext();)
                    {
                        var entry = (java.util.Map.Entry)entries.next();
                        root.add((string)entry.getKey(), (org.apache.calcite.schema.Function)entry.getValue());
                    }
                })
                .Build();
        }

        /// <summary>
        /// A constant Calcite's planning folds to a NaN or an infinity, compared or added into a projected column, is
        /// computed in process, as Calcite answers it, and nothing sent holds it: no JSON number holds one, and the SDK
        /// writes it as a JSON string, which the service reads as a string.
        /// </summary>
        /// <remarks>
        /// Bound as a literal, <c>&lt;&gt; NaN</c> was pushed whole as <c>c.n != @p0</c> with <c>@p0</c> the string
        /// <c>"NaN"</c>, which keeps no stored number where Calcite keeps 1.5, and the projected sum as
        /// <c>(… + @p0)</c> with <c>"Infinity"</c>, which the service's arithmetic leaves undefined.
        /// </remarks>
        [Theory]
        [InlineData("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) <> CAST('NaN' AS DOUBLE)""", "NaN")]
        [InlineData("""SELECT c."id", JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) + CAST('Infinity' AS DOUBLE) FROM items AS c""", "Infinity")]
        public void AConstantFoldedToANaNOrAnInfinityIsComputedInProcess(string sql, string folded)
        {
            var plan = Explain(sql, declared: false);
            var request = plan.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal);

            request.Should().BeGreaterThan(0, "something is computed above the request: " + plan);
            plan[..request].Should().Contain(folded, "Calcite computes the folded constant: " + plan);
            plan[request..].Should().NotContain(folded, "the request holds no " + folded + ": " + plan);
            Sends(sql, declared: false, Schema, null, null).Should().NotContainAny(["NaN", "Infinity"], "nothing sent binds one");
        }

        /// <summary>
        /// A row count beside a request the facts graph decides not to send is read as Calcite's limit reads it, whatever
        /// the rows (<c>Calcite.ARowCountIsTakenToItsCeiling</c>): a negative count or a null fails the statement by name, as
        /// Calcite's own plan fails over the same documents, and a count the limit takes answers no rows; nothing is sent.
        /// </summary>
        /// <remarks>
        /// Read only once the request was sent, the count was never read beside one decided unsent, and the statement
        /// answered no rows where Calcite fails.
        /// </remarks>
        [Fact]
        public void ARowCountBesideARequestDecidedUnsentIsReadAsCalcitesLimitReadsIt()
        {
            const string Sql = """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.kind') = 'C' FETCH FIRST ? ROWS ONLY""";
            Explain(Sql, declared: true).Should().Contain("CosmosToClrCursorConverter(sends=[nothing])");

            var sent = new System.Collections.Generic.List<string>();
            using var source = Open(Schema, new RecordingExecutor(sent), null);
            int Rows(object? count)
            {
                using var connection = source.OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = Sql.Replace(" items AS ", " \"items\" AS ");
                var parameter = command.CreateParameter();
                parameter.Value = count ?? DBNull.Value;
                command.Parameters.Add(parameter);

                var rows = 0;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    rows++;

                return rows;
            }

            foreach (var refused in new object?[] { -1L, null })
            {
                var failure = FluentActions.Invoking(() => Rows(refused)).Should().Throw<Exception>().Which;
                Chain(failure).OfType<CosmosExecutionException>().Should().ContainSingle()
                    .Which.Message.Should().StartWith("Parameter ?0 cannot be read as the FETCH count, as Calcite's limit reads it");
            }

            Rows(2L).Should().Be(0);
            sent.Should().BeEmpty("the request is decided unsent, whatever the count");

            static System.Collections.Generic.IEnumerable<Exception> Chain(Exception e)
            {
                for (Exception? x = e; x is not null; x = x.InnerException)
                    yield return x;
            }
        }

        /// <summary>
        /// A null test of a parameter of an interval type answers as Calcite's own plan answers it over the same rows,
        /// whether a null, an integer or a long is bound: nothing sent holds the parameter, and the test is computed in
        /// process, over a container whose every request answers both documents, whatever its <c>WHERE</c>.
        /// </summary>
        /// <remarks>
        /// Sent, the test read the count Calcite holds the interval in, and a null bound failed the statement where
        /// Calcite answers.
        /// </remarks>
        [Theory]
        [InlineData("""CAST(? AS INTERVAL DAY TO SECOND) IS NULL OR {id} = 'a'""")]
        [InlineData("""CAST(? AS INTERVAL DAY) IS NOT NULL""")]
        [InlineData("""CAST(? AS INTERVAL YEAR) IS NULL""")]
        [InlineData("""CAST(? AS INTERVAL YEAR TO MONTH) IS NULL OR {id} = 'a'""")]
        public void AnIntervalParametersNullTestAnswersAsCalcitesPlan(string predicate)
        {
            string[] documents = ["""{"id":"a","category":"x"}""", """{"id":"b","category":"x"}"""];
            using var calcite = Measurements.MaterialisedTable.Open();
            var ids = Measurements.MaterialisedTable.Of(org.apache.calcite.sql.type.SqlTypeName.VARCHAR, ["\"a\"", "\"b\""]).AddTo(calcite);

            foreach (var bound in new object?[] { null, 2, 2L })
            {
                var sent = new System.Collections.Generic.List<CosmosQuery>();
                var expected = Rows(calcite, $"SELECT \"v\" FROM \"{ids}\" WHERE " + predicate.Replace("{id}", "\"v\""), [bound]);
                Answer("SELECT c.\"id\" FROM items AS c WHERE " + predicate.Replace("{id}", "c.\"id\""), documents, [bound], sent)
                    .Should().Equal(expected, $"bound to {bound?.GetType().Name ?? "null"}, the statement answers as Calcite's plan");
                sent.SelectMany(q => q.Parameters).Select(p => p.Value).Should().OnlyContain(v => Equals(v, "a"), "nothing sent holds the parameter, only the literal beside it");
            }
        }

        /// <summary>
        /// A <c>RETURNING UUID</c> or a binary <c>RETURNING</c> compared with a parameter fails as Calcite's own plan fails
        /// over the same documents, which hold a string at the path: nothing sent holds the parameter, and the comparison is
        /// computed in process, over a container whose every request answers both documents, whatever its <c>WHERE</c>.
        /// </summary>
        /// <remarks>
        /// Sent, the parameter was bound as the <c>UuidValue</c> or the <c>ByteString</c> Calcite converts it to, which the
        /// SDK writes as an object no stored value equals, and the statement answered where Calcite fails reading the path.
        /// </remarks>
        [Fact]
        public void AUuidOrBinaryParametersComparisonFailsAsCalcitesPlan()
        {
            string[] documents = ["""{"id":"a","u":"00000000-0000-0000-0000-000000000001","b":"AQID"}""", """{"id":"b","u":"00000000-0000-0000-0000-000000000002","b":"BAUG"}"""];
            using var calcite = Measurements.MaterialisedTable.Open();
            var table = Measurements.MaterialisedTable.Of(documents).AddTo(calcite);

            foreach (var (reading, bound) in new (string, object)[]
            {
                ("""JSON_VALUE({d}, '$.u' RETURNING UUID)""", Guid.Parse("00000000-0000-0000-0000-000000000001")),
                ("""JSON_VALUE({d}, '$.b' RETURNING VARBINARY(4))""", new byte[] { 1, 2, 3 }),
                ("""JSON_VALUE({d}, '$.b' RETURNING BINARY(3))""", new byte[] { 1, 2, 3 }),
            })
            {
                var sent = new System.Collections.Generic.List<CosmosQuery>();
                var expected = Innermost(FluentActions.Invoking(() => Rows(calcite, $"SELECT \"k\" FROM \"{table}\" WHERE " + reading.Replace("{d}", "\"d\"") + " = ?", [bound]))
                    .Should().Throw<Exception>("Calcite's plan fails reading the string at the path as " + reading).Which);
                var failure = Innermost(FluentActions.Invoking(() => Answer("SELECT c.\"id\" FROM items AS c WHERE " + reading.Replace("{d}", "c.\"DOC\"") + " = ?", documents, [bound], sent))
                    .Should().Throw<Exception>("the statement fails as Calcite's plan: " + reading).Which);

                failure.GetType().Should().Be(expected.GetType(), reading);
                failure.Message.Should().Be(expected.Message, reading);
                sent.SelectMany(q => q.Parameters).Should().BeEmpty("nothing sent holds the parameter: " + reading);
            }
        }

        /// <summary>The exception that failed a statement, beneath every one wrapping it.</summary>
        static Exception Innermost(Exception e)
        {
            while (e.InnerException is not null)
                e = e.InnerException;

            return e;
        }

        /// <summary>
        /// A <c>RETURNING DATE</c>, <c>TIMESTAMP</c> or <c>TIME</c> accessor over a path declared to spell one, compared
        /// with a parameter, fails as Calcite's own plan fails over the same documents, which hold the spelling at the
        /// path: nothing sent holds the parameter, and the comparison is computed in process, over a container whose
        /// every request answers both documents, whatever its <c>WHERE</c>.
        /// </summary>
        /// <remarks>
        /// Sent, the parameter was bound as the count of days or milliseconds Calcite holds it in, which no stored string
        /// equals, and the statement answered where Calcite fails reading the string as the accessor's type.
        /// </remarks>
        [Fact]
        public void ADateOrTimeParametersComparisonFailsAsCalcitesPlan()
        {
            string[] dates = ["""{"id":"a","at":"2024-01-15"}""", """{"id":"b","at":"2024-01-16"}"""];
            string[] times = ["""{"id":"a","at":"12:34:56"}""", """{"id":"b","at":"12:35:00"}"""];
            using var calcite = Measurements.MaterialisedTable.Open();

            foreach (var (pattern, documents, reading, bound) in new (string, string[], string, object)[]
            {
                ("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", dates, """JSON_VALUE({d}, '$.at' RETURNING DATE) = ?""", new DateTime(2024, 1, 15)),
                ("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", dates, """JSON_VALUE({d}, '$.at' RETURNING DATE) <> ?""", new DateTime(2024, 1, 15)),
                ("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", dates, """JSON_VALUE({d}, '$.at' RETURNING TIMESTAMP) = ?""", new DateTime(2024, 1, 15)),
                ("^[0-9]{2}:[0-9]{2}:[0-9]{2}$", times, """JSON_VALUE({d}, '$.at' RETURNING TIME) = ?""", new TimeOnly(12, 34, 56)),
            })
            {
                var schema = $$"""{ "type": "object", "required": ["at"], "properties": { "at": { "type": "string", "pattern": "{{pattern}}" } } }""";
                var table = Measurements.MaterialisedTable.Of(documents).AddTo(calcite);
                var sent = new System.Collections.Generic.List<CosmosQuery>();
                var expected = Innermost(FluentActions.Invoking(() => Rows(calcite, $"SELECT \"k\" FROM \"{table}\" WHERE " + reading.Replace("{d}", "\"d\""), [bound]))
                    .Should().Throw<Exception>("Calcite's plan fails reading the string at the path as " + reading).Which);
                var failure = Innermost(FluentActions.Invoking(() => Answer("SELECT c.\"id\" FROM items AS c WHERE " + reading.Replace("{d}", "c.\"DOC\""), documents, [bound], sent, schema))
                    .Should().Throw<Exception>("the statement fails as Calcite's plan: " + reading).Which);

                failure.GetType().Should().Be(expected.GetType(), reading);
                failure.Message.Should().Be(expected.Message, reading);
                sent.SelectMany(q => q.Parameters).Should().BeEmpty("nothing sent holds the parameter: " + reading);
            }
        }

        /// <summary>
        /// A <c>RETURNING</c> collection compared with a parameter answers as Calcite's own plan answers over the same
        /// documents, an <c>int[]</c>, a <c>double[]</c> or a <c>string[]</c> bound: nothing sent holds the parameter, and
        /// the comparison is computed in process, over a container whose every request answers both documents, whatever its
        /// <c>WHERE</c>.
        /// </summary>
        /// <remarks>
        /// Sent, the parameter was bound as the <c>java.util.List</c> of Java boxes Calcite holds the collection in,
        /// which the SDK writes as an array of objects no stored array equals, so <c>&lt;&gt;</c> kept the document
        /// Calcite drops.
        /// </remarks>
        [Fact]
        public void ACollectionParametersComparisonAnswersAsCalcitesPlan()
        {
            string[] documents = ["""{"id":"a","a":[5,7],"d":[1.5,2.5],"v":["x","y"]}""", """{"id":"b","a":[1],"d":[3.5],"v":["z"]}"""];
            using var calcite = Measurements.MaterialisedTable.Open();
            var table = Measurements.MaterialisedTable.Of(documents).AddTo(calcite);

            foreach (var (reading, bound) in new (string, object)[]
            {
                ("""JSON_QUERY({d}, '$.a' RETURNING INTEGER ARRAY) <> ?""", new[] { 5, 7 }),
                ("""JSON_QUERY({d}, '$.a' RETURNING INTEGER ARRAY) <> ?""", new[] { 1 }),
                ("""JSON_QUERY({d}, '$.a' RETURNING INTEGER MULTISET) <> ?""", new[] { 5, 7 }),
                ("""JSON_QUERY({d}, '$.d' RETURNING DOUBLE ARRAY) <> ?""", new[] { 1.5, 2.5 }),
                ("""JSON_QUERY({d}, '$.v' RETURNING VARCHAR ARRAY) <> ?""", new[] { "x", "y" }),
            })
            {
                var sent = new System.Collections.Generic.List<CosmosQuery>();
                var expected = Rows(calcite, $"SELECT JSON_VALUE(\"d\", '$.id') FROM \"{table}\" WHERE " + reading.Replace("{d}", "\"d\""), [bound]);
                Answer("SELECT c.\"id\" FROM items AS c WHERE " + reading.Replace("{d}", "c.\"DOC\""), documents, [bound], sent)
                    .Should().Equal(expected, $"bound to {bound.GetType().Name}, the statement answers as Calcite's plan: " + reading);
                sent.SelectMany(q => q.Parameters).Should().BeEmpty("nothing sent holds the parameter: " + reading);
            }
        }

        /// <summary>
        /// A scalar sub-query in a select list nothing above reads: the host's field trimmer drops its column and keeps the
        /// correlation variable its projection declares, and no rule converted a projection declaring one, Calcite's merge
        /// refusing it too, so the statement did not plan, declared or not, and through the reduce's empty answer only
        /// seemed to. The two projections are merged, declaring none (<c>CosmosUncorrelatedProjectMergeRule</c>), and the
        /// statement plans as any other: declared, its <c>WHERE</c> keeps nothing and raises nowhere, and it sends nothing.
        /// </summary>
        [Fact]
        public void AScalarSubQueryNothingReadsPlans()
        {
            const string Gb4 = """SELECT y."id" FROM (SELECT x."id", x."DOC" FROM (SELECT c."id", c."DOC", (SELECT CAST(JSON_VALUE(c."DOC", '$.body') AS INTEGER) FROM (VALUES (1)) AS v(x0)) AS w FROM items AS c) AS x WHERE JSON_VALUE(x."DOC", '$.n') IN ('1', '2')) AS y WHERE JSON_VALUE(y."DOC", '$.kind') = 'C'""";

            var declared = Explain(Gb4, declared: true);
            declared.Should().Contain("CosmosToClrCursorConverter(sends=[nothing])", declared);

            var plain = Explain(Gb4, declared: false);
            plain.Should().Contain("CosmosToClrCursorConverter", plain).And.NotContain("sends=[nothing]", plain);
        }

        const string Sent = "sent";

        const string Nothing = "nothing";

        const string Empty = "empty";

        /// <summary>
        /// The shapes <see cref="CosmosDeclaredFactPlanningTests.EachShapeIsPlainPushdown"/> pins in the host Chapter 21
        /// describes, planned through this connection, declared and not, as plain pushdown: nothing the declaration says
        /// stands for an empty answer, and a statement sends nothing only where the <c>WHERE</c> it sends keeps no document
        /// the declaration admits and nothing in it can raise, here the run over a lateral whose filters on the left side
        /// Calcite merges and pushes. Calcite's own rules read most of the rest as false before anything is pushed, a
        /// condition such as <c>k2 IN ('A', 'B')</c> beside <c>k2 = 'C'</c> being contradictory whatever is declared, and
        /// plan an empty <c>Values</c> in its place, declared and not alike, a traversal's element filter among them; the
        /// others send their request, the cast Calcite's.
        /// </summary>
        [Theory]
        [InlineData("pc1", Sent, Sent)]
        [InlineData("pc2", Sent, Sent)]
        [InlineData("pc4", Sent, Sent)]
        [InlineData("pc5", Sent, Sent)]
        [InlineData("pr1", Empty, Empty)]
        [InlineData("pr2", Empty, Empty)]
        [InlineData("pr9", Empty, Empty)]
        [InlineData("dlat1", Empty, Empty)]
        [InlineData("gb5", Empty, Empty)]
        [InlineData("gb6", Empty, Empty)]
        [InlineData("gb7", Empty, Empty)]
        [InlineData("gc3", Empty, Empty)]
        [InlineData("gc4", Sent, Sent)]
        [InlineData("gc10", Empty, Empty)]
        [InlineData("gc11", Empty, Empty)]
        [InlineData("gc13", Empty, Empty)]
        [InlineData("gc15", Empty, Empty)]
        [InlineData("gc20", Empty, Empty)]
        [InlineData("gc21", Nothing, Sent)]
        [InlineData("lc1", Empty, Empty)]
        [InlineData("lc1b", Empty, Empty)]
        [InlineData("lc1w", Empty, Empty)]
        [InlineData("lc2w", Empty, Empty)]
        [InlineData("un9", Sent, Sent)]
        [InlineData("un9b", Sent, Sent)]
        [InlineData("sq9", Empty, Empty)]
        [InlineData("gk4", Empty, Empty)]
        [InlineData("gk9", Empty, Empty)]
        [InlineData("dk1", Empty, Empty)]
        [InlineData("dk4", Empty, Empty)]
        [InlineData("dk6", Empty, Empty)]
        [InlineData("sf3w", Empty, Empty)]
        public void EachShapeIsPlainPushdown(string name, string declared, string undeclared)
        {
            var empties = new System.Collections.Generic.List<int>();
            foreach (var (label, declares, expected) in new[] { ("declared", true, declared), ("undeclared", false, undeclared) })
            {
                var plan = Explain(CosmosDeclaredFactPlanningTests.Shape(name, "items"), declares, CosmosDeclaredFactPlanningTests.Tagged);
                empties.Add(System.Text.RegularExpressions.Regex.Matches(plan, System.Text.RegularExpressions.Regex.Escape("Values(tuples=[[]])")).Count);
                switch (expected)
                {
                    case Empty:
                        plan.Should().Contain("Values(tuples=[[]])", $"{name} {label}: Calcite's own rules read it as false: " + plan)
                            .And.NotContain("CosmosToClrCursorConverter", plan);
                        break;
                    case Nothing:
                        plan.Should().Contain("CosmosToClrCursorConverter(sends=[nothing])", $"{name} {label}: the WHERE sent keeps nothing and raises nowhere: " + plan);
                        break;
                    default:
                        plan.Should().Contain("CosmosToClrCursorConverter", $"{name} {label}: pushed as any statement is: " + plan)
                            .And.NotContain("sends=[nothing]", $"{name} {label}: the request is sent: " + plan);
                        break;
                }
            }

            empties[0].Should().Be(empties[1], $"{name}: the declaration makes no empty Values, Calcite's own rules alone do");
        }

        /// <summary>
        /// Three filters stacked, the cast of the text <c>body</c> to <c>INTEGER</c> in the middle one over a projection:
        /// the reduce's walk of the filters beneath kept the planner from finishing, declared and not. It plans, each, as
        /// plain pushdown; the cast is Calcite's, over what the request returns.
        /// </summary>
        [Fact]
        public void AStackOfThreeFiltersPlans()
        {
            const string Ff3mid = """SELECT y."id" FROM (SELECT x."id", x."DOC" FROM (SELECT c."id", c."DOC" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.n') = '1') AS x WHERE CAST(JSON_VALUE(x."DOC", '$.body') AS INTEGER) = 1) AS y WHERE JSON_VALUE(y."DOC", '$.kind') = 'C'""";

            foreach (var declared in new[] { true, false })
            {
                var plan = Explain(Ff3mid, declared);
                plan.Should().Contain("CosmosToClrCursorConverter", plan).And.Contain("CAST(", "the cast is Calcite's: " + plan);
            }
        }

        /// <summary>
        /// A range over a path the schema lets hold a number or a string, a bound alone or nothing declared, is not ruled
        /// out, and through <c>CAST(… AS INTEGER)</c> or <c>CAST(… AS DOUBLE)</c> plans and is sent, the cast Calcite's. The
        /// second list's shapes, the types and the <c>enum</c>s it names and, with nothing declared, <c>= 5.5</c>,
        /// <c>IN (5)</c>, the key's cast and a range beside a text equality, failed to plan through <c>CAST(… AS DOUBLE)</c>
        /// with the simplifier's <c>ClassCastException</c> while the weaker form's bound was a <c>DECIMAL</c> beside the
        /// residual's <c>DOUBLE</c>; written in the cast's type (<c>RenderingRexBuilder.Number</c>) each plans, beside the
        /// shapes that planned already.
        /// </summary>
        [Fact]
        public void ARangeOverAPathThatMayHoldANumberOrAStringIsSentThroughACastToInteger()
        {
            const string Bound = """{ "type": "object", "properties": { "n": { "maximum": 100 } } }""";
            const string Both = """{ "type": "object", "properties": { "n": { "type": ["string", "integer"], "maximum": 100 } } }""";
            const string String = """{ "type": "object", "properties": { "n": { "type": "string" } } }""";
            const string ThroughInteger = """SELECT c."id" FROM items AS c WHERE CAST(JSON_VALUE(c."DOC", '$.n') AS INTEGER) > 500""";
            const string ThroughDouble = """SELECT c."id" FROM items AS c WHERE CAST(JSON_VALUE(c."DOC", '$.n') AS DOUBLE) > 500""";

            static string Of(string n) => $$"""{ "type": "object", "properties": { "n": {{n}} } }""";

            foreach (var declared in new[] { true, false })
                foreach (var sql in new[] { ThroughInteger, ThroughDouble })
                {
                    var plan = Explain(sql, declared, Bound);
                    plan.Should().Contain("CosmosToClrCursorConverter", plan).And.NotContain("sends=[nothing]", "a string there is not ruled out: " + plan);
                }

            foreach (var (schema, sql) in new (string?, string)[]
            {
                (Both, ThroughDouble),
                (Of("""{ "type": ["number", "boolean"] }"""), ThroughDouble), (Of("""{ "type": ["integer", "object"] }"""), ThroughDouble),
                (Of("""{ "anyOf": [{ "type": "string" }, { "type": "integer", "maximum": 100 }] }"""), ThroughDouble),
                (Of("""{ "enum": [5, "5", "600"] }"""), ThroughDouble),
                (Of("""{ "enum": [5, "600"] }"""), ThroughDouble.Replace("> 500", "<> 600")),
                (null, ThroughDouble.Replace("> 500", "= 5.5")), (null, ThroughDouble.Replace("> 500", "IN (5)")),
                (null, ThroughDouble.Replace("'$.n'", "'$.category'").Replace("> 500", "= 5")),
                (null, ThroughDouble + " AND JSON_VALUE(c.\"DOC\", '$.k') = 'x'"),
            })
            {
                var plan = Explain(sql, schema is not null, schema ?? Schema);
                plan.Should().Contain("CosmosToClrCursorConverter", plan).And.NotContain("sends=[nothing]", $"{schema} {sql}: " + plan);
                plan[..plan.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal)].Should().Contain("CAST(", $"the cast is Calcite's, {schema} {sql}: " + plan);
            }

            foreach (var whole in new[] { """{ "enum": [5, "600"] }""", """{ "enum": [5, true] }""", """{ "enum": [1, 2, 3, "XL"] }""", """{ "type": ["number", "null"] }""" })
            {
                var plan = Explain(ThroughDouble, declared: true, Of(whole));
                plan.Should().Contain("CosmosToClrCursorConverter", plan).And.NotContain("sends=[nothing]", $"{whole}: " + plan);
                plan[..plan.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal)].Should().NotContain("CAST(", $"over {whole} the comparison is sent whole: " + plan);
            }

            foreach (var presence in new[] { "= 4.6", "IN (5, 6)", "BETWEEN 4 AND 6", "NOT BETWEEN 4 AND 6" })
            {
                var plan = Explain(ThroughDouble.Replace("> 500", presence), declared: false);
                plan.Should().Contain("CosmosToClrCursorConverter", plan).And.Contain("IS_DEFINED(", $"{presence} plans: " + plan);
                plan[..plan.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal)].Should().Contain("CAST(", $"{presence}: the cast is Calcite's: " + plan);
            }

            var text = Explain(ThroughDouble, declared: true, String);
            text.Should().Contain("CosmosToClrCursorConverter", text).And.NotContain("sends=[nothing]", "a string the cast reads may keep a document: " + text);
            text[..text.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal)].Should().Contain("CAST(", "the cast is Calcite's, over the path's presence: " + text);

            foreach (var type in new[] { "integer", "number" })
                Explain(ThroughDouble, declared: true, $$"""{ "type": "object", "properties": { "n": { "type": "{{type}}", "maximum": 100 } } }""")
                    .Should().Contain("CosmosToClrCursorConverter(sends=[nothing])", $"a {type} no greater than 100 keeps nothing");
        }

        /// <summary>
        /// A view filtered on a reading typed <c>DOUBLE</c>, beneath a condition kept in process over the view's column of
        /// it, plans and answers through this connection as Calcite's own does over the same documents, on either target:
        /// the split's weakening over the view lands beside the view's own <c>DOUBLE</c> literal, and its bound is written
        /// in the term's type (<c>RenderingRexBuilder.Number</c>).
        /// </summary>
        /// <remarks>
        /// Written as an exact <c>DECIMAL</c>, the bound met the view's own <c>DOUBLE</c> in the simplifier, which takes every
        /// literal one term is compared with to be of one class, and the first four conditions failed to plan with its
        /// <c>ClassCastException</c> over each filter; over the view filtered on <c>&gt; 1</c> <c>main</c> failed them too. The
        /// documents hold no whole number at <c>kind</c>, which Calcite's <c>RETURNING DOUBLE</c> raises over. Calcite's own
        /// answer is the same statement over the documents written as a <c>VALUES</c> list, which no rule of the adapter
        /// reads.
        /// </remarks>
        [Theory]
        [InlineData("= 2", CosmosServiceTarget.Azure)]
        [InlineData("= 2", CosmosServiceTarget.Emulator)]
        [InlineData("= 2.0E0", CosmosServiceTarget.Azure)]
        [InlineData("= 2.0E0", CosmosServiceTarget.Emulator)]
        [InlineData("> 1", CosmosServiceTarget.Azure)]
        [InlineData("> 1", CosmosServiceTarget.Emulator)]
        public void AWeakeningOverAViewMeetsTheViewsOwnLiteral(string filter, CosmosServiceTarget target)
        {
            const string Fold = "INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'";
            var conditions = new[]
            {
                "CASE WHEN " + Fold + " THEN t.\"e\" <= 5 ELSE JSON_VALUE(t.\"DOC\", '$.k') = 'a' END",
                "(" + Fold + " AND t.\"e\" <= 5) OR JSON_VALUE(t.\"DOC\", '$.k') = 'a'",
                Fold + " OR t.\"e\" > 4",
                "t.\"e\" = 2.5 OR " + Fold,
                Fold + " AND t.\"e\" <= 5", "t.\"e\" IN (2, 5) AND " + Fold, "t.\"e\" <= 5.5 AND " + Fold,
                "CASE WHEN " + Fold + " THEN t.\"e\" > 1.5E0 ELSE FALSE END",
            };

            string[] documents =
            [
                """{ "id": "w01", "kind": 2.0, "name": "steel", "k": "b" }""",
                """{ "id": "w02", "kind": 2.0, "name": "zinc", "k": "a" }""",
                """{ "id": "w03", "kind": 2.0, "name": "zinc", "k": "b" }""",
                """{ "id": "w04", "kind": 2.0, "k": "a" }""",
                """{ "id": "w05", "kind": 2.5, "name": "zinc", "k": "a" }""",
                """{ "id": "w06", "kind": 7.5, "name": "zinc", "k": "b" }""",
                """{ "id": "w07", "kind": 7.5, "name": "Steel", "k": "b" }""",
                """{ "id": "w08", "kind": 1.5, "name": "STEEL", "k": "a" }""",
                """{ "id": "w09", "kind": 0.5, "name": "steel", "k": "a" }""",
                """{ "id": "w10", "name": "steel", "k": "a" }""",
            ];

            foreach (var condition in conditions)
            {
                var sql = "SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", JSON_VALUE(c.\"DOC\", '$.kind' RETURNING DOUBLE) AS \"e\" FROM items AS c "
                    + $"WHERE JSON_VALUE(c.\"DOC\", '$.kind' RETURNING DOUBLE) {filter}) AS t WHERE {condition}";
                var calcite = Answer(sql.Replace(" items AS c", $" (VALUES {string.Join(", ", documents.Select(ValuesRow))}) AS c(\"id\", \"DOC\")"), new NoExecutor());
                calcite.Should().NotBeEmpty("the documents are chosen so that the view and {0} keep some", condition);

                Answer(sql, new ServiceExecutor(documents, target), target).Should().BeEquivalentTo(calcite, "over the view filtered {0}, {1} answers as Calcite does", filter, condition);
            }
        }

        /// <summary>
        /// <see cref="CosmosDeclaredFactPlanningTests.ASiblingSentLeavesNothingInCalcite"/> through this connection, whose
        /// simplifier reads the whole <c>WHERE</c> before anything is pushed: the cast of <c>body</c> a sibling makes go
        /// unread is in no node, declared or not, but in the <c>CASE</c> Calcite's simplifier keeps.
        /// </summary>
        [Theory]
        [InlineData("s1", false)]
        [InlineData("s2", false)]
        [InlineData("s3", false)]
        [InlineData("s4", false)]
        [InlineData("s5", false)]
        [InlineData("s6", true)]
        [InlineData("s7", false)]
        [InlineData("s8", false)]
        [InlineData("s9", false)]
        [InlineData("s10", false)]
        [InlineData("s11", false)]
        [InlineData("s12", false)]
        [InlineData("s13", false)]
        public void ASiblingSentLeavesNothingInCalcite(string name, bool caseKept)
        {
            foreach (var declared in new[] { true, false })
            {
                var plan = Explain(CosmosDeclaredFactPlanningTests.ImpliedBySibling(name, "items"), declared, CosmosDeclaredFactPlanningTests.Implied);
                plan.Should().Contain("CosmosToClrCursorConverter", plan);
                if (caseKept)
                    plan[..plan.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal)].Should().Contain("CASE(", $"{name}: the CASE is Calcite's: " + plan);
                else
                    plan.Should().NotContain("'$.body'", $"{name}: " + plan);
            }
        }

        /// <summary>
        /// Through this connection the filter above the half a split sends is reduced by Calcite's own rules with what that
        /// half holds, read as a predicate pulled up from it, which Calcite in process, over no such half, never reads: beside
        /// a boolean sent, a part kept that tests the boolean's nulls is read as decided. So x3 is an empty <c>Values</c>,
        /// no rows and no request, and x4 keeps nothing of <c>body</c>, declared or not, where Calcite in process, through
        /// this connection too, fails on a <c>body</c> that is no number. Recorded, older than "fail like Calcite" and the
        /// same on <c>main</c> (<c>TODO.md</c>, <em>Through a connection, a filter above the half sent is reduced with what
        /// that half holds</em>); in the host Chapter 21 describes the cast is Calcite's
        /// (<see cref="CosmosDeclaredFactPlanningTests.APartCalciteEvaluatesBesideThePartSentIsEvaluated"/>).
        /// </summary>
        [Fact]
        public void AFilterAboveTheHalfSentIsReducedWithWhatItHolds()
        {
            foreach (var declared in new[] { true, false })
            {
                var x3 = Explain(CosmosDeclaredFactPlanningTests.EvaluatedBesideASent("x3", "items"), declared, CosmosDeclaredFactPlanningTests.Lowered);
                x3.Should().Contain("Values(tuples=[[]])", $"declared {declared}: " + x3).And.NotContain("CosmosToClrCursorConverter", x3);

                var x4 = Explain(CosmosDeclaredFactPlanningTests.EvaluatedBesideASent("x4", "items"), declared, CosmosDeclaredFactPlanningTests.Lowered);
                x4.Should().Contain("CosmosToClrCursorConverter", x4).And.NotContain("'$.body'", $"declared {declared}: " + x4);
            }
        }

        /// <summary>
        /// <c>code</c> and <c>lst</c> hold the digits a cast to <c>INTEGER</c> reads and <c>kind</c> is <c>A</c> or <c>B</c>, so
        /// nothing in the statements below raises.
        /// </summary>
        static readonly string[] Codes =
        [
            """{"id":"1","category":"a","kind":"A","body":"9","code":"5","lst":"6"}""",
            """{"id":"2","category":"a","kind":"B","body":"1","code":"7","lst":"7"}""",
            """{"id":"3","category":"b","kind":"A","body":"7","code":"5","lst":"6"}""",
        ];

        /// <summary>
        /// A text equality beside a cast of the same path to <c>INTEGER</c>, nothing declared: no Calcite line holds
        /// <c>IS_NUMBER</c> or <c>IS_DEFINED</c>, and over documents on which nothing raises the plan answers Calcite's rows.
        /// </summary>
        [Theory]
        [InlineData("g1", """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.code') = '5' AND (CAST(JSON_VALUE(c."DOC", '$.code') AS INTEGER) = 5 OR JSON_VALUE(c."DOC", '$.kind') = 'A')""", "1,3")]
        [InlineData("g4", """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.code') = '5' AND NOT (JSON_VALUE(c."DOC", '$.kind') = 'B' AND CAST(JSON_VALUE(c."DOC", '$.code') AS INTEGER) = 7)""", "1,3")]
        [InlineData("g9", """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.lst') = '6' AND (CAST(JSON_VALUE(c."DOC", '$.lst') AS INTEGER) = 6 OR JSON_VALUE(c."DOC", '$.kind') = 'B')""", "1,3")]
        [InlineData("g10", """SELECT COUNT(*) AS q FROM items AS c WHERE JSON_VALUE(c."DOC", '$.code') = '5' AND (CAST(JSON_VALUE(c."DOC", '$.code') AS INTEGER) = 5 OR JSON_VALUE(c."DOC", '$.kind') = 'A')""", "2")]
        public void NoWeakerFormIsCalcites(string name, string sql, string rows)
        {
            var plan = Explain(sql, declared: false);
            plan.Should().Contain("CosmosToClrCursorConverter", plan);
            foreach (var line in plan.Split('\n').Where(l => l.TrimStart().StartsWith("ClrCursor")))
                line.Should().NotContain("IS_NUMBER(", $"{name}: " + plan).And.NotContain("IS_DEFINED(", $"{name}: " + plan);

            Answer(sql, Codes).Should().BeEquivalentTo(rows.Split(','), $"{name}: the plan implements, and Calcite evaluates the condition as written over every document answered: " + plan);
        }

        /// <summary>
        /// Declared, with the functions a Cosmos schema names: <c>IS_STRING</c> of the promoted <c>c."$.category"</c> beside
        /// a <c>kind</c> the schema rules out sends nothing, and the statement fails as it is implemented, no request made.
        /// </summary>
        [Fact]
        public void APartKeptThatFailsBeforeItReadsARowFailsBesideAPartSentThatKeepsNothing()
        {
            using var source = Open(Schema, new NoExecutor(), null, functions: true);

            const string TypeTest = """SELECT c."id" FROM "items" AS c WHERE JSON_VALUE(c."DOC", '$.kind') = 'C' AND IS_STRING(c."$.category")""";
            using var connection = source.OpenConnection();
            using var explain = connection.CreateCommand();
            explain.CommandText = "EXPLAIN PLAN FOR " + TypeTest;
            var plan = ((string?)explain.ExecuteScalar() ?? "").Replace("\r\n", "\n");
            plan.Should().Contain("CosmosToClrCursorConverter(sends=[nothing])", plan);

            using var command = connection.CreateCommand();
            command.CommandText = TypeTest;
            var run = () =>
            {
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    continue;
            };

            run.Should().Throw<Exception>().Which.ToString().Should().Contain("Unable to implement", plan).And.Contain("IS_STRING(", plan).And.NotContain("Nothing here is run", plan);
        }

        /// <summary>
        /// With the functions a Cosmos schema names, a type test of a parameter, alone or beside a comparison the service
        /// takes, is computed in process under both targets, nothing sent holding the parameter, and the statement fails as
        /// Calcite's plan fails, the test having no in-process body over anything but a path's <c>JSON_VALUE</c> or
        /// <c>JSON_QUERY</c> (Appendix B.5). On Azure each was sent as the test of <c>@p0</c>, which answered. A type test of
        /// a path through them is read as the adapter's operator's is, and sent.
        /// </summary>
        [Theory]
        [InlineData("IS_DEFINED")]
        [InlineData("IS_STRING")]
        [InlineData("IS_NUMBER")]
        [InlineData("IS_BOOL")]
        [InlineData("IS_NULL")]
        [InlineData("IS_PRIMITIVE")]
        [InlineData("IS_ARRAY")]
        [InlineData("IS_OBJECT")]
        public void ATypeTestOfAParameterFailsAsCalcitesPlanUnderBothTargets(string test)
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var predicate in new[] { $"{test}(?)", $"{test}(?) AND JSON_VALUE(c.\"DOC\", '$.t') = 'x'" })
                {
                    var sql = $"SELECT c.\"id\" FROM \"items\" AS c WHERE {predicate}";
                    var sent = new System.Collections.Generic.List<string>();
                    using var source = Open(null, new RecordingExecutor(sent), target, functions: true);
                    using var connection = source.OpenConnection();
                    using var explain = connection.CreateCommand();
                    explain.CommandText = "EXPLAIN PLAN FOR " + sql;
                    var plan = ((string?)explain.ExecuteScalar() ?? "").Replace("\r\n", "\n");
                    var request = plan.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal);
                    plan[..request].Should().Contain("?0", $"{target}: {predicate} is Calcite's: {plan}").And.Contain(test + "(", $"{target}: {predicate} is Calcite's: {plan}");
                    plan[request..].Should().NotContain("?0", $"{target}: {predicate}: the request holds no parameter: {plan}");

                    var run = () => Rows(connection, sql, ["bound"]);
                    run.Should().Throw<Exception>($"{target}: {predicate}").Which.ToString().Should().Contain("Unable to implement", $"{target}: {predicate}").And.Contain(test + "(", $"{target}: {predicate}");
                    sent.Should().NotContain(s => s.Contains("bound", StringComparison.Ordinal), $"{target}: {predicate}: nothing sent holds the parameter");
                }

            const string Declared = """{ "type": "object", "properties": { "t": { "type": ["string", "null"] } } }""";
            using (var declared = Open(Declared, new NoExecutor(), CosmosServiceTarget.Azure, functions: true))
            using (var connection = declared.OpenConnection())
            using (var explain = connection.CreateCommand())
            {
                explain.CommandText = $"EXPLAIN PLAN FOR SELECT c.\"id\" FROM \"items\" AS c WHERE {test}(JSON_VALUE(c.\"DOC\", '$.t'))";
                var plan = ((string?)explain.ExecuteScalar() ?? "").Replace("\r\n", "\n");
                plan[..plan.IndexOf("CosmosToClrCursorConverter", StringComparison.Ordinal)].Should().NotContain(test, "the test of a path is the service's: " + plan);
            }
        }

        /// <summary>
        /// With the functions a Cosmos schema names, a type test of the document column, alone or beside a comparison the
        /// service takes, is computed in process under both targets, nothing sent, and the statement fails as Calcite's plan
        /// fails, the test having no in-process body over anything but a path's <c>JSON_VALUE</c> or <c>JSON_QUERY</c>
        /// (Appendix B.5): the column is the document's JSON text, of which neither graph reads an atom. Each was sent as the
        /// test of <c>c</c>, which answered. Beside <c>FLOOR</c>, a term the plan does not read, the condition is the older
        /// writer's and is written whole, as before (<c>TODO.md</c>).
        /// </summary>
        [Theory]
        [InlineData("IS_DEFINED")]
        [InlineData("IS_STRING")]
        [InlineData("IS_NUMBER")]
        [InlineData("IS_BOOL")]
        [InlineData("IS_NULL")]
        [InlineData("IS_PRIMITIVE")]
        [InlineData("IS_ARRAY")]
        [InlineData("IS_OBJECT")]
        public void ATypeTestOfTheDocumentColumnFailsAsCalcitesPlanUnderBothTargets(string test)
        {
            const string N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var predicate in new[] { $"{test}(c.\"DOC\")", $"{test}(c.\"DOC\") AND JSON_VALUE(c.\"DOC\", '$.t') = 'x'" })
                {
                    var sent = new System.Collections.Generic.List<string>();
                    using var source = Open(null, new RecordingExecutor(sent), target, functions: true);
                    using var connection = source.OpenConnection();
                    var run = () => Rows(connection, $"SELECT c.\"id\" FROM \"items\" AS c WHERE {predicate}", []);
                    run.Should().Throw<Exception>($"{target}: {predicate}").Which.ToString().Should().Contain("Unable to implement", $"{target}: {predicate}").And.Contain(test + "(", $"{target}: {predicate}");
                    sent.Should().BeEmpty($"{target}: {predicate}: nothing is sent");
                }

                var kept = new System.Collections.Generic.List<string>();
                using (var source = Open(null, new RecordingExecutor(kept), target, functions: true))
                using (var connection = source.OpenConnection())
                {
                    var predicate = $"{test}(c.\"DOC\") OR FLOOR({N}) = 0";
                    var run = () => Rows(connection, $"SELECT c.\"id\" FROM \"items\" AS c WHERE {predicate}", []);
                    run.Should().NotThrow($"{target}: {predicate} is written whole");
                    kept.Should().ContainSingle($"{target}: {predicate}").Which.Should().Contain($"WHERE ({test}(c) OR (FLOOR(c.n) = @p", $"{target}: {predicate}");
                }
            }
        }

        /// <summary>
        /// In a condition the adapter's older writer keeps whole, beside <c>FLOOR</c>, a term the plan does not read (Chapter
        /// 23), a type test with no in-process body is written as before and answered where Calcite's plan fails (Appendix
        /// B.5): of a parameter on Azure, sent as the test of <c>@p0</c>, the emulator computing the condition in process and
        /// failing as Calcite's plan does; and of a promoted column under both targets. Alone, each fails as Calcite's plan
        /// does, nothing sent. Wrong answers left, until such a term leaves the older writer (<c>TODO.md</c>).
        /// </summary>
        [Fact]
        public void ATypeTestInAConditionTheOlderWriterKeepsIsWrittenAsBefore()
        {
            const string N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var (test, spelled) in new[]
                {
                    ("IS_STRING(?)", target == CosmosServiceTarget.Azure ? "IS_STRING(@p0)" : null),
                    ("IS_DEFINED(?)", target == CosmosServiceTarget.Azure ? "IS_DEFINED(@p0)" : null),
                    ("IS_STRING(c.\"id\")", "IS_STRING(c.id)"),
                    ("IS_STRING(c.\"$.category\")", "IS_STRING(c.category)"),
                })
                {
                    object?[] values = test.Contains('?', StringComparison.Ordinal) ? ["bound"] : [];
                    foreach (var (predicate, kept) in new[] { ($"{test} OR FLOOR({N}) = 0", true), (test, false) })
                    {
                        var sql = $"SELECT c.\"id\" FROM \"items\" AS c WHERE {predicate}";
                        var sent = new System.Collections.Generic.List<string>();
                        using var source = Open(null, new RecordingExecutor(sent), target, functions: true);
                        using var connection = source.OpenConnection();
                        var run = () => Rows(connection, sql, values);
                        if (kept && spelled is not null)
                        {
                            run.Should().NotThrow($"{target}: {predicate} is written whole");
                            sent.Should().ContainSingle($"{target}: {predicate}").Which.Should().Contain($"WHERE ({spelled} OR (FLOOR(c.n) = @p", $"{target}: {predicate}");
                        }
                        else
                        {
                            run.Should().Throw<Exception>($"{target}: {predicate}").Which.ToString().Should().Contain("Unable to implement", $"{target}: {predicate}");
                            sent.Should().BeEmpty($"{target}: {predicate}: nothing is sent");
                        }
                    }
                }
        }

        /// <summary>
        /// Through a connection, in a filter, Calcite rewrites <c>IS DISTINCT FROM</c> and <c>IS NOT DISTINCT FROM</c>
        /// before the plan is made (Chapter 8.4): against a value into <c>(x = 'a') IS NOT TRUE</c> and <c>x = 'a'</c>,
        /// sent as any such condition is; against a parameter into a condition holding the parameter's own null test, a
        /// term the plan does not read, so the conjunct holding it is the older writer's whole, as the optional filter
        /// <c>? IS NULL OR … = ?</c> is (Chapter 23), and <c>IS DISTINCT FROM</c>'s other conjunct,
        /// <c>(x = ?) IS NOT TRUE</c>, is the plan's, sent here under both targets. Over a path declared a string the
        /// null test's conjunct is written whole on Azure, and computed in process under the emulator, where that writer
        /// refuses the null test of a parameter that may hold text; over a number it is written whole under both targets.
        /// Until the plan reads a parameter's null test (<c>TODO.md</c>).
        /// </summary>
        [Fact]
        public void ADistinctnessTestOfAParameterLeavesItsNullTestToTheOlderWriter()
        {
            const string Declared = """{ "type": "object", "properties": { "s": { "type": "string" } } }""";
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')", N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)";
            const string IsNull = "(NOT IS_DEFINED(@p0) OR IS_NULL(@p0))", IsNotNull = "(IS_DEFINED(@p0) AND NOT IS_NULL(@p0))";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var azure = target == CosmosServiceTarget.Azure;
                foreach (var (predicate, values, written, computed) in new (string, object?[], string?, bool)[]
                {
                    ($"{S} IS NOT DISTINCT FROM 'ab'", [], "WHERE (c.s = @p0)", false),
                    ($"{S} IS DISTINCT FROM 'ab'", [], "WHERE ((c.s = @p0) ? false : true)", false),
                    ($"{S} IS NOT DISTINCT FROM ?", ["ab"], azure ? $"AND {IsNull}) OR (NOT IS_NULL(@p2) AND (c.s = @p1)))" : null, !azure),
                    ($"{S} IS DISTINCT FROM ?", ["ab"], azure ? $"OR {IsNotNull}) AND ((c.s = @p1) ? false : true))" : "WHERE ((c.s = @p0) ? false : true)", !azure),
                    ($"? IS NULL OR {S} = ?", ["ab", "ab"], azure ? $"WHERE ({IsNull} OR (NOT IS_NULL(@p2) AND (c.s = @p1)))" : null, !azure),
                    ($"{N} IS NOT DISTINCT FROM ?", [5], IsNull, false),
                    ($"{N} IS DISTINCT FROM ?", [5], $"OR {IsNotNull}) AND ((NOT IS_NULL(@p2) AND (c.n = @p1)) ? false : true))", false),
                })
                {
                    var sent = new System.Collections.Generic.List<string>();
                    using var source = Open(Declared, new RecordingExecutor(sent), target);
                    using var connection = source.OpenConnection();
                    Rows(connection, $"SELECT c.\"id\" FROM \"items\" AS c WHERE {predicate}", values);
                    var text = sent.Should().ContainSingle($"{target}: {predicate}").Which;
                    if (written is not null)
                        text.Should().Contain(written, $"{target}: what {predicate} sends");
                    if (computed)
                        text.Should().Contain("\"DOC\": c", $"{target}: the null test {predicate} holds is computed in process")
                            .And.NotContain("IS_NULL(@p", $"{target}: {predicate} sends no null test of its parameter");
                }
            }
        }

        /// <summary>
        /// <see cref="CosmosDeclaredFactPlanningTests.APartLeftAboveACorrelateIsReadBesideWhatItMoves"/> through this
        /// connection: u18a, u18d, u18f, l18a and their <c>COUNT</c>s plan with no cast, declared and not. The traversals
        /// keep their correlate, converted, where Calcite's decorrelation is skipped and the connection's other rules run,
        /// since that decorrelation merges them (<see cref="ATraversalCalcitesDecorrelationMergesIsComputedInProcess"/>); the
        /// laterals plan through the connection as it is.
        /// </summary>
        [Theory]
        [InlineData("u18a", false)]
        [InlineData("u18ac", false)]
        [InlineData("u18d", false)]
        [InlineData("u18f", false)]
        [InlineData("l18a", true)]
        [InlineData("l18ac", true)]
        public void APartLeftAboveACorrelateIsReadBesideWhatItMoves(string name, bool decorrelate)
        {
            foreach (var declared in new[] { true, false })
            {
                var plan = Explain(CosmosDeclaredFactPlanningTests.BesideACorrelate(name, "items"), declared, CosmosDeclaredFactPlanningTests.Traversed, decorrelate: decorrelate);
                plan.Should().Contain("CosmosToClrCursorConverter", plan).And.NotContain("CAST(", $"{name} declared {declared}: " + plan);
                if (decorrelate == false)
                    plan.Should().Contain("CosmosUnnest", $"{name} declared {declared} keeps its correlate: " + plan);
            }
        }

        /// <summary>
        /// Through this connection, whose rules carry a filter past a window's partition keys, into a join's inputs and past
        /// a sample, a <c>WHERE</c> over a lateral whose side holds such a member over a traversal with a condition on its
        /// element alone, which keeps the correlate: the traversal's filter on <c>id</c> stays above the traversal in wrn,
        /// wj2n and wm6n, and is beneath it in wr2n, whose window passes only <c>id</c>, declared and not; the correlate rule
        /// asks one question of the lateral where the filter stays above, and none where it is beneath. Without that
        /// condition the traversal merges (<see cref="ATraversalCalcitesDecorrelationMergesIsComputedInProcess"/>). These pin
        /// requests, not answers: over a document holding <c>[1]</c>, wrn, wj2n and wm6n answer where Calcite's plan raises,
        /// since their request carries <c>c.id = @p0</c> beside <c>JOIN t0 IN c.tags</c> where Calcite's filter on <c>id</c>
        /// sits above its traversal, and wr2n agrees, since Calcite moves that filter itself (<c>TODO.md</c>, <i>A traversal
        /// the README's connection pushes compares an element Calcite's traversal fails on</i>).
        /// </summary>
        [Theory]
        [InlineData("wrn", true, 1)]
        [InlineData("wj2n", true, 1)]
        [InlineData("wm6n", true, 1)]
        [InlineData("wr2n", false, 0)]
        public void AConjunctCarriedPastAWindowAJoinOrASampleIsReadAtTheTraversalBeneath(string name, bool above, int asked)
        {
            var sql = CosmosDeclaredFactPlanningTests.BesideACorrelate(name, "items");
            foreach (var declared in new[] { true, false })
            {
                var plan = Explain(sql, declared, CosmosDeclaredFactPlanningTests.Traversed);
                var lines = plan.Split('\n');
                var unnest = System.Array.FindIndex(lines, l => l.Contains("CosmosUnnest", StringComparison.Ordinal));
                var filter = System.Array.FindIndex(lines, l => l.Contains("CosmosFilter(condition=[=($", StringComparison.Ordinal) && l.Contains("'1')", StringComparison.Ordinal));
                unnest.Should().BeGreaterThanOrEqualTo(0, $"{name} declared {declared}: " + plan);
                filter.Should().BeGreaterThanOrEqualTo(0, $"{name} declared {declared}: " + plan);
                (filter < unnest).Should().Be(above, $"{name} declared {declared}: " + plan);

                var seen = new Infrastructure.PlannersSeen();
                Sends(sql, declared, CosmosDeclaredFactPlanningTests.Traversed, null, seen);
                seen.Planners.Sum(p => Adapter.Rel.Convert.CosmosFilterCorrelateRule.Work(p).Questions).Should().Be(asked, $"{name} declared {declared}: the correlate rule's questions");
            }
        }

        /// <summary>The request that reads a container's documents whole, as a traversal computed in process reads them.</summary>
        const string MergedRequest = "SELECT VALUE { \"DOC\": c, \"id\": c.id, \"_ts\": c._ts, \"_etag\": c._etag, \"$.category\": c.category } FROM items c";

        /// <summary>The request that reads the array a traversal computed in process traverses as a column.</summary>
        const string MergedArrayRequest = "SELECT VALUE { \"DOC\": c, \"id\": c.id, \"$f2\": (IS_ARRAY(c.tags) ? c.tags : null) } FROM items c";

        /// <summary>The request that reads the documents of a kind whole, without the columns a statement does not read.</summary>
        const string MergedFilteredRequest = "SELECT VALUE { \"DOC\": c, \"id\": c.id } FROM items c WHERE (c.kind = @p0) | @p0=A";

        /// <summary>The request that reads the key of a join on a property, of the documents that join a traversal's.</summary>
        const string JoinKeyRequest = "SELECT VALUE { \"$f5\": (IS_PRIMITIVE(c.m) ? c.m : null) } FROM items c";

        /// <summary>A traversal Calcite's decorrelation merges, which reads its document's <c>id</c> alone beside the element.</summary>
        const string MergedTraversal = """SELECT c."id", u.t FROM items AS c, UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)""";

        /// <summary>The shortest <c>IN</c> list Calcite plans as a sub-query.</summary>
        const string TwentyValues = "('1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '11', '12', '13', '14', '15', '16', '17', '18', '19', '20')";

        /// <summary>
        /// Through this connection, Calcite's decorrelation merges the traversal of u18a, u18ac, u18d, u18f, wr, wj2, wm6
        /// and wr2 into an uncollect with pass-through fields, which no rule converts and no walk sees through: it is
        /// computed in process over whole documents, filtered by the conditions on the document the decorrelation moved
        /// beneath it, and the correlate rule asks nothing. The decorrelation moves no condition past a join on a key
        /// Calcite computes, so the request reads the container whole there. Where the statement also holds a sub-query, or
        /// an <c>IN</c> list of twenty values, which Calcite plans as one, the request may carry the array as a column,
        /// which is held as Calcite holds it (<see cref="AnArrayTheRequestCarriesAsAColumnAnswersAsCalcitesOwnPlan"/>).
        /// Declared and not, under both targets. These plan and send over a container that holds nothing.
        /// </summary>
        [Theory]
        [InlineData("u18a", MergedRequest, MergedRequest + " WHERE (IS_DEFINED(c.m) AND NOT IS_NULL(c.m) AND IS_PRIMITIVE(c.m))")]
        [InlineData("u18ac", MergedRequest, MergedRequest + " WHERE (IS_DEFINED(c.m) AND NOT IS_NULL(c.m) AND IS_PRIMITIVE(c.m))")]
        [InlineData("u18d", MergedRequest, MergedRequest + " WHERE (IS_DEFINED(c.kind) AND NOT IS_NULL(c.kind) AND IS_PRIMITIVE(c.kind))")]
        [InlineData("u18f", MergedRequest, MergedRequest + " WHERE (IS_DEFINED(c.m) AND NOT IS_NULL(c.m) AND IS_PRIMITIVE(c.m))")]
        [InlineData("wr", MergedRequest, MergedRequest)]
        [InlineData("wj2", MergedRequest, MergedRequest)]
        [InlineData("wm6", MergedRequest, MergedRequest)]
        [InlineData("wr2", MergedRequest, MergedRequest)]
        [InlineData(MergedTraversal + """ WHERE c."id" IN (SELECT k.a FROM (VALUES ('1'), ('2')) AS k(a))""", MergedArrayRequest, MergedArrayRequest)]
        [InlineData(MergedTraversal + """ WHERE c."id" IN (SELECT k.a FROM (VALUES ('1'), ('2')) AS k(a)) AND JSON_VALUE(c."DOC", '$.kind') = 'A'""", MergedFilteredRequest, MergedFilteredRequest)]
        [InlineData(MergedTraversal + """ WHERE c."id" IN """ + TwentyValues, MergedArrayRequest, MergedArrayRequest)]
        [InlineData(MergedTraversal + " WHERE u.t IN " + TwentyValues, MergedArrayRequest, MergedArrayRequest)]
        [InlineData("""SELECT c."id", u.t FROM items AS c CROSS JOIN UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t) JOIN items AS d ON JSON_VALUE(d."DOC", '$.m') = c."id" WHERE u.t = '1' AND c."id" = '1'""", JoinKeyRequest + "; " + MergedRequest, JoinKeyRequest + "; " + MergedRequest)]
        public void ATraversalCalcitesDecorrelationMergesIsComputedInProcess(string statement, string declaredSends, string undeclaredSends)
        {
            var sql = statement.StartsWith("SELECT ", StringComparison.Ordinal) ? statement : CosmosDeclaredFactPlanningTests.BesideACorrelate(statement, "items");
            var wrong = new System.Collections.Generic.List<string>();
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var declared in new[] { true, false })
                {
                    var plan = Explain(sql, declared, CosmosDeclaredFactPlanningTests.Traversed, target);
                    var seen = new Infrastructure.PlannersSeen();
                    var sent = Sends(sql, declared, CosmosDeclaredFactPlanningTests.Traversed, target, seen);
                    var questions = seen.Planners.Sum(p => Adapter.Rel.Convert.CosmosFilterCorrelateRule.Work(p).Questions);
                    TestContext.Current.TestOutputHelper?.WriteLine($"{statement} {target} declared {declared}: {sent}; {questions} questions");
                    if (plan.Contains("ClrCursorUncollect(passthrough=", StringComparison.Ordinal) == false || plan.Contains("CosmosUnnest", StringComparison.Ordinal))
                        wrong.Add($"{statement} {target} declared {declared} plans no merged traversal: {plan}");
                    if (sent != (declared ? declaredSends : undeclaredSends) || questions != 0)
                        wrong.Add($"{statement} {target} declared {declared} sends {sent}, {questions} questions");
                }
            }

            wrong.Should().BeEmpty();
        }

        /// <summary>What <see cref="ATraversalCalcitesDecorrelationMergesAnswersAsCalcitesOwnPlan"/> runs over with nothing declared.</summary>
        static readonly string[] MergedDocuments =
        [
            .. CosmosDeclaredFactPlanningTests.TraversedDocuments,
            """{"id":"1","kind":"A","m":"1","body":"7","tags":["1","2"]}""",
            """{"id":"s3","kind":"A","m":"1","body":"7","tags":["1",null]}""",
            """{"id":"n1","kind":"A","m":"1","body":"7","tags":[1]}""",
            """{"id":"n2","kind":"A","m":"1","body":"7","tags":[2.5]}""",
            """{"id":"b1","kind":"A","m":"1","body":"7","tags":[true]}""",
            """{"id":"o1","kind":"A","m":"1","body":"7","tags":[{"a":1}]}""",
            """{"id":"o2","kind":"A","m":"1","body":"7","tags":[[1]]}""",
            """{"id":"n3","kind":"A","m":"1","body":"7","tags":[1,"1"]}""",
            """{"id":"n4","kind":"B","m":"2","body":"7","tags":[30,"x"]}""",
            """{"id":"w1","kind":"A","m":"1","body":"7","tags":{"a":"1"}}""",
            """{"id":"e1","kind":"A","m":"1","body":"7","tags":[]}""",
            """{"id":"e2","kind":"A","m":"1","body":"7"}""",
            """{"id":"e3","kind":"A","m":"1","body":"7","tags":null}""",
            """{"id":"e4","kind":"A","m":"1","body":"7","tags":"ab"}""",
            """{"id":"e5","kind":"A","m":"1","body":"7","tags":30}""",
        ];

        /// <summary>What <see cref="ATraversalCalcitesDecorrelationMergesAnswersAsCalcitesOwnPlan"/> runs over declared: those <see cref="CosmosDeclaredFactPlanningTests.Traversed"/> admits.</summary>
        static readonly string[] MergedDeclaredDocuments =
        [
            .. CosmosDeclaredFactPlanningTests.TraversedDocuments,
            """{"id":"1","kind":"A","m":"1","body":"7","tags":["1","2"]}""",
            """{"id":"s4","kind":"B","m":"1","body":"q","tags":["zz","1"]}""",
            """{"id":"e1","kind":"A","m":"1","body":"7","tags":[]}""",
        ];

        /// <summary>
        /// A traversal Calcite's decorrelation merges, through this connection, answers as Calcite's own plan of it does over
        /// each document alone, declared and not, under both targets: the same rows, or a raise of the same type. Calcite's
        /// plan is this connection's with the adapter's pushdown rules refused (<see cref="ExcludingPushdown"/>), each
        /// statement's checked to read the container whole and to merge the traversal, which shows the statement merges in
        /// both, since both share the decorrelation. Over the one document <paramref name="wideOver"/> marks, the statement
        /// reads a field of its row of seven fields or more that is not <c>Comparable</c>, and both plans answer <paramref
        /// name="wideRows"/> there (CALCITE-8026): <c>SELECT *</c> the partition key's <c>VARIANT</c> column, over a document
        /// holding a <c>category</c>, and wr the array, which its window copies with every other field, over a document
        /// <c>'1'</c> whose elements its cast reads.
        /// </summary>
        /// <remarks>
        /// The requests are answered over the documents as the service answers them (<see cref="Infrastructure.DocumentRequests"/>).
        /// fr0, u18a and wr are <see cref="CosmosDeclaredFactPlanningTests.BesideACorrelate"/>'s; j3n is left out, since over a
        /// document of kind <c>B</c> it reads only the documents its request returns (Chapter 14.2). Only fr0 and u18a, whose
        /// condition on the document is sent, plan otherwise than Calcite's plan; the rest plan alike until the merged form is
        /// bound, and then hold the binding to Calcite.
        /// </remarks>
        [Theory]
        [InlineData("fr0", null, null)]
        [InlineData("""SELECT c."id", u.t FROM items AS c, UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)""", null, null)]
        [InlineData("""SELECT COUNT(*) AS q FROM items AS c, UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)""", null, null)]
        [InlineData("""SELECT * FROM items AS c, UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)""", """{"id":"2","category":"a""", """{"id":"2","category":"a","kind":"B","m":"2","body":"7","tags":["2"]}, 2, null, null, a, 2""")]
        [InlineData("""SELECT c."id", u.t FROM items AS c LEFT JOIN UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t) ON TRUE""", null, null)]
        [InlineData("""SELECT c."id", u.t, u.o FROM items AS c, UNNEST(JSON_QUERY(c."DOC", '$.tags' RETURNING VARCHAR ARRAY)) WITH ORDINALITY AS u(t, o)""", null, null)]
        [InlineData("u18a", null, null)]
        [InlineData("wr", "\"tags\":[\"1\",\"2\"]", "1, 1, 1, 1")]
        public void ATraversalCalcitesDecorrelationMergesAnswersAsCalcitesOwnPlan(string statement, string? wideOver, string? wideRows)
        {
            var sql = statement.StartsWith("SELECT ", StringComparison.Ordinal) ? statement : CosmosDeclaredFactPlanningTests.BesideACorrelate(statement, "items");
            var wrong = new System.Collections.Generic.List<string>();
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var (schema, documents) in new (string? Schema, string[] Documents)[] { (CosmosDeclaredFactPlanningTests.Traversed, MergedDeclaredDocuments), (null, MergedDocuments) })
                {
                    // The oracle is one: every Cosmos operator in its plan is a scan beneath the way out, and it merges the
                    // traversal as the adapter's plan does.
                    var plan = Explain(sql, schema is not null, schema ?? Schema, target, new ExcludingPushdown());
                    var lines = plan.Split('\n').Select(l => l.Trim()).ToArray();
                    var pushed = lines.Where((l, i) => l.StartsWith("Cosmos", StringComparison.Ordinal) && l != "CosmosToClrCursorConverter"
                        && (l.StartsWith("CosmosTableScan(", StringComparison.Ordinal) && i > 0 && lines[i - 1] == "CosmosToClrCursorConverter") == false);
                    if (pushed.Any() || lines.Any(l => l.StartsWith("CosmosTableScan(", StringComparison.Ordinal)) == false || plan.Contains("ClrCursorUncollect(passthrough=", StringComparison.Ordinal) == false)
                    {
                        wrong.Add($"{target} declared {schema is not null}: Calcite's plan is not one that reads the container whole and merges the traversal: {plan}");
                        continue;
                    }

                    if (wideOver is not null && documents.Count(d => d.Contains(wideOver, StringComparison.Ordinal)) != 1)
                        wrong.Add($"{target} declared {schema is not null}: {wideOver} marks no one document");

                    foreach (var document in documents)
                    {
                        var adapter = Over(sql, document, schema, target, null);
                        var calcite = Over(sql, document, schema, target, new ExcludingPushdown());
                        TestContext.Current.TestOutputHelper?.WriteLine($"{target} declared {schema is not null} {document}: {Shown(adapter)} / Calcite {Shown(calcite)}");
                        if (wideOver is not null && document.Contains(wideOver, StringComparison.Ordinal))
                        {
                            if (Shown(adapter) != $"[{wideRows}]" || Shown(calcite) != $"[{wideRows}]")
                                wrong.Add($"{target} declared {schema is not null} over {document}: {Shown(adapter)} where both answer [{wideRows}], Calcite {Shown(calcite)}");
                        }
                        else if (adapter.Raised is not null || calcite.Raised is not null
                            ? adapter.Raised?.GetType() != calcite.Raised?.GetType()
                            : adapter.Rows!.SequenceEqual(calcite.Rows!) == false)
                        {
                            wrong.Add($"{target} declared {schema is not null} over {document}: {Shown(adapter)} where Calcite answers {Shown(calcite)}");
                        }
                    }
                }
            }

            wrong.Should().BeEmpty();
        }

        /// <summary>A traversal of the container's <c>tags</c>, each element a <c>VARCHAR</c>.</summary>
        const string TagsOf = "UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)";

        /// <summary>As <see cref="TagsOf"/>, with each element's place.</summary>
        const string TagsOfWithOrdinality = "UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) WITH ORDINALITY AS u(t, o)";

        /// <summary>A condition on the <c>id</c> Calcite plans as a sub-query, which keeps most of <see cref="MergedDocuments"/>.</summary>
        const string InAFewValues = "c.\"id\" IN (SELECT k.a FROM (VALUES ('1'), ('2'), ('n1'), ('n2'), ('n3'), ('n4'), ('b1'), ('o1'), ('o2'), ('w1'), ('d1'), ('e1'), ('e2')) AS k(a))";

        /// <summary>
        /// A statement whose request carries the array it traverses as a column answers as Calcite's own plan of it does over
        /// each document alone, declared and not, under both targets: the same rows, or a raise of the same type. The array is
        /// held as Calcite holds it (<c>CosmosJson.GetHeldList</c>), so an element that is not of the type named renders, or
        /// fails, where Calcite reads it.
        /// </summary>
        /// <remarks>
        /// Over an object where an array is, Calcite raises, and the request's guard, <c>(IS_ARRAY(c.tags) ? c.tags :
        /// null)</c>, reads null: there the statement answers as Calcite answers over the document without that property.
        /// Calcite's plan is this connection's with the adapter's pushdown rules refused (<see cref="ExcludingPushdown"/>),
        /// checked to read the container whole and to merge the traversal or keep its correlate as <paramref name="merges"/>
        /// says. The <c>LIKE</c> is sent to Azure as a traversal, which the evaluator does not answer.
        /// </remarks>
        [Theory]
        [InlineData("SELECT u.t FROM (SELECT c.\"DOC\" FROM items AS c) AS v, UNNEST(JSON_QUERY(v.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)", true)]
        [InlineData("WITH v AS (SELECT c.\"DOC\" FROM items AS c) SELECT u.t FROM v, UNNEST(JSON_QUERY(v.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)", true)]
        [InlineData("SELECT v.\"id\", u.t FROM (SELECT c.\"id\", c.\"DOC\" FROM items AS c) AS v, UNNEST(JSON_QUERY(v.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)", true)]
        [InlineData("SELECT v.\"id\", u.t FROM (SELECT DISTINCT c.\"id\", c.\"$.category\", c.\"DOC\" FROM items AS c) AS v, UNNEST(JSON_QUERY(v.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t)", true)]
        [InlineData("SELECT v.\"i\", COUNT(*) FROM (SELECT JSON_VALUE(c.\"DOC\", '$.id') AS \"i\", JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) AS \"a\" FROM items AS c) AS v, UNNEST(v.\"a\") AS u(t) GROUP BY v.\"i\"", true)]
        [InlineData("SELECT c.\"id\", u.o FROM items AS c, " + TagsOfWithOrdinality + " WHERE u.t = '30'", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c, " + TagsOfWithOrdinality + " WHERE u.o = 1", false)]
        [InlineData("SELECT c.\"id\", u.t, u.s FROM items AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY), JSON_QUERY(c.\"DOC\", '$.more' RETURNING VARCHAR ARRAY)) AS u(t, s) WHERE u.t = '30'", false)]
        [InlineData("SELECT c.\"id\" FROM items AS c WHERE EXISTS (SELECT 1 FROM " + TagsOfWithOrdinality + " WHERE u.o > 1)", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c CROSS JOIN " + TagsOf + " WHERE " + InAFewValues, true)]
        [InlineData("SELECT COUNT(*) FROM items AS c CROSS JOIN " + TagsOf + " WHERE " + InAFewValues, true)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c CROSS JOIN " + TagsOf + " WHERE c.\"id\" IN ('1', '2', 's3', 's4', 'n1', 'n2', 'n3', 'n4', 'b1', 'o1', 'o2', 'w1', 'w2', 'd1', 'e1', 'e2', 'e3', 'e4', 'e5', 'zz')", true)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c CROSS JOIN " + TagsOf + " WHERE u.t IN " + TwentyValues, true)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c, " + TagsOf + " WHERE u.t < 'b'", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c, " + TagsOf + " WHERE u.t > 'a'", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c, " + TagsOf + " WHERE UPPER(u.t) = '30'", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c, " + TagsOf + " WHERE CHAR_LENGTH(u.t) = 2", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c, " + TagsOf + " WHERE CAST(u.t AS INTEGER) = 30", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c, " + TagsOf + " WHERE u.t LIKE '%0'", false, true)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c LEFT JOIN " + TagsOf + " ON u.t = '30'", false)]
        [InlineData("SELECT c.\"id\", x.x FROM items AS c CROSS JOIN LATERAL (SELECT UPPER(u.t) AS x FROM " + TagsOf + ") AS x", false)]
        [InlineData("SELECT c.\"id\", x.t FROM items AS c CROSS JOIN LATERAL (SELECT u.t FROM " + TagsOf + " FETCH FIRST 1 ROWS ONLY) AS x", false)]
        [InlineData("SELECT c.\"id\", x.t FROM items AS c CROSS JOIN LATERAL (SELECT u.t FROM " + TagsOf + " WHERE JSON_VALUE(c.\"DOC\", '$.kind') = 'A') AS x", false)]
        [InlineData("SELECT c.\"id\", (SELECT COUNT(*) FROM " + TagsOf + ") AS q FROM items AS c", false)]
        [InlineData("SELECT c.\"id\", u.t FROM items AS c CROSS JOIN UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING INTEGER ARRAY)) AS u(t) WHERE " + InAFewValues, true)]
        [InlineData("SELECT c.\"id\", CAST(u.t AS VARCHAR) AS s FROM items AS c CROSS JOIN UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING DECIMAL(10, 2) ARRAY)) AS u(t) WHERE " + InAFewValues, true)]
        public void AnArrayTheRequestCarriesAsAColumnAnswersAsCalcitesOwnPlan(string sql, bool merges, bool emulatorAlone = false)
        {
            // Each document, and the same without the property that holds an object where the statement reads an array.
            (string Document, string? Without)[] undeclared =
            [
                .. MergedDocuments.Select(d => (d, d.Contains("\"tags\":{", StringComparison.Ordinal) ? d.Replace(",\"tags\":{\"a\":\"1\"}", "", StringComparison.Ordinal) : null)),
                ("""{"id":"d1","kind":"A","m":"1","body":"7","tags":[12.345]}""", null),
                ("""{"id":"w2","kind":"A","m":"1","body":"7","tags":["30"],"more":{"a":1}}""", sql.Contains("'$.more'", StringComparison.Ordinal) ? """{"id":"w2","kind":"A","m":"1","body":"7","tags":["30"]}""" : null),
            ];
            undeclared.Count(d => d.Without is not null && d.Without != d.Document).Should().Be(sql.Contains("'$.more'", StringComparison.Ordinal) ? 2 : 1, "the objects are found");

            var wrong = new System.Collections.Generic.List<string>();
            foreach (var target in emulatorAlone ? new[] { CosmosServiceTarget.Emulator } : [CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator])
            {
                foreach (var (schema, documents) in new (string? Schema, (string, string?)[] Documents)[] { (CosmosDeclaredFactPlanningTests.Traversed, [.. MergedDeclaredDocuments.Select(d => (d, (string?)null))]), (null, undeclared) })
                {
                    var plan = Explain(sql, schema is not null, schema ?? Schema, target, new ExcludingPushdown());
                    var lines = plan.Split('\n').Select(l => l.Trim()).ToArray();
                    var pushed = lines.Where((l, i) => l.StartsWith("Cosmos", StringComparison.Ordinal) && l != "CosmosToClrCursorConverter"
                        && (l.StartsWith("CosmosTableScan(", StringComparison.Ordinal) && i > 0 && lines[i - 1] == "CosmosToClrCursorConverter") == false);
                    if (pushed.Any() || lines.Any(l => l.StartsWith("CosmosTableScan(", StringComparison.Ordinal)) == false || plan.Contains("ClrCursorUncollect(passthrough=", StringComparison.Ordinal) != merges)
                        wrong.Add($"{target} declared {schema is not null}: Calcite's plan is not one that reads the container whole and {(merges ? "merges the traversal" : "keeps its correlate")}: {plan}");

                    var sent = Sends(sql, schema is not null, schema ?? Schema, target, null);
                    if (sent.Contains("(IS_ARRAY(c.tags) ? c.tags : null)", StringComparison.Ordinal) == false)
                        wrong.Add($"{target} declared {schema is not null}: the request carries no array as a column: {sent}");

                    foreach (var (document, without) in documents)
                    {
                        var adapter = Over(sql, document, schema, target, null);
                        var calcite = Over(sql, document, schema, target, new ExcludingPushdown());
                        TestContext.Current.TestOutputHelper?.WriteLine($"{target} declared {schema is not null} {document}: {Shown(adapter)} / Calcite {Shown(calcite)}");
                        if (without is not null)
                        {
                            if (calcite.Raised is not InvalidCastException)
                                wrong.Add($"{target} over {document}: Calcite does not raise over the object but answers {Shown(calcite)}");

                            calcite = Over(sql, without, schema, target, new ExcludingPushdown());
                        }

                        if (adapter.Raised is not null || calcite.Raised is not null
                            ? adapter.Raised?.GetType() != calcite.Raised?.GetType()
                            : adapter.Rows!.SequenceEqual(calcite.Rows!) == false)
                        {
                            wrong.Add($"{target} declared {schema is not null} over {document}: {Shown(adapter)} where Calcite answers {Shown(calcite)}");
                        }
                    }
                }
            }

            wrong.Should().BeEmpty();
        }

        /// <summary>
        /// Runs a statement through this connection over a container holding one document, declared <paramref name="schema"/>
        /// or nothing, on a target, each request answered as the service answers it, each planner given to <paramref
        /// name="bound"/>: its rows, each its columns as text, in order, or the innermost exception it raises. A request the
        /// evaluator refuses fails the test.
        /// </summary>
        static (System.Collections.Generic.List<string>? Rows, Exception? Raised) Over(string sql, string document, string? schema, CosmosServiceTarget target, java.util.function.Consumer? bound)
        {
            using var source = Open(schema, new ServiceExecutor([document], target), target);
            using var hook = bound is null ? null : org.apache.calcite.runtime.Hook.PLANNER.addThread(bound);
            try
            {
                using var connection = source.OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = sql.Replace(" items AS ", " \"items\" AS ");
                using var reader = command.ExecuteReader();
                var rows = new System.Collections.Generic.List<string>();
                while (reader.Read())
                    rows.Add(string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));

                return ([.. rows.Order(StringComparer.Ordinal)], null);
            }
            catch (Exception e) when (Infrastructure.DocumentRequests.IsRefusal(e) == false)
            {
                while (e.InnerException is Exception inner)
                    e = inner;

                return (null, e);
            }
        }

        static string Shown((System.Collections.Generic.List<string>? Rows, Exception? Raised) answer) =>
            answer.Raised is { } raised ? "raises " + raised.GetType().Name + ": " + raised.Message : "[" + string.Join("; ", answer.Rows!) + "]";

        /// <summary>
        /// Refuses the adapter's pushdown rules on each planner the host makes, as <see cref="CosmosDifferentialTests"/>'
        /// oracle refuses them (<see cref="CosmosDifferentialTests.IsPushdown"/>), so the plan reads the container whole and
        /// computes everything in process: Calcite's own plan, after the same decorrelation.
        /// </summary>
        sealed class ExcludingPushdown : java.util.function.Consumer
        {

            readonly java.util.regex.Pattern _rules = java.util.regex.Pattern.compile(string.Join("|",
                CosmosRules.GetRules(CosmosConvention.Create(new CosmosContainerMetadata("items", ["/category"]))).Where(CosmosDifferentialTests.IsPushdown).Select(r => java.util.regex.Pattern.quote(r.ToString()))));

            public void accept(object o)
            {
                if (o is org.apache.calcite.plan.RelOptPlanner planner)
                    planner.setRuleDescExclusionFilter(_rules);
            }

            public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        }

        /// <summary>
        /// The statements of <see cref="CosmosDeclaredFactPlanningTests.AStackOfWheresOverATraversalIsReadOnceWithinABound"/>
        /// plan through this connection, declared and not, under both targets, with the correlate rule working the statement's
        /// answer out at most once on each planner and running the planner's rules over members no more times, over all its
        /// planners, than the bound given.
        /// </summary>
        [Theory]
        [InlineData("dp", 10, 64)]
        [InlineData("dn", 8, 160)]
        public void AStackOfWheresOverATraversalIsReadOnceWithinABound(string family, int depth, int bound)
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var declared in new[] { true, false })
                {
                    var seen = new Infrastructure.PlannersSeen();
                    Explain(CosmosDeclaredFactPlanningTests.Stacked(family, depth, "items"), declared, CosmosDeclaredFactPlanningTests.Traversed, target, seen).Should().NotBeEmpty();
                    var work = seen.Planners.Select(Adapter.Rel.Convert.CosmosFilterCorrelateRule.Work).ToList();
                    work.Should().OnlyContain(w => w.Times <= 1, $"{family}{depth} {target} declared {declared}");
                    work.Sum(w => w.Carries).Should().BeLessThanOrEqualTo(bound, $"{family}{depth} {target} declared {declared}");
                }
            }
        }

        /// <summary>
        /// The statements <see
        /// cref="CosmosDeclaredFactPlanningTests.AWhereOverATraversalSendsItsConditionsOnTheDocumentWhereNothingItNewlyEvaluatesCanFail"/>
        /// pins through this connection, whose Calcite moves a <c>WHERE</c>'s conjuncts of the document by its own rules before
        /// the planner registers the statement: each sends what that decorrelation leaves it, and the correlate rule asks the
        /// facts graph nothing, declared and not, under both targets. fr0's, j3n's and w13's traversal, and ws1k's of
        /// <c>more</c>, hold no condition on the element alone, so each merges and is computed in process, its request reading
        /// whole documents filtered by the conditions on the document moved beneath it, while frkk's, fruu's and ws1k's of
        /// <c>tags</c> keep their correlate: each plan is checked for the array its merged traversal reads and for whether a
        /// correlate stays.
        /// </summary>
        [Theory]
        [InlineData("fr0", "Traversed", "tags", false,
            MergedRequest + " WHERE (c.kind = @p0) | @p0=A",
            MergedRequest + " WHERE (c.kind = @p0) | @p0=A")]
        [InlineData("frkk", "Traversed", null, true,
            "nothing",
            "nothing")]
        [InlineData("fruu", "Traversed", null, true,
            "SELECT VALUE { \"DOC\": c, \"id\": c.id } FROM items c WHERE (c.kind = @p0) | @p0=A",
            "SELECT VALUE { \"DOC\": c, \"id\": c.id } FROM items c WHERE (c.kind = @p0) | @p0=A")]
        [InlineData("ws1k", "TwoTraversals", "more", true,
            "SELECT VALUE { \"DOC\": c, \"id\": c.id } FROM items c WHERE ((c.kind = @p0) AND (c.n > @p1)) | @p0=A, @p1=50",
            "SELECT VALUE { \"DOC\": c, \"id\": c.id, \"$f5\": (IS_ARRAY(c.tags) ? c.tags : null) } FROM items c WHERE ((c.kind = @p0) AND IS_DEFINED(c.body) AND (NOT IS_NUMBER(c.body) OR (c.body = @p1)) AND (c.n > @p2)) | @p0=A, @p1=7, @p2=50")]
        [InlineData("j3n", "Traversed", "tags", false,
            MergedRequest + " WHERE (c.kind = @p0) | @p0=A",
            MergedRequest + " WHERE ((c.kind = @p0) AND IS_DEFINED(c.body) AND (NOT IS_NUMBER(c.body) OR (c.body = @p1))) | @p0=A, @p1=7")]
        [InlineData("w13", "Traversed", "tags", false,
            MergedRequest + " WHERE (c.kind = @p0) | @p0=B",
            MergedRequest + " WHERE (c.kind = @p0) | @p0=B")]
        public void AWhereOverATraversalSendsWhatCalcitesDecorrelationLeavesAndTheCorrelateRuleAsksNothing(string name, string schema, string? merges, bool correlates, string declaredSends, string undeclaredSends)
        {
            var sql = CosmosDeclaredFactPlanningTests.BesideACorrelate(name, "items");
            var declaration = schema == "TwoTraversals" ? CosmosDeclaredFactPlanningTests.TwoTraversals : CosmosDeclaredFactPlanningTests.Traversed;
            var wrong = new System.Collections.Generic.List<string>();
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var declared in new[] { true, false })
                {
                    var plan = Explain(sql, declared, declaration, target);
                    var seen = new Infrastructure.PlannersSeen();
                    var sent = Sends(sql, declared, declaration, target, seen);
                    var questions = seen.Planners.Sum(p => Adapter.Rel.Convert.CosmosFilterCorrelateRule.Work(p).Questions);
                    TestContext.Current.TestOutputHelper?.WriteLine($"{name} {target} declared {declared}: {sent}; {questions} questions");
                    var lines = plan.Split('\n');
                    var merged = lines.Where((line, i) => i > 0 && lines[i - 1].Contains("ClrCursorUncollect(passthrough=", StringComparison.Ordinal)).ToList();
                    if (merges is null ? merged.Count != 0 : merged.Count != 1 || merged[0].Contains($"'$.{merges}'", StringComparison.Ordinal) == false)
                        wrong.Add($"{name} {target} declared {declared} should merge {(merges is null ? "no traversal" : "the traversal of " + merges + " alone")}: {plan}");
                    if (plan.Contains("ClrCursorCorrelate", StringComparison.Ordinal) != correlates)
                        wrong.Add($"{name} {target} declared {declared} {(correlates ? "keeps no correlate" : "keeps a correlate")}: {plan}");
                    if (sent != (declared ? declaredSends : undeclaredSends) || questions != 0)
                        wrong.Add($"{name} {target} declared {declared} sends {sent}, {questions} questions");
                }
            }

            wrong.Should().BeEmpty();
        }

        /// <summary>
        /// Through this connection, a traversal whose condition on its element stands alone keeps its correlate, which is
        /// converted and sent as a traversal with that condition beside it: ek1, beside a condition on the document; e1, alone;
        /// and rd5, beside a condition on both, kept in process; the correlate rule asks nothing. Declared and not, under both
        /// targets. These pin requests, not Calcite's answers: over an element that is no string, and over an object where the
        /// array is, the service answers where Calcite's traversal raises (<c>TODO.md</c>, <i>A traversal the README's
        /// connection pushes compares an element Calcite's traversal fails on</i>).
        /// </summary>
        [Theory]
        [InlineData("ek1", "SELECT VALUE { \"id\": c.id, \"$f5\": (IS_ARRAY(c.tags) ? c.tags : null), \"EXPR$0\": t0 } FROM items c JOIN t0 IN c.tags WHERE ((c.kind = @p0) AND (t0 = @p1)) | @p0=A, @p1=1")]
        [InlineData("e1", "SELECT VALUE { \"id\": c.id, \"$f5\": (IS_ARRAY(c.tags) ? c.tags : null), \"EXPR$0\": t0 } FROM items c JOIN t0 IN c.tags WHERE (t0 = @p0) | @p0=1")]
        [InlineData("rd5", "SELECT VALUE { \"DOC\": c, \"id\": c.id, \"$f5\": (IS_ARRAY(c.tags) ? c.tags : null), \"EXPR$0\": t0 } FROM items c JOIN t0 IN c.tags WHERE ((c.kind = @p0) AND ((NOT IS_DEFINED(t0) OR IS_NULL(t0)) OR (t0 = @p1))) | @p0=A, @p1=1")]
        public void ATraversalWhoseConditionOnItsElementStandsAloneIsSentAsATraversal(string name, string sends)
        {
            var sql = CosmosDeclaredFactPlanningTests.BesideACorrelate(name, "items");
            var wrong = new System.Collections.Generic.List<string>();
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var declared in new[] { true, false })
                {
                    var plan = Explain(sql, declared, CosmosDeclaredFactPlanningTests.Traversed, target);
                    var seen = new Infrastructure.PlannersSeen();
                    var sent = Sends(sql, declared, CosmosDeclaredFactPlanningTests.Traversed, target, seen);
                    var questions = seen.Planners.Sum(p => Adapter.Rel.Convert.CosmosFilterCorrelateRule.Work(p).Questions);
                    TestContext.Current.TestOutputHelper?.WriteLine($"{name} {target} declared {declared}: {sent}; {questions} questions");
                    if (plan.Contains("CosmosUnnest", StringComparison.Ordinal) == false || plan.Contains("passthrough", StringComparison.Ordinal))
                        wrong.Add($"{name} {target} declared {declared} plans no converted correlate: {plan}");
                    if (sent != sends || questions != 0)
                        wrong.Add($"{name} {target} declared {declared} sends {sent}, {questions} questions");
                }
            }

            wrong.Should().BeEmpty();
        }

        /// <summary>
        /// A traversal through this connection, over a document the condition kept in process drops whose array the traversal
        /// reads holds a number or a boolean: no row, as Calcite answers; and over one that condition keeps, the row. ws1k
        /// traverses a view, and its condition casts <c>body</c>; the other traverses the container beneath a case fold.
        /// </summary>
        /// <remarks>
        /// The host's trimmer leaves the array the traversal reads in the projection beneath that condition, and the split
        /// over the projection, in ws1k, or the residual projection, beneath the case fold, selects it for every row the
        /// service sends, where Calcite reads it only for the rows the condition keeps. It is held as Calcite holds it
        /// (<c>CosmosJson.GetHeldList</c>), so an element of another kind in a document the condition drops is not refused. The
        /// stub serves each document as the statement's select list selects it, whatever its <c>WHERE</c>.
        /// </remarks>
        [Theory]
        [InlineData("ws1k", """{ "id": "x1", "kind": "A", "body": "8", "n": 60, "tags": [1], "more": ["x"] }""", null)]
        [InlineData("ws1k", """{ "id": "x1", "kind": "A", "body": "8", "n": 60, "tags": [true], "more": ["x"] }""", null)]
        [InlineData("ws1k", """{ "id": "x1", "kind": "A", "body": "7", "n": 60, "tags": ["1"], "more": ["x"] }""", "x1")]
        [InlineData("fold", """{ "id": "x1", "name": "steel2", "tags": [1] }""", null)]
        [InlineData("fold", """{ "id": "x1", "name": "steel2", "tags": [true] }""", null)]
        [InlineData("fold", """{ "id": "x1", "name": "steel", "tags": ["1"] }""", "x1")]
        public void AnArrayATraversalReadsBeneathAConditionKeptInProcessAnswersAsCalcite(string name, string document, string? row)
        {
            var sql = name == "ws1k"
                ? CosmosDeclaredFactPlanningTests.BesideACorrelate("ws1k", "items")
                : "SELECT c.\"id\" FROM items AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t) WHERE u.t IS NOT NULL AND INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Steel'";

            Answer(sql, new Rel.Convert.CosmosToClrCursorConverterTests.SelectingExecutor(document))
                .Should().Equal(row is null ? Array.Empty<string>() : new[] { row }, "Calcite answers so over {0}", document);
        }

        /// <summary>
        /// An item of a map a view reads, in the view or in a second view over the first's map column across a filter, beside
        /// a condition kept in process, answers through this connection as Calcite's own does over the same documents, on
        /// either target: a <c>MAP&lt;VARCHAR, VARCHAR&gt;</c> reads the stored 5 as '5', so <c>{"x":{"a":5}}</c> is kept, as
        /// is each document whose name the case fold keeps.
        /// </summary>
        /// <remarks>
        /// Bound to the member's path, <c>c.x.a</c>, the view's item column was read through its field as the value stored
        /// there, and the split over the view registered a half holding <c>IS_DEFINED(c.name) OR c.x.a = "5"</c>, false
        /// over <c>{"x":{"a":5}}</c>. Written beneath the view the half reads the item of the map, which the filter rule does
        /// not translate, so it was a filter Calcite evaluates holding the service's form, and the statement failed to
        /// implement. The stub answers each request over the documents as the service does on the target, its <c>WHERE</c>
        /// evaluated on each (<c>Infrastructure.DocumentRequests</c>).
        /// </remarks>
        [Theory]
        [InlineData(ItemOfAMapInAView, CosmosServiceTarget.Azure)]
        [InlineData(ItemOfAMapInAView, CosmosServiceTarget.Emulator)]
        [InlineData(ItemOfAMapInASecondView, CosmosServiceTarget.Azure)]
        [InlineData(ItemOfAMapInASecondView, CosmosServiceTarget.Emulator)]
        public void AnItemOfAMapAViewReadsAnswersAsCalciteBesideAConditionKeptInProcess(string sql, CosmosServiceTarget target)
        {
            string[] documents =
            [
                """{ "id": "x1", "k": "a", "x": { "a": 5 } }""",
                """{ "id": "x2", "k": "a", "x": { "a": "5" } }""",
                """{ "id": "x3", "k": "a", "x": { "a": "z" } }""",
                """{ "id": "x4", "k": "a", "x": { "a": "z" }, "name": "steel" }""",
                """{ "id": "x5", "k": "a", "name": "steel" }""",
                """{ "id": "x6", "k": "a" }""",
                """{ "id": "x7", "k": "a", "x": { "a": 5.5 } }""",
            ];

            // Calcite's own answer: the same statement over the same documents written as a VALUES list, which no rule of the
            // adapter reads.
            static string Row(string document)
            {
                using var parsed = JsonDocument.Parse(document);
                return $"('{parsed.RootElement.GetProperty("id").GetString()}', '{document}')";
            }

            var calcite = Answer(sql.Replace(" items AS c", $" (VALUES {string.Join(", ", documents.Select(Row))}) AS c(\"id\", \"DOC\")"), new NoExecutor());
            calcite.Should().BeEquivalentTo(["x1", "x2", "x4", "x5"], "Calcite reads the stored 5 as '5' and keeps each name the case fold keeps");

            Answer(sql, new ServiceExecutor(documents, target), target).Should().BeEquivalentTo(calcite, "the adapter answers as Calcite does");
        }

        /// <summary>A view holding an item of a map, filtered on it beside a case fold.</summary>
        const string ItemOfAMapInAView =
            "SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, VARCHAR>)['a'] AS \"e\" FROM items AS c) AS t "
            + "WHERE t.\"e\" = '5' OR INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'";

        /// <summary>A second view holding an item of the first's map column across a filter, filtered on it beside a case fold.</summary>
        const string ItemOfAMapInASecondView =
            "SELECT u.\"id\" FROM (SELECT t.\"id\", t.\"DOC\", t.\"m\"['a'] AS \"e\" FROM (SELECT c.\"id\", c.\"DOC\", JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, VARCHAR>) AS \"m\" FROM items AS c) AS t "
            + "WHERE JSON_VALUE(t.\"DOC\", '$.k') = 'a') AS u WHERE u.\"e\" = '5' OR INITCAP(JSON_VALUE(u.\"DOC\", '$.name')) = 'Steel'";

        /// <summary>
        /// A condition holding the service's form is never left to Calcite, which has no body for it, through this connection,
        /// on either target: a by-id lookup through a view beside a conjunct the split only weakens implements, nothing Calcite
        /// evaluates holding a type test; and a stack of three filtered views beneath a case fold answers as Calcite's own
        /// does over the same documents.
        /// </summary>
        /// <remarks>
        /// The host's filter merge folds the split's residual and the half it sent into one condition, which its converter
        /// rules make a filter Calcite evaluates over the statement beneath, and where what is pushed already brings the
        /// estimate to one row that plan and the residual over the half cost the same rows, which is all Volcano compares; and
        /// the point read's split lifted the merged weakening above the view. Either way the plan chosen held
        /// <c>IS_DEFINED</c> in a calculation Calcite evaluates and failed to implement over every document, where the
        /// residual alone answers. The cost model charges such a filter now (<c>CosmosRelMetadataQuery</c>), and the point
        /// read's split lifts none. Calcite's own answer is the same statement over the documents written as a
        /// <c>VALUES</c> list, which no rule of the adapter reads.
        /// </remarks>
        [Theory]
        [InlineData(ByIdThroughAView + "CAST(JSON_VALUE(t.\"DOC\", '$.s') AS INTEGER) = 5", null, CosmosServiceTarget.Azure)]
        [InlineData(ByIdThroughAView + "CAST(JSON_VALUE(t.\"DOC\", '$.s') AS INTEGER) = 5", null, CosmosServiceTarget.Emulator)]
        [InlineData(ByIdThroughAView + "JSON_VALUE(t.\"DOC\", '$.n' RETURNING DOUBLE) * 2 > 5", null, CosmosServiceTarget.Azure)]
        [InlineData(ByIdThroughAView + "UPPER(JSON_VALUE(t.\"DOC\", '$.name')) = 'STEEL'", null, CosmosServiceTarget.Azure)]
        [InlineData(ByIdThroughAView + "UPPER(JSON_VALUE(t.\"DOC\", '$.name')) = 'STEEL'", null, CosmosServiceTarget.Emulator)]
        [InlineData(ByIdThroughAView + "(INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' OR JSON_VALUE(t.\"DOC\", '$.k') = 'a')", null, CosmosServiceTarget.Azure)]
        [InlineData(ByIdThroughAView + "INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' ORDER BY t.\"id\"", null, CosmosServiceTarget.Emulator)]
        [InlineData(ThreeFilteredViews, "CAST(JSON_VALUE(t.\"DOC\", '$.s') AS INTEGER) = 5", CosmosServiceTarget.Azure)]
        [InlineData(ThreeFilteredViews, "CAST(JSON_VALUE(t.\"DOC\", '$.s') AS INTEGER) = 5", CosmosServiceTarget.Emulator)]
        [InlineData(ThreeFilteredViews, "INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' AND JSON_VALUE(t.\"DOC\", '$.s') = '5'", CosmosServiceTarget.Azure)]
        [InlineData(ThreeFilteredViews, "INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' AND JSON_VALUE(t.\"DOC\", '$.s') = '5'", CosmosServiceTarget.Emulator)]
        public void AConditionHoldingTheServicesFormIsNeverLeftToCalcite(string sql, string? middle, CosmosServiceTarget target)
        {
            if (middle is not null)
                sql = string.Format(System.Globalization.CultureInfo.InvariantCulture, sql, middle);

            var plan = Explain(sql, declared: false, target: target);
            plan.Split('\n').Where(line => line.TrimStart().StartsWith("ClrCursor", StringComparison.Ordinal))
                .Should().NotContain(line => line.Contains("IS_DEFINED(", StringComparison.Ordinal), "Calcite has no body for the service's form: {0}", plan);

            if (middle is null)
            {
                Sends(sql, false, Schema, target, null).Should().NotBe("nothing", "the statement implements: {0}", plan);
                return;
            }

            string[] documents =
            [
                """{ "id": "d1", "k": "a", "s": "5", "name": "steel", "region": "steel" }""",
                """{ "id": "d2", "k": "a", "s": 5, "name": "Steel", "region": "Steel" }""",
                """{ "id": "d3", "k": "a", "s": "7", "name": "steel", "region": "steel" }""",
                """{ "id": "d4", "k": "b", "s": "5", "name": "steel", "region": "steel" }""",
                """{ "id": "d5", "k": "a", "name": "steel", "region": "steel" }""",
                """{ "id": "d6", "k": "a", "s": "5", "name": "zinc", "region": "STEEL" }""",
                """{ "id": "d7", "k": "a", "s": "5", "name": "steel", "region": "north" }""",
            ];

            var calcite = Answer(sql.Replace(" items AS c", $" (VALUES {string.Join(", ", documents.Select(ValuesRow))}) AS c(\"id\", \"DOC\")"), new NoExecutor());
            calcite.Should().NotBeEmpty("the documents are chosen so that the stack keeps some");

            Answer(sql, new ServiceExecutor(documents, target), target).Should().BeEquivalentTo(calcite, "the adapter answers as Calcite does: {0}", plan);
        }

        /// <summary>A by-id lookup through a view projecting the partition key's column, beside the conjunct that follows.</summary>
        const string ByIdThroughAView =
            "SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", c.\"$.category\" AS \"cat\" FROM items AS c) AS t WHERE t.\"id\" = 'r014' AND t.\"cat\" = 'bikes' AND ";

        /// <summary>Three filtered views, the middle one's condition given, beneath a case fold.</summary>
        const string ThreeFilteredViews =
            "SELECT u.\"id\" FROM (SELECT * FROM (SELECT c.\"id\", c.\"DOC\" FROM items AS c WHERE JSON_VALUE(c.\"DOC\", '$.k') = 'a') AS t WHERE {0}) AS u "
            + "WHERE INITCAP(JSON_VALUE(u.\"DOC\", '$.region')) = 'Steel'";

        /// <summary>
        /// A stack of four or five filtered views beneath a case fold, each view computing a column or none, answers
        /// through this connection as Calcite's own does over the same documents, on either target.
        /// </summary>
        /// <remarks>
        /// In the plan chosen a host's filter merge put the case fold's weakening back beside the last view's equality
        /// and the fold, in a calculation Calcite evaluates over the statement holding the rest, which failed to implement
        /// over every document; three levels planned. The cost model charges such a filter now
        /// (<c>CosmosRelMetadataQuery</c>), as <see cref="AConditionHoldingTheServicesFormIsNeverLeftToCalcite"/> holds of
        /// three. Calcite's own answer is the same statement over the documents written as a <c>VALUES</c> list, which no
        /// rule of the adapter reads.
        /// </remarks>
        [Theory]
        [InlineData(4, false, CosmosServiceTarget.Azure)]
        [InlineData(4, false, CosmosServiceTarget.Emulator)]
        [InlineData(4, true, CosmosServiceTarget.Azure)]
        [InlineData(5, false, CosmosServiceTarget.Emulator)]
        [InlineData(5, true, CosmosServiceTarget.Azure)]
        [InlineData(5, true, CosmosServiceTarget.Emulator)]
        public void AStackOfFourOrFiveFilteredViewsBeneathACaseFoldAnswersAsCalcite(int levels, bool computed, CosmosServiceTarget target)
        {
            // From the innermost out: view n reads view n - 1 and is filtered on its own path k<n>, computing UPPER of it.
            var sql = "SELECT c.\"id\", c.\"DOC\" FROM items AS c";
            for (var n = 1; n <= levels; n++)
                sql = $"SELECT v{n}.\"id\", v{n}.\"DOC\"{(computed ? $", UPPER(JSON_VALUE(v{n}.\"DOC\", '$.k{n}')) AS \"u{n}\"" : "")} FROM ({sql}) AS v{n} "
                    + $"WHERE JSON_VALUE(v{n}.\"DOC\", '$.k{n}') = 'a'";
            sql = $"SELECT q.\"id\" FROM ({sql}) AS q WHERE INITCAP(JSON_VALUE(q.\"DOC\", '$.name')) = 'Steel'";

            string[] documents =
            [
                """{ "id": "s1", "k1": "a", "k2": "a", "k3": "a", "k4": "a", "k5": "a", "name": "steel" }""",
                """{ "id": "s2", "k1": "a", "k2": "a", "k3": "a", "k4": "a", "k5": "a", "name": "Steel" }""",
                """{ "id": "s3", "k1": "a", "k2": "a", "k3": "b", "k4": "a", "k5": "a", "name": "steel" }""",
                """{ "id": "s4", "k1": "a", "k2": "a", "k3": "a", "k4": "a", "k5": "a", "name": "zinc" }""",
                """{ "id": "s5", "k1": "a", "k2": "a", "k3": "a", "k4": "a", "name": "STEEL" }""",
                """{ "id": "s6", "k1": "a", "k2": "a", "k3": "a", "k4": "a", "k5": "a" }""",
            ];

            var calcite = Answer(sql.Replace(" items AS c", $" (VALUES {string.Join(", ", documents.Select(ValuesRow))}) AS c(\"id\", \"DOC\")"), new NoExecutor());
            calcite.Should().HaveCount(levels == 4 ? 3 : 2, "the stack and the fold keep some of the documents");

            Answer(sql, new ServiceExecutor(documents, target), target).Should().BeEquivalentTo(calcite, "the adapter answers as Calcite does: {0}", sql);
        }

        /// <summary>
        /// A view carrying the document beside a column Calcite computes, beneath a condition kept in process over the
        /// document, reads through this connection the id and the texts the statement needs, as <c>main</c> does, not the
        /// document, on either target, and answers as Calcite's own does over the same documents: the wire weighs the
        /// column the view's projection passes the document through as the document, whatever the column is called.
        /// </summary>
        /// <remarks>
        /// <c>CosmosToClrCursorConverter</c> weighed the document by its column's name, and a projection the split pushes
        /// names its columns <c>$f0</c>, <c>$f1</c>: the document under <c>$f1</c> counted as one value, so the plan
        /// reading it whole tied with the one reading the path, or was narrower than the one reading two, and was taken,
        /// sending <c>SELECT VALUE { "$f0": c.id, "$f1": c, … }</c> under the same <c>WHERE</c>. It reads the column's
        /// reading off what the projection binds now. Calcite's own answer is the same statement over the documents written
        /// as a <c>VALUES</c> list, which no rule of the adapter reads.
        /// </remarks>
        [Theory]
        [InlineData(DocumentBesideAComputedColumn + "INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'",
            """SELECT VALUE { "$f0": c.id, "$f1": (IS_PRIMITIVE(c.n) ? c.n : null), "$f2": (IS_PRIMITIVE(c.name) ? c.name : null) } FROM items c WHERE IS_DEFINED(c.name)""",
            CosmosServiceTarget.Azure)]
        [InlineData(DocumentBesideAComputedColumn + "INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'",
            """SELECT VALUE { "$f0": c.id, "$f1": (IS_PRIMITIVE(c.n) ? c.n : null), "$f2": (IS_PRIMITIVE(c.name) ? c.name : null) } FROM items c WHERE IS_DEFINED(c.name)""",
            CosmosServiceTarget.Emulator)]
        [InlineData(DocumentBesideAComputedColumn + "INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' AND UPPER(JSON_VALUE(t.\"DOC\", '$.region')) = 'NORTH'",
            """SELECT VALUE { "$f0": c.id, "$f1": (IS_PRIMITIVE(c.n) ? c.n : null), "$f2": (IS_PRIMITIVE(c.name) ? c.name : null), "$f3": (IS_PRIMITIVE(c.region) ? c.region : null) } FROM items c WHERE (IS_DEFINED(c.name) AND IS_DEFINED(c.region))""",
            CosmosServiceTarget.Azure)]
        [InlineData("SELECT t.\"id\", t.\"ci\" FROM (SELECT c.\"id\", c.\"DOC\" AS \"D\", CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER) AS \"ci\" FROM items AS c) AS t WHERE INITCAP(JSON_VALUE(t.\"D\", '$.name')) = 'Steel'",
            """SELECT VALUE { "$f0": c.id, "$f1": (IS_PRIMITIVE(c.n) ? c.n : null), "$f2": (IS_PRIMITIVE(c.name) ? c.name : null) } FROM items c WHERE IS_DEFINED(c.name)""",
            CosmosServiceTarget.Emulator)]
        public void AViewCarryingTheDocumentBesideAComputedColumnReadsTheTextsAConditionKeptInProcessNeeds(string sql, string sends, CosmosServiceTarget target)
        {
            Sends(sql, declared: false, Schema, target, null).Should().Be(sends, "the document under another name is weighed as the document");

            string[] documents =
            [
                """{ "id": "a", "name": "steel", "n": "5", "region": "north" }""",
                """{ "id": "b", "name": "zinc", "n": "7", "region": "north" }""",
                """{ "id": "c", "name": "Steel", "n": "1", "region": "south" }""",
                """{ "id": "d", "n": "2", "region": "north" }""",
                """{ "id": "e", "name": "STEEL", "region": "North" }""",
            ];

            var calcite = Answer(sql.Replace(" items AS c", $" (VALUES {string.Join(", ", documents.Select(ValuesRow))}) AS c(\"id\", \"DOC\")"), new NoExecutor());
            calcite.Should().NotBeEmpty("the documents are chosen so that the condition keeps some");

            Answer(sql, new ServiceExecutor(documents, target), target).Should().BeEquivalentTo(calcite, "the adapter answers as Calcite does: {0}", sql);
        }

        /// <summary>A view carrying the id, the document and a column Calcite computes, beneath the condition that follows.</summary>
        const string DocumentBesideAComputedColumn =
            "SELECT t.\"id\", t.\"ci\" FROM (SELECT c.\"id\", c.\"DOC\", CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER) AS \"ci\" FROM items AS c) AS t WHERE ";

        /// <summary>A document as a row of a <c>VALUES</c> list: its id and its text.</summary>
        static string ValuesRow(string document)
        {
            using var parsed = JsonDocument.Parse(document);
            return $"('{parsed.RootElement.GetProperty("id").GetString()}', '{document}')";
        }

        /// <summary>
        /// A condition kept in process that reads a typed accessor of the document able to refuse a value only under a
        /// branch Calcite does not take for every row, over a view carrying the document beside a column Calcite computes
        /// or over the container, answers through this connection as Calcite's own does over the same documents, declared
        /// or not, on either target.
        /// </summary>
        /// <remarks>
        /// <c>CosmosProjectResidualRule</c> carried every path such a condition reads as a column beneath it, a
        /// <c>RETURNING INTEGER</c> under a <c>CASE</c>'s branch or a later operand of <c>COALESCE</c> among them, so the
        /// reader refused 5.5 or 3000000000 at <c>n</c> for every row the service sent, where Calcite computes the reading
        /// only for the rows that reach it and answers. Once the wire weighed the document a view passes through as the
        /// document, that plan was the cheapest over the view. A path whose typed reading can refuse is not carried now,
        /// and the condition reads it from the document. Calcite's own answer is the same statement over the documents
        /// written as a <c>VALUES</c> list, which no rule of the adapter reads.
        /// </remarks>
        [Theory]
        [InlineData(UpperRegionBesideTheDocument + "CASE WHEN t.\"ur\" = 'STEEL' THEN JSON_VALUE(t.\"DOC\", '$.n' RETURNING INTEGER) > 2 ELSE INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Zinc' END", true, CosmosServiceTarget.Azure)]
        [InlineData(UpperRegionBesideTheDocument + "CASE WHEN t.\"ur\" = 'STEEL' THEN JSON_VALUE(t.\"DOC\", '$.n' RETURNING INTEGER) > 2 ELSE INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Zinc' END", false, CosmosServiceTarget.Emulator)]
        [InlineData(UpperRegionBesideTheDocument + "COALESCE(CASE WHEN t.\"ur\" <> 'STEEL' THEN 'x' END, CAST(JSON_VALUE(t.\"DOC\", '$.n' RETURNING INTEGER) AS VARCHAR)) = '3'", false, CosmosServiceTarget.Azure)]
        [InlineData(DateBesideTheDocument + "CASE WHEN INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' THEN JSON_VALUE(t.\"DOC\", '$.n' RETURNING INTEGER) > 2 ELSE t.\"cd\" > DATE '2024-02-01' END", false, CosmosServiceTarget.Azure)]
        [InlineData(DateBesideTheDocument + "CASE WHEN INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' THEN JSON_VALUE(t.\"DOC\", '$.n' RETURNING INTEGER) > 2 ELSE t.\"cd\" > DATE '2024-02-01' END", true, CosmosServiceTarget.Emulator)]
        [InlineData(DateBesideTheDocument + "t.\"cd\" > DATE '2024-02-01' AND CASE WHEN INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' THEN JSON_VALUE(t.\"DOC\", '$.n' RETURNING INTEGER) > 2 ELSE TRUE END", false, CosmosServiceTarget.Emulator)]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" AS \"D\", JSON_VALUE(c.\"DOC\", '$.region') AS \"rg\" FROM items AS c) AS t WHERE CASE WHEN INITCAP(t.\"rg\") = 'Steel' THEN JSON_VALUE(t.\"D\", '$.n' RETURNING INTEGER) > 2 ELSE INITCAP(JSON_VALUE(t.\"D\", '$.name')) = 'Zinc' END", true, CosmosServiceTarget.Azure)]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.region') AS \"r\" FROM items AS c WHERE CASE WHEN INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Steel' THEN UPPER(CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) AS VARCHAR)) = JSON_VALUE(c.\"DOC\", '$.s') ELSE FALSE END", false, CosmosServiceTarget.Azure)]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.region') AS \"r\" FROM items AS c WHERE CASE WHEN INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Steel' THEN UPPER(CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) AS VARCHAR)) = JSON_VALUE(c.\"DOC\", '$.s') ELSE FALSE END", true, CosmosServiceTarget.Emulator)]
        public void AReadingThatCanRefuseUnderABranchCalciteDoesNotTakeAnswersAsCalcite(string sql, bool declared, CosmosServiceTarget target)
        {
            string[] documents =
            [
                """{ "id": "a", "name": "Zinc", "n": 5.5, "region": "north", "d": "2024-01-15", "s": "5" }""",
                """{ "id": "b", "name": "zinc", "n": 3000000000, "region": "south", "d": "2024-03-01", "s": "3" }""",
                """{ "id": "c", "name": "steel", "n": 3, "region": "steel", "d": "2024-01-01", "s": "3" }""",
                """{ "id": "d", "name": "Steel", "n": 1, "region": "Steel", "d": "2024-03-01", "s": "q" }""",
                """{ "id": "e", "name": "copper", "n": -4, "region": "north", "d": "2024-01-01", "s": "q" }""",
            ];

            var calcite = Answer(sql.Replace(" items AS c", $" (VALUES {string.Join(", ", documents.Select(ValuesRow))}) AS c(\"id\", \"DOC\")"), new NoExecutor());
            calcite.Should().NotBeEmpty("the documents are chosen so that the condition keeps some");

            Answer(sql, new ServiceExecutor(documents, target), target, declared ? RefusingBranchSchema : null).Should().BeEquivalentTo(calcite, "the adapter answers as Calcite does: {0}", sql);
        }

        /// <summary>A view carrying the id, the document and its region upper-cased, beneath the condition that follows.</summary>
        const string UpperRegionBesideTheDocument =
            "SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", UPPER(JSON_VALUE(c.\"DOC\", '$.region')) AS \"ur\" FROM items AS c) AS t WHERE ";

        /// <summary>A view carrying the id, the document and its day cast to a date, beneath the condition that follows.</summary>
        const string DateBesideTheDocument =
            "SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", CAST(JSON_VALUE(c.\"DOC\", '$.d') AS DATE) AS \"cd\" FROM items AS c) AS t WHERE ";

        /// <summary><c>name</c>, <c>region</c>, <c>d</c> and <c>s</c> strings, the first three always present, and <c>n</c> a number.</summary>
        const string RefusingBranchSchema = """{ "type": "object", "required": ["name", "region", "d"], "properties": { "name": { "type": "string" }, "region": { "type": "string" }, "d": { "type": "string" }, "s": { "type": "string" }, "n": { "type": "number" } } }""";

        /// <summary>
        /// A view's column holding the partition key's column cast to text, alone or inside a function, answers beside a
        /// condition kept in process as Calcite does through this connection, on either target: Calcite casts a number, a
        /// boolean and a null held in the promoted column to null.
        /// </summary>
        /// <remarks>
        /// The translator wrote the cast as the raw value read as its text, so the column read <c>5</c> or <c>true</c> where
        /// Calcite reads null, and once the split weakened over a projection its pair over the view left the condition to
        /// that column and dropped each such document. The cast is computed in process now, over the raw value the column
        /// holds (<c>CosmosRexTranslator.TryRenderedTextOperand</c>). The stub answers each request over the documents as
        /// the service does on the target.
        /// </remarks>
        [Theory]
        [InlineData("CAST(c.\"$.category\" AS VARCHAR)", "t.\"e\" IS NULL", CosmosServiceTarget.Azure)]
        [InlineData("CAST(c.\"$.category\" AS VARCHAR)", "t.\"e\" IS NULL", CosmosServiceTarget.Emulator)]
        [InlineData("COALESCE(CAST(c.\"$.category\" AS VARCHAR), 'none')", "t.\"e\" = 'none'", CosmosServiceTarget.Azure)]
        [InlineData("CHAR_LENGTH(CAST(c.\"$.category\" AS VARCHAR))", "t.\"e\" IS NULL", CosmosServiceTarget.Emulator)]
        public void APromotedColumnsCastToTextAnswersAsCalciteBesideAConditionKeptInProcess(string column, string condition, CosmosServiceTarget target)
        {
            string[] documents =
            [
                """{ "id": "x1", "category": "bikes", "name": "steel" }""",
                """{ "id": "x2", "category": 5, "name": "steel" }""",
                """{ "id": "x3", "category": true, "name": "steel" }""",
                """{ "id": "x4", "name": "steel" }""",
                """{ "id": "x5", "category": 1.5, "name": "Steel" }""",
                """{ "id": "x6", "category": null, "name": "STEEL" }""",
                """{ "id": "x7", "category": 5, "name": "zinc" }""",
            ];

            var sql = $"SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", {column} AS \"e\" FROM items AS c) AS t WHERE {condition} AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'";

            Answer(sql, new ServiceExecutor(documents, target), target).Should().BeEquivalentTo(["x2", "x3", "x4", "x5", "x6"], "Calcite casts a key that is no string to null");
        }

        /// <summary>
        /// An item of a view's typed array beside a condition kept in process answers through this connection as Calcite's
        /// own does over the same documents, on either target, a <c>VARCHAR ARRAY</c>'s and a <c>DOUBLE ARRAY</c>'s.
        /// </summary>
        /// <remarks>
        /// An item of a typed array is the member converted to the element type, which no path addresses
        /// (<c>CosmosRexShapes.IsConvertingItem</c>). Resolved to the member's path, the item was written into a filter
        /// beneath the view, where the translator writes no item of a <c>JSON_QUERY</c>, and the statement failed to
        /// implement over every document. Calcite's own answer is the same statement over the documents written as a
        /// <c>VALUES</c> list, which no rule of the adapter reads.
        /// </remarks>
        [Theory]
        [InlineData("JSON_QUERY(c.\"DOC\", '$.x' RETURNING VARCHAR ARRAY)", "t.\"m\"[1] = '5'", CosmosServiceTarget.Azure)]
        [InlineData("JSON_QUERY(c.\"DOC\", '$.x' RETURNING VARCHAR ARRAY)", "t.\"m\"[1] = '5'", CosmosServiceTarget.Emulator)]
        [InlineData("JSON_QUERY(c.\"DOC\", '$.d' RETURNING DOUBLE ARRAY)", "t.\"m\"[1] = 1.5", CosmosServiceTarget.Azure)]
        [InlineData("JSON_QUERY(c.\"DOC\", '$.d' RETURNING DOUBLE ARRAY)", "t.\"m\"[1] = 1.5", CosmosServiceTarget.Emulator)]
        public void AnItemOfAViewsTypedArrayAnswersAsCalciteBesideAConditionKeptInProcess(string column, string condition, CosmosServiceTarget target)
        {
            string[] documents =
            [
                """{ "id": "a1", "x": ["abc", "5"], "d": [1.5], "name": "steel" }""",
                """{ "id": "a2", "x": ["5", "abc"], "d": [2.5], "name": "steel" }""",
                """{ "id": "a3", "x": ["5"], "d": [1.5], "name": "zinc" }""",
                """{ "id": "a4", "name": "steel" }""",
                """{ "id": "a5", "x": [], "d": [], "name": "Steel" }""",
                """{ "id": "a6", "x": ["5", "6"], "d": [1.5, 2.5], "name": "STEEL" }""",
                """{ "id": "a7", "x": [5], "d": [1.5], "name": "steel" }""",
            ];

            var sql = $"SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", {column} AS \"m\" FROM items AS c) AS t WHERE {condition} AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'";

            var calcite = Answer(sql.Replace(" items AS c", $" (VALUES {string.Join(", ", documents.Select(ValuesRow))}) AS c(\"id\", \"DOC\")"), new NoExecutor());
            calcite.Should().HaveCount(3, "the item and the fold keep three of the documents, the stored 5 read as '5'");

            Answer(sql, new ServiceExecutor(documents, target), target).Should().BeEquivalentTo(calcite, "the adapter answers as Calcite does");
        }

        /// <summary>
        /// An executor that answers every request over the documents given as the service answers it on a target, its
        /// <c>WHERE</c> evaluated on each document (<see cref="Infrastructure.DocumentRequests"/>).
        /// </summary>
        sealed class ServiceExecutor(string[] documents, CosmosServiceTarget target) : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                return new(Infrastructure.ListCursor.Documents(Infrastructure.DocumentRequests.Answer(query, partitionKey, documents, target)));
            }

        }

        /// <summary>
        /// Runs a statement over a container declared nothing, or declared <paramref name="schema"/>, on a target where one
        /// is given, whose every request the executor given answers: the plan implemented, and its first column read.
        /// </summary>
        static System.Collections.Generic.List<string> Answer(string sql, ICosmosQueryExecutor executor, CosmosServiceTarget? target = null, string? schema = null)
        {
            using var source = Open(schema, executor, target);
            using var connection = source.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = sql.Replace(" items AS ", " \"items\" AS ");
            using var reader = command.ExecuteReader();
            var rows = new System.Collections.Generic.List<string>();
            while (reader.Read())
                rows.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);

            return rows;
        }

        /// <summary>
        /// Calcite's own answer to a statement over a table aliased <c>c</c>: the first column of the same statement over the
        /// documents written as a <c>VALUES</c> list, which no rule of the adapter reads.
        /// </summary>
        internal static System.Collections.Generic.List<string> CalcitesOwn(string sql, string table, params string[] documents) =>
            Answer(sql.Replace($" {table} AS c", $" (VALUES {string.Join(", ", documents.Select(ValuesRow))}) AS c(\"id\", \"DOC\")"), new NoExecutor());

        /// <summary>
        /// A select list holding <c>JSON_VALUE … RETURNING VARIANT</c>, through this connection, answers as Calcite's own does
        /// over the same value: it fails where the path holds a scalar, which Calcite holds in no <c>VARIANT</c> box, and is
        /// null where it holds an object.
        /// </summary>
        /// <remarks>
        /// It addresses no path (<c>CosmosRexShapes.IsJsonAccessor</c>), so Calcite computes it from the document the
        /// statement selects. The stub serves each document as the statement's select list selects it.
        /// </remarks>
        [Theory]
        [InlineData("""{ "id": "x1", "category": "bikes" }""", "\"bikes\"")]
        [InlineData("""{ "id": "x1", "category": 7 }""", "7")]
        [InlineData("""{ "id": "x1", "category": { "a": 1 } }""", """{ "a": 1 }""")]
        public void ASelectListReturningVariantAnswersAsCalcitesOwnOverTheSameValue(string document, string value)
        {
            static string Run(Func<System.Collections.Generic.List<string>> answer)
            {
                try
                {
                    return "rows " + string.Join(", ", answer());
                }
                catch (Exception e)
                {
                    return "fails " + e.GetBaseException().GetType().Name + ": " + e.GetBaseException().Message;
                }
            }

            var adapter = Run(() => Answer("SELECT JSON_VALUE(c.\"DOC\", '$.category' RETURNING VARIANT) AS \"v\" FROM items AS c", new Rel.Convert.CosmosToClrCursorConverterTests.SelectingExecutor(document)));
            var calcite = Run(() => Answer("SELECT JSON_VALUE('{\"category\": " + value + "}', '$.category' RETURNING VARIANT) AS \"v\" FROM (VALUES (1)) AS t(\"k\")", new NoExecutor()));

            adapter.Should().Be(calcite, document);
        }

        /// <summary>
        /// A type test of an item of a <c>JSON_VALUE … RETURNING VARIANT</c>, or of an accessor over one, answers through this
        /// connection as Calcite's own does over the same documents: Calcite has a body for a type test only of
        /// <c>JSON_VALUE</c> or <c>JSON_QUERY</c> of a path, so a test of an item fails and a test of an accessor asks what
        /// the accessor reads, null where the property holds an object; nothing of either is sent.
        /// </summary>
        /// <remarks>
        /// Resolved to the path beneath, the item was sent as the service's test of that path, <c>IS_DEFINED(c.x.a)</c>, and
        /// answered where Calcite fails. It addresses no path now, nor does what reads through it
        /// (<c>CosmosRexShapes.IsJsonAccessor</c>). Calcite's own answer is the same statement over the documents written as
        /// a <c>VALUES</c> list, which no rule of the adapter reads.
        /// </remarks>
        [Theory]
        [InlineData("IS_DEFINED({0}['a'])", """{ "id": "x1", "x": { "a": 1 } }""", "fails to implement")]
        [InlineData("IS_NUMBER({0}['a'])", """{ "id": "x1", "x": { "a": 1 } }""", "fails to implement")]
        [InlineData("IS_STRING(JSON_VALUE({0}, '$.a'))", """{ "id": "x1", "x": { "a": "s" } }""", "rows ")]
        public void ATypeTestOverAReturningVariantAnswersAsCalcitesOwnOverTheSameDocuments(string test, string document, string answer) =>
            TypeTestAnswersAsCalcitesOwn("VARIANT", test, document, answer);

        /// <summary>
        /// So does a type test of an item of a <c>JSON_VALUE … RETURNING ANY</c>, or of an accessor over one: the item's fails,
        /// and the accessor's asks what the accessor reads, null where the property holds an object and the member of the
        /// text where it holds a string of JSON, as over <c>RETURNING VARIANT</c>.
        /// </summary>
        [Theory]
        [InlineData("IS_DEFINED({0}['a'])", """{ "id": "x1", "x": { "a": 1 } }""", "fails to implement")]
        [InlineData("IS_STRING(JSON_VALUE({0}, '$.a'))", """{ "id": "x1", "x": { "a": "s" } }""", "rows ")]
        [InlineData("IS_STRING(JSON_VALUE({0}, '$.a'))", """{ "id": "x1", "x": "{\"a\":\"s\"}" }""", "rows x1")]
        public void ATypeTestOverAReturningAnyAnswersAsCalcitesOwnOverTheSameDocuments(string test, string document, string answer) =>
            TypeTestAnswersAsCalcitesOwn("ANY", test, document, answer);

        /// <summary>
        /// A type test over <c>JSON_VALUE(c."DOC", '$.x' RETURNING <paramref name="returning"/>)</c> answers through this
        /// connection as Calcite's own does over the document, and Calcite answers as given.
        /// </summary>
        static void TypeTestAnswersAsCalcitesOwn(string returning, string test, string document, string answer)
        {
            static string Run(string sql, ICosmosQueryExecutor executor)
            {
                try
                {
                    using var source = Open(null, executor, null, functions: true);
                    using var connection = source.OpenConnection();
                    return "rows " + string.Join(", ", Rows(connection, sql, []));
                }
                catch (Exception e)
                {
                    TestContext.Current.TestOutputHelper?.WriteLine(e.ToString());
                    return e.ToString().Contains("Unable to implement", StringComparison.Ordinal) ? "fails to implement" : "fails: " + e.GetBaseException().Message;
                }
            }

            var condition = string.Format(test, $"JSON_VALUE(c.\"DOC\", '$.x' RETURNING {returning})");
            var adapter = Run($"SELECT c.\"id\" FROM \"items\" AS c WHERE {condition}", new Rel.Convert.CosmosToClrCursorConverterTests.SelectingExecutor(document));
            var calcite = Run($"SELECT c.\"id\" FROM (VALUES ('x1', '{document}')) AS c(\"id\", \"DOC\") WHERE {condition}", new NoExecutor());

            calcite.Should().Be(answer, "Calcite has a body for a type test only of an accessor of a path, which reads what the accessor reads");
            adapter.Should().Be(calcite, document);
        }

        /// <summary>
        /// A comparison Calcite pushes into a <c>COALESCE</c>'s arm is read as it is without the <c>COALESCE</c>, under both
        /// targets: the arm asserts its operand is not null with a cast that converts nothing, and beneath it a rendering of a
        /// path nothing declares compared as text, and a computed number in a <c>VARIANT</c> box compared by the box's type,
        /// are no comparison the service makes.
        /// </summary>
        /// <remarks>
        /// Sent in the arm, each compared the raw value: <c>STARTSWITH(c.s, @p0)</c> lost a stored 5, which Calcite renders
        /// as <c>'5'</c> and keeps, and <c>((c.n + @p1) = @p2)</c> kept the <c>INTEGER</c> box of 5, which Calcite finds
        /// equal to no <c>BIGINT</c>'s.
        /// </remarks>
        [Theory]
        [InlineData("COALESCE(JSON_VALUE(c.\"DOC\", '$.s'), '') LIKE '5%'", "STARTSWITH(c.s")]
        [InlineData("COALESCE(JSON_VALUE(c.\"DOC\", '$.s'), '') LIKE '%5'", "(c.s LIKE @")]
        [InlineData("COALESCE(JSON_VALUE(c.\"DOC\", '$.s'), '') NOT LIKE '5%'", "STARTSWITH(c.s")]
        [InlineData("COALESCE(JSON_VALUE(c.\"DOC\", '$.s'), '') = '5'", "(c.s = @")]
        [InlineData("COALESCE(JSON_VALUE(c.\"DOC\", '$.s'), '') IN ('5', '6')", "(c.s = @")]
        [InlineData("COALESCE(JSON_QUERY(c.\"DOC\", '$.s'), '') = '[5]'", "(c.s = @")]
        [InlineData("COALESCE(CAST(JSON_VALUE(c.\"DOC\", '$.j' RETURNING INTEGER) + 1 AS VARIANT), CAST(0 AS VARIANT)) = CAST(CAST(5 AS BIGINT) AS VARIANT)", ") = @")]
        [InlineData("COALESCE(CAST(JSON_VALUE(c.\"DOC\", '$.j' RETURNING INTEGER) + 1 AS VARIANT), CAST(0 AS VARIANT)) <> CAST(CAST(5 AS BIGINT) AS VARIANT)", ") != @")]
        public void AComparisonInACoalescesArmIsReadAsItIsWithoutIt(string condition, string compared)
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                Sends($"SELECT c.\"id\" FROM items AS c WHERE {condition}", false, Schema, target, null).Should().NotContain(compared, $"{target}: {condition}");
        }

        /// <summary>
        /// <see cref="CosmosDeclaredFactPlanningTests.AConditionKeptAboveTheHalfSentIsNotSplitAgain"/> through this
        /// connection: each plans within the same bound, declared and not, under both targets.
        /// </summary>
        [Theory]
        [InlineData("q121")]
        [InlineData("t3")]
        [InlineData("q170")]
        [InlineData("q32")]
        [InlineData("q119")]
        public void AConditionKeptAboveTheHalfSentIsNotSplitAgain(string name)
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                foreach (var declared in new[] { true, false })
                {
                    var plan = Explain(CosmosDeclaredFactPlanningTests.SplitAgain(name, "items"), declared, CosmosDeclaredFactPlanningTests.Drawn, target, new Infrastructure.SplitBound(CosmosDeclaredFactPlanningTests.SplitsBound));
                    plan.Should().NotBeEmpty($"{name} {target} declared {declared}");
                }
            }
        }

        /// <summary>
        /// <see cref="CosmosDeclaredFactPlanningTests.AConjunctAdmittedBesideASiblingStaysInCalciteBesideAKindRuledOut"/>
        /// through this connection: <c>UPPER(body) = 'ABC'</c>, sent only beside <c>body = 'abc'</c>, stays in Calcite over a
        /// statement that sends nothing where the declaration rules out its <c>kind</c>, and is sent whole beside a
        /// <c>kind</c> it admits and with nothing declared.
        /// </summary>
        [Fact]
        public void AConjunctAdmittedBesideASiblingStaysInCalciteBesideAKindRuledOut()
        {
            const string Sql = """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.kind') = '{0}' AND UPPER(JSON_VALUE(c."DOC", '$.body')) = 'ABC' AND JSON_VALUE(c."DOC", '$.body') = 'abc'""";
            const string Converter = "CosmosToClrCursorConverter";

            var ruledOut = Explain(string.Format(Sql, "C"), declared: true, CosmosDeclaredFactPlanningTests.KindOnly);
            ruledOut.Should().Contain(Converter + "(sends=[nothing])", ruledOut);
            ruledOut[..ruledOut.IndexOf(Converter, StringComparison.Ordinal)].Should().Contain("UPPER(", "the UPPER is Calcite's: " + ruledOut);
            ruledOut[ruledOut.IndexOf(Converter, StringComparison.Ordinal)..].Should().NotContain("UPPER(", ruledOut);

            foreach (var (label, kind, declared) in new[] { ("undeclared", "C", false), ("admitted", "A", true), ("admitted, undeclared", "A", false) })
            {
                var plan = Explain(string.Format(Sql, kind), declared, CosmosDeclaredFactPlanningTests.KindOnly);
                plan.Should().StartWith(Converter, $"{label}: pushed whole: " + plan).And.NotContain("sends=[nothing]", $"{label}: " + plan);
                plan.Should().Contain("UPPER(", $"{label}: " + plan);
            }
        }

        /// <summary>
        /// Required strings: an instant to the second <c>at</c>, a calendar date <c>d</c>, and a time of day to the second
        /// <c>t</c> and to the minute <c>m</c>.
        /// </summary>
        const string Temporal = """{ "type": "object", "required": ["at", "d", "t", "m"], "properties": { "at": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$" }, "d": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" }, "t": { "type": "string", "pattern": "^[0-9]{2}:[0-9]{2}:[0-9]{2}$" }, "m": { "type": "string", "pattern": "^[0-9]{2}:[0-9]{2}$" } } }""";

        /// <summary>
        /// A sort keyed by a cast the adapter's own transpose cannot prove orders as its operand stays above the cast in
        /// the host's planner too, declared or not, on both targets: no request is sorted on the stored text.
        /// </summary>
        /// <remarks>
        /// Calcite's own <c>SortProjectTransposeRule</c>, among the host's default rules, maps a key that is a cast to the
        /// cast's operand wherever it calls the cast monotonic, and it calls a cast of text to a time of day monotonic.
        /// The projection is split, the accessor sent and the cast left in process, so the sort beneath it was sent as an
        /// <c>ORDER BY</c> on the stored text, which orders <c>12:30:99</c> before <c>12:31:00</c> where Calcite's cast
        /// reads the first as 12:31:39 (<c>Calcite.TimeCastRollsAClocksFields</c>). The convention takes that rule out of
        /// the planner and leaves its own guarded one, <c>CosmosSortProjectTransposeRule</c>. The last five cast the
        /// declared date or clock to a type placed in a zone, which the plain cast reads no string of either form into
        /// (<c>Calcite.TemporalCastReadsFewShapes</c>): the guarded rule moved the first four onto the stored date, the
        /// plain cast's table having read a zoned timestamp as a <c>TIMESTAMP</c>.
        /// </remarks>
        [Theory]
        [InlineData("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.t') AS TIME) AS "v" FROM items AS c ORDER BY 2 FETCH NEXT 10 ROWS ONLY""")]
        [InlineData("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.t') AS TIME(0)) AS "v" FROM items AS c ORDER BY 2 NULLS FIRST FETCH NEXT 10 ROWS ONLY""")]
        [InlineData("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.m') AS TIME) AS "v" FROM items AS c ORDER BY 2 DESC FETCH NEXT 10 ROWS ONLY""")]
        [InlineData("""SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.t') AS TIME)""")]
        [InlineData("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.at') AS TIMESTAMP(0) FORMAT 'YYYY-MM-DD''T''HH24:MI:SS''Z''') AS "v" FROM items AS c ORDER BY 2 FETCH NEXT 10 ROWS ONLY""")]
        [InlineData("""SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.at') AS TIMESTAMP(0) FORMAT 'YYYY-MM-DD''T''HH24:MI:SS''Z''') DESC""")]
        [InlineData("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.d') AS DATE FORMAT 'YYYY-MM-DD') AS "v" FROM items AS c ORDER BY 2 FETCH NEXT 10 ROWS ONLY""")]
        [InlineData("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.t') AS TIME(0) FORMAT 'HH24:MI:SS') AS "v" FROM items AS c ORDER BY 2 FETCH NEXT 10 ROWS ONLY""")]
        [InlineData("""SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.d') AS TIMESTAMP WITH LOCAL TIME ZONE) FETCH NEXT 2 ROWS ONLY""")]
        [InlineData("""SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.d') AS TIMESTAMP WITH LOCAL TIME ZONE) DESC OFFSET 1 ROWS FETCH NEXT 2 ROWS ONLY""")]
        [InlineData("""SELECT COUNT(*) FROM (SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.d') AS TIMESTAMP WITH LOCAL TIME ZONE) FETCH NEXT 2 ROWS ONLY) AS x""")]
        [InlineData("""SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.d') AS TIMESTAMP WITH TIME ZONE) FETCH NEXT 2 ROWS ONLY""")]
        [InlineData("""SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.t') AS TIME WITH LOCAL TIME ZONE) FETCH NEXT 2 ROWS ONLY""")]
        public void ASortThroughACastTheTransposeCannotProveIsNotSentOnTheStoredText(string sql)
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var declared in new[] { true, false })
                    Sends(sql, declared, Temporal, target, new Infrastructure.PlannersSeen())
                        .Should().NotContain("ORDER BY", $"{target}, declared {declared}: the cast's order is not the text's");
        }

        /// <summary>
        /// The control: a sort keyed by a calendar date's plain cast over the declared date is still sent, the adapter's
        /// transpose proving from the declaration that the stored text orders as the dates.
        /// </summary>
        [Fact]
        public void ASortThroughACalendarDatesCastIsStillSentOverTheDeclaredDate()
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                Sends("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.d') AS DATE) AS "v" FROM items AS c ORDER BY 2 FETCH NEXT 10 ROWS ONLY""", true, Temporal, target, new Infrastructure.PlannersSeen())
                    .Should().Contain("ORDER BY c.d ASC", $"{target}: the declaration proves the date's text orders as the dates");
        }

        /// <summary>
        /// A sort keyed by a cast of a declared calendar date to a timestamp placed in a zone raises, as Calcite's cast
        /// does over every string of the form, rather than answering in the order of the stored text.
        /// </summary>
        /// <remarks>
        /// <c>CAST('2024-02-29' AS TIMESTAMP WITH LOCAL TIME ZONE)</c> and the cast to <c>TIMESTAMP WITH TIME ZONE</c> raise
        /// (<c>Calcite.TemporalCastReadsFewShapes</c>). The plain cast's table, asked by the parts a type holds, read both as
        /// a <c>TIMESTAMP</c>, so the adapter's transpose moved the sort beneath the cast onto the stored date and a count
        /// over the page answered 2 where the query raises.
        /// </remarks>
        [Fact]
        public void ASortThroughACastOfADateToAZonedTimestampRaisesAsCalciteDoes()
        {
            string[] documents =
            [
                """{ "id": "a", "category": "x", "at": "2024-01-15T12:30:00Z", "d": "2024-02-29", "t": "12:30:00", "m": "12:30" }""",
                """{ "id": "b", "category": "x", "at": "2024-01-15T12:30:00Z", "d": "2024-03-01", "t": "12:30:00", "m": "12:30" }""",
            ];

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var type in new[] { "TIMESTAMP WITH LOCAL TIME ZONE", "TIMESTAMP WITH TIME ZONE" })
                {
                    var answer = () => AnswerInStoredOrder($"""SELECT COUNT(*) FROM (SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.d') AS {type}) FETCH NEXT 2 ROWS ONLY) AS x""", Temporal, target, documents);
                    answer.Should().Throw<Exception>($"{target}: the cast to {type} raises over a calendar date")
                        .Where(e => e.ToString().Contains("this executor answers") == false, "the raise is the cast's, not a request the executor refuses");
                }
        }

        /// <summary>
        /// A null test through an accessor typed <c>TIME WITH TIME ZONE</c> over a time of day, declared or not, on both
        /// targets, is computed in process and raises as Calcite's <c>RETURNING</c> clause does over every stored string,
        /// rather than sent as the path's presence.
        /// </summary>
        /// <remarks>
        /// <c>RETURNING TIME WITH TIME ZONE</c> asserts its type as every temporal <c>RETURNING</c> does, and raises over a
        /// string of every registered form (<c>Calcite.ReturningReadsNoStoredString</c>). The type was read as holding no
        /// part of an instant, so the accessor was let through as no temporal one, and its null test was written as the text
        /// accessor's null set, <c>(IS_DEFINED(c.t) AND NOT IS_NULL(c.t) AND IS_PRIMITIVE(c.t))</c>, answering every row
        /// where the query raises.
        /// </remarks>
        [Theory]
        [InlineData("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t' RETURNING TIME WITH TIME ZONE) IS NOT NULL""")]
        [InlineData("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t' RETURNING TIME WITH TIME ZONE) IS NULL""")]
        [InlineData("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t' RETURNING TIME WITH TIME ZONE) = JSON_VALUE(c."DOC", '$.t' RETURNING TIME WITH TIME ZONE)""")]
        [InlineData("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t' RETURNING TIME WITH TIME ZONE) IS NULL OR c."id" = '0'""")]
        [InlineData("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t' RETURNING TIME(3) WITH TIME ZONE) IS NOT NULL""")]
        public void ANullTestThroughAnAccessorTypedTimeWithTimeZoneRaisesAsCalciteDoes(string sql)
        {
            string[] documents =
            [
                """{ "id": "0", "category": "x", "at": "2024-01-15T12:30:00Z", "d": "2024-01-15", "t": "13:00:00", "m": "12:30" }""",
                """{ "id": "1", "category": "x", "at": "2024-01-15T12:30:00Z", "d": "2024-01-15", "t": "24:00:00", "m": "12:30" }""",
            ];

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var declared in new[] { true, false })
                {
                    Sends(sql, declared, Temporal, target, new Infrastructure.PlannersSeen())
                        .Should().NotContain("WHERE", $"{target}, declared {declared}: the clause raises over the stored string, so nothing stands for the test");

                    var answer = () => AnswerInStoredOrder(sql, declared ? Temporal : null, target, documents);
                    answer.Should().Throw<Exception>($"{target}, declared {declared}: RETURNING TIME WITH TIME ZONE raises over a stored time of day")
                        .Where(e => e.ToString().Contains("this executor answers") == false, "the raise is the clause's, not a request the executor refuses");
                }
        }

        /// <summary>
        /// A sort keyed by a cast orders the rows by the value the cast reads: a time of day whose second is past its range
        /// after the time it rolls past, and an unpadded date by its day rather than by its text.
        /// </summary>
        /// <remarks>
        /// The documents are listed in the order the stored text sorts, which is what a request sorted on it would be
        /// answered in; each statement's rows are in the order Calcite's cast gives. The clock is declared, where the
        /// sort was sent on the text; the date is not, where the transposed sort ordered the text in process.
        /// </remarks>
        [Fact]
        public void ASortThroughACastOrdersByTheValueTheCastReads()
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                AnswerInStoredOrder("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.t') AS TIME) AS "v" FROM items AS c ORDER BY 2 FETCH NEXT 10 ROWS ONLY""", Temporal, target,
                    [
                        """{ "id": "a", "category": "x", "at": "2024-01-15T12:30:00Z", "d": "2024-01-15", "t": "12:30:99", "m": "12:30" }""",
                        """{ "id": "b", "category": "x", "at": "2024-01-15T12:30:00Z", "d": "2024-01-15", "t": "12:31:00", "m": "12:30" }""",
                    ]).Should().Equal(["b", "a"], $"{target}: 12:30:99 is 12:31:39 to Calcite, after 12:31:00");

                AnswerInStoredOrder("""SELECT c."id" FROM items AS c ORDER BY CAST(JSON_VALUE(c."DOC", '$.d') AS DATE)""", null, target,
                    [
                        """{ "id": "a", "category": "x", "d": "2024-10-1" }""",
                        """{ "id": "b", "category": "x", "d": "2024-9-1" }""",
                    ]).Should().Equal(["b", "a"], $"{target}: 2024-9-1 is before 2024-10-1, whatever their text");
            }
        }

        /// <summary>
        /// A sort keyed by a cast with a format orders the rows by the instant the parse reads, over the declared instant:
        /// a day past its month's range after the day it rolls past.
        /// </summary>
        /// <remarks>
        /// As above, the documents are listed in the order the stored text sorts. The parse reads <c>2016-11-61</c> as
        /// 31 December (<c>Calcite.ParsesReadTheirFieldsLeniently</c>), so no sort through it is sent.
        /// </remarks>
        [Fact]
        public void ASortThroughAParseOrdersByTheInstantTheParseReads()
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                AnswerInStoredOrder("""SELECT c."id", CAST(JSON_VALUE(c."DOC", '$.at') AS TIMESTAMP(0) FORMAT 'YYYY-MM-DD''T''HH24:MI:SS''Z''') AS "v" FROM items AS c ORDER BY 2 FETCH NEXT 10 ROWS ONLY""", Temporal, target,
                    [
                        """{ "id": "a", "category": "x", "at": "2016-11-61T00:00:00Z", "d": "2016-11-30", "t": "00:00:00", "m": "00:00" }""",
                        """{ "id": "b", "category": "x", "at": "2016-12-01T00:00:00Z", "d": "2016-12-01", "t": "00:00:00", "m": "00:00" }""",
                    ]).Should().Equal(["b", "a"], $"{target}: 2016-11-61 is 31 December to Calcite, after 1 December");
        }

        /// <summary>
        /// An <c>UNNEST</c> of <c>StringToArray</c> over a <c>JSON_VALUE</c> traverses nothing at the service, and fails
        /// before any request is sent, whether or not the container declares the path a string: undeclared, the function is
        /// refused and Calcite has no body for it; declared, it is written into the pushed projection, and Calcite fails to
        /// traverse what it answers, typed <c>ANY</c>, as it fails an <c>UNNEST</c> of any value so typed.
        /// </summary>
        [Theory]
        [InlineData(false, "StringToArray is evaluated by the service and has no in-process body")]
        [InlineData(true, "componentType is null for ANY")]
        public void ATraversalOfStringToArrayOverAJsonValueFailsUnsent(bool declared, string failure)
        {
            var sent = new System.Collections.Generic.List<string>();
            using var source = Open(declared ? """{ "type": "object", "properties": { "s": { "type": "string" } } }""" : null, new RecordingExecutor(sent), null, functions: true);
            using var connection = source.OpenConnection();

            var failed = FluentActions.Invoking(() => Rows(connection, """SELECT c."id" FROM "items" AS c, UNNEST("StringToArray"(JSON_VALUE(c."DOC", '$.s'))) AS t("e")""", []))
                .Should().Throw<Exception>().Which;

            Innermost(failed).Message.Should().Contain(failure);
            sent.Should().BeEmpty("the plan fails as it is implemented, before any request");
        }

    }

}
