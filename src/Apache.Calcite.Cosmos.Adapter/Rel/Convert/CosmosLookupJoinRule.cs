using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;

using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Extensions.Adapter.Cursor;

using java.util.function;

using org.apache.calcite.plan;
using org.apache.calcite.rel;
using org.apache.calcite.rel.convert;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;

namespace Apache.Calcite.Cosmos.Adapter.Rel.Convert
{

    /// <summary>
    /// Converts a <see cref="Join"/> against a container into a <see cref="CosmosLookupJoin"/>, so that
    /// only the documents the other side's keys could match are fetched.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the rule half of Flink's lookup join. Its counterpart there,
    /// <c>LogicalCorrelateToJoinFromTemporalTableRule</c>, is where the correlation variable goes: the
    /// rule consumes it and the physical node never sees one. Here there is not even that much to do,
    /// because the shape arrives as an ordinary equi-join and the keys are already ordinals.
    /// </para>
    /// <para>
    /// Declines far more than it accepts, and each refusal is a case where fetching per batch would
    /// answer a different question than the plan asked:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <b>Inner and left joins only.</b> A left join keeps a build row nothing matched, with nulls for
    /// the container's columns, which a batch can answer as well as an inner join's drop (#193). A right
    /// or full join has to preserve the container's rows with no match, which a fetch by the build
    /// side's keys never reads; and a semi or anti join is a different operator. They fall through to
    /// being joined in process.
    /// </description></item>
    /// <item><description>
    /// <b>One equality, and nothing else in the condition.</b> A residual predicate would have to be
    /// applied after the fetch, and is not.
    /// </description></item>
    /// <item><description>
    /// <b>Nothing above the container's scan that a restriction would change the meaning of.</b> A
    /// <c>LIMIT</c> is the clear case: <c>TOP 5</c> of the container is not <c>TOP 5</c> of each batch,
    /// so running it per batch returns rows the plan did not ask for. Grouping is the same argument —
    /// a count per batch is not a count.
    /// </description></item>
    /// <item><description>
    /// <b>A key that resolves to a document path and can be a parameter.</b> A computed projection has
    /// no path for a <c>WHERE</c> to name, and a type Cosmos has no counterpart for cannot be bound —
    /// with one exception, the <c>UUID</c> cast of a path the container's facts give a canonical UUID
    /// form: that path holds one spelling per value, so a key written in it names exactly the documents
    /// whose cast equals the key. See <see cref="TryProbeKey"/>.
    /// </description></item>
    /// <item><description>
    /// <b>A restriction the rendering graph proves.</b> The restriction compares the stored value with a key bound as the
    /// join's comparison type, and the column reads it as its reading reads it: a column reading a <c>JSON_VALUE</c> as
    /// text matches a stored number to the key <c>'30'</c> in process and not at the service, and a <c>REAL</c> column a
    /// stored <c>0.1</c> to the float nearest it. So the key is restricted only where the graph proves that the equality
    /// with a parameter of that type, written as the service is sent it, keeps every document the equality keeps. See
    /// <see cref="Restricted"/>.
    /// </description></item>
    /// </list>
    /// </remarks>
    public class CosmosLookupJoinRule : ConverterRule
    {

