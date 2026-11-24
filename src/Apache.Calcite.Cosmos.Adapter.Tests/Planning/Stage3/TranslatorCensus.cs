using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;

using FluentAssertions;

using org.apache.calcite.rel;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.util;

using Xunit;

using Syntax = Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.CosmosSqlFormReader;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Planning.Stage3
{

    /// <summary>
    /// Branch-only, deleted at b16: Stage 3 PR 3B's census of row C2 (the build brief's §6, the spec's §10.5), restored
    /// from 3A's (<c>504d52bb^</c>) with every other row dropped. Every conjunct holding a parameter that the translator
    /// writes into a pushed <c>WHERE</c>, from six sources: (a) the plan digests' statements, the differential's 33 with
    /// parameters and the 42 date casts among them, planned here; (b) every test that implements a statement, captured
    /// while the suite runs against an emulator with <c>COSMOS_CENSUS_CAPTURE</c> set; (d) the order inventory and the
    /// yardstick, captured as (b) is and told apart by test; (u) the translator's own tests, captured alike; (p) the
    /// parameter planning tests, captured alike and planned here under both sets; and (s), supplementary, the
    /// declared-fact and temporal tests' parameterised statements, captured alike and planned here under both sets.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A push</b> is a text the translator wrote for a conjunct of a pushed filter that holds a parameter and that S did
    /// not print, found by walking the planned tree and, at each filter, writing the statement as the implementor writes
    /// it; the texts are what the capture's <c>Written</c> is told. One that names no slot of its parameter is no push,
    /// and is counted apart.
    /// </para>
    /// <para>
    /// <b>The unit</b> is a distinct real push: one written text (parameter names as the translator names them), one
    /// position and one set, within its class, so that a parse and a date cast that write one text are two pushes. 3A
    /// counted the text with each slot's record inlined, which the report gives beside.
    /// </para>
    /// <para>
    /// <b>Its class</b> is read off the Rex the translator was handed: the groups listed apart (stored-form <c>UUID</c>,
    /// the parse comparisons, geography, full text), the date casts by the spec's §8.3 items 15 and 16, a stored date's
    /// <c>SAFE_CAST</c> (item 13), and the rest. The triage (<see cref="WhereTriage"/>), run after b11 with
    /// <c>COSMOS_CENSUS_TRIAGE=1</c>, asks S of each.
    /// </para>
    /// </remarks>
    public class TranslatorCensus
    {

        /// <summary>The one row this census keeps: its identifier, name and pull request.</summary>
        internal static readonly (string Id, string Name, string Pr) Row = ("C2", "C2 parameters", "3B");

        /// <summary>
        /// One push: where it came from, the set its container plans under, the test or input it came from, the position it
        /// was written at, its row (<c>C2</c>, or <c>failure</c>), its class and every tag its Rex holds, the text with its
        /// slots inlined and as written, the Rex, the IR the loader read, its slots and how many it names of each kind, the
        /// anchored comparisons and recheck trees it recorded, how the text reads, and the triage's verdicts where it ran.
        /// </summary>
        internal sealed record Push(string Source, string Set, string Origin, string Position, string Row, string Class, string[] Classes,
            string Text, string Written, string Rex, string Ir, string Slots, int ValueSlots, int PresenceSlots, int Comparisons, int Rechecks,
            bool Reads, bool RoundTrips, WhereTriage.Verdicts? Own = null)
        {

            /// <summary>The census's unit: one written text, one position, one set, within its class.</summary>
            [System.Text.Json.Serialization.JsonIgnore]
            public string Key => Set + "\t" + Position + "\t" + Class + "\t" + Written;

            /// <summary>3A's unit: the text with each slot's record inlined, within its class.</summary>
            [System.Text.Json.Serialization.JsonIgnore]
            public string InlinedKey => Set + "\t" + Position + "\t" + Class + "\t" + Text;

            /// <summary>Whether the text names a slot of its parameter: one that names none is no push.</summary>
            [System.Text.Json.Serialization.JsonIgnore]
            public bool Binds => ValueSlots + PresenceSlots > 0;

        }

        // ── Shapes ──────────────────────────────────────────────────────────────────────────────────────────────────

        static readonly HashSet<string> IntegerTypes = new(StringComparer.OrdinalIgnoreCase) { "TINYINT", "SMALLINT", "INTEGER", "BIGINT" };

        static bool IsGeography(string name) => name.StartsWith("ST_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("CLR_ST_", StringComparison.OrdinalIgnoreCase);

        static bool IsSearch(string name) => name.StartsWith("FULLTEXT", StringComparison.OrdinalIgnoreCase) || name.StartsWith("CLR_FT_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("VECTOR", StringComparison.OrdinalIgnoreCase) || name.StartsWith("REGEX", StringComparison.OrdinalIgnoreCase) || name.Equals("RRF", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// What a conjunct's Rex holds, as far as row C2 asks: whether it holds a parameter, and its tags, each parameter's
        /// type (<c>param:T</c>), each comparison with a parameter by its operator read with the parameter on the right
        /// (<c>op:&lt;</c>) and the other side's type (<c>compared:T</c>), and the terms the spec's §8.3 names.
        /// </summary>
        internal sealed class Shape
        {
            public readonly SortedSet<string> Tags = new(StringComparer.Ordinal);
            public bool Parameter;
        }

        internal static Shape ShapeOf(RexNode node)
        {
            var shape = new Shape();
            Visit(node);
            return shape;

            void Visit(RexNode n)
            {
                switch (n)
                {
                    case RexDynamicParam parameter:
                        shape.Parameter = true;
                        shape.Tags.Add("param:" + parameter.getType().getSqlTypeName().getName());
                        break;

                    case RexFieldAccess access:
                        Visit(access.getReferenceExpr());
                        break;

                    case RexCall call:
                        var kind = call.getKind();
                        var name = call.getOperator().getName();
                        var type = call.getType().getSqlTypeName().getName();
                        if (IsGeography(name))
                            shape.Tags.Add("geography");
                        if (IsSearch(name))
                            shape.Tags.Add("search");

                        // A parse is PARSE_DATE, PARSE_TIMESTAMP, PARSE_DATETIME, or a CAST that carries a FORMAT.
                        if (name.StartsWith("PARSE_", StringComparison.OrdinalIgnoreCase) || name.Contains("FORMAT", StringComparison.OrdinalIgnoreCase)
                            || (kind == SqlKind.CAST || kind == SqlKind.SAFE_CAST) && call.getOperands().size() > 1)
                            shape.Tags.Add("parse");
                        else if ((kind == SqlKind.CAST || kind == SqlKind.SAFE_CAST) && ReadsInput(Operand(call, 0)))
                        {
                            if (type == "UUID")
                                shape.Tags.Add("uuid cast");
                            else if (type is "DATE" or "TIMESTAMP")
                                shape.Tags.Add(kind == SqlKind.SAFE_CAST ? "safe date cast" : "date cast");
                        }

                        if ((kind == SqlKind.PLUS || kind == SqlKind.MINUS || kind == SqlKind.TIMES || kind == SqlKind.DIVIDE || kind == SqlKind.MOD || kind == SqlKind.MINUS_PREFIX)
                            && IntegerTypes.Contains(type) && ReadsInput(call))
                            shape.Tags.Add("integer sum");

                        if (Symbol(kind) is { } op && call.getOperands().size() == 2)
                        {
                            var (left, right) = (Operand(call, 0), Operand(call, 1));
                            if (IsParameter(right) && IsParameter(left) == false)
                            {
                                shape.Tags.Add("op:" + op);
                                shape.Tags.Add("compared:" + left.getType().getSqlTypeName().getName());
                            }
                            else if (IsParameter(left) && IsParameter(right) == false)
                            {
                                shape.Tags.Add("op:" + Mirrored(op));
                                shape.Tags.Add("compared:" + right.getType().getSqlTypeName().getName());
                            }
                        }

                        for (var i = 0; i < call.getOperands().size(); i++)
                            Visit(Operand(call, i));

                        break;
                }
            }
        }

        static string? Symbol(SqlKind kind) =>
            kind == SqlKind.EQUALS ? "=" : kind == SqlKind.NOT_EQUALS ? "<>" : kind == SqlKind.LESS_THAN ? "<" : kind == SqlKind.LESS_THAN_OR_EQUAL ? "<="
            : kind == SqlKind.GREATER_THAN ? ">" : kind == SqlKind.GREATER_THAN_OR_EQUAL ? ">=" : null;

        static string Mirrored(string op) => op switch { "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", _ => op };

        /// <summary>A parameter, bare or under a cast of one operand: the comparison's parameter side.</summary>
        static bool IsParameter(RexNode node) => node switch
        {
            RexDynamicParam => true,
            RexCall call when (call.getKind() == SqlKind.CAST || call.getKind() == SqlKind.SAFE_CAST) && call.getOperands().size() == 1 => IsParameter(Operand(call, 0)),
            _ => false,
        };

        static RexNode Operand(RexCall call, int i) => (RexNode)call.getOperands().get(i);

        static bool ReadsInput(RexNode node) => node switch
        {
            RexInputRef or RexFieldAccess or RexCorrelVariable => true,
            RexCall call => Enumerable.Range(0, call.getOperands().size()).Any(i => ReadsInput(Operand(call, i))),
            _ => false,
        };

        /// <summary>
        /// A push's class within row C2: a group listed apart (the build brief's §6), the date casts by the spec's §8.3 item
        /// they fall in (16 where every comparison with the parameter is <c>&lt;</c> or <c>&gt;=</c>, 15 otherwise), a
        /// stored date's <c>SAFE_CAST</c> (item 13), or a parameter's comparison, which the triage judges.
        /// </summary>
        internal static string ClassOf(IReadOnlySet<string> tags)
        {
            if (tags.Contains("search"))
                return Apart.Search;
            if (tags.Contains("geography"))
                return Apart.Geography;
            if (tags.Contains("parse"))
                return Apart.Parse;
            if (tags.Contains("uuid cast"))
                return Apart.Uuid;
            if (tags.Contains("safe date cast"))
                return SafeDateCast;
            if (tags.Contains("date cast"))
                return tags.Where(t => t.StartsWith("op:", StringComparison.Ordinal)).All(t => t is "op:<" or "op:>=") ? DateCastSixteen : DateCastFifteen;
            return Judged;
        }

        /// <summary>The groups the build brief's §6 lists apart, each the translator's through 3B.</summary>
        internal static class Apart
        {
            internal const string Uuid = "stored-form UUID (apart)", Parse = "parse comparison (apart)", Geography = "geography (apart)", Search = "full text, vector or regex (apart)";

            internal static readonly string[] All = [Uuid, Parse, Geography, Search];
        }

        internal const string DateCastFifteen = "date cast (item 15)", DateCastSixteen = "date cast (item 16)",
            SafeDateCast = "a stored date's SAFE_CAST or TRY_CAST (item 13)", Judged = "parameter";

        // ── The walk ────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>Set while the census walks, so that what it implements is not itself recorded.</summary>
        [ThreadStatic]
        static bool _walking;

        /// <summary>Whether the walk asks the triage of each push, as <c>COSMOS_CENSUS_TRIAGE=1</c> says (after b11).</summary>
        internal static readonly bool Triage = Environment.GetEnvironmentVariable("COSMOS_CENSUS_TRIAGE") == "1";

        static string SetOf(CosmosContainerMetadata container) => CosmosRendering.SetFor(container.ServiceTarget).ToString();

        /// <summary>Whether a subtree holds a filter whose condition holds a parameter: where row C2 has anything to find.</summary>
        static bool HoldsParameter(RelNode root) =>
            PlanDigests.Subtrees(root, n => n is CosmosFilter filter && ShapeOf(filter.getCondition()).Parameter, descend: true).Any();

        /// <summary>Every push in a Cosmos subtree's filters.</summary>
        internal static List<Push> Walk(RelNode root, CosmosContainerMetadata container, string source, string origin)
        {
            var was = _walking;
            _walking = true;
            try
            {
                var pushes = new List<Push>();
                var set = SetOf(container);
                var rexBuilder = root.getCluster().getRexBuilder();
                foreach (var node in PlanDigests.Subtrees(root, n => n is CosmosFilter, descend: true))
                {
                    var filter = (CosmosFilter)node;
                    if (ShapeOf(filter.getCondition()).Parameter == false)
                        continue;

                    try
                    {
                        pushes.AddRange(Filter(filter, container, rexBuilder, source, set, origin));
                    }
                    catch (Exception e)
                    {
                        pushes.Add(Failed(source, set, origin, node.getRelTypeName(), e));
                    }
                }

                return pushes;
            }
            finally
            {
                _walking = was;
            }
        }

        static Push Failed(string source, string set, string origin, string where, Exception e) =>
            new(source, set, origin, where, "failure", e.GetType().Name, [], PlanDigests.Failure(e), PlanDigests.Failure(e), "", "", "", 0, 0, 0, 0, false, false);

        static IEnumerable<Push> Filter(CosmosFilter filter, CosmosContainerMetadata container, RexBuilder rexBuilder, string source, string set, string origin)
        {
            var implementor = new CosmosImplementor(rexBuilder, container);
            implementor.Visit(filter.getInput());
            var statement = CosmosFilterStatement.Of(filter.getCondition(), implementor.Fields, implementor.Readings, container, rexBuilder, implementor.RootAlias);

            var catcher = new Catcher(statement);
            var parameters = new CosmosParameterList();
            using (CosmosRenderingCapture.Arm(catcher))
                statement.Translate(parameters);

            var pushes = new List<Push>();
            foreach (var (i, written, comparisons, rechecks, anchored) in catcher.Written)
            {
                if (statement.Form(i) is not null)
                    continue;

                var conjunct = statement.Conjuncts[i];
                var shape = ShapeOf(conjunct);
                if (shape.Parameter == false)
                    continue;

                var names = Syntax.Names(written);
                var slots = parameters.Parameters.Where(p => names.Contains(p.Name)).ToList();
                var values = slots.Count(p => p.Value is CosmosDynamicValue { Presence: false });
                var presences = slots.Count(p => p.Value is CosmosDynamicValue { Presence: true });
                var ir = statement.Statement.Conjuncts[i];
                var tags = new SortedSet<string>(shape.Tags, StringComparer.Ordinal);
                if (ir.Subterms.OfType<SqlPredicate.Opaque>().Any())
                    tags.Add("opaque");

                var triaged = Triage ? WhereTriage.Of(statement, i, implementor.RootAlias, written, parameters, Enum.Parse<RenderingSet>(set), anchored) : null;
                pushes.Add(Make(source, set, origin, tags, Syntax.Inline(written, [.. parameters.Parameters]), written, conjunct, ir.Digest, string.Join("; ", slots.Select(Slot)),
                    values, presences, comparisons, rechecks) with { Own = triaged });
            }

            GC.KeepAlive(statement);
            return pushes;
        }

        static Push Make(string source, string set, string origin, SortedSet<string> tags, string text, string written, RexNode? rex, string ir, string slots,
            int values, int presences, int comparisons, int rechecks)
        {
            var syntax = Syntax.ReadSyntax(written);
            return new(source, set, origin, "where", Row.Id, ClassOf(tags), [.. tags], text, written, rex?.ToString() ?? "", ir, slots, values, presences, comparisons, rechecks,
                syntax.Opaque == false, Syntax.Squeezed(syntax.Written) == Syntax.Squeezed(written));
        }

        /// <summary>A slot as the census lists it: its name, ordinal and every field that shapes what it sends.</summary>
        static string Slot(CosmosParameter p) => p.Value switch
        {
            CosmosDynamicValue d => $"{p.Name}=?{d.Ordinal}" + (d.TypeName is { } t ? ":" + t.name() : "") + (d.Presence ? " presence" : "") + (d.Form is { } f ? " form:" + f : "")
                + (d.Rounding != default ? " round:" + d.Rounding : "") + (d.Bound != CosmosAnchorBound.None ? " bound:" + d.Bound : "") + (d.Length is { } l ? " len:" + l : "")
                + (d.Padded ? " padded" : ""),
            null => p.Name + "=null",
            var v => p.Name + "=" + Syntax.Literal(v),
        };

        /// <summary>
        /// The texts one statement writes, by conjunct, as the capture's <c>Written</c> is told them, each with the anchored
        /// comparisons and recheck trees the parameter list gained while it was written, and the value slots those anchored
        /// comparisons bound, which the triage reads over their parameters' anchor places.
        /// </summary>
        sealed class Catcher(CosmosFilterStatement statement) : ICosmosRenderingObserver
        {

            (int Comparisons, int Rechecks) _seen;

            public List<(int Conjunct, string Text, int Comparisons, int Rechecks, IReadOnlySet<string> Anchored)> Written { get; } = [];

            public void Admitted(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters) { }

            void ICosmosRenderingObserver.Written(CosmosFilterStatement written, int conjunct, string text, CosmosParameterList parameters)
            {
                if (ReferenceEquals(written, statement) == false)
                    return;

                var anchored = parameters.Comparisons.Skip(_seen.Comparisons).Select(c => c.Parameter).ToHashSet(StringComparer.Ordinal);
                Written.Add((conjunct, text, parameters.Comparisons.Count - _seen.Comparisons, parameters.Rechecks.Count - _seen.Rechecks, anchored));
                _seen = (parameters.Comparisons.Count, parameters.Rechecks.Count);
            }

            public void Weakened(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters) { }

            public void Read(CosmosFilterStatement statement, AdmissionRound round) { }

        }

        // ── Sources (b), (d), (u), (p) and (s): the suite, captured ─────────────────────────────────────────────────

        /// <summary>
        /// Where <c>COSMOS_CENSUS_CAPTURE</c> names a file, arms the census for every flow in the process: each subtree
        /// implemented that holds a parameterised filter is walked, and each push appended to the file as one JSON line,
        /// with the test it ran in.
        /// </summary>
        [ModuleInitializer]
        internal static void ArmForTheSuite()
        {
            if (Environment.GetEnvironmentVariable("COSMOS_CENSUS_CAPTURE") is { Length: > 0 } path)
            {
                CosmosRenderingCapture.Census = new Recorder(new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true });
                CosmosRenderingCapture.Armed = true;
            }
        }

        /// <summary>
        /// The census's observer: where it has a file, each subtree's pushes as it is implemented, and each text a translator
        /// test asks of the translator alone.
        /// </summary>
        internal sealed class Recorder(TextWriter? sink) : ICosmosRenderingObserver
        {

            internal static string Test => TestContext.Current.Test?.TestDisplayName ?? "(no test)";

            static string TestClass => TestContext.Current.TestClass?.TestClassName ?? "";

            public void Admitted(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters) { }

            public void Written(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters) { }

            public void Weakened(CosmosFilterStatement statement, int conjunct, string text, CosmosParameterList parameters) { }

            public void Read(CosmosFilterStatement statement, AdmissionRound round) { }

            public void Planned(RelNode root, CosmosContainerMetadata container)
            {
                if (sink is null || _walking)
                    return;

                var test = Test;
                List<Push> pushes;
                try
                {
                    if (HoldsParameter(root) == false)
                        return;

                    pushes = Walk(root, container, "suite", test);
                }
                catch (Exception e)
                {
                    pushes = [Failed("suite", SetOf(container), test, "walk", e)];
                }

                Write(pushes);
            }

            public void Translated(string position, RexNode node, string text)
            {
                // A translator test asks the translator alone, with no plan to walk; everywhere else the walk finds the push.
                if (sink is null || _walking || IsUnit(TestClass) == false)
                    return;

                // A translator test's push is a condition by its Rex's type, not by which call the test made, under the target
                // its class names; it keeps its parameters and has no plan or slot list, so the report counts it apart (u),
                // each name it holds counted a value slot.
                var shape = ShapeOf(node);
                if (shape.Parameter == false || position is not ("conjunct" or "predicate") || node.getType().getSqlTypeName() != org.apache.calcite.sql.type.SqlTypeName.BOOLEAN)
                    return;

                var set = TestClass.Contains("UnderTheEmulator", StringComparison.Ordinal) ? nameof(RenderingSet.Emulator) : nameof(RenderingSet.Production);
                var names = Syntax.Names(text);
                Write([Make("suite", set, Test, shape.Tags, text, text, node, "", "names: " + string.Join(",", names.Order(StringComparer.Ordinal)), names.Count, 0, 0, 0)]);
            }

            void Write(IEnumerable<Push> pushes)
            {
                var lines = pushes.Select(p => JsonSerializer.Serialize(p)).ToList();
                lock (sink!)
                    foreach (var line in lines)
                        sink.WriteLine(line);
            }

        }

        /// <summary>Whether a push came from a translator unit test, which asks the translator alone: real, counted apart (u).</summary>
        internal static bool IsUnit(string test) => test.Contains("CosmosRexTranslatorTests", StringComparison.Ordinal);

        /// <summary>Whether a test is the order inventory's or the yardstick's (source d).</summary>
        internal static bool IsOrder(string test) =>
            test.Contains("CosmosSortInventoryTests", StringComparison.Ordinal)
            || test.Contains("CosmosDifferentialTests", StringComparison.Ordinal) && test.Contains("CalciteAllows", StringComparison.Ordinal);

        /// <summary>
        /// Whether a test is one of the parameter planning tests (source p): <c>CosmosParameterPlanningTests</c>,
        /// <c>CosmosGeographyParameterPlanningTests</c>, <c>CosmosParameterListTests</c>, and #267's two methods in
        /// <c>CosmosTemporalParsePlanningTests</c>.
        /// </summary>
        internal static bool IsParameterTest(string test) =>
            test.Contains("CosmosParameterPlanningTests", StringComparison.Ordinal) || test.Contains("CosmosGeographyParameterPlanningTests", StringComparison.Ordinal)
            || test.Contains("CosmosParameterListTests", StringComparison.Ordinal)
            || test.Contains("CosmosTemporalParsePlanningTests", StringComparison.Ordinal)
                && (test.Contains("ADateParameterComparedWithTheDeclaredSpellingsCastIsWrittenInIt", StringComparison.Ordinal)
                    || test.Contains("ADateOrTimeParameterIsNeverSentAsTheCountCalciteHoldsItIn", StringComparison.Ordinal));

        /// <summary>Whether a test is a declared-fact or temporal test the supplementary source reads (source s).</summary>
        internal static bool IsSupplementary(string test) =>
            IsParameterTest(test) == false
            && (test.Contains("CosmosDeclaredFactPlanningTests", StringComparison.Ordinal) || test.Contains("CosmosTemporalParsePlanningTests", StringComparison.Ordinal));

        /// <summary>The source a captured push is counted under, by the test it ran in.</summary>
        internal static string SourceOf(string test) =>
            IsOrder(test) ? "d" : IsUnit(test) ? "u" : IsParameterTest(test) ? "p" : IsSupplementary(test) ? "s" : "b";

        // ── Sources (a), (p) and (s): planned here ──────────────────────────────────────────────────────────────────

        /// <summary>A statement this census plans: its source, its name, its text, and how to plan it for a target.</summary>
        internal sealed record Input(string Source, string Name, string Sql, Func<CosmosServiceTarget, RelNode> Plan, bool ProductionAlone = false);

        /// <summary>
        /// The digests' statements that may hold a parameter (source a): every statement of <see cref="PlanDigests.All"/>
        /// whose text holds a <c>?</c>, the differential's 33 with parameters and the 42 date casts among them.
        /// </summary>
        internal static IEnumerable<RenderingInputs.Statement> Digested(CosmosReasoning reasoning, CosmosServiceTarget target)
        {
            var parameterised = (IEnumerable<RenderingInputs.Statement>)typeof(PlanDigests).GetMethod("Parameterised", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [reasoning, target])!;
            return RenderingInputs.All(CosmosDifferentialTests.PartitionedPredicates, reasoning, target).Concat(parameterised).Where(s => s.Sql.Contains('?'));
        }

        static object? Call(Type type, string method, params object?[] args) =>
            type.GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static).Single(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(null, args);

        static string Const(Type type, string name) =>
            (string)type.GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.GetRawConstantValue()!;

        /// <summary>
        /// The parameter planning tests' statements (source p) and the supplementary ones (source s), each planned here
        /// through the harness its test plans with, so that each is planned under both sets: map-paths' p00–p14, g00–g03,
        /// f00–f16 and t00–t10 (its §4.2 to §4.4), the cases #267 added to those classes
        /// (p15–p31, g04, g05, t11–t18), and the temporal tests' six shapes of a parse compared with a parameter (t19–t24).
        /// </summary>
        internal static IEnumerable<Input> Planned()
        {
            // The parameter planning tests' own harness, over its container, with no collation trait and no calc pass.
            var operators = SqlOperatorTables.chain(SqlStdOperatorTable.instance(), CosmosOperators.Instance);
            Input Items(string name, string sql) => new("p", name, sql, target =>
                PlannerHarness.Plan(sql, [TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/k" })).WithServiceTarget(target)], operators, collations: false, calc: false));

            string[] planning =
            [
                """SELECT c."id" FROM items AS c FETCH NEXT ? ROWS ONLY""",
                """SELECT c."id" FROM items AS c ORDER BY c."_ts" OFFSET ? ROWS FETCH NEXT ? ROWS ONLY""",
                """SELECT c."id" FROM items AS c WHERE c."id" = ?""",
                """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.type') = ?""",
                """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.type') <> ?""",
                """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.type') > ?""",
                """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.type') <= ?""",
                """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.type') LIKE ?""",
                """SELECT UPPER(CAST(? AS VARCHAR)) AS "v", c."id" FROM items AS c""",
                """SELECT TRIM(CAST(? AS VARCHAR)) AS "v", c."id" FROM items AS c""",
                """SELECT CAST(? AS VARCHAR) AS "v", c."id" FROM items AS c""",
                """SELECT c."id" FROM items AS c WHERE c."id" <> ?""",
                """SELECT c."id" FROM items AS c WHERE NOT (c."id" = ?)""",
                """SELECT c."id" FROM items AS c WHERE c."_ts" <= ?""",
                """SELECT c."id" FROM items AS c WHERE c."_ts" < ?""",
            ];
            for (var i = 0; i < planning.Length; i++)
                yield return Items("p" + i.ToString("00"), planning[i]);

            // #267's cases: the types never sent, compared beside a conjunct sent or alone, and an infinity once converted.
            string[] added =
            [
                """CAST(? AS INTERVAL DAY TO SECOND) IS NULL OR c."id" = 'a'""",
                """CAST(? AS INTERVAL DAY) IS NULL AND c."id" = 'a'""",
                """CAST(? AS INTERVAL DAY) IS NOT NULL AND c."id" = 'a'""",
                """CAST(? AS INTERVAL YEAR) IS NULL AND c."id" = 'a'""",
                """CAST(? AS INTERVAL YEAR TO MONTH) IS NULL AND c."id" = 'a'""",
                """JSON_VALUE(c."DOC", '$.u' RETURNING UUID) = ? AND c."id" = 'a'""",
                """? = JSON_VALUE(c."DOC", '$.u' RETURNING UUID) OR c."id" = 'a'""",
                """JSON_VALUE(c."DOC", '$.u' RETURNING UUID) IN (?, ?) AND c."id" = 'a'""",
                """JSON_VALUE(c."DOC", '$.b' RETURNING VARBINARY(4)) = ? AND c."id" = 'a'""",
                """JSON_VALUE(c."DOC", '$.b' RETURNING VARBINARY) = ? AND c."id" = 'a'""",
                """JSON_VALUE(c."DOC", '$.b' RETURNING BINARY(3)) IN (?, ?) AND c."id" = 'a'""",
                """JSON_QUERY(c."DOC", '$.a' RETURNING INTEGER ARRAY) <> ? AND c."id" = 'a'""",
                """JSON_QUERY(c."DOC", '$.a' RETURNING INTEGER MULTISET) <> ? AND c."id" = 'a'""",
                """JSON_QUERY(c."DOC", '$.a' RETURNING DOUBLE ARRAY) <> ? AND c."id" = 'a'""",
                """? <> JSON_QUERY(c."DOC", '$.v' RETURNING VARCHAR ARRAY) OR c."id" = 'a'""",
                """JSON_QUERY(c."DOC", '$.m' RETURNING MAP<VARCHAR, INTEGER>) <> ? AND c."id" = 'a'""",
                """JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) < ?""",
            ];
            for (var i = 0; i < added.Length; i++)
                yield return Items("p" + (planning.Length + i).ToString("00"), $"""SELECT c."id" FROM items AS c WHERE {added[i]}""");

            // Geography, through its test's own harness: Production alone, its container a static.
            var geography = typeof(CosmosGeographyParameterPlanningTests);
            var (location, view, here) = (Const(geography, "Location"), Const(geography, "View"), Const(geography, "Here"));
            string[] distances =
            [
                $"""SELECT c."id" FROM products AS c WHERE CLR_ST_GEOG_DISTANCE({location}, CAST(? AS GEOMETRY)) < 50000.0""",
                $"""SELECT s."Id" FROM {view} WHERE CLR_ST_GEOG_DISTANCE(s."Location", CAST(? AS GEOMETRY)) < 50000.0""",
                $"""SELECT c."id" FROM products AS c ORDER BY CLR_ST_GEOG_DISTANCE({location}, CAST(? AS GEOMETRY)) FETCH FIRST 5 ROWS ONLY""",
                $"""SELECT c."id" FROM products AS c WHERE CLR_ST_GEOG_DISTANCE({location}, CAST(CAST(? AS VARCHAR) AS GEOMETRY)) < 50000.0""",
                $"""SELECT c."id" FROM products AS c WHERE CLR_ST_GEOG_DWITHIN({location}, {here}, CASE WHEN TRUE THEN ? ELSE 1e0 END)""",
            ];
            for (var i = 0; i < distances.Length; i++)
            {
                var sql = distances[i];
                yield return new("p", "g" + i.ToString("00"), sql, _ => (RelNode)Call(geography, "Plan", sql)!, ProductionAlone: true);
            }

            // #267's infinity case again with the constant CASE reduced, as its test plans it a second time.
            var reduced = distances[^1];
            yield return new("p", "g" + distances.Length.ToString("00"), reduced,
                _ => (RelNode)Call(geography, "Plan", reduced, org.apache.calcite.config.NullCollation.LOW, null, true)!, ProductionAlone: true);

            // The declared-fact tests' parameterised statements, through their own harness (supplementary).
            var declared = typeof(CosmosDeclaredFactPlanningTests);
            RelNode Declared(string sql, CosmosContainerMetadata container) =>
                (RelNode)Call(declared, "PlanToCosmos", sql, container, null, false, false, null)!;
            CosmosContainerMetadata Declaring(string schema) => (CosmosContainerMetadata)Call(declared, "Declaring", schema)!;
            CosmosContainerMetadata Undeclared(bool declares) => (CosmosContainerMetadata)Call(declared, "Declared", declares)!;
            CosmosContainerMetadata Reference(string pattern) => (CosmosContainerMetadata)Call(declared, "Reference", pattern, true)!;
            var (plain, reference) = (Const(declared, "PlainUuid"), Const(declared, "Ref"));
            const string Category = """{ "type": "object", "properties": { "category": { "type": "string" } } }""";
            (string Sql, Func<CosmosContainerMetadata> Container)[] facts =
            [
                ("""SELECT c."DOC" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t') = ?""", () => Declaring("""{ "type": "object", "properties": { "t": { "type": "string" } } }""")),
                ("""SELECT c."DOC" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t') = ?""", () => Undeclared(false)),
                ($"""SELECT c."DOC" FROM items AS c WHERE {reference} = ?""", () => Undeclared(false)),
                ($"""SELECT c."DOC" FROM items AS c WHERE {reference} IN (?, ?, ?)""", () => Reference(plain)),
                ($"""SELECT c."DOC" FROM items AS c WHERE ? = {reference}""", () => Reference(plain)),
                ($"""SELECT c."DOC" FROM items AS c WHERE {reference} <> ?""", () => Reference(plain)),
                ($"""SELECT c."DOC" FROM items AS c WHERE ? < {reference}""", () => Reference(plain)),
                ($"""SELECT c."DOC" FROM items AS c WHERE {reference} >= ?""", () => Reference(plain)),
                ("""SELECT c."id" FROM items AS c WHERE c."id" > ?""", () => Undeclared(false)),
                ("""SELECT c."id" FROM items AS c WHERE c."id" > ? OR c."id" = 'x'""", () => Undeclared(false)),
                ("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.category') = ? AND c."id" > ? ORDER BY c."id" FETCH NEXT 50 ROWS ONLY""",
                    () => TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/category" })).WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(Category)!))),
                ("""SELECT COUNT(*) FROM items AS c WHERE c."id" > ?""", () => Undeclared(false)),
                ("""SELECT DISTINCT JSON_VALUE(c."DOC", '$.category') FROM items AS c WHERE c."id" > ?""", () => Undeclared(false)),
                ("""SELECT c."id" FROM items AS c WHERE c."id" > ? ORDER BY c."id" FETCH NEXT 20 ROWS ONLY""", () => Undeclared(false)),
                ("""SELECT c."id" FROM items AS c WHERE c."$.ref" < ?""", () => Undeclared(false)),
                ("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.status') = 'deleted' AND c."$.ref" < ?""",
                    () => Declaring("""{ "type": "object", "required": ["status"], "properties": { "status": { "enum": ["active", "archived"] } } }""")),
                ("""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.status') = 'deleted' AND JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) = ?""",
                    () => Declaring("""{ "type": "object", "required": ["status"], "properties": { "status": { "enum": ["active", "archived"] }, "n": { "type": "number" } } }""")),
            ];
            for (var i = 0; i < facts.Length; i++)
            {
                var (sql, container) = facts[i];
                yield return new("s", "f" + i.ToString("00"), sql, target => Declared(sql, container().WithServiceTarget(target)));
            }

            // The temporal tests' parameterised statements, through their own harness (supplementary), then #267's two
            // methods' (source p), planned without the libraries as its PlanParameter plans them.
            var temporal = typeof(CosmosTemporalParsePlanningTests);
            var (milliseconds, seconds) = (Const(temporal, "CastMilliseconds"), Const(temporal, "CastSeconds"));
            var (millisecondsPattern, secondsPattern) = (Const(temporal, "MillisecondsPattern"), Const(temporal, "SecondsPattern"));
            var (datePattern, timePattern) = (Const(temporal, "DatePattern"), Const(temporal, "TimePattern"));
            RelNode Temporal(string sql, string? pattern, CosmosServiceTarget target, bool libraries) =>
                (RelNode)Call(temporal, "PlanToCosmos", sql, ((CosmosContainerMetadata)Call(temporal, "Container", pattern)!).WithServiceTarget(target), libraries)!;
            (string Predicate, string? Pattern)[] instants =
            [
                ($"{milliseconds} > CAST(? AS TIMESTAMP)", millisecondsPattern),
                ($"{milliseconds} = ?", millisecondsPattern),
                ($"{milliseconds} <> ?", millisecondsPattern),
                ($"{milliseconds} >= ?", millisecondsPattern),
                ($"{milliseconds} < CAST(? AS TIMESTAMP(3))", millisecondsPattern),
                ($"? < {milliseconds}", millisecondsPattern),
                ($"{seconds} > CAST(? AS TIMESTAMP)", secondsPattern),
                ($"{seconds} = CAST(? AS TIMESTAMP)", secondsPattern),
                ($"{milliseconds} > CAST(? AS TIMESTAMP)", null),
                ($"{milliseconds} > CAST(? AS TIMESTAMP)", secondsPattern),
                ("""CAST(JSON_VALUE(c."DOC", '$.at') AS DATE FORMAT 'YYYY-MM-DD') = CAST(? AS DATE)""", datePattern),
            ];
            for (var i = 0; i < instants.Length; i++)
            {
                var (predicate, pattern) = instants[i];
                var sql = $"""SELECT c."DOC" FROM items AS c WHERE {predicate}""";
                yield return new("s", "t" + i.ToString("00"), sql, target => Temporal(sql, pattern, target, libraries: true));
            }

            (string Predicate, string Pattern)[] dates =
            [
                ("""JSON_VALUE(c."DOC", '$.at' RETURNING DATE) = ?""", datePattern),
                ("""JSON_VALUE(c."DOC", '$.at' RETURNING DATE) <> ?""", datePattern),
                ("""? = JSON_VALUE(c."DOC", '$.at' RETURNING DATE) AND c."id" = 'a'""", datePattern),
                ("""JSON_VALUE(c."DOC", '$.at' RETURNING TIMESTAMP) IN (?, ?) AND c."id" = 'a'""", datePattern),
                ("""JSON_VALUE(c."DOC", '$.at' RETURNING TIME) = ? OR c."id" = 'a'""", timePattern),
                ("""JSON_VALUE(c."DOC", '$.at' RETURNING TIME) <> ? AND c."id" = 'a'""", timePattern),
                ("""CAST(JSON_VALUE(c."DOC", '$.at') AS DATE) = ?""", datePattern),
                ("""CAST(JSON_VALUE(c."DOC", '$.at') AS TIMESTAMP) <> ?""", datePattern),
            ];
            for (var i = 0; i < dates.Length; i++)
            {
                var (predicate, pattern) = dates[i];
                var sql = $"""SELECT c."DOC" FROM items AS c WHERE {predicate}""";
                yield return new("p", "t" + (instants.Length + i).ToString("00"), sql, target => Temporal(sql, pattern, target, libraries: false));
            }

            // The temporal tests' comparisons of a parse with a parameter, each shape as its theory plans it without the
            // libraries (supplementary): what the suite's capture found beside map-paths' list.
            string[] shapes = ["{0} = ?", "{0} <> ?", "{0} >= ?", "{0} < CAST(? AS TIMESTAMP(3))", "? < {0}", "? >= {0}"];
            for (var i = 0; i < shapes.Length; i++)
            {
                var sql = $"""SELECT c."DOC" FROM items AS c WHERE {string.Format(System.Globalization.CultureInfo.InvariantCulture, shapes[i], milliseconds)}""";
                yield return new("s", "t" + (instants.Length + dates.Length + i).ToString("00"), sql, target => Temporal(sql, millisecondsPattern, target, libraries: false));
            }
        }

        // ── The census ──────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>A statement planned and walked: its pushes in each Cosmos subtree.</summary>
        internal static List<Push> Census(string source, string origin, Func<RelNode> plan)
        {
            RelNode planned;
            try
            {
                planned = plan();
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException { InnerException: { } x } ? x : e;
                return [new(source, "", origin, "plan", "failure", inner.GetType().Name, [], PlanDigests.Failure(inner), PlanDigests.Failure(inner), "", "", "", 0, 0, 0, 0, false, false)];
            }

            var pushes = new List<Push>();
            foreach (var cosmos in PlanDigests.Subtrees(planned, n => n is CosmosRel))
                if (PlannerHarness.TableOf(cosmos) is CosmosTable table)
                    pushes.AddRange(Walk(cosmos, table.Container, source, origin));

            return pushes;
        }

        /// <summary>Every push sources (a), (p) and (s) give, each statement planned under Production and Emulator.</summary>
        internal static List<Push> PlanAll(List<string> timings)
        {
            var pushes = new List<Push>();
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var watch = Stopwatch.StartNew();
                var harness = new HarnessReasonings();
                var reasoning = harness.Make();
                var digested = 0;
                using (harness.Planning())
                    foreach (var statement in Digested(reasoning, target))
                    {
                        digested++;
                        pushes.AddRange(Census("a", statement.Input + "/" + statement.Name, statement.Plan));
                    }

                var a = watch.Elapsed;
                var planned = 0;
                foreach (var input in Planned().Where(i => i.ProductionAlone == false || target == CosmosServiceTarget.Azure))
                {
                    planned++;
                    pushes.AddRange(Census(input.Source, "planned/" + input.Name, () => input.Plan(target)));
                }

                timings.Add($"{target}: (a) {digested:N0} statements holding '?' in {a.TotalSeconds:F0} s; (p) and (s) {planned:N0} statements in {(watch.Elapsed - a).TotalSeconds:F0} s");
            }

            return pushes;
        }

        /// <summary>
        /// Writes the census into <c>COSMOS_CENSUS_OUT</c>: sources (a), (p) and (s) planned here under Production and
        /// Emulator into <c>planned.jsonl</c>, or read from the file <c>COSMOS_CENSUS_PLANNED</c> names; the suite's captures
        /// read from the files <c>COSMOS_CENSUS_SUITE</c> names (';' between them); and <c>report.md</c> and
        /// <c>stage3-coverage-C2.tsv</c> from them all.
        /// </summary>
        [Fact(Explicit = true)]
        public void WriteCensus()
        {
            var output = Path.GetFullPath(Environment.GetEnvironmentVariable("COSMOS_CENSUS_OUT") ?? Path.Combine("TestResults", "census"));
            Directory.CreateDirectory(output);
            var timings = new List<string>();
            List<Push> pushes;
            if (Environment.GetEnvironmentVariable("COSMOS_CENSUS_PLANNED") is { Length: > 0 } read)
            {
                pushes = [.. File.ReadLines(read).Select(line => JsonSerializer.Deserialize<Push>(line)!)];
                timings.Add("planned pushes read from " + Path.GetFileName(read));
            }
            else
            {
                using (var load = new CpuLoad())
                {
                    pushes = PlanAll(timings);
                    timings.Add(load.ToString());
                }

                File.WriteAllLines(Path.Combine(output, "planned.jsonl"), pushes.Select(p => JsonSerializer.Serialize(p)));
            }

            var suites = (Environment.GetEnvironmentVariable("COSMOS_CENSUS_SUITE") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var suite in suites)
                foreach (var line in File.ReadLines(suite))
                    if (JsonSerializer.Deserialize<Push>(line) is { } push)
                        pushes.Add(push with { Source = SourceOf(push.Origin) });

            File.WriteAllText(Path.Combine(output, "report.md"), Report(pushes, timings, suites));
            File.WriteAllText(Path.Combine(output, "stage3-coverage-C2.tsv"), Coverage(pushes.Where(p => p.Row == Row.Id)));
            TestContext.Current.TestOutputHelper?.WriteLine(string.Join("\n", timings));
            pushes.Should().Contain(p => p.Source == "a" && p.Row == Row.Id, "the digests' statements with parameters are read");
        }

        static string Coverage(IEnumerable<Push> pushes)
        {
            var text = new StringBuilder("set\tposition\twritten\tsources\toccurrences\tfirst origin\tclass\ttags\tbinds\tvalue slots\tpresence slots\tcomparisons\trechecks"
                + "\tslots\ttext\trex\tir\treads\tround trips\ttriage\treason\tpos\tneg\tanchored pos\tbest\tbest form\trefutation\tclaimed"
                + "\tbest sent\tanchored best\tanchored best form\tanchored sent\tanchored claimed\tanchored refutation\tneg refutation\ts reason"
                + "\tjudged origin\tjudged ir\toccurrences classed\n");
            foreach (var group in pushes.GroupBy(p => p.Key).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var first = group.First();
                var triaged = WhereTriage.Judged(group);
                var (cls, reason) = WhereTriage.Class(triaged);
                var own = triaged.Own;
                text.Append(string.Join("\t", first.Set, first.Position, PlanDigest.Escape(first.Written), string.Join(",", group.Select(p => p.Source).Distinct().Order(StringComparer.Ordinal)),
                    group.Count(), PlanDigest.Escape(first.Origin), first.Class, string.Join(" ", first.Classes), first.Binds, first.ValueSlots, first.PresenceSlots, first.Comparisons,
                    first.Rechecks, PlanDigest.Escape(first.Slots), PlanDigest.Escape(first.Text), PlanDigest.Escape(first.Rex), PlanDigest.Escape(first.Ir), first.Reads, first.RoundTrips,
                    cls, reason, own?.Pos, own?.Neg, own?.AnchoredPos, own?.Best, PlanDigest.Escape(own?.BestForm ?? ""), PlanDigest.Escape(own?.Refutation ?? ""),
                    PlanDigest.Escape(own?.Claimed ?? ""), own?.BestSent, own?.AnchoredBest, PlanDigest.Escape(own?.AnchoredBestForm ?? ""), own?.AnchoredSent,
                    PlanDigest.Escape(own?.AnchoredClaimed ?? ""), PlanDigest.Escape(own?.AnchoredRefutation ?? ""), PlanDigest.Escape(own?.NegRefutation ?? ""),
                    PlanDigest.Escape(own?.Reason ?? ""), PlanDigest.Escape(triaged.Origin), PlanDigest.Escape(triaged.Ir), PlanDigest.Escape(WhereTriage.Occurrences(group)))).Append('\n');
            }

            return text.ToString();
        }

        /// <summary>The real sources: every one but none, since this census plans no generated population.</summary>
        internal static readonly string[] Sources = ["a", "b", "d", "u", "p", "s"];

        static string Report(List<Push> pushes, List<string> timings, string[] suites)
        {
            const string P = nameof(RenderingSet.Production), E = nameof(RenderingSet.Emulator);
            var text = new StringBuilder();
            var row = pushes.Where(p => p.Row == Row.Id).ToList();
            var bound = row.Where(p => p.Binds).ToList();
            int Distinct(IEnumerable<Push> of, string? set = null) => of.Where(p => set is null || p.Set == set).Select(p => p.Key).Distinct().Count();
            int Inlined(IEnumerable<Push> of, string set) => of.Where(p => p.Set == set).Select(p => p.InlinedKey).Distinct().Count();
            string Both(IEnumerable<Push> of) => $"{Distinct(of, P):N0} / {Distinct(of, E):N0}";

            text.Append("# Stage 3 PR 3B census, row C2\n\n");
            text.Append("Branch-only (`Tests/Planning/Stage3/TranslatorCensus.cs`, deleted at b16). Every conjunct holding a parameter that the translator writes into a pushed `WHERE`, by source and set (the build brief's §6).\n\n");
            text.Append("## Inputs\n\n");
            foreach (var source in Sources)
            {
                var of = pushes.Where(p => p.Source == source).ToList();
                var pushed = of.Where(p => p.Row == Row.Id).ToList();
                text.Append($"- ({source}) {SourceName(source)}: {of.Select(p => p.Origin).Distinct().Count():N0} origins, {pushed.Count(p => p.Binds):N0} pushes, "
                    + $"{Distinct(pushed.Where(p => p.Binds)):N0} distinct; {pushed.Count(p => p.Binds == false):N0} written with no slot of the parameter (no push); {of.Count(p => p.Row == "failure"):N0} failures.\n");
            }

            text.Append($"- Planned here: {string.Join("; ", timings)}.\n");
            text.Append($"- Suite captures read: {(suites.Length == 0 ? "none" : string.Join(", ", suites.Select(Path.GetFileName)))}.\n\n");

            text.Append("## Real distinct pushes by source (Production / Emulator)\n\n");
            text.Append("The unit is one written text, one position and one set, within its class. A push counted under several sources is counted once in the total. 3A's spelling (each slot's record inlined) is beside. Q14's floor reads real pushes without (u).\n\n");
            text.Append("| Source | Distinct | 3A's spelling |\n|---|---|---|\n");
            foreach (var source in Sources)
            {
                var of = bound.Where(p => p.Source == source).ToList();
                text.Append($"| ({source}) {SourceName(source)} | {Both(of)} | {Inlined(of, P):N0} / {Inlined(of, E):N0} |\n");
            }

            var planned = bound.Where(p => p.Source != "u").ToList();
            var floor = Math.Max(Distinct(planned, P), Distinct(planned, E)) >= 30 ? "judged on real pushes alone (Q14)" : "**under 30**: judged on all real pushes";
            text.Append($"| **all real** | **{Both(bound)}** | {Inlined(bound, P):N0} / {Inlined(bound, E):N0} |\n");
            text.Append($"| without (u) | {Both(planned)} | {Inlined(planned, P):N0} / {Inlined(planned, E):N0} |\n");
            var theirs = bound.Where(p => p.Source != "a" && p.Origin.StartsWith("planned/", StringComparison.Ordinal) == false).ToList();
            text.Append($"| 3A's sources: the suite captured, (a) and this census's own planning left out | {Both(theirs)} | {Inlined(theirs, P):N0} / {Inlined(theirs, E):N0} |\n\n");
            text.Append($"- Floor: {floor}. 3A counted C2 as 40 / 30 (`stage3-3A/census.md`), with (a) 0 / (b) 57 / (d) 10 distinct over both sets and 0 / 4 of (u).\n\n");

            text.Append("## By class (real distinct, Production / Emulator)\n\n");
            text.Append("| Class | All real | (a) | (b) | (d) | (u) | (p) | (s) |\n|---|---|---|---|---|---|---|---|\n");
            foreach (var cls in bound.GroupBy(p => p.Class).OrderBy(g => g.Key, StringComparer.Ordinal))
                text.Append($"| {cls.Key} | {Both(cls)} | " + string.Join(" | ", Sources.Select(s => Both(cls.Where(p => p.Source == s)))) + " |\n");

            text.Append("\n## The date casts (the spec's §8.3 items 15 and 16)\n\n");
            text.Append("| Item | Set | Distinct | (a) | (p) | Written |\n|---|---|---|---|---|---|\n");
            foreach (var (item, cls) in new[] { ("15", DateCastFifteen), ("16", DateCastSixteen), ("13", SafeDateCast) })
                foreach (var set in new[] { P, E })
                {
                    var of = bound.Where(p => p.Class == cls && p.Set == set).ToList();
                    text.Append($"| {item} | {set} | {Distinct(of):N0} | {Distinct(of.Where(p => p.Source == "a")):N0} | {Distinct(of.Where(p => p.Source == "p")):N0} | "
                        + string.Join("<br>", of.Select(p => p.Written).Distinct().Order(StringComparer.Ordinal).Select(w => "`" + w.Replace("|", "\\|") + "`")) + " |\n");
                }

            text.Append("\n## The tags pushes hold (real distinct, Production / Emulator)\n\n");
            text.Append("| Tag | Pushes |\n|---|---|\n");
            foreach (var tag in bound.SelectMany(p => p.Classes.Select(t => (Tag: t, Push: p))).GroupBy(x => x.Tag).OrderBy(g => g.Key, StringComparer.Ordinal))
                text.Append($"| `{tag.Key}` | {Both(tag.Select(x => x.Push))} |\n");

            text.Append("\n## Anchored and rechecked (real distinct, Production / Emulator)\n\n");
            text.Append($"- recording an anchored comparison: {Both(bound.Where(p => p.Comparisons > 0))}; a recheck tree: {Both(bound.Where(p => p.Rechecks > 0))}.\n");
            text.Append($"- guarded (a presence slot): {Both(bound.Where(p => p.PresenceSlots > 0))}.\n");

            // The tests the parameter and supplementary sources name, captured as they stand, against what this census plans.
            text.Append("\n## The parameter planning and supplementary tests, captured against planned\n\n");
            text.Append("Each push a test of sources (p) and (s) wrote while the suite ran, under the set it ran under, and whether this census's own planning of those sources writes the same text under that set.\n\n");
            var plannedKeys = bound.Where(p => p.Origin.StartsWith("planned/", StringComparison.Ordinal)).Select(p => p.Key).ToHashSet();
            var captured = bound.Where(p => p.Source is "p" or "s" && p.Origin.StartsWith("planned/", StringComparison.Ordinal) == false).GroupBy(p => p.Key).ToList();
            text.Append($"- captured distinct: {captured.Count:N0}; also planned here: {captured.Count(g => plannedKeys.Contains(g.Key)):N0}.\n");
            foreach (var missed in captured.Where(g => plannedKeys.Contains(g.Key) == false).OrderBy(g => g.Key, StringComparer.Ordinal))
                text.Append($"  - not planned here: {missed.First().Set} `{missed.First().Written.Replace("`", "'")}` ({missed.First().Origin})\n");

            text.Append("\n## Written with no slot of the parameter (no push)\n\n");
            foreach (var none in row.Where(p => p.Binds == false).GroupBy(p => p.Key).OrderBy(g => g.Key, StringComparer.Ordinal).Take(40))
                text.Append($"- {none.First().Set} ({string.Join(",", none.Select(p => p.Source).Distinct().Order(StringComparer.Ordinal))}): `{none.First().Written.Replace("`", "'")}`, e.g. {none.First().Origin}\n");

            text.Append("\n## Failures\n\n");
            foreach (var failure in pushes.Where(p => p.Row == "failure").GroupBy(p => (p.Source, p.Position, p.Text)).OrderByDescending(g => g.Count()).Take(40))
                text.Append($"- ({failure.Key.Source}) {failure.Key.Position}: {failure.Count():N0} × {failure.Key.Text}, e.g. {failure.First().Origin}\n");

            if (row.Any(p => p.Own is not null))
                text.Append('\n').Append(WhereTriage.Report(row));

            return text.ToString();
        }

        static string SourceName(string source) => source switch
        {
            "a" => "the digests' statements",
            "b" => "the suite",
            "d" => "the order inventory and the yardstick",
            "u" => "the translator's tests",
            "p" => "the parameter planning tests",
            "s" => "the declared-fact and temporal tests (supplementary)",
            _ => source,
        };

        // ── Checks on the census itself ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// The census finds the translator's pushes among the differential's statements with parameters under both sets,
        /// each a C2 push with its slots, and the date casts each in its item; what the report's source (a) rests on, over
        /// the 75 statements a build plans in seconds.
        /// </summary>
        [Fact]
        public void TheDigestedCensusFindsEveryParameterPush()
        {
            var pushes = new List<Push>();
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var harness = new HarnessReasonings();
                var reasoning = harness.Make();
                using (harness.Planning())
                    foreach (var statement in Digested(reasoning, target).Where(s => s.Input is "parameters" or "dates"))
                        pushes.AddRange(Census("a", statement.Input + "/" + statement.Name, statement.Plan));
            }

            pushes.Where(p => p.Row == "failure").Should().BeEmpty();
            pushes.Should().OnlyContain(p => p.Row == Row.Id && p.Position == "where" && p.Rex.Length > 0 && p.Ir.Length > 0);
            var bound = pushes.Where(p => p.Binds).ToList();
            foreach (var set in new[] { nameof(RenderingSet.Production), nameof(RenderingSet.Emulator) })
            {
                bound.Where(p => p.Set == set && p.Class == DateCastFifteen).Select(p => p.Written).Distinct().Should().HaveCount(5, "the six forms of each operator write one text (b01)");
                bound.Where(p => p.Set == set && p.Class == DateCastSixteen).Select(p => p.Written).Distinct().Should().HaveCount(2);
                bound.Where(p => p.Set == set && p.Origin.StartsWith("dates/", StringComparison.Ordinal)).Select(p => p.Origin).Distinct().Should().HaveCount(42, "each date cast is a translator push");
            }

            bound.Where(p => p.Set == nameof(RenderingSet.Production) && p.Origin.StartsWith("parameters/", StringComparison.Ordinal)).Select(p => p.Origin).Distinct()
                .Should().HaveCount(27, "map-paths §4.1: 27 statements a translator push under Production");
            bound.Where(p => p.Set == nameof(RenderingSet.Emulator) && p.Origin.StartsWith("parameters/", StringComparison.Ordinal)).Select(p => p.Origin).Distinct()
                .Should().HaveCount(14, "and 14 under Emulator");
            bound.Where(p => p.Set == nameof(RenderingSet.Emulator)).Should().OnlyContain(p => p.Comparisons == 0, "no anchor under the emulator");
        }

        /// <summary>
        /// The planned sources (p) and (s) each plan under the sets they name, and find the pushes map-paths found: the
        /// stored-form <c>UUID</c> and the parse comparisons listed apart, #267's date casts in item 15, and its infinity
        /// case a <c>DOUBLE</c> comparison.
        /// </summary>
        [Fact]
        public void ThePlannedSourcesFindTheirPushes()
        {
            var pushes = new List<Push>();
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var input in Planned().Where(i => i.ProductionAlone == false || target == CosmosServiceTarget.Azure))
                    pushes.AddRange(Census(input.Source, "planned/" + input.Name, () => input.Plan(target)));

            pushes.Where(p => p.Row == "failure").Should().BeEmpty();
            var bound = pushes.Where(p => p.Binds).ToList();
            foreach (var set in new[] { nameof(RenderingSet.Production), nameof(RenderingSet.Emulator) })
            {
                bound.Where(p => p.Set == set && p.Class == Apart.Uuid).Select(p => p.Origin).Distinct().Should().BeEquivalentTo(["planned/f03", "planned/f04", "planned/f05", "planned/f06", "planned/f07"]);
                bound.Where(p => p.Set == set && p.Class == DateCastFifteen).Select(p => p.Origin).Distinct().Should().BeEquivalentTo(["planned/t17", "planned/t18"]);
                bound.Should().Contain(p => p.Set == set && p.Origin == "planned/p31" && p.Classes.Contains("param:DOUBLE"));
            }

            bound.Where(p => p.Class == Apart.Parse).Select(p => p.Origin).Distinct().Should().Contain(["planned/t00", "planned/t10"]);
            bound.Where(p => p.Class == Apart.Geography).Select(p => p.Origin).Distinct().Should().Contain(["planned/g00", "planned/g01"]);
        }

    }

}
