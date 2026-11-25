using System.Collections.Generic;

using Apache.Calcite.Cosmos.Adapter.Sql;

namespace Apache.Calcite.Cosmos.Adapter
{

    /// <summary>
    /// A rendered Cosmos SQL statement together with the values bound to its parameters.
    /// </summary>
    /// <param name="Sql">The statement text.</param>
    /// <param name="Parameters">The bound parameter values.</param>
    /// <param name="PartitionKeyValues">
    /// The leading partition key values the predicate pinned, outermost first, or <c>null</c> where it
    /// pinned none. Supplying them restricts execution to the partitions holding that prefix instead of
    /// fanning out across every one — a complete key reaches a single logical partition, and a prefix of
    /// a hierarchical key reaches the subset under it. Either way it routes and does not filter.
    /// </param>
    /// <param name="PartitionKeyIsComplete">
    /// Whether <paramref name="PartitionKeyValues"/> covers every declared path. A prefix routes but
    /// does not identify a document, so a point read requires this and a query does not.
    /// </param>
    /// <param name="MaxItemCount">
    /// The most rows the statement can return, when the statement says so, otherwise <c>null</c>.
    /// <para>
    /// A page size rather than a limit: it caps how many rows a single round trip brings back and
    /// cannot change which rows the query yields. Without it a statement ending in <c>LIMIT 5</c>
    /// still fetches a full default page, and pays for the rows it then discards.
    /// </para>
    /// </param>
    /// <param name="PointReadId">
    /// The <c>id</c> to read directly when the statement is exactly a lookup by <c>id</c> and a
    /// complete partition key, otherwise <c>null</c>.
    /// <para>
    /// A point read costs about 1 RU where the same fetch as a query costs 2.3 at best and goes through
    /// the query engine. It applies no predicate and returns the document rather than a projection, so
    /// it is offered only where the statement asks for nothing a read cannot answer — a
    /// <c>DISTINCT</c>, an ordering, a page, a grouping, an aggregate, a traversal, or a conjunct
    /// the pinning filter did not write; see <see cref="CosmosImplementor.Build"/>, and
    /// <c>CosmosPartitionKeyExtractor.TryExtractPointRead</c> for the predicate condition.
    /// </para>
    /// </param>
    /// <param name="PointReadIds">
    /// The distinct <c>id</c>s to read as a batch of point reads when the statement is exactly a
    /// lookup by a set of <c>id</c>s and a complete partition key, otherwise <c>null</c>.
    /// <para>
    /// <c>ReadManyItemsAsync</c> is charged as point reads and, like one, applies no predicate and
    /// returns documents rather than a projection — so the same conditions gate it, one level up.
    /// Never set together with <see cref="PointReadId"/>.
    /// </para>
    /// </param>
    /// <param name="Order">
    /// What the reader does to complete a proof the plan could not, or <c>null</c> where every order the statement asks of
    /// the service is proved and its rows are read as they come.
    /// <para>
    /// Set where a sort, an extreme or a comparison against a parameter is
    /// <see cref="Metadata.CosmosOrderVerdictKind.Anchored"/>: see <see cref="CosmosOrderProgram"/>. Never set together
    /// with <see cref="PointReadId"/> or <see cref="PointReadIds"/>, a statement that orders, aggregates or compares
    /// against a parameter not being a lookup.
    /// </para>
    /// </param>
    /// <param name="Stored">
    /// The parameters whose string value is sent in the stored spelling of the statement's target when it is bound, or
    /// <c>null</c> for none: <see cref="CosmosParameterList.Stored"/>, which only the emulator's statements name.
    /// </param>
    /// <param name="SendsNothing">
    /// Whether the statement is answered without being sent: its <c>WHERE</c> keeps no document the declaration admits and
    /// fails on none, which the facts graph decided when the plan was implemented, for every value its parameters may be
    /// bound to; so the service would answer no document, and the statement no row. Its reader, the ordered program and a
    /// lookup's batches open nothing, and nothing is bound. See <see cref="CosmosImplementor.Build"/>.
    /// </param>
    /// <param name="Fallbacks">
    /// The conjuncts of the <c>WHERE</c> that a value no target can be sent would otherwise fail, each with the slots that
    /// send <c>true</c> in its place and, where the plan admitted it, how the reader rechecks it
    /// (<see cref="CosmosSlotFallback"/>); or <c>null</c> for none. A statement whose values can all be sent is sent as it
    /// is written, and they ask nothing of it.
    /// </param>
    /// <param name="Fallback">
    /// What the reader reads where an entry of <paramref name="Fallbacks"/> that carries a recheck applies, or <c>null</c>
    /// where none does: <see cref="Order"/>'s program, or one with no check of its own where the statement carries none,
    /// whose <see cref="CosmosOrderProgram.Unpaged"/> is the fallback statement, the statement without its page selecting
    /// the members the entries' rechecks read too, written when the plan is built and sent only when a value needs it.
    /// </param>
    /// <param name="Deferred">
    /// The parameters whose bound value cannot be sent but which the statement can do without, by name, each with the name
    /// the execution bound its value under: an anchored comparison's value slot, which its weakened form does not name,
    /// and a slot an entry of <paramref name="Fallbacks"/> names. <see cref="Client.CosmosQueries.Bind"/> leaves them, and a
    /// statement issued that names one fails by name (<c>CosmosQueries.Issued</c>); <c>null</c> for none.
    /// </param>
    /// <param name="Unsent">
    /// The parameters the plan reads and the text leaves out, a conjunct its siblings imply taking one with it, or <c>null</c>
    /// for none. Calcite's plan converts each to its type over each row that reaches its reading, so
    /// <see cref="Client.CosmosQueries.Bind"/> converts it too, and sends nothing for it: a value Calcite cannot convert fails
    /// the statement as one the text names does.
    /// </param>
    public readonly record struct CosmosQuery(string Sql, IReadOnlyList<CosmosParameter> Parameters, IReadOnlyList<object?>? PartitionKeyValues = null, int? MaxItemCount = null, string? PointReadId = null, bool PartitionKeyIsComplete = false, IReadOnlyList<string>? PointReadIds = null, CosmosOrderProgram? Order = null, IReadOnlyList<string>? Stored = null, bool SendsNothing = false,
        IReadOnlyList<CosmosSlotFallback>? Fallbacks = null, CosmosOrderProgram? Fallback = null, IReadOnlyDictionary<string, string>? Deferred = null, IReadOnlyList<CosmosDynamicValue>? Unsent = null);

}
