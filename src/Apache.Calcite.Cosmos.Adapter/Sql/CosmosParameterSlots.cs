using System.Collections.Generic;

using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// The slots a parameter's value is bound into, which both writers of a <c>WHERE</c> bind: the translator, for a
    /// conjunct it writes, and the printer of the rendering graph's forms (3B, <c>DESIGN.md</c>, <i>The printer writes a
    /// parameter</i>). Writing code: each slot is the type Calcite gave the <c>RexDynamicParam</c>, and decides nothing.
    /// </summary>
    /// <remarks>
    /// Each call builds a slot whole for the one leaf that binds it, and no writer shares one between two leaves of one
    /// ordinal: each is a parameter of its own (<see cref="CosmosParameterList.Add"/>), so the writer of a leaf may set what
    /// the comparison it sits in decides of it, a <see cref="CosmosDynamicValue.Form"/> and its
    /// <see cref="CosmosDynamicValue.Rounding"/>, or a <see cref="CosmosDynamicValue.Bound"/>, on its own slot alone.
    /// </remarks>
    internal static class CosmosParameterSlots
    {

        /// <summary>
        /// Returns the slot a parameter's value is bound into: its ordinal, its type, and the length its type holds a
        /// value to.
        /// </summary>
        /// <remarks>
        /// Calcite reads a parameter as its type (<c>RexToLixTranslator.visitDynamicParam</c>): its generated code
        /// converts the value the data context holds to the type, and a <c>CHAR(n)</c> or a <c>VARCHAR(n)</c> holds a
        /// string to <c>n</c> code units and a <c>BINARY(n)</c> or a <c>VARBINARY(n)</c> its bytes to <c>n</c>, truncated
        /// (<c>checkExpressionPadTruncate</c>). Only a <c>CHAR</c> is padded: that step pads where what it holds
        /// is text of no length, which a parameter's string is, and a parameter's bytes are not. The validator gives a
        /// parameter the type of what it is compared with, so <c>JSON_VALUE(… RETURNING VARCHAR(1)) &lt; ?</c> bound to
        /// <c>'xa'</c> compares with <c>'x'</c> in Calcite; sent as it was, the service compared with <c>'xa'</c> and kept
        /// the rows holding <c>'x'</c>. And a long bound to a <c>DOUBLE</c> parameter through Calcite's own driver compares
        /// as its double. So the slot carries the type and the length, and <see cref="Client.CosmosQueries.Bind"/>
        /// converts the value and holds it to the length.
        /// </remarks>
        /// <param name="parameter">The parameter, as Calcite typed it.</param>
        /// <returns>The slot.</returns>
        internal static CosmosDynamicValue Of(RexDynamicParam parameter)
        {
            var type = parameter.getType();
            var name = type?.getSqlTypeName();
            var slot = new CosmosDynamicValue(parameter.getIndex()) { TypeName = name };

            return (name == SqlTypeName.CHAR || name == SqlTypeName.VARCHAR || name == SqlTypeName.BINARY || name == SqlTypeName.VARBINARY) && type!.getPrecision() >= 0
                ? slot with { Length = type.getPrecision(), Padded = name == SqlTypeName.CHAR }
                : slot;
        }

        /// <summary>
        /// Returns the slot a comparison's guard tests a parameter for null through: whether it holds a value
        /// (<see cref="CosmosDynamicValue.Presence"/>), and nothing of the value itself.
        /// </summary>
        /// <param name="ordinal">The parameter's ordinal.</param>
        /// <returns>The slot.</returns>
        internal static CosmosDynamicValue Presence(int ordinal) => new(ordinal) { Presence = true };

        /// <summary>
        /// Returns the slot of each parameter an expression holds, by its ordinal, as <see cref="Of"/> builds it: what a
        /// conjunct's own <c>RexDynamicParam</c>s say of the slots a form written for it binds.
        /// </summary>
        /// <param name="node">The expression.</param>
        /// <returns>Each parameter's slot.</returns>
        internal static IReadOnlyDictionary<long, CosmosDynamicValue> In(RexNode node)
        {
            var slots = new Dictionary<long, CosmosDynamicValue>();
            Walk(node, slots, everyRow: false);
            return slots;
        }

        /// <summary>
        /// Returns the slot of each parameter an expression reads over every row it is evaluated on, by its ordinal: what
        /// <see cref="In"/> returns, but beneath a <c>CASE</c> its first condition's alone.
        /// </summary>
        /// <remarks>
        /// Calcite evaluates both operands of a connective (<c>Calcite.ConnectivesAreKleene</c>), and of a <c>CASE</c> no arm
        /// but the one taken (<c>Calcite.CaseTakesTheFirstTrueArm</c>): a parameter in an arm, or in a condition after the
        /// first, is read only over the rows that reach it.
        /// </remarks>
        /// <param name="node">The expression.</param>
        /// <returns>Each parameter's slot.</returns>
        internal static IReadOnlyDictionary<long, CosmosDynamicValue> ReadOverEveryRow(RexNode node)
        {
            var slots = new Dictionary<long, CosmosDynamicValue>();
            Walk(node, slots, everyRow: true);
            return slots;
        }

        static void Walk(RexNode node, Dictionary<long, CosmosDynamicValue> slots, bool everyRow)
        {
            switch (node)
            {
                case RexDynamicParam parameter:
                    slots.TryAdd(parameter.getIndex(), Of(parameter));
                    break;
                case RexCall call:
                    var operands = everyRow && call.getKind() == SqlKind.CASE ? 1 : call.getOperands().size();
                    for (var i = 0; i < operands; i++)
                        Walk((RexNode)call.getOperands().get(i), slots, everyRow);
                    break;
            }
        }

    }

}
