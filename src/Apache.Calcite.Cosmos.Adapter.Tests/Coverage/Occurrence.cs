namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The census's unit (<see cref="OccurrenceCensus"/>): an expression node of a chosen plan, where it came from and
    /// where it stands, its operator's key, arity and depth, and the decision that survived planning, with its reason.
    /// </summary>
    /// <param name="Source">The census's source: <c>a</c> the digests' statements, <c>c</c> the generated, <c>q</c> the provider corpus, and at the gate the suite's.</param>
    /// <param name="Input">The input or test it came from.</param>
    /// <param name="Position">Where its expression stands: a filter's conjunct, a projection, an aggregate, a join's condition.</param>
    /// <param name="Key">Its operator's key (<c>CosmosOperatorKey</c>); empty for a statement that did not plan.</param>
    /// <param name="Arity">Its operand count.</param>
    /// <param name="Depth">How deep it stands in the expression its position holds, the expression itself 0.</param>
    /// <param name="Decision">What decided it: sent, rechecked, written by the translator, pushed, or computed in Calcite.</param>
    /// <param name="Reason">Why it is computed in Calcite, or empty.</param>
    internal sealed record Occurrence(string Source, string Input, string Position, string Key, int Arity, int Depth, string Decision, string Reason)
    {

        /// <summary>
        /// Whether it is an expression's own node, at depth 0, holding a parameter: the conditions the provider corpus compares
        /// with a cast parameter, which its gap counts (<see cref="OccurrenceCensus.Gap"/>). The table does not print it.
        /// </summary>
        public bool Parameterised { get; init; }

    }

}
