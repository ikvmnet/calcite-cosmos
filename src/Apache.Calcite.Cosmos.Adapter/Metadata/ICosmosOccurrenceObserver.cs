using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// What the census is told of each question a rule asks the rendering graph or the translator about an expression
    /// (<see cref="CosmosOccurrenceCapture"/>): the site that asked, the position the expression stands in there, the
    /// expression, the outcome and its reason (<c>DESIGN.md</c>, <i>Differential testing</i>).
    /// </summary>
    internal interface ICosmosOccurrenceObserver
    {

        /// <summary>
        /// Told once for each expression a rule asks the graph or the translator about.
        /// </summary>
        /// <param name="site">The site that asked (<see cref="CosmosOccurrenceCapture.Filter"/> and the rest).</param>
        /// <param name="position">Where the expression stands at that site: a conjunct, a value, a projection, a rank, a key.</param>
        /// <param name="node">The expression.</param>
        /// <param name="outcome">What the site answered: proved, written, refused, ordered, restricted, and the rest.</param>
        /// <param name="reason">
        /// Why, where the answer gives a reason: the graph's, or the translator's refusal; for a weakening the split pushes,
        /// the condition of the filter it pushes it in; none otherwise.
        /// </param>
        void Asked(string site, string position, RexNode node, string outcome, string? reason);

        /// <summary>
        /// Told once for each aggregate call the aggregate rule asks about, which is a plan object and no expression.
        /// </summary>
        /// <param name="position">Whether the aggregate groups.</param>
        /// <param name="call">The aggregate call.</param>
        /// <param name="outcome">Whether it is pushed.</param>
        /// <param name="reason">Why not, where it is not: the aggregate rule's refusal.</param>
        void Aggregated(string position, AggregateCall call, string outcome, string? reason);

    }

}
