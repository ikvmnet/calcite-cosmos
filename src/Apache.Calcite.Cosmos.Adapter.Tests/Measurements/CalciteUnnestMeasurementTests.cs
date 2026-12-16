using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Tests.Sql;

using FluentAssertions;

using org.apache.calcite.sql.type;

using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Measurements
{

    /// <summary>
    /// What Calcite's traversal of an array yields in process: <c>UNNEST</c> of a plain <c>JSON_QUERY … RETURNING VARCHAR
    /// ARRAY</c>, without ordinality and with it, the element a condition over a correlate reads.
    /// </summary>
    /// <remarks>
    /// In process, over <see cref="MaterialisedTable"/>'s document column, as <see cref="CalciteItemMeasurementTests"/> measures
    /// an index: no service call, the traversal Calcite's own, in the correlate's form and in the form Calcite's
    /// decorrelation merges it into.
    /// </remarks>
    public class CalciteUnnestMeasurementTests
    {

        /// <summary>
        /// The values an element holds: strings a cast, a trim or a pattern reads apart, a number beyond an int, an empty one,
        /// control characters, a boolean's spellings, a non-ASCII character and a surrogate pair; and a null.
        /// </summary>
        static readonly string[] Values =
        [
            "\"1\"", "\" 1\"", "\"1 \"", "\"+1\"", "\"-0\"", "\"01\"", "\"1.0\"", "\"1e0\"", "\"2147483648\"", "\"x\"", "\"\"", "\"\\t7\\n\"", "\"true\"",
            "\" TRUE \"", "\"abc\"", "\"\\u00e9\"", "\"\\ud83d\\ude00\"", "null",
        ];

        /// <summary>Each reading measured, over a value written <c>{0}</c>: the value itself, each test and each call.</summary>
        static readonly string[] Readings =
        [
            "{0}", "{0} = '1'", "{0} <> 'x'", "{0} < 'b'", "{0} IN ('1', 'x')", "{0} IS NULL", "{0} LIKE '1%'", "{0} LIKE '_'", "CAST({0} AS INTEGER)",
            "CAST({0} AS BIGINT)", "CAST({0} AS DOUBLE)", "CAST({0} AS BOOLEAN)", "CHAR_LENGTH({0})", "UPPER({0})", "TRIM({0})", "{0} || 'a'",
        ];

        /// <summary>The element types measured: <c>VARCHAR</c>, and <c>VARCHAR(1)</c>, which yields the same values uncut.</summary>
        static readonly string[] Types = ["VARCHAR", "VARCHAR(1)"];

        /// <summary>The element as a statement reads it.</summary>
        const string Element = "\"u\".\"t\"";

        /// <summary>The text accessor of a path holding the same value.</summary>
        const string Text = "JSON_VALUE(\"d\", '$.s')";

        /// <summary>
        /// Written <c>AS u(t)</c>, without ordinality, and planned as a correlate over an uncollect of the element alone, the
        /// form the binding binds, a traversal of a <c>VARCHAR</c> array of any length yields each string and null its array
        /// holds, uncut, and each reading of it, a test, a cast or a call, answers what the same reading of the text accessor
        /// answers over a path holding the same value: the value, or a raise of the same type. Over an array holding a number,
        /// a fraction, a boolean, an object or an array anywhere in it, and over an object where the array is, the traversal
        /// itself raises, so <c>COUNT(*)</c>, which reads no element, raises too; over an empty, absent or null array, and
        /// over a scalar where the array is, it yields no row.
        /// </summary>
        /// <remarks>
        /// The connection skips Calcite's decorrelation, which merges such a traversal into a form of its own
        /// (<see cref="ATraversalCalcitesDecorrelationMergesYieldsTheRenderingOfEachElement"/>), and each type's plan is
        /// checked to be the correlate's before anything is measured.
        /// </remarks>
        [Fact, CosmosPins("Calcite.AVarcharArrayYieldsItsStringsAndNullsAsTheText")]
        public void AVarcharArrayYieldsItsStringsAndNullsAsTheText()
        {
            using var connection = MaterialisedTable.Open(decorrelate: false);
            var elements = MaterialisedTable.Of(Values.Select(v => $"{{\"tags\":[{v}]}}"));
            var paths = MaterialisedTable.Of(Values.Select(v => $"{{\"s\":{v}}}"));

            foreach (var type in Types)
                foreach (var projection in new[] { Element, "COUNT(*)" })
                    ShouldBeTheCorrelate(Planned(connection, projection, type), $"{projection} over RETURNING {type} ARRAY");

            foreach (var type in Types)
            {
                // Each document's one element is one row.
                Run(connection, elements, "\"k\"", type, " ORDER BY \"k\"").Should().Equal(Values.Select((_, k) => (object)k), type);

                var read = new Dictionary<string, object?[]>();
                foreach (var reading in Readings)
                {
                    var a = read[reading] = elements.Values(connection, string.Format(reading, Element), Traversal(type));
                    var b = paths.Values(connection, string.Format(reading, Text));
                    Same(a, b).Should().BeTrue($"{string.Format(reading, "u.t")} over RETURNING {type} ARRAY answers {Shown(a)} against the text's {Shown(b)}");
                }

                // A cast raises over a string it cannot parse, so a raise is among what is measured; and no element is cut.
                read["CAST({0} AS INTEGER)"][Array.IndexOf(Values, "\"x\"")].Should().BeOfType<java.lang.NumberFormatException>(type);
                read["CHAR_LENGTH({0})"][Array.IndexOf(Values, "\"abc\"")].Should().Be(3, $"RETURNING {type} ARRAY cuts no element");
            }

            foreach (var type in Types)
            {
                Run(connection, Document("{\"tags\":[\"1\",null,\"x\"]}"), Element, type).Should().Equal(["1", null, "x"], type);

                foreach (var raising in new[] { "[1]", "[2.5]", "[true]", "[{\"a\":1}]", "[[1]]", "[\"1\",2]", "[2,\"1\"]", "{\"a\":\"1\"}" })
                {
                    var table = Document($"{{\"tags\":{raising}}}");
                    Raised(() => Run(connection, table, "COUNT(*)", type)).Should().BeOfType<InvalidCastException>($"COUNT(*) over {raising} as {type}");
                    Raised(() => Run(connection, table, Element, type)).Should().BeOfType<InvalidCastException>($"u.t over {raising} as {type}");
                }

                foreach (var none in new[] { "{\"tags\":[]}", "{}", "{\"tags\":null}", "{\"tags\":\"ab\"}", "{\"tags\":30}", "{\"tags\":true}" })
                {
                    Run(connection, Document(none), "COUNT(*)", type).Should().Equal([0L], $"COUNT(*) over {none} as {type}");
                    Run(connection, Document(none), Element, type).Should().BeEmpty($"u.t over {none} as {type}");
                }
            }
        }

        /// <summary>
        /// Written <c>WITH ORDINALITY AS u(t, o)</c>, and planned as a correlate over its uncollect, as above, a traversal of a
        /// <c>VARCHAR</c> array yields every element its array holds, numbered from one. Its strings and nulls are yielded
        /// uncut and read as the form above reads them, each reading answering as the text accessor's over a path holding the
        /// same value. Where the form above raises, it yields a number, a fraction, a boolean, an object or an array as the
        /// text of Java's rendering of it: <c>u.t = '1'</c> is true over <c>[1]</c>, and an object reads <c>{a=1}</c> where the
        /// text accessor reads null. It raises only over an object where the array is, <c>COUNT(*)</c> among them, and over an
        /// empty, absent or null array, or a scalar where the array is, yields no row. So the row the form above pins does not
        /// hold of it, and no row names this form: its element binds with its form as data and reads nothing
        /// (<c>CosmosImplementorTests.AnElementBindsWithItsTraversalsFormAsData</c>).
        /// </summary>
        [Fact]
        public void ATraversalWithOrdinalityYieldsEveryElementAndRaisesOnlyOverAnObject()
        {
            using var connection = MaterialisedTable.Open(decorrelate: false);
            var elements = MaterialisedTable.Of(Values.Select(v => $"{{\"tags\":[{v}]}}"));
            var paths = MaterialisedTable.Of(Values.Select(v => $"{{\"s\":{v}}}"));

            foreach (var type in Types)
                foreach (var projection in new[] { Element, "COUNT(*)" })
                    ShouldBeTheCorrelate(Planned(connection, projection, type, ordinality: true), $"{projection} over RETURNING {type} ARRAY WITH ORDINALITY");

            foreach (var type in Types)
            {
                Run(connection, elements, "\"k\"", type, " ORDER BY \"k\"", ordinality: true).Should().Equal(Values.Select((_, k) => (object)k), type);

                var read = new Dictionary<string, object?[]>();
                foreach (var reading in Readings)
                {
                    var a = read[reading] = elements.Values(connection, string.Format(reading, Element), Traversal(type, ordinality: true));
                    var b = paths.Values(connection, string.Format(reading, Text));
                    Same(a, b).Should().BeTrue($"{string.Format(reading, "u.t")} over RETURNING {type} ARRAY WITH ORDINALITY answers {Shown(a)} against the text's {Shown(b)}");
                }

                read["CAST({0} AS INTEGER)"][Array.IndexOf(Values, "\"x\"")].Should().BeOfType<java.lang.NumberFormatException>(type);
                read["CHAR_LENGTH({0})"][Array.IndexOf(Values, "\"abc\"")].Should().Be(3, $"RETURNING {type} ARRAY WITH ORDINALITY cuts no element");
            }

            foreach (var type in Types)
            {
                var three = Document("{\"tags\":[\"1\",null,\"x\"]}");
                Run(connection, three, Element, type, ordinality: true).Should().Equal(["1", null, "x"], type);
                Run(connection, three, "\"u\".\"o\"", type, ordinality: true).Should().Equal([1, 2, 3], type);

                foreach (var (array, yielded) in new (string, string[])[]
                {
                    ("[1]", ["1"]), ("[2.5]", ["2.5"]), ("[true]", ["true"]), ("[{\"a\":1}]", ["{a=1}"]), ("[[1]]", ["[1]"]), ("[\"1\",2]", ["1", "2"]), ("[2,\"1\"]", ["2", "1"]),
                })
                {
                    var table = Document($"{{\"tags\":{array}}}");
                    Run(connection, table, "COUNT(*)", type, ordinality: true).Should().Equal([(long)yielded.Length], $"COUNT(*) over {array} as {type} with ordinality");
                    Run(connection, table, Element, type, ordinality: true).Should().Equal(yielded, $"u.t over {array} as {type} with ordinality");
                }

                // A reading of such an element reads the rendering, not the text accessor's answer.
                Run(connection, Document("{\"tags\":[1]}"), $"{Element} = '1'", type, ordinality: true).Should().Equal([true], type);
                Run(connection, Document("{\"tags\":[{\"a\":1}]}"), $"{Element} IS NULL", type, ordinality: true).Should().Equal([false], type);
                MaterialisedTable.Of(["{\"s\":{\"a\":1}}"]).Values(connection, $"{Text} IS NULL").Should().Equal([true], "the text accessor reads an object as null");

                var object1 = Document("{\"tags\":{\"a\":\"1\"}}");
                Raised(() => Run(connection, object1, "COUNT(*)", type, ordinality: true)).Should().BeOfType<InvalidCastException>($"COUNT(*) over an object as {type} with ordinality");
                Raised(() => Run(connection, object1, Element, type, ordinality: true)).Should().BeOfType<InvalidCastException>($"u.t over an object as {type} with ordinality");

                foreach (var none in new[] { "{\"tags\":[]}", "{}", "{\"tags\":null}", "{\"tags\":\"ab\"}", "{\"tags\":30}", "{\"tags\":true}" })
                {
                    Run(connection, Document(none), "COUNT(*)", type, ordinality: true).Should().Equal([0L], $"COUNT(*) over {none} as {type} with ordinality");
                    Run(connection, Document(none), Element, type, ordinality: true).Should().BeEmpty($"u.t over {none} as {type} with ordinality");
                }
            }
        }

        /// <summary>
        /// Each element measured in the form Calcite's decorrelation merges a traversal into, the one element of its array,
        /// beside what the traversal yields of it: a string or a null itself, and a number, a boolean, an object or an array
        /// the text of its Java rendering.
        /// </summary>
        static readonly (string Element, string? Yielded)[] Renderings =
        [
            ("\"1\"", "1"), ("\"30\"", "30"), ("\"x\"", "x"), ("\"\"", ""), ("\"true\"", "true"), ("null", null), ("0", "0"), ("-0.0", "-0.0"), ("30", "30"),
            ("30.0", "30.0"), ("2.5", "2.5"), ("-1", "-1"), ("2147483648", "2147483648"), ("9007199254740993", "9007199254740993"),
            ("9223372036854775808", "9223372036854775808"), ("1e300", "1.0E300"), ("true", "true"), ("false", "false"), ("[1]", "[1]"), ("[]", "[]"),
            ("[1,\"x\",null]", "[1, x, null]"), ("{\"a\":1}", "{a=1}"), ("{}", "{}"), ("{\"a\":null,\"b\":[2.5]}", "{a=null, b=[2.5]}"),
        ];

        /// <summary>
        /// Through a connection that decorrelates, as the README's does, Calcite merges each traversal here written <c>AS
        /// u(t)</c> or <c>WITH ORDINALITY</c> with no condition on its element alone into one uncollect with pass-through
        /// fields, over a projection holding the array, and plans no correlate. That form yields every element: a string or
        /// a null itself, and a number, a boolean, an object or an array the text of its Java rendering, <c>30</c> as
        /// <c>'30'</c>, <c>1e300</c> as <c>'1.0E300'</c> and <c>{"a":1}</c> as <c>'{a=1}'</c>, where the correlate raises.
        /// A <c>DISTINCT</c> on the element reads the value itself and raises on one that is no string; <c>COUNT(*)</c>
        /// counts them all; each raises over an object where the array is. It yields the same in a row of seven fields or
        /// more, here the key, the document, three columns, the array and the element, or written <c>WITH
        /// ORDINALITY</c> two columns, the ordinal the seventh, each plan checked to pass that many fields through. Such a
        /// row is a comparable list, which casts no field it reads (CALCITE-8026), but a key of seven fields or more, which
        /// a grouping builds, casts each to <c>Comparable</c>. With the third column a <c>VARIANT</c>, as a container's
        /// partition key column is, <c>SELECT *</c>, which reads it, and a window, which copies every field, the array among
        /// them, answer the rows the correlate answers with decorrelation skipped, whether the column holds a value or null,
        /// and as many with two columns; a condition on the element alone keeps the correlate. <c>SELECT DISTINCT *</c>
        /// written <c>WITH ORDINALITY</c> groups every field but the array, seven, so it raises <c>InvalidCastException</c>
        /// where the column holds a value, merged or over the correlate such a condition keeps, and with decorrelation
        /// skipped the correlate answers; with two columns it groups six and answers. Where the statement selects just what
        /// the form yields, a sub-select's array and then the element, the uncollect is the plan's root, and reading its row
        /// raises <c>InvalidCastException</c>, where the element selected first answers, and the correlate answers both. No
        /// row names this form and nothing binds it: the binding sees through a correlate alone.
        /// </summary>
        [Fact]
        public void ATraversalCalcitesDecorrelationMergesYieldsTheRenderingOfEachElement()
        {
            using var connection = MaterialisedTable.Open();
            using var skipping = MaterialisedTable.Open(decorrelate: false);
            foreach (var type in Types)
                foreach (var projection in new[] { Element, "COUNT(*)", "DISTINCT " + Element })
                    ShouldBeMerged(Planned(connection, projection, type), $"{projection} over RETURNING {type} ARRAY");

            foreach (var type in Types)
            {
                foreach (var (element, yielded) in Renderings)
                {
                    var table = Document($"{{\"tags\":[{element}]}}");
                    Run(connection, table, Element, type).Should().Equal([yielded], $"u.t over [{element}] as {type}");
                    Run(connection, table, "COUNT(*)", type).Should().Equal([1L], $"COUNT(*) over [{element}] as {type}");
                    if (element == "null" || element.StartsWith('"'))
                        Run(connection, table, "DISTINCT " + Element, type).Should().Equal([yielded], $"DISTINCT u.t over [{element}] as {type}");
                    else
                        Raised(() => Run(connection, table, "DISTINCT " + Element, type)).Should().BeOfType<InvalidCastException>($"DISTINCT u.t over [{element}] as {type}").Which.Message.Should().Contain("System.String", $"DISTINCT u.t over [{element}] as {type}");
                }

                var three = Document("{\"tags\":[\"1\",30,null]}");
                Run(connection, three, Element, type).Should().Equal(["1", "30", null], type);
                Run(connection, three, "COUNT(*)", type).Should().Equal([3L], type);

                var object1 = Document("{\"tags\":{\"a\":\"1\"}}");
                Raised(() => Run(connection, object1, "COUNT(*)", type)).Should().BeOfType<InvalidCastException>($"COUNT(*) over an object as {type}");
                Raised(() => Run(connection, object1, Element, type)).Should().BeOfType<InvalidCastException>($"u.t over an object as {type}");

                foreach (var none in new[] { "{\"tags\":[]}", "{}", "{\"tags\":null}", "{\"tags\":\"ab\"}", "{\"tags\":30}", "{\"tags\":true}" })
                {
                    Run(connection, Document(none), "COUNT(*)", type).Should().Equal([0L], $"COUNT(*) over {none} as {type}");
                    Run(connection, Document(none), Element, type).Should().BeEmpty($"u.t over {none} as {type}");
                }
            }

            // Rows of seven fields: the key, the document, three columns, the array and the element; with ordinality, two
            // columns, the array, the element and the ordinal. Each yields what a narrower row yields.
            foreach (var type in Types)
            {
                foreach (var (element, yielded) in new[] { ("{\"a\":1}", "{a=1}"), ("[1]", "[1]"), ("30", "30") })
                {
                    var document = $"{{\"tags\":[{element}]}}";
                    Run(connection, Columns(document, 2), Element, type).Should().Equal([yielded], $"u.t over [{element}] as {type} beside two columns");
                    Run(connection, Columns(document, 3), Element, type).Should().Equal([yielded], $"u.t over [{element}] as {type} beside three columns");
                    Run(connection, Columns(document, 3), "COUNT(*)", type).Should().Equal([1L], $"COUNT(*) over [{element}] as {type} beside three columns");
                    Run(connection, Columns(document, 1), Element, type, ordinality: true).Should().Equal([yielded], $"u.t over [{element}] as {type} with ordinality beside one column");
                    Run(connection, Columns(document, 2), Element, type, ordinality: true).Should().Equal([yielded], $"u.t over [{element}] as {type} with ordinality beside two columns");
                }

                ShouldBeMerged(Planned(connection, Element, type, columns: 3), $"u.t over RETURNING {type} ARRAY beside three columns", passing: 6);
                ShouldBeMerged(Planned(connection, Element, type, ordinality: true, columns: 2), $"u.t over RETURNING {type} ARRAY with ordinality beside two columns", passing: 5);
            }

            // The third column a VARIANT, holding a value or null: SELECT * reads it, a window copies every field, and
            // SELECT DISTINCT * written WITH ORDINALITY groups every field but the array, seven, each row's {v} the VARIANT.
            const string Tags = " AS \"x\", UNNEST(JSON_QUERY(\"x\".\"d\", '$.tags' RETURNING VARCHAR ARRAY)) AS \"u\"(\"t\")";
            const string Numbered = " AS \"x\", UNNEST(JSON_QUERY(\"x\".\"d\", '$.tags' RETURNING VARCHAR ARRAY)) WITH ORDINALITY AS \"u\"(\"t\", \"o\")";
            const string Row = "0, {\"tags\":[\"x\",\"y\"]}, w, w, {v}, ";
            (string Name, string Sql, string[] Rows)[] statements =
            [
                ("SELECT *", "SELECT * FROM \"{0}\"" + Tags, [Row + "x", Row + "y"]),
                ("ROW_NUMBER()", "SELECT \"x\".\"k\", \"u\".\"t\", ROW_NUMBER() OVER (PARTITION BY \"x\".\"k\" ORDER BY \"u\".\"t\") FROM \"{0}\"" + Tags, ["0, x, 1", "0, y, 2"]),
                ("COUNT(*) OVER ()", "SELECT \"u\".\"t\", COUNT(*) OVER () FROM \"{0}\"" + Tags, ["x, 2", "y, 2"]),
                ("SELECT * WHERE u.t = 'x'", "SELECT * FROM \"{0}\"" + Tags + " WHERE \"u\".\"t\" = 'x'", [Row + "x"]),
                ("SELECT DISTINCT * WITH ORDINALITY", "SELECT DISTINCT * FROM \"{0}\"" + Numbered, [Row + "x, 1", Row + "y, 2"]),
                ("SELECT DISTINCT * WITH ORDINALITY WHERE u.t = 'x'", "SELECT DISTINCT * FROM \"{0}\"" + Numbered + " WHERE \"u\".\"t\" = 'x'", [Row + "x, 1"]),
            ];

            foreach (var value in new[] { "\"s\"", "7", null })
            {
                foreach (var (name, sql, rows) in statements)
                {
                    var what = $"{name} beside a VARIANT holding {value ?? "null"}";
                    var expected = rows.Select(r => r.Replace("{v}", value?.Trim('"') ?? "null", StringComparison.Ordinal)).ToList();
                    var kept = name.EndsWith("= 'x'", StringComparison.Ordinal);
                    var wide = string.Format(CultureInfo.InvariantCulture, sql, Variant(value, 2).AddTo(connection));
                    var plan = MaterialisedTable.Explain(connection, wide);
                    if (kept)
                        ShouldBeTheCorrelate(plan, what);
                    else
                        ShouldBeMerged(plan, what, passing: 6);

                    var correlated = string.Format(CultureInfo.InvariantCulture, sql, Variant(value, 2).AddTo(skipping));
                    ShouldBeTheCorrelate(MaterialisedTable.Explain(skipping, correlated), $"{what}, not decorrelated");
                    var answered = Rows(skipping, correlated);
                    answered.Should().Equal(expected, $"{what}, not decorrelated");

                    // Grouping seven fields builds a key that casts each to Comparable, which a VARIANT holding a value is not.
                    if (name.StartsWith("SELECT DISTINCT", StringComparison.Ordinal) && value is not null)
                        Raised(() => Rows(connection, wide)).Should().BeOfType<InvalidCastException>(what).Which.Message.Should().Contain("IComparable", what);
                    else
                        Rows(connection, wide).Should().Equal(answered, what);

                    Rows(connection, string.Format(CultureInfo.InvariantCulture, sql, Variant(value, 1).AddTo(connection))).Should().HaveCount(rows.Length, $"{what} and one column");
                }
            }

            // The uncollect the plan's root: a sub-select's columns, its array the last, and then the element.
            const string Narrowed = " FROM (SELECT \"k\", JSON_QUERY(\"d\", '$.tags' RETURNING VARCHAR ARRAY) AS \"a\" FROM \"{0}\") AS \"x\", UNNEST(\"x\".\"a\") AS \"u\"(\"t\")";
            foreach (var (selected, rows) in new[] { ("*", new[] { "0, [x, y], x", "0, [x, y], y" }), ("\"u\".\"t\", \"x\".*", ["x, 0, [x, y]", "y, 0, [x, y]"]) })
            {
                var what = $"SELECT {selected} over a sub-select's array";
                var merged = string.Format(CultureInfo.InvariantCulture, $"SELECT {selected}{Narrowed}", Document("{\"tags\":[\"x\",\"y\"]}").AddTo(connection));
                ShouldBeMerged(MaterialisedTable.Explain(connection, merged), what, passing: 2);
                if (selected == "*")
                    Raised(() => Rows(connection, merged)).Should().BeOfType<InvalidCastException>(what).Which.Message.Should().Contain("Object[]", what);
                else
                    Rows(connection, merged).Should().Equal(rows, what);

                var correlated = string.Format(CultureInfo.InvariantCulture, $"SELECT {selected}{Narrowed}", Document("{\"tags\":[\"x\",\"y\"]}").AddTo(skipping));
                ShouldBeTheCorrelate(MaterialisedTable.Explain(skipping, correlated), $"{what}, not decorrelated");
                Rows(skipping, correlated).Should().Equal(rows, $"{what}, not decorrelated");
            }
        }

        /// <summary>
        /// The <c>FROM</c> clause after the table: the table as <c>x</c>, and the traversal of its <c>tags</c> as <c>u(t)</c>,
        /// or <c>WITH ORDINALITY</c> as <c>u(t, o)</c>.
        /// </summary>
        static string Traversal(string type, bool ordinality = false) => ordinality
            ? $" AS \"x\", UNNEST(JSON_QUERY(\"x\".\"d\", '$.tags' RETURNING {type} ARRAY)) WITH ORDINALITY AS \"u\"(\"t\", \"o\")"
            : $" AS \"x\", UNNEST(JSON_QUERY(\"x\".\"d\", '$.tags' RETURNING {type} ARRAY)) AS \"u\"(\"t\")";

        static MaterialisedTable Document(string document) => MaterialisedTable.Of([document]);

        /// <summary>A table of one document beside <paramref name="count"/> <c>VARCHAR</c> columns, each holding <c>'w'</c>.</summary>
        static MaterialisedTable Columns(string document, int count) =>
            new(Enumerable.Range(1, count).Select(i => ($"c{i}", SqlTypeName.VARCHAR)).ToArray(), new[] { (document, Enumerable.Repeat<string?>("\"w\"", count).ToArray()) });

        /// <summary>
        /// A table of one document holding <c>["x","y"]</c> beside <paramref name="count"/> <c>VARCHAR</c> columns and a
        /// <c>VARIANT</c> column holding <paramref name="value"/>, or null.
        /// </summary>
        static MaterialisedTable Variant(string? value, int count) =>
            new(Enumerable.Range(1, count).Select(i => ($"c{i}", SqlTypeName.VARCHAR)).Append(("v", SqlTypeName.VARIANT)).ToArray(),
                new[] { ("{\"tags\":[\"x\",\"y\"]}", Enumerable.Repeat<string?>("\"w\"", count).Append(value).ToArray()) });

        /// <summary>
        /// The plan of a projection over a traversal of a document holding one element, beside <paramref name="columns"/>
        /// columns, as <see cref="Run"/> plans it.
        /// </summary>
        static string Planned(DbConnection connection, string projection, string type, bool ordinality = false, int columns = 0) =>
            MaterialisedTable.Explain(connection, $"SELECT {projection} FROM \"{Columns("{\"tags\":[\"1\"]}", columns).AddTo(connection)}\"{Traversal(type, ordinality)}");

        /// <summary>
        /// Holds a plan to the correlate's form, the one the binding binds: a <c>ClrCursorCorrelate</c> over a
        /// <c>ClrCursorUncollect</c> with no pass-through field.
        /// </summary>
        static void ShouldBeTheCorrelate(string plan, string what)
        {
            var correlate = plan.IndexOf("ClrCursorCorrelate", StringComparison.Ordinal);
            correlate.Should().BeGreaterThanOrEqualTo(0, $"{what} plans a correlate: {plan}");
            plan.IndexOf("ClrCursorUncollect", correlate, StringComparison.Ordinal).Should().BeGreaterThan(correlate, $"{what} plans an uncollect beneath its correlate: {plan}");
            plan.Should().NotContain("passthrough", $"{what} plans no merged uncollect: {plan}");
        }

        /// <summary>
        /// Holds a plan to the form Calcite's decorrelation merges a traversal into: an uncollect with pass-through fields,
        /// and no correlate; given <paramref name="passing"/>, the uncollect passes that many fields through, the array the
        /// last, so its row holds them, the element and any ordinal.
        /// </summary>
        static void ShouldBeMerged(string plan, string what, int passing = 0)
        {
            plan.Should().Contain("ClrCursorUncollect(passthrough", $"{what} plans a merged uncollect: {plan}").And.NotContain("ClrCursorCorrelate", $"{what} plans no correlate: {plan}");
            if (passing > 0)
                plan.Should().Contain($"ClrCursorUncollect(passthrough=[{{{string.Join(", ", Enumerable.Range(0, passing))}}}]", $"{what} passes {passing} fields through: {plan}");
        }

        /// <summary>
        /// The rows a statement answers, each its values as text in column order, <c>null</c> for SQL null and an array its
        /// elements in brackets, in ordinal order; a statement that fails throws.
        /// </summary>
        static List<string> Rows(DbConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            var rows = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add(string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Text(reader.GetValue(i)))));

            return [.. rows.Order(StringComparer.Ordinal)];

            static string? Text(object value) => value is object?[] elements ? $"[{string.Join(", ", elements)}]" : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// What a projection is on each row a traversal of a table's documents joins, each a value or <c>null</c>, the rest of
        /// the statement following; a statement that fails throws.
        /// </summary>
        static List<object?> Run(DbConnection connection, MaterialisedTable table, string projection, string type, string rest = "", bool ordinality = false)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {projection} FROM \"{table.AddTo(connection)}\"{Traversal(type, ordinality)}{rest}";
            var values = new List<object?>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                values.Add(reader.IsDBNull(0) ? null : reader.GetValue(0));

            return values;
        }

        /// <summary>The innermost exception an action raises, or <c>null</c> where it raises none.</summary>
        static Exception? Raised(Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (Exception e)
            {
                while (e.InnerException is Exception inner)
                    e = inner;

                return e;
            }
        }

        /// <summary>
        /// Whether two rows of values are the same: each value equal and of one type, or a raise of one type. A row that raises
        /// on every value measures nothing, so it is never the same.
        /// </summary>
        static bool Same(object?[] a, object?[] b) =>
            a.Length == b.Length && a.Any(v => v is not Exception) && a.Zip(b).All(p => p.First is Exception x ? p.Second is Exception y && x.GetType() == y.GetType() : p.First?.GetType() == p.Second?.GetType() && Equals(p.First, p.Second));

        static string Shown(object?[] values) => string.Join(",", values.Select(v => v is Exception e ? "!" + e.GetType().Name : v?.ToString() ?? "null"));

    }

}
