using System;
using System.Collections.Generic;

using org.apache.calcite.plan;
using org.apache.calcite.rel;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The nodes a planner chose, each as Volcano chose it, its inputs its sets: handed to each planner <c>Hook.PLANNER</c>
    /// runs on as its listener, which is how a statement planned through a connection is read without executing it. Volcano
    /// tells each chosen node but the root, then that it has chosen; the root is read off the planner's root set then.
    /// </summary>
    internal sealed class ChosenNodes : RelOptListener, java.util.function.Consumer
    {

        readonly List<RelNode> _nodes = [];

        /// <summary>Gets the nodes chosen, in the order chosen.</summary>
        public IReadOnlyList<RelNode> Nodes => _nodes;

        /// <summary>Forgets the nodes chosen, for the next statement.</summary>
        public void Clear() => _nodes.Clear();

        public void accept(object o)
        {
            if (o is RelOptPlanner planner)
                planner.addListener(this);
        }

        public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        public void relChosen(RelOptListener.RelChosenEvent e)
        {
            if (e.getRel() is RelNode node)
                _nodes.Add(node);
            else if (Root(e) is { } root)
                _nodes.Insert(0, root);
        }

        /// <summary>The root a planner chose, read off its root set once it says it has chosen; none where it holds none.</summary>
        public static RelNode? Root(RelOptListener.RelChosenEvent e) =>
            e.getSource() is RelOptPlanner planner && planner.getRoot() is org.apache.calcite.plan.volcano.RelSubset root ? root.getBest() : null;

        public void relEquivalenceFound(RelOptListener.RelEquivalenceEvent e) { }

        public void ruleAttempted(RelOptListener.RuleAttemptedEvent e) { }

        public void ruleProductionSucceeded(RelOptListener.RuleProductionEvent e) { }

        public void relDiscarded(RelOptListener.RelDiscardedEvent e) { }

    }

}
