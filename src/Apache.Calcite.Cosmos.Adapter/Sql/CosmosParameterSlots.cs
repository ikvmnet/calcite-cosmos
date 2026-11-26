using System.Collections.Generic;

using org.apache.calcite.rex;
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
            foreach (var (ordinal, parameter) in ParametersIn(node))
                slots.Add(ordinal, Of(parameter));
            return slots;
        }

        /// <summary>
        /// Returns each parameter an expression holds, its own <c>RexDynamicParam</c> by its ordinal, the first of each in
        /// the expression's order: what a weakening written for a conjunct compares with (3B, <c>RenderingRexBuilder</c>).
        /// </summary>
        /// <param name="node">The expression.</param>
        /// <returns>Each parameter.</returns>
        internal static IReadOnlyDictionary<long, RexDynamicParam> ParametersIn(RexNode node)
        {
            var parameters = new Dictionary<long, RexDynamicParam>();
            Walk(node);
            return parameters;

            void Walk(RexNode n)
            {
                switch (n)
                {
                    case RexDynamicParam parameter:
                        parameters.TryAdd(parameter.getIndex(), parameter);
                        break;
                    case RexCall call:
                        for (var i = 0; i < call.getOperands().size(); i++)
                            Walk((RexNode)call.getOperands().get(i));
                        break;
                }
            }
        }

    }

}
