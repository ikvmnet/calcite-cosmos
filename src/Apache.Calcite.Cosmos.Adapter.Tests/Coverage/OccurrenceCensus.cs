using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus.ProviderShaped;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Planning;

using org.apache.calcite.rel;
using org.apache.calcite.rel.core;
using org.apache.calcite.rex;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// The census (<c>DESIGN.md</c>, <i>Differential testing</i>): every expression node of every chosen plan of its sources,
    /// each with the decision that survived planning and the reason, read off the plan and off what the plan's sites told
    /// <see cref="CosmosOccurrenceCapture"/> while it was planned.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The unit is an occurrence</b>, not a push: a filter's conjunct, a projected expression, an aggregate call, a
    /// join's condition, a ranked search's score, a traversal's array and a window's call each hold one occurrence a call
    /// node, with its operator's key, arity and depth, so that what the loader dropped and the translator refused is
    /// counted beside what was sent. A pushed filter's conjunct is sent where the rendering graph printed it and written by
    /// the translator where it admitted the translator's text; a conjunct left in process is rechecked where the split sent
    /// its weakening, and computed in Calcite otherwise, with the reason its sites gave: the graph's verdict, or the
    /// translator's refusal, or none heard.
    /// </para>
    /// <para>
    /// <b>The sources on the <c>any</c> leg</b> are every statement the digests plan: the rendering check's pass over the
    /// digests' statements and the partition run's (<see cref="RenderingCheckRun.PerPullRequest"/>), the partitions held to
    /// the pull request's 200 predicates whatever the leg; the rendering check's pass over the differential's statements with parameters
    /// and the date casts, planned with no values (<see cref="Parameterised"/>); and the provider corpus's one planning pass
    /// (<see cref="Provider"/>). The suite's sources run at the gate (<see cref="OccurrenceSuiteCapture"/>).
    /// </para>
    /// </remarks>
    internal static class OccurrenceCensus
    {

        /// <summary>The decisions an occurrence takes today.</summary>
        public const string Sent = "sent", Rechecked = "rechecked", WrittenByTheTranslator = "written by the translator", Pushed = "pushed", ComputedInCalcite = "computed in Calcite",
            FailsToPlan = "fails to plan";

        /// <summary>The reason given where no site was heard asking about an expression.</summary>
        public const string NotAsked = "not asked";

        /// <summary>The reason given where every site that asked about an expression accepted it, and its node computes it in Calcite with nothing beside it refused.</summary>
        public const string NoneRefused = "no site refused it";

        /// <summary>What the reason says where a node computes in Calcite what every site accepted because its input is computed there, before the node's name.</summary>
        public const string InputComputed = "its input is computed in Calcite: ";

        /// <summary>The positions an expression stands in.</summary>
        public const string Conjunct = "filter", Projection = "projection", AggregateCall = "aggregate", JoinCondition = "join", RankedBy = "rank", Traversal = "traversal",
            WindowCall = "window";

        /// <summary>Why a window's calls are computed in Calcite.</summary>
        public const string NoWindowNode = "the adapter has no window node";

        /// <summary>What a decline by the oracle's wait says, which the census never records: it fails.</summary>
        public const string WaitDecline = "no generation within";

        /// <summary>The census's header.</summary>
        public const string Header = "source\tinput\tposition\tkey\tarity\tdepth\tdecision\treason\tcount";

        /// <summary>
        /// The provider corpus planned once in a process, each statement in a flow armed for the capture, in a reasoning of
        /// its own whose build is awaited first: each statement with its occurrences, source <c>q</c>.
        /// </summary>
        public static readonly Lazy<IReadOnlyList<(ProviderStatement Statement, IReadOnlyList<Occurrence> Occurrences)>> ProviderByStatement = new(() =>
        {
            var reasoning = TestReasoning.Own();
            return [.. ProviderStatements.All.Select(statement => (statement, Planned("q", "provider, " + statement.Way, () => ProviderSchema.Plan(statement.Sql, reasoning))))];
        });

        /// <summary>The provider corpus's occurrences (<see cref="ProviderByStatement"/>), its statements' in order.</summary>
        public static readonly Lazy<IReadOnlyList<Occurrence>> Provider = new(() => [.. ProviderByStatement.Value.SelectMany(p => p.Occurrences)]);

        /// <summary>
        /// The pull request's table: the rendering check's pass, its partitions held to the pull request's predicates, the
        /// statements with parameters the digests plan, and the provider corpus.
        /// </summary>
        public static IReadOnlyList<Occurrence> PullRequest()
        {
            var partitions = CosmosDifferentialTests.PartitionStatements(CosmosDifferentialTests.DefaultPartitionedPredicates).Count;
            var run = RenderingCheckRun.PerPullRequest.Value;
            return [.. run.Occurrences.Where(o => o.Occurrence.Source != "c" || o.Index < partitions).Select(o => o.Occurrence).Concat(Parameterised()).Concat(Provider.Value)];
        }

        /// <summary>
        /// The statements with parameters the digests plan with no values, source <c>a</c>: the differential's, read off the
        /// rendering check's pass over them (<see cref="RenderingCheckRun.WithParameters"/>), and the date casts, planned once
        /// in a process in a reasoning of their own.
        /// </summary>
        public static IEnumerable<Occurrence> Parameterised() => RenderingCheckRun.WithParameters.Value.Occurrences.Select(o => o.Occurrence).Concat(DateCasts.Value);

        /// <summary>The date casts the digests plan (<see cref="PlanDigests.DateCastStatements"/>), planned once in a process.</summary>
        internal static readonly Lazy<IReadOnlyList<Occurrence>> DateCasts = new(() =>
        {
            var reasoning = TestReasoning.Own();
            return [.. PlanDigests.DateCastStatements(reasoning, CosmosServiceTarget.Azure).SelectMany(statement => Planned("a", statement.Input, statement.Plan))];
        });

        /// <summary>
        /// Plans a statement in a flow armed for the capture and for the rendering capture, whose weakenings say which
        /// conjuncts the split rechecks, and walks its chosen plan; a statement that does not plan is one occurrence saying so.
        /// </summary>
        public static IReadOnlyList<Occurrence> Planned(string source, string input, Func<RelNode> plan)
        {
            var heard = new OccurrenceRecorder();
            var rendering = new RenderingRecorder();
            RelNode planned;
            using (heard.Arm())
            using (rendering.Arm())
                try
                {
                    planned = plan();
                }
                catch (Exception e)
                {
                    return [Failed(source, input, e)];
                }

            return Walk(source, input, planned, heard.Heard, WeakenedOf(rendering));
        }

        /// <summary>
        /// The provider corpus explained through a connection, as a provider's own statements reach the adapter, the model
        /// view named rather than inlined: each statement's occurrences, read off the nodes Volcano chose (<see cref="ChosenNodes"/>),
        /// which hold its sets as inputs, so that a pushed filter's conjuncts are read as its sites told them.
        /// </summary>
        public static IReadOnlyList<Occurrence> ThroughAConnection()
        {
            var reasoning = TestReasoning.Own();
            using var connection = ProviderSchema.DataSource(reasoning).CreateConnection();
            connection.Open();
            var occurrences = new List<Occurrence>();
            foreach (var statement in ProviderStatements.All)
            {
                var input = "provider through a connection, " + statement.Way;
                var sql = statement.Sql.Replace(ProviderSchema.From(ProviderSchema.View), ProviderSchema.From(ProviderSchema.View, connection: true), StringComparison.Ordinal);
                var heard = new OccurrenceRecorder();
                var rendering = new RenderingRecorder();
                var chosen = new ChosenNodes();
                Exception? failure = null;
                using (heard.Arm())
                using (rendering.Arm())
                using (org.apache.calcite.runtime.Hook.PLANNER.addThread(chosen))
                    try
                    {
                        using var command = connection.CreateCommand();
                        command.CommandText = "EXPLAIN PLAN FOR " + sql;
                        command.ExecuteScalar();
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }

                if (failure is not null || chosen.Nodes.Count == 0)
                {
                    occurrences.Add(Failed("q", input, failure ?? new InvalidOperationException("no plan was chosen")));
                    continue;
                }

                var said = Said(heard.Heard);
                var weakened = WeakenedOf(rendering);
                occurrences.AddRange(chosen.Nodes.SelectMany(node => Node("q", input, node, said, weakened, Heard)));
            }

            return occurrences;
        }

        /// <summary>
        /// The conjuncts whose weakening the split sent, which the plan keeps in process as their recheck, each as a residual
        /// can hold it (<see cref="Simplified"/>).
        /// </summary>
        public static IReadOnlySet<string> WeakenedOf(RenderingRecorder rendering) =>
            rendering.Records.Where(r => r.Site == 3).Select(r => Simplified(r.Statement.RexBuilderForCheck, r.Statement.Conjuncts[r.Conjunct])).ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// A condition's digest as a residual can hold it: simplified as Calcite simplifies a filter's condition, which keeps
        /// a row only where it is true, with every cast left out. Planning simplifies the residual the split leaves, so a
        /// path's equality with itself is a test that it is not null there.
        /// </summary>
        static string Simplified(RexBuilder rexBuilder, RexNode condition) =>
            Uncast(new RexSimplify(rexBuilder, org.apache.calcite.plan.RelOptPredicateList.EMPTY, RexUtil.EXECUTOR).simplifyUnknownAsFalse(condition));

        /// <summary>
        /// A condition over a node's input, and the same over the input of each projection beneath it, as the split was asked
        /// of it where the plan moved its residual above a projection; itself alone where the node has no one input, a join's
        /// condition being over both.
        /// </summary>
        static IEnumerable<RexNode> PushedPast(RexNode condition, RelNode? input)
        {
            yield return condition;
            while (input is not null)
                switch (input is org.apache.calcite.plan.volcano.RelSubset subset ? subset.getBest() ?? subset.getOriginal() : input)
                {
                    case Project project:
                        condition = org.apache.calcite.plan.RelOptUtil.pushPastProject(condition, project);
                        yield return condition;
                        input = project.getInput();
                        break;
                    case Filter filter:
                        input = filter.getInput();
                        break;
                    case org.apache.calcite.rel.convert.Converter converter:
                        input = converter.getInput(0);
                        break;
                    default:
                        yield break;
                }
        }

        /// <summary>The occurrence of a statement that did not plan.</summary>
        public static Occurrence Failed(string source, string input, Exception e) => new(source, input, "statement", "", 0, 0, FailsToPlan, PlanDigests.Failure(e));

        /// <summary>
        /// Every occurrence of a chosen plan: each node from the root, left to right, a pushed filter's conjuncts read off the
        /// statement the implementor renders from.
        /// </summary>
        public static IReadOnlyList<Occurrence> Walk(string source, string input, RelNode planned, IReadOnlyList<OccurrenceHeard> heard, IReadOnlySet<string> weakened)
        {
            var said = Said(heard);
            var occurrences = new List<Occurrence>();
            foreach (var node in PlanDigests.Subtrees(planned, _ => true, descend: true))
                occurrences.AddRange(Node(source, input, node, said, weakened, Implemented));

            return occurrences;
        }

        /// <summary>
        /// The occurrences one node holds, its inputs apart: what a plan's walk reads at each node, and what the suite's capture
        /// reads of each node Volcano chose, whose inputs are its sets. A node whose expressions Calcite's own shuttle does not
        /// visit is read by its kind: a ranked search's score and projections, a traversal's array and a window's calls.
        /// </summary>
        public static IEnumerable<Occurrence> Node(string source, string input, RelNode node, ILookup<string, OccurrenceHeard> said, IReadOnlySet<string> weakened,
            Func<CosmosFilter, ILookup<string, OccurrenceHeard>, IEnumerable<(RexNode Conjunct, string Decision, string Reason)>> pushed)
        {
            IEnumerable<Occurrence> Of(RexNode top, string position, string decision, string reason) => Expand(source, input, top, position, decision, reason);
            IEnumerable<Occurrence> InProcess(RexNode condition, string position) => CosmosFilterStatement.ConjunctsOf(condition).SelectMany(c =>
                PushedPast(c, node is Join ? null : node.getInput(0)).Any(pushed => weakened.Contains(Simplified(node.getCluster().getRexBuilder(), pushed))) ? Of(c, position, Rechecked, "") : Of(c, position, ComputedInCalcite, ReasonOf(c)));

            // Why the node computes an expression in Calcite: a site's refusal of it, or none heard; and where every site that
            // asked accepted it, the node's own reason, asked once.
            string? accepted = null;
            string ReasonOf(RexNode e) => RefusalOf(said, e) ?? (accepted ??= Accepted(node, said));

            switch (node)
            {
                case CosmosFilter filter:
                    return pushed(filter, said).SelectMany(p => Of(p.Conjunct, Conjunct, p.Decision, p.Reason));
                case Filter filter:
                    return InProcess(filter.getCondition(), Conjunct);
                case Project project when node is CosmosRel:
                    return project.getProjects().toArray().Cast<RexNode>().SelectMany(e => Of(e, Projection, WrittenByTheTranslator, ""));
                case Project project:
                    return project.getProjects().toArray().Cast<RexNode>().SelectMany(e => Of(e, Projection, ComputedInCalcite, ReasonOf(e)));
                case Calc calc:
                {
                    var program = calc.getProgram();
                    var condition = program.getCondition() is { } c ? InProcess(program.expandLocalRef(c), Conjunct) : [];
                    return condition.Concat(program.getProjectList().toArray().Cast<RexLocalRef>().Select(program.expandLocalRef)
                        .SelectMany(e => Of(e, Projection, ComputedInCalcite, ReasonOf(e))));
                }
                case Aggregate aggregate:
                    return aggregate.getAggCallList().toArray().Cast<org.apache.calcite.rel.core.AggregateCall>().Select(call => new Occurrence(source, input, AggregateCall,
                        CosmosOperatorKey.Of(call.getAggregation()), call.getArgList().size(), 0, node is CosmosRel ? Pushed : ComputedInCalcite,
                        node is CosmosRel ? "" : RefusalOf(said, call.toString()) ?? (accepted ??= Accepted(node, said))));
                case CosmosRank rank:
                    // A ranked search's score is written into its ORDER BY RANK and nowhere else, beside the projections it
                    // subsumes.
                    return Of(rank.Rank, RankedBy, WrittenByTheTranslator, "").Concat(rank.Projects.toArray().Cast<RexNode>().SelectMany(e => Of(e, Projection, WrittenByTheTranslator, "")));
                case CosmosUnnest unnest:
                    return Of(unnest.Array, Traversal, WrittenByTheTranslator, "");
                case Window window:
                    return window.groups.toArray().Cast<Window.Group>().SelectMany(g => g.aggCalls.toArray().Cast<RexNode>()).SelectMany(call => Of(call, WindowCall, ComputedInCalcite, NoWindowNode));
                case CosmosLookupJoin lookup:
                    // The key equality restricts the probe's statement, sent with each batch's keys, and is compared again as
                    // the join pairs each row: rechecked, as the rule told it of the join it converted.
                    return Of(lookup.getCondition(), JoinCondition, Rechecked, ToldOf(said, lookup.getCondition()));
                case Join join:
                    return InProcess(join.getCondition(), JoinCondition);
                default:
                {
                    var collector = new TopLevel();
                    node.accept(collector);
                    var position = node.getRelTypeName().ToLowerInvariant();
                    return collector.Expressions.SelectMany(e => node is CosmosRel ? Of(e, position, WrittenByTheTranslator, "") : Of(e, position, ComputedInCalcite, ReasonOf(e)));
                }
            }
        }

        /// <summary>
        /// A pushed filter's conjuncts, read off the statement the implementor renders it from: sent where the rendering graph
        /// printed it, written by the translator where it admitted the translator's text, and computed in Calcite otherwise;
        /// a weakening the split pushed beside them is no conjunct of the statement (<see cref="IsWeakening"/>).
        /// </summary>
        static IEnumerable<(RexNode, string, string)> Implemented(CosmosFilter filter, ILookup<string, OccurrenceHeard> said)
        {
            if (PlannerHarness.TableOf(filter) is not CosmosTable table)
                return Heard(filter, said);

            var rexBuilder = filter.getCluster().getRexBuilder();
            var implementor = new CosmosImplementor(rexBuilder, table.Container);
            try
            {
                implementor.Visit(filter.getInput());
            }
            catch (Exception)
            {
                return Heard(filter, said);
            }

            var statement = CosmosFilterStatement.Of(filter.Sent(implementor), implementor.Fields, implementor.Readings, table.Container, rexBuilder, implementor.RootAlias);
            var decided = Enumerable.Range(0, statement.Conjuncts.Count).Where(i => IsWeakening(said, filter, statement.Conjuncts[i]) == false).Select(i => (statement.Conjuncts[i], statement.IsAdmitted(i)
                ? statement.Form(i) is not null ? Sent : WrittenByTheTranslator
                : ComputedInCalcite, statement.IsAdmitted(i) ? "" : RefusalOf(said, statement.Conjuncts[i]) ?? NoneRefused)).ToList();
            GC.KeepAlive(statement);
            return decided;
        }

        /// <summary>
        /// A pushed filter's conjuncts as its sites told them, where no implementor reads its input: sent where the graph
        /// proved one, written by the translator where it wrote one, and sent otherwise, as the filter sends it; a weakening
        /// the split pushed beside them is no conjunct of the statement (<see cref="IsWeakening"/>).
        /// </summary>
        public static IEnumerable<(RexNode, string, string)> Heard(CosmosFilter filter, ILookup<string, OccurrenceHeard> said) =>
            CosmosFilterStatement.ConjunctsOf(filter.getCondition()).Where(c => IsWeakening(said, filter, c) == false).Select(c => (c,
                said[c.ToString()].Any(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome == "written by the translator") ? WrittenByTheTranslator : Sent, ""));

        /// <summary>
        /// Whether a pushed filter's conjunct is a weakening the split pushed beside the conjuncts it admitted, a restriction
        /// the adapter adds, whose conjunct is counted rechecked where the plan keeps it in process: where the split that built
        /// the filter told it as one, which it tells with the filter's condition. A conjunct the split admitted is the
        /// statement's, though another split pushed a weakening equal to it in a filter the plan did not choose.
        /// </summary>
        static bool IsWeakening(ILookup<string, OccurrenceHeard> said, CosmosFilter filter, RexNode conjunct) =>
            said[conjunct.toString()].Any(h => h.Site == CosmosOccurrenceCapture.Split && h.Position == CosmosOccurrenceCapture.SplitWeakening
                && h.Reason == filter.getCondition().toString());

        /// <summary>One occurrence for each call node of an expression, the expression's own at depth 0, outermost first.</summary>
        static IEnumerable<Occurrence> Expand(string source, string input, RexNode top, string position, string decision, string reason)
        {
            var found = new List<Occurrence>();
            void Visit(RexNode node, int depth)
            {
                switch (node)
                {
                    case RexCall call:
                        found.Add(new(source, input, position, CosmosOperatorKey.Of(call.getOperator()), call.getOperands().size(), depth, decision, reason)
                        {
                            Parameterised = depth == 0 && HoldsAParameter(call),
                        });
                        foreach (var operand in call.getOperands().toArray().Cast<RexNode>())
                            Visit(operand, depth + 1);
                        break;
                    case RexFieldAccess access:
                        Visit(access.getReferenceExpr(), depth + 1);
                        break;
                }
            }

            Visit(top, 0);
            return found;
        }

        /// <summary>Whether an expression holds a parameter anywhere within it.</summary>
        static bool HoldsAParameter(RexNode node) => node switch
        {
            RexDynamicParam => true,
            RexCall call => call.getOperands().toArray().Cast<RexNode>().Any(HoldsAParameter),
            RexFieldAccess access => HoldsAParameter(access.getReferenceExpr()),
            _ => false,
        };

        /// <summary>
        /// What the sites told, by each expression's digest and, apart, by its digest with every cast left out, a safe cast
        /// among them: Calcite's simplifier drops a cast of a cast, and a safe cast that converts nothing, when a program's
        /// expressions are merged into a residual's, so that the residual a plan holds can read a conjunct a site was asked of
        /// with fewer casts.
        /// </summary>
        public static ILookup<string, OccurrenceHeard> Said(IEnumerable<OccurrenceHeard> heard) =>
            heard.SelectMany(h => new[] { (Key: h.Digest, Heard: h), (Key: UncastKey + h.Uncast, Heard: h) }).ToLookup(p => p.Key, p => p.Heard, StringComparer.Ordinal);

        /// <summary>The prefix of a key <see cref="Said"/> files an expression under by its digest with every cast left out.</summary>
        const string UncastKey = "uncast: ";

        /// <summary>An expression's digest with every cast left out, a safe cast among them, its operands' in its place.</summary>
        public static string Uncast(RexNode node) => node switch
        {
            RexCall call when call.getKind() == org.apache.calcite.sql.SqlKind.CAST || call.getKind() == org.apache.calcite.sql.SqlKind.SAFE_CAST => Uncast((RexNode)call.getOperands().get(0)),
            RexCall call => call.getOperator().getName() + "(" + string.Join(", ", call.getOperands().toArray().Cast<RexNode>().Select(Uncast)) + ")",
            _ => node.toString(),
        };

        /// <summary>
        /// Why an expression stayed in process, as its sites told it of the expression, or where none told of it, of the
        /// expression with every cast left out (<see cref="Said"/>); none where every site that asked accepted it.
        /// </summary>
        public static string? RefusalOf(ILookup<string, OccurrenceHeard> said, RexNode node) =>
            said[node.toString()].Any(Answers) ? RefusalOf(said, node.toString()) : RefusalOf(said, UncastKey + Uncast(node));

        /// <summary>Whether a site's telling answers a question about the expression: the split's tells only what it split and pushed.</summary>
        static bool Answers(OccurrenceHeard heard) => heard.Site != CosmosOccurrenceCapture.Split;

        /// <summary>
        /// Whether a site's answer accepts the expression: the graph proved it, the translator wrote it, the aggregate rule
        /// pushed it, the service orders by it or the lookup join rule restricted by it; no reason it stayed in process.
        /// </summary>
        static bool Accepts(OccurrenceHeard heard) => heard.Outcome is "proved" or "written by the translator" or "written" or "pushed" or "ordered by the service" or "restricted";

        /// <summary>
        /// Why an expression stayed in process, as its sites told it: the graph's verdict where it was asked, the translator's
        /// refusal where it was, the aggregate rule's or the lookup join rule's; that nothing asked about it; or none where
        /// every site that asked accepted it, since an acceptance is no reason.
        /// </summary>
        public static string? RefusalOf(ILookup<string, OccurrenceHeard> said, string digest)
        {
            var heard = said[digest].Where(Answers).ToList();
            if (heard.Count == 0)
                return NotAsked;

            if (heard.LastOrDefault(h => h.Site == CosmosOccurrenceCapture.Filter && h.Outcome is not ("written by the translator" or "refused by the translator") && Accepts(h) == false) is { } graph)
                return "the graph: " + graph.Outcome + (graph.Reason is { } why ? ", " + Line(why) : "");
            if (heard.LastOrDefault(h => h.Site == CosmosOccurrenceCapture.Translator && h.Outcome == "refused") is { } refusal)
                return "the translator's refusal: " + Line(refusal.Reason ?? "");

            return heard.LastOrDefault(h => Accepts(h) == false) is { } last ? Told(last) : null;
        }

        /// <summary>What the last site to answer about an expression told, accepted or not: why a lookup join's key is rechecked.</summary>
        static string ToldOf(ILookup<string, OccurrenceHeard> said, RexNode node) =>
            said[node.toString()].Where(Answers).LastOrDefault() is { } last ? Told(last) : NotAsked;

        /// <summary>A site's answer as the census writes it: the site, its outcome and its reason.</summary>
        static string Told(OccurrenceHeard heard) => heard.Site + ": " + heard.Outcome + (heard.Reason is { } reason ? ", " + Line(reason) : "");

        /// <summary>
        /// Why a node computes in Calcite an expression every site that asked about accepted: its input is computed in
        /// Calcite, naming the node; or it holds an expression a site refused, which keeps it whole in process, named with
        /// the refusal; or <see cref="NoneRefused"/>.
        /// </summary>
        static string Accepted(RelNode node, ILookup<string, OccurrenceHeard> said)
        {
            var inputs = node.getInputs().toArray().Cast<RelNode>().Select(i => i is org.apache.calcite.plan.volcano.RelSubset subset ? subset.getBest() ?? subset.getOriginal() : i);
            if (inputs.FirstOrDefault(i => i is not null and not (CosmosRel or org.apache.calcite.rel.convert.Converter)) is { } computed)
                return InputComputed + computed.getRelTypeName();

            IEnumerable<RexNode> Conjuncts(RexNode? condition) => condition is null ? [] : CosmosFilterStatement.ConjunctsOf(condition);
            var expressions = node switch
            {
                Filter filter => Conjuncts(filter.getCondition()),
                Project project => project.getProjects().toArray().Cast<RexNode>(),
                Calc calc => Conjuncts(calc.getProgram().getCondition() is { } c ? calc.getProgram().expandLocalRef(c) : null)
                    .Concat(calc.getProgram().getProjectList().toArray().Cast<RexLocalRef>().Select(calc.getProgram().expandLocalRef)),
                Join join => Conjuncts(join.getCondition()),
                _ => [],
            };
            var refused = expressions.OfType<RexCall>().Select(e => (Key: CosmosOperatorKey.Of(e.getOperator()), Refusal: RefusalOf(said, e)))
                .Concat(node is Aggregate aggregate
                    ? aggregate.getAggCallList().toArray().Cast<org.apache.calcite.rel.core.AggregateCall>().Select(call => (Key: CosmosOperatorKey.Of(call.getAggregation()), Refusal: RefusalOf(said, call.toString())))
                    : [])
                .FirstOrDefault(r => r.Refusal is not (null or NotAsked));
            return refused.Refusal is { } refusal ? "beside " + refused.Key + ", " + refusal : NoneRefused;
        }

        /// <summary>A reason's first line, at most 200 characters.</summary>
        static string Line(string text)
        {
            var line = text.Split('\n')[0].TrimEnd('\r').Replace('\t', ' ');
            return line.Length <= 200 ? line : line[..200];
        }

        /// <summary>The census as a table: one line for each source, input, position, key, arity, depth, decision and reason, with its count, ordered.</summary>
        public static IReadOnlyList<string> Table(IEnumerable<Occurrence> occurrences) =>
            [.. occurrences.GroupBy(o => o with { Parameterised = false }).Select(g => string.Join('\t', g.Key.Source, g.Key.Input, g.Key.Position, g.Key.Key, g.Key.Arity.ToString(CultureInfo.InvariantCulture),
                g.Key.Depth.ToString(CultureInfo.InvariantCulture), g.Key.Decision, g.Key.Reason, g.Count().ToString(CultureInfo.InvariantCulture))).Order(StringComparer.Ordinal)];

        /// <summary>
        /// The census's counts by decision and source, as a pull request's body reports them, with each source's deepest
        /// nesting, and how many of its occurrences stayed in process because the rendering graph's run stopped at its limit.
        /// </summary>
        public static IEnumerable<string> Counts(IEnumerable<Occurrence> occurrences)
        {
            var list = occurrences.ToList();
            foreach (var source in list.GroupBy(o => o.Source).OrderBy(g => g.Key, StringComparer.Ordinal))
                yield return $"{source.Key}: {source.Count()} occurrences; " + string.Join(", ", source.GroupBy(o => o.Decision).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => $"{g.Key} {g.Count()}")) + $"; the deepest nested {source.Max(o => o.Depth)}; {source.Count(o => o.Reason.StartsWith("the graph: incomplete", StringComparison.Ordinal))} past the graph's limit";
        }

        /// <summary>
        /// The provider corpus's gap: how many of its filters' conditions compare with a parameter, every one of which the
        /// provider casts, how many of those the rendering graph sent or was asked to admit, and how many it weakened, read
        /// off the occurrences' reasons and decisions; a condition the planner added beside them, a weakening's presence
        /// test among them, holds none.
        /// </summary>
        public static string Gap(IEnumerable<Occurrence> occurrences)
        {
            var provider = occurrences.Where(o => o.Source == "q" && o.Position == Conjunct && o.Parameterised).ToList();
            var asked = provider.Count(o => o.Decision == Sent || o.Reason.StartsWith("the graph: ", StringComparison.Ordinal));
            var text = new StringBuilder($"the provider corpus: {provider.Count} conditions compare with a cast parameter; {asked} sent by the graph or asked of it to admit, {provider.Count(o => o.Decision == Rechecked)} weakened by it; ");
            text.Append(string.Join(", ", provider.GroupBy(o => o.Decision).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}")));
            return text.ToString();
        }

        /// <summary>Collects a node's top-level expressions, descending into none.</summary>
        sealed class TopLevel : RexShuttle
        {

            public List<RexNode> Expressions { get; } = [];

            public override RexNode visitCall(RexCall call)
            {
                Expressions.Add(call);
                return call;
            }

            public override RexNode visitOver(RexOver over)
            {
                Expressions.Add(over);
                return over;
            }

        }

    }

}
