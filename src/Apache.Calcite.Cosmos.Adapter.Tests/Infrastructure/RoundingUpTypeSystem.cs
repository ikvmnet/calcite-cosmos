using org.apache.calcite.rel.type;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure
{

    /// <summary>
    /// Calcite's default type system but for its rounding, which is away from zero, so 2.1 cast to a whole number is 3 under
    /// it, where the default's mode and one that rounds to the nearest answer 2.
    /// </summary>
    public sealed class RoundingUpTypeSystem : RelDataTypeSystemImpl
    {

        /// <inheritdoc />
        public override java.math.RoundingMode roundingMode() => java.math.RoundingMode.UP;

    }

}
