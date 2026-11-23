namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// A comparison of a path with a parameter, written into a <c>WHERE</c> as it is, whose exactness at the service the
    /// parameter's value decides: the three ways it can be sent, and what the reader rechecks where it is not exact.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why there are three.</b> The service compares a path's strings by code point and Calcite by UTF-16 code unit,
    /// and the two agree against a value below U+D800 whatever the path holds. Such a parameter is an anchor, holding none
    /// of the bands <see cref="Outside"/> names, which the reader tests on the string bound itself, and <see cref="Exact"/>
    /// keeps exactly Calcite's rows.
    /// Against any other value the statement is sent with <see cref="Weakened"/> in its place — a bound every string
    /// Calcite keeps satisfies at the service (<see cref="Metadata.CosmosServiceOrder.LowerBound"/> and
    /// <see cref="Metadata.CosmosServiceOrder.UpperBound"/>) — or with <see cref="Guarded"/>, the type test, where no
    /// string bounds them; and the reader keeps only the rows whose <see cref="Member"/> compares with the value as
    /// Calcite compares it.
    /// </para>
    /// <para>
    /// <b>Only where <c>AND</c> and <c>OR</c> alone lead to it from a conjunct of a <c>WHERE</c>.</b> A weaker leaf
    /// there makes a weaker conjunct, which beside the others the service applies keeps a superset of the conjunction;
    /// the reader rechecks the conjunct whole (<see cref="CosmosRecheck"/>). Under a <c>NOT</c> or in a value it would
    /// not be weaker, and the translator refuses the comparison there, as it did every such comparison before.
    /// </para>
    /// <para>
    /// <b>And the comparisons the reader makes beside them.</b> In a conjunct the rendering graph's printer writes, every
    /// comparison of a path with a character parameter that <c>AND</c> and <c>OR</c> alone lead to is the reader's to
    /// make in process, an equality among them, so that no member a recheck reads names a value slot a fallback may drop
    /// (<see cref="RenderingPrinter"/>). One exact for every value leaves no band out: every value is its anchor, its
    /// bound is its value, and its weaker forms are itself, so it is never sent otherwise.
    /// </para>
    /// </remarks>
    /// <param name="Parameter">The name the exact comparison binds the value under.</param>
    /// <param name="Bound">The name the weakened comparison binds the bound under, written when the value arrives; for a
    /// comparison exact for every value, the value's own name.</param>
    /// <param name="Operator">The comparison, with the path on its left: <c>&gt;</c>, <c>&gt;=</c>, <c>&lt;</c> or <c>&lt;=</c>,
    /// and for one exact for every value <c>=</c> or <c>!=</c> too.</param>
    /// <param name="Anchor">The anchor <see cref="Metadata.CosmosServiceOrder.Compare"/> named for the translator's comparison,
    /// <see cref="Metadata.CosmosOrderAnchor.None"/> for one the printer writes; read by nothing, the reader testing
    /// <paramref name="Outside"/> for every comparison, and kept until the translator's anchored writer goes.</param>
    /// <param name="Outside">The bands a value has to hold none of for <paramref name="Exact"/> to keep exactly Calcite's rows,
    /// which the reader tests on the string bound (<see cref="Facts.Saturation.JsonValues.MaskOf(string)"/>): for a
    /// comparison the printer writes, those the rendering graph's anchor place for the parameter left out, read from its
    /// answer, and none for one exact for every value; for the translator's, U+D800's line, the anchor it named.</param>
    /// <param name="Expression">What the service compares: the path, as the statement names it.</param>
    /// <param name="Exact">The comparison as the statement carries it.</param>
    /// <param name="Weakened">The comparison against the bound, which keeps a superset of Calcite's rows.</param>
    /// <param name="Guarded">The type test alone, sent where the value has no bound.</param>
    /// <param name="Member">The member of a returned row holding <paramref name="Expression"/>'s value, which the reader
    /// rechecks; assigned when the statement is built, and <c>null</c> until then.</param>
    public sealed record CosmosOrderComparison(string Parameter, string Bound, string Operator, Metadata.CosmosOrderAnchor Anchor, Facts.JsonCharacterBand Outside,
        string Expression, string Exact, string Weakened, string Guarded, string? Member = null);

}
