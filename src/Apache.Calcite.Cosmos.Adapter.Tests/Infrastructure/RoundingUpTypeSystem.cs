using org.apache.calcite.rel.type;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure
{

    /// <summary>
    /// Calcite's default type system but for its rounding, which is away from zero: a mode neither the default's nor any
    /// other a reader might hold as a constant, so an answer under it shows whose was used.
    /// </summary>
    public sealed class RoundingUpTypeSystem : RelDataTypeSystemImpl
    {

        /// <inheritdoc />
        public override java.math.RoundingMode roundingMode() => java.math.RoundingMode.UP;

    }

}
