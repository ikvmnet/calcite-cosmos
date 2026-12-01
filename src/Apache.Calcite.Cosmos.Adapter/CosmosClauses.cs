using System;

namespace Apache.Calcite.Cosmos.Adapter
{

    /// <summary>
    /// The clauses a subtree has already written into the statement it is building.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A statement has one of each and Cosmos has no derived table to nest a second in, so what a
    /// subtree has written is what decides which operators may still be folded onto it. Derived on
    /// the same walk as the binding and for the same reason: a rule answering this some other way
    /// converts an operator the implementor then refuses — after the planner has chosen the plan,
    /// so the query fails rather than falling back — or, where the clauses merely reorder instead
    /// of colliding, one it renders into a statement that answers a different question.
    /// </para>
    /// <para>
    /// There is no member for <c>GROUP BY</c>. A grouping aggregate's output is computed and binds
    /// nothing, so the walk declines it and no subtree that binds at all can be carrying one; an
    /// aggregate that computes nothing is a <c>DISTINCT</c>, which has its own member.
    /// </para>
    /// </remarks>
    [Flags]
    public enum CosmosClauses
    {

        /// <summary>
        /// The subtree has written nothing; anything may still be folded onto it.
        /// </summary>
        None = 0,

        /// <summary>
        /// The <c>SELECT</c> list, written by a projection or by a <c>DISTINCT</c>.
        /// </summary>
        Projection = 1 << 0,

        /// <summary>
        /// <c>SELECT DISTINCT</c>, which de-duplicates what that <c>SELECT</c> constructs and so
        /// implies <see cref="Projection"/>.
        /// </summary>
        Distinct = 1 << 1,

        /// <summary>
        /// <c>ORDER BY</c>.
        /// </summary>
        OrderBy = 1 << 2,

        /// <summary>
        /// <c>OFFSET</c>/<c>LIMIT</c>, applied after <c>ORDER BY</c> and before nothing.
        /// </summary>
        RowLimit = 1 << 3,

        /// <summary>
        /// A <c>WHERE</c> that may hold a comparison of a path with a parameter whose exactness at the service the value
        /// decides: where it is no anchor, the reader sends a weaker comparison and keeps only the rows its conjunct
        /// keeps (<see cref="Sql.CosmosRecheck"/>). So the rows the service returns have to be the rows the
        /// <c>WHERE</c> filtered, one each, read by the converter: a grouping, a <c>DISTINCT</c>, a rank and a lookup
        /// cannot be folded onto it, and decline.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Read off the admissions.</b> Said where some conjunct the rendering graph admitted stands in a form holding an
        /// ordering over a parameter's anchor place, the one leaf the printer records for the reader
        /// (<see cref="Metadata.CosmosFilterStatement.Rechecks"/>), of the statement the filter sends, and of the condition as
        /// it is where that may be sent instead (<see cref="Metadata.CosmosFilterStatement.MayRecheck"/>). It is said of no
        /// comparison the plan proves exact for every value, so a consumer above such a filter folds; and it may be said of
        /// both statements where only one is sent, which declines a consumer the other would not have stopped and never
        /// folds one it would, the one way to err.
        /// </para>
        /// <para>
        /// <b>Where it is asked, and where it is enforced.</b> Each rule that folds a consumer onto the rows of a filter
        /// declines on it — the aggregate's, the rank's and the lookup join's — and the filter's own rule declines onto a
        /// <c>DISTINCT</c> for the same reason, asking the condition as written. Implementation enforces it once more,
        /// where breaking it would answer wrongly rather than fail: a program that would recheck the rows of a grouping,
        /// a <c>DISTINCT</c> or a rank throws (<c>CosmosImplementor.Build</c>), as does the converter over a lookup's
        /// statement. A new consumer of a filter's rows has to ask it too.
        /// </para>
        /// </remarks>
        Recheck = 1 << 4,

        /// <summary>
        /// A <c>WHERE</c>. A filter folded onto it is conjoined with it, so the service reads the filter's form of every
        /// document the <c>WHERE</c> excludes as well, where a failure fails the query: the filter's rule folds one only
        /// where its form is one S proved, whose agreement allows the service no failure on any cell of the scan, a
        /// set-aside one among them, and leaves any other in process (h15).
        /// </summary>
        Where = 1 << 5,

    }

}
