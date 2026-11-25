using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;

using org.apache.calcite.plan;
using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Rel
{

    /// <summary>
    /// The parameters Calcite's own plan of a subtree reads, which a statement whose text leaves one out still converts
    /// (<see cref="CosmosQuery.Unsent"/>).
    /// </summary>
    /// <remarks>
    /// What Calcite's plan reads is what it evaluates, and it evaluates a stack of filters and projections as one
    /// <c>Calc</c>: their programs merged (<c>CalcMergeRule</c>), and simplified when the <c>Calc</c> is implemented
    /// (<c>EnumerableCalc.implement</c>), which may take a parameter out too, from the predicates the metadata query pulls
    /// up from its input. In Calcite's own plan that input is the scan, or a page over another <c>Calc</c>, of neither of
    /// which a predicate is pulled up, <c>RelMdPredicates</c> reading none of a <c>Calc</c>; the adapter's nodes beneath
    /// the stack are its own, a filter among them. So Calcite's own merge and simplifier are asked, over the expressions the
    /// nodes hold, with no predicate, and only where the text leaves a parameter out: no metadata query is read, which a
    /// plan implemented on a thread its cluster was not made on has none of. It reads the plan's expressions, and says
    /// nothing of a document: which rows reach a parameter's reading is not asked, as it is not of one the text names.
    /// </remarks>
    internal static class CosmosCalcParameters
    {

        /// <summary>
        /// Returns the slot of each parameter Calcite's plan of a subtree reads but those already bound.
        /// </summary>
        /// <param name="root">The subtree.</param>
        /// <param name="bound">The ordinals a slot of the statement binds the value of.</param>
        /// <returns>The slots, in the order of their ordinals.</returns>
        internal static IReadOnlyList<CosmosDynamicValue> Of(RelNode root, IReadOnlySet<long> bound)
        {
            var unbound = new SortedDictionary<long, CosmosDynamicValue>();
            if (Holds(root, bound))
                Collect(root, bound, unbound);

            return unbound.Values.ToList();
        }

        static bool Holds(RelNode node, IReadOnlySet<long> bound) =>
            Expressions(node).Any(e => CosmosParameterSlots.In(e).Keys.Any(o => bound.Contains(o) == false))
            || Inputs(node).Any(i => Holds(i, bound));

        static void Collect(RelNode node, IReadOnlySet<long> bound, SortedDictionary<long, CosmosDynamicValue> unbound)
        {
            var rexBuilder = node.getCluster().getRexBuilder();
            RexProgram? program = null;
            while (node is Filter or Project)
            {
                var input = node.getInput(0);
                var (from, to) = (input.getRowType(), node.getRowType());
                var own = node is Filter filter
                    ? RexProgram.create(from, rexBuilder.identityProjects(from), filter.getCondition(), to, rexBuilder)
                    : RexProgram.create(from, ((Project)node).getProjects(), null, to, rexBuilder);
                program = program is null ? own : RexProgramBuilder.mergePrograms(program, own, rexBuilder, true);
                node = input;
            }

            if (program is not null)
            {
                var evaluated = program.normalize(rexBuilder, new RexSimplify(rexBuilder, RelOptPredicateList.EMPTY, RexUtil.EXECUTOR));
                var read = Enumerable.Range(0, evaluated.getProjectList().size())
                    .Select(i => (RexLocalRef?)evaluated.getProjectList().get(i))
                    .Append(evaluated.getCondition())
                    .OfType<RexLocalRef>()
                    .SelectMany(e => CosmosParameterSlots.In(evaluated.expandLocalRef(e)));
                foreach (var (ordinal, slot) in read)
                    if (bound.Contains(ordinal) == false)
                        unbound.TryAdd(ordinal, slot);
            }

            foreach (var input in Inputs(node))
                Collect(input, bound, unbound);
        }

        static IEnumerable<RexNode> Expressions(RelNode node) => node switch
        {
            Filter filter => [filter.getCondition()],
            Project project => Enumerable.Range(0, project.getProjects().size()).Select(i => (RexNode)project.getProjects().get(i)),
            _ => [],
        };

        static IEnumerable<RelNode> Inputs(RelNode node) =>
            Enumerable.Range(0, node.getInputs().size()).Select(i => (RelNode)node.getInputs().get(i));

    }

}
