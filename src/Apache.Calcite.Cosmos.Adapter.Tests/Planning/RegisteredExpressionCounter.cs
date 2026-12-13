using System;

using org.apache.calcite.plan;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning
{

    /// <summary>
    /// Counts the logical expressions a planner registers while it plans a statement (A2), and is handed to each planner
    /// <c>Hook.PLANNER</c> runs on as its listener: a connection's prepare runs it on the planner it makes, and so does
    /// <see cref="EndToEnd.Corpus.PlannerHarness.CreatePlanner"/>.
    /// </summary>
    internal sealed class RegisteredExpressionCounter : RelOptListener, java.util.function.Consumer
    {

        /// <summary>Gets how many logical expressions were registered.</summary>
        public int Registered { get; private set; }

        public void accept(object o)
        {
            if (o is RelOptPlanner planner)
                planner.addListener(this);
        }

        public java.util.function.Consumer andThen(java.util.function.Consumer after) => throw new NotSupportedException();

        public void relEquivalenceFound(RelOptListener.RelEquivalenceEvent e)
        {
            if (e.isPhysical() == false)
                Registered++;
        }

        public void ruleAttempted(RelOptListener.RuleAttemptedEvent e) { }

        public void ruleProductionSucceeded(RelOptListener.RuleProductionEvent e) { }

        public void relDiscarded(RelOptListener.RelDiscardedEvent e) { }

        public void relChosen(RelOptListener.RelChosenEvent e) { }

    }

}
