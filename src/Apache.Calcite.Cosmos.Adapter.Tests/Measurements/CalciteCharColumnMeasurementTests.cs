using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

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
    /// How Calcite reads a document's value into a column typed <c>CHAR(n)</c>, which the loader reads a field so typed
    /// through as the raw value, and compares it: with a string literal and with a parameter, under <c>=</c>,
    /// <c>&lt;&gt;</c> and the orderings, in <c>IN</c> and <c>BETWEEN</c>, beside a literal typed <c>VARCHAR</c>,
    /// matched by <c>LIKE</c>, under the null tests, and cast to <c>VARCHAR</c>.
    /// </summary>
    /// <remarks>
    /// No service: an in-process table whose column holds what the adapter's reader made of each value
    /// (<see cref="MaterialisedTable"/>), typed <c>CHAR(1)</c> and <c>CHAR(3)</c>. The values are strings shorter than, as
    /// long as and longer than each length, with trailing spaces, the empty string, U+0000 alone, padded and after a letter,
    /// a stored null and an absent path; and, each asked alone, what the reader fails the statement over: a lone surrogate,
    /// a number, a boolean, an object and an array.
    /// </remarks>
    public class CalciteCharColumnMeasurementTests
    {

        const string Row = "Calcite.ACharColumnComparesTheStringItHolds";

        /// <summary>The values the reader reads into the column, as JSON, <c>null</c> for an absent path.</summary>
        static readonly string?[] Stored =
        [
            "\"x\"", "\"x \"", "\"x  \"", "\"x   \"", "\"\"", "\" \"", "\"   \"", "\"\\u0000\"", "\"\\u0000  \"", "\"x\\u0000\"",
            "\"xy\"", "\"xy \"", "\"xyz\"", "\"xyzw\"", "\"w\"", "\"y\"", "\"X\"", "\"\\uFDD0\"", "null", null,
        ];

        /// <summary>What the reader fails the statement over, each asked alone: lone surrogates, numbers, booleans and structures.</summary>
        static readonly string[] Unread = ["\"\\uD800\"", "\"a\\uDC00\"", "5", "2.5", "9007199254740993", "-0.0", "true", "false", "{\"a\":1}", "[]"];

        static readonly string[] Ops = ["=", "<>", "<", "<=", ">", ">="];

        /// <summary>Literals shorter than, as long as and longer than each length, the empty string and U+0000 among them.</summary>
        static readonly string[] Literals = ["x", "", "x ", "xy", "xyz", "xyzw", "\u0000", "x\u0000", "y"];

        /// <summary>Lists of points of one length and of several.</summary>
        static readonly string[][] Lists = [["x", "y"], ["", "x "], ["x", "xyzw"], ["xyz", "x"], ["\u0000", "xy"]];

        static readonly string[] Patterns = ["x%", "x", "x__", "%", "% ", "_", "x_"];

        /// <summary>
        /// <c>BETWEEN</c>'s bounds, shorter than, as long as and longer than each length, a reversed pair among them,
        /// where comparing as written and padding part.
        /// </summary>
        static readonly (string Low, string High)[] Ranges = [("x", "xy"), ("", "x"), ("x ", "xyzw"), ("x", "y"), ("xy", "xyz"), ("y", "x"), ("\u0000", "x\u0000"), ("x\u0000", "xyzw")];

        /// <summary>
        /// Strings bound to a parameter, shorter than, as long as and longer than each length, and patterns holding a
        /// wildcard, whose matches the cut or the pad changes.
        /// </summary>
        static readonly string[] Bound = ["x", "", "x  ", "xy", "xyzw", "x\u0000", "x%", "%", "%x", "_", "x_", "x%y"];

        /// <summary>
        /// A <c>CHAR(n)</c> column holds the string the reader read, neither padded nor cut, and fails the statement
        /// over anything else; a stored null and an absent path are SQL null. Calcite compares it with a literal of its
        /// own length as a <c>VARCHAR</c> column compares, by UTF-16 unit, unpadded. Written beside it in a comparison
        /// or an <c>IN</c> list, a shorter literal it pads to the column's length, and beside a longer one it casts the
        /// column to the literal's length, padding or cutting the string held, a list's points alike at the longest's;
        /// <c>BETWEEN</c>'s bounds and a literal typed <c>VARCHAR</c> it compares as written, as a <c>VARCHAR</c>
        /// column compares. A parameter is the column's type, the string bound padded or cut to its length, in a
        /// comparison, an <c>IN</c> list, <c>BETWEEN</c>'s bounds and <c>LIKE</c>'s pattern alike. <c>LIKE</c> matches the
        /// string held, unpadded, and the cast to <c>VARCHAR</c> is that string.
        /// </summary>
        [Fact, CosmosPins(Row)]
        public void ACharColumnComparesTheStringItHolds()
        {
            using var connection = MaterialisedTable.Open();
            var held = Stored.Select(Decode).ToArray();
            var wrong = new List<string>();

            foreach (var length in new[] { 1, 3 })
            {
                var table = MaterialisedTable.Of(SqlTypeName.CHAR, length, Stored);
                var asked = new List<(string Sql, string Expected, string Varchar)>();

                // A literal: a shorter one padded to the column's length, one of the length as written, and a longer one
                // compared with the column cast to its length.
                foreach (var literal in Literals)
                    foreach (var op in Ops)
                        asked.Add(($"\"v\" {op} {Sql(literal)}",
                            Letters(held, s => Compare(op, literal.Length > length ? Cut(s, literal.Length) : s, Cut(literal, Math.Max(literal.Length, length)))),
                            literal.Length == length ? Letters(held, s => Compare(op, s, literal)) : ""));

                // A list's points padded to the longest of them and the column's length, the column cast to the longest where
                // that is longer.
                foreach (var points in Lists)
                {
                    var longest = Math.Max(points.Max(p => p.Length), length);
                    asked.Add(($"\"v\" IN ({string.Join(", ", points.Select(Sql))})",
                        Letters(held, s => points.Any(p => Compare("=", longest > length ? Cut(s, longest) : s, Cut(p, longest)) == 'T') ? 'T' : 'F'), ""));
                }

                // BETWEEN's bounds, in each of its forms, and a literal typed VARCHAR, compared as written, as over a
                // VARCHAR column.
                var written = new List<(string Sql, string Expected)>();
                foreach (var (low, high) in Ranges)
                {
                    char Between(string s, string from, string to) => Compare(">=", s, from) == 'T' && Compare("<=", s, to) == 'T' ? 'T' : 'F';
                    written.Add(($"\"v\" BETWEEN {Sql(low)} AND {Sql(high)}", Letters(held, s => Between(s, low, high))));
                    written.Add(($"\"v\" NOT BETWEEN {Sql(low)} AND {Sql(high)}", Letters(held, s => Between(s, low, high) == 'T' ? 'F' : 'T')));
                    written.Add(($"\"v\" BETWEEN SYMMETRIC {Sql(low)} AND {Sql(high)}", Letters(held, s => Between(s, low, high) == 'T' || Between(s, high, low) == 'T' ? 'T' : 'F')));
                }

                foreach (var literal in Literals)
                    foreach (var op in Ops)
                        written.Add(($"\"v\" {op} CAST({Sql(literal)} AS VARCHAR)", Letters(held, s => Compare(op, s, literal))));

                asked.AddRange(written.Select(w => (w.Sql, w.Expected, w.Expected)));

                // LIKE over the string held, unpadded.
                foreach (var pattern in Patterns)
                    asked.Add(($"\"v\" LIKE {Sql(pattern)}", Letters(held, s => new org.apache.calcite.runtime.SqlFunctions.LikeFunction().like(s, pattern) ? 'T' : 'F'), ""));

                asked.Add(("\"v\" IS NULL", string.Concat(held.Select(s => s is null ? 'T' : 'F')), ""));
                asked.Add(("\"v\" IS NOT NULL", string.Concat(held.Select(s => s is null ? 'F' : 'T')), ""));

                // The cast to VARCHAR, the string held.
                foreach (var literal in Literals)
                    foreach (var op in Ops)
                        asked.Add(($"CAST(\"v\" AS VARCHAR) {op} {Sql(literal)}", Letters(held, s => Compare(op, s, literal)), ""));

                asked.Add(("CAST(\"v\" AS VARCHAR) IS NULL", string.Concat(held.Select(s => s is null ? 'T' : 'F')), ""));
                foreach (var pattern in Patterns)
                    asked.Add(($"CAST(\"v\" AS VARCHAR) LIKE {Sql(pattern)}", Letters(held, s => new org.apache.calcite.runtime.SqlFunctions.LikeFunction().like(s, pattern) ? 'T' : 'F'), ""));

                var answered = table.Ask(connection, [.. asked.Select(a => a.Sql)]);
                var varchar = MaterialisedTable.Of(SqlTypeName.VARCHAR, Stored).Ask(connection, [.. asked.Select(a => a.Sql)]);
                for (var i = 0; i < asked.Count; i++)
                {
                    if (answered[i] != asked[i].Expected)
                        wrong.Add($"CHAR({length}): {Show(asked[i].Sql)} is {answered[i]}, the model {asked[i].Expected}");
                    if (asked[i].Varchar.Length > 0 && answered[i] != varchar[i])
                        wrong.Add($"CHAR({length}): {Show(asked[i].Sql)} is {answered[i]}, and over a VARCHAR column {varchar[i]}");
                }

                // A parameter: the string bound padded or cut to the column's length, in a comparison, an IN list,
                // BETWEEN's bounds and LIKE's pattern alike, and the cast's a VARCHAR, the string bound as it is; null
                // bound, unknown.
                foreach (var bound in Bound)
                {
                    foreach (var op in Ops)
                    {
                        var answers = table.Ask(connection, [bound, bound], $"\"v\" {op} ?", $"CAST(\"v\" AS VARCHAR) {op} ?");
                        var (column, cast) = (Letters(held, s => Compare(op, s, Cut(bound, length))), Letters(held, s => Compare(op, s, bound)));
                        if (answers[0] != column)
                            wrong.Add($"CHAR({length}) {op} ? bound {Show(bound)} is {answers[0]}, the model {column}");
                        if (answers[1] != cast)
                            wrong.Add($"CHAR({length}) cast {op} ? bound {Show(bound)} is {answers[1]}, the model {cast}");
                    }

                    var bounds = new (string Sql, object?[] Parameters, string Model)[]
                    {
                        ("\"v\" IN (?, ?)", [bound, "y"], Letters(held, s => Compare("=", s, Cut(bound, length)) == 'T' || Compare("=", s, Cut("y", length)) == 'T' ? 'T' : 'F')),
                        ("\"v\" BETWEEN ? AND ?", [bound, "xyz"], Letters(held, s => Compare(">=", s, Cut(bound, length)) == 'T' && Compare("<=", s, Cut("xyz", length)) == 'T' ? 'T' : 'F')),
                        ("\"v\" BETWEEN ? AND ?", ["", bound], Letters(held, s => Compare(">=", s, Cut("", length)) == 'T' && Compare("<=", s, Cut(bound, length)) == 'T' ? 'T' : 'F')),
                        ("\"v\" LIKE ?", [bound], bound.Contains('\u0000') ? "" : Letters(held, s => new org.apache.calcite.runtime.SqlFunctions.LikeFunction().like(s, Cut(bound, length)) ? 'T' : 'F')),
                    };

                    // U+0000 in a pattern is LIKE's escape, its own row's (Calcite.LikeEscapesByNul).
                    foreach (var (sql, parameters, model) in bounds.Where(b => b.Model.Length > 0))
                        if (table.Ask(connection, parameters, sql) is [var answer] && answer != model)
                            wrong.Add($"CHAR({length}) {sql} bound {string.Join(", ", parameters.Select(b => Show((string)b!)))} is {answer}, the model {model}");
                }

                table.Ask(connection, [null, null], "\"v\" = ?", "\"v\" < ?").Should().AllSatisfy(a => a.Should().Be(new string('U', Stored.Length)), "a parameter bound to null is unknown");

                // What the reader fails the statement over fails it whatever it is compared with, null bound or not.
                foreach (var value in Unread)
                    foreach (var (predicate, parameters) in new (string, object?[])[]
                    {
                        ("\"v\" = 'x'", []), ("\"v\" < 'x'", []), ("\"v\" IN ('x', 'y')", []), ("\"v\" LIKE 'x%'", []), ("\"v\" IS NULL", []), ("\"v\" IS NOT NULL", []),
                        ("CAST(\"v\" AS VARCHAR) IS NULL", []), ("\"v\" = ?", ["x"]), ("\"v\" < ?", [null]),
                    })
                    {
                        var failure = MaterialisedTable.Of(SqlTypeName.CHAR, length, [value]).Failure(connection, parameters, predicate);
                        if (failure is null)
                            wrong.Add($"CHAR({length}) holding {value}: {predicate} answers");
                        else if (value.StartsWith('"') == false && failure is not CosmosMaterializationException)
                            wrong.Add($"CHAR({length}) holding {value}: {predicate} fails with {failure.GetType().Name}, not the reader's refusal");
                    }
            }

            wrong.Should().BeEmpty(string.Join("\n", wrong));

            // The row reads the column as a VARCHAR column's rows read one, the raw value and its cast alike.
            static CosmosRawColumn Of(string row, string column, string reader) => CosmosAxioms.Get(row).Columns!.Single(c => c.Name == column && c.Reader == reader);
            foreach (var (reader, varchar) in new[] { (PredicateAtom.RawReader, "Calcite.RawNullIsSqlNull"), (PredicateAtom.CastReader("VARCHAR", PredicateAtom.RawReader), "Calcite.CastOfARawValueToText") })
            {
                var (character, measured) = (Of(Row, "CHAR", reader), Of(varchar, "VARCHAR", reader));
                character.Reads.Should().Equal(measured.Reads, reader);
                character.Beside.Should().Equal([CosmosValueClass.String], "Calcite casts the column beside any literal but a string");
                (character.AsType, character.Compiles, character.Across).Should().BeEquivalentTo((measured.AsType, measured.Compiles, measured.Across), reader);
            }

            CosmosAxioms.Get(Row).Columns.Should().HaveCount(2);
        }

        /// <summary>A stored value as the string the reader reads, <c>null</c> for SQL null.</summary>
        static string? Decode(string? json) => json is null ? null : JsonDocument.Parse(json).RootElement is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

        /// <summary>A string cut or padded with spaces to a length, as <c>SqlFunctions.truncateOrPad</c> holds one.</summary>
        static string Cut(string text, int length) => text.Length > length ? text[..length] : text.PadRight(length);

        /// <summary>A comparison of two strings by UTF-16 unit, as a letter.</summary>
        static char Compare(string op, string left, string right)
        {
            var order = Math.Sign(string.CompareOrdinal(left, right));
            return op switch
            {
                "=" => order == 0,
                "<>" => order != 0,
                "<" => order < 0,
                "<=" => order <= 0,
                ">" => order > 0,
                ">=" => order >= 0,
                _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
            } ? 'T' : 'F';
        }

        /// <summary>A predicate's letters over the values held, unknown where a value is SQL null.</summary>
        static string Letters(IEnumerable<string?> held, Func<string, char> answer) => string.Concat(held.Select(s => s is null ? 'U' : answer(s)));

        static string Sql(string literal) => "'" + literal.Replace("'", "''") + "'";

        static string Show(string text) => text.Replace("\u0000", "<U+0000>");

    }

}
