using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Text.Json;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Sql;

using Apache.Calcite.Extensions.Adapter.Cursor;

using org.apache.calcite.plan;
using org.apache.calcite.rel;
using org.apache.calcite.rel.type;
using org.apache.calcite.rex;
using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Rel.Convert
{

    /// <summary>
    /// What the two converters out of <see cref="CosmosConvention"/> have in common.
    /// </summary>
    /// <remarks>
    /// The conventions differ only in whether the sequence is awaited. The statement, the partition key,
    /// the row shape and the row builder are the same either way, so they are decided here once.
    /// </remarks>
    static class CosmosConverters
    {

        static readonly System.Reflection.MethodInfo GetPropertyMethod = typeof(CosmosJson).GetMethod(nameof(CosmosJson.GetProperty), [typeof(JsonElement), typeof(string), typeof(SqlTypeName), typeof(SqlTypeName), typeof(string[]), typeof(java.math.RoundingMode)])
            ?? throw new InvalidOperationException($"'{nameof(CosmosJson.GetProperty)}' is missing from {nameof(CosmosJson)}.");

        static readonly System.Reflection.MethodInfo GetPathMethod = typeof(CosmosJson).GetMethod(nameof(CosmosJson.GetPath), [typeof(JsonElement), typeof(IReadOnlyList<CosmosPathSegment>), typeof(SqlTypeName), typeof(SqlTypeName), typeof(java.math.RoundingMode)])
            ?? throw new InvalidOperationException($"'{nameof(CosmosJson.GetPath)}' is missing from {nameof(CosmosJson)}.");

        static readonly System.Reflection.MethodInfo GetTextPropertyMethod = typeof(CosmosJson).GetMethod(nameof(CosmosJson.GetTextProperty), [typeof(JsonElement), typeof(string), typeof(string[])])
            ?? throw new InvalidOperationException($"'{nameof(CosmosJson.GetTextProperty)}' is missing from {nameof(CosmosJson)}.");

        static readonly System.Reflection.MethodInfo GetJsonPropertyMethod = typeof(CosmosJson).GetMethod(nameof(CosmosJson.GetJsonProperty), [typeof(JsonElement), typeof(string), typeof(string[])])
            ?? throw new InvalidOperationException($"'{nameof(CosmosJson.GetJsonProperty)}' is missing from {nameof(CosmosJson)}.");

        static readonly System.Reflection.MethodInfo GetJsonTextPropertyMethod = typeof(CosmosJson).GetMethod(nameof(CosmosJson.GetJsonTextProperty), [typeof(JsonElement), typeof(string), typeof(string[])])
            ?? throw new InvalidOperationException($"'{nameof(CosmosJson.GetJsonTextProperty)}' is missing from {nameof(CosmosJson)}.");

        static readonly System.Reflection.MethodInfo GetExecutorMethod = typeof(CosmosSchemas).GetMethod(nameof(CosmosSchemas.GetExecutor), [typeof(org.apache.calcite.DataContext), typeof(string[])])
            ?? throw new InvalidOperationException($"'{nameof(CosmosSchemas.GetExecutor)}' is missing from {nameof(CosmosSchemas)}.");

        /// <summary>
        /// The nodes each implementor has already announced the statement of.
        /// </summary>
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClrCursorRelImplementor, HashSet<RelNode>> Announced = new();

        /// <summary>
        /// Runs <c>Hook.QUERY_PLAN</c> with a node's statement, once per plan.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A plan is implemented twice, once for each way it can be opened: <c>ImplementRoot</c> walks
        /// the tree through <c>Implement</c> and again through <c>ImplementAsync</c>, and both render the
        /// same statement. Announcing it from each made every statement arrive at the hook twice, and a
        /// hook counting statements counted double (#211).
        /// </para>
        /// <para>
        /// <b>Once per implementor, because one implementor is one plan.</b> The hook stays where it
        /// runs at plan time, on the thread the command attaches its hooks to; announcing it from the
        /// open instead would run it on whatever thread an awaited open resumed on.
        /// </para>
        /// </remarks>
        /// <param name="implementor">The implementor of the plan the node belongs to.</param>
        /// <param name="node">The node whose statement it is.</param>
        /// <param name="sql">The statement.</param>
        public static void AnnounceQueryPlan(ClrCursorRelImplementor implementor, RelNode node, string sql)
        {
            var announced = Announced.GetValue(implementor, _ => new HashSet<RelNode>(ReferenceEqualityComparer.Instance));

            bool added;
            lock (announced)
                added = announced.Add(node);

            if (added)
                org.apache.calcite.runtime.Hook.QUERY_PLAN.run(sql);
        }

        /// <summary>
        /// Renders the statement a subtree of Cosmos nodes stands for.
        /// </summary>
        /// <param name="input">The subtree, whose root is the node being converted.</param>
        /// <param name="rexBuilder">Used when translating expressions.</param>
        /// <returns>
        /// The statement, its bound parameters and any partition key a filter pinned; the path each
        /// output field addresses; how each is to be read back; and what the projection rendered for
        /// each, where that is not the path.
        /// </returns>
        /// <exception cref="CosmosTranslationException">The subtree has no Cosmos SQL equivalent.</exception>
        public static (CosmosQuery Query, IReadOnlyList<CosmosPath?> Fields, IReadOnlyList<CosmosReading> Readings, IReadOnlyList<string?> Rendered) GenerateQuery(RelNode input, RexBuilder rexBuilder)
        {
            if (input.getConvention() is not CosmosConvention convention)
                throw new CosmosTranslationException($"Node '{input.getRelTypeName()}' is not in the Cosmos convention.");

            var implementor = new CosmosImplementor(rexBuilder, convention.Container);
            implementor.Visit(input);

            // Captured before the projection is forced, because that is what rebinds them: these are
            // the paths each output field addresses in the document, which is what a point read reads
            // by. After EnsureProjection the statement projects them, and the query path reads by name.
            var fields = implementor.Fields;
            var readings = implementor.Readings;
            var rendered = implementor.RenderedExpressions;

            EnsureProjection(implementor, input.getRowType());

            return (implementor.Build(), fields, readings, rendered);
        }

        /// <summary>
        /// Determines whether the statement a subtree of Cosmos nodes stands for is answered without being sent, for an
        /// explained plan: <c>false</c> where it does not render.
        /// </summary>
        /// <param name="input">The subtree.</param>
        /// <param name="rexBuilder">Used when translating expressions.</param>
        /// <returns><c>true</c> where the statement sends nothing.</returns>
        public static bool SendsNothing(RelNode input, RexBuilder rexBuilder)
        {
            try
            {
                return GenerateQuery(input, rexBuilder).Query.SendsNothing;
            }
            catch (Exception e) when (e is CosmosTranslationException or InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>
        /// Determines whether an explained plan says which statements send nothing: at every level a person reads, and never
        /// in the digest the planner tells two expressions apart by, which would make a node that sends nothing another
        /// relation.
        /// </summary>
        /// <param name="pw">The writer.</param>
        /// <returns><c>true</c> where the plan is explained to be read.</returns>
        public static bool ExplainsRequests(RelWriter pw) =>
            pw.getDetailLevel() != org.apache.calcite.sql.SqlExplainLevel.DIGEST_ATTRIBUTES && pw.getDetailLevel() != org.apache.calcite.sql.SqlExplainLevel.NO_ATTRIBUTES;

        /// <summary>
        /// Renders the statement a lookup join runs against the container, restricted to the keys a
        /// batch will carry.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The restriction is added before the projection is forced, because Cosmos applies
        /// <c>WHERE</c> to the source rather than to what <c>SELECT</c> constructs, and a projection
        /// alias is not visible to it. The key is therefore named by its document path, which is also
        /// why a key that does not resolve to one cannot be pushed.
        /// </para>
        /// <para>
        /// A fixed number of parameters, because the statement is rendered once and run per batch. A
        /// short batch repeats a key rather than re-rendering — see <c>CosmosLookup.Bind</c>.
        /// </para>
        /// <para>
        /// The same statement without the restriction is rendered beside it: what a batch holding a key the
        /// restriction cannot name, one that cannot be sent (<c>CosmosLookup.Sent</c>), is fetched by.
        /// </para>
        /// </remarks>
        /// <param name="input">The subtree being restricted.</param>
        /// <param name="rexBuilder">Used when translating expressions.</param>
        /// <param name="keyOrdinal">Which output field of the subtree the join matches on.</param>
        /// <param name="prefix">The key parameters' name prefix.</param>
        /// <param name="batchSize">How many key parameters to render.</param>
        /// <param name="restricted">
        /// What the restriction names the key by: the left side of the equality the rendering graph proved of the key
        /// column, as the printer writes it, or a <c>UUID</c> cast's path, holding one spelling per value, whose keys are
        /// bound in that spelling; or <c>null</c> where the restriction was declined, the statement then naming no key.
        /// See <c>CosmosLookupJoinRule.TryProbeKey</c>.
        /// </param>
        /// <returns>
        /// The statement, the same statement without the restriction, the bindings of its output fields, and how each is
        /// to be read back.
        /// </returns>
        /// <exception cref="CosmosTranslationException">The subtree or its key has no Cosmos equivalent.</exception>
        public static (CosmosQuery Query, CosmosQuery Unrestricted, IReadOnlyList<CosmosPath?> Fields, IReadOnlyList<CosmosReading> Readings) GenerateLookupQuery(RelNode input, RexBuilder rexBuilder, int keyOrdinal, string prefix, int batchSize, string? restricted)
        {
            if (input.getConvention() is not CosmosConvention convention)
                throw new CosmosTranslationException($"Node '{input.getRelTypeName()}' is not in the Cosmos convention.");

            var implementor = new CosmosImplementor(rexBuilder, convention.Container);
            implementor.Visit(input);

            var fields = implementor.Fields;
            var readings = implementor.Readings;

            if (keyOrdinal < 0 || keyOrdinal >= fields.Count)
                throw new CosmosTranslationException("The lookup key is not a column of the subtree.");

            var names = new string[batchSize];
            for (var i = 0; i < batchSize; i++)
                names[i] = prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture);

            var where = implementor.Query.Where;
            if (restricted is not null)
            {
                var restriction = $"{restricted} IN ({string.Join(", ", names)})";
                implementor.Query.Where = string.IsNullOrEmpty(where)
                    ? restriction
                    : $"({where} AND {restriction})";
            }

            EnsureProjection(implementor, input.getRowType());

            // Neither statement carries what a value no target can be sent sends instead (CosmosSlotFallback): the lookup
            // binds each batch's statement itself, where such a value fails by name, as it did before.
            var query = implementor.Build(fallbacks: false);

            // The lookup reads its statement batch by batch through the executor, not through the reader that completes
            // a proof the plan could not (CosmosOrderProgram); CosmosLookupJoinRule declines a probe that would need one.
            // Reaching here with one is that decline missed, and a failure is the answer rather than rows unchecked.
            if (query.Order is not null)
                throw new CosmosTranslationException("A lookup's probe carries a comparison or an order the reader would have to check, which the lookup does not read through.");

            // A batch restriction is not a lookup by id, whatever the rest of the predicate said. The
            // extractor reads literals only and so would not have offered one, but a point read applies
            // no predicate at all — it would ignore this and return a document the batch did not ask
            // for, which is a wrong answer rather than a slow one. Both forms, for the same reason.
            query = query with { PointReadId = null, PointReadIds = null };

            // The probe's own WHERE alone, with everything else the statement carries.
            implementor.Query.Where = where;
            var unrestricted = query with { Sql = implementor.Query.Build() };

            return (query, unrestricted, fields, readings);
        }

        /// <summary>
        /// Projects the subtree's output fields by name where nothing above the scan already has.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Without this a bare scan renders <c>SELECT VALUE c</c> and the row arrives as the document
        /// itself, while a projected query renders <c>SELECT VALUE { … }</c> and the row arrives as an
        /// object keyed by output field name. Those are two row shapes, and the materializer would need to
        /// know which it was given.
        /// </para>
        /// <para>
        /// Emitting the object constructor in both cases collapses that to one shape: a row is always an
        /// object whose properties are the output fields. The paths it projects are the bindings the scan
        /// established, so <c>DOC</c> projects the document and a promoted column projects its path —
        /// the same values the other shape would have carried.
        /// </para>
        /// </remarks>
        static void EnsureProjection(CosmosImplementor implementor, RelDataType rowType)
        {
            if (implementor.Query.HasProjection)
                return;

            var fields = rowType.getFieldList();
            var paths = implementor.Fields;

            // Reaching here with fewer paths than fields, or with an unbound one, would silently project
            // the wrong values. Nothing that leaves a field unbound can reach this — a computed
            // projection is a projection, and this runs only when there is none — but the result of
            // getting it wrong is a wrong answer rather than a failure, so it is checked.
            if (paths.Count < fields.size())
                throw new CosmosTranslationException("The output fields are not bound to document paths, so the result cannot be projected.");

            for (var i = 0; i < fields.size(); i++)
            {
                var path = paths[i] ?? throw new CosmosTranslationException($"Output field '{((RelDataTypeField)fields.get(i)).getName()}' is not bound to a document path.");
                implementor.Query.SelectProperty(((RelDataTypeField)fields.get(i)).getName(), path.ToString());
            }
        }

        /// <summary>
        /// Returns the expression by which the running plan reaches what executes its statement.
        /// </summary>
        /// <remarks>
        /// The table's qualified name is a planning-time fact and is written into the plan; the executor
        /// is not, and is looked up through the <see cref="org.apache.calcite.DataContext"/> every time the
        /// plan runs.
        /// </remarks>
        /// <param name="input">The subtree being converted.</param>
        /// <param name="root">The parameter the context arrives by.</param>
        /// <returns>The expression.</returns>
        public static Expression ExecutorExpression(RelNode input, ParameterExpression root)
        {
            var scan = FindScan(input) ?? throw new CosmosTranslationException("The subtree has no Cosmos table scan at its leaf.");
            var qualifiedName = scan.getTable().getQualifiedName();

            var names = new string[qualifiedName.size()];
            for (var i = 0; i < names.Length; i++)
                names[i] = (string)qualifiedName.get(i);

            return Expression.Call(null, GetExecutorMethod, root, Expression.Constant(names));
        }

        static readonly System.Reflection.MethodInfo GetWriterMethod = typeof(CosmosSchemas).GetMethod(nameof(CosmosSchemas.GetWriter), [typeof(org.apache.calcite.DataContext), typeof(string[])])
            ?? throw new InvalidOperationException($"'{nameof(CosmosSchemas.GetWriter)}' is missing from {nameof(CosmosSchemas)}.");

        static readonly System.Reflection.MethodInfo GetLookupCacheMethod = typeof(CosmosSchemas).GetMethod(nameof(CosmosSchemas.GetLookupCache), [typeof(org.apache.calcite.DataContext), typeof(string[])])
            ?? throw new InvalidOperationException($"'{nameof(CosmosSchemas.GetLookupCache)}' is missing from {nameof(CosmosSchemas)}.");

        /// <summary>
        /// Returns the expression by which the running plan reaches a container's lookup cache, or
        /// the null it holds where none is configured.
        /// </summary>
        /// <remarks>
        /// The same route as <see cref="ExecutorExpression"/>, for the same reason: the cache shares
        /// the schema's lifetime, and a plan is prepared once and executed against whichever schema
        /// is current.
        /// </remarks>
        /// <param name="input">The subtree being converted.</param>
        /// <param name="root">The parameter the context arrives by.</param>
        /// <returns>The expression.</returns>
        public static Expression LookupCacheExpression(RelNode input, ParameterExpression root)
        {
            var scan = FindScan(input) ?? throw new CosmosTranslationException("The subtree has no Cosmos table scan at its leaf.");
            return Expression.Call(null, GetLookupCacheMethod, root, Expression.Constant(QualifiedName(scan.getTable())));
        }

        /// <summary>
        /// The table-direct counterpart of <see cref="LookupCacheExpression(RelNode, ParameterExpression)"/>,
        /// for a write, whose container is named by the modify rather than scanned below it.
        /// </summary>
        /// <param name="table">The table being written to.</param>
        /// <param name="root">The parameter the context arrives by.</param>
        /// <returns>The expression.</returns>
        public static Expression LookupCacheExpression(RelOptTable table, ParameterExpression root)
        {
            return Expression.Call(null, GetLookupCacheMethod, root, Expression.Constant(QualifiedName(table ?? throw new ArgumentNullException(nameof(table)))));
        }

        static readonly System.Reflection.MethodInfo GetPartitionCounterMethod = typeof(CosmosSchemas).GetMethod(nameof(CosmosSchemas.GetPartitionCounter), [typeof(org.apache.calcite.DataContext), typeof(string[])])
            ?? throw new InvalidOperationException($"'{nameof(CosmosSchemas.GetPartitionCounter)}' is missing from {nameof(CosmosSchemas)}.");

        /// <summary>
        /// Returns the expression by which the running plan counts a logical partition.
        /// </summary>
        /// <remarks>
        /// A whole-partition delete reports no affected count, so the count a <c>DELETE</c> answers
        /// with has to be asked for separately, and before — the same route every other resource on
        /// this path takes.
        /// </remarks>
        /// <param name="table">The table being written to.</param>
        /// <param name="root">The parameter the context arrives by.</param>
        /// <returns>The expression.</returns>
        public static Expression PartitionCounterExpression(RelOptTable table, ParameterExpression root)
        {
            return Expression.Call(null, GetPartitionCounterMethod, root, Expression.Constant(QualifiedName(table ?? throw new ArgumentNullException(nameof(table)))));
        }

        static string[] QualifiedName(RelOptTable table)
        {
            var qualifiedName = table.getQualifiedName();

            var names = new string[qualifiedName.size()];
            for (var i = 0; i < names.Length; i++)
                names[i] = (string)qualifiedName.get(i);

            return names;
        }

        /// <summary>
        /// Returns the expression by which the running plan reaches what writes to a container.
        /// </summary>
        /// <remarks>
        /// The counterpart of <see cref="ExecutorExpression"/>, and it takes the table directly rather
        /// than finding one at the leaf: a write's input is any sequence at all, and the container it
        /// writes to is named by the modify rather than scanned below it.
        /// </remarks>
        /// <param name="table">The table being written to.</param>
        /// <param name="root">The parameter the context arrives by.</param>
        /// <returns>The expression.</returns>
        public static Expression WriterExpression(RelOptTable table, ParameterExpression root)
        {
            var qualifiedName = (table ?? throw new ArgumentNullException(nameof(table))).getQualifiedName();

            var names = new string[qualifiedName.size()];
            for (var i = 0; i < names.Length; i++)
                names[i] = (string)qualifiedName.get(i);

            return Expression.Call(null, GetWriterMethod, root, Expression.Constant(names));
        }

        /// <summary>
        /// Returns the single scan a Cosmos subtree bottoms out at.
        /// </summary>
        /// <remarks>
        /// There is always exactly one. A convention instance is bound to one container, and Cosmos has
        /// neither relational joins nor set operators, so nothing can bring a second scan into the same
        /// subtree.
        /// </remarks>
        static CosmosTableScan? FindScan(RelNode node)
        {
            if (node is CosmosTableScan scan)
                return scan;

            var inputs = node.getInputs();
            for (var i = 0; i < inputs.size(); i++)
                if (FindScan((RelNode)inputs.get(i)) is CosmosTableScan found)
                    return found;

            return null;
        }

        /// <summary>
        /// Builds the delegate that reads one row from the JSON value Cosmos returned for it.
        /// </summary>
        /// <remarks>
        /// The row's shape follows from its arity exactly as it does in Calcite's own converters, because
        /// <c>JavaRowFormat.optimize</c> has already told the physical type the same thing: one field is
        /// the value itself, and only beyond that is a row an array.
        /// </remarks>
        /// <param name="physType">The physical type of the rows.</param>
        /// <param name="rowType">The logical row type, whose field names key the JSON object.</param>
        /// <param name="roundingMode">
        /// The rounding mode of the plan's type system, which a <c>VARIANT</c>'s box is made with.
        /// </param>
        /// <param name="readings">
        /// How each output field is to be read back, where that is not simply as its declared SQL type.
        /// A list shorter than the row type, or none at all, leaves every remaining ordinal
        /// <see cref="CosmosReading.Typed"/> — which is every statement that dropped no cast.
        /// </param>
        /// <param name="paths">
        /// The path each output field addresses, where the caller has them; read for nothing but where
        /// the row holds its document's <c>id</c>, which the error a value that is not UTF-8 is refused
        /// with names (<see cref="IdentityOf"/>).
        /// </param>
        /// <returns>The lambda.</returns>
        public static LambdaExpression RowBuilder(ClrPhysType physType, RelDataType rowType, java.math.RoundingMode roundingMode, IReadOnlyList<CosmosReading>? readings = null, IReadOnlyList<CosmosPath?>? paths = null)
        {
            // Refused here rather than discovered at the first row -- see
            // CosmosImplementor.RequireReadableRow, which is also what the lookup join's own row
            // builder goes through.
            CosmosImplementor.RequireReadableRow(rowType, readings);

            var row = Expression.Parameter(typeof(JsonElement), "row");
            var fields = rowType.getFieldList();
            var fieldCount = fields.size();
            var identity = IdentityOf(rowType, paths);

            Expression body;
            if (fieldCount == 0)
                body = Expression.Constant(null, typeof(object));
            else if (fieldCount == 1)
                body = ReadField(row, (RelDataTypeField)fields.get(0), ReadingOf(readings, 0), identity, roundingMode);
            else
            {
                var values = new Expression[fieldCount];
                for (var i = 0; i < fieldCount; i++)
                    values[i] = ReadField(row, (RelDataTypeField)fields.get(i), ReadingOf(readings, i), identity, roundingMode);

                body = Expression.NewArrayInit(typeof(object), values);
            }

            // The reader hands back the value already boxed as Calcite holds it, so what is left is the
            // conversion this row shape needs: a cast where the row is its single column, and nothing at
            // all where it is the object[] every wider row is.
            if (body.Type != physType.RowType)
                body = Expression.Convert(body, physType.RowType);

            return Expression.Lambda(typeof(Func<,>).MakeGenericType(typeof(JsonElement), physType.RowType), body, row);
        }

        /// <summary>
        /// Builds the delegate that reads one row out of a whole document.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The point read's counterpart to <see cref="RowBuilder"/>. A read returns the document rather
        /// than the object the statement would have constructed, so a field is reached by walking the
        /// path it addresses instead of by naming a property.
        /// </para>
        /// <para>
        /// <b>Only a field the query would have read as the path's own value, as its declared
        /// type.</b> This used to take every field that way, and three kinds of field are not:
        /// </para>
        /// <list type="bullet">
        /// <item><description>
        /// <b>A field the projection rendered as something other than the path.</b> A guarded accessor
        /// renders <c>IS_PRIMITIVE(c.p) ? c.p : null</c>, null over an object the path holds, and a
        /// <c>JSON_QUERY</c> the complementary guard; the value at the path is not the value the column
        /// carries. Reproducing each guard here would be a second encoding of what the translator
        /// decided.
        /// </description></item>
        /// <item><description>
        /// <b>A field read as text or as a fragment</b>, which only such a rendering produces. Read as
        /// the declared <c>VARCHAR</c> it refused the number, the boolean or the object at the path, and
        /// the statement failed where the query answered (review probes H4, H4h and H4f, measured on
        /// the emulator).
        /// </description></item>
        /// <item><description>
        /// <b>The document column.</b> It is the JSON the service sent, and the service does not send
        /// a document the same way twice: measured on the emulator, <c>ReadItem</c> returned it in the
        /// order it was written, indented differently, and with a <c>_self</c> the query leaves out,
        /// while the query returned it reordered and without one; <c>ReadMany</c> differed from the
        /// query in its indentation. A read would make <c>DOC</c> a different string according to
        /// whether the statement pinned an <c>id</c>. Before this, it failed instead: <c>SELECT *</c>
        /// by partition key and <c>id</c> read <c>DOC</c> as <c>VARCHAR</c> and threw "Expected a
        /// JSON string, got Object" (review probe H4l).
        /// </description></item>
        /// </list>
        /// <para>
        /// Each withdraws the read, as a computed field does, and the statement runs as the query it
        /// already is.
        /// </para>
        /// </remarks>
        /// <param name="physType">The physical type of the rows.</param>
        /// <param name="rowType">The logical row type.</param>
        /// <param name="roundingMode">The rounding mode of the plan's type system; see <see cref="RowBuilder"/>.</param>
        /// <param name="fields">The path each output field addresses.</param>
        /// <param name="readings">
        /// How the query reads each output field back; see <see cref="RowBuilder"/>. A list shorter
        /// than the row type leaves the remaining ordinals <see cref="CosmosReading.Typed"/>.
        /// </param>
        /// <param name="rendered">
        /// What the projection rendered for each output field, where that is not the path; see
        /// <see cref="CosmosImplementor.RenderedExpressions"/>.
        /// </param>
        /// <returns>The lambda, or <c>null</c> where a read cannot produce some field and cannot serve.</returns>
        /// <exception cref="InvalidOperationException">A field's path holds the element a traversal yields.</exception>
        public static LambdaExpression? DocumentRowBuilder(ClrPhysType physType, RelDataType rowType, java.math.RoundingMode roundingMode, IReadOnlyList<CosmosPath?> fields, IReadOnlyList<CosmosReading> readings, IReadOnlyList<string?> rendered)
        {
            var row = Expression.Parameter(typeof(JsonElement), "document");
            var typeFields = rowType.getFieldList();
            var fieldCount = typeFields.size();

            if (fields.Count < fieldCount)
                return null;

            for (var i = 0; i < fieldCount; i++)
                if (ReadingOf(readings, i) != CosmosReading.Typed || (i < rendered.Count && rendered[i] is not null))
                    return null;

            // Every field is read by its declared type, so there is no reading to exempt one.
            CosmosImplementor.RequireReadableRow(rowType);

            var values = new Expression[fieldCount];

            for (var i = 0; i < fieldCount; i++)
            {
                // A computed output has no path in the document, so a read cannot produce it and the
                // statement has to be a query.
                if (fields[i] is not CosmosPath path)
                    return null;

                path.RefuseYielded("a document read");

                var type = ((RelDataTypeField)typeFields.get(i)).getType();

                values[i] = Expression.Call(null,
                    GetPathMethod,
                    row,
                    Expression.Constant(path.Segments),
                    Expression.Constant(type.getSqlTypeName()),
                    Expression.Constant(ComponentTypeNameOf(type), typeof(SqlTypeName)),
                    Expression.Constant(roundingMode, typeof(java.math.RoundingMode)));
            }

            Expression body = fieldCount == 1 ? values[0] : Expression.NewArrayInit(typeof(object), values);

            if (body.Type != physType.RowType)
                body = Expression.Convert(body, physType.RowType);

            return Expression.Lambda(typeof(Func<,>).MakeGenericType(typeof(JsonElement), physType.RowType), body, row);
        }

        /// <summary>
        /// Returns the expression reading one output field out of a row.
        /// </summary>
        /// <remarks>
        /// Read by name rather than by position. A Cosmos object constructor does not emit a property whose
        /// value is undefined, so the properties present in a row are a subset of the output fields and
        /// their positions are not the fields' positions.
        /// </remarks>
        static Expression ReadField(ParameterExpression row, RelDataTypeField field, CosmosReading reading, string[]? identity, java.math.RoundingMode roundingMode)
        {
            var identifies = Expression.Constant(identity, typeof(string[]));

            // A rendered column carries whatever JSON the document held, so it is read by rendering it
            // rather than by the declared type — which for VARCHAR refuses anything but a string, and
            // deliberately. Converted to object because that is what every other field reads as, the
            // wider row being an object[].
            if (reading == CosmosReading.Text)
                return Expression.Convert(
                    Expression.Call(null, GetTextPropertyMethod, row, Expression.Constant(field.getName()), identifies),
                    typeof(object));

            // A JSON fragment, written out as Calcite writes one. The declared VARCHAR would refuse
            // the object or array the column carries, which is what a projected JSON_QUERY threw on
            // before it had a rendering of its own.
            if (reading == CosmosReading.JsonText)
                return Expression.Convert(
                    Expression.Call(null, GetJsonTextPropertyMethod, row, Expression.Constant(field.getName()), identifies),
                    typeof(object));

            // The document column, read as the text the service sent rather than as the declared
            // VARCHAR — which would refuse an object, deliberately, being the same refusal that makes
            // a wrong RETURNING clause an error rather than a wrong answer.
            if (reading == CosmosReading.Json)
                return Expression.Convert(
                    Expression.Call(null, GetJsonPropertyMethod, row, Expression.Constant(field.getName()), identifies),
                    typeof(object));

            return Expression.Call(null,
                GetPropertyMethod,
                row,
                Expression.Constant(field.getName()),
                Expression.Constant(field.getType().getSqlTypeName()),
                Expression.Constant(ComponentTypeNameOf(field.getType()), typeof(SqlTypeName)),
                identifies,
                Expression.Constant(roundingMode, typeof(java.math.RoundingMode)));
        }

        /// <summary>
        /// Says where a row holds its document's <c>id</c>, for the error a value that is not UTF-8 is
        /// refused with: the member of a field bound to the <c>id</c>, or else the <c>id</c> inside the
        /// member the whole document is.
        /// </summary>
        /// <remarks>
        /// Asked of the bindings rather than of the names. A column named <c>id</c> is the document's only
        /// where it is bound to the path, an alias being free to name anything so; and the document
        /// column is the document wherever it is bound to the root — a statement keeping <c>DOC</c> and
        /// dropping <c>id</c> still says which document it read.
        /// </remarks>
        /// <param name="rowType">The row type, whose field names are the row's members.</param>
        /// <param name="paths">The path each field addresses, or <c>null</c> where the caller has none.</param>
        /// <returns>The members leading to the <c>id</c>, or <c>null</c> where the row does not hold it.</returns>
        static string[]? IdentityOf(RelDataType rowType, IReadOnlyList<CosmosPath?>? paths)
        {
            if (paths is null)
                return null;

            var fields = rowType.getFieldList();
            string[]? whole = null;

            for (var i = 0; i < Math.Min(paths.Count, fields.size()); i++)
            {
                if (paths[i] is not CosmosPath path)
                    continue;

                var name = ((RelDataTypeField)fields.get(i)).getName();

                if (path.Segments is [{ IsIndex: false, Name: Apache.Calcite.Cosmos.Adapter.Metadata.CosmosContainerMetadata.IdPropertyName }])
                    return [name];

                if (path.IsRoot)
                    whole ??= [name, Apache.Calcite.Cosmos.Adapter.Metadata.CosmosContainerMetadata.IdPropertyName];
            }

            return whole;
        }

        /// <summary>
        /// Returns the element type of a collection type, or <c>null</c> where the type is not one.
        /// </summary>
        /// <remarks>
        /// The reader's own, because what a collection's element type is <em>for</em> is the reading:
        /// a JSON array carries no element type, so <see cref="CosmosJson.GetHeldList"/> is told one, and
        /// asks of it only whether it has a reading. Kept as a forwarder so the call sites below read as
        /// they did.
        /// </remarks>
        static SqlTypeName? ComponentTypeNameOf(org.apache.calcite.rel.type.RelDataType type) =>
            CosmosJson.ComponentTypeNameOf(type);

        /// <summary>
        /// Returns the reading recorded for an ordinal, which is <see cref="CosmosReading.Typed"/>
        /// wherever none was.
        /// </summary>
        static CosmosReading ReadingOf(IReadOnlyList<CosmosReading>? readings, int ordinal)
        {
            return readings is not null && ordinal < readings.Count ? readings[ordinal] : CosmosReading.Typed;
        }

    }

}
