using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Saturation;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;

using Eggnog;

using FluentAssertions;

using org.apache.calcite.sql.type;

using Xunit;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// C2, lite: the IR's evaluator held to Calcite's own runtime, on random predicates over the readings whose behaviour
    /// was measured, each compiled once and evaluated over a few hundred documents.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>No service</b>: a <c>CalciteConnection</c> over a table of JSON documents, each beside the columns the adapter's
    /// reader fills from it (<c>MaterialisedTable</c>). Each predicate is one statement over every document on which
    /// <see cref="IrEval"/> answers without reaching a raise; and a few documents it says Calcite raises on are asked one at
    /// a time, since a raise fails the statement it is in. A document on which a raise is reached but a connective decides
    /// is skipped: Calcite raises there (<c>Calcite.ConnectivesAreKleene</c>).
    /// </para>
    /// <para>
    /// <b>A predicate's typed and raw readings are read one way each</b>, drawn with it: <c>typed</c> through
    /// <c>RETURNING</c> or a column, <c>raw</c> through a <c>VARIANT</c>, an <c>ANY</c> or a <c>VARCHAR</c> column, against
    /// the literals the loader reads beside each. A numeric cast over a raw value and parameters are deferred: neither was
    /// measured. The cast of one to text is asked apart. <see cref="LongPredicates"/> runs on a Calcite or IKVM bump.
    /// </para>
    /// </remarks>
    public sealed class IrEvalCalciteTests
    {

        /// <summary>The predicates a run of the suite compiles.</summary>
        public const int Predicates = 24;

        /// <summary>The predicates of the long run.</summary>
        public const int LongPredicates = 400;

        /// <summary>The documents each predicate is evaluated over.</summary>
        public const int DocumentCount = 200;

        /// <summary>How many documents the evaluator says raise are asked of Calcite alone, per predicate.</summary>
        const int RaisesAsked = 2;

        static readonly JsonDocumentPath[] Paths = { Declaration.A, Declaration.N, Declaration.V };

        /// <summary>Texts a reading is compared with, among them a number's spellings Java gives and those it never does.</summary>
        static readonly string[] Texts = { "30", "30.0", "true", "x", "", "1e30", "1.0E30", "abc", "7", "2.5", " 30 ", "\u00017", "7\u001F", "\u00011.5",
            "6", "6.0", "0.1", "0.10000000000000001", "1.0E-7", "1E-7" };

        /// <summary>
        /// What a path may hold: population D's values, numbers padded with control characters, which Java's trim takes off
        /// and a cast's parse then reads, and numbers no double holds exactly (<see cref="Declaration.Near"/>).
        /// </summary>
        static readonly J[] Values = [.. Declaration.Values, new J.Str("\u00017"), new J.Str("7\u001F"), new J.Str("\u00011.5"), new J.Str("\u001F30\u0001"), .. Declaration.Near];

        /// <summary>Numbers a reading is compared with, among them some no double holds exactly.</summary>
        static readonly decimal[] Numbers = { 30m, 7m, -1m, 0m, 2.5m, 10m, 6m, 0.1m, 0.10000000000000001m, 6.0000000000000001m, 0.0000001m };

        [Fact]
        public void TheEvaluatorAgreesWithCalcite() => Run(Predicates);

        [Fact(Explicit = true)]
        public void TheEvaluatorAgreesWithCalciteOverALongRun() => Run(LongPredicates);

        static void Run(int predicates)
        {
            var random = new Random(20261015);
            var world = new World(0);
            var documents = Enumerable.Range(0, DocumentCount).Select(_ => Document(random)).ToArray();
            var mismatches = new List<string>();
            int compared = 0, raised = 0, skipped = 0, statements = 0;
            var columns = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var clock = Stopwatch.StartNew();

            using var connection = MaterialisedTable.Open();

            for (var n = 0; n < predicates; n++)
            {
                // A VARIANT comparison takes a second or more to compile, so it is drawn a quarter of the time.
                var typed = random.Next(2) == 0 ? IrEval.TypedAs.Returning : IrEval.TypedAs.Column;
                var raw = random.Next(4) switch { 0 => IrEval.RawAs.Variant, 3 => IrEval.RawAs.Varchar, _ => IrEval.RawAs.Any };
                var drawn = new Drawn(typed, raw);
                var predicate = Predicate(random, 0, drawn, random.Next(3));
                foreach (var column in predicate.Subterms.SelectMany(Readings).Select(r => Column(r, drawn)).OfType<(JsonDocumentPath Path, string Type)>())
                    columns[column.Type] = columns.GetValueOrDefault(column.Type) + 1;
                var truths = documents.Select(d => IrEval.Truth(predicate, d, world, typed, raw)).ToArray();
                var raising = documents.Select(d => IrEval.Raises(predicate, d, world, typed, raw)).ToArray();

                var answered = Enumerable.Range(0, documents.Length).Where(i => raising[i] == false).ToArray();
                skipped += documents.Length - answered.Length - truths.Count(t => t == Truths.Raises);

                // Every document the evaluator answers without a raise, in one statement.
                statements++;
                if (Ask(connection, predicate, drawn, answered.Select(i => documents[i]).ToArray()) is { } rows)
                {
                    for (var k = 0; k < answered.Length; k++)
                    {
                        compared++;
                        var expected = Letter(truths[answered[k]]);
                        if (rows[k] != expected)
                            mismatches.Add($"{predicate} ({drawn}) is {rows[k]} of {Documents.Json(documents[answered[k]])} in Calcite, and {expected} to the evaluator");
                    }
                }
                else
                {
                    // Find what raised, a half at a time.
                    foreach (var i in Raising(connection, predicate, drawn, answered, documents, ref statements))
                        mismatches.Add($"{predicate} ({drawn}) raises over {Documents.Json(documents[i])} in Calcite, and is {truths[i]} to the evaluator");
                }

                // And a few the evaluator says raise, alone.
                foreach (var i in Enumerable.Range(0, documents.Length).Where(i => truths[i] == Truths.Raises).Take(RaisesAsked))
                {
                    statements++;
                    raised++;
                    if (Ask(connection, predicate, drawn, new[] { documents[i] }) is { } answer)
                        mismatches.Add($"{predicate} ({drawn}) is {answer[0]} of {Documents.Json(documents[i])} in Calcite, and raises to the evaluator");
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{predicates} predicates, {statements} statements in {clock.Elapsed.TotalSeconds:N1} s: {compared:N0} answers compared, {raised} raises confirmed, {skipped:N0} documents skipped where a connective decided past a raise; readings of a column: {string.Join(", ", columns.Select(c => c.Key + " " + c.Value))}");

            if (mismatches.Count > 0)
                Assert.Fail($"{mismatches.Count} disagreements with Calcite:\n  " + string.Join("\n  ", mismatches.Take(20)));
        }

        /// <summary>
        /// The cast of a raw value to text through each column (<c>Calcite.CastOfARawValueToText</c>): every value in one
        /// statement a column but those the evaluator says raise, two of which are asked alone; an <c>ANY</c>'s structure,
        /// a coin, is left out, but where <c>LIKE</c>'s pattern misses every text between its brackets.
        /// </summary>
        [Fact]
        public void TheCastOfARawValueToTextAgreesWithCalcite()
        {
            var cast = new SqlValue.Cast("VARCHAR", new SqlValue.Raw(Declaration.A));
            SqlPredicate[] predicates = [new SqlPredicate.IsNull(cast),
                .. new[] { "30", "30.0", "1.0E30", "1.0E20", "9223372036854775807", "true", "x", "{}" }
                    .SelectMany(text => new[] { "=", "<" }.Select(op => new SqlPredicate.Compare(op, cast, SqlValue.Of(text)))),
                .. new[] { "bi%", "x%", "%x", "{%", "%}", "[%", "%]", "{}", "[]", "%x%", "%" }
                    .Select(pattern => new SqlPredicate.Affix("LIKE", cast, pattern))];
            var documents = Values.Append(new J.Num(99999999999999999999m)).Append(new J.Num(long.MaxValue)).Select(v => new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = v }))
                .Append(new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal))).ToArray();
            var (world, mismatches, compared) = (new World(0), new List<string>(), 0);

            using var connection = MaterialisedTable.Open();
            foreach (var raw in Enum.GetValues<IrEval.RawAs>())
            {
                var drawn = new Drawn(IrEval.TypedAs.Returning, raw);
                Truths? Truth(SqlPredicate p, J.Obj d)
                {
                    var tossed = world.Tossed;
                    var truth = IrEval.Truth(p, d, world, drawn.Typed, raw);
                    return world.Tossed == tossed ? truth : null;
                }

                var (raising, answered) = (documents.Where(d => Truth(predicates[0], d) == Truths.Raises).ToArray(), documents.Where(d => Truth(predicates[0], d) != Truths.Raises).ToArray());
                var column = (Path: Declaration.A, Type: raw.ToString().ToUpperInvariant());
                var table = new MaterialisedTable([(Name(column), SqlTypeName.valueOf(column.Type))], [.. answered.Select(d => (Documents.Json(d), new[] { IrEval.At(d, column.Path) is J v ? Documents.Json(v) : null }))]);
                var rows = table.Ask(connection, [.. predicates.Select(p => Sql(p, drawn))]);
                for (var i = 0; i < predicates.Length; i++)
                    for (var k = 0; k < answered.Length; k++)
                    {
                        if (Truth(predicates[i], answered[k]) is not Truths truth)
                            continue;

                        compared++;
                        if (rows[i][k].ToString() != Letter(truth))
                            mismatches.Add($"{predicates[i]} ({drawn}) is {rows[i][k]} of {Documents.Json(answered[k])} in Calcite, and {truth} to the evaluator");
                    }

                foreach (var d in raising.Take(RaisesAsked))
                    if (Ask(connection, predicates[0], drawn, [d]) is { } answer)
                        mismatches.Add($"{predicates[0]} ({drawn}) is {answer[0]} of {Documents.Json(d)} in Calcite, and raises to the evaluator");
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{compared:N0} answers compared over {Enum.GetValues<IrEval.RawAs>().Length} columns");
            if (mismatches.Count > 0)
                Assert.Fail($"{mismatches.Count} disagreements with Calcite:\n  " + string.Join("\n  ", mismatches.Take(20)));
        }

        /// <summary>
        /// The readings the audits reach only through what the loader builds: <c>RETURNING VARIANT</c>, which holds a scalar
        /// in no box, unequal to every box and null over a structure (<c>Calcite.VariantEqualsOnlyItsOwnBox</c>), and
        /// <c>JSON_QUERY</c>, which answers a structure as its JSON and null for anything else
        /// (<c>Calcite.JsonQueryAnswersStructureOnly</c>), under the null test, an equality with a box and <c>LIKE</c>: over
        /// population D's values and the witnesses a reading may part, a padded string, U+0000, a noncharacter and a lone
        /// surrogate, a negative zero, 2^53's neighbours and an int's edge, a structure holding them or a number Java spells
        /// otherwise and a character past ASCII, null and an absent path.
        /// </summary>
        [Fact]
        public void TheReadingsOnlyTheLoaderReachesAgreeWithCalcite()
        {
            var (variant, query) = (new SqlValue.Typed(Declaration.A, "VARIANT"), new SqlValue.Query(Declaration.A));
            SqlPredicate[] predicates = [new SqlPredicate.IsNull(variant),
                .. new[] { new SqlValue.Box("VARCHAR", SqlValue.Of("x")), new SqlValue.Box("BOOLEAN", SqlValue.Of(true)), new SqlValue.Box("INTEGER", SqlValue.Of(30m)) }
                    .SelectMany(box => new[] { "=", "<>" }.Select(op => new SqlPredicate.Compare(op, variant, box))),
                new SqlPredicate.IsNull(query),
                .. new[] { "%", "", "{%", "[%", "%]", "%\u0000%", "{\"%", "x%", "%.0E%", "%\u00E9%" }.Select(pattern => new SqlPredicate.Affix("LIKE", query, pattern))];
            J[] witnesses = [new J.Str("a  "), new J.Str("\u0000"), new J.Str("\uFDD0"), new J.Str("\uD800"), new J.Num(-0.0m), new J.Num(9007199254740993m), new J.Num(9007199254740992m),
                new J.Num(2147483647m), new J.Num(2147483648m), new J.Arr([new J.Null(), new J.Str("\u0000")]), new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["\uD800"] = new J.Num(-0.0m) }),
                new J.Arr([new J.Huge(1e300), new J.Num(0.0000001m), new J.Str("\u00E9")]), new J.Arr([]), new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal))];
            var documents = Values.Concat(witnesses).Select(v => new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = v }))
                .Append(new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal))).ToArray();
            var (world, drawn, mismatches, compared) = (new World(0), new Drawn(IrEval.TypedAs.Returning, IrEval.RawAs.Any), new List<string>(), 0);

            using var connection = MaterialisedTable.Open();
            foreach (var predicate in predicates)
            {
                var truths = documents.Select(d => IrEval.Truth(predicate, d, world)).ToArray();
                truths.Should().NotContain(Truths.Raises, $"neither reading raises under {predicate}");
                var rows = Ask(connection, predicate, drawn, documents);
                rows.Should().NotBeNull($"Calcite answers {predicate} over every document");
                for (var k = 0; k < documents.Length; k++)
                {
                    compared++;
                    if (rows![k] != Letter(truths[k]))
                        mismatches.Add($"{predicate} is {rows[k]} of {Documents.Json(documents[k])} in Calcite, and {truths[k]} to the evaluator");
                }
            }

            world.Tossed.Should().Be(0, "no coin is tossed where a row says what Calcite answers");
            TestContext.Current.TestOutputHelper?.WriteLine($"{compared:N0} answers compared");
            if (mismatches.Count > 0)
                Assert.Fail($"{mismatches.Count} disagreements with Calcite:\n  " + string.Join("\n  ", mismatches.Take(30)));
        }

        /// <summary>
        /// <c>JSON_QUERY</c> answers a structure as the text the evaluator reads it as, to the character: Jackson's writing
        /// of what it read, a number not written as an integer as Java spells its double, <c>1.0E300</c>, <c>1.0E-7</c> and
        /// <c>9.007199254740992E15</c>, and a string with a quote, a backslash and a control character escaped, a character
        /// past ASCII, a line separator and a noncharacter as themselves.
        /// </summary>
        [Fact]
        public void JsonQueryAnswersTheTextTheEvaluatorReads()
        {
            J[] held = [new J.Huge(1e300), new J.Huge(-1e300), new J.Huge(1e-300), new J.Num(0.0000001m), new J.Num(0.0001m), new J.Num(0.001m), new J.Num(9007199254740993.0m),
                new J.Num(9007199254740993m), new J.Num(30.0m), new J.Num(30m), new J.Num(2.5m), new J.Num(-0.0m), new J.Num(12345678.9m), new J.Num(10000000.0m),
                new J.Num(123456789012345678901234567m), new J.Num(-2147483649m), new J.Str("\u00E9"), new J.Str("\u0001"), new J.Str("\u007F"), new J.Str("\u2028"),
                new J.Str("\uFDD0"), new J.Str("\""), new J.Str("\\"), new J.Str("/"), new J.Str("<>&'+`"), new J.Str("\t\n\r\b\f"), new J.Str("\u0000"), new J.Str("a  "),
                new J.Str(""), new J.Bool(true), new J.Null()];
            var structures = held.Select(value => (J)new J.Arr([value])).Append(new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal)
                { ["\u00E9"] = new J.Huge(1e300), ["b"] = new J.Arr([new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal)), new J.Num(2.5m)]) }));
            var documents = structures.Select(s => new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = s })).ToList();

            using var connection = MaterialisedTable.Open();
            var answered = MaterialisedTable.Of(documents.Select(Documents.Json)).Values(connection, "JSON_QUERY(\"d\", '$.a')");
            var read = documents.Select(d => IrEval.Read(new SqlValue.Query(Declaration.A), d, new World(0)) is SqlDatum.Text text ? text.Value : null);

            answered.Select(a => a as string).Should().Equal(read, "Calcite writes each structure as the evaluator reads it");
        }

        /// <summary>
        /// The text cast to <c>BOOLEAN</c> (<c>Calcite.CastToBooleanParses</c>), the way a view types a boolean column: a
        /// boolean, a string spelling one however padded and cased, every other string and a number, each asked under the
        /// truth tests the loader reads and the null test; every document the evaluator answers in one statement, and each
        /// one it says raises alone.
        /// </summary>
        [Fact]
        public void TheCastOfTheTextToBooleanAgreesWithCalcite()
        {
            var cast = new SqlValue.Cast("BOOLEAN", new SqlValue.Text(Declaration.A));
            SqlPredicate[] predicates = [new SqlPredicate.IsNull(cast), new SqlPredicate.Compare("=", cast, SqlValue.Of(true)), new SqlPredicate.Compare("=", cast, SqlValue.Of(false)),
                new SqlPredicate.Compare("<>", cast, SqlValue.Of(true)), new SqlPredicate.Compare("<", cast, SqlValue.Of(true))];
            string[] texts = ["true", "TRUE", "True", " false ", "FALSE ", "\tTRUE", "true\t", "\u0001true", "true\u0000", "falſe", "ﬁ", "t", "1", "0", "yes", "", "  ", "x"];
            var documents = Values.Concat(texts.Select(t => (J)new J.Str(t))).Concat([new J.Bool(true), new J.Bool(false), new J.Num(1m), new J.Num(0m), new J.Num(2.5m)])
                .Select(v => new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = v })).Append(new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal))).ToArray();
            var (world, drawn, mismatches, compared, statements) = (new World(0), new Drawn(IrEval.TypedAs.Returning, IrEval.RawAs.Any), new List<string>(), 0, 0);

            using var connection = MaterialisedTable.Open();
            foreach (var predicate in predicates)
            {
                var truths = documents.Select(d => IrEval.Truth(predicate, d, world)).ToArray();
                var answered = Enumerable.Range(0, documents.Length).Where(i => truths[i] != Truths.Raises).ToArray();
                statements++;
                if (Ask(connection, predicate, drawn, [.. answered.Select(i => documents[i])]) is { } rows)
                    for (var k = 0; k < answered.Length; k++)
                    {
                        compared++;
                        if (rows[k] != Letter(truths[answered[k]]))
                            mismatches.Add($"{predicate} is {rows[k]} of {Documents.Json(documents[answered[k]])} in Calcite, and {truths[answered[k]]} to the evaluator");
                    }
                else
                    foreach (var i in Raising(connection, predicate, drawn, answered, documents, ref statements))
                        mismatches.Add($"{predicate} raises over {Documents.Json(documents[i])} in Calcite, and is {truths[i]} to the evaluator");

                foreach (var i in Enumerable.Range(0, documents.Length).Where(i => truths[i] == Truths.Raises))
                {
                    statements++;
                    compared++;
                    if (Ask(connection, predicate, drawn, [documents[i]]) is { } answer)
                        mismatches.Add($"{predicate} is {answer[0]} of {Documents.Json(documents[i])} in Calcite, and raises to the evaluator");
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{compared:N0} answers compared in {statements:N0} statements");
            if (mismatches.Count > 0)
                Assert.Fail($"{mismatches.Count} disagreements with Calcite:\n  " + string.Join("\n  ", mismatches.Take(30)));
        }

        /// <summary>
        /// A numeric or boolean cast of a raw value read through a <c>VARCHAR</c> or a <c>CHAR</c> column, which the loader
        /// builds where such a field is compared with a number or a boolean: Calcite fails the statement over every value
        /// but a string or a null, whatever the cast would make of it, since the column's reader does
        /// (<c>Calcite.RawNullIsSqlNull</c>, <c>Calcite.ACharColumnComparesTheStringItHolds</c>), and the evaluator raises
        /// there too, each such value asked alone; every other value it answers without a coin is asked in one statement.
        /// </summary>
        [Fact]
        public void ACastOfAStringColumnRaisesWhereTheColumnDoes()
        {
            J[] values = [new J.Num(0m), new J.Num(-1m), new J.Num(30m), new J.Num(2.5m), new J.Num(100000000000000000000m), new J.Num(9007199254740993m), new J.Huge(1.5e308),
                new J.Bool(true), new J.Bool(false), new J.Obj(new(StringComparer.Ordinal)), new J.Obj(new(StringComparer.Ordinal) { ["a"] = new J.Num(1m) }), new J.Arr([]),
                new J.Arr([new J.Str("1")]), new J.Str("1"), new J.Str("x"), new J.Null()];
            var documents = values.Select(v => new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = v })).Append(new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal))).ToArray();
            var (world, mismatches, compared, raised) = (new World(0), new List<string>(), 0, 0);

            using var connection = MaterialisedTable.Open();
            foreach (var raw in new[] { IrEval.RawAs.Varchar, IrEval.RawAs.Char })
            {
                var drawn = new Drawn(IrEval.TypedAs.Returning, raw);
                SqlValue Cast(string target) => new SqlValue.Cast(target, new SqlValue.Raw(Declaration.A) { Column = raw.ToString().ToUpperInvariant() });
                SqlPredicate[] predicates = [new SqlPredicate.Compare("=", Cast("INTEGER"), SqlValue.Of(1m)), new SqlPredicate.Compare("<", Cast("BIGINT"), SqlValue.Of(5m)),
                    new SqlPredicate.Compare(">", Cast("DOUBLE"), SqlValue.Of(0.5m)), new SqlPredicate.Compare("=", Cast("BOOLEAN"), SqlValue.Of(true)), new SqlPredicate.IsNull(Cast("INTEGER"))];
                foreach (var predicate in predicates)
                {
                    Truths? Truth(J.Obj d)
                    {
                        var tossed = world.Tossed;
                        var truth = IrEval.Truth(predicate, d, world, drawn.Typed, raw);
                        return world.Tossed == tossed ? truth : null;
                    }

                    var truths = documents.Select(Truth).ToArray();
                    foreach (var (document, truth) in documents.Zip(truths))
                        if (IrEval.At(document, Declaration.A) is not (null or J.Null or J.Str) && truth != Truths.Raises)
                            mismatches.Add($"{predicate} is {truth?.ToString() ?? "a coin"} of {Documents.Json(document)} to the evaluator, where the column fails the statement");

                    var answered = Enumerable.Range(0, documents.Length).Where(i => truths[i] is Truths t && t != Truths.Raises).ToArray();
                    if (Ask(connection, predicate, drawn, [.. answered.Select(i => documents[i])]) is { } rows)
                        for (var k = 0; k < answered.Length; k++)
                        {
                            compared++;
                            if (rows[k] != Letter(truths[answered[k]]!.Value))
                                mismatches.Add($"{predicate} is {rows[k]} of {Documents.Json(documents[answered[k]])} in Calcite, and {truths[answered[k]]} to the evaluator");
                        }
                    else
                        mismatches.Add($"{predicate} fails over {string.Join(", ", answered.Select(i => Documents.Json(documents[i])))} in Calcite, where the evaluator answers each");

                    foreach (var i in Enumerable.Range(0, documents.Length).Where(i => truths[i] == Truths.Raises))
                    {
                        raised++;
                        if (Ask(connection, predicate, drawn, [documents[i]]) is { } answer)
                            mismatches.Add($"{predicate} is {answer[0]} of {Documents.Json(documents[i])} in Calcite, and raises to the evaluator");
                    }
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{compared:N0} answers compared and {raised:N0} raises confirmed over two columns");
            if (mismatches.Count > 0)
                Assert.Fail($"{mismatches.Count} disagreements with Calcite:\n  " + string.Join("\n  ", mismatches.Take(30)));
        }

        /// <summary>
        /// A raw number through an <c>ANY</c>, in the box the reader built (<c>Calcite.RawNullIsSqlNull</c>): a long by its
        /// value and any other number by its double's exact value, 2^53 + 1 written with a point and a stored 0.1 among them.
        /// </summary>
        [Fact]
        public void ARawNumberInItsBoxAgreesWithCalcite()
        {
            string[] values = ["9007199254740993", "9007199254740993.0", "0.1", "30", "30.0", "29.9999999999999999"];
            var asked = new[] { 9007199254740993m, 0.1m, 30m }
                .SelectMany(n => new[] { "=", "<", ">" }.Select(op => new SqlPredicate.Compare(op, new SqlValue.Raw(Declaration.A), SqlValue.Of(n))))
                .ToArray();
            var world = new World(0);
            string Evaluated(SqlPredicate p) => string.Concat(values.Select(v => Letter(IrEval.Truth(p,
                new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = new J.Num(decimal.Parse(v, CultureInfo.InvariantCulture)) }), world, IrEval.TypedAs.Returning, IrEval.RawAs.Any))));

            using var connection = MaterialisedTable.Open();
            Assert.Equal(asked.Select(Evaluated), MaterialisedTable.Of(SqlTypeName.ANY, values).Ask(connection, [.. asked.Select(p => $"\"v\" {p.Op} {NumberOf(((SqlValue.Literal)p.Right).Value).ToString(CultureInfo.InvariantCulture)}")]));
        }

        /// <summary>
        /// A <c>REAL</c> column beside an approximate literal, a <c>DOUBLE</c>, compares as Calcite widens it, to a double, where
        /// beside an exact literal the literal is cast to <c>REAL</c> (<c>Calcite.ColumnReadsWholeNumbersAsItsType</c>): a stored
        /// 3.4028235677973366E+38, the float's rounding midpoint, is read as the float Infinity, which is unequal to
        /// 1.7976931348623157E+308 though that literal's float is Infinity too; a stored 1E+30 is read as the float nearest it,
        /// unequal to the literal 1E+30; and a stored 0.1 is equal to the literal 0.1, which is cast to the same float.
        /// </summary>
        [Fact]
        public void ARealColumnBesideAnApproximateLiteralComparesAsCalciteWidensIt()
        {
            J[] values = [new J.Huge(3.4028235677973366e38), new J.Huge(3.4028234663852886e38), new J.Huge(1e30), new J.Num(0.1m), new J.Num(1.5m)];
            (string Literal, string Sql)[] literals = [(Of(1.7976931348623157e308), "1.7976931348623157E308"), (Of(1e30), "1.0E30"), (Of(0.1m), "0.1")];
            var asked = literals.SelectMany(l => new[] { "=", "<>" }.Select(op => (Ir: new SqlPredicate.Compare(op, new SqlValue.Typed(Declaration.A, "REAL"), new SqlValue.Literal(l.Literal)), Sql: $"\"v\" {op} {l.Sql}"))).ToArray();
            var world = new World(0);
            string Evaluated(SqlPredicate p) => string.Concat(values.Select(v => Letter(IrEval.Truth(p,
                new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = v }), world, IrEval.TypedAs.Column))));

            using var connection = MaterialisedTable.Open();
            var answered = MaterialisedTable.Of(SqlTypeName.REAL, values.Select(Documents.Json)).Ask(connection, [.. asked.Select(a => a.Sql)]);
            Assert.Equal(new[] { "FFFFF", "TTTTT", "FFFFF", "TTTTT", "FFFTF", "TTTFT" }, answered);
            Assert.Equal(answered, asked.Select(a => Evaluated(a.Ir)));
        }

        /// <summary>
        /// An <c>IN</c> list holding an approximate literal is one <c>DOUBLE</c>, to which Calcite widens the column and every
        /// element, where a list of exact literals is compared as each literal is beside the column: a stored 0.1 is in
        /// <c>REAL</c> <c>(0.1, 1.5)</c> and not in <c>(0.1, 1.0E30)</c>, whose 0.1 is no float; a <c>BIGINT</c> 2^53 is in
        /// <c>(2^53 + 1, 1.0E30)</c>, whose first element's double is 2^53; an <c>INTEGER</c> 30 is in
        /// <c>(30.00000000000000001, 1.0E30)</c>; and a <c>DECIMAL</c> 2.7 is in <c>(2.7, 1.0E30)</c>, where beside exact
        /// literals alone 2.5 is compared as 2.
        /// </summary>
        [Fact]
        public void AListHoldingAnApproximateLiteralComparesDoublesAsCalciteTypesIt()
        {
            (string Type, J[] Values, (decimal[] Exact, double[] Approximate, string Sql, string Answered)[] Lists)[] columns =
            [
                ("REAL", [new J.Huge(3.4028235677973366e38), new J.Huge(1e30), new J.Num(0.1m), new J.Num(1.5m), new J.Num(30m)],
                [([0.1m], [1e30], "0.1, 1.0E30", "FFFFF"), ([1.5m], [1e30], "1.5, 1.0E30", "FFFTF"), ([30m], [1e30], "30, 1.0E30", "FFFFT"), ([0.1m, 1.5m], [], "0.1, 1.5", "FFTTF")]),
                ("BIGINT", [new J.Num(9007199254740992m), new J.Num(9007199254740993m), new J.Num(30m)],
                [([9007199254740993m], [1e30], "9007199254740993, 1.0E30", "TTF"), ([30.00000000000000001m], [1e30], "30.00000000000000001, 1.0E30", "FFT"), ([9007199254740993m, 1m], [], "9007199254740993, 1", "FTF")]),
                ("INTEGER", [new J.Num(30m), new J.Num(31m)],
                [([30.00000000000000001m], [1e30], "30.00000000000000001, 1.0E30", "TF"), ([30.5m, 31m], [], "30.5, 31", "FT")]),
                ("DECIMAL", [new J.Num(2.7m), new J.Num(2.5m), new J.Num(2m), new J.Num(3m)],
                [([2.7m], [1e30], "2.7, 1.0E30", "TFFF"), ([2.5m], [1e30], "2.5, 1.0E30", "FTFF"), ([2.5m, 3m], [], "2.5, 3", "FFTT")]),
            ];

            var world = new World(0);
            using var connection = MaterialisedTable.Open();
            foreach (var (type, values, lists) in columns)
            {
                var table = MaterialisedTable.Of(SqlTypeName.valueOf(type), values.Select(Documents.Json));
                var answered = table.Ask(connection, [.. lists.Select(l => $"\"v\" IN ({l.Sql})")]);
                Assert.Equal(lists.Select(l => l.Answered), answered);
                Assert.Equal(answered, lists.Select(l => string.Concat(values.Select(v => Letter(IrEval.Truth(
                    new SqlPredicate.In(new SqlValue.Typed(Declaration.A, type), ValueSet.From(l.Exact.Select(Of).Concat(l.Approximate.Select(Of)))),
                    new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["a"] = v }), world, IrEval.TypedAs.Column))))));
            }
        }

        /// <summary>
        /// The element a <c>VARCHAR</c> traversal yields, read by the evaluator over the rows a document joins
        /// (<see cref="IrEval.Joined"/>) as Calcite's traversal yields them in process: each test of its text, and each cast
        /// of it, answers row by row what Calcite answers, or raises where Calcite's statement fails; the traversal raises
        /// over an array holding anything but a string or a null, or an object where the array is; and over an empty, absent
        /// or null array, or a scalar where the array is, no row is joined.
        /// </summary>
        [Fact]
        public void TheElementATraversalYieldsAgreesWithCalcite()
        {
            var element = Declaration.A.Yielded("VARCHAR", "ARRAY", 0);
            SqlValue t = new SqlValue.Text(element) { Form = PredicateAtom.FieldForm };
            (SqlPredicate Ir, string Sql)[] predicates =
            [
                (new SqlPredicate.Compare("=", t, SqlValue.Of("x")), "{0} = 'x'"),
                (new SqlPredicate.Compare("<>", t, SqlValue.Of("30")), "{0} <> '30'"),
                (new SqlPredicate.Compare("<", t, SqlValue.Of("b")), "{0} < 'b'"),
                (new SqlPredicate.In(t, ValueSet.Of(SqlValue.Of("1").Value, SqlValue.Of("x").Value)), "{0} IN ('1', 'x')"),
                (new SqlPredicate.IsNull(t), "{0} IS NULL"),
                (new SqlPredicate.Affix(PredicateAtom.LikeTest, t, "1%"), "{0} LIKE '1%'"),
                (new SqlPredicate.Compare("=", new SqlValue.Cast("INTEGER", t), SqlValue.Of(7m)), "CAST({0} AS INTEGER) = 7"),
                (new SqlPredicate.Compare(">", new SqlValue.Cast("DOUBLE", t), SqlValue.Of(2m)), "CAST({0} AS DOUBLE) > 2"),
                (new SqlPredicate.Compare("=", new SqlValue.Cast("BOOLEAN", t), SqlValue.Of(true)), "CAST({0} AS BOOLEAN) = TRUE"),
            ];

            J Of(params J[] elements) => new J.Arr([.. elements]);
            J?[] arrays =
            [
                .. Declaration.StringArrays, Of(new J.Num(30m)), Of(new J.Num(2.5m)), Of(new J.Bool(true)), Of(new J.Obj(new(StringComparer.Ordinal) { ["x"] = new J.Num(1m) })),
                Of(Of(new J.Num(1m))), Of(new J.Str("1"), new J.Num(30m)), new J.Obj(new(StringComparer.Ordinal) { ["x"] = new J.Str("1") }), Of(), new J.Null(), null, new J.Str("ab"), new J.Num(30m),
            ];

            // The evaluator models the correlate over an uncollect of the element alone, the form the binding binds, which
            // Calcite's decorrelation merges into another: so the connection skips that decorrelation, and the plan is checked
            // to be that form.
            using var connection = MaterialisedTable.Open(decorrelate: false);
            var plan = MaterialisedTable.Explain(connection, $"SELECT \"u\".\"t\" FROM \"{MaterialisedTable.Of(["{}"]).AddTo(connection)}\" AS \"x\", UNNEST(JSON_QUERY(\"x\".\"d\", '$.a' RETURNING VARCHAR ARRAY)) AS \"u\"(\"t\")");
            Assert.True(plan.Contains("ClrCursorCorrelate", StringComparison.Ordinal) && plan.Contains("ClrCursorUncollect", StringComparison.Ordinal) && plan.Contains("passthrough", StringComparison.Ordinal) == false, "the traversal is the correlate's: " + plan);
            var world = new World(0);
            var failures = new List<string>();
            foreach (var array in arrays)
            {
                var document = new J.Obj(array is null ? new(StringComparer.Ordinal) : new(StringComparer.Ordinal) { ["a"] = array });
                var rows = IrEval.Joined(document, [element]);
                var from = $" FROM \"{MaterialisedTable.Of([Documents.Json(document)]).AddTo(connection)}\" AS \"x\", UNNEST(JSON_QUERY(\"x\".\"d\", '$.a' RETURNING VARCHAR ARRAY)) AS \"u\"(\"t\")";
                foreach (var (ir, sql) in predicates)
                {
                    var truths = rows?.Select(row => IrEval.Truth(ir, row, world)).ToArray();
                    var evaluated = truths is null || truths.Contains(Truths.Raises) ? null : string.Concat(truths.Select(Letter));
                    var answered = Joined(connection, from, string.Format(CultureInfo.InvariantCulture, sql, "\"u\".\"t\""));
                    if (evaluated != answered)
                        failures.Add($"{string.Format(CultureInfo.InvariantCulture, sql, "u.t")} over {(array is null ? "an absent array" : Documents.Json(array))}: Calcite {answered ?? "raises"}, the evaluator {evaluated ?? "raises"}");
                }
            }

            Assert.True(failures.Count == 0, string.Join("\n", failures));
        }

        /// <summary>
        /// A predicate projected over each row a table's traversal joins, as a letter a row in the order Calcite yields them;
        /// or <c>null</c> where the statement fails.
        /// </summary>
        static string? Joined(DbConnection connection, string from, string predicate)
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT ({predicate}){from}";
                var letters = new System.Text.StringBuilder();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    letters.Append(reader.IsDBNull(0) ? "U" : Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture) ? "T" : "F");

                return letters.ToString();
            }
            catch (Exception)
            {
                return null;
            }
        }

        static string Letter(Truths truth) => truth switch
        {
            Truths.True => "T",
            Truths.False => "F",
            Truths.Unknown => "U",
            _ => "R",
        };

        /// <summary>
        /// Evaluates a predicate over documents in one statement, and returns each one's truth value as a letter; or
        /// <c>null</c> where Calcite raised.
        /// </summary>
        static string[]? Ask(DbConnection connection, SqlPredicate predicate, Drawn drawn, IReadOnlyList<J.Obj> documents)
        {
            if (documents.Count == 0)
                return Array.Empty<string>();

            var columns = predicate.Subterms.SelectMany(Readings).Select(r => Column(r, drawn)).OfType<(JsonDocumentPath Path, string Type)>().Distinct().ToArray();
            var table = new MaterialisedTable(
                columns.Select(c => (Name(c), SqlTypeName.valueOf(c.Type))).ToArray(),
                documents.Select(d => (Documents.Json(d), columns.Select(c => IrEval.At(d, c.Path) is J value ? Documents.Json(value) : null).ToArray())).ToArray());

            try
            {
                return table.Ask(connection, Sql(predicate, drawn))[0].Select(c => c.ToString()).ToArray();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The way a predicate's typed and raw readings reach Calcite.</summary>
        sealed record Drawn(IrEval.TypedAs Typed, IrEval.RawAs Raw);

        static IEnumerable<SqlValue> Readings(SqlPredicate predicate) => predicate switch
        {
            SqlPredicate.Compare c => new[] { c.Left },
            SqlPredicate.In i => new[] { i.Value },
            SqlPredicate.IsNull n => new[] { n.Value },
            _ => Array.Empty<SqlValue>(),
        };

        /// <summary>The column a reading is read from, or <c>null</c> where it is read off the document.</summary>
        static (JsonDocumentPath Path, string Type)? Column(SqlValue reading, Drawn drawn) => reading switch
        {
            SqlValue.Typed t when drawn.Typed == IrEval.TypedAs.Column => (t.Path, t.Type),
            SqlValue.Raw or SqlValue.Cast { Value: SqlValue.Raw } => (reading.PathRead!.Value, drawn.Raw.ToString().ToUpperInvariant()),
            _ => null,
        };

        static string Name((JsonDocumentPath Path, string Type) column) => string.Join(".", column.Path.Names) + ":" + column.Type;

        /// <summary>
        /// Finds the documents Calcite raises on among some, by halves.
        /// </summary>
        static IEnumerable<int> Raising(DbConnection connection, SqlPredicate predicate, Drawn drawn, IReadOnlyList<int> among, IReadOnlyList<J.Obj> documents, ref int statements)
        {
            var found = new List<int>();
            var pending = new Stack<IReadOnlyList<int>>();
            pending.Push(among);
            while (pending.Count > 0 && found.Count < 3)
            {
                var part = pending.Pop();
                statements++;
                if (Ask(connection, predicate, drawn, part.Select(i => documents[i]).ToArray()) is not null)
                    continue;

                if (part.Count == 1)
                {
                    found.Add(part[0]);
                    continue;
                }

                pending.Push(part.Take(part.Count / 2).ToArray());
                pending.Push(part.Skip(part.Count / 2).ToArray());
            }

            return found;
        }

        static J.Obj Document(Random random)
        {
            var properties = new SortedDictionary<string, J>(StringComparer.Ordinal);
            J? Pick() => random.Next(8) == 0 ? null : Values[random.Next(Values.Length)];

            if (Pick() is J a)
                properties["a"] = a;
            if (Pick() is J n)
                properties["n"] = n;

            var v = Pick();
            if (random.Next(4) > 0)
                properties["o"] = v is null ? new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal)) : new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal) { ["v"] = v });
            else if (Pick() is J o)
                properties["o"] = o;

            return new J.Obj(properties);
        }

        static SqlPredicate Predicate(Random random, int depth, Drawn drawn, int kind)
        {
            var roll = random.Next(10);
            if (depth < 2 && roll < 2)
                return new SqlPredicate.Not(Predicate(random, depth + 1, drawn, kind));
            if (depth < 2 && roll < 4)
            {
                var arms = Enumerable.Range(0, 2 + random.Next(2)).Select(_ => Predicate(random, depth + 1, drawn, kind)).ToArray();
                return random.Next(2) == 0 ? SqlPredicate.AllOf(arms) : SqlPredicate.AnyOf(arms);
            }

            var types = new[] { "INTEGER", "BIGINT", "DOUBLE", "DECIMAL", "BOOLEAN", "REAL" };
            var path = Paths[random.Next(Paths.Length)];
            SqlValue reading = random.Next(12) switch
            {
                < 4 => new SqlValue.Text(path),
                < 7 => new SqlValue.Typed(path, types[random.Next(types.Length)]),
                < 10 => new SqlValue.Cast(new[] { "INTEGER", "BIGINT", "DOUBLE" }[random.Next(3)], new SqlValue.Text(path)),
                _ => new SqlValue.Raw(path),
            };

            // Beside a raw value, the literals the loader reads as raw, of one type a predicate: a list of two types is
            // cast to one, and a column compared with two fails the statement. A VARIANT takes no bare number, and the
            // IR loses a boxed one's SQL type; a VARCHAR column beside anything but a string is cast.
            SqlValue.Literal Literal() => reading switch
            {
                SqlValue.Text => SqlValue.Of(Texts[random.Next(Texts.Length)]),
                SqlValue.Typed { Type: "BOOLEAN" } => SqlValue.Of(random.Next(2) == 0),
                SqlValue.Raw => (drawn.Raw, kind) switch
                {
                    (IrEval.RawAs.Varchar, _) or (_, 0) => SqlValue.Of(Texts[random.Next(Texts.Length)]),
                    (IrEval.RawAs.Variant, _) or (_, 1) => SqlValue.Of(random.Next(2) == 0),
                    _ => SqlValue.Of(Numbers[random.Next(Numbers.Length)]),
                },
                _ => SqlValue.Of(Numbers[random.Next(Numbers.Length)]),
            };

            return random.Next(10) switch
            {
                < 2 => new SqlPredicate.IsNull(reading),
                < 4 => new SqlPredicate.In(reading, ValueSet.From(Enumerable.Range(0, 1 + random.Next(3)).Select(_ => Literal().Value))),
                _ => new SqlPredicate.Compare(new[] { "=", "<>", "<", "<=", ">", ">=" }[random.Next(6)], reading, Literal()),
            };
        }

        /// <summary>
        /// Writes a predicate as Calcite's SQL over a document column <c>d</c> and the columns the reader fills.
        /// </summary>
        /// <remarks>
        /// A membership is written as the disjunction of equalities the loader reads it from, not as SQL's <c>IN</c>, which
        /// casts each point to the value's type first (<c>SqlToRelConverter</c>): an <c>INTEGER</c> column <c>IN
        /// (6.0000000000000001)</c> is TRUE of a stored 6, where its <c>=</c> compares the two as decimals and is FALSE.
        /// </remarks>
        static string Sql(SqlPredicate predicate, Drawn drawn) => predicate switch
        {
            SqlPredicate.Compare c => $"({Sql(c.Left, drawn)} {c.Op} {Sql(c.Right, drawn, c.Left)})",
            SqlPredicate.In i => "(" + string.Join(" OR ", i.Points.Select(p => $"({Sql(i.Value, drawn)} = {Sql(new SqlValue.Literal(p), drawn, i.Value)})")) + ")",
            SqlPredicate.IsNull n => $"({Sql(n.Value, drawn)} IS NULL)",
            SqlPredicate.Affix { Op: "LIKE" } a => $"({Sql(a.Value, drawn)} LIKE '{a.Pattern.Replace("'", "''")}')",
            SqlPredicate.Not n => $"(NOT {Sql(n.Operand, drawn)})",
            SqlPredicate.And a => "(" + string.Join(" AND ", a.Arms.Select(arm => Sql(arm, drawn))) + ")",
            SqlPredicate.Or o => "(" + string.Join(" OR ", o.Arms.Select(arm => Sql(arm, drawn))) + ")",
            _ => throw new NotSupportedException(predicate.ToString()),
        };

        static string Sql(SqlValue value, Drawn drawn, SqlValue? beside = null) => value switch
        {
            SqlValue.Cast { Value: SqlValue.Raw raw } c => $"CAST({Sql(raw, drawn)} AS {c.Target})",
            _ when Column(value, drawn) is { } column => "\"" + Name(column) + "\"",
            SqlValue.Text t => $"JSON_VALUE(\"d\", '{Path(t.Path)}')",
            SqlValue.Typed t => $"JSON_VALUE(\"d\", '{Path(t.Path)}' RETURNING {t.Type})",
            SqlValue.Query q => $"JSON_QUERY(\"d\", '{Path(q.Path)}')",
            SqlValue.Box b => $"CAST({(b.Value is SqlValue.Literal { Value: var held } && TryNumberOf(held, out _) ? $"CAST({Sql(b.Value, drawn)} AS {b.Type})" : Sql(b.Value, drawn))} AS VARIANT)",
            SqlValue.Cast { Value: SqlValue.Text text } c => $"CAST(JSON_VALUE(\"d\", '{Path(text.Path)}') AS {c.Target})",
            SqlValue.Literal l when IsString(l.Value) => "'" + StringOf(l.Value).Replace("'", "''") + "'",
            SqlValue.Literal l when TypeOf(l.Value) == BooleanType => beside is SqlValue.Raw && drawn.Raw == IrEval.RawAs.Variant
                ? $"CAST({(l.Value == Of(true) ? "TRUE" : "FALSE")} AS VARIANT)"
                : l.Value == Of(true) ? "TRUE" : "FALSE",
            SqlValue.Literal l when TryNumberOf(l.Value, out var number) => number.ToString(CultureInfo.InvariantCulture),
            _ => throw new NotSupportedException(value.ToString()),
        };

        static string Path(JsonDocumentPath path) => "$." + string.Join(".", path.Names);

    }

}
