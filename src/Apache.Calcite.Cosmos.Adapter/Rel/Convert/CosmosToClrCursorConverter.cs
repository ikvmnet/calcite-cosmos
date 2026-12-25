using System;
using System.Linq.Expressions;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Sql;

using Apache.Calcite.Extensions.Adapter.Cursor;

using org.apache.calcite.plan;
using org.apache.calcite.rel;
using org.apache.calcite.rel.convert;
using org.apache.calcite.rel.metadata;

namespace Apache.Calcite.Cosmos.Adapter.Rel.Convert
{

    /// <summary>
    /// Relational operator that converts a tree of <see cref="CosmosConvention"/> nodes into a
    /// <see cref="ClrCursorConvention"/> result by executing the generated Cosmos SQL against the
    /// container.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The only way out of the Cosmos convention, and the point at which a pushed-down subtree stops being
    /// a statement and becomes rows. Everything below it contributed to one Cosmos SQL statement; this
    /// renders that statement, executes it, and reads the JSON value each row arrives as into the row the
    /// plan above expects. It leads into <see cref="ClrCursorConvention"/> and nowhere else; any other
    /// convention is reached higher in the plan, by converters that are not the adapter's.
    /// </para>
    /// <para>
    /// <b>A cursor is what a Cosmos statement already is.</b> The SDK hands results back a page at a time,
    /// each fetched by awaiting <c>FeedIterator.ReadNextAsync</c> with a token, and a cursor advances with
    /// a token of its own on every read. So the advance that runs out of a page is the one whose token
    /// cancels the next page's request — where a sequence took a token once, at
    /// <c>GetAsyncEnumerator</c>, and a reader's per-call token had nowhere to go.
    /// </para>
    /// <para>
    /// <b>The synchronous body blocks, and now per page rather than per row.</b> The v3 SDK exposes no
    /// synchronous data-plane API, so <see cref="Implement"/> opens by waiting for the first page, and a
    /// synchronous <c>Read</c> waits where it has to fetch another. A value already in a page is reached
    /// without waiting. Under the sequence convention the synchronous side was a bridge over the awaiting
    /// one and blocked a thread for every row; here the blocking is where the round trips are, in
    /// <see cref="CosmosCursors"/>, and nowhere else.
    /// </para>
    /// <para>
    /// Rendering the statement, resolving the partition key and building the row builder all happen here,
    /// once, while the statement is prepared. Only the cursor and the row builder are on the per-row
    /// path.
    /// </para>
    /// </remarks>
    public class CosmosToClrCursorConverter : ConverterImpl, ClrCursorRel
    {

        static readonly System.Reflection.MethodInfo OpenMethod = typeof(CosmosCursors).GetMethod(nameof(CosmosCursors.Open))
            ?? throw new InvalidOperationException($"'{nameof(CosmosCursors.Open)}' is missing from {nameof(CosmosCursors)}.");

        static readonly System.Reflection.MethodInfo OpenAsyncMethod = typeof(CosmosCursors).GetMethod(nameof(CosmosCursors.OpenAsync))
            ?? throw new InvalidOperationException($"'{nameof(CosmosCursors.OpenAsync)}' is missing from {nameof(CosmosCursors)}.");

        /// <summary>
        /// Initializes a new instance.
        /// </summary>
        /// <param name="cluster">The planner cluster.</param>
        /// <param name="traits">The trait set, which must carry the cursor convention.</param>
        /// <param name="input">The Cosmos subtree being converted.</param>
        public CosmosToClrCursorConverter(RelOptCluster cluster, RelTraitSet traits, RelNode input) :
            base(cluster, ConventionTraitDef.INSTANCE, traits, input)
        {

        }

        /// <inheritdoc />
        public override RelNode copy(RelTraitSet traitSet, java.util.List inputs)
        {
            return new CosmosToClrCursorConverter(getCluster(), traitSet, (RelNode)sole(inputs));
        }

        /// <inheritdoc />
        /// <remarks>
        /// A statement answered without being sent (<see cref="CosmosQuery.SendsNothing"/>) says so in an explained plan,
        /// <c>sends=[nothing]</c>, and nowhere else: never in the digest the planner tells two expressions apart by, which
        /// would make a node that sends nothing another relation.
        /// </remarks>
        public override RelWriter explainTerms(RelWriter pw)
        {
            return base.explainTerms(pw)
                .itemIf("sends", "nothing", CosmosConverters.ExplainsRequests(pw) && CosmosConverters.SendsNothing(getInput(), getCluster().getRexBuilder()));
        }

