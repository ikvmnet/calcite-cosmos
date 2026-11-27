using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Sql;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using FluentAssertions;

using org.apache.calcite.sql.type;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Measurements
{

    /// <summary>
    /// What a raw reading compares as: the value the service holds, in each of the three columns the IR reads as
    /// <c>raw</c>, against a string, a number and a boolean.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One reading, three columns.</b> <c>CosmosPredicateLoader</c> reads a promoted path's <c>VARIANT</c>, an
    /// <c>ANY</c> and a field typed <c>VARCHAR</c> alike, as the value the service holds. Each is filled by its own
    /// reader — <c>GetVariant</c>, <c>GetNatural</c>, <c>GetString</c> — and Calcite compares each by its own rules, so a
    /// raw reading's answer on a cell is the union of three.
    /// </para>
    /// <para>
    /// No service: an in-process table whose column holds what the reader made of each value. The values are every JSON
    /// type, strings that differ from <c>bikes</c> by case or a trailing space, and U+E000, U+FFFD and U+1F600, where the
    /// two string orders part.
    /// </para>
    /// </remarks>
    public class CalciteVariantMeasurementTests
    {

        /// <summary>
        /// The values, by index: seven strings, 0–6; 42 and 42.0, 7–8; the booleans, 9–10; an object, an array, a null
        /// and an absent path, 11–14.
        /// </summary>
        static readonly string?[] Values =
        {
            "\"bikes\"", "\"Bikes\"", "\"bikes \"", "\"\"", "\"\\uE000\"", "\"\\uFFFD\"", "\"\\uD83D\\uDE00\"",
            "42", "42.0", "true", "false", "{\"a\":1}", "[1]", "null", null,
        };

        /// <summary>The strings, a null and an absent path: what a <c>VARCHAR</c> column reads.</summary>
        static readonly string?[] Strings = Values.Take(7).Append("null").Append(null).ToArray();

        /// <summary>The raw reading through a column, as the row S's raw rules read states it (<see cref="CosmosRawColumn"/>), which these tests hold.</summary>
        static CosmosRawColumn Column(string name) => CosmosAxioms.All.Single(a => a.Id == "Calcite.RawNullIsSqlNull").Columns!.Single(c => c.Name == name);

        /// <summary>The cast of the raw value to text through a column, as its row states it.</summary>
        static CosmosRawColumn Cast(string name) => CosmosAxioms.All.Single(a => a.Id == "Calcite.CastOfARawValueToText").Columns!.Single(c => c.Name == name);

        /// <summary>
        /// A value of each class but a string answered alike, and a stored null and an absent path SQL null, as every column
        /// reads them: what the table says a column makes of each.
        /// </summary>
        static Dictionary<CosmosValueClass, string> Kinds(string text, string others, string? structure = null) =>
            CosmosRawColumn.Kinds(text, others, others, structure ?? others, CosmosCalciteReading.Null, CosmosCalciteReading.Null);

        /// <summary>
        /// A raw value is equal to a string where it is the string with the same UTF-16 units, and to nothing else: not
        /// another case, not a trailing space, not a number or a boolean.
        /// </summary>
        [Fact, CosmosPins("Calcite.RawStringEqualityIsOrdinal")]
        public void ARawValueIsEqualToTheStringOfItsUnitsAlone()
        {
            using var connection = MaterialisedTable.Open();

            foreach (var type in new[] { SqlTypeName.VARIANT, SqlTypeName.ANY })
                MaterialisedTable.Of(type, Values).Ask(connection, "\"v\" = 'bikes'", "\"v\" <> 'bikes'", "\"v\" = U&'\\E000'").Should().Equal(
                    new[] { "TFFFFFFFFFFFFUU", "FTTTTTTTTTTTTUU", "FFFFTFFFFFFFFUU" }, type.getName());

            var varchar = MaterialisedTable.Of(SqlTypeName.VARCHAR, Strings);
            varchar.Ask(connection, "\"v\" = 'bikes'", "\"v\" <> 'bikes'").Should().Equal("TFFFFFFUU", "FTTTTTTUU");
            (varchar.Failure(connection, "\"v\" = U&'\\E000'")?.Message).Should().Contain("different charsets", "a VARCHAR column is Latin-1, and a literal beyond it is another");
        }

        /// <summary>
        /// A null and an absent path are SQL null in each column. A value of another type is unequal; an ordering across
        /// types raises; a <c>VARCHAR</c> column reads a string alone, failing over anything else whatever it is compared with,
        /// as a <c>CHAR</c> column does, and orders it by its UTF-16 units against a literal, another <c>VARCHAR</c> column
        /// and the accessor's text alike; and a <c>VARIANT</c> has no ordering, and is equal
        /// to a number boxed with its own SQL type alone. Within a type <c>ANY</c> orders as the type, and a number in its
        /// box: a long by its value, any other number by its double's.
        /// </summary>
        /// <remarks>
        /// <c>GetVariant</c> boxes an integer as <c>BIGINT</c> and any other number as <c>DOUBLE</c>, and the validator
        /// takes no bare number or boolean beside a <c>VARIANT</c>. Boxed, <c>42</c> is an <c>INTEGER</c>, equal to
        /// nothing a document holds.
        /// </remarks>
        [Fact, CosmosPins("Calcite.RawNullIsSqlNull")]
        public void ARawNullIsSqlNullAndAnotherTypeIsUnequal()
        {
            using var connection = MaterialisedTable.Open();
            var variant = MaterialisedTable.Of(SqlTypeName.VARIANT, Values);
            var any = MaterialisedTable.Of(SqlTypeName.ANY, Values);
            var varchar = MaterialisedTable.Of(SqlTypeName.VARCHAR, Strings);

            variant.Ask(connection, "\"v\" IS NULL", "\"v\" = CAST(42 AS VARIANT)", "\"v\" = CAST(CAST(42 AS BIGINT) AS VARIANT)", "\"v\" = CAST(CAST(42 AS DOUBLE) AS VARIANT)", "\"v\" = CAST(TRUE AS VARIANT)").Should().Equal(
                "FFFFFFFFFFFFFTT", "FFFFFFFFFFFFFUU", "FFFFFFFTFFFFFUU", "FFFFFFFFTFFFFUU", "FFFFFFFFFTFFFUU");
            (variant.Failure(connection, "\"v\" = 42")?.Message).Should().Contain("Cannot apply '='", "a number is not compared with a VARIANT unboxed");
            (variant.Failure(connection, "\"v\" = TRUE")?.Message).Should().Contain("Cannot apply '='", "nor is a boolean");

            var none = MaterialisedTable.Of(SqlTypeName.VARIANT, new string?[0]);
            foreach (var op in new[] { "<", "<=", ">", ">=" })
                (none.Failure(connection, $"\"v\" {op} 'bikes'")?.Message).Should().Contain("VariantValue", $"{op} over a VARIANT has no method to call, whatever the rows hold");
            Column("VARIANT").Compiles.Should().Equal(CosmosRawColumn.Comparisons(true, false));
            foreach (var name in new[] { "ANY", "VARCHAR" })
                Column(name).Compiles.Should().Equal(CosmosRawColumn.Comparisons(true, true), $"{name} compiles every comparison");

            any.Ask(connection, "\"v\" IS NULL", "\"v\" = 42", "\"v\" = TRUE").Should().Equal("FFFFFFFFFFFFFTT", "FFFFFFFTTFFFFUU", "FFFFFFFFFTFFFUU");

            // Within a type ANY orders as the type, a string by its UTF-16 units; across types it raises.
            MaterialisedTable.Of(SqlTypeName.ANY, Strings).Ask(connection, "\"v\" < 'bikes'", "\"v\" < U&'\\E000'").Should().Equal("FTFTFFFUU", "TTTTFFTUU");
            MaterialisedTable.Of(SqlTypeName.ANY, new[] { "42", "42.0", "null", null }).Ask(connection, "\"v\" < 42.5", "\"v\" > 42.5").Should().Equal("TTUU", "FFUU");
            MaterialisedTable.Of(SqlTypeName.ANY, new[] { "true", "false", "null", null }).Ask(connection, "\"v\" < TRUE").Should().Equal("FTUU");

            // A number in its box: a long by its value, and any other by its double's, 2^53 + 1 written with a point being 2^53.
            MaterialisedTable.Of(SqlTypeName.ANY, ["9007199254740993", "9007199254740993.0", "0.1"]).Ask(connection, "\"v\" = 9007199254740993", "\"v\" < 9007199254740993",
                "\"v\" = 0.1", "\"v\" > 0.1").Should().Equal("TFF", "FTT", "FFF", "TTT");

            // Two doubles compare by Double.compareTo, which puts a stored -0.0 below a double 0; mixed boxes by their values.
            MaterialisedTable.Of(SqlTypeName.ANY, ["-0.0", "0.0", "0"]).Ask(connection, "\"v\" < 0E0", "\"v\" = 0E0", "\"v\" < 0", "\"v\" = 0").Should().Equal("TFF", "FTT", "FFF", "TTT");
            var (text, numbers, booleans, structures) = (Values.Take(1), Values.Skip(7).Take(2), Values.Skip(9).Take(2), Values.Skip(11).Take(2));
            foreach (var (literal, others) in new[] { ("'bikes'", numbers.Concat(booleans)), ("42", text.Concat(booleans)), ("TRUE", text.Concat(numbers)) })
                foreach (var value in others.Concat(structures))
                    foreach (var op in new[] { "<", "<=", ">", ">=" })
                        (MaterialisedTable.Of(SqlTypeName.ANY, new[] { value }).Failure(connection, $"\"v\" {op} {literal}")?.Message).Should().Contain("Invalid types for comparison", $"{value} {op} {literal} orders across types");

            varchar.Ask(connection, "\"v\" IS NULL", "\"v\" <> 'bikes'", "\"v\" < 'bikes'").Should().Equal("FFFFFFFTT", "FTTTTTTUU", "FTFTFFFUU");

            // A VARCHAR column orders a string by its UTF-16 units against another VARCHAR column and against the accessor's
            // text as against a literal: U+E000 and U+FFFD above U+1F600, which code point order puts above both.
            string?[][] pairs = [["\"\\uE000\"", "\"\\uD83D\\uDE00\""], ["\"\\uFFFD\"", "\"\\uD83D\\uDE00\""], ["\"bikes\"", "\"bikes \""], ["\"Bikes\"", "\"bikes\""], ["\"bikes\"", "\"bikes\""]];
            new MaterialisedTable([("v", SqlTypeName.VARCHAR), ("w", SqlTypeName.VARCHAR)], pairs.Select(p => ("{}", p)).ToArray())
                .Ask(connection, "\"v\" < \"w\"", "\"v\" = \"w\"", "\"v\" > \"w\"").Should().Equal("FFTTF", "FFFFT", "TTFFF");
            new MaterialisedTable([("v", SqlTypeName.VARCHAR)], pairs.Select(p => ($"{{\"w\":{p[1]}}}", new[] { p[0] })).ToArray())
                .Ask(connection, "\"v\" < JSON_VALUE(\"d\", '$.w')", "\"v\" = JSON_VALUE(\"d\", '$.w')", "\"v\" > JSON_VALUE(\"d\", '$.w')").Should().Equal("FFTTF", "FFFFT", "TTFFF");
            foreach (var value in Values.Skip(7).Take(6))
                FluentActions.Invoking(() => MaterialisedTable.Read(value, SqlTypeName.VARCHAR)).Should().Throw<CosmosMaterializationException>($"a VARCHAR column reads {value} as no string");

            // Two VARIANT columns ordered fail to compile whatever the rows hold, a side null or absent among them and no row
            // at all, as one against a literal does: SqlFunctions has no ordering of two Objects to call. A column ordered
            // against itself is simplified before it compiles, and answers: false or unknown under <, true or unknown under
            // <= and under NOT <.
            foreach (var op in new[] { "<", "<=", ">", ">=" })
                foreach (var predicate in new[] { $"\"v\" {op} \"w\"", $"NOT (\"v\" {op} \"w\")" })
                {
                    foreach (var rows in new (string, string?[])[][] { [("{}", ["\"bikes\"", "null"])], [("{}", ["\"bikes\"", null])], [("{}", ["42", "\"bikes\""])], [] })
                        (new MaterialisedTable([("v", SqlTypeName.VARIANT), ("w", SqlTypeName.VARIANT)], rows).Failure(connection, predicate)?.ToString())
                            .Should().Contain("NoSuchMethodException", $"{predicate} over two VARIANT columns is not compiled, over {rows.Length} rows");
                }

            var itself = new MaterialisedTable([("v", SqlTypeName.VARIANT)], [("{}", ["\"bikes\""]), ("{}", ["42"]), ("{}", ["null"]), ("{}", [null])]);
            itself.Ask(connection, "\"v\" < \"v\"", "\"v\" <= \"v\"", "NOT (\"v\" < \"v\")").Should().Equal("FFUU", "TTUU", "TTUU");
            new MaterialisedTable([("v", SqlTypeName.VARIANT)], []).Ask(connection, "\"v\" < \"v\"").Should().Equal(new[] { "" }, "a column against itself answers over no row");

            // A VARCHAR or a CHAR column fails the statement over anything but a string whatever it is compared with, another
            // column holding null or nothing among them: the reader fails on the row before anything is compared.
            foreach (var type in new[] { SqlTypeName.VARCHAR, SqlTypeName.CHAR })
                foreach (var value in Values.Skip(7).Take(6))
                    foreach (var other in new[] { "null", null })
                        foreach (var predicate in new[] { "\"v\" = \"w\"", "\"w\" < \"v\"" })
                            new MaterialisedTable([("v", type), ("w", SqlTypeName.VARCHAR)], [("{}", [value, other])]).Failure(connection, predicate)
                                .Should().BeOfType<CosmosMaterializationException>($"a {type.getName()} column holding {value} fails {predicate} beside {other ?? "nothing"}");

            Column("VARCHAR").Reads.Should().Equal(Kinds(CosmosCalciteReading.Itself, CosmosCalciteReading.Raises));
            Column("VARCHAR").Beside.Should().Equal([CosmosValueClass.String], "a VARCHAR column is raw beside a string alone");
            Column("VARCHAR").Across.Should().BeEmpty("a VARCHAR column reads no value of another type than a string");
            foreach (var name in new[] { "VARIANT", "ANY" })
            {
                Column(name).Reads.Should().Equal(Kinds(CosmosCalciteReading.Itself, CosmosCalciteReading.Itself), $"{name} answers for a value of every kind above");
                Column(name).Beside.Should().Equal(CosmosRawColumn.Literals, $"{name} is raw beside a literal of every class");
            }

            // Across types an equality is unequal, and ANY's ordering fails; each compares a value as its type.
            Column("VARIANT").Across.Should().Equal(CosmosRawColumn.AcrossTypes(Truths.False));
            Column("ANY").Across.Should().Equal(CosmosRawColumn.AcrossTypes(Truths.False, Truths.Raises));
            new[] { "VARIANT", "ANY", "VARCHAR" }.Select(name => Column(name)).Should().OnlyContain(c => c.AsType && c.Reader == PredicateAtom.RawReader);
        }

        /// <summary>
        /// A cast of a raw value to text is each column's own: a string is itself and a null null in each; a <c>VARIANT</c>
        /// casts a number and a boolean to null and raises over a structure, whatever the cast is compared with; an <c>ANY</c>
        /// renders each as Java renders the
        /// reader's box, a long in its digits and any other number as its double; and a <c>VARCHAR</c> column reads a string
        /// alone.
        /// </summary>
        [Fact, CosmosPins("Calcite.CastOfARawValueToText")]
        public void ACastOfARawValueToTextIsEachColumnsOwn()
        {
            using var connection = MaterialisedTable.Open();
            var scalars = Values.Take(11).Concat(Values.Skip(13)).Append("99999999999999999999").Append("9223372036854775807").ToArray();
            string[] asked = [.. new[] { "IS NULL", "= 'bikes'", "= '42'", "= '42.0'", "= 'true'", "= '1.0E20'", "= '9223372036854775807'", "< 'a'" }.Select(t => "CAST(\"v\" AS VARCHAR) " + t)];

            MaterialisedTable.Of(SqlTypeName.VARIANT, scalars).Ask(connection, asked).Should().Equal(
                "FFFFFFFTTTTTTTT", "TFFFFFFUUUUUUUU", "FFFFFFFUUUUUUUU", "FFFFFFFUUUUUUUU", "FFFFFFFUUUUUUUU", "FFFFFFFUUUUUUUU", "FFFFFFFUUUUUUUU", "FTFTFFFUUUUUUUU");
            MaterialisedTable.Of(SqlTypeName.ANY, scalars).Ask(connection, asked).Should().Equal(
                "FFFFFFFFFFFTTFF", "TFFFFFFFFFFUUFF", "FFFFFFFTFFFUUFF", "FFFFFFFFTFFUUFF", "FFFFFFFFFTFUUFF", "FFFFFFFFFFFUUTF", "FFFFFFFFFFFUUFT", "FTFTFFFTTFFUUTT");
            MaterialisedTable.Of(SqlTypeName.ANY, Values.Skip(11).Take(2)).Ask(connection, "CAST(\"v\" AS VARCHAR) = '{a=1}'", "CAST(\"v\" AS VARCHAR) = '[1]'").Should().Equal("TF", "FT");
            foreach (var structure in Values.Skip(11).Take(2))
                (MaterialisedTable.Of(SqlTypeName.VARIANT, [structure]).Failure(connection, "CAST(\"v\" AS VARCHAR) IS NULL")?.Message).Should().Contain("VariantValue", $"a VARIANT casts no {structure}");

            // The cast fails whatever it is compared with, either way round: a null and an absent text, and a VARCHAR column
            // holding null or nothing.
            foreach (var structure in Values.Skip(11).Take(2))
                foreach (var (document, other) in new[] { ("{}", (string?)null), ("{\"w\":null}", "null") })
                    foreach (var predicate in new[] { "CAST(\"v\" AS VARCHAR) = JSON_VALUE(\"d\", '$.w')", "JSON_VALUE(\"d\", '$.w') < CAST(\"v\" AS VARCHAR)",
                        "CAST(\"v\" AS VARCHAR) <> \"w\"", "\"w\" = CAST(\"v\" AS VARCHAR)" })
                        (new MaterialisedTable([("v", SqlTypeName.VARIANT), ("w", SqlTypeName.VARCHAR)], [(document, [structure, other])]).Failure(connection, predicate)?.Message)
                            .Should().Contain("VariantValue", $"{predicate} over {structure} beside {other ?? "nothing"}");

            MaterialisedTable.Of(SqlTypeName.VARCHAR, Strings).Ask(connection, asked[0], asked[1], asked[^1]).Should().Equal("FFFFFFFTT", "TFFFFFFUU", "FTFTFFFUU");
            MaterialisedTable.Of(SqlTypeName.VARCHAR, ["42"]).Failure(connection, asked[0]).Should().BeOfType<CosmosMaterializationException>("a VARCHAR column reads no number");
            foreach (var type in new[] { SqlTypeName.VARCHAR, SqlTypeName.CHAR })
                new MaterialisedTable([("v", type), ("w", SqlTypeName.VARCHAR)], [("{}", ["42", null])]).Failure(connection, "CAST(\"v\" AS VARCHAR) = \"w\"")
                    .Should().BeOfType<CosmosMaterializationException>($"nor a {type.getName()} column's beside a column holding nothing");

            // The columns the cells' union reads are what this measures.
            Cast("VARIANT").Reads.Should().Equal(Kinds(CosmosCalciteReading.Itself, CosmosCalciteReading.Null, CosmosCalciteReading.Raises));
            Cast("ANY").Reads.Should().Equal(Kinds(CosmosCalciteReading.Itself, CosmosCalciteReading.Renders));
            Cast("VARCHAR").Reads.Should().Equal(Kinds(CosmosCalciteReading.Itself, CosmosCalciteReading.Raises));

            // Each compares the text it renders, beside a string, every comparison compiling: the VARIANT's ordering too.
            new[] { "VARIANT", "ANY", "VARCHAR" }.Select(Cast).Should().OnlyContain(c => c.AsType == false && c.Reader == PredicateAtom.CastReader("VARCHAR", PredicateAtom.RawReader)
                && c.Beside.SequenceEqual(new[] { CosmosValueClass.String }) && c.Compiles.All(t => t.Value) && c.Compiles.Count == 5 && c.Across.Count == 0);
        }

        /// <summary>
        /// A <c>VARIANT</c> equals a value cast to <c>VARIANT</c> only in its own box: a stored integer, boxed <c>BIGINT</c>,
        /// the integer cast to <c>BIGINT</c> first and nothing else, a fraction, boxed <c>DOUBLE</c>, a <c>DOUBLE</c>, a boolean,
        /// boxed <c>BOOLEAN</c>, <c>TRUE</c>, and a string a string, the <c>CHAR</c> literal <c>'42'</c> among them; so an
        /// <c>IN</c> of a number and its spelling keeps each in its own box alone. A text cast to
        /// <c>VARIANT</c> is a string box, compared and tested for null as the text. <c>RETURNING VARIANT</c> holds what it
        /// reads in no box, unequal to every boxed value.
        /// </summary>
        [Fact, CosmosPins("Calcite.VariantEqualsOnlyItsOwnBox")]
        public void AVariantEqualsOnlyItsOwnBox()
        {
            using var connection = MaterialisedTable.Open();
            var variant = MaterialisedTable.Of(SqlTypeName.VARIANT, ["42", "\"42\"", "42.0", "true", "null", null]);
            variant.Ask(connection, "\"v\" = CAST(CAST(42 AS BIGINT) AS VARIANT)", "\"v\" = CAST(42 AS VARIANT)", "\"v\" = CAST(CAST(42 AS DOUBLE) AS VARIANT)",
                "\"v\" = CAST(CAST(42 AS DECIMAL(3, 1)) AS VARIANT)", "\"v\" = CAST('42' AS VARIANT)",
                "\"v\" IN (CAST(CAST(42 AS BIGINT) AS VARIANT), CAST('42' AS VARIANT))", "\"v\" = CAST(TRUE AS VARIANT)", "\"v\" <> CAST(TRUE AS VARIANT)").Should().Equal(
                "TFFFUU", "FFFFUU", "FFTFUU", "FFFFUU", "FTFFUU", "TTFFUU", "FFFTUU", "TTTFUU");

            // A text cast to VARIANT is a string box: equal to a boxed string as the text is, null where the text is.
            var text = MaterialisedTable.Of(SqlTypeName.VARCHAR, Strings);
            text.Ask(connection, "CAST(\"v\" AS VARIANT) = CAST('bikes' AS VARIANT)", "CAST(\"v\" AS VARIANT) <> CAST('bikes ' AS VARIANT)", "CAST(\"v\" AS VARIANT) IS NULL")
                .Should().Equal(text.Ask(connection, "\"v\" = 'bikes'", "\"v\" <> 'bikes '", "\"v\" IS NULL"));

            // A box of each type the row names is null where what it holds is, each measured apart (boxnull, G8).
            foreach (var (type, held) in new[] { (SqlTypeName.VARCHAR, "\"a\""), (SqlTypeName.BOOLEAN, "true"), (SqlTypeName.INTEGER, "7"), (SqlTypeName.BIGINT, "7"),
                (SqlTypeName.DOUBLE, "2.5"), (SqlTypeName.DECIMAL, "2.5") })
            {
                CosmosAxioms.Get("Calcite.VariantEqualsOnlyItsOwnBox").NullThrough.Should().Contain(type.getName());
                MaterialisedTable.Of(type, [held, null]).Ask(connection, "CAST(\"v\" AS VARIANT) IS NULL", "\"v\" IS NULL").Should().Equal("FT", "FT");
            }

            CosmosAxioms.Get("Calcite.VariantEqualsOnlyItsOwnBox").NullThrough.Should().HaveCount(6);

            // RETURNING VARIANT holds what it reads in no box, where a VARIANT column holding the same is boxed: so it is no raw
            // value, and the loader reads it as a RETURNING of its own type.
            string[] boxes = ["CAST('bikes' AS VARIANT)", "CAST(CAST(42 AS BIGINT) AS VARIANT)", "CAST(42 AS VARIANT)", "CAST(TRUE AS VARIANT)"];
            var returned = MaterialisedTable.Of(["{\"v\":\"bikes\"}", "{\"v\":42}", "{\"v\":true}", "{\"v\":{\"a\":1}}", "{\"v\":null}", "{}"]);
            returned.Ask(connection, [.. boxes.SelectMany(boxed => new[] { $"JSON_VALUE(\"d\", '$.v' RETURNING VARIANT) = {boxed}", $"JSON_VALUE(\"d\", '$.v' RETURNING VARIANT) <> {boxed}" })])
                .Should().Equal("FFFUUU", "TTTUUU", "FFFUUU", "TTTUUU", "FFFUUU", "TTTUUU", "FFFUUU", "TTTUUU");
            returned.Ask(connection, "JSON_VALUE(\"d\", '$.v' RETURNING VARIANT) IS NULL").Should().Equal("FFFTTT");
            MaterialisedTable.Of(SqlTypeName.VARIANT, ["\"bikes\"", "42", "true"]).Ask(connection, [.. new[] { boxes[0], boxes[1], boxes[3] }.Select(boxed => "\"v\" = " + boxed)])
                .Should().Equal("TFF", "FTF", "FFT");
        }

        /// <summary>
        /// A numeric cast of a raw value is each column's own, which no row states, so the shared cast rule reads none
        /// (<c>measuredcast</c>, h15b) and no window of the stored number is stated of one: an <c>ANY</c> converts the Java
        /// number the reader built, wrapping a long beyond an
        /// int and holding a double at the limit, and parses a string; a <c>VARIANT</c> raises beyond the type and casts a
        /// string to null; a <c>VARCHAR</c> column refuses a number.
        /// </summary>
        [Fact]
        public void ACastOfARawNumberIsEachColumnsOwn()
        {
            using var connection = MaterialisedTable.Open();
            MaterialisedTable.Of(SqlTypeName.ANY, ["4294967297", "1e30", "2.5", "\"7\""]).Ask(connection, "CAST(\"v\" AS INTEGER) = 1", "CAST(\"v\" AS INTEGER) = 2147483647",
                "CAST(\"v\" AS INTEGER) = 2", "CAST(\"v\" AS INTEGER) = 7").Should().Equal("TFFF", "FTFF", "FFTF", "FFFT");
            MaterialisedTable.Of(SqlTypeName.VARIANT, ["4294967296"]).Failure(connection, "CAST(\"v\" AS INTEGER) > 0").Should().BeOfType<java.lang.ArithmeticException>();
            MaterialisedTable.Of(SqlTypeName.VARIANT, ["\"7\""]).Ask(connection, "CAST(\"v\" AS INTEGER) IS NULL").Should().Equal("T");
            MaterialisedTable.Of(SqlTypeName.VARCHAR, ["30"]).Failure(connection, "CAST(\"v\" AS INTEGER) > 0").Should().BeOfType<CosmosMaterializationException>();
        }

    }

}