        /// <summary>
        /// Determines whether a value of the given type can be carried as a key parameter.
        /// </summary>
        /// <remarks>
        /// The types Cosmos itself has: a string, a number, or a boolean. A parameter is serialised into
        /// JSON, and a value with no JSON counterpart would either fail there or match nothing.
        /// <para>
        /// <c>VARIANT</c> is refused, which is the type of every promoted partition key column and so
        /// costs this on a join between two containers. Keys are also compared in process once fetched,
        /// and a promoted key's concrete type is learned per row — the row model says only that it is a
        /// scalar the service holds, not which of string, number or boolean it is at this row, which is
        /// what a bound parameter would have to be serialised as. (<c>ANY</c>, the type a re-typed
        /// accessor carries, is refused for the same reason and by the same default.)
        /// </para>
        /// </remarks>
        static bool IsBindableKey(org.apache.calcite.rel.type.RelDataType type)
        {
            return type?.getSqlTypeName()?.getName() switch
            {
                nameof(SqlTypeName.CHAR) or nameof(SqlTypeName.VARCHAR) => true,
                nameof(SqlTypeName.BOOLEAN) => true,
                nameof(SqlTypeName.TINYINT) or nameof(SqlTypeName.SMALLINT) or nameof(SqlTypeName.INTEGER) or nameof(SqlTypeName.BIGINT) => true,
                nameof(SqlTypeName.FLOAT) or nameof(SqlTypeName.REAL) or nameof(SqlTypeName.DOUBLE) or nameof(SqlTypeName.DECIMAL) => true,
                _ => false,
            };
        }

        /// <summary>
        /// How the probe side's key is restricted: the text a <c>WHERE</c> names it by, and where the key is a
        /// <c>UUID</c>, the form the container stores it in.
        /// </summary>
        /// <param name="Restricted">
        /// What the restriction names the key by: the left side of the equality the rendering graph proved, as the printer
        /// writes it, or a <c>UUID</c> key's path.
        /// </param>
        /// <param name="Uuid">The stored form of a <c>UUID</c> key, or <c>null</c> where the key is bound as it is.</param>
        internal readonly record struct ProbeKey(string Restricted, CosmosRepresentation? Uuid);

        /// <summary>
        /// Resolves how a probe subtree's key column can be restricted, or answers <c>false</c> where it
        /// cannot.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A column bound to a path, of a type Cosmos has,</b> is restricted on that path with the key
        /// bound as a value of the join's comparison type, where the rendering graph proves the restriction
        /// (<see cref="Restricted"/>).
        /// </para>
        /// <para>
        /// <b>A <c>UUID</c> cast of a text accessor</b> binds to no path: the column carries a
        /// conversion. It is restricted on the accessor's path where what is known of the probe's rows
        /// gives that path a UUID form, which pins one spelling per value — so the key written in that
        /// spelling (<see cref="CosmosUuidForms.Render"/>) matches exactly the documents whose cast equals
        /// it, and no document whose cast would not. The same fact makes a comparison against a literal
        /// lower (<c>CosmosFactRewriter</c>) and a self-join's key count; this asks it of a key that is
        /// data rather than a literal.
        /// </para>
        /// <para>
        /// <b>What is known of the probe's rows</b> is what its filters establish (L1, <see cref="OracleLicence.Key"/>):
        /// the restriction is written beside the probe's <c>WHERE</c>, so it has to be exact only on the rows that
        /// keeps, and a form the declaration states of one kind is the key's beneath a filter keeping that kind.
        /// The rule decides it and the join carries it (<see cref="CosmosLookupJoin.Facts"/>), as a sort carries
        /// its own: which filters a walk finds depends on the member of a set it reads. A <c>UUID</c> key reads them;
        /// the rendering graph, asked of a column bound to a path, reads the container's declaration.
        /// </para>
        /// <para>
        /// <b>Asked of the logical subtree by the rule and of the converted one by the join, and the two
        /// should answer alike</b>, or a restriction the rule took is one <c>Prepare</c> declines after the
        /// planner chose it, which then fetches every batch by the probe's own statement, at a cost in
        /// request units alone. They are the same shape — a projection over filters, perhaps over a traversal, over
        /// the scan — in different node types, and a traversal is where they differed: the converted one
        /// is a <see cref="CosmosUnnest"/> rather than a <c>Correlate</c>. So every walk here sees through
        /// both forms by <see cref="CosmosImplementor.TraversedInput"/>, and the container whose facts
        /// decide a text or <c>UUID</c> key is the one the binding walk itself reached, rather than one a
        /// second walk found.
        /// </para>
        /// </remarks>
        /// <param name="probe">The probe subtree.</param>
        /// <param name="ordinal">The key's ordinal in the subtree's row.</param>
        /// <param name="comparison">The type the join compares its keys in (<see cref="ComparisonType"/>), which each key is bound as.</param>
        /// <param name="facts">What every row of the probe is known to satisfy, given the container its walk found.</param>
        /// <param name="key">On success, how the key is restricted.</param>
        /// <returns><c>true</c> where the key can be restricted.</returns>
        internal static bool TryProbeKey(RelNode probe, int ordinal, org.apache.calcite.rel.type.RelDataType comparison, System.Func<CosmosContainerMetadata, JsonFactSet> facts,
            out ProbeKey key) => TryProbeKey(probe, ordinal, comparison, facts, out key, out _);

