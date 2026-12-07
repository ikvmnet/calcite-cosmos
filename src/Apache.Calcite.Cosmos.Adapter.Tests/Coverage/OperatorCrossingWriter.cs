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
    /// matched without case, as the service matches a name.</item>
    /// <item><b>Today's spelling:</b> the older translator is asked to write the key's sample calls (<see cref="OperatorProbe"/>),
    /// a filter where the call answers a boolean, then a value, a projection and a rank, and the first text it writes
    /// is frozen into the key's <c>today</c> column, with the published names it holds as a candidate; an aggregate is
    /// asked of <c>CosmosAggregate.CanImplement</c>, grouped and not.</item>
    /// <item><b>Transcribed:</b> <c>TODO.md</c>'s crossing of Calcite's operators with the published list, and the rows a
    /// review of that list adds, each naming its line or the review.</item>
    /// <item><b>By meaning:</b> a key with a body and no candidate of its own takes the candidates of every key that shares
    /// the Java method Calcite's implementor binds, or a <c>SqlKind</c> but <c>OTHER_FUNCTION</c> and <c>OTHER</c>, to a
    /// fixed point.</item>
    /// </list>
    /// <para>
    /// A key with a body and none of these has the row "none", "not in the published list" with the list's date. The
    /// <c>delivered</c> column is left empty: the completeness probe fills it with the shape a connection delivers each
    /// key as.
    /// </para>
    /// </remarks>
    public class OperatorCrossingWriter
    {

        /// <summary>The date of the published function list the crossing was generated against.</summary>
        public const string ListDate = "2025-11-10";

        /// <summary>The reason a key with no candidate is given.</summary>
        public const string NotPublished = "not in the published list, " + ListDate;

        /// <summary>The source a row the by-name rule gives names.</summary>
        public const string ByName = "name";

        /// <summary>The source a row the older translator's answer gives names.</summary>
        public const string TodaysSpelling = "today's spelling";

        /// <summary>What a review of the published list adds is sourced as.</summary>
        const string Review = "review of the published list";

        /// <summary>A transcribed or reviewed row: the operators it applies to, by name or as <c>@Class.FIELD</c>, and what it says.</summary>
        sealed record Transcribed(string[] Operators, string Candidate, string Functions, string Template, string Closer, string Source);

        /// <summary><c>TODO.md</c>'s crossing (lines 782 to 907), transcribed, and the rows a review of the published list adds.</summary>
        static readonly Transcribed[] Transcriptions =
        [
            // Renames, TODO.md:813-822.
            new(["POW"], Rename, "POWER", "", "PR 6", "TODO.md:817"),
            new(["TRUNC"], Rename, "TRUNC", "", "PR 6", "TODO.md:818"),
            new(["STARTS_WITH", "STARTSWITH"], Rename, "STARTSWITH", "", "PR 6", "TODO.md:819"),
            new(["ENDS_WITH", "ENDSWITH"], Rename, "ENDSWITH", "", "PR 6", "TODO.md:820"),
            new(["ARRAY_LENGTH", "ARRAY_SIZE"], Rename, "ARRAY_LENGTH", "", "PR 6", "TODO.md:821"),
            new(["ARRAY_CONTAINS"], Rename, "ARRAY_CONTAINS", "", "PR 6", "TODO.md:822"),

            // Shapes, TODO.md:824-839.
            new(["CONTAINS_SUBSTR"], Shape, "CONTAINS", "", "PR 7", "TODO.md:829"),
            new(["SPLIT", "STRING_TO_ARRAY"], Shape, "STRINGSPLIT", "", "PR 7", "TODO.md:830"),
            new(["ARRAY_JOIN", "ARRAY_TO_STRING"], Shape, "STRINGJOIN", "", "PR 7", "TODO.md:831"),
            new(["REGEXP_CONTAINS"], Shape, "REGEXMATCH", "", "PR 7", "TODO.md:832"),
            new(["REGEXP_EXTRACT"], Shape, "REGEXEXTRACT", "", "PR 7", "TODO.md:833"),
            new(["REGEXP_EXTRACT_ALL"], Shape, "REGEXEXTRACTALL", "", "PR 7", "TODO.md:833"),
            new(["REGEXP_REPLACE"], Shape, "REGEXREPLACE, REGEXREPLACEALL", "", "PR 7", "TODO.md:834"),
            new(["SUBSTRING_INDEX"], Shape, "SUBSTRINGBEFORE, SUBSTRINGAFTER, LASTSUBSTRINGBEFORE, LASTSUBSTRINGAFTER", "", "PR 7", "TODO.md:835"),
            new(["IS_INF", "IS_NAN"], Shape, "IS_FINITE_NUMBER", "", "PR 7", "TODO.md:836"),
            new(["ARRAYS_OVERLAP"], Shape, "ARRAY_CONTAINS_ANY", "", "PR 7", "TODO.md:837"),
            new(["BITAND"], Shape, "INTBITAND, &", "", "PR 7", "TODO.md:838"),
            new(["BITOR"], Shape, "INTBITOR, |", "", "PR 7", "TODO.md:838"),
            new(["BITXOR"], Shape, "INTBITXOR, ^", "", "PR 7", "TODO.md:838"),
            new(["BITNOT"], Shape, "INTBITNOT", "", "PR 7", "TODO.md:838"),
            new(["LEFTSHIFT"], Shape, "INTBITLEFTSHIFT, <<", "", "PR 7", "TODO.md:838"),
            new(["RIGHTSHIFT"], Shape, "INTBITRIGHTSHIFT, >>, >>>", "", "PR 7", "TODO.md:838"),
            new(["RAND", "RANDOM"], Shape, "RAND", "", "PR 7", "TODO.md:839"),

            // Over a declared stored form, TODO.md:841-856.
            new(["EXTRACT", "DATE_PART", "DATEPART", "YEAR", "MONTH", "DAYOFMONTH", "HOUR", "MINUTE", "SECOND", "QUARTER", "WEEK", "DAYOFYEAR"], StoredFormRewrite, "DATETIMEPART", "", "PR 8", "TODO.md:849"),
            new(["TIMESTAMPADD", "DATE_ADD", "DATETIME_ADD", "DATEADD", "TIMESTAMP_ADD", "DATE_SUB", "DATETIME_SUB", "TIMESTAMP_SUB"], StoredFormRewrite, "DATETIMEADD", "", "PR 8", "TODO.md:850"),
            new(["TIMESTAMPDIFF", "DATE_DIFF", "DATETIME_DIFF", "DATEDIFF"], StoredFormRewrite, "DATETIMEDIFF", "", "PR 8", "TODO.md:851"),
            new(["FLOOR", "DATE_TRUNC", "TIMESTAMP_TRUNC", "DATETIME_TRUNC"], StoredFormRewrite, "DATETIMEBIN", "", "PR 8", "TODO.md:852"),
            new(["UNIX_MILLIS", "UNIX_SECONDS"], StoredFormRewrite, "DATETIMETOTIMESTAMP", "", "PR 8", "TODO.md:853"),
            new(["TIMESTAMP_MILLIS", "TIMESTAMP_SECONDS"], StoredFormRewrite, "TIMESTAMPTODATETIME", "", "PR 8", "TODO.md:854"),
            new(["CURRENT_TIMESTAMP", "LOCALTIMESTAMP", "CURRENT_DATE", "CURRENT_DATETIME"], StoredFormRewrite, "GETCURRENTDATETIME, GETCURRENTDATETIMESTATIC", "", "PR 8", "TODO.md:855"),
            new(["DATETIME"], StoredFormRewrite, "DATETIMEFROMPARTS", "", "PR 8", "TODO.md:856"),

            // Aggregates written in the service's five, TODO.md:862-872.
            new(["COUNTIF"], Rewrite, "SUM, IIF", "SUM(IIF($0, 1, 0))", "PR 12", "TODO.md:868"),
            new(["EVERY", "BOOL_AND", "LOGICAL_AND"], Rewrite, "MIN, IIF", "=(MIN(IIF($0, 1, 0)), 1)", "PR 12", "TODO.md:869"),
            new(["SOME", "BOOL_OR", "LOGICAL_OR"], Rewrite, "MAX, IIF", "=(MAX(IIF($0, 1, 0)), 1)", "PR 12", "TODO.md:870"),
            new(["VAR_POP", "VAR_SAMP", "STDDEV_POP", "STDDEV_SAMP"], Rewrite, "SUM, COUNT, *", "SUM($0), SUM(*($0, $0)) and COUNT($0), combined above the scan", "PR 12", "TODO.md:871"),
            new(["ANY_VALUE"], Rewrite, "MIN, MAX", "MIN($0)", "PR 12", "TODO.md:872"),

            // An array literal, written as JSON, TODO.md:877-881.
            new(["@SqlStdOperatorTable.ARRAY_VALUE_CONSTRUCTOR"], Shape, "[array]", "[$0, $1]", "PR 7", "TODO.md:877"),

            // What a review of the published list finds a form for.
            new(["RLIKE", "REGEXP", "REGEXP_LIKE"], Shape, "REGEXMATCH", "", "PR 7", Review),
            new(["@SqlStdOperatorTable.PLUS"], Shape, "INTADD", "INTADD($0, $1)", "PR 7", Review),
            new(["@SqlStdOperatorTable.MINUS"], Shape, "INTSUB", "INTSUB($0, $1)", "PR 7", Review),
            new(["@SqlStdOperatorTable.MULTIPLY"], Shape, "INTMUL", "INTMUL($0, $1)", "PR 7", Review),
            new(["@SqlStdOperatorTable.DIVIDE", "@SqlStdOperatorTable.DIVIDE_INTEGER"], Shape, "INTDIV", "INTDIV($0, $1)", "PR 7", Review),
            new(["@SqlStdOperatorTable.MOD"], Shape, "%", "%($0, $1)", "PR 6", Review),
            new(["@SqlStdOperatorTable.MOD"], Shape, "INTMOD", "INTMOD($0, $1)", "PR 7", Review),
            new(["COALESCE"], Shape, "??", "??($0, $1)", "PR 10", Review),
            new(["@SqlStdOperatorTable.CASE"], Shape, "?:, IIF", "?:($0, $1, $2)", "PR 10", Review),
            new(["@SqlStdOperatorTable.ITEM"], Shape, "[index]", "$0[$1]", "PR 6", Review),
            new(["POSITION", "STRPOS", "INSTR"], Shape, "INDEX_OF", "+(INDEX_OF($1, $0), 1)", "PR 7", Review),
            new(["REPEAT"], Rename, "REPLICATE", "", "PR 6", Review),
            new(["@SqlStdOperatorTable.MAP_VALUE_CONSTRUCTOR", "JSON_OBJECT"], Shape, "{object}", "{$0: $1}", "PR 7", Review),
            new(["@SqlStdOperatorTable.BETWEEN"], Shape, "BETWEEN", "BETWEEN($0, $1, $2)", "PR 7", "TODO.md:1327"),
            new(["@SqlStdOperatorTable.NOT_BETWEEN"], Shape, "NOT, BETWEEN", "NOT(BETWEEN($0, $1, $2))", "PR 7", "TODO.md:1327"),
            new(["@SqlStdOperatorTable.DOT"], Shape, ".property", "$0.$1", "PR 6", Review),
            new(["TRIM"], Shape, "LTRIM, RTRIM", "TRIM(LEADING ' ' FROM $0) -> LTRIM($0); TRIM(TRAILING ' ' FROM $0) -> RTRIM($0)", "PR 7", Review),
            new(["@SqlStdOperatorTable.ARRAY_QUERY"], Shape, "ARRAY, FROM ... IN", "", "PR 7", Review),
            new(["@SqlStdOperatorTable.SCALAR_QUERY"], Shape, "(SELECT VALUE ...)", "", "PR 7", Review),
            new(["@SqlLibraryOperators.EXISTS"], Shape, "EXISTS, FROM ... IN", "EXISTS(SELECT VALUE x FROM x IN $0 WHERE $1(x))", "PR 17", Review),
            new(["@SqlStdOperatorTable.UNNEST"], Shape, "JOIN ... IN, FROM ... IN", "inner: JOIN x IN $0", "PR 6", "Rel/Convert/CosmosUnnestRule.cs"),
            new(["@SqlStdOperatorTable.UNNEST"], Shape, "JOIN ... IN (subquery)", "left: JOIN x IN (a subquery that keeps a document whose array is empty)", "PR 7", Review),
        ];

        /// <summary>The rows that name a shape of several operators rather than one key.</summary>
        static readonly (string Functions, string Template, string Closer, string Source)[] CompositionRows =
        [
            ("STRINGEQUALS", "=(LOWER($0), LOWER($1)) -> STRINGEQUALS($0, $1, true)", "PR 7", "TODO.md:885"),
            ("ARRAY_CONTAINS_ALL", "AND(ARRAY_CONTAINS($0, $1), ARRAY_CONTAINS($0, $2)) -> ARRAY_CONTAINS_ALL($0, $1, $2)", "PR 7", "TODO.md:886"),
            ("NUMBERBIN", "*(FLOOR(/($0, $1)), $1) -> NUMBERBIN($0, $1)", "PR 7", "TODO.md:886"),
            ("CHOOSE", "CASE(=($0, 1), $1, =($0, 2), $2, NULL) -> CHOOSE($0, $1, $2)", "PR 7", "TODO.md:886"),
            ("SQUARE", "POWER($0, 2) -> SQUARE($0)", "PR 7", "TODO.md:886"),
            ("CONTAINS", ">(POSITION($1 IN $0), 0) -> CONTAINS($0, $1)", "PR 7", Review),
            ("GETCURRENTTIMESTAMP, GETCURRENTTIMESTAMPSTATIC", "UNIX_MILLIS(CURRENT_TIMESTAMP) -> GETCURRENTTIMESTAMP()", "PR 8", Review),
            ("GETCURRENTTICKS, GETCURRENTTICKSSTATIC", "*(UNIX_MICROS(CURRENT_TIMESTAMP), 10) -> GETCURRENTTICKS()", "PR 8", "TODO.md:887"),
            ("DATETIMETOTICKS", "*(UNIX_MICROS($0), 10) -> DATETIMETOTICKS($0)", "PR 8", "TODO.md:887"),
            ("TICKSTODATETIME", "TIMESTAMP_MICROS(/($0, 10)) -> TICKSTODATETIME($0)", "PR 8", "TODO.md:887"),
            ("DATETIMEADD", "DATETIME_PLUS($0, *($1, INTERVAL unit)) -> DATETIMEADD(unit, $1, $0)", "PR 8", Review),
        ];

        /// <summary>The names <c>TODO.md</c> records as having no Cosmos form, whose "none" rows name its line.</summary>
        static readonly Dictionary<string, string> NoFormLines = new[]
        {
            ("TODO.md:874", new[] { "ARRAY_AGG", "COLLECT", "LISTAGG", "STRING_AGG" }),
            ("TODO.md:892", new[]
            {
                "LPAD", "RPAD", "INITCAP", "SPACE", "ASCII", "CHR", "TRANSLATE3", "SOUNDEX", "DIFFERENCE", "LEVENSHTEIN", "STRCMP", "FIND_IN_SET",
                "SPLIT_PART", "PARSE_URL", "URL_ENCODE", "URL_DECODE", "FORMAT_NUMBER", "TO_CHAR", "MD5", "SHA1", "SHA256", "SHA512", "CRC32",
                "COMPRESS", "BASE64", "TO_BASE64", "FROM_BASE64", "TO_BASE32", "FROM_BASE32", "HEX", "TO_HEX", "FROM_HEX", "CODE_POINTS_TO_STRING",
                "TO_CODE_POINTS", "CBRT", "FACTORIAL", "HYPOT", "LOG2", "LOG1P", "BIT_COUNT", "BIT_GET", "GETBIT", "SINH", "COSH", "TANH", "ASINH",
                "ACOSH", "ATANH", "SEC", "CSC", "COTH", "SECH", "CSCH", "SIND", "COSD", "TAND", "ASIND", "ACOSD", "ATAND", "ARRAY_POSITION",
                "ARRAY_REVERSE", "ARRAY_DISTINCT", "ARRAY_EXCEPT", "ARRAY_MAX", "ARRAY_MIN", "ARRAY_APPEND", "ARRAY_PREPEND", "ARRAY_REMOVE",
                "ARRAY_REPEAT", "ARRAY_INSERT", "ARRAY_COMPACT", "ARRAYS_ZIP", "SORT_ARRAY", "JSON_SET", "JSON_INSERT", "JSON_REMOVE", "JSON_REPLACE",
                "JSON_TYPE", "JSON_DEPTH", "JSON_KEYS", "JSON_LENGTH", "JSON_PRETTY", "JSON_STORAGE_SIZE", "CONVERT_TIMEZONE", "LAST_DAY", "AGE",
                "ADD_MONTHS", "DAYNAME", "MONTHNAME",
            }),
        }.SelectMany(p => p.Item2.Select(name => (Name: name, Line: p.Item1))).ToDictionary(p => p.Name, p => p.Line, StringComparer.Ordinal);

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
                text.Append(string.Join('\t', row.Key, row.Candidate, string.Join(", ", row.Functions), row.Template, row.Reason, row.Today, row.Delivered, row.Closer, row.Source)).Append('\n');

            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            File.WriteAllLines(Path.ChangeExtension(path, ".report.txt"), report, new UTF8Encoding(false));
        }

        /// <summary>Generates the crossing's rows, in the universe's order and the compositions after them, and says in the report what a reviewer reads.</summary>
        static List<Row> Generate(List<string> report)
        {
            var probe = new OperatorProbe();
            var universe = CosmosOperatorUniverse.All;
            IEqualityComparer<SqlOperator> byReference = ReferenceEqualityComparer.Instance;
            var published = Published.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
            var keys = universe.ToDictionary(op => op, CosmosOperatorKey.Of, byReference);
            var bodies = universe.Where(OperatorImplementors.HasBody).ToHashSet(byReference);
            var today = universe.ToDictionary(op => op, op => Today(probe, op), byReference);

            // A key's own candidates, in the order the rules give them, merged where two rules give one form.
            var own = universe.ToDictionary(op => op, _ => new List<Row>(), byReference);
            void Add(SqlOperator op, string candidate, IReadOnlyList<string> functions, string template, string closer, string source)
            {
                var rows = own[op];
                var same = rows.FindIndex(r => r.Candidate == candidate && r.Functions.SequenceEqual(functions, StringComparer.Ordinal) && r.Template == template);
                if (same >= 0)
                    rows[same] = rows[same] with { Source = rows[same].Source + "; " + source };
                else
                    rows.Add(new Row(keys[op], candidate, functions, template, "", today[op], "", closer, source));
            }

            foreach (var op in universe)
            {
                if (published.TryGetValue(op.getName(), out var function))
                    Add(op, Rename, [function.Name], "", op is SqlAggFunction ? "PR 12" : "PR 6", ByName);

                if (today[op].StartsWith("writes", StringComparison.Ordinal))
                {
                    var names = NamesIn(today[op], op, published);
                    Add(op, names.Count == 1 ? Rename : Shape, names, "", TodayCloser(op), TodaysSpelling);
                }
            }

            foreach (var transcribed in Transcriptions)
                foreach (var name in transcribed.Operators)
                {
                    var matched = universe.Where(op => name.StartsWith('@') ? CosmosOperatorKey.DeclaringFieldOf(op) == name[1..] : op.getName() == name).ToList();
                    if (matched.Count == 0)
                        report.Add($"transcribed name no operator carries: {name} ({transcribed.Source})");

                    foreach (var op in matched)
                        Add(op, transcribed.Candidate, transcribed.Functions.Split(", "), transcribed.Template, transcribed.Closer, transcribed.Source);
                }

            // By meaning, to a fixed point: a key with a body and no candidate takes those of each key it shares a bound
            // method or a meaning kind with, as they stand at the start of the pass.
            var methods = universe.ToDictionary(op => op, OperatorImplementors.MethodsOf, byReference);
            var adopted = universe.ToDictionary(op => op, _ => new List<Row>(), byReference);
            for (var changed = true; changed;)
            {
                changed = false;
                var standing = universe.ToDictionary(op => op, op => own[op].Count > 0 ? own[op] : adopted[op], byReference);
                foreach (var op in universe.Where(op => bodies.Contains(op) && own[op].Count == 0 && adopted[op].Count == 0))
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
                            if (adopted[op].Any(r => r.Candidate == row.Candidate && r.Functions.SequenceEqual(row.Functions, StringComparer.Ordinal) && r.Template == row.Template) == false)
                                adopted[op].Add(row with { Key = keys[op], Today = today[op], Source = $"meaning: shares {shared} with {keys[other]}" });
                    }

                    changed |= adopted[op].Count > 0;
                }
            }

            var crossing = new List<Row>();
            foreach (var op in universe)
            {
                var rows = own[op].Count > 0 ? own[op] : adopted[op];
                if (rows.Count > 0)
                    crossing.AddRange(rows);
                else if (bodies.Contains(op))
                    crossing.Add(new Row(keys[op], None, [], "", NotPublished, today[op], "", "", NoFormLines.TryGetValue(op.getName(), out var line) ? line : "generated"));
            }

            crossing.AddRange(CompositionRows.Select(c => new Row("", Composition, c.Functions.Split(", "), c.Template, "", "", "", c.Closer, c.Source)));

            var named = crossing.SelectMany(r => r.Functions).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var function in Published.Where(f => named.Contains(f.Name) == false))
                report.Add($"published row no crossing row names: {function.Name} ({function.Kind}, {function.Category}){(function.NoCalciteExpression.Length > 0 ? ": " + function.NoCalciteExpression : "")}");

            report.Add($"keys with a body: {bodies.Count}; keys crossed: {crossing.Where(r => r.Key.Length > 0).Select(r => r.Key).Distinct().Count()}; rows: {crossing.Count}");
            foreach (var group in crossing.GroupBy(r => r.Candidate))
                report.Add($"rows of candidate {group.Key}: {group.Count()}");

            return crossing;
        }

        /// <summary>The pull request that measures a candidate today's spelling gives: an aggregate's PR 12's, a choice's PR 10's, and the rest PR 6's.</summary>
        static string TodayCloser(SqlOperator op) => op switch
        {
            SqlAggFunction => "PR 12",
            _ when op.getKind().name() is nameof(SqlKind.__Enum.CASE) or nameof(SqlKind.__Enum.COALESCE) => "PR 10",
            _ => "PR 6",
        };

        /// <summary>
        /// What the older translator answers for an operator, frozen: the first of the probe's calls of it the translator
        /// writes, at the first position it writes it, with the text; else the first refusal's message, or why no call
        /// builds.
        /// </summary>
        static string Today(OperatorProbe probe, SqlOperator op)
        {
            if (op == SqlStdOperatorTable.UNNEST)
                return "writes (traversal): JOIN ... IN, an inner traversal without ordinality, by CosmosUnnestRule; a left traversal it refuses";
            if (op == SqlStdOperatorTable.UNNEST_WITH_ORDINALITY)
                return "refuses (traversal): a traversal with ordinality, by CosmosUnnestRule";
            if (op is SqlAggFunction aggregate)
                return AggregateToday(probe, aggregate);

            var samples = probe.Calls(op);
            if (samples.Count == 0)
                return "no sample: " + probe.Unbuilt(op);

            string? refusal = null;
            foreach (var sample in samples)
                foreach (var (position, ask) in Positions(probe, sample))
                {
                    var (text, error) = Ask(probe, ask);
                    if (text is not null)
                        return $"writes ({position}): {Clean(text)}";

                    refusal ??= error;
                }

            return "refuses: " + Clean(refusal ?? "no position");
        }

        /// <summary>The positions a call is asked at: a filter where it answers a boolean, then a value, a projection and a rank, and a filter beneath <c>IS NOT NULL</c> where it answers none.</summary>
        static IEnumerable<(string Position, Func<CosmosRexTranslator, string> Ask)> Positions(OperatorProbe probe, RexNode sample)
        {
            if (sample.getType().getSqlTypeName() == SqlTypeName.BOOLEAN)
                yield return ("filter", translator => translator.TranslateConjunct(sample));

            yield return ("value", translator => translator.TranslateValue(sample));
            yield return ("projection", translator => translator.TranslateProjection(sample, out _));
            yield return ("rank", translator => translator.TranslateRank(sample));

            if (sample.getType().getSqlTypeName() != SqlTypeName.BOOLEAN)
            {
                var notNull = probe.Rex.makeCall(SqlStdOperatorTable.IS_NOT_NULL, sample);
                yield return (UnderIsNotNull, translator => translator.TranslateConjunct(notNull));
            }
        }

        /// <summary>The position of a call that answers no boolean asked as a filter, the operand of <c>IS NOT NULL</c>.</summary>
        const string UnderIsNotNull = "filter, under IS NOT NULL";

        /// <summary>The names the translator writes <c>IS NOT NULL</c> in, which a call asked beneath it does not give.</summary>
        static readonly string[] IsNotNullNames = ["IS_DEFINED", "IS_NULL", "NOT", "AND"];

        /// <summary>Asks a translator of its own over the probe's row and Rex builder, its parameters a list of its own.</summary>
        static (string? Text, string? Error) Ask(OperatorProbe probe, Func<CosmosRexTranslator, string> ask)
        {
            var translator = TranslatorRendering.Translator(probe.Rex, OperatorProbe.Paths, new CosmosParameterList(), OperatorProbe.Facts, readings: [.. OperatorProbe.Row.Select(f => f.Reading)]);
            try
            {
                return (ask(translator), null);
            }
            catch (CosmosTranslationException e)
            {
                return (null, e.Message);
            }
            catch (Exception e)
            {
                return (null, "throws " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>What <c>CosmosAggregate.CanImplement</c> answers for an aggregate's samples, grouped and not, with the name it writes.</summary>
        static string AggregateToday(OperatorProbe probe, SqlAggFunction aggregate)
        {
            var samples = probe.AggregateSamples(aggregate);
            if (samples.Count == 0)
                return "no sample: Calcite's inference types the aggregate over no fields of the probe's row";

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
        /// string literals. A text that names none of these but reads the document, as an item or a JSON path written as
        /// a path does, holds a property access.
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
            if (names.Count == 0 && Regex.IsMatch(stripped, @"\bc(\.[A-Za-z_][A-Za-z0-9_]*)+"))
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
