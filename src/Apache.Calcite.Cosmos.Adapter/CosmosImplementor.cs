using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;

using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter
{

    /// <summary>
    /// Accumulates the state contributed by a tree of <see cref="CosmosRel"/> nodes and renders
    /// the resulting Cosmos SQL statement.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nodes do not return SQL fragments. Each contributes to the implementor as it is visited,
    /// and the statement is rendered once the whole subtree has been consumed. Because Cosmos has
    /// no derived tables, one implementor corresponds to exactly one statement and nothing nests.
    /// </para>
    /// <para>
    /// <see cref="Fields"/> is the binding from input field ordinal to document path for the node
    /// currently being visited. A node that changes the shape of its output — a projection —
    /// replaces it before returning.
    /// </para>
    /// </remarks>
    public sealed class CosmosImplementor
    {

        /// <summary>
        /// The alias bound to the container when the caller does not specify one.
        /// </summary>
        public const string DefaultRootAlias = "c";

        /// <summary>
        /// The name of the column carrying the whole document as JSON text.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The whole document, as the service sent it, in the shape Calcite's SQL/JSON functions can
        /// address — they are typed over character strings, SQL:2016 having no JSON type and neither
        /// does Calcite. Everything inside a document is reached from here.
        /// </para>
        /// <para>
        /// <b>It is the only column a statement writes.</b> Every other column is a projection of this
        /// one, so a targeted change has to arrive as an expression over it —
        /// <c>SET "DOC" = JSON_SET(c."DOC", '$.a', v)</c> — which is the form a rule can read a patch
        /// operation off. That is what stood between an <c>UPDATE</c> and a targeted patch, and no
        /// expression over a map could have supplied it.
        /// </para>
        /// <para>
        /// First in the row type: it is the document, and the columns after it are derived from it.
        /// </para>
        /// </remarks>
        public const string DocumentColumnName = "DOC";

        /// <summary>
        /// The field ordinal the document column occupies, which is the first.
        /// </summary>
        /// <remarks>
        /// Promoted columns begin at one, in the order <see cref="CosmosTable.GetPromotedColumnNames"/>
        /// returns them.
        /// </remarks>
        public const int DocumentColumnOrdinal = 0;

        /// <summary>
        /// The prefix marking a column derived from a declared path.
        /// </summary>
        /// <remarks>
        /// The root of a JSON path, because that is what the name is. Every resolved access in this
        /// adapter is written <c>JSON_VALUE(c."DOC", '$.inventory.sku')</c>, and the column carrying
        /// that path is named for the string already in that call rather than for an encoding of it.
        /// </remarks>
        public const string PromotedColumnPrefix = "$.";

        /// <summary>
        /// Derives the column name a declared path is promoted under.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The whole path rather than its last segment, so a nested declared path has a name at all:
        /// <c>/inventory/sku</c> promotes as <c>$.inventory.sku</c>. Under the old last-segment rule a
        /// nested path could not be promoted, which is why a container keyed on one reported no unique
        /// key.
        /// </para>
        /// <para>
        /// The name is the path, so deriving it is a change of spelling and nothing more — policy form
        /// to JSON path form. A caller quotes it, <c>c."$.inventory.sku"</c>, as they would any
        /// identifier that is not a bare word.
        /// </para>
        /// </remarks>
        /// <param name="policyPath">A path in policy form, such as <c>/inventory/sku</c>.</param>
        /// <returns>The column name.</returns>
        public static string PromotedColumnName(string policyPath)
        {
            if (policyPath is null)
                throw new ArgumentNullException(nameof(policyPath));

            return PromotedColumnPrefix + string.Join(".", policyPath.Split('/', StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// Reads back the property names a derived column addresses.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The derivation has to be reversible, because a derived column addresses the document and
        /// not itself: <c>$.inventory.sku</c> binds to <c>c.inventory.sku</c>, which is what makes a
        /// predicate or a sort over it render as the path the service knows.
        /// </para>
        /// <para>
        /// A property whose own name contains a dot cannot be told from two nested ones here. Cosmos
        /// permits such a name and the bracket form of a JSON path exists to write it; nothing
        /// promotes one today, since a declared path is given in policy form where the separator is
        /// the slash.
        /// </para>
        /// </remarks>
        /// <param name="name">The column name.</param>
        /// <param name="segments">The property names, outermost first.</param>
        /// <returns><c>true</c> if the name is a derived one.</returns>
        public static bool TryReadPromotedName(string name, out IReadOnlyList<string> segments)
        {
            segments = Array.Empty<string>();

            if (name is null || name.StartsWith(PromotedColumnPrefix, StringComparison.Ordinal) == false)
                return false;

            var parts = name.Substring(PromotedColumnPrefix.Length).Split('.');
            if (parts.Length == 0)
                return false;

            foreach (var part in parts)
                if (part.Length == 0)
                    return false;

            segments = parts;
            return true;
        }

        /// <summary>
        /// Determines whether a row type names a field holding U+0000 or U+FDD0 where the container's target stores a
        /// member's name escaped, the emulator's: a projection writing that name as a member reads nothing back.
        /// </summary>
        internal static bool NamesAnEscape(org.apache.calcite.rel.type.RelDataType rowType, CosmosContainerMetadata? container)
        {
            if (container is null || CosmosRendering.StoresSpelled(container.ServiceTarget) == false)
                return false;

            foreach (var name in rowType.getFieldNames().toArray())
                if (name is string text && EmulatorStoredText.Escapes(text))
                    return true;

            return false;
        }

        /// <summary>
        /// Derives the ordinal-to-path binding for a row type.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The document column binds to the document root, and a derived column to the path it names — the same
        /// document, differing only in how a row reads it. Every other field is a promoted column and
        /// binds to the property of the same name. Nested promoted paths are not expressible this
        /// way and are not currently produced.
        /// </para>
        /// <para>
        /// This is deliberately a pure function of the row type, so that conversion rules can
        /// compute the binding before a node exists and decide whether an expression is
        /// translatable — the alternative being to convert optimistically and fail later.
        /// </para>
        /// </remarks>
        /// <param name="rowType">The row type to bind.</param>
        /// <param name="rootAlias">The alias bound to the container.</param>
        /// <param name="spelled">Whether the container's target stores a member's name escaped, the emulator's: then a
        /// column naming one holding U+0000 or U+FDD0 binds no path, and whatever reads it is computed in process.</param>
        /// <returns>The binding, indexed by field ordinal.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="rowType"/> is <c>null</c>.</exception>
        public static IReadOnlyList<CosmosPath?> BindFields(org.apache.calcite.rel.type.RelDataType rowType, string? rootAlias = null, bool spelled = false)
        {
            if (rowType is null)
                throw new ArgumentNullException(nameof(rowType));

            var root = CosmosPath.Root(string.IsNullOrEmpty(rootAlias) ? DefaultRootAlias : rootAlias);
            var fields = rowType.getFieldList();
            var paths = new CosmosPath?[fields.size()];

            for (var i = 0; i < paths.Length; i++)
            {
                var name = ((org.apache.calcite.rel.type.RelDataTypeField)fields.get(i)).getName();

                if (string.Equals(name, DocumentColumnName, StringComparison.Ordinal))
                {
                    paths[i] = root;
                    continue;
                }

                // A derived column addresses the path it was derived from, however deep. Anything
                // else names a property directly -- the service's own columns, and a projection's
                // aliases, which are bound the same way.
                if (TryReadPromotedName(name, out var segments))
                {
                    var path = root;
                    foreach (var segment in segments)
                        path = path.Property(segment);

                    paths[i] = path;
                    continue;
                }

                paths[i] = root.Property(name);
            }

            if (spelled)
                for (var i = 0; i < paths.Length; i++)
                    if (CosmosRexPaths.NamesAnEscape(paths[i]))
                        paths[i] = null;

            return paths;
        }

        /// <summary>
        /// Derives how each field of a scanned row type is to be read back.
        /// </summary>
        /// <remarks>
        /// Only the JSON column differs from the declared type. It binds to the document root, as the
        /// derived columns do, so nothing about the path tells them apart — and read as the <c>VARCHAR</c>
        /// it is declared, an object would be refused. It is read as the JSON the service sent instead.
        /// </remarks>
        /// <param name="rowType">The row type to describe.</param>
        /// <returns>The readings, indexed by field ordinal.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="rowType"/> is <c>null</c>.</exception>
        public static IReadOnlyList<CosmosReading> BindReadings(org.apache.calcite.rel.type.RelDataType rowType)
        {
            if (rowType is null)
                throw new ArgumentNullException(nameof(rowType));

            var fields = rowType.getFieldList();
            var readings = new CosmosReading[fields.size()];

            for (var i = 0; i < readings.Length; i++)
            {
                var name = ((org.apache.calcite.rel.type.RelDataTypeField)fields.get(i)).getName();
                readings[i] = string.Equals(name, DocumentColumnName, StringComparison.Ordinal) ? CosmosReading.Json : CosmosReading.Typed;
            }

            return readings;
        }

        /// <summary>
        /// Refuses a row carrying a column the reader has no reading for.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The statement and the reader are one contract, and this is where the two halves are
        /// held together.</b> <see cref="BindReadings"/> says how each field is to be read; this says
        /// whether it <em>can</em> be. A column whose type
        /// <see cref="Client.CosmosJson.CanRead(org.apache.calcite.rel.type.RelDataType?)"/> answers
        /// no for is a statement that renders, executes, and fails on the first row — which is #149,
        /// and which cost what it cost because of when it failed rather than that it failed. A read
        /// that has begun has already sent a caller <c>200</c> and the headers, so the body is
        /// truncated rather than the request refused; raised here the statement does not prepare, and
        /// a caller gets an error it can still act on.
        /// </para>
        /// <para>
        /// <b>Second of two, and the one that cannot be gone around.</b>
        /// <see cref="Sql.CosmosRexTranslator.TranslateProjection"/> asks the same question of one
        /// expression, which is the better place to ask it: a refusal there is a column left in
        /// process and a query that still answers. But a translator sees expressions, and a row is
        /// assembled by rules — a split, an aggregate, a lookup join, an unnest — each of which
        /// composes a row type of its own. This sees the row the plan actually carries, so a future
        /// rule that composes an unreadable column is caught whether or not it went through the
        /// translator.
        /// </para>
        /// <para>
        /// <b>Only a <see cref="CosmosReading.Typed"/> column is asked about.</b> The other readings
        /// do not consult the declared type at all: <see cref="CosmosReading.Text"/>,
        /// <see cref="CosmosReading.Json"/> and <see cref="CosmosReading.JsonText"/> read what the
        /// service sent, whatever the plan calls it, which is exactly why they exist.
        /// </para>
        /// </remarks>
        /// <param name="rowType">The row the plan carries.</param>
        /// <param name="readings">
        /// How each ordinal is to be read. A list shorter than the row type, or none at all, leaves
        /// every remaining ordinal <see cref="CosmosReading.Typed"/>.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="rowType"/> is <c>null</c>.</exception>
        /// <exception cref="CosmosTranslationException">A column cannot be read.</exception>
        public static void RequireReadableRow(org.apache.calcite.rel.type.RelDataType rowType, IReadOnlyList<CosmosReading>? readings = null)
        {
            if (rowType is null)
                throw new ArgumentNullException(nameof(rowType));

            var fields = rowType.getFieldList();

            for (var i = 0; i < fields.size(); i++)
            {
                if ((readings is not null && i < readings.Count ? readings[i] : CosmosReading.Typed) != CosmosReading.Typed)
                    continue;

                var field = (org.apache.calcite.rel.type.RelDataTypeField)fields.get(i);
                if (Client.CosmosJson.CanRead(field.getType()))
                    continue;

                throw new CosmosTranslationException(
                    $"Output field '{field.getName()}' is typed '{field.getType()}', which this adapter has no reading for, so the statement's rows could not be built.");
            }
        }

        /// <summary>
        /// Derives the binding a node's <em>output</em> carries, by walking the subtree the way
        /// implementation will.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see cref="BindFields"/> answers from a row type alone, which is right only where the field
        /// names are document properties — a scan, or anything above one that preserves the row type. It
        /// is wrong above a projection, whose names are aliases: it invents <c>c.u</c> for a column
        /// named <c>u</c>, and a rule deciding on invented paths can fire on a projection it cannot
        /// render, or check a composite index against paths the container does not have.
        /// </para>
        /// <para>
        /// This walks instead, and mirrors each node's own <c>Implement</c>: a scan binds its row type,
        /// a filter and a sort pass the binding through, a projection rebinds to the paths its
        /// expressions resolve to — <c>null</c> where one computes rather than addresses — and an array
        /// traversal appends an unbound column for the element, which is what makes a sort on it decline
        /// here exactly as it does there. A node it does not know returns <c>false</c>, and the caller
        /// declines rather than guessing.
        /// </para>
        /// </remarks>
        /// <param name="node">The node whose output binding is wanted.</param>
        /// <param name="fields">On success, the binding indexed by field ordinal.</param>
        /// <param name="written">
        /// On success, the clauses the subtree has already written into the statement.
        /// <para>
        /// A projection writes the <c>SELECT</c> and an aggregate that computes nothing writes it as
        /// a <c>DISTINCT</c>; a sort writes the <c>ORDER BY</c>, the <c>OFFSET</c>/<c>LIMIT</c>, or
        /// both, depending on which of them it carries. A filter and an array traversal write none of
        /// them and pass what they were given through — a traversal completes an existing projection
        /// rather than starting one. See <see cref="CosmosClauses"/> for what a caller does with the
        /// answer.
        /// </para>
        /// </param>
        /// <returns><c>true</c> if the binding could be derived; otherwise <c>false</c>.</returns>
        public static bool TryBindOutput(RelNode? node, out IReadOnlyList<CosmosPath?> fields, out CosmosClauses written)
        {
            return TryBindOutput(node, out fields, out _, out _, out written);
        }

        /// <inheritdoc cref="TryBindOutput(RelNode?, out IReadOnlyList{CosmosPath?}, out CosmosClauses)" />
        /// <param name="node">The node whose output binding is wanted.</param>
        /// <param name="fields">On success, the binding indexed by field ordinal.</param>
        /// <param name="readings">
        /// On success, how each output field is read back, indexed by field ordinal — the same list
        /// <see cref="Readings"/> carries once the subtree is implemented, derived the same way. What it
        /// says that the path alone does not is which fields are <em>renderings</em>: a projection of a
        /// SQL/JSON accessor read as text binds to the path underneath, so an operator above it can
        /// address the document, and reads as <see cref="CosmosReading.Text"/>, because the column
        /// carries the rendering and the path the raw value. A comparison written against such a field
        /// is a comparison against the rendering, and the translator holds it to the same test it holds
        /// the accessor itself to; deciding that from the path alone pushed the raw comparison (#83).
        /// </param>
        /// <inheritdoc cref="TryBindOutput(RelNode?, out IReadOnlyList{CosmosPath?}, out CosmosClauses)" />
        /// <param name="node">The node whose output binding is wanted.</param>
        /// <param name="fields">On success, the binding indexed by field ordinal.</param>
        /// <param name="readings">On success, how each output field is read back.</param>
        /// <param name="written">On success, the clauses the subtree has already written.</param>
        public static bool TryBindOutput(RelNode? node, out IReadOnlyList<CosmosPath?> fields, out IReadOnlyList<CosmosReading> readings, out CosmosClauses written)
        {
            return TryBindOutput(node, out fields, out readings, out _, out written);
        }

        /// <param name="ordering">
        /// On success, per ordinal, the path a sort may order by where the ordinal binds to none —
        /// the structural half of the question only, with nothing about the container consulted. What
        /// makes it worth deriving here rather than by a second walk is that the walk is the part that
        /// depends on <em>which</em> tree is looked at: a rule reading one equivalent and the
        /// implementation another would disagree, while the facts half is a pure lookup that cannot.
        /// See <see cref="Rel.CosmosProject.OrderingCandidateOf"/> for what qualifies and
        /// <see cref="Metadata.CosmosServiceOrder"/> for the half left to the caller.
        /// </param>
        /// <param name="written">On success, the clauses the subtree has already written into the statement.</param>
        public static bool TryBindOutput(RelNode? node, out IReadOnlyList<CosmosPath?> fields, out IReadOnlyList<CosmosReading> readings, out IReadOnlyList<CosmosOrdering> ordering, out CosmosClauses written)
        {
            return TryBindOutput(node, out fields, out readings, out ordering, out written, out _);
        }

        /// <param name="node">The node whose output binding is wanted.</param>
        /// <param name="fields">On success, the binding indexed by field ordinal.</param>
        /// <param name="readings">On success, how each output field is read back.</param>
        /// <param name="ordering">On success, per ordinal, the path a sort may order by where the ordinal binds to none.</param>
        /// <param name="written">On success, the clauses the subtree has already written into the statement.</param>
        /// <param name="container">
        /// On success, the container the subtree reads — the scan's, found on the same walk. What a node
        /// binds can depend on what the container says always holds, as a <c>DISTINCT</c>'s does, and
        /// the walk has to ask the question the node asks or it is a second encoding of the answer. See
        /// <see cref="Rel.CosmosAggregate.DistinctKeyBinding"/>. The lookup join asks for it for the
        /// same reason: whether its key's path holds a string is a question about this container, and
        /// a second walk to find it is a second answer to which container that is.
        /// </param>
        internal static bool TryBindOutput(RelNode? node, out IReadOnlyList<CosmosPath?> fields, out IReadOnlyList<CosmosReading> readings, out IReadOnlyList<CosmosOrdering> ordering, out CosmosClauses written, out CosmosContainerMetadata? container)
        {
            return TryBindOutput(node, out fields, out readings, out ordering, out written, out container, resolved: null, elements: null);
        }

        /// <summary>
        /// Binds a correlate's row for the correlate rule's question: the walk of <see cref="TryBindOutput(RelNode?, out IReadOnlyList{CosmosPath?}, out CosmosClauses)"/>
        /// with its elements on, so that the element a traversal yields and a lateral's accessor columns bind
        /// (<see cref="CosmosTraversalColumns"/>), at this correlate and at every one beneath it whose columns surface through
        /// its left.
        /// </summary>
        /// <remarks>
        /// The only binding that names the element a traversal yields (<see cref="CosmosPathSegment.IsYielded"/>), which is read
        /// by the facts graph's question and never handed to a caller that translates, renders or reads a document: every
        /// writer of a path refuses one. Every other caller binds with the elements off. A filter on the way asks no
        /// recheck, since the question reads fields and readings, never what the subtree writes.
        /// </remarks>
        /// <param name="correlate">The correlate, as registered.</param>
        /// <param name="fields">On success, the binding of the correlate's row, indexed by field ordinal.</param>
        /// <param name="readings">On success, how each field of the row is read.</param>
        /// <param name="container">On success, the container the row's documents are read from.</param>
        /// <returns><c>true</c> where the row binds a container; otherwise <c>false</c>.</returns>
        internal static bool TryBindElements(Correlate correlate, out IReadOnlyList<CosmosPath?> fields, out IReadOnlyList<CosmosReading> readings, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out CosmosContainerMetadata? container)
        {
            if (TryBindOutput(correlate, out fields, out readings, out _, out _, out container, resolved: null, elements: new CosmosTraversalColumns()) && container is not null)
                return true;

            container = null;
            return false;
        }

        /// <param name="node">The node whose output binding is wanted.</param>
        /// <param name="fields">On success, the binding indexed by field ordinal.</param>
        /// <param name="readings">On success, how each output field is read back.</param>
        /// <param name="ordering">On success, per ordinal, the path a sort may order by where the ordinal binds to none.</param>
        /// <param name="written">On success, the clauses the subtree has already written into the statement.</param>
        /// <param name="container">On success, the container the subtree reads.</param>
        /// <param name="resolved">The members this walk has resolved a set to, or <c>null</c> before it has resolved one.</param>
        /// <param name="elements">
        /// The binding of a correlate's right columns, which numbers the walk's traversals, where the correlate rule's question
        /// asks for them (<see cref="TryBindElements"/>); <c>null</c>, off, for every other caller.
        /// </param>
        static bool TryBindOutput(RelNode? node, out IReadOnlyList<CosmosPath?> fields, out IReadOnlyList<CosmosReading> readings, out IReadOnlyList<CosmosOrdering> ordering, out CosmosClauses written, out CosmosContainerMetadata? container, HashSet<RelNode>? resolved, CosmosTraversalColumns? elements)
        {
            fields = Array.Empty<CosmosPath?>();
            readings = Array.Empty<CosmosReading>();
            ordering = Array.Empty<CosmosOrdering>();
            written = CosmosClauses.None;
            container = null;

            // In a Volcano plan an input is a set of equivalent expressions rather than one node. Any
            // member binds the same way — they are equivalent — so the one the set was built from will
            // do, and a set with none is not something to guess about. Once two sets merge, as a filter that
            // keeps everything merges with its input, the member a set was built from can read the set
            // itself: a member met twice on one walk is that cycle, and binds nothing rather than recursing.
            if (node is org.apache.calcite.plan.volcano.RelSubset subset)
            {
                node = subset.getOriginal() ?? subset.getBest();
                if (node is not null && (resolved ??= new HashSet<RelNode>(ReferenceEqualityComparer.Instance)).Add(node) == false)
                    return false;
            }

            switch (node)
            {
                case null:
                    return false;

                case TableScan scan when scan.getTable()?.unwrap(typeof(CosmosTable)) is CosmosTable table:
                    fields = BindFields(scan.getRowType(), spelled: CosmosRendering.StoresSpelled(table.Container.ServiceTarget));
                    readings = BindReadings(scan.getRowType());
                    ordering = new CosmosOrdering[fields.Count];
                    container = table.Container;
                    return true;

                // Neither changes the shape of a row, so neither changes what addresses it. A sort
                // does write clauses, though: it is the ORDER BY, the OFFSET/LIMIT, or both, and a
                // Calcite sort carrying only a fetch is a page taken in no particular order.
                case Filter filter:
                {
                    if (TryBindOutput(filter.getInput(), out fields, out readings, out ordering, out written, out container, resolved, elements) == false)
                        return false;

                    // A filter onto it is conjoined with it: see CosmosClauses.Where.
                    written |= CosmosClauses.Where;

                    // A comparison a parameter's value decides is rechecked by the reader, row by row, which only rows
                    // the WHERE filtered can be: see CosmosClauses.Recheck. Read off the rendering graph's admissions of the
                    // condition (CosmosFilterStatement.Rechecks). Not asked while the correlate rule's question binds,
                    // which reads no clause and may hold the element a traversal yields, which no statement reads.
                    if (elements is null && Metadata.CosmosFilterStatement.MayRecheck(filter.getCondition(), fields, readings, container, filter.getCluster().getRexBuilder()))
                        written |= CosmosClauses.Recheck;

                    return true;
                }

                case Sort sort:
                {
                    if (TryBindOutput(sort.getInput(), out fields, out readings, out ordering, out written, out container, resolved, elements) == false)
                        return false;

                    if (sort.getCollation().getFieldCollations().size() > 0)
                        written |= CosmosClauses.OrderBy;

                    if (sort.offset is not null || sort.fetch is not null)
                        written |= CosmosClauses.RowLimit;

                    return true;
                }

                // An aggregate that computes nothing is a DISTINCT, and a distinct's output is the
                // grouping keys themselves — still document paths where nothing was computed. So an
                // operator above one can address them, which is what lets a sort join a DISTINCT in
                // the same statement. But a key some documents lack is grouped as IS_DEFINED(p) ? p :
                // null, which is not the path, and binds nothing — asked here of the same function
                // CosmosAggregate.EmitDistinct binds by, since a rule converting on a path the node
                // then refuses is a plan that fails after the planner has chosen it. An aggregate with
                // calls binds nothing at all: its output is computed and Cosmos can name none of it.
                case Aggregate aggregate when aggregate.getAggCallList().size() == 0 && aggregate.getGroupType() == Aggregate.Group.SIMPLE:
                {
                    if (TryBindOutput(aggregate.getInput(), out var input, out var inputReadings, out _, out written, out container, resolved, elements) == false)
                        return false;

                    // A distinct projects its own keys, and it is a DISTINCT over them: nothing may be
                    // written into that SELECT afterwards without changing what is de-duplicated.
                    written |= CosmosClauses.Projection | CosmosClauses.Distinct;

                    var keys = aggregate.getGroupSet().asList();
                    var paths = new CosmosPath?[aggregate.getRowType().getFieldCount()];
                    var reads = new CosmosReading[paths.Length];

                    for (var i = 0; i < paths.Length && i < keys.size(); i++)
                    {
                        var index = ((java.lang.Integer)keys.get(i)).intValue();
                        paths[i] = CosmosAggregate.DistinctKeyBinding(index >= 0 && index < input.Count ? input[index] : null, container);
                        reads[i] = index >= 0 && index < inputReadings.Count ? inputReadings[index] : CosmosReading.Typed;
                    }

                    fields = paths;
                    readings = reads;
                    ordering = new CosmosOrdering[paths.Length];
                    return true;
                }

                // A window is computed over every row beneath it before anything above it reads one, and no statement can
                // hold it, Cosmos having no window: so nothing above it is a clause of the statement beneath, and a filter
                // over it is no WHERE, to push or to reduce. CosmosProjectRule refuses it for the same reason.
                case Project project when project.containsOver():
                    return false;

                case Project project:
                {
                    if (TryBindOutput(project.getInput(), out var input, out var inputReadings, out _, out written, out container, resolved, elements) == false)
                        return false;

                    written |= CosmosClauses.Projection;

                    var resolver = new CosmosRexPaths(input, spelled: false, inputReadings);
                    var projects = project.getProjects();
                    var paths = new CosmosPath?[projects.size()];
                    var reads = new CosmosReading[projects.size()];
                    var candidates = new CosmosOrdering[projects.size()];

                    for (var i = 0; i < paths.Length; i++)
                    {
                        var expression = (RexNode)projects.get(i);
                        (paths[i], reads[i]) = Projected(expression, resolver, inputReadings);

                        // Derived here because here is where the walk is -- both halves of it are
                        // questions about which expression sits at this ordinal. Whether the container
                        // licenses the path is the caller's pure lookup. See CosmosOrdering.
                        string? chain = null;
                        var held = Metadata.CosmosTemporalParts.None;
                        var candidate = paths[i];

                        if (candidate is null)
                            candidate = CosmosProject.OrderingCandidateOf(expression, resolver, DefaultRootAlias, out chain, out held);

                        candidates[i] = new CosmosOrdering(
                            candidate,
                            CosmosProject.IsSortableAtTheService(expression),
                            CosmosProject.SortableOperandsOf(expression, resolver, DefaultRootAlias),
                            chain,
                            held);
                    }

                    fields = paths;
                    readings = reads;
                    ordering = candidates;
                    return true;
                }

                // An array traversal is a correlated join whose right side contributes the element. The
                // element has no container-rooted path, and the service will not order by one, so it is
                // left unbound rather than named. Either form, through TraversedInput: the converted one
                // had no case here, so a rule that had fired on the logical form threw "The lookup key
                // can no longer be restricted." after the planner had chosen the plan (soundness review,
                // cause K). The element is left unbound in both: CosmosUnnest.Implement binds it to its
                // alias, and the walk knowing less declines and never fails (TODO.md, section 5). The one
                // walk that binds it is the correlate rule's question (TryBindElements), over the Correlate:
                // the element to its array's path and a step no request can spell, and a lateral's accessor
                // columns to the paths they read.
                default:
                    if (TraversedInput(node) is RelNode traversed)
                        return TryBindTraversal(node, traversed, node.getRowType().getFieldCount(), out fields, out readings, out ordering, out written, out container, resolved, elements);

                    return false;
            }
        }

        /// <summary>
        /// Binds one projected expression over its input's binding: the path it resolves to, and how it is read back. The one
        /// reader of a projected column, for the walk's projection arm and a lateral's columns alike
        /// (<see cref="CosmosTraversalColumns"/>).
        /// </summary>
        /// <remarks>
        /// What <c>CosmosProject.Implement</c> records for the same ordinal: an accessor read as text is a rendering of the
        /// path it binds to, and a column passed straight through keeps how it was read. Nothing else here is a rendering that
        /// also binds: a dropped cast binds to nothing, so what it is read as can never be asked. The resolver reads the
        /// input's readings, so an accessor over a field read as text, which Calcite parses, binds nothing, as the translator
        /// refuses it. The element a traversal yields, which only the correlate rule's question binds, passes through as the
        /// field it is and no further: an accessor over it reads its text parsed, which is no path.
        /// </remarks>
        /// <param name="expression">The projected expression, over the input's row.</param>
        /// <param name="resolver">The input's binding, with its readings.</param>
        /// <param name="inputReadings">How each of the input's fields is read.</param>
        internal static (CosmosPath? Path, CosmosReading Reading) Projected(RexNode expression, CosmosRexPaths resolver, IReadOnlyList<CosmosReading> inputReadings)
        {
            var path = resolver.TryResolvePath(expression, out var resolved) && resolved is not null && (resolved.HasYielded == false || expression is RexInputRef) ? resolved : null;
            return (path,
                path is not null && CosmosRexShapes.IsTextJsonValue(expression) ? CosmosReading.Text
                : path is not null && CosmosRexShapes.IsPlainJsonQuery(expression) ? CosmosReading.JsonText
                : expression is RexInputRef reference && reference.getIndex() >= 0 && reference.getIndex() < inputReadings.Count ? inputReadings[reference.getIndex()]
                : CosmosReading.Typed);
        }

        /// <summary>
        /// Returns the input whose documents an array traversal traverses, or <c>null</c> where the
        /// node is not a traversal.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A traversal has two forms, and every walk through one has to know both.</b> A rule sees the
        /// <c>Correlate</c> Calcite builds; implementation sees the <see cref="CosmosUnnest"/> the rule
        /// converted it to, which is a <c>SingleRel</c> and not a <c>Correlate</c>. A walk that knows
        /// one answers for the logical subtree and declines the converted one, and where a question is
        /// asked of both — the lookup join asks it of the rule's subtree and again in
        /// <c>CosmosLookupJoin.Prepare</c> — a rule that fired is a plan that fails to implement.
        /// </para>
        /// <para>
        /// That happened twice. The binding walk knew only the <c>Correlate</c> (soundness review,
        /// cause K); fixed there alone, the lookup join rule's own walks — the container a key's
        /// facts are read from, and the cast a <c>UUID</c> key is restricted through — still knew only
        /// the <c>Correlate</c>, and a text key over a declared string or a <c>UUID</c> key through a
        /// traversal failed the same way. So the question is asked here, once, and every walk asks it.
        /// </para>
        /// </remarks>
        /// <param name="node">The node.</param>
        /// <returns>The traversed input, or <c>null</c>.</returns>
        internal static RelNode? TraversedInput(RelNode? node) => node switch
        {
            Correlate correlate => correlate.getLeft(),
            CosmosUnnest unnest => unnest.getInput(),
            _ => null,
        };

        /// <summary>
        /// Binds an array traversal's output: the input's fields as they were, then the element,
        /// unbound but in the correlate rule's question (<paramref name="elements"/>).
        /// </summary>
        /// <remarks>
        /// One method for the two forms a traversal takes — the <c>Correlate</c> a rule sees and the
        /// <see cref="CosmosUnnest"/> implementation sees — so that every walk but the correlate rule's
        /// question binds them alike. A traversal writes no clause of its own: it completes a projection
        /// beneath it rather than starting one. That question, which renders nothing, binds a
        /// <c>Correlate</c>'s right columns too (<see cref="CosmosTraversalColumns"/>): the element to the
        /// array's path and a step no request can spell, and a lateral's accessor columns to the paths they
        /// read.
        /// </remarks>
        static bool TryBindTraversal(RelNode traversal, RelNode input, int fieldCount, out IReadOnlyList<CosmosPath?> fields, out IReadOnlyList<CosmosReading> readings, out IReadOnlyList<CosmosOrdering> ordering, out CosmosClauses written, out CosmosContainerMetadata? container, HashSet<RelNode>? resolved, CosmosTraversalColumns? elements)
        {
            fields = Array.Empty<CosmosPath?>();
            readings = Array.Empty<CosmosReading>();
            ordering = Array.Empty<CosmosOrdering>();

            if (TryBindOutput(input, out var left, out var leftReadings, out _, out written, out container, resolved, elements) == false)
                return false;

            var paths = new CosmosPath?[fieldCount];
            var reads = new CosmosReading[paths.Length];
            for (var i = 0; i < paths.Length; i++)
            {
                paths[i] = i < left.Count ? left[i] : null;
                reads[i] = i < leftReadings.Count ? leftReadings[i] : CosmosReading.Typed;
            }

            if (elements is not null && traversal is Correlate correlate)
                elements.Bind(correlate, left, leftReadings, paths, reads);

            fields = paths;
            readings = reads;
            ordering = new CosmosOrdering[paths.Length];
            return true;
        }

        readonly RexBuilder _rexBuilder;
        readonly CosmosContainerMetadata _container;
        readonly CosmosParameterList _parameters = new();
        readonly CosmosQueryBuilder _query;

        IReadOnlyList<CosmosPath?> _fields;
        int _unnestAliases;

        /// <summary>
        /// Initializes a new instance.
        /// </summary>
        /// <param name="rexBuilder">Used when translating expressions.</param>
        /// <param name="container">The container being queried.</param>
        /// <param name="rootAlias">The alias to bind the container to, or <c>null</c> for <see cref="DefaultRootAlias"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="rexBuilder"/> or <paramref name="container"/> is <c>null</c>.</exception>
        public CosmosImplementor(RexBuilder rexBuilder, CosmosContainerMetadata container, string? rootAlias = null)
        {
            _rexBuilder = rexBuilder ?? throw new ArgumentNullException(nameof(rexBuilder));
            _container = container ?? throw new ArgumentNullException(nameof(container));

            var alias = string.IsNullOrEmpty(rootAlias) ? DefaultRootAlias : rootAlias;
            _query = new CosmosQueryBuilder(container.Name, alias) { StoresSpelled = CosmosRendering.StoresSpelled(container.ServiceTarget) };

            // Until a scan binds the row type, the sole field is the document itself. This is the
            // binding the row model starts from.
            _fields = new[] { CosmosPath.Root(alias) };
        }

        /// <summary>
        /// Gets the container being queried.
        /// </summary>
        public CosmosContainerMetadata Container => _container;

        /// <summary>
        /// Gets the builder expressions are translated with.
        /// </summary>
        internal RexBuilder RexBuilder => _rexBuilder;

        /// <summary>
        /// Gets the statement under construction.
        /// </summary>
        public CosmosQueryBuilder Query => _query;

        /// <summary>
        /// Gets the parameters bound so far.
        /// </summary>
        public CosmosParameterList Parameters => _parameters;

        /// <summary>
        /// Gets the alias bound to the container.
        /// </summary>
        public string RootAlias => _query.RootAlias;

        /// <summary>
        /// Gets a path rooted at the container alias.
        /// </summary>
        public CosmosPath Root => CosmosPath.Root(_query.RootAlias);

        /// <summary>
        /// Gets or sets the binding from input field ordinal to document path.
        /// </summary>
        /// <remarks>
        /// An entry is <c>null</c> where the field has no document path — a projection of a computed
        /// expression, which addresses nothing Cosmos can name. That is per-ordinal rather than
        /// per-binding: one computed column does not stop a downstream operator referring to the plain
        /// paths beside it, and the operator declines only if it actually reads the computed one.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The value is <c>null</c>.</exception>
        public IReadOnlyList<CosmosPath?> Fields
        {
            get => _fields;
            set
            {
                _fields = value ?? throw new ArgumentNullException(nameof(value));

                // A rebinding is a new set of output fields, so whatever was recorded about how to read
                // the old ones no longer describes anything. Cleared here rather than at each of the
                // nodes that rebind, so that a node which does not think about readings cannot inherit
                // one and render a value as text that was never cast.
                _readings = Array.Empty<CosmosReading>();
                _sortableExpressions = Array.Empty<string?>();
                _renderedExpressions = Array.Empty<string?>();
                _orderings = Array.Empty<CosmosOrdering>();
            }
        }

        IReadOnlyList<string?> _sortableExpressions = Array.Empty<string?>();
        IReadOnlyList<string?> _renderedExpressions = Array.Empty<string?>();
        IReadOnlyList<CosmosOrdering> _orderings = Array.Empty<CosmosOrdering>();

        /// <summary>
        /// Gets or sets, per output field, how it may take part in an <c>ORDER BY</c> where it binds
        /// to no path in <see cref="Fields"/>: what <see cref="TryBindOutput(RelNode?, out IReadOnlyList{CosmosPath?}, out IReadOnlyList{CosmosReading}, out IReadOnlyList{CosmosOrdering}, out CosmosClauses)"/>
        /// derives for the same ordinal.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A weaker claim than a binding, and deliberately so.</b> <see cref="Fields"/> says an
        /// ordinal <em>is</em> a path, which licenses every operator that can name one. A candidate's
        /// path says only that ordering by it orders the rows the way ordering by the column would —
        /// which is true of a conversion the stored form preserves the order of, and of nothing else. A
        /// filter or a partition key must not read it: <c>CAST(&lt;path&gt; AS UUID) = …</c> has its own
        /// rewrite, and the guarded accessor the column renders as is not the raw value the path holds.
        /// </para>
        /// <para>
        /// <b>Two conditions, and the second is easy to miss.</b> The path's form has to preserve
        /// order, which is what <see cref="Metadata.CosmosRepresentation.PreservesOrder"/> says. And
        /// the guard the projection renders has to be vacuous — measured, the column comes back as
        /// <c>IS_PRIMITIVE(c.ref) ? c.ref : null</c>, so over a document holding an object there the
        /// column is null while the path is the object, and Cosmos sorts an object above every scalar
        /// while null sorts below them. A path known present and a scalar has no such document, and
        /// that is the same claim the null-placement rule already makes of any sort key.
        /// </para>
        /// <para>
        /// <b>Structural only.</b> Both conditions are asked by the sort, of the facts the sort was
        /// decided under — the filters beneath it, which may be more than the projection's own — so
        /// the projection records the candidate and the sort licenses it, as its rule licensed the
        /// candidate the binding walk derived. See <see cref="Metadata.CosmosOrderOperandKind.Conversion"/>.
        /// </para>
        /// </remarks>
        /// <exception cref="ArgumentNullException">The value is <c>null</c>.</exception>
        public IReadOnlyList<CosmosOrdering> Orderings
        {
            get => _orderings;
            set => _orderings = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// Gets or sets what a projection rendered for each output ordinal, where that is not simply
        /// the path the ordinal binds to.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A projection can render a value the path alone does not describe — a SQL/JSON accessor is
        /// guarded so that an object answers null the way the function does, and the value is then
        /// read as text. A node above it that rebuilds the select list from the binding would emit the
        /// bare path and read the raw value, which is a different answer and, where the plan declared
        /// text and the document holds a number, a failure rather than a difference.
        /// </para>
        /// <para>
        /// So the rendering is recorded beside the binding, and a node that rewrites the select list
        /// prefers it. <see cref="Readings"/> carries the other half — how the value that comes back
        /// is to be read — and the two belong to the same ordinal.
        /// </para>
        /// </remarks>
        public IReadOnlyList<string?> RenderedExpressions
        {
            get => _renderedExpressions;
            set => _renderedExpressions = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// Gets or sets, per output field, the expression a sort may order by where the field is
        /// computed rather than addressed.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Cosmos cannot order by a projection alias, so a sort above a projection ordinarily works by
        /// naming the path underneath — which is what <see cref="Fields"/> carries, and why a computed
        /// column binds to <c>null</c> there and declines the sort. This is the exception: an
        /// expression the service will accept in the clause, recorded so the sort can write it out a
        /// second time rather than refer to it.
        /// </para>
        /// <para>
        /// <b>Only what has been measured to work goes in here.</b> The service refuses an
        /// <c>ORDER BY</c> over a computed expression in general — 400, error 2206 — and admits
        /// <c>ST_DISTANCE</c> as an exception; <c>DateTimeToTicks</c> and <c>IIF</c> were tried and
        /// refused. So <see cref="Rel.CosmosProject"/> records a geodesic distance and nothing else,
        /// and anything absent here declines the sort exactly as it did before.
        /// </para>
        /// </remarks>
        /// <exception cref="ArgumentNullException">The value is <c>null</c>.</exception>
        public IReadOnlyList<string?> SortableExpressions
        {
            get => _sortableExpressions;
            set => _sortableExpressions = value ?? throw new ArgumentNullException(nameof(value));
        }

        IReadOnlyList<CosmosReading> _readings = Array.Empty<CosmosReading>();

        /// <summary>
        /// Gets or sets how each output field is to be read back, where that is not simply as the
        /// field's declared SQL type.
        /// </summary>
        /// <remarks>
        /// Parallel to <see cref="Fields"/> and cleared whenever it is set, so a shorter list than the
        /// row type is not a gap but the ordinary case: every ordinal it does not reach is
        /// <see cref="CosmosReading.Typed"/>. Only <see cref="Rel.CosmosProject"/> sets it, and only for
        /// a column whose cast to text it dropped.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The value is <c>null</c>.</exception>
        public IReadOnlyList<CosmosReading> Readings
        {
            get => _readings;
            set => _readings = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// Gets or sets the partition key values a filter pinned, or <c>null</c> if none did.
        /// </summary>
        /// <remarks>
        /// Set by the first filter that pins every declared partition key path. It affects how the
        /// statement is executed, not what it says.
        /// </remarks>
        public IReadOnlyList<object?>? PartitionKeyValues { get; set; }

        /// <summary>
        /// Gets or sets whether <see cref="PartitionKeyValues"/> covers every declared path.
        /// </summary>
        public bool PartitionKeyIsComplete { get; set; }

        /// <summary>
        /// Allocates a fresh alias for an array traversal.
        /// </summary>
        /// <remarks>
        /// Cosmos requires every alias in a <c>FROM</c> clause to be unique, and a query may
        /// traverse several arrays.
        /// </remarks>
        /// <returns>The alias.</returns>
        public string CreateUnnestAlias() => "t" + (_unnestAliases++).ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Creates a translator bound to the current field bindings and parameter list, under the facts a node carries.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A fresh translator is returned each time so that it always reflects the current
        /// <see cref="Fields"/>; parameters continue to accumulate into the shared list.
        /// </para>
        /// <para>
        /// <b>The facts are the node's, said each time.</b> A clause renders under what its rule decided the rows it reads
        /// satisfy (L1), which it carries; one built otherwise, by hand or by a host's own rule, carries nothing and reads
        /// what the container declares of every document (L0), which holds whatever reads it. That fallback is spelled
        /// here and nowhere else. A projection proves nothing of its own — see <see cref="TranslateCondition"/> for why the
        /// same expression means one thing there and another in a <c>WHERE</c>.
        /// </para>
        /// </remarks>
        /// <param name="carried">The facts the node carries, or <c>null</c> for one built without them.</param>
        /// <param name="ownRow">The correlation variable that stands for the row being bound, where one is in scope.</param>
        /// <returns>The translator.</returns>
        public CosmosRexTranslator CreateTranslator(JsonFactSet? carried, org.apache.calcite.rel.core.CorrelationId? ownRow = null) =>
            new(_rexBuilder, _fields, _parameters, FactsOf(carried), ownRow, _container, _readings);

        /// <summary>
        /// Creates the path readers over the current field bindings, for a node that resolves a path and writes nothing
        /// through a translator. What resolves here is what a translator from <see cref="CreateTranslator"/> resolves.
        /// </summary>
        /// <param name="ownRow">The correlation variable that stands for the row being bound, where one is in scope.</param>
        /// <returns>The path readers.</returns>
        internal CosmosRexPaths CreatePaths(org.apache.calcite.rel.core.CorrelationId? ownRow = null) =>
            new(_fields, CosmosRendering.StoresSpelled(_container.ServiceTarget), _readings, ownRow);

        /// <summary>
        /// Returns the facts a node renders under: those it carries, or for one built without, what the container
        /// declares of every document (L0).
        /// </summary>
        /// <param name="carried">The facts the node carries, or <c>null</c>.</param>
        /// <returns>The facts.</returns>
        internal JsonFactSet FactsOf(JsonFactSet? carried) =>
            carried ?? CosmosOracle.For(_container.Facts).Declared;

        /// <summary>
        /// Visits an input node, allowing it to contribute to this implementor.
        /// </summary>
        /// <param name="input">The node to visit.</param>
        /// <exception cref="ArgumentNullException"><paramref name="input"/> is <c>null</c>.</exception>
        /// <exception cref="CosmosTranslationException"><paramref name="input"/> is not in the Cosmos convention.</exception>
        public void Visit(RelNode input)
        {
            if (input is null)
                throw new ArgumentNullException(nameof(input));

            if (input is not CosmosRel rel)
                throw new CosmosTranslationException($"Node '{input.getRelTypeName()}' is not in the Cosmos convention.");

            // The subtree's root, the first node visited, whose parameters the statement answers for (Unsent).
            _root ??= input;

            // Branch-only, 3B's census of row C2 (deleted at b16): the subtree's root, the first node this implementor visits.
            if (_planned == false)
            {
                _planned = true;
                if (CosmosRenderingCapture.Armed)
                    CosmosRenderingCapture.Observer?.Planned(input, _container);
            }

            rel.Implement(this);
        }

        bool _planned;

        RelNode? _root;

        /// <summary>
        /// Reads a row limit written into the plan, binding a parameter where the count is one.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The plan needs the <em>type</em> and not the count. A literal carries its own; a dynamic
        /// parameter carries an ordinal, and an integer parameter is as pushable as an integer
        /// constant because the service binds one exactly as it binds the other — measured, both
        /// <c>OFFSET @skip LIMIT @take</c> and <c>SELECT TOP @take</c> run. Asking for the count
        /// instead is what made a parameterised <c>FETCH</c> throw.
        /// </para>
        /// <para>
        /// <b>A count is the rows Calcite's limit takes for it</b> (<see cref="Sql.CosmosRowLimit.Rows"/>): a literal's is
        /// read now, and a parameter's slot carries its clause and the planner's rounding policy, so that
        /// <see cref="Client.CosmosQueries.Bind"/> reads it so when the value arrives.
        /// </para>
        /// <para>
        /// Bound through the same list every other parameter goes through, so the value is filled in
        /// where every other value is — see <see cref="Sql.CosmosDynamicValue"/>.
        /// </para>
        /// </remarks>
        /// <param name="rel">The node the count belongs to, whose planner's context holds the rounding policy.</param>
        /// <param name="node">The plan's <c>fetch</c> or <c>offset</c> expression.</param>
        /// <param name="clause"><c>FETCH</c> or <c>OFFSET</c>.</param>
        /// <returns>The limit.</returns>
        /// <exception cref="CosmosTranslationException">The expression is neither a literal nor a parameter.</exception>
        public Sql.CosmosRowLimit RowLimit(RelNode rel, RexNode node, string clause)
        {
            var rounding = (org.apache.calcite.adapter.enumerable.FetchOffsetRoundingPolicy?)rel.getCluster().getPlanner().getContext()
                .unwrap((java.lang.Class)typeof(org.apache.calcite.adapter.enumerable.FetchOffsetRoundingPolicy));

            if (node is RexLiteral literal)
                return Sql.CosmosRowLimit.Rows(RexLiteral.bigDecimalValue(literal), clause, rounding);

            if (node is org.apache.calcite.rex.RexDynamicParam parameter)
                return Sql.CosmosRowLimit.Bound(_parameters.Add(new Sql.CosmosDynamicValue(parameter.getIndex()) { RowCount = clause, RowCountRounding = rounding }));

            throw new CosmosTranslationException("A row limit is neither a literal nor a parameter.");
        }

        /// <summary>
        /// Renders a <em>predicate</em>, which may lean on what the container knows about the
        /// documents it keeps.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Separate from a value's rendering because the facts a node establishes are
        /// only established by a predicate. The equality in <c>SELECT x = 'B'</c> asserts nothing
        /// about <c>x</c>; the same equality in a <c>WHERE</c> asserts it of every row that survives,
        /// and reading the first as the second would prove things the query never said.
        /// </para>
        /// <para>
        /// Each conjunct is rendered from the facts its siblings applied beside it establish — the
        /// stratum the filter rule admitted it from, read off the same statement
        /// (<see cref="Metadata.CosmosFilterStatement"/>) — so what was pushed is what renders.
        /// </para>
        /// </remarks>
        /// <param name="condition">The predicate.</param>
        /// <returns>The rendered condition.</returns>
        public string TranslateCondition(RexNode condition) =>
            Metadata.CosmosFilterStatement.Of(condition, _fields, _readings, _container, _rexBuilder, RootAlias).Translate(_parameters);

        /// <summary>
        /// Renders the accumulated statement.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Where a node recorded an order the plan proved only around anchors, or a translator a comparison a parameter's
        /// value decides, the statement carries the program that completes it (<see cref="CosmosOrderProgram"/>), and
        /// selects each value its reader checks — see <see cref="OrderProgram"/>.
        /// </para>
        /// <para>
        /// Where the printer recorded a conjunct a value no target can be sent would fail, the statement carries it too,
        /// and, where the reader rechecks one, the fallback statement it is read through, written after the statement
        /// itself, which they leave as it is — see <see cref="Fallbacks"/>.
        /// </para>
        /// </remarks>
        /// <param name="fallbacks">Whether the statement carries those conjuncts: <c>false</c> for a lookup's probe, which
        /// binds and reads each batch's statement itself, so that a value no target can be sent fails it by name, and
        /// neither of the two statements it writes selects a member for a recheck it never makes.</param>
        /// <returns>The statement text and its bound parameters.</returns>
        /// <exception cref="InvalidOperationException">The accumulated clauses form a statement Cosmos does not accept.</exception>
        public CosmosQuery Build(bool fallbacks = true)
        {
            var program = OrderProgram();
            var query = new CosmosQuery(_query.Build(), _parameters.Parameters, PartitionKeyValues, MaxItemCount(), PointReadId(), PartitionKeyIsComplete, PointReadIds(), program,
                _parameters.Stored.Count > 0 ? new List<string>(_parameters.Stored) : null, SendsNothing(), Unsent: Unsent());

            return fallbacks ? Fallbacks(query, program) : query;
        }

        /// <summary>
        /// Gives a statement the conjuncts a value no target can be sent would fail (<see cref="CosmosSlotFallback"/>), and
        /// the fallback statement the reader rechecks one of them through, or returns it as it is where there are none.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The statement sent is unchanged.</b> It is built first, and only then are the members a recheck reads
        /// selected, into the fallback alone: the statement without its page, beside the program's members where it
        /// carries a program, read only when a value needs it (<see cref="CosmosQuery.Fallback"/>). So a text equality
        /// whose values can be sent is sent exactly as it was, with no member and no program.
        /// </para>
        /// <para>
        /// <b>A recheck needs the statement's rows, one each, as constructed</b> — legality, as <see cref="OrderProgram"/>'s
        /// throw states it for a comparison: an entry carrying one is given only where no grouping, <c>DISTINCT</c>, flat
        /// projection or rank stands above and the statement constructs its rows, which the converter's projection does
        /// before it builds. Anywhere else it is left out, and its value fails the statement by name at the bind, as it did
        /// before. A pushed weakening's entry needs no rows: Calcite's own filter above holds the conjunct, so it is kept
        /// wherever it was written. The entries are never among the program's comparisons, so they never reach that throw.
        /// </para>
        /// <para>
        /// <b>A value already selected is read again.</b> A comparison's path or a predicate the program, or an entry before,
        /// selects is read from that member, so the fallback statement selects each value once.
        /// </para>
        /// </remarks>
        CosmosQuery Fallbacks(CosmosQuery query, CosmosOrderProgram? program)
        {
            if (_parameters.Fallbacks.Count == 0)
                return query;

            var members = new Dictionary<(string Prefix, string Expression), string>();
            if (program is not null)
            {
                foreach (var comparison in program.Comparisons)
                    members.TryAdd(("c", comparison.Expression), comparison.Member!);
                foreach (var recheck in program.Rechecks)
                    Selections(recheck, members);
            }

            var rows = _query.HasProjection && (_query.Distinct || _query.HasGroupBy || _query.FlatProjection || _query.HasOrderByRank) == false;
            var entries = new List<CosmosSlotFallback>(_parameters.Fallbacks.Count);
            foreach (var entry in _parameters.Fallbacks)
                if (entry.Recheck is null)
                    entries.Add(entry);
                else if (rows)
                    entries.Add(entry with { Comparisons = entry.Comparisons.Select(c => c with { Member = Reserve("c", c.Expression, members) }).ToList(), Recheck = Selected(entry.Recheck, members) });

            if (entries.Count == 0)
                return query;

            var fallback = entries.Any(e => e.Recheck is not null)
                ? (program ?? new CosmosOrderProgram([], false, _query.Offset, _query.Fetch, "", [], [], [])) with { Unpaged = _query.BuildUnpaged() }
                : null;

            return query with { Fallbacks = entries, Fallback = fallback };
        }

        readonly List<(RexNode Condition, IReadOnlyList<CosmosPath?> Fields, IReadOnlyList<CosmosReading> Readings)> _filtered = new();

        /// <summary>
        /// Records a condition a filter conjoins into the statement's <c>WHERE</c>, as it is sent, read through the binding
        /// current where it is written.
        /// </summary>
        /// <param name="condition">The condition the filter sends.</param>
        internal void Filtered(RexNode condition) =>
            _filtered.Add((condition ?? throw new ArgumentNullException(nameof(condition)), _fields, _readings));

        /// <summary>
        /// Returns the parameters Calcite's plan of the subtree reads over every row that no slot of the statement binds
        /// (<see cref="CosmosQuery.Unsent"/>), or <c>null</c> for none; a guard's slot binds no value.
        /// </summary>
        IReadOnlyList<CosmosDynamicValue>? Unsent()
        {
            if (_root is null)
                return null;

            var bound = _parameters.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Where(s => s.Presence == false).Select(s => (long)s.Ordinal).ToHashSet();
            var unsent = CosmosCalcParameters.Of(_root, bound);
            return unsent.Count > 0 ? unsent : null;
        }

        /// <summary>
        /// Determines whether the statement need not be sent: its <c>WHERE</c> keeps no document the declaration admits and
        /// fails on none, so the service would answer it with no document, and over no document it answers no row.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Asked once, of the WHERE as sent.</b> Each filter's condition as it is written into the statement, the
        /// conjuncts of several joined as one statement, each over its own binding
        /// (<see cref="CosmosRowFacts.KeepsNothing"/>). The facts graph answers it under
        /// <see cref="OracleLicence.Reduce"/>: no document the declaration admits makes the WHERE true, and none makes
        /// anything in it raise. Calcite's own reading of a condition as never true is not asked: on a cell where Calcite
        /// raises the service may answer anything, so only a WHERE that also raises nowhere is one the service answers with
        /// no document. The facts graph reads a parameter as any value, null among them, so the answer holds of every
        /// binding.
        /// </para>
        /// <para>
        /// <b>Not of a scalar aggregate.</b> One with no grouping answers one row over no document, the count's 0, so it is
        /// sent; what the service answers it with is not measured per aggregate (<c>TODO.md</c>).
        /// </para>
        /// </remarks>
        bool SendsNothing()
        {
            if (_filtered.Count == 0 || _query.FlatProjection && _query.HasGroupBy == false)
                return false;

            var statements = _filtered.ConvertAll(f => Metadata.CosmosFilterStatement.Of(f.Condition, f.Fields, f.Readings, _container, _rexBuilder, RootAlias));
            return statements.Count == 1 ? statements[0].IsContradictory : CosmosRowFacts.KeepsNothing(statements, _container);
        }

        readonly List<(string Expression, CosmosOrderedKey Key)> _anchoredKeys = new();

        readonly List<(string Expression, CosmosOrderExtreme Extreme)> _anchoredExtremes = new();

        /// <summary>
        /// Records the keys of a sort the service is handed whose order is proved only around anchors: every key written,
        /// in order, for the reader to compare and to check.
        /// </summary>
        /// <param name="keys">Each key's expression as the statement orders by it, and the key as the question decided it:
        /// its <see cref="CosmosOrderedKey.Member"/> the member of a returned row holding its value where the statement
        /// already selects it under its own name, which a <c>DISTINCT</c> does, or <c>null</c> for one to be
        /// selected.</param>
        internal void OrderAnchored(IEnumerable<(string Expression, CosmosOrderedKey Key)> keys)
        {
            if (_anchoredKeys.Count > 0)
                throw new CosmosTranslationException("A sort has already been applied.");

            _anchoredKeys.AddRange(keys);
        }

        /// <summary>
        /// Records an extreme the service computes whose answer is Calcite's only where it is an anchor.
        /// </summary>
        /// <param name="expression">Its argument, as the statement names it.</param>
        /// <param name="extreme">The extreme, its <see cref="CosmosOrderExtreme.Reread"/> <c>null</c>: the statement
        /// that reads the argument again is rendered with the rest.</param>
        internal void ExtremeAnchored(string expression, CosmosOrderExtreme extreme) =>
            _anchoredExtremes.Add((expression, extreme));

        /// <summary>
        /// Assembles what the reader of the statement does to complete the proofs the plan could not, or returns
        /// <c>null</c> where there are none.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A value the reader checks is selected under a name no column has.</b> The rows a sort orders need not carry
        /// its keys — <c>SELECT c.id … ORDER BY s</c> — and a comparison's path need not be a column either, so each is
        /// added to the projection as a member of its own, <c>"$k0": c.s</c>, under a name no column the statement
        /// selects has. The row builders read a row by its columns' names, so they never see one, and nothing else reads the
        /// row: a point read is never offered beside an order or a comparison, a lookup's statement carries no program
        /// (<see cref="Rel.Convert.CosmosLookupJoinRule"/> declines one beneath it), and a <c>DISTINCT</c> is given none —
        /// a member it de-duplicated by would change what it returns. A <c>DISTINCT</c> already selects its keys, as SQL
        /// requires, and they are read where it put them; a comparison beneath one is declined by the rules
        /// (<see cref="CosmosClauses.Recheck"/>), and the same for a grouping, which leaves no row of the comparison's to
        /// recheck.
        /// </para>
        /// <para>
        /// <b>The fallback is the same statement without its page</b>, rendered after the members are added so that it
        /// selects them too. The comparisons are weakened in it by the reader, which alone knows which parameters are no
        /// anchors, and the conjunct each sits in is rechecked whole: a predicate beside one under an <c>OR</c> is
        /// selected as a member of its own, <c>"$b0": (c.s = @p1)</c>, and read back as the service answers it
        /// (<see cref="CosmosRecheck"/>).
        /// </para>
        /// </remarks>
        CosmosOrderProgram? OrderProgram()
        {
            var comparisons = _parameters.Comparisons;
            if (_anchoredKeys.Count == 0 && comparisons.Count == 0 && _anchoredExtremes.Count == 0)
                return null;

            // What the rules decline, checked again where breaking it would answer wrongly rather than fail: a recheck needs
            // the rows the comparison filtered, one each.
            if (comparisons.Count > 0 && (_query.Distinct || _query.HasGroupBy || _query.FlatProjection || _query.HasOrderByRank))
                throw new CosmosTranslationException("A comparison whose parameter decides its exactness cannot be rechecked beneath a grouping, a DISTINCT or a rank.");

            if (_anchoredKeys.Count > 0 && _query.Distinct == false && _query.FlatProjection)
                throw new CosmosTranslationException("An order checked as the rows arrive needs the rows it orders.");

            var keys = new List<CosmosOrderedKey>(_anchoredKeys.Count);
            foreach (var (expression, key) in _anchoredKeys)
                keys.Add(key with { Member = key.Member ?? Reserve("k", expression) });

            var rechecked = new List<CosmosOrderComparison>(comparisons.Count);
            foreach (var comparison in comparisons)
                rechecked.Add(comparison with { Member = Reserve("c", comparison.Expression) });

            // A predicate beside a comparison in its conjunct is read back as the service answers it.
            var conjuncts = new List<CosmosRecheck>(_parameters.Rechecks.Count);
            foreach (var conjunct in _parameters.Rechecks)
                conjuncts.Add(Selected(conjunct));

            var extremes = new List<CosmosOrderExtreme>(_anchoredExtremes.Count);
            foreach (var (expression, extreme) in _anchoredExtremes)
                extremes.Add(extreme with { Reread = _query.BuildValues(expression, extreme.Ordered, extreme.Max) });

            return new CosmosOrderProgram(keys, _query.Distinct, _query.Offset, _query.Fetch, _query.BuildUnpaged(), rechecked, conjuncts, extremes);
        }

        /// <summary>
        /// Selects the members a rechecked conjunct reads back as the service answered them: each predicate leaf's.
        /// </summary>
        CosmosRecheck Selected(CosmosRecheck node) => node.Kind switch
        {
            CosmosRecheckKind.Predicate => node with { Member = Reserve("b", node.Expression!) },
            CosmosRecheckKind.Comparison => node,
            _ => node with { Operands = node.Operands.Select(Selected).ToList() },
        };

        /// <summary>
        /// Selects the members a rechecked conjunct reads back, reading again a predicate <paramref name="members"/> already
        /// names.
        /// </summary>
        CosmosRecheck Selected(CosmosRecheck node, Dictionary<(string Prefix, string Expression), string> members) => node.Kind switch
        {
            CosmosRecheckKind.Predicate => node with { Member = Reserve("b", node.Expression!, members) },
            CosmosRecheckKind.Comparison => node,
            _ => node with { Operands = node.Operands.Select(o => Selected(o, members)).ToList() },
        };

        /// <summary>
        /// Records the member each predicate of a rechecked conjunct is read back from.
        /// </summary>
        static void Selections(CosmosRecheck node, Dictionary<(string Prefix, string Expression), string> members)
        {
            if (node.Kind == CosmosRecheckKind.Predicate)
                members.TryAdd(("b", node.Expression!), node.Member!);

            foreach (var operand in node.Operands)
                Selections(operand, members);
        }

        /// <summary>
        /// Reads a value from the member <paramref name="members"/> already names for it, or selects it under a new one
        /// (<see cref="Reserve(string, string)"/>) and records it there.
        /// </summary>
        string Reserve(string prefix, string expression, Dictionary<(string Prefix, string Expression), string> members)
        {
            if (members.TryGetValue((prefix, expression), out var member))
                return member;

            return members[(prefix, expression)] = Reserve(prefix, expression);
        }

        /// <summary>
        /// Selects a value the reader checks under a member no column of the statement is named: the first of <c>$k0</c>,
        /// <c>$k1</c> and so on, or of <c>$c0</c> and on, that nothing the statement selects already has.
        /// </summary>
        string Reserve(string prefix, string expression)
        {
            // The reader reads a row's members, and a member beside the document needs the row constructed: the converter
            // projects every output field before it builds (CosmosConverters.GenerateQuery).
            if (_query.HasProjection == false)
                throw new CosmosTranslationException("A statement whose rows the reader checks has to construct them: it is built after its projection.");

            var ordinal = 0;
            while (_query.HasProperty("$" + prefix + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                ordinal++;

            var name = "$" + prefix + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _query.SelectProperty(name, expression);
            return name;
        }

        /// <summary>
        /// Gets or sets the <c>id</c> a filter pinned alongside a complete partition key, or <c>null</c>.
        /// </summary>
        /// <remarks>
        /// Set by a filter whose predicate says nothing beyond those equalities. Whether it is acted on
        /// is <see cref="Build"/>'s decision, because the predicate is only half the question.
        /// </remarks>
        public string? PointReadCandidate { get; set; }

        /// <summary>
        /// Gets or sets the distinct <c>id</c>s a filter pinned as a set alongside a complete
        /// partition key, or <c>null</c>.
        /// </summary>
        /// <remarks>
        /// The batch counterpart of <see cref="PointReadCandidate"/>, set by a filter whose predicate
        /// is exactly <c>pk = … AND id IN (…)</c>, and acted on under the same conditions.
        /// </remarks>
        public IReadOnlyList<string>? PointReadSetCandidate { get; set; }

        /// <summary>
        /// Gets or sets the <c>WHERE</c> the statement carried when a filter offered
        /// <see cref="PointReadCandidate"/> or <see cref="PointReadSetCandidate"/>, or <c>null</c>.
        /// </summary>
        /// <remarks>
        /// What the candidate was extracted from is one filter's condition; what a read must answer
        /// is the statement's whole <c>WHERE</c>. The filter offers only where its condition is all
        /// of it, and records the text here, so a filter conjoining afterwards is a <c>WHERE</c>
        /// that no longer matches and withdraws the read at <see cref="Build"/>.
        /// </remarks>
        public string? PointReadPredicate { get; set; }

        /// <summary>
        /// Returns the <c>id</c>s to read as a batch, under exactly the conditions
        /// <see cref="PointReadId"/> applies to a single one: every clause beyond the pinned
        /// predicate rules the reads out, a batch of blind reads being no less blind.
        /// </summary>
        IReadOnlyList<string>? PointReadIds()
        {
            if (PointReadSetCandidate is null || ReadsAnswerTheStatement() == false)
                return null;

            return PointReadSetCandidate;
        }

        /// <summary>
        /// Returns the <c>id</c> to read directly, or <c>null</c> where the statement asks for something
        /// a point read cannot answer.
        /// </summary>
        /// <remarks>
        /// See <see cref="ReadsAnswerTheStatement"/> for what that excludes.
        /// </remarks>
        string? PointReadId()
        {
            if (PointReadCandidate is null || ReadsAnswerTheStatement() == false)
                return null;

            return PointReadCandidate;
        }

        /// <summary>
        /// Determines whether reading the pinned documents, one row each, answers what the statement
        /// asks.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A point read returns one document, whole and unfiltered, and a batch of them one row per
        /// document. So every clause beyond the pinned predicate rules them out: a row limit and an
        /// ordering describe a result set rather than a document, a grouping or an aggregate collapses
        /// one, an array traversal returns a row per element rather than a row per document, and
        /// <c>DISTINCT</c> returns one row per <em>value</em>.
        /// </para>
        /// <para>
        /// <b>The single and the batch read ask the same question, so they ask it here.</b> They used
        /// to list the clauses twice, and both lists missed <c>DISTINCT</c>. Over two documents
        /// sharing a value, <c>SELECT DISTINCT … WHERE pk = … AND id IN ('1', '2')</c> came back as
        /// two identical rows, measured on the emulator: the value was a path present on every
        /// document, so the distinct bound it and the converter could read it out of each document,
        /// which is exactly the case where nothing else stopped the read. A distinct of a path some
        /// documents lack computes its key, and that withdrew the read by accident.
        /// </para>
        /// <para>
        /// An aggregate is named by what it writes. One with calls is the only writer of a flat
        /// select list, and a whole-set <c>COUNT</c> writes no <c>GROUP BY</c>, so the flat list is
        /// what says one is there. Its outputs bind nothing, which already withdraws the read at the
        /// converter, but a read withdrawn there by accident is the defect above.
        /// </para>
        /// <para>
        /// <b>The predicate is the statement's, not the filter's.</b> The extractor reads the
        /// condition of the filter that offers the read, and that condition was taken to be the whole
        /// <c>WHERE</c>. It is not where a view's <c>WHERE</c> is queried from outside by partition
        /// key and <c>id</c>: two filters reach the service and conjoin into one <c>WHERE</c>, and the
        /// read ignores half of it. Measured on the emulator, a view excluding every document with a
        /// price returned the one it excluded (review probe H6c), and the other order, a filter above
        /// the one that offered, returned both documents of a batch where the query returned one
        /// (H5b). So the read stands only where the <c>WHERE</c> is still the one it was offered
        /// for — see <see cref="PointReadPredicate"/>.
        /// </para>
        /// <para>
        /// The projection is the exception — the converter can read paths out of the document itself —
        /// and it is checked there rather than here, because only the converter knows whether every
        /// output field is a path, rendered as one and read as its declared type. See
        /// <c>CosmosConverters.DocumentRowBuilder</c> for the fields that are not, the document column
        /// among them.
        /// </para>
        /// </remarks>
        bool ReadsAnswerTheStatement() =>
            string.Equals(_query.Where, PointReadPredicate, StringComparison.Ordinal)
            && _query.Distinct == false
            && _query.FlatProjection == false
            && _query.HasGroupBy == false
            && _query.HasOrderBy == false
            && _query.HasOrderByRank == false
            && _query.HasRowLimit == false
            && _query.HasUnnest == false;

        /// <summary>
        /// Returns the most rows the statement can return, or <c>null</c> where it is unbounded.
        /// </summary>
        /// <remarks>
        /// <c>OFFSET n LIMIT m</c> yields at most <c>m</c> rows, but the service must still walk the
        /// <c>n</c> it skips, so the page worth asking for is <c>n + m</c>. <c>TOP n</c> is <c>n</c>.
        /// An aggregation collapses its input and is left alone: the row it returns is not one of the
        /// rows the limit counted, and the limit cannot appear above it anyway.
        /// </remarks>
        int? MaxItemCount()
        {
            // A limit carried by a parameter has no count here, and none is needed: the page size is a
            // hint, and what bounds the result is the LIMIT the statement already carries. So an
            // unknown limit asks for the service's default page rather than for a page it cannot size.
            if (_query.Top?.Count is int top)
                return top;

            if (_query.Fetch?.Count is not int fetch)
                return null;

            var offset = _query.Offset?.Count ?? 0;

            // A page size has to be positive; a zero-row limit is expressed by the statement itself.
            var total = (long)offset + fetch;
            return total > 0 && total <= int.MaxValue ? (int)total : null;
        }

    }

}
