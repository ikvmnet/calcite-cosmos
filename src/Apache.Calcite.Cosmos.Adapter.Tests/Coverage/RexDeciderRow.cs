using System;
using System.Collections.Immutable;
using System.Linq;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// One row of <c>rex-deciders.tsv</c>: a member the scan flags, some of its reads, and their class; a member whose reads
    /// fall in different classes has a row for each.
    /// </summary>
    /// <param name="File">The member's source file, under the adapter's project folder.</param>
    /// <param name="Member">The member.</param>
    /// <param name="Reader">Whether the member is a reader: a helper that reads Rex to answer a question, whose callers are flagged.</param>
    /// <param name="Class">
    /// <c>a</c> reading an input into facts, <c>b</c> legality, <c>c</c> writing the statement, <c>d</c> evaluation on
    /// concrete cells, or <c>defect</c>: a decision of truth, a refusal or a choice of row made in C#, which a pull request removes.
    /// </param>
    /// <param name="Goes">The pull request that removes or moves the site, as <c>PR 4</c>; empty for a site that stays.</param>
    /// <param name="Reads">The reads the row classes, named as <see cref="RexDeciderScan"/> names them.</param>
    /// <param name="Why">What the reads decide.</param>
    internal sealed record RexDeciderRow(string File, RexDeciderMember Member, bool Reader, string Class, string Goes, ImmutableArray<string> Reads, string Why)
    {

        /// <summary>The table's header.</summary>
        public const string Header = "file\tmember\treader\tclass\tgoes\treads\twhy";

        /// <summary>The classes a row may hold.</summary>
        public static ImmutableArray<string> Classes { get; } = ["a", "b", "c", "d", "defect"];

        /// <summary>Reads a line of the table.</summary>
        public static RexDeciderRow Parse(string line)
        {
            var cells = line.Split('\t');
            if (cells.Length != 7)
                throw new FormatException($"A row has 7 cells, not {cells.Length}: {line}");

            var at = cells[1].IndexOf("::", StringComparison.Ordinal);
            if (at < 1)
                throw new FormatException($"A member is a type and a name: {cells[1]}");

            if (cells[2] is not ("" or "reader"))
                throw new FormatException($"The reader cell is empty or \"reader\": {cells[2]}");

            return new RexDeciderRow(
                cells[0],
                new RexDeciderMember(cells[1].Substring(0, at), cells[1].Substring(at + 2)),
                cells[2] == "reader",
                cells[3],
                cells[4],
                [.. cells[5].Split(", ", StringSplitOptions.RemoveEmptyEntries)],
                cells[6]);
        }

        /// <summary>Whether <see cref="Goes"/> names a pull request.</summary>
        public bool NamesAPullRequest =>
            Goes.StartsWith("PR ", StringComparison.Ordinal) && Goes.Length > 3 && Goes.Skip(3).All(char.IsAsciiDigit);

    }

}
