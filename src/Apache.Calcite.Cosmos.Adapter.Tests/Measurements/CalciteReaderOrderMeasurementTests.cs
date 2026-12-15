using System;
using System.Data.Common;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Tests.Sql;

using FluentAssertions;

using org.apache.calcite.sql.type;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Measurements
{

    /// <summary>
    /// What a reading's order holds in process, which S's pair rule hands a comparison of two readings (G3): which readings
    /// read a string as the string, so that two compare as the strings do, and over which two equal values read alike
    /// compare equal.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A comparison of two paths' readings is placed by the order the pair's cells part its strings by only where both
    /// readings read a string as itself; and a cell on which the two hold one value only where equal values read alike
    /// compare equal. The second fails for a double: a NaN compares as nothing alike, itself included, so a reading that
    /// may hold one is placed by neither.
    /// </para>
    /// <para>
    /// Over documents in a scanned table, so that nothing is folded at planning, and over typed and raw columns the adapter's
    /// reader fills (<see cref="MaterialisedTable"/>), each value read to a value; what a reading makes of a value it reads
    /// as null or raises on is its null test's, which the pair reads first.
    /// </para>
    /// </remarks>
    public class CalciteReaderOrderMeasurementTests
    {

        static readonly string[] Ops = ["=", "<>", "<", "<=", ">", ">="];

        static string Text(string place) => $"JSON_VALUE(\"d\", '$.{place}')";

        /// <summary>Documents holding each value at both <c>a</c> and <c>b</c>.</summary>
        static MaterialisedTable Twice(params string[] values) => MaterialisedTable.Of(values.Select(v => $"{{\"a\":{v},\"b\":{v}}}").ToArray());

        /// <summary>A row a value, the value in both columns <c>a</c> and <c>b</c> of a type.</summary>
        static MaterialisedTable Columns(SqlTypeName type, params string[] values) =>
            new([("a", type), ("b", type)], values.Select(v => ("{}", new string?[] { v, v })).ToArray());

        /// <summary>A reading's answers to each operator over <c>a</c> and <c>b</c>, a string an operator.</summary>
        static string[] Compared(DbConnection connection, MaterialisedTable table, Func<string, string> reading) =>
            table.Ask(connection, [.. Ops.Select(op => $"{reading("a")} {op} {reading("b")}")]);

        static string[] Each(int rows, params char[] answers) => [.. answers.Select(a => new string(a, rows))];

        /// <summary>
        /// A computed text place and a <c>VARCHAR</c> or <c>CHAR</c> value compare as the strings they hold, by UTF-16 unit as
        /// the accessor's text does (<c>Calcite.TextOrderIsByCodeUnit</c>): U+E000 and U+FFFD above U+1F600, <c>B</c> below
        /// <c>B </c>, nothing padded. Each is null over a stored null and an absent path, as the accessor is, so S reads
        /// it as the accessor over the classes its rows name (G7).
        /// </summary>
        [Fact, CosmosPins("Calcite.TextPlacesCompareAsTheirStrings")]
        public void ATextPlaceComparesAsTheStringItHolds()
        {
            using var connection = MaterialisedTable.Open();
            var documents = MaterialisedTable.Of(new[]
            {
                "{\"a\":\"\\uE000\",\"b\":\"\\uD83D\\uDE00\"}",
                "{\"a\":\"\\uFFFD\",\"b\":\"\\uD83D\\uDE00\"}",
                "{\"a\":\"B\",\"b\":\"B \"}",
                "{\"a\":\"30\",\"b\":\"BIKES\"}",
                "{\"a\":\"BIKES\",\"b\":\"BIKES\"}",
            });

            foreach (var reading in new Func<string, string>[] { Text, p => $"UPPER({Text(p)})", p => $"SUBSTRING({Text(p)} FROM 1)" })
                documents.Ask(connection, $"{reading("a")} < {reading("b")}", $"{reading("a")} = {reading("b")}", $"{reading("a")} > {reading("b")}")
                    .Should().Equal(["FFTTF", "FFFFT", "TTFFF"], reading("v"));

            foreach (var type in new[] { SqlTypeName.CHAR, SqlTypeName.VARCHAR })
                new MaterialisedTable([("a", type), ("b", type)], new[]
                {
                    ("{}", new string?[] { "\"\\uE000\"", "\"\\uD83D\\uDE00\"" }), ("{}", new string?[] { "\"B\"", "\"B \"" }), ("{}", new string?[] { "\"30\"", "\"BIKES\"" }),
                }).Ask(connection, "\"a\" < \"b\"", "\"a\" = \"b\"", "\"a\" > \"b\"").Should().Equal(["FTT", "FFF", "TFF"], type.getName());

            // LIKE matches each as the string it holds, as it does the accessor's text: a run of any units, nothing padded.
            documents.Ask(connection, $"{Text("b")} LIKE 'B%'", $"{Text("b")} LIKE 'B'", $"{Text("a")} LIKE '%0'", $"{Text("b")} LIKE '%'")
                .Should().Equal(["FFTTT", "FFFFF", "FFFTF", "TTTTT"], "the accessor's text");
            foreach (var type in new[] { SqlTypeName.CHAR, SqlTypeName.VARCHAR })
                new MaterialisedTable([("a", type), ("b", type)], new[]
                {
                    ("{}", new string?[] { "\"\\uE000\"", "\"\\uD83D\\uDE00\"" }), ("{}", new string?[] { "\"B\"", "\"B \"" }), ("{}", new string?[] { "\"30\"", "\"BIKES\"" }),
                }).Ask(connection, "\"b\" LIKE 'B%'", "\"b\" LIKE 'B'", "\"a\" LIKE '%0'", "\"b\" LIKE '%'").Should().Equal(["FTT", "FFF", "FFT", "TTT"], type.getName());

            // A stored null and an absent path are null to each: TRUE to IS NULL and UNKNOWN to a comparison.
            var nothing = MaterialisedTable.Of(new[] { "{\"a\":null,\"b\":\"B\"}", "{\"b\":\"B\"}" });
            foreach (var reading in new Func<string, string>[] { p => $"UPPER({Text(p)})", p => $"SUBSTRING({Text(p)} FROM 1)" })
                nothing.Ask(connection, $"{reading("a")} IS NULL", $"{reading("a")} = {reading("b")}", $"{reading("a")} < {reading("b")}").Should().Equal(["TT", "UU", "UU"], reading("v"));

            foreach (var type in new[] { SqlTypeName.CHAR, SqlTypeName.VARCHAR })
                new MaterialisedTable([("a", type), ("b", type)], new[] { ("{}", new string?[] { "null", "\"B\"" }), ("{}", new string?[] { null, "\"B\"" }) })
                    .Ask(connection, "\"a\" IS NULL", "\"a\" = \"b\"", "\"a\" < \"b\"", "\"a\" LIKE '%'").Should().Equal(["TT", "UU", "UU", "UU"], type.getName());
        }

        /// <summary>
        /// Two equal values read alike compare equal wherever the reading reads a value: the accessor's text over every
        /// scalar, a boolean's, an integer type's and <c>DECIMAL</c>'s column, <c>RETURNING BOOLEAN</c> and <c>DECIMAL</c>,
        /// a <c>CHAR</c> column and a computed text place, the text cast to <c>BOOLEAN</c>, <c>INTEGER</c> and
        /// <c>BIGINT</c>, and a raw value cast to <c>VARCHAR</c> through each column, over every value each reads as one.
        /// </summary>
        [Fact, CosmosPins("Calcite.EqualValuesReadAlikeCompareEqual")]
        public void EqualValuesReadAlikeCompareEqual()
        {
            using var connection = MaterialisedTable.Open();
            void Alike(MaterialisedTable table, int rows, Func<string, string> reading) =>
                Compared(connection, table, reading).Should().Equal(Each(rows, 'T', 'F', 'F', 'T', 'F', 'T'), reading("v"));

            Alike(Twice("\"bikes\"", "\"\"", "\"\\uE000\"", "\"NaN\"", "30", "1e30", "2.5", "true", "false"), 9, Text);
            Alike(Twice("true", "false"), 2, p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING BOOLEAN)");
            Alike(Twice("0", "7", "2.5", "1e30"), 4, p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING DECIMAL)");
            Alike(Twice("true", "false", "\"true\"", "\"FALSE\""), 4, p => $"CAST({Text(p)} AS BOOLEAN)");
            Alike(Twice("\"bikes\"", "\"\"", "\"\\uE000\""), 3, p => $"UPPER({Text(p)})");
            Alike(Twice("\"bikes\"", "\"\"", "\"\\uE000\""), 3, p => $"{Text(p)} || 'x'");
            foreach (var target in new[] { "INTEGER", "BIGINT" })
                Alike(Twice("7", "\"7\"", "\"-7\""), 3, p => $"CAST({Text(p)} AS {target})");

            Alike(Columns(SqlTypeName.BOOLEAN, "true", "false"), 2, p => $"\"{p}\"");
            Alike(Columns(SqlTypeName.CHAR, "\"bikes\"", "\"\"", "\"b\""), 3, p => $"\"{p}\"");
            foreach (var type in new[] { SqlTypeName.TINYINT, SqlTypeName.SMALLINT, SqlTypeName.INTEGER, SqlTypeName.BIGINT })
                Alike(Columns(type, "0", "7", "-7", "100"), 4, p => $"\"{p}\"");
            Alike(Columns(SqlTypeName.DECIMAL, "0", "7", "-7", "2.5"), 4, p => $"\"{p}\"");

            Alike(Columns(SqlTypeName.VARIANT, "\"bikes\"", "\"\"", "\"NaN\""), 3, p => $"CAST(\"{p}\" AS VARCHAR)");
            Alike(Columns(SqlTypeName.ANY, "\"bikes\"", "\"\"", "42", "42.0", "true", "{\"a\":1}", "[1]"), 7, p => $"CAST(\"{p}\" AS VARCHAR)");
            Alike(Columns(SqlTypeName.VARCHAR, "\"bikes\"", "\"\"", "\"NaN\""), 3, p => $"CAST(\"{p}\" AS VARCHAR)");
            Alike(Columns(SqlTypeName.CHAR, "\"bikes\"", "\"\"", "\"b\"", "\"b \""), 4, p => $"CAST(\"{p}\" AS VARCHAR)");
        }

        /// <summary>A row a pair, its two values in columns <c>a</c> and <c>b</c> of a type.</summary>
        static MaterialisedTable Pairs(SqlTypeName type, params (string A, string B)[] pairs) =>
            new([("a", type), ("b", type)], pairs.Select(p => ("{}", new string?[] { p.A, p.B })).ToArray());

        /// <summary>A document a pair, its two values at <c>a</c> and <c>b</c>.</summary>
        static MaterialisedTable Documents(params (string A, string B)[] pairs) => MaterialisedTable.Of(pairs.Select(p => $"{{\"a\":{p.A},\"b\":{p.B}}}").ToArray());

        /// <summary>What each operator answers of rows whose left value lies as each sign says against its right.</summary>
        static string[] Ordered(params int[] signs) => [.. new Func<int, bool>[] { s => s == 0, s => s != 0, s => s < 0, s => s <= 0, s => s > 0, s => s >= 0 }
            .Select(holds => new string([.. signs.Select(s => holds(s) ? 'T' : 'F')]))];

        /// <summary>
        /// Two scalars read as their type compare by the value both readings read, the order <c>Calcite.ScalarsCompareByValue</c>
        /// claims for each and S parts a pair of numbers or booleans by (3B):
        /// <list type="bullet">
        /// <item><b>The integers it reads</b>, under a <c>SMALLINT</c>, <c>INTEGER</c> or <c>BIGINT</c> column, <c>RETURNING
        /// INTEGER</c> and <c>BIGINT</c>, and the text cast to <c>INTEGER</c> or <c>BIGINT</c>: across each type's range, past
        /// 2^31 and 2^53, 2^53 + 1 above 2^53 and 2^63 - 1 above 2^63 - 2; <c>RETURNING</c> and the casts raising on any
        /// number but an integer written as digits within the type, and a column reading a number written with a point as
        /// its whole double (<c>Calcite.ColumnReadsWholeNumbersAsItsType</c>), 9007199254740993.0 equal to 2^53 and below
        /// 2^53 + 1, and raising on one past its range or whose double is not whole.</item>
        /// <item><b>The unsigned bytes of the integers it reads</b>, under a <c>TINYINT</c> column: -1 above 0 and -128 above
        /// 127, a number written with a point read as its whole double, -1.0 above 0, though one compares with a literal by its
        /// value; <c>RETURNING TINYINT</c> raises over every number, so the reading compares as its column does.</item>
        /// <item><b>Doubles</b>, under a <c>DOUBLE</c> or <c>FLOAT</c> column and <c>RETURNING DOUBLE</c> and <c>FLOAT</c>:
        /// 2^53 + 1 equal to 2^53, 2^63 - 1 to 2^63, 0.10000000000000001 to 0.1, and -0.0 to 0, while 16777217 lies above
        /// 16777216 and 0.1 below 0.10000000149011612, which a float ties, as a <c>REAL</c> column does.</item>
        /// <item><b>A boolean as itself</b>, under a <c>BOOLEAN</c> column, <c>RETURNING BOOLEAN</c> and the text cast to
        /// <c>BOOLEAN</c>: true equal to true alone, false below true.</item>
        /// </list>
        /// </summary>
        [Fact, CosmosPins("Calcite.ScalarsCompareByValue")]
        public void ScalarsReadAsTheirTypeCompareByValue()
        {
            using var connection = MaterialisedTable.Open();
            void Compares(MaterialisedTable table, Func<string, string> reading, int[] signs, string because) =>
                Compared(connection, table, reading).Should().Equal(Ordered(signs), because);

            static string Column(string place) => $"\"{place}\"";

            // The integers each reading reads, by value, across its type's range.
            (string, string)[] small = [("0", "1"), ("-1", "0"), ("0", "-1"), ("-32768", "32767"), ("32767", "-32768"), ("7", "7")];
            int[] smallSigns = [-1, -1, 1, -1, 1, 0];
            (string, string)[] wide = [("-2147483648", "2147483647"), ("2147483647", "-2147483648"), ("2147483647", "2147483646")];
            int[] wideSigns = [-1, 1, 1];
            (string, string)[] longs = [("2147483647", "2147483648"), ("-2147483649", "-2147483648"), ("9007199254740992", "9007199254740993"),
                ("-9007199254740993", "-9007199254740992"), ("9223372036854775806", "9223372036854775807"), ("-9223372036854775808", "-9223372036854775807"),
                ("9223372036854775807", "-9223372036854775808"), ("9007199254740993", "9007199254740993")];
            int[] longSigns = [-1, -1, -1, -1, -1, -1, 1, 0];
            // Written with a point, a number is read as its whole double.
            (string, string)[] pointed = [("9007199254740993.0", "9007199254740992"), ("9007199254740993.0", "9007199254740993"), ("6.0000000000000001", "6"), ("-0.0", "0")];
            int[] pointedSigns = [0, -1, 0, 0];

            Compares(Pairs(SqlTypeName.SMALLINT, [.. small, .. pointed[2..]]), Column, [.. smallSigns, .. pointedSigns[2..]], "SMALLINT");
            Compares(Pairs(SqlTypeName.INTEGER, [.. small, .. wide, .. pointed[2..]]), Column, [.. smallSigns, .. wideSigns, .. pointedSigns[2..]], "INTEGER");
            Compares(Pairs(SqlTypeName.BIGINT, [.. small, .. wide, .. longs, .. pointed]), Column, [.. smallSigns, .. wideSigns, .. longSigns, .. pointedSigns], "BIGINT");
            Compares(Documents([.. small, .. wide]), p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING INTEGER)", [.. smallSigns, .. wideSigns], "RETURNING INTEGER");
            Compares(Documents([.. longs[2..]]), p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING BIGINT)", [.. longSigns[2..]], "RETURNING BIGINT, over numbers an int does not hold");
            Compares(Documents([.. small, .. wide, ("\"7\"", "\"8\""), ("\" 7\"", "7")]), p => $"CAST({Text(p)} AS INTEGER)", [.. smallSigns, .. wideSigns, -1, 0], "the text cast to INTEGER");
            Compares(Documents([.. small, .. wide, .. longs, ("\"9007199254740993\"", "\"9007199254740992\"")]), p => $"CAST({Text(p)} AS BIGINT)",
                [.. smallSigns, .. wideSigns, .. longSigns, 1], "the text cast to BIGINT");

            // RETURNING and the text casts read an integer written as digits within the type and raise on any other number,
            // and a column on a number past its range or one whose double is not whole.
            foreach (var (name, reading, other, values) in new (string, Func<string, string>, string, string[])[]
            {
                ("RETURNING INTEGER", p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING INTEGER)", "1", ["42.0", "0.5", "2147483648"]),
                ("RETURNING BIGINT", p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING BIGINT)", "4294967297", ["4294967296.0", "0.5", "9223372036854775808"]),
                ("the text cast to INTEGER", p => $"CAST({Text(p)} AS INTEGER)", "1", ["42.0", "0.5", "2147483648"]),
                ("the text cast to BIGINT", p => $"CAST({Text(p)} AS BIGINT)", "1", ["4294967296.0", "0.5", "9223372036854775808"]),
            })
                foreach (var value in values)
                    Documents((value, other)).Values(connection, $"{reading("a")} < {reading("b")}").Should().AllBeAssignableTo<Exception>($"{name} over {value}");
            foreach (var (type, value) in new[] { (SqlTypeName.SMALLINT, "32768"), (SqlTypeName.INTEGER, "2147483648"), (SqlTypeName.INTEGER, "0.5"), (SqlTypeName.BIGINT, "9223372036854775808") })
                Pairs(type, (value, "1")).Values(connection, "\"a\" < \"b\"").Should().AllBeAssignableTo<Exception>($"a {type.getName()} column over {value}");

            // Two TINYINT values compare as unsigned bytes, one against a literal by its value; a number written with a point is
            // read as its whole double, as by the other integer types, and compared so. RETURNING TINYINT raises over every
            // number, a box Calcite cannot take as a byte, so a TINYINT reading compares as its column does.
            var tiny = Pairs(SqlTypeName.TINYINT, ("-1", "0"), ("0", "-1"), ("-128", "127"), ("-2", "-1"), ("5", "-5"), ("7", "7"), ("-1.0", "0"), ("5.0", "-5"));
            Compares(tiny, Column, [1, -1, 1, -1, -1, 0, 1, -1], "two TINYINT values compare as unsigned bytes");
            tiny.Ask(connection, "\"a\" < 0", "CAST(\"a\" AS INTEGER) < CAST(\"b\" AS INTEGER)").Should().Equal(["TFTTFFTF", "TFTTFFTF"], "against a literal, or cast, by value");
            foreach (var (a, b) in new[] { ("-1", "0"), ("7", "7"), ("5", "-5") })
                Documents((a, b)).Values(connection, "JSON_VALUE(\"d\", '$.a' RETURNING TINYINT) < JSON_VALUE(\"d\", '$.b' RETURNING TINYINT)")
                    .Should().AllBeAssignableTo<Exception>($"RETURNING TINYINT over {a} and {b}");

            // Doubles, not floats: a float ties 16777217 with 16777216 and 0.1 with 0.10000000149011612, which a double parts.
            (string, string)[] doubles = [("0", "1"), ("1.5", "2.5"), ("9007199254740992", "9007199254740993"), ("-9007199254740993", "-9007199254740992"),
                ("9223372036854775807", "9223372036854775808"), ("0.1", "0.10000000000000001"), ("-0.0", "0"), ("9007199254740993.0", "9007199254740993"),
                ("16777217", "16777216"), ("0.1", "0.10000000149011612")];
            int[] doubleSigns = [-1, -1, 0, 0, 0, 0, 0, 0, 1, -1];
            foreach (var type in new[] { SqlTypeName.DOUBLE, SqlTypeName.FLOAT })
                Compares(Pairs(type, doubles), Column, doubleSigns, type.getName());
            foreach (var type in new[] { "DOUBLE", "FLOAT" })
                Compares(Documents(("0.1", "0.1"), ("1.5", "2.5"), ("2.5", "1.5"), ("0.1", "0.10000000000000001"), ("0.1", "0.10000000149011612"), ("1.0000001", "1.00000011920928955078125")),
                    p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING {type})", [0, -1, 1, 0, -1, -1], $"RETURNING {type}, over numbers written with a point");
            Compares(Pairs(SqlTypeName.REAL, ("16777217", "16777216"), ("0.1", "0.10000000149011612")), Column, [0, 0], "REAL, which compares floats");

            // A boolean as itself.
            (string, string)[] booleans = [("true", "true"), ("true", "false"), ("false", "true"), ("false", "false")];
            int[] booleanSigns = [0, 1, -1, 0];
            Compares(Pairs(SqlTypeName.BOOLEAN, booleans), Column, booleanSigns, "BOOLEAN");
            Compares(Documents(booleans), p => $"JSON_VALUE(\"d\", '$.{p}' RETURNING BOOLEAN)", booleanSigns, "RETURNING BOOLEAN");
            Compares(Documents([.. booleans.Select(b => (b.Item1, $"\"{b.Item2}\""))]), p => $"CAST({Text(p)} AS BOOLEAN)", booleanSigns, "the text cast to BOOLEAN");
        }

        /// <summary>
        /// A double that is NaN compares as nothing alike, itself included: <c>=</c>, <c>&lt;</c>, <c>&lt;=</c>,
        /// <c>&gt;</c> and <c>&gt;=</c> FALSE and <c>&lt;&gt;</c> TRUE, whether the text <c>'NaN'</c> cast to <c>DOUBLE</c>,
        /// <c>SQRT</c> or <c>POWER</c> of a negative, or <c>0/0</c> over a <c>FLOAT</c>, <c>REAL</c> or <c>DOUBLE</c> column.
        /// </summary>
        [Fact, CosmosPins("Calcite.ANaNComparesAsNothingAlike")]
        public void ANaNComparesAsNothingAlike()
        {
            using var connection = MaterialisedTable.Open();
            void Apart(MaterialisedTable table, Func<string, string> reading) =>
                Compared(connection, table, reading).Should().Equal(Each(1, 'F', 'T', 'F', 'F', 'F', 'F'), reading("v"));

            Apart(Twice("\"NaN\""), p => $"CAST({Text(p)} AS DOUBLE)");
            Apart(Twice("-1"), p => $"POWER(JSON_VALUE(\"d\", '$.{p}' RETURNING DECIMAL), 0.5)");
            foreach (var type in new[] { SqlTypeName.INTEGER, SqlTypeName.BIGINT, SqlTypeName.DECIMAL, SqlTypeName.DOUBLE })
                Apart(Columns(type, "-1"), p => $"SQRT(\"{p}\")");
            foreach (var type in new[] { SqlTypeName.FLOAT, SqlTypeName.REAL, SqlTypeName.DOUBLE })
                Apart(Columns(type, "0"), p => $"(\"{p}\" / \"{p}\")");
        }

    }

}
