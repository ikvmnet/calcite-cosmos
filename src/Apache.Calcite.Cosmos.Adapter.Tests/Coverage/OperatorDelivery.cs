using System.Collections.Generic;
using System.Linq;

using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// What a connection delivers a call as (<see cref="OperatorConnection"/>): the expressions its conversion wrote, and
    /// those its planning chose, each a template over the probe's fields; or why it delivers none.
    /// </summary>
    /// <param name="Sql">The statement it was written as, or why the probe could not write it, <see cref="NoSql"/>.</param>
    /// <param name="Converted">The template of the expression conversion wrote for the call, or why the statement did not convert.</param>
    /// <param name="Planned">The templates of what planning chose, the adapter's own weakenings left out, or why it did not plan.</param>
    internal sealed record OperatorDelivery(string Sql, string Converted, string Planned)
    {

        /// <summary>What a key whose call a connection delivers as written says in the crossing.</summary>
        public const string Itself = "itself";

        /// <summary>What a statement the probe's own writer cannot spell, or spells as the parser refuses, says.</summary>
        public const string NoSql = "no SQL: ";

        /// <summary>What conversion wrote where the call folds into a field or a literal.</summary>
        public const string NoCall = "no call";

        /// <summary>The call the probe built and wrote: a scalar's expression, or none for an aggregate.</summary>
        public RexNode? Call { get; init; }

        /// <summary>The expression conversion wrote for the call, over the probe's row; none where conversion wrote none the row reads.</summary>
        public RexNode? Delivered { get; init; }

        /// <summary>The aggregate calls conversion wrote, over the probe's row as an aggregate's input reads it; those whose arguments are expressions the row does not hold are left out.</summary>
        public IReadOnlyList<AggregateCall> Aggregates { get; init; } = [];

        /// <summary>
        /// The aggregate calls planning chose: each over the probe's row, or none where an argument is an expression the row
        /// does not hold, and as a template; whether the service computes it, the node planning chose for it the adapter's;
        /// and the aggregate rule's refusal of it, where the rule asked about it and refused it.
        /// </summary>
        public IReadOnlyList<(AggregateCall? Call, string Written, bool Pushed, string? Refusal)> Planning { get; init; } = [];

        /// <summary>The row an aggregate's statement reads, as the connection's derived table types it, each reading nullable where its expression is.</summary>
        public org.apache.calcite.rel.type.RelDataType? Input { get; init; }

        /// <summary>Whether the probe's own writer failed: no connection was asked.</summary>
        public bool Unwritten => Sql.StartsWith(NoSql, System.StringComparison.Ordinal);

        /// <summary>Whether conversion folded the call into a field or a literal.</summary>
        public bool Degenerate => Converted == NoCall;

        /// <summary>Whether conversion or planning holds a call of the key: the operator reaches the adapter as itself somewhere in what was delivered.</summary>
        public bool Holds(string key) => Shapes(Converted).Concat(Shapes(Planned)).Any(s => s.Contains(key + "(", System.StringComparison.Ordinal));

        /// <summary>
        /// The crossing's cell for the key: <see cref="Itself"/> where conversion wrote a call of the key at the root of the
        /// expression and every expression planning chose is a call of the key or the probe's comparison of one with a literal,
        /// the call itself or the column planning projected it as; and
        /// otherwise what planning delivered, or what conversion wrote where planning delivered no expression: where it proved
        /// the probe's own comparison empty, or failed; and where no connection was asked, why the probe wrote no statement.
        /// </summary>
        public string Cell(string key)
        {
            bool Rooted(string shape) => shape.StartsWith(key + "(", System.StringComparison.Ordinal);
            bool Compared(string shape) => shape == "=($, lit)" || shape.StartsWith("=(" + key + "(", System.StringComparison.Ordinal) && shape.EndsWith(", lit)", System.StringComparison.Ordinal);
            if (Shapes(Converted) is [var converted] && Rooted(converted) && Shapes(Planned) is { Count: > 0 } planned && planned.All(s => Rooted(s) || Compared(s)))
                return Itself;

            return Shapes(Planned).Any(s => s != NoCall) ? Planned : Converted.Length > 0 ? Converted : Sql;
        }

        /// <summary>The shapes a cell lists, <c>; </c> apart; none where it says why there are none.</summary>
        static IReadOnlyList<string> Shapes(string cell) => cell.Length == 0 || cell.StartsWith("fails", System.StringComparison.Ordinal) || cell.StartsWith(NoSql, System.StringComparison.Ordinal) ? [] : cell.Split("; ");

    }

}
