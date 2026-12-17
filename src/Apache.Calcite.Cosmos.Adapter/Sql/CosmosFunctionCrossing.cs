using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// Both sides' functions, crossed: what Cosmos's published query language offers, and for every operator key Calcite
    /// implements in process, the Cosmos forms that could stand for it (<c>DESIGN.md</c>, <i>An operator is known by what
    /// it is, and what Cosmos offers for it</i>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two data files, embedded and read once a process. <c>cosmos-functions.tsv</c> is the published list transcribed:
    /// one row a function, operator, keyword and clause form that reads an array, with its kind and the date of the
    /// reference it was read from. <c>operator-crossing.tsv</c> has a row for each candidate a key has, or one "none" row
    /// with its reason, beside the rows that name a shape of several operators (a composition), each with the pull
    /// request that measures it and where it came from. Most rows are generated (<c>OperatorCrossingWriter</c> in the
    /// tests), the rest transcribed from the first enumeration of both surfaces and from a review of the published list.
    /// </para>
    /// <para>
    /// <b>A candidate is only a candidate.</b> Nothing is sent on this table: whether a form is ever sent stays the
    /// measured rows'. It is static because it is a raw fact of the assembly, the same for every schema.
    /// </para>
    /// </remarks>
    internal static class CosmosFunctionCrossing
    {

        /// <summary>The kind of a candidate that is the same function under another name.</summary>
        public const string Rename = "rename";

        /// <summary>The kind of a candidate whose call is rewritten rather than renamed.</summary>
        public const string Shape = "shape";

        /// <summary>The kind of a candidate written in other functions of the service, an aggregate's in its five.</summary>
        public const string Rewrite = "rewrite";

        /// <summary>The kind of a candidate that holds only over a declared stored form, the temporal family's.</summary>
        public const string StoredFormRewrite = "stored-form rewrite";

        /// <summary>The kind of a candidate written as one of the call's own operands, the value itself, as a cast is written over its reading.</summary>
        public const string ValueItself = "value itself";

        /// <summary>The kind of a candidate whose value is computed in process and sent as a parameter.</summary>
        public const string BoundValue = "bound value";

        /// <summary>The kind of a row that names a shape of several operators rather than one key.</summary>
        public const string Composition = "composition";

        /// <summary>The kind of a row that says a key has no Cosmos form, and why.</summary>
        public const string None = "none";

        /// <summary>The pull requests a candidate row may name as the one that measures it.</summary>
        public static IReadOnlyList<string> Closers { get; } = ["PR 6", "PR 7", "PR 8", "PR 10", "PR 12", "PR 17"];

        /// <summary>One row of the published list: a function, operator, keyword or clause form.</summary>
        /// <param name="Name">The name as published.</param>
        /// <param name="Kind"><c>function</c>, <c>operator</c>, <c>keyword</c> or <c>clause</c>.</param>
        /// <param name="Category">The heading the reference lists it under.</param>
        /// <param name="Reference">The reference's page and its revision date.</param>
        /// <param name="Arity">The operands it takes, filled by the pull request that measures it.</param>
        /// <param name="Operands">The kinds of its operands, filled by the pull request that measures it.</param>
        /// <param name="Result">The kind of its result, filled by the pull request that measures it.</param>
        /// <param name="Clauses">The clauses it may stand in, filled by the pull request that measures it.</param>
        /// <param name="NoCalciteExpression">Why no Calcite expression stands for it, where none does.</param>
        public sealed record Function(string Name, string Kind, string Category, string Reference, string Arity, string Operands, string Result, string Clauses, string NoCalciteExpression);

        /// <summary>One row of the crossing: a key's candidate, its "none", or a composition.</summary>
        /// <param name="Key">The operator key; empty for a composition, which names a shape.</param>
        /// <param name="Candidate">The candidate's kind, or <see cref="None"/>.</param>
        /// <param name="Functions">The Cosmos functions, operators, keywords or clauses it names.</param>
        /// <param name="Template">The shape as an IR template, where it is one.</param>
        /// <param name="Reason">
        /// Why there is no candidate, for a "none" row; otherwise where a review found the form holds over only part of what
        /// the operator takes, empty where it found nothing.
        /// </param>
        /// <param name="Today">What the older translator answered for the key when the crossing was generated, frozen.</param>
        /// <param name="Delivered">The shape a connection delivers the key as, which the completeness probe records.</param>
        /// <param name="Closer">The pull request that measures the candidate; empty for a "none" row.</param>
        /// <param name="Source">Where the row came from: a rule of the generator, the first enumeration of both surfaces, or a review of the published list.</param>
        public sealed record Row(string Key, string Candidate, IReadOnlyList<string> Functions, string Template, string Reason, string Today, string Delivered, string Closer, string Source);

        static readonly IReadOnlyList<Function> PublishedRows = [.. Lines("Sql/cosmos-functions.tsv").Select(ReadFunction)];

        static readonly IReadOnlyList<Row> CrossingRows = [.. Lines("Sql/operator-crossing.tsv").Select(ReadRow)];

        /// <summary>Gets the published list, one row a function, operator, keyword and clause form.</summary>
        public static IReadOnlyList<Function> Published => PublishedRows;

        /// <summary>Gets every row of the crossing.</summary>
        public static IReadOnlyList<Row> Rows => CrossingRows;

        /// <summary>Gets the rows that name a shape of several operators rather than one key.</summary>
        public static IEnumerable<Row> Compositions => CrossingRows.Where(row => row.Candidate == Composition);

        /// <summary>A key's candidate Cosmos forms, or its one "none" row with the reason; nothing for a key the crossing has no row for.</summary>
        /// <param name="key">The operator key.</param>
        public static IReadOnlyList<Row> CandidatesOf(string key) => [.. CrossingRows.Where(row => row.Key == key)];

        /// <summary>The shape the completeness probe recorded a connection delivering a key as; empty where it has recorded none.</summary>
        /// <param name="key">The operator key.</param>
        public static string DeliveredAs(string key) => CrossingRows.FirstOrDefault(row => row.Key == key)?.Delivered ?? "";

        /// <summary>The rows naming a Cosmos function, operator, keyword or clause, compositions included, matched as the service matches a name, without case.</summary>
        /// <param name="function">The name as published.</param>
        public static IReadOnlyList<Row> NamedBy(string function) =>
            [.. CrossingRows.Where(row => row.Functions.Contains(function, StringComparer.OrdinalIgnoreCase))];

        /// <summary>The pull request a row's closer column names; empty for a "none" row.</summary>
        /// <param name="row">The row.</param>
        public static string ClosedBy(Row row) => row.Closer;

        static Function ReadFunction(string[] cells) =>
            new(cells[0], cells[1], cells[2], cells[3], cells[4], cells[5], cells[6], cells[7], cells[8]);

        static Row ReadRow(string[] cells) =>
            new(cells[0], cells[1], cells[2].Length == 0 ? [] : cells[2].Split(", "), cells[3], cells[4], cells[5], cells[6], cells[7], cells[8]);

        /// <summary>An embedded file's lines past its header, each split at its tabs, every one holding as many cells as the header.</summary>
        static IEnumerable<string[]> Lines(string name)
        {
            using var stream = typeof(CosmosFunctionCrossing).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"The adapter carries no resource '{name}'.");
            using var reader = new StreamReader(stream);
            var header = reader.ReadLine()?.Split('\t') ?? throw new InvalidOperationException($"'{name}' is empty.");
            var lines = new List<string[]>();
            for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
            {
                if (line.Length == 0)
                    continue;

                var cells = line.Split('\t');
                if (cells.Length != header.Length)
                    throw new InvalidOperationException($"'{name}' has a line of {cells.Length} cells where its header has {header.Length}: {line}");

                lines.Add(cells);
            }

            return lines;
        }

    }

}
