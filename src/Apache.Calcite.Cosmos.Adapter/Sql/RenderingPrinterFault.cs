using System;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// A fault planted in <see cref="RenderingPrinter"/> by <see cref="RenderingPrinterFaults"/>, each one a way a writer of
    /// S's forms could send other than what S chose, which the round trip with the reader must catch (spec g13, line 17);
    /// and M40, planted in the reader that rechecks what the printer recorded (3B).
    /// </summary>
    [Flags]
    internal enum RenderingPrinterFault
    {

        None = 0,

        /// <summary>An <c>OR</c> that is a member of an <c>AND</c> written without its parentheses, so <c>AND</c> takes its first member.</summary>
        M12 = 1 << 0,

        /// <summary>A junction's last member left out.</summary>
        M13 = 1 << 1,

        /// <summary>A <c>NOT</c> over a comparison written without the comparison's parentheses, so it negates the path.</summary>
        M14 = 1 << 2,

        /// <summary>Parameters bound out of order: each comparison of a junction, and each point of an <c>IN</c>, named with its neighbour's value.</summary>
        M15 = 1 << 3,

        /// <summary>A property name spelled wrongly: its first letter in upper case, which the service, case-sensitive, reads as another property.</summary>
        M16 = 1 << 4,

        /// <summary>A window's start sent as the service's own base: <c>SUBSTRING</c> counted from 0 where SQL counts from 1, so it reads one unit on (spec h13, line 17).</summary>
        M30 = 1 << 5,

        /// <summary>A parameter's value slot bound without its held length, so a value its type cuts is sent whole (3B, line 17).</summary>
        M34 = 1 << 6,

        /// <summary>A parameter's null test bound as its value slot rather than its presence, and its value slot left unspelled under a stored spelling (3B, line 17).</summary>
        M35 = 1 << 7,

        /// <summary>An anchored ordering answered from the service in its conjunct's recheck, rather than compared in process (3B, line 17).</summary>
        M36 = 1 << 8,

        /// <summary>An anchored ordering's bound written on the wrong side: the upper bound for a greater-than, the lower for a less-than (3B, line 17).</summary>
        M37 = 1 << 9,

        /// <summary>A conjunct S admitted recorded to be sent as <c>true</c> in place of a value no target can be sent, with no recheck beside it (3B, line 17).</summary>
        M38 = 1 << 10,

        /// <summary>The reader's: a row compared with the value as System.Text.Json writes it rather than with the string bound, a lone surrogate as U+FFFD (3B, line 17).</summary>
        M40 = 1 << 11,

        /// <summary>M36's second part: a member the service answers dropped from its junction in a conjunct's recheck (3B, line 17).</summary>
        M36b = 1 << 12,

        /// <summary>M36's third part: a member the service answers rechecked as a comparison the reader makes, the last one recorded before it (3B, line 17).</summary>
        M36c = 1 << 13,

        /// <summary>M38's second part: a conjunct's fallback naming, in place of each value slot it may drop, the first value slot the conjunct wrote (3B, line 17).</summary>
        M38b = 1 << 14,

    }

}