        /// <summary>
        /// <see cref="TryProbeKey(RelNode, int, org.apache.calcite.rel.type.RelDataType, System.Func{CosmosContainerMetadata, JsonFactSet}, out ProbeKey)"/>,
        /// with the reason it answers <c>false</c>, which the occurrence capture hears.
        /// </summary>
        /// <param name="probe">The probe subtree.</param>
        /// <param name="ordinal">The key's ordinal in the subtree's row.</param>
        /// <param name="comparison">The type the join compares its keys in.</param>
        /// <param name="facts">What every row of the probe is known to satisfy, given the container its walk found.</param>
        /// <param name="key">On success, how the key is restricted.</param>
        /// <param name="refusal">Where the key cannot be restricted, why; <c>null</c> otherwise.</param>
        /// <returns><c>true</c> where the key can be restricted.</returns>
        internal static bool TryProbeKey(RelNode probe, int ordinal, org.apache.calcite.rel.type.RelDataType comparison, System.Func<CosmosContainerMetadata, JsonFactSet> facts,
            out ProbeKey key, out string? refusal)
        {
            key = default;
            refusal = null;

            if (CosmosImplementor.TryBindOutput(probe, out var fields, out var readings, out _, out var written, out var container) == false || container is null)
            {
                refusal = "the probe binds no container's columns";
                return false;
            }

            // The join reads the probe's statement itself, batch by batch, and not through the reader that rechecks a
            // comparison a parameter's value decides (CosmosClauses.Recheck): a probe filtered by one stays in process.
            if ((written & CosmosClauses.Recheck) != 0)
            {
                refusal = "the probe's statement is rechecked by a parameter's value, which the join's own reading does not do";
                return false;
            }

            var known = facts(container);

            if (ordinal < 0 || ordinal >= fields.Count)
            {
                refusal = "the key is no column the probe binds";
                return false;
            }

            var type = ((org.apache.calcite.rel.type.RelDataTypeField)probe.getRowType().getFieldList().get(ordinal)).getType();

            if (fields[ordinal] is not null)
            {
                if (IsBindableKey(type) == false)
                {
                    refusal = "the key's type is none a parameter binds";
                    return false;
                }

                if (Restricted(probe, ordinal, comparison, fields, readings, container, out refusal) is not string restricted)
                    return false;

                key = new ProbeKey(restricted, null);
                return true;
            }

            // A UUID key keeps its own restriction, its form spelling each value once, until the rendering graph reads a UUID
            // cast compared with a parameter, which its Owns leaves to the translator.
            if (IsUuid(type) == false)
            {
                refusal = "the key is bound to no path and is no UUID";
                return false;
            }

            if (TryUuidPath(probe, ordinal, CosmosRendering.StoresSpelled(container.ServiceTarget), known, CosmosPlanMembers.NewSeen()) is not (CosmosPath path, CosmosRepresentation representation))
            {
                refusal = "the UUID key reads no path whose form is known";
                return false;
            }

            key = new ProbeKey(path.ToString(), representation);
            return true;
        }

