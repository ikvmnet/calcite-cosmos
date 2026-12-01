using System.Collections.Generic;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;

using java.util.function;

using org.apache.calcite.plan;
using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Rel.Convert
{

    /// <summary>
    /// Converts a <see cref="Filter"/> to a <see cref="CosmosFilter"/>.
    /// </summary>
    /// <remarks>
    /// The rule declines any filter whose condition has no Cosmos equivalent, so that an
    /// untranslatable predicate is evaluated in-process rather than failing during
    /// implementation.
    /// </remarks>
    public class CosmosFilterRule : CosmosConverterRule
    {

        /// <summary>
        /// Returns the condition this rule would push: the caller's, with whatever the container
        /// declares already lowered into it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A comparison against a type Cosmos has no equivalent for renders as nothing and takes the
        /// whole predicate with it. Where the container's declared facts say the stored form makes a
        /// string comparison mean the same thing, the lowered form is what both the legality test and
        /// the conversion see, so the rest of the rule needs no knowledge of any of it.
        /// </para>
        /// <para>
        /// <b>The planning form</b> (<see cref="CosmosFactRewriter.Planned"/>): nothing the declaration alone decides
        /// reaches the node, where Calcite reads it. A conjunct the facts graph reads exactly is deleted where the
        /// siblings it reads exactly imply it, and an arm never read and a WHERE that keeps nothing are made <c>FALSE</c>,
        /// only in the text sent (<see cref="CosmosFilter.Implement"/>).
        /// </para>
        /// </remarks>
        static RexNode Pushed(CosmosConvention convention, Filter filter, IReadOnlyList<CosmosPath?> fields, IReadOnlyList<CosmosReading>? readings) =>
            CosmosFactRewriter.Planned(
                filter.getCondition(), fields, convention.Container, CosmosImplementor.DefaultRootAlias, filter.getCluster().getRexBuilder(), readings);

        /// <summary>
        /// Determines whether a filter's condition can be rendered as Cosmos SQL.
        /// </summary>
        /// <remarks>
        /// Translation is attempted against a throwaway parameter list, using the binding derived by
        /// walking the input, which also reports what that subtree has already written. Deriving the
        /// binding from the row type instead would read alias names as document properties above a
        /// projection, and answer for paths the container does not have. The same walk reports how
        /// each field is read, which is what tells a view's text column from the path it binds to;
        /// without it a comparison over the column pushed as the raw comparison the accessor's own
        /// spelling is declined for (#83).
        /// </remarks>
        internal static bool IsTranslatable(CosmosConvention convention, Filter filter)
        {
            // Only a filter over this convention's own container, which is the declaration its condition is
            // rewritten and rendered under (CosmosConvention.Owns).
            if (CosmosImplementor.TryBindOutput(filter.getInput(), out var fields, out var readings, out _, out var written, out var container) == false
                || convention.Owns(container) == false)
                return false;

            // WHERE is evaluated before OFFSET/LIMIT, so onto a subtree that has taken a page this
            // filter would render into a statement that filters the container and pages the result,
            // where the plan asked for the page to be filtered. Implementation refuses it; deciding
            // here is what leaves the filter in process instead of failing the query.
            if ((written & CosmosClauses.RowLimit) != 0)
                return false;

            // Onto a DISTINCT, a comparison a parameter's value decides would leave the reader nothing to recheck: the
            // rows it returns are the DISTINCT's values, and the member a recheck reads would change what is
            // de-duplicated (CosmosClauses.Recheck). Asked of the condition as written and of its rendering form, as the
            // walk above it asks (CosmosFilterStatement.Rechecks).
            if ((written & CosmosClauses.Distinct) != 0 && CosmosFilterStatement.MayRecheck(filter.getCondition(), fields, readings, container, filter.getCluster().getRexBuilder()))
                return false;

            // Whole where every conjunct renders from the stratum before the one that admitted it:
            // what its siblings applied beside it establish, and never what it does itself. So a
            // conjunct may lean on another that reaches the service with it, to any depth, and no
            // conjunct certifies itself (#117). The same strata render it at implementation.
            var rexBuilder = filter.getCluster().getRexBuilder();
            var pushed = Pushed(convention, filter, fields, readings);
            var statement = CosmosFilterStatement.Of(pushed, fields, readings, convention.Container, rexBuilder);

            // Onto a WHERE it is conjoined with it, and the service reads its form of the documents that WHERE excludes as
            // well: folded only where that form never fails there (CosmosClauses.Where).
            var onto = (written & CosmosClauses.Where) != 0;
            if (statement.Renders == false || onto && statement.FailureFree == false)
                return false;

            // What is sent is admitted here as well, so that implementation renders strata a rule admitted: the rendering
            // form, the same node each time it is asked, which CosmosFilter.Sent asks the same of.
            var sent = CosmosFactRewriter.Rewrite(pushed, fields, convention.Container, CosmosImplementor.DefaultRootAlias, rexBuilder, readings);
            if (ReferenceEquals(sent, pushed) == false && (sent is RexLiteral literal && literal.isAlwaysTrue()) == false)
            {
                var rendered = CosmosFilterStatement.Of(sent, fields, readings, convention.Container, rexBuilder);
                _ = rendered.Renders && (onto == false || rendered.FailureFree);
            }

            return true;
        }

        /// <summary>
        /// Creates a rule instance bound to the specified convention.
        /// </summary>
        /// <param name="convention">The Cosmos convention this rule targets.</param>
        /// <returns>A configured rule.</returns>
        public static CosmosFilterRule Create(CosmosConvention convention)
        {
            var rule = (CosmosFilterRule)Config.INSTANCE
                .withConversion(typeof(Filter), new DelegatePredicate<Filter>(f => IsTranslatable(convention, f)), Convention.NONE, convention, "CosmosFilterRule")
                .withRuleFactory(new DelegateFunction<Config, CosmosFilterRule>(c => new CosmosFilterRule(c)))
                .toRule(typeof(CosmosFilterRule));

            // A rule is created per convention, and conversion needs the container the same way the
            // legality test does; the out trait carries it, but not without a cast at every use.
            rule._convention = convention;
            return rule;
        }

        CosmosConvention? _convention;

        /// <summary>
        /// Initializes a new instance using the supplied rule configuration.
        /// </summary>
        /// <param name="config">The rule configuration produced by <see cref="Create"/>.</param>
        public CosmosFilterRule(Config config) :
            base(config)
        {

        }

        /// <inheritdoc />
        public override RelNode convert(RelNode rel)
        {
            var filter = (Filter)rel;

            // The converted filter carries the lowered condition, which is what puts a plain equality
            // where the rest of the adapter can already use it: the translator renders it, and
            // CosmosPartitionKeyExtractor recovers a partition key from it.
            var condition = _convention is CosmosConvention convention && CosmosImplementor.TryBindOutput(filter.getInput(), out var fields, out var readings, out _)
                ? Pushed(convention, filter, fields, readings)
                : filter.getCondition();

            return new CosmosFilter(
                filter.getCluster(),
                filter.getTraitSet().replace(@out),
                convert(filter.getInput(), filter.getInput().getTraitSet().replace(@out)),
                condition);
        }

    }

}
