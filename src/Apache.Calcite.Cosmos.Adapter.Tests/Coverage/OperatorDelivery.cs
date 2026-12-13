using System.Linq;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// What a connection delivers a call as (<see cref="OperatorConnection"/>): the expressions its conversion wrote, and
    /// those its planning chose, each a template over the probe's fields; or why it delivers none.
    /// </summary>
    /// <param name="Sql">The statement it was written as, or why it could not be written.</param>
    /// <param name="Converted">The converted statement's expressions, or why the statement did not convert.</param>
    /// <param name="Planned">The planned statement's expressions, or why it did not plan.</param>
    internal sealed record OperatorDelivery(string Sql, string Converted, string Planned)
    {

        /// <summary>What a key whose call a connection delivers as written says in the crossing.</summary>
        public const string Itself = "itself";

        /// <summary>
        /// The crossing's cell for the key: <see cref="Itself"/> where conversion and planning both keep a call of the key at
        /// the root of each expression, and otherwise what planning delivered, or conversion where planning delivered nothing.
        /// </summary>
        public string Cell(string key)
        {
            bool Rooted(string shapes) => shapes.Length > 0 && shapes.Split("; ").All(s => s.StartsWith(key + "(", System.StringComparison.Ordinal));
            if (Rooted(Converted) && Rooted(Planned))
                return Itself;

            return Planned.Length > 0 ? Planned : Converted;
        }

    }

}