        /// <summary>
        /// What a key column bound to a path is restricted by, where the rendering graph proves the restriction: the text the
        /// restriction names the key by, or <c>null</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The restriction is on the stored value and the join compares the column.</b> <c>GenerateLookupQuery</c> writes
        /// <c>path IN (@k…)</c>, each key bound as a value of the join's comparison type (<c>CosmosLookup.Sent</c>), and the
        /// fetched rows are matched to the build side's keys in process, by the key as the column reads it after Calcite's
        /// cast to that type (<c>CosmosLookup.Normalize</c>). So the fetch may bring back more than matches, and a document
        /// the restriction leaves out is a row the join loses.
        /// </para>
        /// <para>
        /// <b>So the rendering graph is asked of the equality itself</b> (spec §3.8): a statement of one conjunct over the
        /// probe's binding, the key column equal to a parameter of the comparison type, <c>=($key, ?0)</c>, and the form C#
        /// would write for one key, <c>path = @k</c>, claimed of it in check mode (<see cref="CosmosFilterStatement.Claims"/>).
        /// The restriction is a disjunction of that form, a key a member; it is taken where the graph finds the form keeps
        /// exactly the rows the equality keeps, or every one of them and more, which the join's own comparison drops. A batch
        /// key is never null, so a form that keeps a null parameter's documents too costs nothing. The graph reads the
        /// container's declaration, not the filters beneath the probe; and a batch holding a key its parameter's place does
        /// not hold (a lone surrogate, a NaN, an infinity) is fetched by the statement without the restriction
        /// (<c>CosmosLookup.Sent</c>), so what it proved covers every key the restriction names.
        /// </para>
        /// <para>
        /// <b>What it declines</b> it declines for the reason it declines a filter: a column read as text compared with a text
        /// key over a path that may hold a number, which Calcite renders and the service compares with no string; a
        /// <c>REAL</c> column, which reads a stored number as its float; a <c>DOUBLE</c> or <c>FLOAT</c> column over a path
        /// that may hold an integer past 2^53, which it reads as its double; a <c>VARIANT</c> or <c>ANY</c> column, which pairs
        /// with nothing. Declining costs the lookup and nothing else: the join runs in process over the container read whole,
        /// as Calcite's own join does.
        /// </para>
        /// <para>
        /// The left side is printed from the form the graph proved, the path the restriction names, as the printer writes it.
        /// </para>
        /// </remarks>
        /// <param name="probe">The probe subtree.</param>
        /// <param name="ordinal">The key's ordinal in the subtree's row.</param>
        /// <param name="comparison">The type the join compares its keys in.</param>
        /// <param name="fields">The subtree's binding.</param>
        /// <param name="readings">How each of the subtree's columns is read.</param>
        /// <param name="container">The container the subtree reads, found by the walk that bound it.</param>
        /// <param name="refusal">Where there is no restriction, why: how the loader read the equality, or that the graph proves none.</param>
        /// <returns>The text the restriction names the key by, or <c>null</c> where the graph proves no restriction.</returns>
        static string? Restricted(RelNode probe, int ordinal, org.apache.calcite.rel.type.RelDataType comparison, System.Collections.Generic.IReadOnlyList<CosmosPath?> fields,
            System.Collections.Generic.IReadOnlyList<CosmosReading> readings, CosmosContainerMetadata container, out string? refusal)
        {
            var rexBuilder = probe.getCluster().getRexBuilder();
            var condition = rexBuilder.makeCall(SqlStdOperatorTable.EQUALS, RexInputRef.of(ordinal, probe.getRowType()), rexBuilder.makeDynamicParam(comparison, 0));
            var statement = CosmosFilterStatement.Of(condition, fields, readings, container, rexBuilder);

            // The form C# would write: the path the key column reads, equal to the key's parameter.
            if (statement.Statement.Conjuncts is not [SqlPredicate.Compare { Op: SqlPredicate.Compare.Equal, Left.PathRead: { } path, Right: SqlValue.Parameter parameter }])
            {
                refusal = ReadAs(statement.Statement.Conjuncts);
                return null;
            }

            var left = SqlValue.Spell(path);
            var restricted = statement.Claims(0, ServiceForm.ComparePathsOf(CosmosServiceTest.Equal, left, PlaceSpellings.Parameter(parameter.Ordinal))) is null
                ? null
                : statement.Print(0, ServiceForm.BareOf(left), new CosmosParameterList());
            refusal = restricted is null ? "the graph proves no restriction" : null;
            return restricted;
        }

