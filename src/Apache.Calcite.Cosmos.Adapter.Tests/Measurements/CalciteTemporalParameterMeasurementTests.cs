using System;
using System.Collections.Generic;

using Apache.Calcite.Cosmos.Adapter.Tests.Sql;
using Apache.Calcite.Data;

using FluentAssertions;
using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Measurements
{

    /// <summary>
    /// What a temporal parameter is by the time a statement can read it, measured through Calcite's own
    /// driver and through the ADO.NET one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>CosmosQueries.Bind</c> writes a parameter compared with a stored instant in the path's own
    /// spelling, and has to write the value the in-process comparison would have compared.</b> That
    /// value is whatever Calcite's runtime holds, which is not what the caller sent and not what the
    /// parameter's type says — so it is asked here, of a table whose scan records what the data context
    /// hands it, rather than assumed.
    /// </para>
    /// <para>
    /// No service and no adapter: a table that answers one row and remembers <c>?0</c>.
    /// </para>
    /// </remarks>
    public class CalciteTemporalParameterMeasurementTests
    {

        /// <summary>
        /// A one-row table whose scan records the first parameter's value.
        /// </summary>
        public sealed class RecordingTable : org.apache.calcite.schema.impl.AbstractTable, org.apache.calcite.schema.ScannableTable
        {

            static volatile object? _seen;

            /// <summary>
            /// The value <c>?0</c> held at the last scan. One class reads it, and a class's tests run
            /// one at a time.
            /// </summary>
            public static object? Seen => _seen;

            /// <inheritdoc />
            public override org.apache.calcite.rel.type.RelDataType getRowType(org.apache.calcite.rel.type.RelDataTypeFactory typeFactory) =>
                typeFactory.builder().add("X", org.apache.calcite.sql.type.SqlTypeName.INTEGER).build();

            /// <inheritdoc />
            public org.apache.calcite.linq4j.Enumerable scan(org.apache.calcite.DataContext root)
            {
                _seen = root.get("?0");
                return org.apache.calcite.linq4j.Linq4j.asEnumerable(new object[] { new object[] { java.lang.Integer.valueOf(1) } });
            }

        }

        /// <summary>
        /// Builds the schema holding <see cref="RecordingTable"/>, for a model to name.
        /// </summary>
        public sealed class RecordingSchemaFactory : org.apache.calcite.schema.SchemaFactory
        {

            /// <inheritdoc />
            public org.apache.calcite.schema.Schema create(org.apache.calcite.schema.SchemaPlus parentSchema, string name, java.util.Map operand) => new Schema();

            sealed class Schema : org.apache.calcite.schema.impl.AbstractSchema
            {

                protected override java.util.Map getTableMap()
                {
                    var map = new java.util.HashMap();
                    map.put("T", new RecordingTable());
                    return map;
                }

            }

        }

        /// <summary>
        /// Runs a statement through Calcite's own driver with one parameter set, answering the first
        /// column and what the scan saw.
        /// </summary>
        static (string? Column, object? Seen) Jdbc(string sql, Action<java.sql.PreparedStatement> set)
        {
            var connection = java.sql.DriverManager.getConnection("jdbc:calcite:", new java.util.Properties());

            try
            {
                var calcite = (org.apache.calcite.jdbc.CalciteConnection)connection.unwrap(typeof(org.apache.calcite.jdbc.CalciteConnection));
                calcite.getRootSchema().add("T", new RecordingTable());

                var statement = connection.prepareStatement(sql);
                set(statement);

                var results = statement.executeQuery();
                results.next().Should().BeTrue();

                return (results.getString(1), RecordingTable.Seen);
            }
            finally
            {
                connection.close();
            }
        }

        /// <summary>
        /// A <c>TIMESTAMP</c> parameter is a <c>java.lang.Long</c> of epoch milliseconds, and the
        /// nanoseconds the caller sent beyond them are gone before anything reads it.
        /// </summary>
        [Fact]
        public void ATimestampParameterIsEpochMilliseconds()
        {
            var (_, seen) = Jdbc("""SELECT 1 FROM "T" WHERE CAST(? AS TIMESTAMP(3)) > TIMESTAMP '2000-01-01 00:00:00'""",
                s => s.setTimestamp(1, java.sql.Timestamp.valueOf("2026-08-02 12:00:00.123456789")));

            seen.Should().BeOfType<java.lang.Long>()
                .Which.longValue().Should().Be(new DateTimeOffset(2026, 8, 2, 12, 0, 0, 123, TimeSpan.Zero).ToUnixTimeMilliseconds());
        }

        /// <summary>
        /// <c>CAST(? AS TIMESTAMP)</c> keeps the milliseconds its <c>TIMESTAMP(0)</c> has no room for:
        /// the value the comparison sees is the value the parameter carries. So does every cast between two precisions of
        /// one temporal type over a parameter, the row's (<c>Calcite.APrecisionCastKeepsATemporalParameter</c>, 3B):
        /// <c>CAST</c>, <c>SAFE_CAST</c> and <c>TRY_CAST</c> of a <c>TIMESTAMP</c> one between two of <c>TIMESTAMP(0)</c> to
        /// <c>TIMESTAMP(3)</c>, the precisions Calcite's type system keeps apart (a <c>TIMESTAMP(6)</c> is its
        /// <c>TIMESTAMP(3)</c>), narrowing to <c>TIMESTAMP(0)</c> among them, and of a <c>DATE</c> one to <c>DATE</c>; and a value Calcite's own driver binds in another class, a string, an <c>int</c> for a
        /// <c>DATE</c> or a <c>long</c> for a <c>TIMESTAMP</c>, is kept or fails through each exactly as through the
        /// parameter alone.
        /// </summary>
        /// <remarks>
        /// The text of the value is written at the declared precision, which is why this reads the
        /// timestamp's milliseconds rather than its rendering: the rendering drops them and the value
        /// does not.
        /// </remarks>
        [Fact, CosmosPins("Calcite.APrecisionCastKeepsATemporalParameter")]
        public void ACastToTimestampZeroKeepsTheMilliseconds()
        {
            var properties = new java.util.Properties();
            properties.setProperty("fun", "all");
            var connection = java.sql.DriverManager.getConnection("jdbc:calcite:", properties);

            try
            {
                var statement = connection.prepareStatement("""SELECT CAST(? AS TIMESTAMP), CAST(CAST(? AS TIMESTAMP) AS VARCHAR), CAST(? AS TIMESTAMP) > TIMESTAMP '2026-08-02 12:00:00' FROM (VALUES (1))""");
                var value = java.sql.Timestamp.valueOf("2026-08-02 12:00:00.123");
                statement.setTimestamp(1, value);
                statement.setTimestamp(2, value);
                statement.setTimestamp(3, value);

                var results = statement.executeQuery();
                results.next().Should().BeTrue();

                results.getTimestamp(1).getTime().Should().Be(value.getTime(), "the value keeps its milliseconds");
                results.getString(2).Should().Be("2026-08-02 12:00:00", "while its text is written to the declared precision");
                results.getBoolean(3).Should().BeTrue("and a comparison reads the value, not the text");

                // Every cast between two precisions of one type keeps the value, the milliseconds among it, and a comparison reads it.
                // A cast of a bare parameter types the parameter as its own type, so it casts nothing, and a TIMESTAMP(6) is a
                // TIMESTAMP(3) in Calcite's type system; an inner cast types the parameter, so the outer one narrows or widens it.
                var date = java.sql.Date.valueOf("2024-02-29");
                foreach (var cast in new[] { "CAST", "SAFE_CAST", "TRY_CAST" })
                {
                    foreach (var kept in new[] { $"{cast}(? AS TIMESTAMP)", $"{cast}(? AS TIMESTAMP(3))", $"{cast}(? AS TIMESTAMP(6))" })
                    {
                        var (held, compared) = Two(connection, $"SELECT {kept}, {kept} = TIMESTAMP '2026-08-02 12:00:00.123' FROM (VALUES (1))", s => s.setTimestamp(1, value), s => s.setTimestamp(2, value));
                        (((java.sql.Timestamp)held!).getTime(), compared).Should().Be((value.getTime(), (object)java.lang.Boolean.TRUE), kept);
                    }

                    foreach (var (from, to) in new[] { (3, 0), (3, 1), (3, 2), (0, 3), (1, 3) })
                    {
                        var kept = $"{cast}({cast}(? AS TIMESTAMP({from})) AS TIMESTAMP{(to == 0 ? "" : $"({to})")})";
                        Precisions(connection, $"SELECT {kept} FROM (VALUES (1))", value).Should().Be((from, to), kept + ": the inner cast types the parameter, which the outer casts to another precision");
                        var (held, compared) = Two(connection, $"SELECT {kept}, {kept} = TIMESTAMP '2026-08-02 12:00:00.123' FROM (VALUES (1))", s => s.setTimestamp(1, value), s => s.setTimestamp(2, value));
                        (((java.sql.Timestamp)held!).getTime(), compared).Should().Be((value.getTime(), (object)java.lang.Boolean.TRUE), kept);
                    }

                    foreach (var kept in new[] { $"{cast}(? AS DATE)", $"{cast}({cast}(? AS DATE) AS DATE)" })
                        Two(connection, $"SELECT {kept}, {kept} = DATE '2024-02-29' FROM (VALUES (1))", s => s.setDate(1, date), s => s.setDate(2, date)).Compared.Should().Be(java.lang.Boolean.TRUE, kept);
                }

                // A value bound in another class is kept or fails through each cast as through the parameter alone.
                var bindings = new (string Type, string Literal, (string Label, Action<java.sql.PreparedStatement> Set)[] Values)[]
                {
                    ("DATE", "DATE '2024-02-29'",
                    [
                        ("setString 2024-02-29", s => s.setString(1, "2024-02-29")), ("setString x", s => s.setString(1, "x")), ("setInt 19782", s => s.setInt(1, 19782)),
                        ("setLong 1709164800000", s => s.setLong(1, 1709164800000L)),
                    ]),
                    ("TIMESTAMP", "TIMESTAMP '2024-02-29 00:00:00'",
                    [
                        ("setString 2024-02-29 00:00:00", s => s.setString(1, "2024-02-29 00:00:00")), ("setString x", s => s.setString(1, "x")),
                        ("setLong 1709164800000", s => s.setLong(1, 1709164800000L)),
                    ]),
                };
                foreach (var (type, literal, values) in bindings)
                    foreach (var (label, set) in values)
                    {
                        var bare = Outcome(connection, $"SELECT ? = {literal} FROM (VALUES (1))", set);
                        foreach (var cast in new[] { "CAST", "SAFE_CAST", "TRY_CAST" })
                            Outcome(connection, $"SELECT {cast}(? AS {type}) = {literal} FROM (VALUES (1))", set).Should().Be(bare, $"{cast} of a {type} parameter bound by {label}");
                    }
            }
            finally
            {
                connection.close();
            }
        }

        /// <summary>Runs a statement of two columns, each holding the parameter once, answering both.</summary>
        static (object? Held, object? Compared) Two(java.sql.Connection connection, string sql, Action<java.sql.PreparedStatement> first, Action<java.sql.PreparedStatement> second)
        {
            var statement = connection.prepareStatement(sql);
            first(statement);
            second(statement);
            var results = statement.executeQuery();
            results.next().Should().BeTrue();
            return (results.getObject(1), results.getObject(2));
        }

        /// <summary>The precision a statement of one column and one parameter types the parameter at, and its column at.</summary>
        static (int Parameter, int Column) Precisions(java.sql.Connection connection, string sql, java.sql.Timestamp value)
        {
            var statement = connection.prepareStatement(sql);
            statement.setTimestamp(1, value);
            var parameter = statement.getParameterMetaData().getPrecision(1);
            var results = statement.executeQuery();
            return (parameter, results.getMetaData().getPrecision(1));
        }

        /// <summary>What a statement of one column answers, or the class of the innermost exception it fails with.</summary>
        static string Outcome(java.sql.Connection connection, string sql, Action<java.sql.PreparedStatement> set)
        {
            try
            {
                var statement = connection.prepareStatement(sql);
                set(statement);
                var results = statement.executeQuery();
                results.next().Should().BeTrue();
                return "answers " + (results.getObject(1)?.ToString() ?? "null");
            }
            catch (Exception e)
            {
                while (e.InnerException is { } inner)
                    e = inner;

                return "fails " + e.GetType().Name;
            }
        }

        /// <summary>
        /// A <c>DATE</c> parameter is a <c>java.lang.Integer</c> of days since the epoch.
        /// </summary>
        [Fact]
        public void ADateParameterIsEpochDays()
        {
            var (_, seen) = Jdbc("""SELECT 1 FROM "T" WHERE CAST(? AS DATE) > DATE '2000-01-01'""",
                s => s.setDate(1, java.sql.Date.valueOf("2026-08-02")));

            seen.Should().BeOfType<java.lang.Integer>()
                .Which.intValue().Should().Be((int)(new DateTime(2026, 8, 2) - DateTime.UnixEpoch).TotalDays);
        }

        /// <summary>
        /// Through the ADO.NET driver a <see cref="DateTime"/> arrives the same way, its ticks beyond
        /// the millisecond dropped — and a <see cref="DateTimeKind.Utc"/> value is the wall clock it
        /// carries, read as UTC.
        /// </summary>
        [Fact]
        public void AnAdoDateTimeIsEpochMillisecondsToo()
        {
            _ = new RecordingSchemaFactory();

            const string Model = """
                inline:{ "version": "1.0", "defaultSchema": "R",
                  "schemas": [ { "name": "R", "type": "custom",
                    "factory": "Apache.Calcite.Cosmos.Adapter.Tests.Measurements.CalciteTemporalParameterMeasurementTests+RecordingSchemaFactory, Apache.Calcite.Cosmos.Adapter.Tests" } ] }
                """;

            using var connection = new CalciteConnection(new CalciteConnectionStringBuilder { Model = Model }.ConnectionString);
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = """SELECT 1 FROM "T" WHERE CAST(? AS TIMESTAMP) > TIMESTAMP '2000-01-01 00:00:00'""";

            var parameter = command.CreateParameter();
            parameter.Value = new DateTime(2026, 8, 2, 12, 0, 0, DateTimeKind.Utc).AddTicks(1234567);
            command.Parameters.Add(parameter);

            using (var reader = command.ExecuteReader())
                reader.Read().Should().BeTrue();

            RecordingTable.Seen.Should().BeOfType<java.lang.Long>()
                .Which.longValue().Should().Be(new DateTimeOffset(2026, 8, 2, 12, 0, 0, 123, TimeSpan.Zero).ToUnixTimeMilliseconds());
        }

    }

}
