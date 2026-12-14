using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using Microsoft.Azure.Cosmos;

using org.apache.calcite.rel;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.util;
using org.apache.calcite.sql.validate;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus.ProviderShaped
{

    /// <summary>
    /// The container a provider that casts its parameters reads, and the two ways an entity reaches it: a model view's typed
    /// columns, and JSON read off the document column (<c>maps/planner.md</c> §6, §8). Planned through the harness's
    /// planner with its trait definitions, the adapter's rules and the calc pass, as the differential plans; and, at the gate,
    /// through a connection whose root holds the view as a model's view.
    /// </summary>
    internal static class ProviderSchema
    {

        /// <summary>The way an entity is read through a model view's typed columns.</summary>
        public const string View = "a model view";

        /// <summary>The way an entity is read as JSON off the document column.</summary>
        public const string Document = "the document";

        /// <summary>The container's name.</summary>
        public const string Container = "orders";

        /// <summary>The model view's name in a connection's root.</summary>
        public const string ViewName = "ORDERS";

        /// <summary>
        /// What the container declares of its documents: each property's type, as an entity's mapping states it; none
        /// required, as a provider's entity may omit any.
        /// </summary>
        public const string Schema = """
            { "type": "object",
              "properties": {
                "Category": { "type": "string" }, "Name": { "type": "string" }, "Kind": { "type": "string" },
                "Price": { "type": "number" }, "Stock": { "type": "integer" }, "Small": { "type": "integer", "minimum": 0, "maximum": 255 },
                "Large": { "type": "integer", "minimum": 0 }, "Weight": { "type": "number" }, "Active": { "type": "boolean" },
                "Created": { "type": "string" }, "Day": { "type": "string" }, "At": { "type": "string" },
                "Ref": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$" },
                "Flags": { "type": "integer" }, "Tags": { "type": "array", "items": { "type": "string" } },
                "Location": { "type": "object" } } }
            """;

        /// <summary>
        /// The view's columns, in order: each name, the type a provider's mapping gives it, and how the view reads it off the
        /// document, as a model's view writes it (<c>docs/04-models.md</c>).
        /// </summary>
        /// <remarks>
        /// The text columns are typed <c>VARCHAR</c>, as a model's view types them, and not the <c>VARCHAR(100)</c> a
        /// provider's mapping declares: a cast to a length truncates the text the view reads, so the column would be a
        /// conversion of the stored value rather than the value. The provider's parameters keep their
        /// <c>CAST(? AS VARCHAR(100))</c>.
        /// </remarks>
        public static IReadOnlyList<(string Name, string Type, string Read)> Columns { get; } =
        [
            ("Id", "VARCHAR", "c.\"id\""),
            ("Category", "VARCHAR", "JSON_VALUE(c.\"DOC\", '$.Category')"),
            ("Name", "VARCHAR", "JSON_VALUE(c.\"DOC\", '$.Name')"),
            ("Kind", "VARCHAR", "JSON_VALUE(c.\"DOC\", '$.Kind')"),
            ("Price", "DECIMAL(19, 4)", "JSON_VALUE(c.\"DOC\", '$.Price' RETURNING DECIMAL(19, 4))"),
            ("Stock", "INTEGER", "JSON_VALUE(c.\"DOC\", '$.Stock' RETURNING INTEGER)"),
            ("Small", "TINYINT", "JSON_VALUE(c.\"DOC\", '$.Small' RETURNING TINYINT)"),
            ("Large", "BIGINT", "JSON_VALUE(c.\"DOC\", '$.Large' RETURNING BIGINT)"),
            ("Weight", "DOUBLE", "JSON_VALUE(c.\"DOC\", '$.Weight' RETURNING DOUBLE)"),
            ("Active", "BOOLEAN", "JSON_VALUE(c.\"DOC\", '$.Active' RETURNING BOOLEAN)"),
            ("Created", "TIMESTAMP(3)", "JSON_VALUE(c.\"DOC\", '$.Created' RETURNING TIMESTAMP(3))"),
            ("Day", "DATE", "JSON_VALUE(c.\"DOC\", '$.Day' RETURNING DATE)"),
            ("At", "TIME(3)", "JSON_VALUE(c.\"DOC\", '$.At' RETURNING TIME(3))"),
            ("Ref", "UUID", "CAST(JSON_VALUE(c.\"DOC\", '$.Ref') AS UUID)"),
            ("Flags", "INTEGER", "JSON_VALUE(c.\"DOC\", '$.Flags' RETURNING INTEGER)"),
            ("Tags", "VARCHAR ARRAY", "JSON_QUERY(c.\"DOC\", '$.Tags' RETURNING VARCHAR ARRAY)"),
            ("Location", "GEOMETRY", "CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c.\"DOC\", '$.Location'))"),
            ("DOC", "VARCHAR", "c.\"DOC\""),
        ];

        /// <summary>The model view's definition over the container.</summary>
        public static string ViewSql { get; } = "SELECT " + string.Join(", ", Columns.Select(c => $"{c.Read} AS \"{c.Name}\"")) + $" FROM \"{Container}\" AS c";

        /// <summary>
        /// A column of the entity as a statement read the given way names it: the view's column, or the provider's accessor
        /// over the document, <c>JSON_VALUE</c> under a strict path, uncast for text and cast to the store type otherwise, and
        /// <c>JSON_QUERY</c> for an object or an array (<c>maps/planner.md</c> §6.1).
        /// </summary>
        public static string Column(string name, string way)
        {
            if (way == View || name is "Id" or "DOC")
                return name == "Id" && way == Document ? "\"p\".\"id\"" : $"\"p\".\"{name}\"";

            var type = Columns.Single(c => c.Name == name).Type;
            return type switch
            {
                "VARCHAR" => $"JSON_VALUE(\"p\".\"DOC\", 'strict $.{name}')",
                "VARCHAR ARRAY" => $"JSON_QUERY(\"p\".\"DOC\", 'strict $.{name}')",
                "GEOMETRY" => $"CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(\"p\".\"DOC\", 'strict $.{name}'))",
                _ => $"CAST(JSON_VALUE(\"p\".\"DOC\", 'strict $.{name}') AS {type})",
            };
        }

        /// <summary>
        /// The <c>FROM</c> a statement read the given way names, its entity aliased <c>"p"</c>: the container, or the view,
        /// which the harness, having no view expander, inlines as a derived table, and a connection names.
        /// </summary>
        public static string From(string way, bool connection = false) => way == Document
            ? $"\"{Container}\" AS \"p\""
            : connection ? $"\"{ViewName}\" AS \"p\"" : $"({ViewSql}) AS \"p\"";

        /// <summary>The container's metadata, declaring <see cref="Schema"/>, bound to no reasoning.</summary>
        public static CosmosContainerMetadata Metadata { get; } = new CosmosContainerMetadata(Container, ["/Category"]).WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(Schema)!));

        /// <summary>
        /// The operators a provider's statement names: the standard table, the libraries a connection may name, the adapter's
        /// own and the geography package's.
        /// </summary>
        public static SqlOperatorTable Operators { get; } = SqlOperatorTables.chain(SqlStdOperatorTable.instance(),
            SqlLibraryOperatorTableFactory.INSTANCE.getOperatorTable(java.util.EnumSet.of(SqlLibrary.MYSQL, SqlLibrary.BIG_QUERY, SqlLibrary.POSTGRESQL)),
            Adapter.Sql.CosmosOperators.Instance, Apache.Calcite.Geography.Sql.GeographyOperatorTable.Instance());

        /// <summary>
        /// Plans a statement as the differential plans one, over the container bound to the reasoning given and planned for
        /// the target given, parsed and validated leniently, which is what admits <c>GEOMETRY</c> as a type name.
        /// </summary>
        public static RelNode Plan(string sql, CosmosReasoning reasoning, CosmosServiceTarget target = CosmosServiceTarget.Azure) =>
            PlannerHarness.Plan(sql, [Metadata.WithReasoning(reasoning).WithServiceTarget(target)], Operators, collations: true, calc: true, conformance: SqlConformanceEnum.LENIENT);

        /// <summary>
        /// A data source whose root holds the container, over the reasoning given and an executor that is never asked, the
        /// model view as a model declares one, and the geography package's functions: what a provider's connection opens,
        /// lenient, as a provider that names <c>GEOMETRY</c> configures it.
        /// </summary>
        public static DbDataSource DataSource(CosmosReasoning reasoning)
        {
            var table = new CosmosTable(Metadata.WithReasoning(reasoning), new NoExecutor());
            return new CalciteDataSourceBuilder(new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
                Conformance = "LENIENT",
                DefaultNullCollation = "LOW",
            }.ConnectionString)
                .ConfigureRootSchema(root =>
                {
                    root.add(Container, table);
                    Apache.Calcite.Geography.Schema.GeographySchema.AddTo(root);
                    root.add(ViewName, org.apache.calcite.schema.impl.ViewTable.viewMacro(root, ViewSql, java.util.Collections.emptyList(), java.util.Arrays.asList(ViewName), java.lang.Boolean.FALSE));
                })
                .Build();
        }

        /// <summary>An executor that is never asked: the corpus is explained, not run.</summary>
        sealed class NoExecutor : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default) =>
                throw new InvalidOperationException("The provider corpus is explained, not run.");

        }

    }

}