        /// <summary>How the loader read a key's equality with its parameter, where it read no path compared with it, for the occurrence capture.</summary>
        static string ReadAs(System.Collections.Generic.IReadOnlyList<SqlPredicate> conjuncts) => conjuncts switch
        {
            [SqlPredicate.Compare { Left: SqlValue.Call call }] => "the loader reads the key as a call of " + call.Function + ", not a path",
            [SqlPredicate.Compare { Left: var left }] => "the loader reads the key as " + left.GetType().Name.ToLowerInvariant() + ", not a path",
            [var other] => "the loader reads the key's equality as " + other.GetType().Name.ToLowerInvariant(),
            _ => "the loader reads the key's equality as " + conjuncts.Count + " conjuncts",
        };

        /// <summary>
        /// Finds the stored path and form of a <c>UUID</c> key column, reading through filters,
        /// traversals and references down to the projection that casts it.
        /// </summary>
        /// <remarks>
        /// A traversal passes its input's columns through at their own ordinals and appends the
        /// element, which is no document path and so no key; it is seen through in either form, as the
        /// binding walk sees through it.
        /// </remarks>
        static (CosmosPath, CosmosRepresentation)? TryUuidPath(RelNode node, int ordinal, bool spelled, JsonFactSet facts, System.Collections.Generic.HashSet<RelNode> seen)
        {
            foreach (var member in CosmosPlanMembers.Of(node))
            {
                if (seen.Add(member) == false)
                    continue;

                var found = member switch
                {
                    Filter filter => TryUuidPath(filter.getInput(), ordinal, spelled, facts, seen),
                    Project project => TryUuidPath(project, ordinal, spelled, facts, seen),
                    _ when CosmosImplementor.TraversedInput(member) is RelNode traversed && ordinal < traversed.getRowType().getFieldCount()
                        => TryUuidPath(traversed, ordinal, spelled, facts, seen),
                    _ => null,
                };

                if (found is not null)
                    return found;
            }

            return null;
        }

        static (CosmosPath, CosmosRepresentation)? TryUuidPath(Project project, int ordinal, bool spelled, JsonFactSet facts, System.Collections.Generic.HashSet<RelNode> seen)
        {
            if (ordinal >= project.getProjects().size())
                return null;

            var expression = (RexNode)project.getProjects().get(ordinal);

            if (expression is RexInputRef reference)
                return TryUuidPath(project.getInput(), reference.getIndex(), spelled, facts, seen);

            if (expression is not RexCall cast || cast.getKind() != SqlKind.CAST || cast.getOperands().size() != 1 || IsUuid(cast.getType()) == false)
                return null;

            var text = CosmosRexShapes.StripRedundantTextCast((RexNode)cast.getOperands().get(0));
            if (CosmosRexShapes.IsTextJsonValue(text) == false)
                return null;

            if (CosmosImplementor.TryBindOutput(project.getInput(), out var fields, out var readings, out _) == false)
                return null;

            if (new CosmosRexPaths(fields, spelled, readings).TryResolvePath(text, out var path) == false || path is null)
                return null;

            if (CosmosDocumentPaths.From(path, CosmosImplementor.DefaultRootAlias) is not JsonDocumentPath stored)
                return null;

            if (facts.RepresentationOf(stored) is not CosmosRepresentation representation || CosmosUuidForms.IsUuid(representation) == false)
                return null;

            return (path, representation);
        }

