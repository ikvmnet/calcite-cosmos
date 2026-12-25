using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Sql;

using FluentAssertions;

using org.apache.calcite.rel.core;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

using Xunit;

using static Apache.Calcite.Cosmos.Adapter.Sql.CosmosFunctionCrossing;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// Generates <c>Sql/operator-crossing.tsv</c>: a row for each candidate Cosmos form of each operator key, or one "none"
    /// row with its reason, and the rows that name a shape of several operators (<c>DESIGN.md</c>, <i>An operator is known
    /// by what it is, and what Cosmos offers for it</i>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Generated before any row is reviewed.</b> Every key of the universe is asked, and the crossing holds a row for
    /// each key Calcite can compute in process (<see cref="OperatorImplementors.HasBody"/>) and each key any rule finds a
    /// candidate for. The rules, in order:
    /// </para>
    /// <list type="number">
    /// <item><b>By name:</b> a rename to the published function, operator or keyword whose name is the key's name part,
    /// matched without case, as the service matches a name, but where the review finds the operator computes another
    /// function under that name (<see cref="OtherMeanings"/>).</item>
    /// <item><b>Today's spelling:</b> the older translator is asked to write the key's sample calls
    /// (<see cref="OperatorProbe"/>), a filter where the call answers a boolean, then a value, a projection and a rank, and
    /// the first text it writes is frozen into the key's <c>today</c> column, with the published names it holds as a
    /// candidate, a rename only where it applies one name to the call's own operands in order; an aggregate is asked of
    /// <c>CosmosAggregate.CanImplement</c>, grouped and not. A key whose write is wrong today has no such candidate. A key
    /// the committed crossing holds keeps its frozen cell and the candidates it gave, so only a new key is asked, and one
    /// whose cell says no sample built.</item>
    /// <item><b>Transcribed:</b> the rows the first enumeration of both surfaces gave, which asked the older translator for
    /// each operator of Calcite's tables and set it beside the published list by hand, and the rows a review of that list
    /// adds, each naming which of the two it came from.</item>
    /// <item><b>By meaning:</b> a key with a body and no candidate of its own takes the candidates of every key that shares
    /// the Java method Calcite's implementor binds, or a <c>SqlKind</c> but <c>OTHER_FUNCTION</c> and <c>OTHER</c>, to a
    /// fixed point, each unreviewed over its own operands (<see cref="Unreviewed"/>), and so never as a rename; but not a
    /// key the review finds computes another function under its name.</item>
    /// </list>
    /// <para>
    /// A key with a body and none of these has the row "none", "not in the published list" with the list's latest
    /// revision, or what the review finds its name's function differs in. The <c>delivered</c> column is the shape a connection
    /// delivers each key's sample as (<see cref="OperatorConnection"/>): <c>itself</c> where conversion and planning both keep
    /// a call of the key at the root of each expression, and otherwise what planning wrote, or why the sample delivers nothing.
    /// </para>
    /// </remarks>
    public class OperatorCrossingWriter
    {

        /// <summary>The published list's latest revision, the latest date a row's reference cites, which a key found in none of its pages was checked against.</summary>
        public static string ListDate => Published.Select(f => Regex.Match(f.Reference, @"\d{4}-\d{2}-\d{2}$").Value).Max(StringComparer.Ordinal)!;

        /// <summary>The reason a key with no candidate is given.</summary>
        public static string NotPublished => "not in the published list, " + ListDate;

        /// <summary>What a <c>today</c> cell says where no sample built: nothing was asked, so nothing is frozen.</summary>
        const string NoSample = "no sample: ";

        /// <summary>The source a row the by-name rule gives names.</summary>
        public const string ByName = "name";

        /// <summary>The source a row the older translator's answer gives names.</summary>
        public const string TodaysSpelling = "today's spelling";

        /// <summary>What a review of the published list adds is sourced as.</summary>
        const string Review = "review of the published list";

        /// <summary>
        /// The source of a row the first enumeration of both surfaces gave, and of a "none" of a name it found no Cosmos form
        /// for, which names the family too where it found none for the whole of one.
        /// </summary>
        const string Enumeration = "first enumeration of both surfaces";

        /// <summary>The source of a "none" of <c>SAFE_</c> arithmetic.</summary>
        internal const string SafeArithmetic = Enumeration + ": the SAFE_ arithmetic";

        /// <summary>The source of a "none" of the <c>MAP_*</c> family.</summary>
        internal const string MapFamily = Enumeration + ": the MAP_ family";

        /// <summary>The source of a "none" of the planar <c>ST_*</c> surface.</summary>
        internal const string PlanarSurface = Enumeration + ": the planar ST_ surface";

        /// <summary>A transcribed or reviewed row: the operators it applies to, by a name one operator carries or as <c>@Class.FIELD</c>, and what it says, a caveat in its reason.</summary>
        internal sealed record Transcribed(string[] Operators, string Candidate, string Functions, string Template, string Closer, string Source, string Reason = "");

        /// <summary>The rows the first enumeration of both surfaces gave, transcribed, and the rows a review of the published list adds.</summary>
        internal static readonly Transcribed[] Transcriptions =
        [
            // Renames.
            new(["POW"], Rename, "POWER", "", "PR 6", Enumeration),
            new(["TRUNC"], Rename, "TRUNC", "", "PR 6", Enumeration),
            new(["STARTS_WITH", "STARTSWITH"], Rename, "STARTSWITH", "", "PR 6", Enumeration),
            new(["ENDS_WITH", "ENDSWITH"], Rename, "ENDSWITH", "", "PR 6", Enumeration),
            new(["ARRAY_LENGTH", "ARRAY_SIZE"], Rename, "ARRAY_LENGTH", "", "PR 6", Enumeration),
            new(["ARRAY_CONTAINS"], Rename, "ARRAY_CONTAINS", "", "PR 6", Enumeration),

            // Shapes.
            new(["CONTAINS_SUBSTR"], Shape, "CONTAINS", "CONTAINS($0, $1, true)", "PR 7", Enumeration),
            new(["SPLIT", "STRING_TO_ARRAY"], Shape, "STRINGSPLIT", "STRINGSPLIT($0, $1)", "PR 7", Enumeration),
            new(["ARRAY_JOIN", "ARRAY_TO_STRING"], Shape, "STRINGJOIN", "STRINGJOIN($0, $1)", "PR 7", Enumeration, "with two operands only: the service's STRINGJOIN takes no replacement for a null, which Calcite's third operand is"),
            new(["REGEXP_CONTAINS"], Shape, "REGEXMATCH", "REGEXMATCH($0, $1)", "PR 7", Enumeration, Dialect),
            new(["REGEXP_EXTRACT"], Shape, "REGEXEXTRACT", "", "PR 7", Enumeration, Dialect),
            new(["REGEXP_EXTRACT_ALL"], Shape, "REGEXEXTRACTALL", "", "PR 7", Enumeration, Dialect),
            new(["@SqlLibraryOperators.REGEXP_REPLACE_2", "@SqlLibraryOperators.REGEXP_REPLACE_3", "@SqlLibraryOperators.REGEXP_REPLACE_4", "@SqlLibraryOperators.REGEXP_REPLACE_5", "@SqlLibraryOperators.REGEXP_REPLACE_5_ORACLE", "@SqlLibraryOperators.REGEXP_REPLACE_6", "@SqlLibraryOperators.REGEXP_REPLACE_BIG_QUERY_3", "@SqlLibraryOperators.REGEXP_REPLACE_PG_3", "@SqlLibraryOperators.REGEXP_REPLACE_PG_4"], Shape, "REGEXREPLACE, REGEXREPLACEALL", "", "PR 7", Enumeration, "REGEXREPLACE for the first match and REGEXREPLACEALL for every one, as the occurrence operand says; " + Dialect),
            new(["SUBSTRING_INDEX"], Shape, "SUBSTRINGBEFORE, LASTSUBSTRINGAFTER", "SUBSTRING_INDEX($0, $1, 1) -> SUBSTRINGBEFORE($0, $1); SUBSTRING_INDEX($0, $1, -1) -> LASTSUBSTRINGAFTER($0, $1)", "PR 7", Enumeration, "SUBSTRINGBEFORE at a count of 1, LASTSUBSTRINGAFTER at -1, and neither at another count"),
            new(["IS_INF"], Shape, "NOT, IS_FINITE_NUMBER", "NOT(IS_FINITE_NUMBER($0))", "PR 7", Enumeration, "only over a number"),
            new(["IS_NAN"], Shape, "IS_FINITE_NUMBER", "", "PR 7", Enumeration, "as its negation, with a type test beside it"),
            new(["MEMBER OF"], Shape, "ARRAY_CONTAINS", "ARRAY_CONTAINS($1, $0)", "PR 6", Enumeration),
            new(["ARRAYS_OVERLAP"], Shape, "ARRAY_CONTAINS_ANY", "ARRAYS_OVERLAP($0, ARRAY[$1, $2]) -> ARRAY_CONTAINS_ANY($0, $1, $2)", "PR 7", Enumeration, "only where the second array's elements are written out: ARRAY_CONTAINS_ANY takes loose values rather than an array"),
            new(["BITAND"], Shape, "INTBITAND, &", "INTBITAND($0, $1) or &($0, $1)", "PR 7", Enumeration),
            new(["BITOR"], Shape, "INTBITOR, |", "INTBITOR($0, $1) or |($0, $1)", "PR 7", Enumeration),
            new(["BITXOR"], Shape, "INTBITXOR, ^", "INTBITXOR($0, $1) or ^($0, $1)", "PR 7", Enumeration),
            new(["BITNOT"], Shape, "INTBITNOT", "INTBITNOT($0)", "PR 7", Enumeration),
            new(["LEFTSHIFT"], Shape, "INTBITLEFTSHIFT, <<", "INTBITLEFTSHIFT($0, $1) or <<($0, $1)", "PR 7", Enumeration),
            new(["RIGHTSHIFT"], Shape, "INTBITRIGHTSHIFT, >>, >>>", "INTBITRIGHTSHIFT($0, $1), >>($0, $1) or >>>($0, $1)", "PR 7", Enumeration),
            new(["RAND", "RANDOM"], Shape, "RAND", "RAND()", "PR 7", Enumeration, "only where a plan may draw it at the service: it is not deterministic, so a push moves where its value is drawn"),

            // Over a declared stored form.
            new(["@SqlStdOperatorTable.EXTRACT", "DATE_PART", "DATEPART"], StoredFormRewrite, "DATETIMEPART", "DATETIMEPART(unit, $1), $0 the unit", "PR 8", Enumeration, DatePartUnits),
            .. new[] { ("YEAR", "yyyy"), ("MONTH", "mm"), ("DAYOFMONTH", "dd"), ("HOUR", "hh"), ("MINUTE", "mi"), ("SECOND", "ss") }.Select(part =>
                new Transcribed([part.Item1], StoredFormRewrite, "DATETIMEPART", $"DATETIMEPART('{part.Item2}', $0)", "PR 8", Enumeration)),
            new(["QUARTER"], StoredFormRewrite, "DATETIMEPART, FLOOR, +, /", "FLOOR((DATETIMEPART('mm', $0) + 2) / 3)", "PR 8", Enumeration),
            new(["DAYOFYEAR"], StoredFormRewrite, "DATETIMEDIFF, DATETIMEFROMPARTS, DATETIMEPART, +", "DATETIMEDIFF('dd', DATETIMEFROMPARTS(DATETIMEPART('yyyy', $0), 1, 1), $0) + 1", "PR 8", Enumeration),
            new(["WEEK"], StoredFormRewrite, "DATETIMEDIFF, DATETIMEFROMPARTS, DATETIMEPART, FLOOR, IIF, +, -, /, %", "", "PR 8", Enumeration, "as the ISO 8601 week Calcite computes: the days since the Monday of the week holding 4 January, divided by 7 and floored, plus 1, a date before that Monday in the previous year's last week and one from the next year's such Monday in week 1, each Monday found from the day of the week of 4 January, counted from a Monday the statement writes: the service's DATETIMEPART reads no week and no day of the week (query/datetimepart, 2025-11-21)"),
            new(["TIMESTAMPADD", "DATEADD"], StoredFormRewrite, "DATETIMEADD", "DATETIMEADD(unit, $1, $2), $0 the unit", "PR 8", Enumeration),
            new(["@SqlLibraryOperators.DATE_ADD", "DATETIME_ADD", "TIMESTAMP_ADD"], StoredFormRewrite, "DATETIMEADD", "DATETIMEADD(unit, n, $0), $1 an interval of n units", "PR 8", Enumeration),
            new(["@SqlLibraryOperators.DATE_SUB", "DATETIME_SUB", "TIMESTAMP_SUB"], StoredFormRewrite, "DATETIMEADD, -", "DATETIMEADD(unit, -n, $0), $1 an interval of n units", "PR 8", Enumeration),
            new(["@SqlLibraryOperators.DATE_ADD_SPARK"], StoredFormRewrite, "DATETIMEADD", "DATETIMEADD('dd', $1, $0)", "PR 8", Enumeration),
            new(["@SqlLibraryOperators.DATE_SUB_SPARK"], StoredFormRewrite, "DATETIMEADD, -", "DATETIMEADD('dd', -($1), $0)", "PR 8", Enumeration),
            new(["TIMESTAMPDIFF", "DATEDIFF"], StoredFormRewrite, "DATETIMEDIFF", "DATETIMEDIFF(unit, $1, $2), $0 the unit", "PR 8", Enumeration),
            new(["DATE_DIFF", "DATETIME_DIFF"], StoredFormRewrite, "DATETIMEDIFF", "DATETIMEDIFF(unit, $1, $0), $2 the unit", "PR 8", Enumeration),
            new(["@SqlStdOperatorTable.FLOOR", "@SqlLibraryOperators.FLOOR_BIG_QUERY", "DATE_TRUNC", "TIMESTAMP_TRUNC", "DATETIME_TRUNC"], StoredFormRewrite, "DATETIMEBIN", "DATETIMEBIN($0, unit), $1 the unit", "PR 8", Enumeration),
            new(["UNIX_MILLIS"], StoredFormRewrite, "DATETIMETOTIMESTAMP", "DATETIMETOTIMESTAMP($0)", "PR 8", Enumeration),
            new(["UNIX_SECONDS"], StoredFormRewrite, "DATETIMETOTIMESTAMP", "DATETIMETOTIMESTAMP($0) in seconds, rounded down", "PR 8", Enumeration),
            new(["TIMESTAMP_MILLIS"], StoredFormRewrite, "TIMESTAMPTODATETIME", "TIMESTAMPTODATETIME($0)", "PR 8", Enumeration),
            new(["TIMESTAMP_SECONDS"], StoredFormRewrite, "TIMESTAMPTODATETIME", "TIMESTAMPTODATETIME($0 in milliseconds)", "PR 8", Enumeration),
            new(["CURRENT_TIMESTAMP", "LOCALTIMESTAMP", "CURRENT_DATE", "CURRENT_DATETIME"], StoredFormRewrite, "GETCURRENTDATETIME, GETCURRENTDATETIMESTATIC", "GETCURRENTDATETIME() or GETCURRENTDATETIMESTATIC()", "PR 8", Enumeration, "GETCURRENTDATETIMESTATIC where a statement wants one reading for every row"),
            new(["DATETIME"], StoredFormRewrite, "DATETIMEFROMPARTS", "DATETIMEFROMPARTS($0, $1, $2, $3, $4, $5), of six integers", "PR 8", Enumeration),

            // The datetime arithmetic, which the service's + and - do not compute, by the review.
            new(["@SqlStdOperatorTable.MINUS_DATE"], StoredFormRewrite, "DATETIMEDIFF", "-($0, $1) as an interval of unit -> DATETIMEDIFF(unit, $1, $0)", "PR 8", Review),
            new(["TIMESTAMP_DIFF", "TIME_DIFF"], StoredFormRewrite, "DATETIMEDIFF", "DATETIMEDIFF(unit, $1, $0), $2 the unit", "PR 8", Review),
            new(["@SqlInternalOperators.MINUS_DATE2"], StoredFormRewrite, "DATETIMEADD, -", "-($0, $1), $1 an interval of n units -> DATETIMEADD(unit, -n, $0)", "PR 8", Review),
            new(["@SqlStdOperatorTable.DATETIME_PLUS"], StoredFormRewrite, "DATETIMEADD", "+($0, $1), $1 an interval of n units -> DATETIMEADD(unit, n, $0)", "PR 8", Review),

            // Aggregates written in the service's five, and BOOLAND_AGG and BOOLOR_AGG, which the enumeration predates, by the review.
            new(["COUNTIF"], Rewrite, "SUM, IIF", "SUM(IIF($0, 1, 0))", "PR 12", Enumeration),
            new(["EVERY", "BOOL_AND", "LOGICAL_AND"], Rewrite, "MIN, IIF, =", "=(MIN(IIF($0, 1, 0)), 1)", "PR 12", Enumeration, NoNull),
            new(["SOME", "BOOL_OR", "LOGICAL_OR"], Rewrite, "MAX, IIF, =", "=(MAX(IIF($0, 1, 0)), 1)", "PR 12", Enumeration, NoNull),
            new(["BOOLAND_AGG"], Rewrite, "MIN, IIF, =", "=(MIN(IIF($0, 1, 0)), 1)", "PR 12", Review, NoNull),
            new(["BOOLOR_AGG"], Rewrite, "MAX, IIF, =", "=(MAX(IIF($0, 1, 0)), 1)", "PR 12", Review, NoNull),
            new(["VAR_POP", "VAR_SAMP", "STDDEV_POP", "STDDEV_SAMP"], Rewrite, "SUM, COUNT, *", "SUM($0), SUM(*($0, $0)) and COUNT($0), combined above the scan", "PR 12", Enumeration),
            new(["ANY_VALUE"], Rewrite, "MIN, MAX", "MIN($0)", "PR 12", Enumeration),

            // An array literal, written as JSON.
            new(["@SqlStdOperatorTable.ARRAY_VALUE_CONSTRUCTOR"], Shape, "[array]", "[$0, $1]", "PR 7", Enumeration),
            new(["@SqlLibraryOperators.ARRAY"], Shape, "[array]", "[$0, $1]", "PR 7", Review),
            new(["JSON_ARRAY"], Shape, "[array]", "[$0, $1]", "PR 7", Review, "only where no operand is null: Calcite leaves a null out by default"),

            // What a review of the published list finds a form for.
            new(["LOG2"], Shape, "LOG", "LOG($0, 2)", "PR 7", Review),
            new(["SPACE"], Shape, "REPLICATE", "REPLICATE(' ', $0)", "PR 7", Review),
            new(["@SqlStdOperatorTable.POSIX_REGEX_CASE_SENSITIVE"], Shape, "REGEXMATCH", "REGEXMATCH($0, $1)", "PR 7", Review, Dialect),
            new(["@SqlStdOperatorTable.POSIX_REGEX_CASE_INSENSITIVE"], Shape, "REGEXMATCH", "REGEXMATCH($0, $1, 'i')", "PR 7", Review, Dialect),
            new(["@SqlStdOperatorTable.NEGATED_POSIX_REGEX_CASE_SENSITIVE"], Shape, "NOT, REGEXMATCH", "NOT(REGEXMATCH($0, $1))", "PR 7", Review, Dialect),
            new(["@SqlStdOperatorTable.NEGATED_POSIX_REGEX_CASE_INSENSITIVE"], Shape, "NOT, REGEXMATCH", "NOT(REGEXMATCH($0, $1, 'i'))", "PR 7", Review, Dialect),
            new(["RLIKE", "REGEXP", "REGEXP_LIKE"], Shape, "REGEXMATCH", "REGEXMATCH($0, $1)", "PR 7", Review),
            new(["@SqlStdOperatorTable.PLUS"], Shape, "INTADD", "INTADD($0, $1)", "PR 7", Review, Wraps),
            new(["@SqlStdOperatorTable.MINUS"], Shape, "INTSUB", "INTSUB($0, $1)", "PR 7", Review, Wraps),
            new(["@SqlStdOperatorTable.MULTIPLY"], Shape, "INTMUL", "INTMUL($0, $1)", "PR 7", Review, Wraps),
            new(["@SqlStdOperatorTable.DIVIDE", "@SqlStdOperatorTable.DIVIDE_INTEGER", "@SqlStdOperatorTable.CHECKED_DIVIDE", "@SqlStdOperatorTable.CHECKED_DIVIDE_INTEGER"], Shape, "INTDIV", "INTDIV($0, $1)", "PR 7", Review,
                "only where the divisor is not -1 under the least value: Calcite raises there"),
            new(["@SqlStdOperatorTable.MOD"], Shape, "%", "%($0, $1)", "PR 6", Review),
            new(["@SqlStdOperatorTable.MOD"], Shape, "INTMOD", "INTMOD($0, $1)", "PR 7", Review),
            new(["COALESCE"], Shape, "??", "??($0, $1)", "PR 10", Review, "only where $0 is never null: the service's ?? replaces an undefined, and what it makes of a null is unmeasured"),
            new(["@SqlStdOperatorTable.CASE"], Shape, "?:", "?:($0, $1, $2)", "PR 10", Review),
            new(["@SqlStdOperatorTable.CASE"], Shape, "IIF", "IIF($0, $1, $2)", "PR 10", Review),
            new(["@SqlStdOperatorTable.ITEM"], Shape, "[index], -", "$0[-($1, 1)]", "PR 6", Review, "only where $0 is an array, an object or null: Calcite raises over a string or a number"),
            new(["@SqlStdOperatorTable.ITEM"], Shape, ".property", "$0.$1", "PR 6", Review, "a character key: only where $0 is an object or null: Calcite raises over an array"),
            new(["@SqlLibraryOperators.OFFSET"], Shape, "[index]", "$0[$1]", "PR 7", Review, ItemWithin + " and where $1 lies outside it"),
            new(["@SqlLibraryOperators.ORDINAL"], Shape, "[index], -", "$0[-($1, 1)]", "PR 7", Review, ItemWithin + " and where $1 lies outside it"),
            new(["@SqlLibraryOperators.SAFE_OFFSET"], Shape, "[index]", "$0[$1]", "PR 7", Review, ItemWithin + " and where $1 is its length or one past it"),
            new(["@SqlLibraryOperators.SAFE_ORDINAL"], Shape, "[index], -", "$0[-($1, 1)]", "PR 7", Review, ItemWithin),
            new(["@SqlLibraryOperators.LOG_MYSQL"], Shape, "LOG", "LOG_MYSQL($0) -> LOG($0); LOG_MYSQL($0, $1) -> LOG($1, $0)", "PR 7", Review),
            new(["@SqlLibraryOperators.LOG_POSTGRES"], Shape, "LOG", "LOG_POSTGRES($0) -> LOG($0, 10); LOG_POSTGRES($0, $1) -> LOG($1, $0)", "PR 7", Review),
            new(["POSITION"], Shape, "INDEX_OF, +", "+(INDEX_OF($1, $0), 1)", "PR 7", Review, "two operands only: the template drops the start and the occurrence Calcite's POSITION also takes"),
            new(["STRPOS", "INSTR"], Shape, "INDEX_OF, +", "+(INDEX_OF($0, $1), 1)", "PR 7", Review, "two operands only, the string first: Calcite converts a call to POSITION, its operands swapped, before Rex"),
            new(["REPEAT"], Rename, "REPLICATE", "", "PR 6", Review),
            new(["@SqlStdOperatorTable.MAP_VALUE_CONSTRUCTOR", "@SqlLibraryOperators.MAP", "JSON_OBJECT"], Shape, "{object}", "{$0: $1}", "PR 7", Review),
            new(["@SqlStdOperatorTable.BETWEEN"], Shape, "BETWEEN", "BETWEEN($0, $1, $2)", "PR 7", Enumeration),
            new(["@SqlStdOperatorTable.NOT_BETWEEN"], Shape, "NOT, BETWEEN", "NOT(BETWEEN($0, $1, $2))", "PR 7", Enumeration),
            new(["@SqlStdOperatorTable.DOT"], Shape, ".property", "$0.$1", "PR 6", Review),
            new(["JSON_EXISTS"], Shape, "IS_DEFINED", "JSON_EXISTS($0, '$.p') -> IS_DEFINED($0.p)", "PR 7", Review, "only where the path holds no JSON null, which Calcite reads as absent and IS_DEFINED as present; in strict mode an absent path is an error, which the ON ERROR clause answers"),
            new(["IS NOT DISTINCT FROM"], Shape, "=", "=($0, $1)", "PR 7", Review, "the service's = answers true for null = null, as this does, and undefined over an absent operand, so only where both are defined"),
            new(["IS DISTINCT FROM"], Shape, "NOT, =", "NOT(=($0, $1))", "PR 7", Review, "the service's = answers true for null = null, as this does, and undefined over an absent operand, so only where both are defined"),
            new(["TRIM"], Shape, "LTRIM, RTRIM", "TRIM(LEADING ' ' FROM $0) -> LTRIM($0); TRIM(TRAILING ' ' FROM $0) -> RTRIM($0)", "PR 7", Review),
            new(["@SqlStdOperatorTable.ARRAY_QUERY"], Shape, "ARRAY, FROM ... IN", "", "PR 7", Review),
            new(["@SqlStdOperatorTable.SCALAR_QUERY"], Shape, "(SELECT VALUE ...)", "", "PR 7", Review),
            new(["@SqlLibraryOperators.EXISTS"], Shape, "EXISTS, FROM ... IN", "EXISTS(SELECT VALUE x FROM x IN $0 WHERE $1(x))", "PR 17", Review),
            new(["@SqlStdOperatorTable.LIKE"], Shape, "STARTSWITH", "LIKE($0, 'p%') -> STARTSWITH($0, 'p')", "PR 6", Review, Prefix),
            new(["@SqlStdOperatorTable.NOT_LIKE"], Shape, "NOT, STARTSWITH", "NOT LIKE($0, 'p%') -> NOT(STARTSWITH($0, 'p'))", "PR 7", Review, Prefix),
            new(["@SqlLibraryOperators.ILIKE"], Shape, "STARTSWITH", "ILIKE($0, 'p%') -> STARTSWITH($0, 'p', true)", "PR 7", Review, Prefix + "; " + AsciiCase),
            new(["@SqlLibraryOperators.NOT_ILIKE"], Shape, "NOT, STARTSWITH", "NOT ILIKE($0, 'p%') -> NOT(STARTSWITH($0, 'p', true))", "PR 7", Review, Prefix + "; " + AsciiCase),

            // A published form of the operator's name that holds over part of what the operator takes, by the review.
            new(["@SqlStdOperatorTable.PLUS"], Rename, "+", "", "PR 6", Review, Wraps),
            new(["@SqlStdOperatorTable.MINUS", "@SqlStdOperatorTable.UNARY_MINUS"], Rename, "-", "", "PR 6", Review, Wraps),
            new(["@SqlStdOperatorTable.MULTIPLY"], Rename, "*", "", "PR 6", Review, Wraps),
            new(["@SqlStdOperatorTable.CHECKED_PLUS"], Rename, "+", "", "PR 6", Review, Raises),
            new(["@SqlStdOperatorTable.CHECKED_MINUS", "@SqlStdOperatorTable.CHECKED_UNARY_MINUS"], Rename, "-", "", "PR 6", Review, Raises),
            new(["@SqlStdOperatorTable.CHECKED_MULTIPLY"], Rename, "*", "", "PR 6", Review, Raises),
            new(["@SqlStdOperatorTable.DIVIDE"], Rename, "/", "", "PR 6", Review, "only where an operand is not an integer: over two integers Calcite truncates"),
            new(["@SqlStdOperatorTable.LIKE"], Rename, "LIKE", "", "PR 6", Review, "only over a pattern that holds no [: the service reads [...] as a range of characters, which SQL does not"),
            new(["@SqlStdOperatorTable.FLOOR", "@SqlLibraryOperators.FLOOR_BIG_QUERY"], Rename, "FLOOR", "", "PR 6", Review, "only over a number: Calcite's also rounds a datetime down to a unit"),
            new(["@SqlStdOperatorTable.CEIL", "@SqlLibraryOperators.CEIL_BIG_QUERY"], Rename, "CEILING", "", "PR 6", Review, "only over a number: Calcite's also rounds a datetime up to a unit"),
            new(["@SqlLibraryOperators.REVERSE_SPARK"], Rename, "REVERSE", "", "PR 6", Review, "only over a string: Spark's also reverses an array, which the service's does not"),

            // A geography's type, as GeoJSON names it: Calcite's own geography, which is not the planar surface, and the package's.
            new(["ST_GEOMETRYTYPE#fn:org.apache.calcite.runtime.GeographyValue.geometryType(org.apache.calcite.runtime.GeographyValue)", "CLR_ST_GEOG_GEOMETRYTYPE"], Shape, "UPPER, .property", "UPPER($0.type)", "PR 7", Review, "only where $0 is a geography the service holds as GeoJSON: Calcite names its type in capitals, POINT where GeoJSON writes Point"),

            // The geography functions the service computes as GeoJSON.
            new(["CLR_ST_GEOG_AREA"], Rename, "ST_AREA", "", "PR 6", Review),
            new(["CLR_ST_GEOG_CONTAINS"], Shape, "ST_WITHIN", "ST_WITHIN($1, $0)", "PR 7", Review),
            new(["CLR_ST_GEOG_DISJOINT"], Shape, "NOT, ST_INTERSECTS", "NOT(ST_INTERSECTS($0, $1))", "PR 7", Review),
            new(["CLR_ST_GEOG_X"], Shape, ".property, [index]", "$0.coordinates[0]", "PR 7", Review, "only where $0 is a point: the package answers null for any other shape"),
            new(["CLR_ST_GEOG_Y"], Shape, ".property, [index]", "$0.coordinates[1]", "PR 7", Review, "only where $0 is a point: the package answers null for any other shape"),
            new(["CLR_ST_GEOG_Z"], Shape, ".property, [index]", "$0.coordinates[2]", "PR 7", Review, "only where $0 is a point of three ordinates: the package answers NaN for a point of two, and the first coordinate's third for any other shape"),
            new(["@GeographyOperatorTable.ClrStGeogPoint", "@GeographyOperatorTable.ClrStGeogMakePoint"], Shape, "{object}, [array]", "{\"type\": \"Point\", \"coordinates\": [$0, $1]}", "PR 7", Review, Point),
            new(["@GeographyOperatorTable.ClrStGeogPoint3D", "@GeographyOperatorTable.ClrStGeogMakePoint3D"], Shape, "{object}, [array]", "{\"type\": \"Point\", \"coordinates\": [$0, $1, $2]}", "PR 7", Review, Point),
            .. Enumerable.Range(2, 5).Select(n => new Transcribed(
                [$"@GeographyOperatorTable.ClrStGeogMakeLine{n}"], Shape, "{object}, [array], .property",
                "{\"type\": \"LineString\", \"coordinates\": [" + string.Join(", ", Enumerable.Range(0, n).Select(i => $"${i}.coordinates")) + "]}", "PR 7", Review,
                "only where each operand is a point and none is null: the package takes the first coordinate of any shape, and answers null over a null")),
        ];

        /// <summary>The caveat of a form of Calcite's integer arithmetic, which wraps where the result leaves the type.</summary>
        const string Wraps = "over integers, only where the exact result lies within their type: Calcite wraps on overflow";

        /// <summary>The caveat of a form of Calcite's checked integer arithmetic, which raises where the result leaves the type.</summary>
        const string Raises = "over integers, only where the exact result lies within their type: Calcite raises on overflow";

        /// <summary>The caveat of a point written as GeoJSON.</summary>
        const string Point = "only where no operand is null: the package's point is null then, and the object is not; and where it reaches the service's spatial functions, only at a longitude within 180 degrees and a latitude within 90";

        /// <summary>The caveat of a regular expression, whose dialects differ.</summary>
        const string Dialect = "only over a pattern the service's regular expressions, PCRE with documented exceptions, read as Java's do";

        /// <summary>The caveat of a boolean aggregate written as an extreme of a choice.</summary>
        const string NoNull = "only over an operand never null or absent: the service's IIF takes its last operand there (Service.TernaryTakesThenOnTrueAlone), where Calcite's aggregate leaves the row out";

        /// <summary>The caveat of an element access a library item operator reads.</summary>
        const string ItemWithin = "only where $0 is an array and $1 lies within it: Calcite raises where $0 is not an array";

        /// <summary>The caveat of a pattern match written as a prefix test.</summary>
        const string Prefix = "only over a literal pattern with no escape whose one wildcard is a trailing %";

        /// <summary>The caveat of a match regardless of case, which Calcite makes over ASCII's letters alone.</summary>
        const string AsciiCase = "only over strings whose cased letters are ASCII: there the service ignores case as Calcite does, and beyond it Calcite's match regards case and the service's is measured only over U+00DF, U+FB00 and U+212A, which it leaves as they are (Service.CaseMappingIsSimple)";

        /// <summary>
        /// Where a published form holds over part of what an operator takes, as the registry's rows and the published pages
        /// record the service's function and as Calcite computes in process: the form, or none for a row that names no
        /// function, the value itself or a bound value; the operators whose rows naming it carry the caveat, by a name one
        /// carries, as <c>@Class.FIELD</c> or by key, or every operator where none is named; and the caveat, which names
        /// the row or page that records the service's side.
        /// </summary>
        internal sealed record Part(string Function, string[]? Operators, string Caveat);

        /// <summary>The caveat of the service's bitwise operators, which compute over 32-bit integers.</summary>
        const string Bitwise32 = "only over integers within 32-bit signed integers: the service converts each operand to one as JavaScript does (query/operators, 2025-11-21), where Calcite computes a BIGINT in 64 bits";

        /// <summary>The caveat of the service's shifts, which shift a 32-bit integer.</summary>
        const string Shift32 = "only where the value and the result lie within 32-bit signed integers and the count from 0 to 31: the service shifts a 32-bit signed integer as JavaScript does (query/operators, 2025-11-21), where Calcite shifts a BIGINT in 64 bits and shifts the other way by a negative count";

        /// <summary>The caveat of a form of Calcite's arithmetic over doubles and decimals, which the service computes in doubles.</summary>
        const string InDoubles = "over doubles, only where the result is finite: the service fails a statement that projects an infinite one (Service.IntegerArithmeticIsExactWithinLong); over decimals, only where a double holds each operand and the result exactly: Calcite's are exact (Calcite.DecimalArithmeticIsExact)";

        /// <summary>The caveat of a function whose result can be no number JSON holds.</summary>
        const string Finite = "only where the result is finite: the service fails a statement that projects a result JSON cannot hold, where Calcite answers an infinity or NaN (Service.IntegerArithmeticIsExactWithinLong)";

        /// <summary>The caveat of a logarithm, which the service fails at 0, up to what Calcite does there.</summary>
        const string Positive = "only over a positive operand: the service fails a statement that projects it at 0 (Service.OutOfDomainArithmeticFailsTheStatement)";

        /// <summary>The caveat of a function out of whose domain Calcite answers NaN.</summary>
        static string Domain(string domain) => $"only {domain}: the service fails the statement outside it, where Calcite answers NaN (Service.OutOfDomainArithmeticFailsTheStatement)";

        /// <summary>The caveat of one of the service's integer functions, each undefined over a number not an integer and answering a 64-bit integer.</summary>
        static string Integers(string function, string more = "", string where = "") =>
            $"only over integers{more}: the service's {function} is undefined over any other number{where} and answers a 64-bit integer ({string.Join(" and ", new[] { "query/" + function.ToLowerInvariant(), "query/intbitand" }.Distinct())}, 2025-11-21)";

        /// <summary>The caveat of an ordering comparison over two nulls.</summary>
        const string OrderOverNull = "only where neither operand is null: the service's <= and >= are true of two nulls and < and > false of them (Service.TwoPathsCompareAsAPathAndALiteral), where Calcite's are unknown";

        /// <summary>The caveat of an ordering of strings, which the service orders by code point.</summary>
        const string StringOrder = "over strings, only where none holds a character beyond the basic plane: the service orders by code point (Service.StringOrderIsCodePoint), Calcite by UTF-16 unit (Calcite.TextOrderIsByCodeUnit); on the emulator, also only where none holds U+0000, which it orders above U+0001 to U+FDCF (Service.StringOrderIsCodePoint)";

        /// <summary>The caveat of a trim, which the service makes of more than U+0020.</summary>
        const string Trims = "only where the character trimmed is U+0020 and the string's ends hold no other white space: the service removes every character Service.TrimRemovesWhiteSpace lists, Calcite U+0020 alone (Calcite.TrimRemovesSpacesAlone)";

        /// <summary>The caveat the emulator adds to a count or a cut of a string, which it makes over the string as it stores it.</summary>
        const string CountsStored = "on the emulator, only over a string with no character beyond the basic plane, U+0000 or U+FDD0: it counts the code points of what it stores, U+0000 and U+FDD0 two each, where Calcite counts UTF-16 units (Service.EmulatorCountsTheStringItStores, Calcite.StringCountsAreInUnits)";

        /// <summary>The caveat of a window of a string, which the service cuts as Calcite does but for a split surrogate pair.</summary>
        const string SplitPair = "only where the window splits no surrogate pair: the service returns the half as U+FFFD, where Calcite returns a lone surrogate (Service.SubstringCountsUnits); " + CountsStored;

        /// <summary>The caveat of a spatial function over a polygon, whose ring the service and the package read as bounding different regions.</summary>
        static string Ring(string function) =>
            $"only where each polygon is one ring with the smaller region on its left: the service reads the region on a ring's left, a clockwise ring's the inverse of what it bounds (query/{function.ToLowerInvariant().Replace('_', '-')}, 2026-01-23), and the package the smaller region";

        /// <summary>The caveat of a function the service takes over two operands or more, where Calcite's takes one too.</summary>
        static string TwoOrMore(string function) =>
            $"with two operands or more: the service's {function} takes two or more (query/{function.ToLowerInvariant().Replace('_', '-')}, 2025-11-21), where Calcite's also takes one";

        /// <summary>The caveat of a date part the statement names, which the service reads at its own units alone.</summary>
        const string DatePartUnits = "only at a year, a month, a day, an hour, a minute or a second: the service's DATETIMEPART reads no quarter, week, day of the year or day of the week and is undefined at a unit it does not name (query/datetimepart, 2025-11-21), and at a millisecond, a microsecond or a nanosecond Calcite counts the seconds of the minute too, 12130 milliseconds at 12.130 seconds, where the page shows the service's part only at a zero second";

        /// <summary>The caveat of a case mapping, which the service makes simply.</summary>
        const string CaseMapping = "only over a string whose cased letters are ASCII: beyond it the service leaves letters Java's full mapping changes, U+017F and U+212A among them though their simple mapping is their full one (Service.CaseMappingIsSimple), where Calcite maps by Java's full mapping (Calcite.CaseMappingIsJavasFullMapping)";

        /// <summary>
        /// Every form the review of the registry's rows and the published pages finds holding over part of what its
        /// operator takes, applied to the rows of a key's own rules, from which a key that takes them by meaning takes them
        /// too: the width of the service's bitwise operators, a zero divisor, a result no number JSON holds, white space,
        /// a null operand, how many operands a function takes, the conversion a write of the operand itself leaves out, the
        /// emulator's reading of a string as it stores it, and the rest the rows record of a function the crossing names.
        /// </summary>
        internal static readonly Part[] Parts =
        [
            new("&", null, Bitwise32),
            new("|", null, Bitwise32),
            new("^", null, Bitwise32),
            new("<<", null, Shift32),
            new(">>", null, Shift32),
            new(">>>", null, "only where the value is not negative and lies within 32-bit signed integers and the count from 0 to 31: the service's fills with zeros as JavaScript does (query/operators, 2025-11-21), where Calcite's RIGHTSHIFT keeps the sign, shifts a BIGINT in 64 bits and shifts the other way by a negative count"),
            new("INTADD", null, Integers("INTADD")),
            new("INTSUB", null, Integers("INTSUB")),
            new("INTMUL", null, Integers("INTMUL")),
            new("INTDIV", null, Integers("INTDIV", ", the divisor not zero", " and over a zero divisor") + ", where Calcite raises at a zero divisor"),
            new("INTMOD", null, Integers("INTMOD", ", the divisor not zero", " and over a zero divisor") + ", where Calcite raises at a zero divisor"),
            new("INTBITAND", null, Integers("INTBITAND")),
            new("INTBITOR", null, Integers("INTBITOR")),
            new("INTBITXOR", null, Integers("INTBITXOR")),
            new("INTBITNOT", null, Integers("INTBITNOT")),
            new("INTBITLEFTSHIFT", null, Integers("INTBITLEFTSHIFT", " and a count not negative, and over an INTEGER a count below 32 and a result within its type") + ", where Calcite shifts an INTEGER in 32 bits and shifts the other way by a negative count"),
            new("INTBITRIGHTSHIFT", null, Integers("INTBITRIGHTSHIFT", " and a count not negative, and over an INTEGER a count below 32") + ", where Calcite shifts an INTEGER in 32 bits and shifts the other way by a negative count"),
            new("%", ["MOD", "%"], "only where the divisor is not zero and each operand is a double or an integer within 2^53: Calcite raises at a zero divisor and computes a DECIMAL and an integer past 2^53 exactly, where the service computes in doubles (Service.IntegerArithmeticIsExactWithinLong)"),
            new("+", ["@SqlStdOperatorTable.PLUS", "@SqlStdOperatorTable.CHECKED_PLUS"], InDoubles),
            new("-", ["@SqlStdOperatorTable.MINUS", "@SqlStdOperatorTable.CHECKED_MINUS"], InDoubles),
            new("*", ["@SqlStdOperatorTable.MULTIPLY", "@SqlStdOperatorTable.CHECKED_MULTIPLY"], InDoubles),
            new("/", ["@SqlStdOperatorTable.DIVIDE"], "only where the divisor is not zero and the result finite: the service fails a statement that projects any number / 0 or an infinite result (Service.IntegerArithmeticIsExactWithinLong); over decimals, only where a double holds each operand and the quotient exactly: Calcite divides a DECIMAL in decimal"),
            new("ASIN", null, Domain("from -1 to 1")),
            new("ACOS", null, Domain("from -1 to 1")),
            new("SQRT", null, Domain("over a number not negative")),
            new("LOG", ["@SqlStdOperatorTable.LN", "@SqlLibraryOperators.LOG", "@SqlLibraryOperators.LOG_POSTGRES"], Positive + ", where Calcite raises"),
            new("LOG10", null, Positive + ", where Calcite raises"),
            new("LOG", ["@SqlLibraryOperators.LOG_MYSQL"], Positive + ", where Calcite answers null over a non-positive operand and raises at a non-positive base"),
            new("EXP", null, Finite),
            new("POWER", null, Finite),
            new("COT", null, Finite),
            new("DEGREES", null, Finite),
            new("ABS", null, "over integers, only where the operand is not its type's least value, whose ABS is itself in Calcite, as Java's is"),
            new("TRUNC", null, "with one operand only: the service's TRUNC takes one (query/trunc, 2026-01-23), where Calcite's also truncates to a count of digits"),
            new("TRIM", null, Trims),
            new("LTRIM", null, Trims),
            new("RTRIM", null, Trims),
            new("CONCAT", ["@SqlLibraryOperators.CONCAT_FUNCTION", "@SqlLibraryOperators.CONCAT_FUNCTION_WITH_NULL"], TwoOrMore("CONCAT")),
            new("CONCAT", ["@SqlLibraryOperators.CONCAT_FUNCTION_WITH_NULL"], "only where no operand is null: Calcite reads a null as the empty string, where the service's CONCAT is undefined over one (Service.StringFunctionAnswersByBand)"),
            new("CONCAT", ["@SqlLibraryOperators.CONCAT2"], "only where no operand is null: Calcite reads one null as the empty string and two as null, where the service's CONCAT is undefined over one (Service.StringFunctionAnswersByBand)"),
            new("CONCAT", null, "on the emulator, only where no operand holds U+0000 or U+FDD0: it fails the statement where a literal or a parameter holding U+0000 meets a path (Service.EmulatorFailsANulMadeFromAPath), and a stored operand holding either is read as parting (Service.StringFunctionAnswersByBand)"),
            new("LENGTH", null, "only over a string with no character beyond the basic plane: the service counts code points (Service.LengthCountsCodePoints), Calcite UTF-16 units (Calcite.StringCountsAreInUnits); " + CountsStored),
            new("INDEX_OF", null, CountsStored),
            new("SUBSTRING", null, "only where the start is at least 1 and the length not negative: the service answers the empty string at a start before the string (Service.SubstringOfANegativeStartIsEmpty), where Calcite clips the window (Calcite.SubstringClipsAWindowBeforeTheString), and at a negative length, where Calcite raises (Service.StringFunctionAnswersByBand)"),
            new("SUBSTRING", null, SplitPair),
            new("LEFT", null, SplitPair),
            new("RIGHT", null, SplitPair),
            new("UPPER", ["@SqlStdOperatorTable.UPPER"], CaseMapping),
            new("LOWER", ["@SqlStdOperatorTable.LOWER"], CaseMapping),
            new("REPLACE", null, "only where the search is not empty and neither the string nor the search holds U+0000: the service's is undefined for an empty search (Service.ReplaceOfAnEmptySearchIsUndefined), where Calcite's is the string (Calcite.ReplaceOfAnEmptySearchIsTheSubject), and reads the string and the search only up to a U+0000 (Service.NulEndsWhatReplaceAndContainsRead); on the emulator, also only where neither the string nor the replacement holds U+0000 or U+FDD0: it replaces within what it stores, U+0000 and U+FDD0 two code points each (Service.StringFunctionAnswersByBand), and fails the statement where a replacement holding U+0000 is found (Service.EmulatorFailsANulMadeFromAPath)"),
            new("REPLICATE", null, "only where the count is not negative and the result holds at most 10,000 code points: the service's is undefined past either (Service.ReplicateStopsAtTenThousandCodePoints), where Calcite's REPEAT is the empty string at a negative count and unbounded (Calcite.RepeatOfANegativeCountIsEmpty); on the emulator, also only over a string with no U+0000 or U+FDD0, over which it is read as parting (Service.StringFunctionAnswersByBand)"),
            new("REVERSE", null, "only where no WHERE compares it with a value holding a character beyond the basic plane: Azure keeps nothing there (Service.ReverseComparedWithASupplementaryValueKeepsNothing); on the emulator, only over a string with no U+0000 or U+FDD0: it reverses what it stores, U+0000 and U+FDD0 two code points each (Service.EmulatorCountsTheStringItStores)"),
            new("LIKE", ["@SqlStdOperatorTable.LIKE"], "only where no _ meets a line terminator, and a pattern of one run of text between two % meets no U+0000: the service's _ matches a line terminator, Calcite's none (Service.LikeOneOverEachClass), and it reads such a pattern as a CONTAINS (Service.NulEndsWhatReplaceAndContainsRead); on the emulator, also only over a string with no U+0000 or U+FDD0: it matches what it stores, each two code points, the second 0 or 1 (Service.LikeOneOverEachClass)"),
            new("CONTAINS", ["CONTAINS_SUBSTR"], "only over strings whose cased letters are ASCII: the service maps case by a simple mapping, which agrees with Calcite's over ASCII (Service.CaseMappingIsSimple)"),
            new("CONTAINS", null, "only over a string with no U+0000: the service's CONTAINS reads a string only up to its first U+0000 (Service.NulEndsWhatReplaceAndContainsRead); on the emulator, also only where the string holds no U+FDD0 or the needle does not begin with 1: it matches what it stores, U+FDD0 as U+FDD0 followed by 1 (Service.EmulatorComparesTheSpellingItIsSent)"),
            new("ENDSWITH", null, "on the emulator, only where the string holds neither U+0000 nor U+FDD0 or the suffix begins with neither 0 nor 1: it matches what it stores, U+0000 as U+FDD0 followed by 0 and U+FDD0 as U+FDD0 followed by 1 (Service.EmulatorComparesTheSpellingItIsSent)"),
            new("=", ["@SqlStdOperatorTable.EQUALS", "@SqlStdOperatorTable.SEARCH"], "only where neither operand is null: the service's = is true of two nulls and false of a null and anything else (Service.EqualityAcrossTypesIsFalse), where Calcite's is unknown"),
            new("!=", null, "only where neither operand is null: the service's != is true over a null (Service.InequalityOverNullIsTrue), where Calcite's is unknown"),
            new("<", ["@SqlStdOperatorTable.LESS_THAN"], OrderOverNull + "; " + StringOrder),
            new("<=", ["@SqlStdOperatorTable.LESS_THAN_OR_EQUAL"], OrderOverNull + "; " + StringOrder),
            new(">", ["@SqlStdOperatorTable.GREATER_THAN"], OrderOverNull + "; " + StringOrder),
            new(">=", ["@SqlStdOperatorTable.GREATER_THAN_OR_EQUAL"], OrderOverNull + "; " + StringOrder),
            new("BETWEEN", null, StringOrder),
            new("IN", ["@SqlStdOperatorTable.IN"], "only where neither the value nor a member is null: the service's IN is true of null IN (null) and false where no member equals the value (Service.InIsMembership), where Calcite's is unknown over a null"),
            new("MIN", ["@SqlStdOperatorTable.MIN"], StringOrder),
            new("MAX", ["@SqlStdOperatorTable.MAX"], StringOrder),
            new("SUM", ["@SqlStdOperatorTable.SUM", "@SqlStdOperatorTable.SUM0"], "over integers, only where the exact sum lies within their type: Calcite wraps on overflow (Calcite.IntegerArithmeticWraps); over doubles, only where the result is finite, where Calcite's is an infinity; over decimals, only where a double holds each operand and the result exactly: Calcite's are exact (Calcite.DecimalArithmeticIsExact)"),
            new("AVG", ["@SqlStdOperatorTable.AVG"], "only over a type that is no integer: Calcite's average of integers truncates to their type"),
            new("ARRAY_SLICE", null, "only where the start is not negative and the window lies within the array: Calcite's answers an empty array for a window past the end and raises at a negative start, where the service clips the window and counts a negative start from the end (query/array-slice, 2025-11-21)"),
            new("ARRAY_CONTAINS", ["ARRAY_CONTAINS"], "only where the value is not null: Spark's answers null there"),
            new("ARRAY_CONTAINS", ["MEMBER OF"], "only where $1 is an array: Calcite raises over a null one"),
            new("ARRAY_CONCAT", null, TwoOrMore("ARRAY_CONCAT")),
            new("ST_WITHIN", null, Ring("ST_WITHIN")),
            new("ST_INTERSECTS", null, Ring("ST_INTERSECTS")),
            new("ST_DISTANCE", null, Ring("ST_DISTANCE")),
            new("ST_ISVALID", null, "only over a shape both judge alike: the service's validity is ST_DISTANCE's definedness (Service.ValidityIsDefinedness), the package's its own, and they part over what is no object, where the service answers false and the package null, over a line between antipodal points, which the service finds invalid, and over a ring not closed, on which the package's reader raises"),
            new("", ["CAST", "SAFE_CAST", "TRY_CAST"], "only where the cast converts nothing, its operand already of the target type: Calcite parses or renders otherwise (Calcite.CastOfTheAccessorParsesTheRendering, Calcite.CastToBooleanParses, Calcite.CastOfARawValueToText)"),
            new("", ["CLR_ST_GEOG_GEOMFROMGEOJSON"], "only where $0 is JSON_QUERY of a stored GeoJSON object: over a string Calcite parses a shape where the service reads none (Service.DistanceOverANonShapeIsUndefined), and over a scalar Calcite answers null (Calcite.GeographyOverAScalarIsNull)"),
            new("", ["CLR_ST_GEOG_ASGEOJSON"], "only where its value is read as an object, not as text: the package's text holds a crs member and its own spelling of each number, where the service answers the object stored"),
        ];

        /// <summary>
        /// A row with the caveat of each part of its operator and forms appended to its reason, each named by its forms where
        /// the row names others too; a row that names no function takes the parts of its operator that name none, and a
        /// composition, which has no operator, the parts that name none.
        /// </summary>
        static Row Caveated(Row row, SqlOperator? op)
        {
            var reasons = row.Reason.Length > 0 ? new List<string> { row.Reason } : [];
            bool Reaches(Part part) => part.Function.Length > 0 ? row.Functions.Contains(part.Function, StringComparer.Ordinal) : row.Functions.Count == 0;
            foreach (var group in Parts.Where(p => Reaches(p) && (p.Operators is null || op is { } named && p.Operators.Any(name => IsNamed(named, name)))).GroupBy(p => p.Caveat))
            {
                var functions = group.Select(p => p.Function).Distinct().ToList();
                reasons.Add(functions.Count < row.Functions.Count ? string.Join(" and ", functions) + " " + group.Key : group.Key);
            }

            return row with { Reason = string.Join("; ", reasons) };
        }

        /// <summary>Whether a transcription's or a part's name names an operator: by a name it carries, as <c>@Class.FIELD</c>, or by its key.</summary>
        static bool IsNamed(SqlOperator op, string name) =>
            name.StartsWith('@') ? CosmosOperatorKey.DeclaringFieldOf(op) == name[1..] : name.Contains(CosmosOperatorKey.FieldSeparator) ? CosmosOperatorKey.Of(op) == name : op.getName() == name;

        /// <summary>
        /// The operators whose name is a published form of another meaning, or that share a method with one whose name is, by
        /// the field that declares each or, where no field does, by its key, and what differs: the review gives them no
        /// rename to it and adopts them no meaning, and gives the form they compute where the service has one, or none.
        /// </summary>
        internal static readonly (string Operator, string Differs)[] OtherMeanings =
        [
            ("SqlStdOperatorTable.CONTAINS", "Calcite's compares two periods, and is converted to comparisons before Rex; the service's tests a substring"),
            ("SqlStdOperatorTable.PATTERN_ALTER", "Calcite's alternates two row patterns of MATCH_RECOGNIZE and is no scalar call; the service's | is a bitwise OR"),
            ("SqlStdOperatorTable.ARRAY_VALUE_CONSTRUCTOR", "the service's ARRAY is the subquery keyword; this constructs an array of its operands"),
            ("SqlLibraryOperators.ARRAY", "the service's ARRAY is the subquery keyword; Spark's constructs an array of its operands"),
            ("SqlLibraryOperators.EXISTS", "the service's EXISTS is the subquery keyword; Spark's applies a function to an array's elements"),
            ("SqlLibraryOperators.ARRAY_REVERSE", "the service's REVERSE takes a string and Calcite's ARRAY_REVERSE an array"),
            ("SqlStdOperatorTable.SUBSTRING", "Calcite counts a string's characters from 1, the service from 0"),
            ("SqlStdOperatorTable.MINUS_DATE", "the service's - takes numbers, and a datetime is stored as a string"),
            ("SqlInternalOperators.MINUS_DATE2", "the service's - takes numbers, and a datetime is stored as a string"),
            ("SqlStdOperatorTable.DATETIME_PLUS", "the service's + takes numbers, and a datetime is stored as a string"),
            ("SqlStdOperatorTable.CHECKED_DIVIDE", "Calcite's divides integers alone and truncates, where the service's / divides in doubles"),
            .. new[] { "ST_AREA", "ST_DISTANCE", "ST_INTERSECTS", "ST_ISVALID", "ST_WITHIN" }.Select(key =>
                (key, "Calcite's is planar and the service's geodesic, a different geometry under one name, so it has no Cosmos form")),
        ];

        /// <summary>What the review finds an operator's name's published function differs in, or <c>null</c> where it computes that function.</summary>
        internal static string? OtherMeaningOf(SqlOperator op) =>
            OtherMeanings.Where(m => m.Operator == CosmosOperatorKey.DeclaringFieldOf(op) || CosmosOperatorKey.DeclaringFieldOf(op) is null && m.Operator == CosmosOperatorKey.Of(op)).Select(m => m.Differs).FirstOrDefault();

        /// <summary>What a key's write today gets wrong, where it is one of <see cref="TodaysDefects"/>, or <c>null</c>.</summary>
        internal static string? DefectOf(SqlOperator op) =>
            TodaysDefects.Where(d => d.Field == CosmosOperatorKey.DeclaringFieldOf(op)).Select(d => d.Defect).FirstOrDefault();

        /// <summary>What a candidate a key takes by meaning says: the form is another key's, not yet read over this key's operands.</summary>
        internal const string Unreviewed = "adopted by meaning, unreviewed over this operator's own operands";

        /// <summary>
        /// The keys whose spelling today is wrong, by field, and what it gets wrong: what they write today is frozen in
        /// their <c>today</c> column and is no candidate.
        /// </summary>
        static readonly (string Field, string Defect)[] TodaysDefects =
        [
            ("SqlStdOperatorTable.NOT_LIKE", "the prefix test drops the negation"),
            ("SqlLibraryOperators.ILIKE", "the prefix test compares an ASCII letter's case, which ILIKE ignores"),
            ("SqlLibraryOperators.NOT_ILIKE", "the prefix test drops the negation and compares an ASCII letter's case"),
            ("SqlStdOperatorTable.MINUS_DATE", "the service's - over two datetimes, stored as strings, answers undefined, not an interval"),
            ("GeographyOperatorTable.ClrStGeogGeometryType", "the property is GeoJSON's spelling, Point, where the package names POINT"),
            ("SqlLibraryOperators.OFFSET", "the path reads one element off, and reads undefined where Calcite raises"),
            ("SqlLibraryOperators.SAFE_OFFSET", "the path reads one element off, and reads undefined where Calcite raises"),
            ("SqlLibraryOperators.ORDINAL", "the path reads undefined where Calcite raises, past either end and over a value not an array"),
            ("SqlLibraryOperators.SAFE_ORDINAL", "the path reads undefined where Calcite raises, over a value not an array"),
            ("SqlLibraryOperators.ARRAY_INTERSECT", "the service's SETINTERSECT keeps the shorter array's order, where Calcite keeps the first array's"),
        ];

        /// <summary>
        /// <c>UNNEST</c>'s rows, one a form <c>CosmosUnnestRule</c> reads, set by hand: a traversal is a relational operator
        /// the translator is never asked to write, so no rule of the generator reads it.
        /// </summary>
        static readonly Row[] TraversalRows =
        [
            new("UNNEST", Shape, ["JOIN ... IN", "FROM ... IN"], "inner: JOIN x IN $0", "", "writes (traversal): JOIN x IN $0, an inner traversal without ordinality, by CosmosUnnestRule", "", "PR 6", "Rel/Convert/CosmosUnnestRule.cs:138"),
            new("UNNEST", Shape, ["JOIN ... IN (subquery)"], "left: JOIN x IN (a subquery that keeps a document whose array is empty)", "", "refuses (traversal): a left traversal, by CosmosUnnestRule", "", "PR 7", Review),
            new("UNNEST", None, [], "with ordinality", "Cosmos has no way to surface an element's position", "refuses (traversal): a traversal with ordinality, by CosmosUnnestRule", "", "", "Rel/Convert/CosmosUnnestRule.cs:92"),
        ];

        /// <summary>The rows that name a shape of several operators rather than one key.</summary>
        static readonly (string Functions, string Template, string Closer, string Source)[] CompositionRows =
        [
            ("STRINGEQUALS", "=(LOWER($0), LOWER($1)) -> STRINGEQUALS($0, $1, true)", "PR 7", Enumeration),
            ("ARRAY_CONTAINS_ALL", "AND(ARRAY_CONTAINS($0, $1), ARRAY_CONTAINS($0, $2)) -> ARRAY_CONTAINS_ALL($0, $1, $2)", "PR 7", Enumeration),
            ("NUMBERBIN", "*(FLOOR(/($0, $1)), $1) -> NUMBERBIN($0, $1)", "PR 7", Enumeration),
            ("CHOOSE", "CASE(=($0, 1), $1, =($0, 2), $2, NULL) -> CHOOSE($0, $1, $2)", "PR 7", Enumeration),
            ("SQUARE", "POWER($0, 2) -> SQUARE($0)", "PR 7", Enumeration),
            ("CONTAINS", ">(POSITION($1 IN $0), 0) -> CONTAINS($0, $1)", "PR 7", Review),
            ("GETCURRENTTIMESTAMP, GETCURRENTTIMESTAMPSTATIC", "UNIX_MILLIS(CURRENT_TIMESTAMP) -> GETCURRENTTIMESTAMP()", "PR 8", Review),
            ("GETCURRENTTICKS, GETCURRENTTICKSSTATIC", "*(UNIX_MICROS(CURRENT_TIMESTAMP), 10) -> GETCURRENTTICKS()", "PR 8", Enumeration),
            ("DATETIMETOTICKS", "*(UNIX_MICROS($0), 10) -> DATETIMETOTICKS($0)", "PR 8", Enumeration),
            ("TICKSTODATETIME", "TIMESTAMP_MICROS(/($0, 10)) -> TICKSTODATETIME($0)", "PR 8", Enumeration),
            ("DATETIMEADD", "DATETIME_PLUS($0, *($1, INTERVAL unit)) -> DATETIMEADD(unit, $1, $0)", "PR 8", Review),
        ];

        /// <summary>The names the first enumeration found no Cosmos form for, and what their "none" rows give as their source.</summary>
        static readonly Dictionary<string, string> NoFormNames = new[]
        {
            (Enumeration, new[] { "ARRAY_AGG", "COLLECT", "LISTAGG", "STRING_AGG" }),
            (Enumeration, new[]
            {
                "LPAD", "RPAD", "INITCAP", "ASCII", "CHR", "TRANSLATE3", "SOUNDEX", "DIFFERENCE", "LEVENSHTEIN", "STRCMP", "FIND_IN_SET",
                "SPLIT_PART", "PARSE_URL", "URL_ENCODE", "URL_DECODE", "FORMAT_NUMBER", "TO_CHAR", "MD5", "SHA1", "SHA256", "SHA512", "CRC32",
                "COMPRESS", "BASE64", "TO_BASE64", "FROM_BASE64", "TO_BASE32", "FROM_BASE32", "HEX", "TO_HEX", "FROM_HEX", "CODE_POINTS_TO_STRING",
                "TO_CODE_POINTS", "CBRT", "FACTORIAL", "HYPOT", "LOG1P", "BIT_COUNT", "BIT_GET", "GETBIT", "SINH", "COSH", "TANH", "ASINH",
                "ACOSH", "ATANH", "SEC", "CSC", "COTH", "SECH", "CSCH", "SIND", "COSD", "TAND", "ASIND", "ACOSD", "ATAND", "ARRAY_POSITION",
                "ARRAY_REVERSE", "ARRAY_DISTINCT", "ARRAY_EXCEPT", "ARRAY_MAX", "ARRAY_MIN", "ARRAY_APPEND", "ARRAY_PREPEND", "ARRAY_REMOVE",
                "ARRAY_REPEAT", "ARRAY_INSERT", "ARRAY_COMPACT", "ARRAYS_ZIP", "SORT_ARRAY", "JSON_SET", "JSON_INSERT", "JSON_REMOVE", "JSON_REPLACE",
                "JSON_TYPE", "JSON_DEPTH", "JSON_KEYS", "JSON_LENGTH", "JSON_PRETTY", "JSON_STORAGE_SIZE", "CONVERT_TIMEZONE", "LAST_DAY", "AGE",
                "ADD_MONTHS", "DAYNAME", "MONTHNAME",
            }),
            (SafeArithmetic, new[] { "SAFE_ADD", "SAFE_SUBTRACT", "SAFE_MULTIPLY", "SAFE_DIVIDE", "SAFE_NEGATE" }),
        }.SelectMany(p => p.Item2.Select(name => (Name: name, Source: p.Item1))).ToDictionary(p => p.Name, p => p.Source, StringComparer.Ordinal);

        /// <summary>
        /// The families the first enumeration found no Cosmos form for, by their names' prefix: the whole <c>MAP_*</c>
        /// family and the planar <c>ST_*</c> surface, which Calcite's own geography is not.
        /// </summary>
        static readonly (string Prefix, string Source)[] NoFormFamilies = [("MAP_", MapFamily), ("ST_", PlanarSurface)];

        /// <summary>The source of the "none" of an operator the first enumeration found no Cosmos form for, by its name or its family; none for any other.</summary>
        static string? NoFormSource(SqlOperator op) =>
            NoFormNames.TryGetValue(op.getName(), out var source)
                ? source
                : IsCalcitesGeography(op) ? null : NoFormFamilies.Where(f => op.getName().StartsWith(f.Prefix, StringComparison.Ordinal)).Select(f => f.Source).FirstOrDefault();

        /// <summary>
        /// Whether an operator is one of Calcite's own geography functions, which its spatial library declares beside the
        /// planar ones under their names, each a method of <c>GeographyValue</c>.
        /// </summary>
        internal static bool IsCalcitesGeography(SqlOperator op) =>
            op is org.apache.calcite.sql.validate.SqlUserDefinedFunction wrapping && wrapping.getFunction() is org.apache.calcite.schema.impl.ReflectiveFunctionBase function
            && function.method.getDeclaringClass().getName() == "org.apache.calcite.runtime.GeographyValue";

        /// <summary>
        /// Writes the crossing to the file <c>COSMOS_OPERATOR_CROSSING</c> names, or <c>TestResults/coverage/operator-crossing.tsv</c>,
        /// and beside it what the generation found that a reviewer reads: the transcribed names no operator carries, and the
        /// published rows no crossing row names.
        /// </summary>
        [Fact(Explicit = true)]
        public void WriteOperatorCrossing()
        {
            var path = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_OPERATOR_CROSSING") ?? Path.Combine("TestResults", "coverage", "operator-crossing.tsv"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var report = new List<string>();
            var rows = Generate(report);

            var text = new StringBuilder();
            text.Append("key\tcandidate\tfunctions\ttemplate\treason\ttoday\tdelivered\tcloser\tsource\n");
            foreach (var row in rows)
                text.Append(Line(row)).Append('\n');

            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            File.WriteAllLines(Path.ChangeExtension(path, ".report.txt"), report, new UTF8Encoding(false));
        }

        /// <summary>
        /// A regeneration at the running build writes the crossing as committed. Its frozen column keeps what the older
        /// translator answered for each key the crossing holds, which the translator of a later commit does not answer for
        /// every key: it refuses BigQuery's item operators, <c>ARRAY_SLICE</c>, <c>ARRAY_INTERSECT</c>, Spark's <c>REVERSE</c>,
        /// PostgreSQL's <c>POWER</c>, and <c>ILIKE</c>, <c>NOT ILIKE</c> and <c>NOT LIKE</c>, it writes a geography's validity, its type
        /// and a distance test otherwise, and the aggregate rule sends no boolean aggregate as <c>MIN</c> or <c>MAX</c>,
        /// whose writes the column records.
        /// </summary>
        [Fact]
        public void ARegenerationWritesTheCommittedCrossing()
        {
            Generate([]).Select(Line).Should().Equal(CosmosFunctionCrossing.Rows.Select(Line));
        }

        /// <summary>A row as a line of the file, its cells in the header's order.</summary>
        static string Line(Row row) =>
            string.Join('\t', row.Key, row.Candidate, string.Join(", ", row.Functions), row.Template, row.Reason, row.Today, row.Delivered, row.Closer, row.Source);

        /// <summary>
        /// Generates the crossing's rows, in the universe's order and the compositions after them, and says in the report what a
        /// reviewer reads. A key the committed crossing holds keeps its frozen cell and the candidates the answer in it gave;
        /// only a key it does not hold is asked of the translator.
        /// </summary>
        static List<Row> Generate(List<string> report)
        {
            var probe = new OperatorProbe();
            var universe = CosmosOperatorUniverse.All;
            IEqualityComparer<SqlOperator> byReference = ReferenceEqualityComparer.Instance;
            var published = Published.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
            var keys = universe.ToDictionary(op => op, CosmosOperatorKey.Of, byReference);
            var bodies = universe.Where(OperatorImplementors.HasBody).ToHashSet(byReference);
            var frozen = Rows.Where(row => row.Key.Length > 0).GroupBy(row => row.Key).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            var answers = universe.Where(op => frozen.TryGetValue(keys[op], out var held) == false || held[0].Today.StartsWith(NoSample, StringComparison.Ordinal)).ToDictionary(op => op, op => Today(probe, op), byReference);
            var today = universe.ToDictionary(op => op, op => answers.TryGetValue(op, out var asked) ? asked.Text : frozen[keys[op]][0].Today, byReference);
            var deliveries = OperatorConnection.Deliveries.Value;
            var delivered = universe.ToDictionary(op => op, op => deliveries.TryGetValue(keys[op], out var delivery) ? OperatorCompleteness.Cell(delivery[0].Cell(keys[op])) : "", byReference);
            report.Add($"keys asked of the translator, which the committed crossing does not hold or holds no sample's answer of: {answers.Count}");

            // A key's own candidates, in the order the rules give them, one row a form: where two rules give the same
            // Cosmos functions, the later rule's kind, template and closer stand, a transcription's over a generated row's,
            // and the sources are joined.
            var own = universe.ToDictionary(op => op, _ => new List<Row>(), byReference);
            void Add(SqlOperator op, string candidate, IReadOnlyList<string> functions, string template, string closer, string source, string reason = "")
            {
                var rows = own[op];
                var same = rows.FindIndex(r => r.Functions.SequenceEqual(functions, StringComparer.Ordinal));
                if (same >= 0)
                    rows[same] = rows[same] with { Candidate = candidate, Template = template, Closer = closer, Reason = reason.Length > 0 ? reason : rows[same].Reason, Source = rows[same].Source + "; " + source };
                else
                    rows.Add(new Row(keys[op], candidate, functions, template, reason, today[op], delivered[op], closer, source));
            }

            foreach (var op in universe.Where(op => op != SqlStdOperatorTable.UNNEST))
            {
                if (published.TryGetValue(op.getName(), out var function) && OtherMeaningOf(op) is { } differs)
                    report.Add($"rename by name dropped by the review: {keys[op]} to {function.Name}: {differs}");
                else if (function is not null)
                    Add(op, Rename, [function.Name], "", op is SqlAggFunction ? "PR 12" : "PR 6", ByName);

                if (today[op].StartsWith("writes", StringComparison.Ordinal) && TodaysDefects.FirstOrDefault(d => d.Field == CosmosOperatorKey.DeclaringFieldOf(op)) is { Field: not null } defect)
                {
                    report.Add($"today's spelling taken as no candidate: {keys[op]}, {today[op]}: {defect.Defect}");
                }
                else if (today[op].StartsWith("writes", StringComparison.Ordinal) && frozen.TryGetValue(keys[op], out var held))
                {
                    foreach (var row in held.Where(r => r.Source.Split("; ").Contains(TodaysSpelling)))
                        Add(op, row.Candidate, row.Functions, row.Template, row.Closer, TodaysSpelling);
                }
                else if (today[op].StartsWith("writes", StringComparison.Ordinal))
                {
                    var (candidate, functions, template) = Classify(answers[op], op, published);
                    Add(op, candidate, functions, template, TodayCloser(op), TodaysSpelling);
                }
            }

            foreach (var transcribed in Transcriptions)
                foreach (var name in transcribed.Operators)
                {
                    var matched = universe.Where(op => IsNamed(op, name)).ToList();
                    if (matched.Count == 0)
                        report.Add($"transcribed name no operator carries: {name} ({transcribed.Source})");

                    foreach (var op in matched)
                        Add(op, transcribed.Candidate, transcribed.Functions.Split(", "), transcribed.Template, transcribed.Closer, transcribed.Source, transcribed.Reason);
                }

            // Where each form holds over part of what its operator takes, before any key takes another's by meaning.
            foreach (var op in universe)
                own[op] = [.. own[op].Select(row => Caveated(row, op))];
            foreach (var part in Parts.Where(p => universe.Any(op => own[op].Any(row => row.Reason.Contains(p.Caveat, StringComparison.Ordinal))) == false))
                report.Add($"part no row carries: {part.Function}: {part.Caveat}");

            // By meaning, to a fixed point: a key with a body and no candidate takes those of each key it shares a bound
            // method or a meaning kind with, as they stand at the start of the pass.
            var methods = universe.ToDictionary(op => op, OperatorImplementors.MethodsOf, byReference);
            var adopted = universe.ToDictionary(op => op, _ => new List<Row>(), byReference);
            for (var changed = true; changed;)
            {
                changed = false;
                var standing = universe.ToDictionary(op => op, op => own[op].Count > 0 ? own[op] : adopted[op], byReference);
                foreach (var op in universe.Where(op => bodies.Contains(op) && own[op].Count == 0 && adopted[op].Count == 0 && OtherMeaningOf(op) is null))
                {
                    var kind = OperatorImplementors.MeaningKind(op);
                    foreach (var other in universe)
                    {
                        if (ReferenceEquals(other, op) || standing[other].Count == 0)
                            continue;

                        var shared = kind is not null && OperatorImplementors.MeaningKind(other) == kind
                            ? "kind " + kind
                            : methods[op].Intersect(methods[other]).FirstOrDefault() is { } method ? "method " + method : null;
                        if (shared is null)
                            continue;

                        foreach (var row in standing[other])
                            if (adopted[op].Any(r => r.Functions.SequenceEqual(row.Functions, StringComparer.Ordinal) && r.Template == row.Template) == false)
                                adopted[op].Add(row with
                                {
                                    Key = keys[op],
                                    Candidate = row.Candidate == Rename ? Shape : row.Candidate,
                                    Closer = row.Candidate == Rename && op is not SqlAggFunction ? "PR 7" : row.Closer,
                                    Reason = row.Reason.StartsWith(Unreviewed, StringComparison.Ordinal) ? row.Reason : Unreviewed + (row.Reason.Length > 0 ? "; " + row.Reason : ""),
                                    Today = today[op],
                                    Delivered = delivered[op],
                                    Source = $"meaning: shares {shared} with {keys[other]}",
                                });
                    }

                    changed |= adopted[op].Count > 0;
                }
            }

            var crossing = new List<Row>();
            foreach (var op in universe)
            {
                List<Row> rows = op == SqlStdOperatorTable.UNNEST ? [.. TraversalRows] : own[op].Count > 0 ? own[op] : adopted[op];
                if (rows.Count > 0)
                    crossing.AddRange(rows);
                else if (bodies.Contains(op))
                    crossing.Add(new Row(keys[op], None, [], "", OtherMeaningOf(op) ?? DefectOf(op) ?? NotPublished, today[op], delivered[op], "", NoFormSource(op) ?? "generated"));
            }

            crossing.AddRange(CompositionRows.Select(c => Caveated(new Row("", Composition, c.Functions.Split(", "), c.Template, "", "", "", c.Closer, c.Source), null)));

            var named = crossing.SelectMany(r => r.Functions).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var function in Published.Where(f => named.Contains(f.Name) == false))
                report.Add($"published row no crossing row names: {function.Name} ({function.Kind}, {function.Category}){(function.NoCalciteExpression.Length > 0 ? ": " + function.NoCalciteExpression : "")}");

            report.Add($"keys with a body: {bodies.Count}; keys crossed: {crossing.Where(r => r.Key.Length > 0).Select(r => r.Key).Distinct().Count()}; rows: {crossing.Count}");
            foreach (var group in crossing.GroupBy(r => r.Candidate))
                report.Add($"rows of candidate {group.Key}: {group.Count()}");

            return crossing;
        }

        /// <summary>The pull request that measures a candidate today's spelling gives: an aggregate's PR 12's, a choice's PR 10's, a GeoJSON conversion's, a shape, PR 7's, and the rest PR 6's.</summary>
        static string TodayCloser(SqlOperator op) => op switch
        {
            SqlAggFunction => "PR 12",
            _ when op.getName() is "CLR_ST_GEOG_GEOMFROMGEOJSON" or "CLR_ST_GEOG_ASGEOJSON" => "PR 7",
            _ when op.getKind().name() is nameof(SqlKind.__Enum.CASE) or nameof(SqlKind.__Enum.COALESCE) => "PR 10",
            _ => "PR 6",
        };

        /// <summary>
        /// What the older translator answered for an operator, frozen as <see cref="Row.Today"/>; for a write, the call it
        /// wrote, the text, the values it bound, the operand the text is where it is one, and each operand as it writes
        /// it alone, a boolean also as a filter, its values in place.
        /// </summary>
        internal sealed record Answer(string Text, RexCall? Call = null, string Written = "", IReadOnlyList<object?>? Values = null, int Itself = -1, IReadOnlyList<string[]>? Operands = null);

        /// <summary>
        /// What the older translator answers for an operator, frozen: the first of the probe's calls of it the translator
        /// writes, at the first position it writes it, with the text; else the first refusal's message, or why no call
        /// builds. A write is compared with each operand written alone at the same position, so that a write of an operand
        /// itself is known as one, and each operand is kept as it writes alone there and as a value, so that a rename is
        /// known by the operands it keeps.
        /// </summary>
        internal static Answer Today(OperatorProbe probe, SqlOperator op)
        {
            if (op == SqlStdOperatorTable.UNNEST)
                return new("set by hand: a traversal, which the translator is never asked to write");
            if (op is SqlAggFunction aggregate)
                return new(AggregateToday(probe, aggregate));

            var samples = probe.Calls(op);
            if (samples.Count == 0)
                return new(NoSample + probe.Unbuilt(op));

            string? refusal = null;
            foreach (var sample in samples.Cast<RexCall>())
                foreach (var (position, ask) in Positions(probe, sample))
                {
                    var (text, values, error) = Ask(probe, ask(sample));
                    if (text is null)
                    {
                        refusal ??= error;
                        continue;
                    }

                    bool Is(RexNode operand) => Ask(probe, ask(operand)) is (string own, var bound, _) && own == text && Same(bound, values);
                    string Unwrapped(string written) => position == UnderIsNotNull && Regex.Match(written, @"^\(IS_DEFINED\((.*)\) AND NOT IS_NULL\(\1\)\)$") is { Success: true } scaffold ? scaffold.Groups[1].Value : written;
                    string[] Alone(RexNode operand) =>
                    [
                        .. new[]
                        {
                            Ask(probe, ask(operand)) is (string here, var bound, _) ? Inlined(Unwrapped(here), bound) : null,
                            Ask(probe, translator => translator.TranslateValue(operand)) is (string value, var valueBound, _) ? Inlined(value, valueBound) : null,
                            operand.getType().getSqlTypeName() == SqlTypeName.BOOLEAN && Ask(probe, translator => translator.TranslateConjunct(operand)) is (string filter, var filterBound, _) ? Inlined(filter, filterBound) : null,
                        }.OfType<string>().Distinct(),
                    ];

                    var operands = Enumerable.Range(0, sample.getOperands().size()).Select(i => (RexNode)sample.getOperands().get(i)).ToList();
                    var itself = operands.FindIndex(Is);
                    return new($"writes ({position}): {Clean(text)}", sample, Unwrapped(text), values, itself, [.. operands.Select(Alone)]);
                }

            return new("refuses: " + Clean(refusal ?? "no position"));
        }

        /// <summary>
        /// The positions a call is asked at, each a question of a node: inside a full-text keyword where it constructs a
        /// term, a filter where it answers a boolean, then a value, a projection and a rank, and a filter beneath
        /// <c>IS NOT NULL</c> where it answers none.
        /// </summary>
        static IEnumerable<(string Position, Func<RexNode, Func<CosmosRexTranslator, string>> Ask)> Positions(OperatorProbe probe, RexCall sample)
        {
            if (Apache.Calcite.FullText.Sql.FullTextOperatorTable.IsTerm(sample.getOperator()))
                yield return (InAKeyword, node => translator => InKeyword(translator.TranslateConjunct(probe.Rex.makeCall(Apache.Calcite.FullText.Sql.FullTextOperatorTable.ClrFtContains, probe.Ref(0), node))));

            if (sample.getType().getSqlTypeName() == SqlTypeName.BOOLEAN)
                yield return ("filter", node => translator => translator.TranslateConjunct(node));

            yield return ("value", node => translator => translator.TranslateValue(node));
            yield return ("projection", node => translator => translator.TranslateProjection(node, out _));
            yield return ("rank", node => translator => translator.TranslateRank(node));

            if (sample.getType().getSqlTypeName() != SqlTypeName.BOOLEAN)
                yield return (UnderIsNotNull, node => translator => translator.TranslateConjunct(probe.Rex.makeCall(SqlStdOperatorTable.IS_NOT_NULL, node)));
        }

        /// <summary>The position of a call that answers no boolean asked as a filter, the operand of <c>IS NOT NULL</c>.</summary>
        const string UnderIsNotNull = "filter, under IS NOT NULL";

        /// <summary>The position of a term constructor, the term of <c>CLR_FT_CONTAINS</c> over the row's first text.</summary>
        const string InAKeyword = "a full-text keyword's term";

        /// <summary>What the keyword a term was asked in writes for the term: the operand <c>FULLTEXTCONTAINS(c.t0, …)</c> holds, or the whole where it holds no such call.</summary>
        static string InKeyword(string text) =>
            text.StartsWith("FULLTEXTCONTAINS(c.t0, ", StringComparison.Ordinal) && text.EndsWith(')') ? text["FULLTEXTCONTAINS(c.t0, ".Length..^1] : text;

        /// <summary>The names the translator writes <c>IS NOT NULL</c> in, which a call asked beneath it does not give.</summary>
        static readonly string[] IsNotNullNames = ["IS_DEFINED", "IS_NULL", "NOT", "AND"];

        /// <summary>Asks a translator of its own over the probe's row and Rex builder, its parameters a list of its own, and answers the text and the values it bound.</summary>
        internal static (string? Text, IReadOnlyList<object?> Values, string? Error) Ask(OperatorProbe probe, Func<CosmosRexTranslator, string> ask)
        {
            var parameters = new CosmosParameterList();
            var translator = TranslatorRendering.Translator(probe.Rex, OperatorProbe.Paths, parameters, OperatorProbe.Facts, readings: [.. OperatorProbe.Row.Select(f => f.Reading)]);
            try
            {
                var text = ask(translator);
                return (text, [.. parameters.Parameters.Select(p => p.Value)], null);
            }
            catch (CosmosTranslationException e)
            {
                return (null, [], e.Message);
            }
            catch (Exception e)
            {
                return (null, [], "throws " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>Whether two lists of bound values are the same values, as JSON would carry them.</summary>
        static bool Same(IReadOnlyList<object?> one, IReadOnlyList<object?> other) =>
            one.Count == other.Count && one.Zip(other).All(p => Describe(p.First) == Describe(p.Second));

        /// <summary>A written text with each parameter it binds, <c>@p</c> and its ordinal, in place as its value.</summary>
        static string Inlined(string text, IReadOnlyList<object?> values) =>
            Regex.Replace(text, @"@p(\d+)\b", m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) is var i && i < values.Count ? Describe(values[i]) : m.Value);

        /// <summary>A bound value as text: an object's entries by key, a list's items, a scalar invariantly.</summary>
        static string Describe(object? value) => value switch
        {
            null => "null",
            string text => "\"" + text + "\"",
            System.Collections.IDictionary entries => "{" + string.Join(", ", entries.Keys.Cast<object>().Select(k => k.ToString()).Order(StringComparer.Ordinal).Select(k => k + ": " + Describe(entries[k]))) + "}",
            System.Collections.IEnumerable items => "[" + string.Join(", ", items.Cast<object?>().Select(Describe)) + "]",
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        };

        /// <summary>
        /// The candidate a write gives: one of the call's own operands written as it is, the value itself; one parameter,
        /// a value computed in process and bound, constructing an object or an array where it holds one; else the
        /// published names the text holds outside its operands as each writes alone (<see cref="WithoutOperands"/>), a
        /// rename where it is one name applied to the call's own operands, in order, and a shape otherwise, its template
        /// the name over them where it reorders them.
        /// </summary>
        internal static (string Candidate, List<string> Functions, string Template) Classify(Answer answer, SqlOperator op, Dictionary<string, Function> published)
        {
            if (answer.Itself >= 0)
                return (ValueItself, [], "$" + answer.Itself);
            if (answer.Call is { } call && Regex.IsMatch(answer.Written, "^@[A-Za-z0-9_]+$") && answer.Values is [var value])
                return value switch
                {
                    System.Collections.IDictionary entries => (BoundValue, ["{object}"], Constructed(entries, call)),
                    System.Collections.IEnumerable and not string => (BoundValue, ["[array]"], ""),
                    _ => (BoundValue, [], ""),
                };

            var names = NamesIn(answer.Operands is null ? answer.Text : answer.Text[..(answer.Text.IndexOf("): ", StringComparison.Ordinal) + 3)] + WithoutOperands(answer), op, published);
            if (names.Count != 1 || answer.Operands is not { } alone)
                return (names.Count == 1 ? Rename : Shape, names, "");
            if (TopOperands(answer.Written, names[0]) is not ({ } top, { } form) || top.Count != alone.Count)
                return (Shape, names, "");

            var places = top.Select(operand => Enumerable.Range(0, alone.Count).Where(i => alone[i].Contains(Inlined(operand, answer.Values ?? []))).ToList()).ToList();
            if (places.Select((found, at) => found.Contains(at)).All(kept => kept))
                return (Rename, names, "");

            return places.All(found => found.Count == 1) && places.Select(found => found[0]).Distinct().Count() == alone.Count
                ? (Shape, names, form([.. places.Select(found => "$" + found[0])]))
                : (Shape, names, "");
        }

        /// <summary>
        /// A write with each of its call's operands, where it stands in the text as that operand writes alone, as <c>$</c>
        /// and its ordinal, the longest first, so that the names an operand gives are not taken for the write's own: a
        /// choice's condition is no comparison of the choice. An operand stands where its text, its values in place, is
        /// neither part of a longer name nor inside a replaced one.
        /// </summary>
        static string WithoutOperands(Answer answer)
        {
            var written = answer.Written;
            var values = answer.Values ?? [];

            // The write with its values in place, and for each of its characters the span of the write it stands for.
            var inlined = new StringBuilder();
            var spans = new List<(int Start, int End)>();
            var at = 0;
            foreach (System.Text.RegularExpressions.Match parameter in Regex.Matches(written, @"@p(\d+)\b"))
            {
                for (; at < parameter.Index; at++)
                {
                    inlined.Append(written[at]);
                    spans.Add((at, at + 1));
                }

                var ordinal = int.Parse(parameter.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                foreach (var c in ordinal < values.Count ? Describe(values[ordinal]) : parameter.Value)
                {
                    inlined.Append(c);
                    spans.Add((parameter.Index, parameter.Index + parameter.Length));
                }

                at = parameter.Index + parameter.Length;
            }

            for (; at < written.Length; at++)
            {
                inlined.Append(written[at]);
                spans.Add((at, at + 1));
            }

            var text = inlined.ToString();
            var taken = new bool[text.Length];
            var replaced = new List<(int Start, int End, int Operand)>();
            foreach (var (alone, operand) in (answer.Operands ?? []).SelectMany((texts, i) => texts.Select(t => (Text: t, Operand: i))).Where(o => o.Text.Length > 0).OrderByDescending(o => o.Text.Length))
                for (var start = text.IndexOf(alone, StringComparison.Ordinal); start >= 0; start = text.IndexOf(alone, start + 1, StringComparison.Ordinal))
                {
                    var end = start + alone.Length;
                    bool Word(int i) => i >= 0 && i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '@' or '$');
                    if (Word(start - 1) || (start > 0 && text[start - 1] == '.') || Word(end) || Enumerable.Range(start, alone.Length).Any(i => taken[i]))
                        continue;

                    for (var i = start; i < end; i++)
                        taken[i] = true;

                    replaced.Add((spans[start].Start, spans[end - 1].End, operand));
                }

            var result = new StringBuilder();
            at = 0;
            foreach (var (start, end, operand) in replaced.OrderBy(r => r.Start))
            {
                result.Append(written, at, start - at).Append('$').Append(operand.ToString(System.Globalization.CultureInfo.InvariantCulture));
                at = end;
            }

            return result.Append(written, at, written.Length - at).ToString();
        }

        /// <summary>A bound object as a template: each entry under its key, as the operand whose literal it holds, or as its value.</summary>
        static string Constructed(System.Collections.IDictionary entries, RexCall call)
        {
            var operands = Enumerable.Range(0, call.getOperands().size()).Select(i => (Index: i, Node: (RexNode)call.getOperands().get(i))).ToList();
            string Entry(object? value) => operands.FirstOrDefault(o => o.Node is RexLiteral literal && Describe(literal.getValue2()) == Describe(value)) is { Node: not null } operand
                ? "$" + operand.Index
                : Describe(value);

            return "{" + string.Join(", ", entries.Keys.Cast<object>().Select(key => "\"" + key + "\": " + Entry(entries[key]))) + "}";
        }

        /// <summary>
        /// The operands a written text applies its one name to at its top, as written, and the text the name applies to
        /// others in their place: a call's arguments, an infix operator's two, a prefix operator's one; none where the text
        /// is not the name applied at its top.
        /// </summary>
        static (List<string> Operands, Func<string[], string> Form)? TopOperands(string written, string name)
        {
            var text = written.Trim();
            var call = Regex.Match(text, @"^([A-Za-z_][A-Za-z0-9_]*)\((.*)\)$");
            if (call.Success && Balanced(call.Groups[2].Value) && string.Equals(call.Groups[1].Value, name, StringComparison.OrdinalIgnoreCase))
                return (call.Groups[2].Value.Trim().Length == 0 ? [] : Split(call.Groups[2].Value, ','), operands => call.Groups[1].Value + "(" + string.Join(", ", operands) + ")");
            if (text.StartsWith('(') && text.EndsWith(')') && Balanced(text[1..^1]))
            {
                var tokens = Split(text[1..^1], ' ').Where(t => t.Length > 0).ToList();
                if (tokens.Count == 3 && string.Equals(tokens[1], name, StringComparison.OrdinalIgnoreCase))
                    return ([tokens[0], tokens[2]], operands => "(" + operands[0] + " " + tokens[1] + " " + operands[1] + ")");
                if (tokens.Count == 2 && string.Equals(tokens[0], name, StringComparison.OrdinalIgnoreCase))
                    return ([tokens[1]], operands => "(" + tokens[0] + " " + operands[0] + ")");
                if (tokens.Count == 1 && tokens[0].StartsWith(name, StringComparison.Ordinal))
                    return ([tokens[0][name.Length..]], operands => "(" + name + operands[0] + ")");
            }

            return null;
        }

        /// <summary>Whether a text's brackets close in order, outside its string literals.</summary>
        static bool Balanced(string text)
        {
            var depth = 0;
            foreach (var (c, quoted) in Characters(text))
                if (quoted == false && (depth += c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' ? -1 : 0) < 0)
                    return false;

            return depth == 0;
        }

        /// <summary>A text cut at a separator where it stands outside every bracket and string literal.</summary>
        static List<string> Split(string text, char separator)
        {
            var parts = new List<string>();
            var part = new StringBuilder();
            var depth = 0;
            foreach (var (c, quoted) in Characters(text))
            {
                if (quoted == false)
                    depth += c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' ? -1 : 0;

                if (quoted == false && depth == 0 && c == separator)
                {
                    parts.Add(part.ToString().Trim());
                    part.Clear();
                }
                else
                {
                    part.Append(c);
                }
            }

            parts.Add(part.ToString().Trim());
            return parts;
        }

        /// <summary>A text's characters, each with whether it stands inside a string literal, its quotes included.</summary>
        static IEnumerable<(char Character, bool Quoted)> Characters(string text)
        {
            char? quote = null;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quote is { } open)
                {
                    if (c == '\\' && i + 1 < text.Length)
                    {
                        yield return (c, true);
                        yield return (text[++i], true);
                        continue;
                    }

                    if (c == open)
                        quote = null;

                    yield return (c, true);
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                    yield return (c, true);
                }
                else
                {
                    yield return (c, false);
                }
            }
        }

        /// <summary>What <c>CosmosAggregate.CanImplement</c> answers for an aggregate's samples, grouped and not, with the name it writes.</summary>
        static string AggregateToday(OperatorProbe probe, SqlAggFunction aggregate)
        {
            var samples = probe.AggregateSamples(aggregate);
            if (samples.Count == 0)
                return NoSample + "no fields of the probe's row give a call Calcite's checker admits and its inference types";

            var input = probe.InputRowType();
            var readings = OperatorProbe.Row.Select(f => f.Reading).ToList();
            foreach (var call in samples)
                foreach (var grouped in new[] { true, false })
                {
                    bool admitted;
                    try
                    {
                        admitted = CosmosAggregate.CanImplement(call, input, OperatorProbe.Paths, readings, OperatorProbe.Facts, grouped, CosmosServiceTarget.Azure);
                    }
                    catch (Exception)
                    {
                        admitted = false;
                    }

                    if (admitted)
                    {
                        var arguments = Enumerable.Range(0, call.getArgList().size()).Select(i => OperatorProbe.Paths[((java.lang.Integer)call.getArgList().get(i)).intValue()]!.ToString());
                        return $"writes ({(grouped ? "grouped" : "ungrouped")} aggregate): {FunctionName(call)}({(call.getArgList().size() == 0 ? "1" : string.Join(", ", arguments))})";
                    }
                }

            return "refuses: CosmosAggregate.CanImplement admits none of its samples, grouped or not";
        }

        /// <summary>The name <c>CosmosAggregate</c> writes an admitted aggregate under, asked of it.</summary>
        static string FunctionName(AggregateCall call) =>
            (string)typeof(CosmosAggregate).GetMethod("FunctionName", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [call])!;

        /// <summary>
        /// The published names a written text holds: each function it calls, each word and symbol of an operator or
        /// keyword, and an element access for an item operator or a property access for a field reference, outside its
        /// string literals. A text that names none of these but reads the document or an operand's property, as an item, a
        /// JSON path written as a path or a geometry's type does, holds a property access.
        /// </summary>
        static List<string> NamesIn(string text, SqlOperator op, Dictionary<string, Function> published)
        {
            var scaffold = text.StartsWith("writes (" + UnderIsNotNull + ")", StringComparison.Ordinal) ? IsNotNullNames : [];
            var names = new List<string>();
            void Name(string name)
            {
                if (published.TryGetValue(name, out var function) && names.Contains(function.Name) == false && scaffold.Contains(function.Name) == false)
                    names.Add(function.Name);
            }

            var written = text[(text.IndexOf("): ", StringComparison.Ordinal) + 3)..];
            var stripped = Regex.Replace(written, "\"(?:[^\"\\\\]|\\\\.)*\"|'(?:[^'\\\\]|\\\\.)*'", "\"\"");
            foreach (System.Text.RegularExpressions.Match match in Regex.Matches(stripped, @"\b[A-Za-z_][A-Za-z0-9_]*\b|\?\?|>>>|<<|>>|<=|>=|!=|\|\||[=<>?&|^+\-*/%]"))
                Name(match.Value switch
                {
                    "?" => "?:",
                    var token when char.IsLetter(token[0]) && stripped[(match.Index + match.Length)..].TrimStart().StartsWith('(') => token,
                    var token when token.ToUpperInvariant() is "AND" or "OR" or "NOT" or "IN" or "LIKE" or "BETWEEN" => token,
                    var token when char.IsLetter(token[0]) || token[0] == '_' => "",
                    var token => token,
                });

            if (op.getKind().name() == nameof(SqlKind.__Enum.ITEM) && stripped.Contains('['))
                Name("[index]");
            if (op.getKind().name() is nameof(SqlKind.__Enum.DOT) or nameof(SqlKind.__Enum.FIELD_ACCESS))
                Name(".property");
            if (op.getKind().name() == nameof(SqlKind.__Enum.ARRAY_VALUE_CONSTRUCTOR) && stripped.TrimStart().StartsWith('['))
                Name("[array]");
            if (names.Count == 0 && Regex.IsMatch(stripped, @"(\bc|\$\d+)(\.[A-Za-z_][A-Za-z0-9_]*)+"))
                Name(".property");

            return names;
        }

        /// <summary>A text on one line with no tab, so that a cell holds it.</summary>
        static string Clean(string text)
        {
            var one = Regex.Replace(text, @"\s+", " ").Trim();
            return one.Length > 300 ? one[..300] + " ..." : one;
        }

    }

}
