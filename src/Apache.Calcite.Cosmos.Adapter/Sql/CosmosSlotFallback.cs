using System.Collections.Generic;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// A conjunct of a <c>WHERE</c> naming a character parameter's value slot that a value no target can be sent would
    /// otherwise fail: its text, the slots whose value sends it as <see cref="Replacement"/> in its place, and how the reader
    /// rechecks it there, where it can (3B, <c>DESIGN.md</c>, <i>The printer writes a parameter</i>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why.</b> The SDK's encoder refuses a string holding a lone surrogate while it writes the statement, on every
    /// target (<c>Service.LoneSurrogateParameterIsNeverSent</c>), where Calcite compares one by unit. A conjunct that
    /// cannot do without such a slot is sent as <c>true</c>, which keeps every document and needs no proof, and where the
    /// rendering graph admitted it, rechecked whole by the reader against the value bound (<see cref="Recheck"/>); a pushed
    /// weakening is rechecked by Calcite's own filter above, which holds the conjunct it weakens, so it carries none.
    /// </para>
    /// <para>
    /// <b>Kept apart from the comparisons.</b> The parameter list keeps the entries beside its comparisons and never among
    /// them (<see cref="CosmosParameterList.Fallbacks"/>): an entry asks nothing of a statement that is sent as it is
    /// written, which is every one whose values can be sent, so it adds no program, member or recheck to it. An anchored
    /// comparison's value slot is none of <see cref="Slots"/>: a value no target is sent holds a band the anchor leaves out,
    /// and is sent only its bound (<see cref="CosmosOrderComparison"/>).
    /// </para>
    /// </remarks>
    /// <param name="Text">The conjunct as the <c>WHERE</c> carries it.</param>
    /// <param name="Slots">The value slots, by name, whose value no target can be sent sends <paramref name="Replacement"/> in
    /// the conjunct's place: each comparison's that <c>AND</c> and <c>OR</c> alone lead to, and in a pushed weakening every
    /// one's.</param>
    /// <param name="Replacement">What is sent in its place: <c>true</c>.</param>
    /// <param name="Recheck">The conjunct as the reader rechecks it, for one the rendering graph admitted: each of those
    /// comparisons compared, and a comparison beneath a <c>NOT</c> or in a <c>CASE</c> answered with what it stands in;
    /// <c>null</c> for a pushed weakening.</param>
    /// <param name="Comparisons">The comparisons <paramref name="Recheck"/> names by their index here, each the reader's to
    /// make in process; none where it is <c>null</c>.</param>
    public sealed record CosmosSlotFallback(string Text, IReadOnlyList<string> Slots, string Replacement, CosmosRecheck? Recheck, IReadOnlyList<CosmosOrderComparison> Comparisons);

}
