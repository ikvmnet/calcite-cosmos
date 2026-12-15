using System;
using System.Threading;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// The census's hook into the sites that ask the rendering graph or the translator about an expression: inert unless a
    /// test arms it, which production never does, built as <see cref="CosmosRenderingCapture"/> is (<c>DESIGN.md</c>,
    /// <i>Differential testing</i>).
    /// </summary>
    internal static class CosmosOccurrenceCapture
    {

        /// <summary>The sites that tell the census, by the name it records them under.</summary>
        internal const string Filter = "filter", Translator = "translator", Aggregate = "aggregate", Sort = "sort", LookupJoin = "lookup join", Split = "split";

        /// <summary>The position the split tells a weakening it pushes at, with the condition of the filter it pushes it in.</summary>
        internal const string SplitWeakening = "weakening";

        static readonly AsyncLocal<ICosmosOccurrenceObserver?> Current = new();

        /// <summary>Whether any flow has armed the capture; once one has, a site also reads the flow's observer.</summary>
        internal static volatile bool Armed;

        /// <summary>Gets the observer this flow armed, if any.</summary>
        internal static ICosmosOccurrenceObserver? Observer => Current.Value;

        /// <summary>Tells an observer of every question the flow's sites ask until disposed.</summary>
        internal static IDisposable Arm(ICosmosOccurrenceObserver observer)
        {
            var arming = new Arming(Current.Value);
            Current.Value = observer;
            Armed = true;
            return arming;
        }

        /// <summary>Puts the flow's observer back as <see cref="Arm"/> found it.</summary>
        sealed class Arming(ICosmosOccurrenceObserver? was) : IDisposable
        {

            public void Dispose() => Current.Value = was;

        }

    }

}
