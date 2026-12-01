using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using FluentAssertions;

using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    public partial class CosmosDifferentialTests
    {

        /// <summary>
        /// The document column compared, each with the values it is run with: with a parameter under each comparison, bound
        /// to a document's own text; in an <c>IN</c> and a <c>NOT IN</c> of two documents' texts; with a literal, a property
        /// read as text and <c>id</c>; and matched by <c>LIKE</c>. <c>{0}</c> and <c>{1}</c> stand for the texts of
        /// <c>ordering</c>'s documents <c>1</c> and <c>a</c>, read as Calcite reads the column before the statements run.
        /// </summary>
        /// <remarks>
        /// Calcite compares the document's JSON text, and the older writer sent the document object, which the service
        /// compares with a string as nothing: no document was equal to its own text, and every one was unequal to it.
        /// Run beside the statements with parameters and kept out of them, which the plan digests and the populations read
        /// off them hold.
        /// </remarks>
        static readonly (string Sql, object?[] Parameters)[] DocumentComparisons =
        [
            .. new[] { "=", "<>", "<", "<=", ">", ">=" }.Select(op => ($"SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" {op} ?", new object?[] { "{0}" })),
            ("SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" IN (?, ?)", ["{0}", "{1}"]),
            ("SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" NOT IN (?, ?)", ["{0}", "{1}"]),
            ("SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" > ''", []),
            ("SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" > JSON_VALUE(c.\"DOC\", '$.s')", []),
            ("SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" > c.\"id\"", []),
            ("SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" LIKE '{%'", []),
            ("SELECT c.\"id\" FROM ordering AS c WHERE c.\"DOC\" LIKE '%}'", []),
        ];

        /// <summary>
        /// Every comparison of the document column answers as Calcite would, a document's own text bound among its values.
        /// </summary>
        [Fact]
        public async Task EveryComparisonOfTheDocumentColumnAgreesWithTheOracle()
        {
            if (_container is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            var texts = new List<string>();
            foreach (var id in new[] { "1", "a" })
            {
                var rows = await Run($"SELECT c.\"DOC\" FROM ordering AS c WHERE c.\"id\" = '{id}'", pushdown: false);
                texts.Add(rows.Single() switch { object[] row => (string)row[0], var text => (string)text });
            }

            var failures = new List<string>();
            foreach (var (sql, parameters) in DocumentComparisons)
            {
                var bound = parameters.Select(p => p switch { "{0}" => texts[0], "{1}" => texts[1], _ => p }).ToArray();
                if (await Compare(sql, false, bound) is string failure)
                    failures.Add($"{failure}\n  with: [{string.Join(", ", parameters)}]");
            }

            failures.Should().BeEmpty("a comparison of the document column must answer as Calcite would:\n" + string.Join("\n", failures));
        }

    }

}
