using Apache.Calcite.Cosmos.Facts.Saturation;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// What a reading's order holds in process, a <c>Calcite</c> row's (F3): <see cref="Itself"/>, the reading of a string
    /// is that string, so two strings read so compare as the strings do; <see cref="Reflexive"/>, two equal values read so
    /// compare equal; and <see cref="ExactValue"/>, <see cref="DoubleValue"/>, <see cref="BooleanValue"/> and
    /// <see cref="UnsignedValue"/>, by what value two scalars read so compare (3B). Read by
    /// <see cref="CosmosAxiomRows.ReadReaderOrders"/> into S's <c>readerorder</c>, every claim a row of its own, so that a
    /// reading no row names claims nothing; S's pair rule hands a comparison of two readings what each one's holds (G3).
    /// </summary>
    /// <param name="Reader">The reading, by the name a reader takes.</param>
    /// <param name="Claim">What its order holds.</param>
    internal sealed record CosmosReaderOrder(string Reader, string Claim)
    {

        /// <summary>The reading of a string is the string.</summary>
        public const string Itself = PredicateAtom.Itself;

        /// <summary>Two equal values read compare equal.</summary>
        public const string Reflexive = PredicateAtom.Reflexive;

        /// <summary>Two numbers read compare as the integers the reading reads.</summary>
        public const string ExactValue = PredicateAtom.ExactValue;

        /// <summary>Two numbers read compare as their doubles.</summary>
        public const string DoubleValue = PredicateAtom.DoubleValue;

        /// <summary>Two booleans read compare as booleans, equal exactly where they are the same boolean and false below true.</summary>
        public const string BooleanValue = PredicateAtom.BooleanValue;

        /// <summary>Two numbers read compare as the unsigned bytes of the integers the reading reads, -1 above 0.</summary>
        public const string UnsignedValue = PredicateAtom.UnsignedValue;

    }

}