        /// <inheritdoc />
        /// <remarks>
        /// <para>
        /// <b>This node is the wire, so what it costs is how much crosses it.</b> Until that was
        /// priced the cost was rows alone, and a projection pushed below this node reduced nothing the
        /// model could measure while adding the node that pushed it — so a mixed projection was always
        /// cheaper left whole and in process, and <see cref="CosmosProjectSplitRule"/> produced a plan
        /// the planner then discarded every time (#125).
        /// </para>
        /// <para>
        /// <b>Width is values, not columns, and the whole difference is the document.</b> The
        /// <c>DOC</c> column carries an entire item where every other column carries a value, and
        /// counting both as one made pushing a projection <em>cost</em> rather than save. After field
        /// trimming that is the ordinary case and not a corner: the trimmer leaves a projection of
        /// <c>DOC</c> alone above the scan, so the subtree this node converts is one column wide
        /// already, and pushing the query's real projection widens it to as many columns as the
        /// query selects. Counted, that charged back exactly what the projection saved, the two
        /// plans tied on rows — which is the only component <c>VolcanoCost</c> compares — and a
        /// two-column query read the container whole (#145).
        /// </para>
        /// <para>
        /// <b>So the document is weighed rather than counted</b>, by the container's average document
        /// size where that has been measured and by <see cref="MinimumDocumentWidth"/> where it has
        /// not. <c>getAverageRowSize</c> is the metadata that would answer this properly, and it was
        /// tried first: measured over these plans it answers <c>null</c> at every node, scan and
        /// projection alike, so asking for it and quietly falling back would have described a
        /// mechanism that never ran. A <c>RelMdSize</c> handler for the Cosmos nodes is what would
        /// make it answer, and is still the larger piece of work this stands in for.
        /// </para>
        /// </remarks>
        public override RelOptCost computeSelfCost(RelOptPlanner planner, RelMetadataQuery mq)
        {
            var cost = base.computeSelfCost(planner, mq);
            if (cost == null)
                return null!;

            return cost.multiplyBy(ClrCursorConvention.CostMultiplier * Math.Max(1d, Width(getInput())));
        }

        /// <summary>
        /// What one projected value is taken to weigh, in bytes.
        /// </summary>
        /// <remarks>
        /// A guess, and deliberately a generous one: a UUID rendered as JSON is 38 bytes and a
        /// timestamp 26, so 64 over-states a value and therefore under-states how many values a
        /// document is worth. That is the harmless direction — the ratio only ever argues for
        /// projecting, so under-stating it can leave a projection unpushed and can never push one
        /// that should not be.
        /// </remarks>
        public const double BytesPerValue = 64d;

        /// <summary>
        /// The fewest values the document column is ever worth.
        /// </summary>
        /// <remarks>
        /// The half that needs no measurement, which is what makes it the half that works on a
        /// container nobody has asked for statistics — and that container is the common case, since
        /// the statistics are read only where the account will answer for them. The service generates
        /// <c>id</c>, <c>_rid</c>, <c>_self</c>, <c>_etag</c>, <c>_attachments</c> and <c>_ts</c> on
        /// every item and returns them with it, so a statement selecting the document returns six
        /// values before anything the document itself holds, while one projecting two paths returns
        /// two.
        /// </remarks>
        public const double MinimumDocumentWidth = 6d;