        static bool IsUuid(org.apache.calcite.rel.type.RelDataType? type) =>
            type?.getSqlTypeName()?.getName() == nameof(SqlTypeName.UUID);

        /// <summary>
        /// Determines whether restricting a subtree to a batch's keys leaves it meaning what it meant.
        /// </summary>
        /// <remarks>
        /// A filter, a projection or a traversal restricts row by row, so an added conjunct composes
        /// with it. A sort, a limit or a grouping does not: each is defined over the whole result, and
        /// per batch it would be defined over a fraction of it.
        /// </remarks>
        static bool IsRestrictable(RelNode? node)
        {
            return IsRestrictable(node, CosmosPlanMembers.NewSeen());
        }

        /// <inheritdoc cref="IsRestrictable(RelNode?)" />
        /// <remarks>
        /// Finding the chain in any member establishes it of the relation, the members being
        /// equivalent; not finding it in one establishes nothing about the others. So this asks every
        /// member and takes the first that answers, which is more permissive than taking a
        /// representative and is sound for the same reason. See <see cref="CosmosPlanMembers"/>.
        /// </remarks>
        /// <param name="node">The subtree.</param>
        /// <param name="seen">The expressions already asked, which keeps a graph finite.</param>
        static bool IsRestrictable(RelNode? node, System.Collections.Generic.HashSet<RelNode> seen)
        {
            foreach (var member in CosmosPlanMembers.Of(node))
            {
                if (seen.Add(member) == false)
                    continue;

                var restrictable = member switch
                {
                    TableScan scan => scan.getTable()?.unwrap(typeof(CosmosTable)) is CosmosTable,
                    Filter filter => IsRestrictable(filter.getInput(), seen),
                    Project project => IsRestrictable(project.getInput(), seen),
                    _ when CosmosImplementor.TraversedInput(member) is RelNode traversed => IsRestrictable(traversed, seen),
                    _ => false,
                };

                if (restrictable)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns the container a subtree reads, or <c>null</c> where it does not read one.
        /// </summary>
        static CosmosTable? FindTable(RelNode? node)
        {
            return FindTable(node, CosmosPlanMembers.NewSeen());
        }

        /// <inheritdoc cref="FindTable(RelNode?)" />
        /// <remarks>
        /// Every member is asked, not one representative: which container a subtree reads is a
        /// question about its <em>shape</em>, and a member whose type none of the cases mention
        /// answers "none" for a plan that reads one. See <see cref="CosmosPlanMembers"/>.
        /// </remarks>
        /// <param name="node">The subtree.</param>
        /// <param name="seen">The expressions already asked, which keeps a graph finite.</param>
        static CosmosTable? FindTable(RelNode? node, System.Collections.Generic.HashSet<RelNode> seen)
        {
            foreach (var member in CosmosPlanMembers.Of(node))
            {
                if (seen.Add(member) == false)
                    continue;

                var found = member switch
                {
                    TableScan scan => scan.getTable()?.unwrap(typeof(CosmosTable)) as CosmosTable,
                    Filter filter => FindTable(filter.getInput(), seen),
                    Project project => FindTable(project.getInput(), seen),
                    _ when CosmosImplementor.TraversedInput(member) is RelNode traversed => FindTable(traversed, seen),
                    _ => null,
                };

                if (found is not null)
                    return found;
            }

            return null;
        }

        /// <summary>
        /// Returns the single pair of key ordinals a join matches on, or <c>null</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The probe ordinal is returned relative to the probe's own row rather than to the joined row,
        /// which is what <see cref="JoinInfo"/> already gives.
        /// </para>
        /// <para>
        /// <b>The condition is <c>=</c> itself.</b> <see cref="JoinInfo"/> counts <c>IS NOT DISTINCT FROM</c> as an equi
        /// key too, and it matches a null key with a null one, which the lookup never fetches or pairs: a batch carries no
        /// null key, and no <c>IN (@k…)</c> keeps a document whose key is null or absent. Taken as an equality, it lost
        /// every row Calcite's own join pairs on two nulls.
        /// </para>
        /// </remarks>
        static (int Build, int Probe)? GetKeys(Join join)
        {
            if (join.getCondition().getKind() != SqlKind.EQUALS)
                return null;

            var info = join.analyzeCondition();

            if (info.isEqui() == false || info.leftKeys.size() != 1 || info.rightKeys.size() != 1)
                return null;

            return (((java.lang.Integer)info.leftKeys.get(0)).intValue(), ((java.lang.Integer)info.rightKeys.get(0)).intValue());
        }

        /// <summary>
        /// Returns the type a join compares its keys in: the type of its equality's two operands, after Calcite's casts.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Calcite casts the narrower of two keys of different types to their common type before its <c>=</c>, and beneath
        /// an equi-join it casts the key column itself, so the equality's operands are both of that type
        /// (<c>Calcite.AnEquiJoinMatchesKeysAsEquality</c>: <c>=($1, $3)</c> over <c>CAST($t2):BIGINT</c> for an
        /// <c>INTEGER</c> 7 beside a <c>BIGINT</c> 7). The lookup compares every key it reads, on both sides, as that type
        /// compares it (<c>CosmosLookup.Normalize</c>), and binds it as a parameter of it.
        /// </para>
        /// <para>
        /// The operands are the two key columns the condition names, and their common type is read by Calcite's own
        /// <c>leastRestrictive</c>: the type both already hold, but for nullability, where Calcite cast them, and the one
        /// its <c>=</c> would have cast them to in a plan built without the cast. Two types with none answer <c>null</c>,
        /// and the rule declines the join, which then has no type to compare its keys in.
        /// </para>
        /// </remarks>
        /// <param name="join">The join, logical or the lookup it became.</param>
        /// <returns>The comparison type, or <c>null</c> where the keys have none.</returns>
        internal static org.apache.calcite.rel.type.RelDataType? ComparisonType(Join join)
        {
            if (GetKeys(join) is not (int build, int probe))
                return null;

            var operands = new java.util.ArrayList(2);
            operands.add(((org.apache.calcite.rel.type.RelDataTypeField)join.getLeft().getRowType().getFieldList().get(build)).getType());
            operands.add(((org.apache.calcite.rel.type.RelDataTypeField)join.getRight().getRowType().getFieldList().get(probe)).getType());

            return join.getCluster().getTypeFactory().leastRestrictive(operands);
        }

        /// <summary>
        /// Creates a rule instance.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Not bound to a convention</b>, for the reason
        /// <see cref="CosmosTableModifyRule.Create"/> is not: a <see cref="ConverterRule"/>'s
        /// description is derived from the traits it converts between, and this one converts
        /// <c>NONE</c> to <c>CLR_ASYNC_ENUMERABLE</c> — neither of which names a container. One
        /// instance per container therefore gives several rules carrying the same description, and
        /// which of them a planner matches with is then not something the adapter decides.
        /// </para>
        /// <para>
        /// It decided wrongly, measured on a join across three containers: one of the two joins fetched
        /// by key and the other read its container whole. Two containers never showed it, for a reason
        /// that is worth knowing and not worth relying on —
        /// <c>CosmosLookupJoinRuleTests.EveryContainerInAQueryCanBeOnTheProbeSide</c> records both.
        /// </para>
        /// <para>
        /// The binding had nothing to do anyway. The container is named by the probe side, which
        /// <see cref="FindTable"/> must locate regardless in order to establish that the subtree is a
        /// container's at all, so the rule reads the convention from there rather than being told it.
        /// One instance serves every container, and registering it once per convention is then merely
        /// redundant rather than wrong.
        /// </para>
        /// </remarks>
        /// <returns>A configured rule.</returns>
        public static CosmosLookupJoinRule Create()
        {
            static bool IsTranslatable(Join join)
            {
                if (join.getJoinType() != JoinRelType.INNER && join.getJoinType() != JoinRelType.LEFT)
                    return false;

                if (GetKeys(join) is not (int build, int probe))
                    return false;

                // The keys are compared, on both sides, in the type Calcite casts them to; two keys with none have no
                // type to be compared in, and no equality Calcite validates holds them.
                if (ComparisonType(join) is not { } comparison)
                    return false;

                var right = join.getRight();

                // The probe side must bottom out at a container's scan — both because there is
                // otherwise nothing to fetch from, and because the convention this converts that side
                // into is the container's own.
                if (FindTable(right) is null)
                    return false;

                if (IsRestrictable(right) == false)
                    return false;

                if (TryProbeKey(right, probe, comparison, container => Facts(join, container), out var key, out var refusal) == false)
                    return Told(join, false, refusal);

                // The build side's key is compared with the container's once fetched, and bound as a
                // parameter before that: a plain key has to be a type Cosmos has, and a UUID key a UUID,
                // which is what is spelled.
                var buildField = (org.apache.calcite.rel.type.RelDataTypeField)join.getLeft().getRowType().getFieldList().get(build);

                return key.Uuid is null
                    ? Told(join, IsBindableKey(buildField.getType()), "the build side's key is of a type no parameter binds")
                    : Told(join, IsUuid(buildField.getType()), "the build side's key is no UUID");
            }

            // The occurrence capture's lookup join site, inert unless a test arms it: the join's own key equality, restricted
            // or not, and why not; what the rule answers is the verdict it is handed.
            static bool Told(Join join, bool restricted, string? refusal)
            {
                if (Metadata.CosmosOccurrenceCapture.Armed)
                    Metadata.CosmosOccurrenceCapture.Observer?.Asked(Metadata.CosmosOccurrenceCapture.LookupJoin, "key", join.getCondition(), restricted ? "restricted" : "unrestricted",
                        restricted ? "the restriction is sent, and the equality compared as the join pairs each row" : refusal);

                return restricted;
            }

            return (CosmosLookupJoinRule)Config.INSTANCE
                .withConversion(typeof(Join), new DelegatePredicate<Join>(IsTranslatable), Convention.NONE, ClrCursorConvention.Instance, "CosmosLookupJoinRule")
                .withRuleFactory(new DelegateFunction<Config, CosmosLookupJoinRule>(c => new CosmosLookupJoinRule(c)))
                .toRule(typeof(CosmosLookupJoinRule));
        }

        /// <summary>
        /// Initializes a new instance using the supplied rule configuration.
        /// </summary>
        /// <param name="config">The rule configuration produced by <see cref="Create"/>.</param>
        public CosmosLookupJoinRule(Config config) :
            base(config)
        {

        }

        /// <summary>
        /// Returns what every row of a join's probe side is known to satisfy: the filters beneath it (L1), the same each
        /// time it is asked of the same join. See <see cref="CosmosRowFacts"/>.
        /// </summary>
        static JsonFactSet Facts(Join join, CosmosContainerMetadata container) =>
            CosmosRowFacts.For(join, container, OracleLicence.Key, input: 1);

        /// <inheritdoc />
        public override RelNode? convert(RelNode rel)
        {
            var join = (Join)rel;

            if (GetKeys(join) is not (int build, int probe))
                return null;

            var left = join.getLeft();
            var right = join.getRight();

            if (FindTable(right) is not CosmosTable table)
                return null;

            return new CosmosLookupJoin(
                join.getCluster(),
                join.getTraitSet().replace(ClrCursorConvention.Instance),
                convert(left, left.getTraitSet().replace(ClrCursorConvention.Instance)),
                convert(right, right.getTraitSet().replace(table.Convention)),
                join.getCondition(),
                build,
                probe,
                join.getJoinType(),
                CosmosLookupJoin.DefaultBatchSize,
                Facts(join, table.Container));
        }

    }

}
