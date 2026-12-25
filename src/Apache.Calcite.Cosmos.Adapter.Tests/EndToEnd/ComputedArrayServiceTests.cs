using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// <c>ARRAY_CONCAT</c>, <c>ARRAY_UNION</c>, <c>ARRAY_INTERSECT</c> and <c>ARRAY_SLICE</c>, and a comparison of two
    /// arrays, over arrays the emulator stores, holding integers from 2^63 to 2^64, answer as Calcite's own plan does: the
    /// emulator prints such an integer as its double in the arrays it computes, and compares it as one, so they are computed
    /// in process
    /// (<see cref="CosmosStoredValueMeasurementTests.TheEmulatorsArrayFunctionsPrintAndCompareAnIntegerPastLongAsItsDouble"/>).
    /// So do a slice, an intersection and an ordering of two arrays, which the service answers otherwise, under either
    /// target; an array's or a multiset's <c>VARIANT</c> box compared with another collection's box, in a condition or in a
    /// value; an array's compared with the box of a plain <c>JSON_QUERY</c> or of a number, on either side, in a condition;
    /// an array's tested for null, selected or grouped by, or an item of it selected; and the box of an
    /// <c>ANY ARRAY</c>'s element, which Calcite fails; the boxes' values each compared with its CLR type. Service-gated,
    /// in a database of its own.
    /// </summary>
    public sealed class ComputedArrayServiceTests : IClassFixture<ComputedArrayServiceTests.Fixture>
    {

        /// <summary>The two arrays of each document, each read in a container that holds it alone.</summary>
        static readonly (string Tags, string More)[] Arrays =
        [
            ("[9223372036854775808]", "[9223372036854775809]"),
            ("[9223372036854775808,9223372036854775809]", "[]"),
            ("[9223372036854775808,1]", "[2]"),
            ("[18446744073709551615]", "[18446744073709551614]"),
            ("[9007199254740993]", "[9007199254740992]"),
            ("[9223372036854775808]", "[1]"),
        ];

        /// <summary>The statements, over a table and its document's column, with the arrays' element type.</summary>
        static readonly string[] Statements =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", {TAGS} AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_CONCAT({TAGS}, {MORE}) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_UNION({TAGS}, {MORE}) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_INTERSECT({TAGS}, {MORE}) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_SLICE({TAGS}, 0, 1) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CARDINALITY(ARRAY_UNION({TAGS}, {MORE})) AS \"n\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CARDINALITY(ARRAY_INTERSECT({TAGS}, {MORE})) AS \"n\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CARDINALITY(ARRAY_UNION({TAGS}, {MORE})) = 1",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CARDINALITY(ARRAY_INTERSECT({TAGS}, {MORE})) > 0",
        ];

        /// <summary>The two arrays of each document, over which Calcite and the service answer otherwise: a slice whose window passes the end of one, their intersection's order, their ordering, or their comparison in boxes of two types.</summary>
        static readonly (string Tags, string More)[] Placed =
        [
            ("[\"a\",\"b\",\"c\"]", "[\"c\",\"b\"]"),
            ("[\"a\"]", "[]"),
            ("[1,2,1]", "[2,1]"),
            ("[\"c\",\"a\",\"b\"]", "[\"b\",\"a\"]"),
            ("[{\"b\":1,\"a\":2},{\"a\":2,\"b\":1}]", "[{\"a\":2,\"b\":1}]"),
            ("[1]", "[1]"),
        ];

        /// <summary>The slices and the intersection, written as the statements above are.</summary>
        static readonly string[] Placings =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_SLICE({TAGS}, 0, 5) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_SLICE({TAGS}, 1, 5) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_SLICE({TAGS}, 2, 2) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_SLICE({TAGS}, 0, 1) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_SLICE({TAGS}, -1, 1) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_SLICE({TAGS}, 0, -1) AS \"a\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CARDINALITY(ARRAY_SLICE({TAGS}, 1, 5)) = 2",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", ARRAY_INTERSECT({TAGS}, {MORE}) AS \"a\" FROM {T} AS c",
        ];

        /// <summary>The orderings of the two arrays, and of one with a constant, in a value, written as the statements above are.</summary>
        static readonly string[] Orderings =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TAGS} < {MORE} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TAGS} <= {MORE} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TAGS} > {MORE} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TAGS} >= {MORE} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TAGS} < JSON_QUERY('[\"b\"]', '$' RETURNING {E} ARRAY) THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
        ];

        /// <summary>
        /// The comparisons of two collections of two element types in <c>VARIANT</c> boxes, <c>{TBOX}</c> and <c>{MBOX}</c>: in a
        /// condition, alone, in a <c>COALESCE</c> with a number's box, in a <c>COALESCE</c> over a <c>CASE</c> and in one nested
        /// in another; in a value, alone and in a <c>COALESCE</c>; and above a view, a <c>WITH</c> and a self-join selecting the
        /// boxes, written as the statements above are.
        /// </summary>
        static readonly string[] Boxings =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE {TBOX} <> {MBOX}",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE {TBOX} NOT IN ({MBOX}, CAST(JSON_QUERY(c.{D}, '$.tags' RETURNING {MT}) AS VARIANT))",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE COALESCE({TBOX}, CAST(1 AS VARIANT)) <> COALESCE({MBOX}, CAST(2 AS VARIANT))",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE COALESCE({TBOX}, CAST(1 AS VARIANT)) = COALESCE({MBOX}, CAST(2 AS VARIANT))",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE COALESCE(CASE WHEN JSON_VALUE(c.{D}, '$.id') IS NOT NULL THEN {TBOX} END, CAST(1 AS VARIANT)) = COALESCE(CASE WHEN JSON_VALUE(c.{D}, '$.id') IS NOT NULL THEN {MBOX} END, CAST(2 AS VARIANT))",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE COALESCE(CASE WHEN JSON_VALUE(c.{D}, '$.id') IS NOT NULL THEN {TBOX} END, CAST(1 AS VARIANT)) <> COALESCE(CASE WHEN JSON_VALUE(c.{D}, '$.id') IS NOT NULL THEN {MBOX} END, CAST(2 AS VARIANT))",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE COALESCE(COALESCE({TBOX}, {MBOX}), CAST(1 AS VARIANT)) = COALESCE(COALESCE({MBOX}, {TBOX}), CAST(2 AS VARIANT))",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE COALESCE(COALESCE({TBOX}, {MBOX}), CAST(1 AS VARIANT)) <> COALESCE(COALESCE({MBOX}, {TBOX}), CAST(2 AS VARIANT))",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TBOX} = {MBOX} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TBOX} <> {MBOX} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TBOX} IS NOT DISTINCT FROM {MBOX} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", {TBOX} = {MBOX} AS \"b\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN COALESCE({TBOX}, CAST(1 AS VARIANT)) = COALESCE({MBOX}, CAST(2 AS VARIANT)) THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN COALESCE({TBOX}, CAST(1 AS VARIANT)) <> COALESCE({MBOX}, CAST(2 AS VARIANT)) THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT t.\"i\" FROM (SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", {TBOX} AS \"a\", {MBOX} AS \"b\" FROM {T} AS c) AS t WHERE t.\"a\" = t.\"b\"",
            "WITH t AS (SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", {TBOX} AS \"a\", {MBOX} AS \"b\" FROM {T} AS c) SELECT t.\"i\" FROM t WHERE t.\"a\" <> t.\"b\"",
            "SELECT x.\"i\" FROM (SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", {TBOX} AS \"a\" FROM {T} AS c) AS x JOIN (SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", {MBOX} AS \"b\" FROM {T} AS c) AS y ON x.\"i\" = y.\"i\" WHERE x.\"a\" <> y.\"b\"",
        ];

        /// <summary>
        /// An array's <c>VARIANT</c> box where nothing compares it, <c>{TAGS}</c> and <c>{MORE}</c> boxed: selected, boxed again,
        /// in a <c>COALESCE</c> or a <c>CASE</c>, grouped by, an item of it, its cast to text, and tested for null in a condition
        /// and in a value, written as the statements above are.
        /// </summary>
        static readonly string[] Selections =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CAST({TAGS} AS VARIANT) AS \"v\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CAST(CAST({TAGS} AS VARIANT) AS VARIANT) AS \"v\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", COALESCE(CAST({TAGS} AS VARIANT), CAST({MORE} AS VARIANT)) AS \"v\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN JSON_VALUE(c.{D}, '$.id') IS NOT NULL THEN CAST({TAGS} AS VARIANT) ELSE CAST({MORE} AS VARIANT) END AS \"v\" FROM {T} AS c",
            "SELECT CAST({TAGS} AS VARIANT) AS \"v\", COUNT(*) AS \"n\" FROM {T} AS c GROUP BY CAST({TAGS} AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CAST({TAGS} AS VARIANT)[1] AS \"e\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CAST(CAST({TAGS} AS VARIANT) AS VARCHAR) AS \"s\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST({TAGS} AS VARIANT) IS NOT NULL",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST({TAGS} AS VARIANT) IS NULL",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN CAST({TAGS} AS VARIANT) IS NULL THEN 'n' ELSE 'y' END AS \"k\" FROM {T} AS c",
        ];

        /// <summary>The <c>VARIANT</c> box of an element of the first array taken apart, tested for null and compared with a number's box, and of its first item, tested for null, written as the statements above are.</summary>
        static readonly string[] ElementBoxings =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c, UNNEST({TAGS}) AS u(t) WHERE CAST(u.t AS VARIANT) IS NOT NULL",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c, UNNEST({TAGS}) AS u(t) WHERE CAST(u.t AS VARIANT) IS NULL",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c, UNNEST({TAGS}) AS u(t) WHERE CAST(u.t AS VARIANT) = CAST(1 AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c, UNNEST({TAGS}) AS u(t) WHERE CAST(u.t AS VARIANT) <> CAST(1 AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST({TAGS}[1] AS VARIANT) IS NOT NULL",
        ];

        /// <summary>The inequalities of the first array's <c>VARIANT</c> box with the box of a plain <c>JSON_QUERY</c> or of a number, and its equalities with a number's, on the right and on the left, written as the statements above are.</summary>
        static readonly string[] OneSidedBoxings =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST(JSON_QUERY(c.{D}, '$.more') AS VARIANT) <> CAST({TAGS} AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST({TAGS} AS VARIANT) <> CAST(JSON_QUERY(c.{D}, '$.more') AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST(1 AS VARIANT) <> CAST({TAGS} AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST({TAGS} AS VARIANT) <> CAST(1 AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST(1 AS VARIANT) = CAST({TAGS} AS VARIANT)",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST({TAGS} AS VARIANT) = CAST(1 AS VARIANT)",
        ];

        /// <summary>The comparisons of the two arrays, written as the statements above are.</summary>
        static readonly string[] Comparisons =
        [
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE {TAGS} <> {MORE}",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE {TAGS} = {MORE}",
            "SELECT t.\"i\" FROM (SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", {TAGS} AS \"a\", {MORE} AS \"b\" FROM {T} AS c) AS t WHERE t.\"a\" <> t.\"b\"",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", CASE WHEN {TAGS} <> {MORE} THEN 'y' ELSE 'n' END AS \"k\" FROM {T} AS c",
            "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE CAST({TAGS} AS VARIANT) <> CAST({MORE} AS VARIANT)",
        ];

        readonly Fixture _service;

        public ComputedArrayServiceTests(Fixture service) => _service = service;

        /// <summary>
        /// Each statement, over each document alone, answers through a connection the rows Calcite's own plan answers over
        /// the same document's text, or raises as it does, and asks the service for none of the four functions.
        /// </summary>
        [Theory]
        [InlineData("VARCHAR")]
        [InlineData("BIGINT")]
        [InlineData("DOUBLE")]
        public void AnArrayComputedOfIntegersPastLongAnswersAsCalcitesOwnPlan(string element)
        {
            var sent = new List<string>();

            Disagreements(element, Statements, sent).Should().BeEmpty();
            sent.Should().OnlyContain(s => s.Contains("ARRAY_CONCAT(", StringComparison.Ordinal) == false && s.Contains("ARRAY_SLICE(", StringComparison.Ordinal) == false
                && s.Contains("SETUNION(", StringComparison.Ordinal) == false && s.Contains("SETINTERSECT(", StringComparison.Ordinal) == false, "the four are computed in process");
        }

        /// <summary>
        /// A comparison of the two arrays, in a condition, through a view, in a column and in <c>VARIANT</c> boxes, over each
        /// document alone, answers through a connection the rows Calcite's own plan answers over the same document's text,
        /// and is not sent: <c>[9223372036854775808]</c> and <c>[9223372036854775809]</c> differ in Calcite and are equal at
        /// the emulator.
        /// </summary>
        [Theory]
        [InlineData("VARCHAR")]
        [InlineData("BIGINT")]
        [InlineData("DOUBLE")]
        public void ArraysOfIntegersPastLongComparedAnswerAsCalcitesOwnPlan(string element)
        {
            var sent = new List<string>();

            Disagreements(element, Comparisons, sent).Should().BeEmpty();
            sent.Should().OnlyContain(s => System.Text.RegularExpressions.Regex.IsMatch(s, @"=\s*\(?(IS_ARRAY\()?c\.more") == false, "the comparison is computed in process");
        }

        /// <summary>
        /// A slice whose window does not lie within the array, and an intersection, over each document alone, answer through
        /// a connection under either target the rows Calcite's own plan answers over the same document's text, or raise as it
        /// does, and are not sent: over <c>["a","b","c"]</c> Calcite's slice from 1 for 5 is empty and the service's
        /// <c>["b","c"]</c>, from -1 Calcite's fails and the service's answers <c>["c"]</c>, and with <c>["b","a"]</c>
        /// Calcite's intersection of <c>["c","a","b"]</c> is <c>["a","b"]</c> and the service's <c>["b","a"]</c>.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure)]
        [InlineData(CosmosServiceTarget.Emulator)]
        public void ASliceOrAnIntersectionAnswersAsCalcitesOwnPlanUnderEitherTarget(CosmosServiceTarget target)
        {
            var sent = new List<string>();

            Disagreements("VARCHAR", Placings, sent, _service.Placed, target).Should().BeEmpty();
            sent.Should().OnlyContain(s => s.Contains("ARRAY_SLICE(", StringComparison.Ordinal) == false && s.Contains("SETINTERSECT(", StringComparison.Ordinal) == false,
                "a slice and an intersection are computed in process");
        }

        /// <summary>
        /// An ordering of the two arrays, and of one with a constant, in a value, under a declaration of two arrays, over each
        /// document alone, answers through a connection under either target the rows Calcite's own plan answers over the same
        /// document's text, or raises as it does, and is not sent: over <c>["a","b","c"]</c> beside <c>["c","b"]</c>
        /// Calcite's <c>&lt;</c> is true, and the service took the else arm.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, "VARCHAR")]
        [InlineData(CosmosServiceTarget.Emulator, "VARCHAR")]
        [InlineData(CosmosServiceTarget.Azure, "BIGINT")]
        [InlineData(CosmosServiceTarget.Emulator, "BIGINT")]
        public void AnOrderingOfTwoArraysAnswersAsCalcitesOwnPlanUnderEitherTarget(CosmosServiceTarget target, string element)
        {
            var sent = new List<string>();

            Disagreements(element, Orderings, sent, _service.Placed, target, declared: true).Should().BeEmpty();
            sent.Should().OnlyContain(s => System.Text.RegularExpressions.Regex.IsMatch(s, @"null\)\s*[<>]") == false, "the ordering is computed in process");
        }

        /// <summary>
        /// A comparison of two collections of two element types in <c>VARIANT</c> boxes, in a condition and in a value, alone,
        /// in a <c>COALESCE</c> with a number's box, over a <c>CASE</c> and nested, and above a view, a <c>WITH</c> and a
        /// self-join selecting the boxes, over each document alone, answers through a connection under either target the rows
        /// Calcite's own plan answers over the same document's text, each value with its CLR type, or raises as it does, and
        /// is not sent: Calcite's box keeps the declared type, so over <c>[1]</c> beside <c>[1]</c> the two boxes are unequal,
        /// and the service's arrays equal. No request may hold an <c>=</c>, since a comparison that is sent can still answer
        /// as Calcite does over these documents.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, "INTEGER ARRAY", "BIGINT ARRAY")]
        [InlineData(CosmosServiceTarget.Emulator, "INTEGER ARRAY", "BIGINT ARRAY")]
        [InlineData(CosmosServiceTarget.Azure, "INTEGER MULTISET", "BIGINT MULTISET")]
        [InlineData(CosmosServiceTarget.Emulator, "INTEGER MULTISET", "BIGINT MULTISET")]
        public void TwoCollectionsInBoxesOfTwoTypesComparedAnswerAsCalcitesOwnPlanUnderEitherTarget(CosmosServiceTarget target, string tags, string more)
        {
            var sent = new List<string>();
            var statements = Boxings.Select(s => s
                .Replace("{TBOX}", $"CAST(JSON_QUERY(c.{{D}}, '$.tags' RETURNING {tags}) AS VARIANT)", StringComparison.Ordinal)
                .Replace("{MBOX}", $"CAST(JSON_QUERY(c.{{D}}, '$.more' RETURNING {more}) AS VARIANT)", StringComparison.Ordinal)
                .Replace("{MT}", more, StringComparison.Ordinal)).ToArray();

            Disagreements("BIGINT", statements, sent, _service.Placed, target, typed: true).Should().BeEmpty();
            sent.Should().OnlyContain(s => s.Contains('=', StringComparison.Ordinal) == false, "the comparison is computed in process");
        }

        /// <summary>
        /// An array's <c>VARIANT</c> box where nothing compares it, selected, boxed again, in a <c>COALESCE</c> or a <c>CASE</c>,
        /// grouped by, an item of it, its cast to text, and tested for null, of <c>INTEGER</c>, <c>BIGINT</c>, <c>DOUBLE</c>,
        /// <c>VARCHAR</c>, <c>BOOLEAN</c> and <c>ANY</c> arrays and of an array of <c>INTEGER</c> arrays, over each document
        /// alone, answers through a connection under either target the rows Calcite's own plan answers over the same document's
        /// text, each value with its CLR type, or raises as it does: Calcite's box keeps the declared type, and whether it is
        /// null is whether the array is only where Calcite can build it, which over an <c>ANY ARRAY</c> it fails to do for
        /// every statement, and over an array of arrays for every document holding an element that is neither null nor an
        /// array.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, "INTEGER")]
        [InlineData(CosmosServiceTarget.Emulator, "INTEGER")]
        [InlineData(CosmosServiceTarget.Azure, "BIGINT")]
        [InlineData(CosmosServiceTarget.Emulator, "BIGINT")]
        [InlineData(CosmosServiceTarget.Azure, "DOUBLE")]
        [InlineData(CosmosServiceTarget.Emulator, "DOUBLE")]
        [InlineData(CosmosServiceTarget.Azure, "VARCHAR")]
        [InlineData(CosmosServiceTarget.Emulator, "VARCHAR")]
        [InlineData(CosmosServiceTarget.Azure, "BOOLEAN")]
        [InlineData(CosmosServiceTarget.Emulator, "BOOLEAN")]
        [InlineData(CosmosServiceTarget.Azure, "ANY")]
        [InlineData(CosmosServiceTarget.Emulator, "ANY")]
        [InlineData(CosmosServiceTarget.Azure, "INTEGER ARRAY")]
        [InlineData(CosmosServiceTarget.Emulator, "INTEGER ARRAY")]
        public void AnArrayInABoxAnswersAsCalcitesOwnPlanUnderEitherTarget(CosmosServiceTarget target, string element)
        {
            Disagreements(element, Selections, [], _service.Placed, target, typed: true).Should().BeEmpty();
        }

        /// <summary>
        /// A comparison of an array's <c>VARIANT</c> box with the box of a plain <c>JSON_QUERY</c> or of a number, the
        /// array's box on the right and on the left, in a condition, over each document alone, answers through a connection
        /// under either target the rows Calcite's own plan answers over the same document's text, each value with its CLR
        /// type, or raises as it does, and is not sent: Calcite's box keeps the array's declared type, which the service does
        /// not see. Sent, the number's equality and inequality answer as Calcite does over these documents, so no request may
        /// hold a comparison, in whatever spelling it writes the array.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, "INTEGER")]
        [InlineData(CosmosServiceTarget.Emulator, "INTEGER")]
        [InlineData(CosmosServiceTarget.Azure, "VARCHAR")]
        [InlineData(CosmosServiceTarget.Emulator, "VARCHAR")]
        public void AnArrayInABoxBesideABoxOfAnotherKindComparedAnswersAsCalcitesOwnPlanUnderEitherTarget(CosmosServiceTarget target, string element)
        {
            var sent = new List<string>();

            Disagreements(element, OneSidedBoxings, sent, _service.Placed, target, typed: true).Should().BeEmpty();
            sent.Should().OnlyContain(s => s.Contains('=', StringComparison.Ordinal) == false, "the comparison is computed in process");
        }

        /// <summary>
        /// The <c>VARIANT</c> box of an element of an <c>ANY ARRAY</c> taken apart, tested for null and compared with a
        /// number's box, and the box of its first item, over each document alone, raise through a connection under either
        /// target as Calcite's own plan does over the same document's text, which has no box for <c>ANY</c> and fails every
        /// statement that holds one, and no request asks anything of the element: sent, the null test kept every document
        /// holding an element, and the equality kept <c>[1]</c>.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure)]
        [InlineData(CosmosServiceTarget.Emulator)]
        public void AnAnyElementInABoxAnswersAsCalcitesOwnPlanUnderEitherTarget(CosmosServiceTarget target)
        {
            var sent = new List<string>();

            Disagreements("ANY", ElementBoxings, sent, _service.Placed, target, typed: true).Should().BeEmpty();
            sent.Should().OnlyContain(s => s.Contains("WHERE", StringComparison.Ordinal) == false, "nothing is asked of the element");
        }

        /// <summary>
        /// Each statement, over each document alone, through a connection under the emulator's target and through Calcite's
        /// own plan over the same document's text: where the two answer otherwise, or raise otherwise. Skips without an
        /// emulator.
        /// </summary>
        List<string> Disagreements(string element, string[] statements, List<string> sent)
        {
            if (_service.Unavailable is null && CosmosEmulator.ServiceTarget != CosmosServiceTarget.Emulator)
                Assert.Skip("This service is not an emulator: the functions and the comparison are sent to it, and it stores such an integer as a double.");

            return Disagreements(element, statements, sent, _service.Containers, CosmosServiceTarget.Emulator);
        }

        /// <summary>
        /// Each statement, over each document of <paramref name="containers"/> alone, through a connection under <paramref
        /// name="target"/>, its paths <c>tags</c> and <c>more</c> declared arrays where <paramref name="declared"/> says so,
        /// and through Calcite's own plan over the same document's text: where the two answer otherwise, each value compared
        /// with its CLR type where <paramref name="typed"/> says so, or raise otherwise. Skips without a service.
        /// </summary>
        List<string> Disagreements(string element, string[] statements, List<string> sent, List<Container> containers, CosmosServiceTarget target, bool declared = false, bool typed = false)
        {
            if (_service.Unavailable is not null)
                Assert.Skip("This needs a service. " + _service.Unavailable);

            containers.Should().NotBeEmpty("a theory that compares nothing proves nothing");

            string Over(string sql, string table, string document) => sql
                .Replace("{TAGS}", $"JSON_QUERY(c.{{D}}, '$.tags' RETURNING {element} ARRAY)", StringComparison.Ordinal)
                .Replace("{MORE}", $"JSON_QUERY(c.{{D}}, '$.more' RETURNING {element} ARRAY)", StringComparison.Ordinal)
                .Replace("{E}", element, StringComparison.Ordinal)
                .Replace("{D}", $"\"{document}\"", StringComparison.Ordinal).Replace("{T}", $"\"{table}\"", StringComparison.Ordinal);

            var wrong = new List<string>();
            foreach (var container in containers)
            {
                using var source = Open(new RecordingExecutor(new CosmosQueryExecutor(container), sent), target, declared);
                using var adapter = source.OpenConnection();
                var stored = Rows(adapter, "SELECT c.\"DOC\" FROM \"items\" AS c").Single();

                using var calcite = MaterialisedTable.Open("all");
                var oracle = MaterialisedTable.Of([stored]).AddTo(calcite);

                foreach (var sql in statements)
                {
                    var answered = Outcome(adapter, Over(sql, "items", "DOC"), typed);
                    var expected = Outcome(calcite, Over(sql, oracle, "d"), typed);
                    TestContext.Current.TestOutputHelper?.WriteLine($"{stored.ReplaceLineEndings(" ")}: {Over(sql, "items", "DOC")}: {answered} / Calcite {expected}");
                    if (answered != expected)
                        wrong.Add($"{Over(sql, "items", "DOC")} over {stored}: {answered} where Calcite answers {expected}");
                }
            }

            return wrong;
        }

        /// <summary>A connection over a container as the table <c>items</c>, its service the target's, with every function library.</summary>
        static DbDataSource Open(ICosmosQueryExecutor executor, CosmosServiceTarget target, bool declared)
        {
            var metadata = new CosmosContainerMetadata("items", ["/category"]);
            if (declared)
                metadata = metadata.WithFacts(new[] { "tags", "more" }.Select(name => JsonFactRule.Unconditional(new JsonFact(JsonDocumentPath.Root.Property(name), new JsonClaim.OfType(JsonType.Array)))));

            var table = new CosmosTable(TestReasoning.Bind(metadata).WithServiceTarget(target), executor);
            var builder = new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
                Fun = "all",
            };

            return new CalciteDataSourceBuilder(builder.ConnectionString).ConfigureRootSchema(root => root.add("items", table)).Build();
        }

        /// <summary>The rows a statement answers, each value with its CLR type where <paramref name="typed"/> says so, or the type of the innermost exception it raises.</summary>
        static string Outcome(DbConnection connection, string sql, bool typed)
        {
            try
            {
                return "[" + string.Join("; ", Rows(connection, sql, typed)) + "]";
            }
            catch (Exception e)
            {
                return "raises " + e.GetBaseException().GetType().Name;
            }
        }

        static List<string> Rows(DbConnection connection, string sql, bool typed = false)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read())
                rows.Add(string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => Shown(reader.IsDBNull(i) ? null : reader.GetValue(i), typed))));

            return rows;
        }

        /// <summary>A value as text, an array's elements in braces, and with its CLR type where <paramref name="typed"/> says so: a box keeps the declared type, so <c>{1}</c> of <c>Int32</c> and of <c>Int64</c> differ.</summary>
        static string Shown(object? value, bool typed) => value switch
        {
            null => "null",
            Array array => "{" + string.Join(",", array.Cast<object?>().Select(element => Shown(element, typed))) + "}" + (typed ? ":" + array.GetType().Name : ""),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)! + (typed ? ":" + value.GetType().Name : ""),
        };

        /// <summary>An executor that keeps the text of each request it passes on.</summary>
        sealed class RecordingExecutor(ICosmosQueryExecutor inner, List<string> sent) : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                lock (sent)
                    sent.Add(query.Sql);

                return inner.OpenAsync(query, partitionKey, cancellationToken);
            }

        }

        /// <summary>A database of its own, with a container for each document, those holding integers past long on an emulator alone.</summary>
        public sealed class Fixture : CosmosEvalServiceTests.Fixture
        {

            public Fixture() : base("computed_arrays") { }

            internal List<Container> Containers { get; } = [];

            /// <summary>A container for each of <see cref="ComputedArrayServiceTests.Placed"/>.</summary>
            internal List<Container> Placed { get; } = [];

            protected override async Task Seed(Database database, CancellationToken token)
            {
                if (CosmosEmulator.ServiceTarget == CosmosServiceTarget.Emulator)
                    await Write(database, "items", "f", Arrays, Containers, token);

                await Write(database, "placed", "p", ComputedArrayServiceTests.Placed, Placed, token);
            }

            /// <summary>Writes each document's two arrays alone in a container of its own.</summary>
            static async Task Write(Database database, string name, string prefix, (string Tags, string More)[] arrays, List<Container> containers, CancellationToken token)
            {
                foreach (var ((tags, more), i) in arrays.Select((a, i) => (a, i)))
                {
                    var container = (await database.CreateContainerIfNotExistsAsync(new ContainerProperties(name + i, "/category"), cancellationToken: token)).Container;
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes($$"""{"id":"{{prefix}}{{i}}","category":"c","tags":{{tags}},"more":{{more}}}"""));
                    using var written = (await container.UpsertItemStreamAsync(stream, new PartitionKey("c"), cancellationToken: token)).EnsureSuccessStatusCode();
                    containers.Add(container);
                }
            }

        }

    }

}
