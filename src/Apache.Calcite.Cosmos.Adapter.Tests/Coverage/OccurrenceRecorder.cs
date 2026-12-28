using System;
using System.Collections.Generic;

using Apache.Calcite.Cosmos.Adapter.Metadata;

using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The census's observer (<see cref="CosmosOccurrenceCapture"/>): every question a flow's sites ask the rendering graph
    /// or the translator about an expression, in the order asked, by the expression's digest.
    /// </summary>
    internal sealed class OccurrenceRecorder : ICosmosOccurrenceObserver
    {

        readonly List<OccurrenceHeard> _heard = [];

        /// <summary>Gets what was heard, in the order heard.</summary>
        public IReadOnlyList<OccurrenceHeard> Heard
        {
            get
            {
                lock (_heard)
                    return [.. _heard];
            }
        }

        /// <summary>Hands back what was heard and forgets it.</summary>
        public IReadOnlyList<OccurrenceHeard> Take()
        {
            lock (_heard)
            {
                var taken = _heard.ToArray();
                _heard.Clear();
                return taken;
            }
        }

        /// <summary>Tells this recorder every question the flow's sites ask until disposed.</summary>
        public IDisposable Arm() => CosmosOccurrenceCapture.Arm(this);

        public void Asked(string site, string position, RexNode node, string outcome, string? reason) => Add(new(site, position, node.toString(), OccurrenceCensus.Uncast(node), outcome, reason));

        public void Aggregated(string position, AggregateCall call, string outcome, string? reason) => Add(new(CosmosOccurrenceCapture.Aggregate, position, call.toString(), call.toString(), outcome, reason));

        void Add(OccurrenceHeard heard)
        {
            lock (_heard)
                _heard.Add(heard);
        }

    }

}