        /// <summary>
        /// Returns how many values a row of the converted subtree is worth.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Read off what crosses this node, the converted subtree's row: a subtree that has pushed a
        /// projection presents the projected columns here, and one that has not presents the document.
        /// Which column <em>is</em> the document is read off what the subtree binds
        /// (<see cref="CosmosImplementor.TryBindOutput(RelNode?, out System.Collections.Generic.IReadOnlyList{CosmosPath?}, out System.Collections.Generic.IReadOnlyList{CosmosReading}, out CosmosClauses)"/>),
        /// the readings implementation reads the row by: a column passed straight through from the
        /// document column is read as JSON under any name, and a column computed is a value whatever it
        /// is called. A subtree the walk does not bind is read by its row type, as the scan's is
        /// (<see cref="CosmosImplementor.BindReadings"/>).
        /// </para>
        /// <para>
        /// <b>It was the column's name, and an alias fooled it.</b> A projection
        /// <see cref="CosmosProjectSplitRule"/> pushes names its columns <c>$f0</c>, <c>$f1</c>, so the
        /// document under another name was weighed as one value: over a view carrying the document
        /// beside a column Calcite computes, a plan reading the document whole tied with one reading the
        /// path a condition kept in process needs, and was narrower than one reading two, and it was
        /// taken.
        /// </para>
        /// </remarks>
        /// <param name="input">The subtree being converted.</param>
        /// <returns>The width, in values.</returns>
        static double Width(RelNode input)
        {
            var container = input.getConvention() is CosmosConvention convention ? convention.Container : null;
            var document = Metadata.CosmosRequestUnitModel.AverageDocumentSizeInBytes(container);
            var documentWidth = Math.Max(MinimumDocumentWidth, document / BytesPerValue);

            var readings = CosmosImplementor.TryBindOutput(input, out _, out var bound, out _) ? bound : CosmosImplementor.BindReadings(input.getRowType());
            var width = 0d;

            for (var i = 0; i < input.getRowType().getFieldCount(); i++)
                width += i < readings.Count && readings[i] == CosmosReading.Json ? documentWidth : 1d;

            return width;
        }

        /// <inheritdoc />
        /// <remarks>
        /// Opens by waiting for the first page, for the reason the type's own remarks give: there is no
        /// synchronous read to write. The cursor it opens blocks again only where a later page has to be
        /// fetched.
        /// </remarks>
        public ClrCursorResult Implement(ClrCursorRelImplementor implementor, ClrCursorPrefer pref)
        {
            var (physType, query, rowBuilder) = Prepare(implementor, pref);

            return implementor.Result(physType,
                Expression.Call(null,
                    OpenMethod.MakeGenericMethod(physType.RowType),
                    CosmosConverters.ExecutorExpression(getInput(), implementor.Root),
                    implementor.Root,
                    Expression.Constant(query),
                    rowBuilder));
        }

        /// <inheritdoc />
        public ClrCursorAsyncResult ImplementAsync(ClrCursorRelImplementor implementor, ClrCursorPrefer pref)
        {
            var (physType, query, rowBuilder) = Prepare(implementor, pref);

            // The open ends in the implementor's token, as every awaiting open does. It is the open's
            // token and the first page's; every later page is fetched under the token of the advance
            // that needs it, which is the cursor's to carry and not the plan's.
            return implementor.ResultAsync(physType,
                Expression.Call(null,
                    OpenAsyncMethod.MakeGenericMethod(physType.RowType),
                    CosmosConverters.ExecutorExpression(getInput(), implementor.Root),
                    implementor.Root,
                    Expression.Constant(query),
                    rowBuilder,
                    implementor.CancellationToken));
        }

        /// <summary>
        /// Renders the statement and builds the row builder, which both bodies do identically: nothing
        /// about either is about how the cursor is opened.
        /// </summary>
        (ClrPhysType PhysType, CosmosQuery Query, LambdaExpression RowBuilder) Prepare(ClrCursorRelImplementor implementor, ClrCursorPrefer pref)
        {
            var input = getInput();

            var physType = ClrPhysTypeImpl.Of(implementor.TypeFactory, getRowType(), pref.PreferArray());
            var roundingMode = implementor.TypeFactory.getTypeSystem().roundingMode();

            var (query, fields, readings, rendered) = CosmosConverters.GenerateQuery(input, implementor.RexBuilder);

            // A point read — one, or a batch of many — returns documents rather than the object the
            // statement constructs, so the two paths need different row builders; and the read needs
            // every output field to be a path the projection rendered as itself and the query reads
            // as its declared type, which only this knows. Where one is not, the read is withdrawn
            // and the statement is executed as the query it already is.
            var rowBuilder = query.PointReadId is null && query.PointReadIds is null
                ? null
                : CosmosConverters.DocumentRowBuilder(physType, getRowType(), roundingMode, fields, readings, rendered);

            if ((query.PointReadId is not null || query.PointReadIds is not null) && rowBuilder is null)
                query = query with { PointReadId = null, PointReadIds = null };

            rowBuilder ??= CosmosConverters.RowBuilder(physType, getRowType(), roundingMode, readings, fields);

            CosmosConverters.AnnounceQueryPlan(implementor, this, query.Sql);

            return (physType, query, rowBuilder);
        }

    }

}
