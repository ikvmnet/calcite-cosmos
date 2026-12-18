using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Coverage;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus;
using Apache.Calcite.Cosmos.Adapter.Tests.Planning;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using org.apache.calcite.rel;
using org.apache.calcite.rex;
using org.apache.calcite.sql;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// The check run (spec §5.3, as Appendix E amends it): each input planned and implemented in a flow armed for the
    /// capture, then what the service is asked together checked as one junction in S: each <c>WHERE</c>
    /// sent, and each statement never sent as the conjunction its rounds admitted (<c>DESIGN.md</c>, <i>A check is what
    /// the service is asked together</i>).
    /// </summary>
    internal sealed class RenderingCheckRun
    {

        /// <summary>
        /// The set CI asserts under: every target the adapter serves, since the probe account's record of 2026-10-21 widened
        /// to Azure the outcomes it was run on.
        /// </summary>
        public const RenderingSet AssertedSet = RenderingSet.Portable;

        /// <summary>The set every check is read under beside the asserted one, and reported, never asserted.</summary>
        public const RenderingSet BesideSet = RenderingSet.Emulator;

        /// <summary>The targets the asserted set serves, each of which a proof must hold on.</summary>
        public static IEnumerable<RenderingTarget> Targets => ProbeRows.Measured.Serves[AssertedSet];

        /// <summary>One S a process, its generations defined from the registry's rows, which generate mode's runs ask too.</summary>
        internal static readonly RenderingGraph Measured = new(() => ProbeRows.Measured);

        readonly RenderingGraph Graph;

        /// <summary>
        /// The pull request's run, once a process, in generate mode's schema of its own: the partition run's 200 predicates, or
        /// 1,000 at the gate; and every bundle production's sites open as it plans, told through that schema's probe.
        /// </summary>
        public static readonly Lazy<RenderingCheckRun> PerPullRequest = new(() =>
        {
            var generated = new RenderingGenerateRun();
            var reasoning = generated.Reasoning;
            return Over(RenderingInputs.All(CosmosDifferentialTests.PartitionedPredicates, reasoning).Append(RenderingInputs.Parameterised(reasoning)).Append(RenderingInputs.CastOfTyped(reasoning)),
                generated: generated);
        });

        /// <summary>
        /// Line 12 over what S writes of a parameter (3B), a run of its own, once a process: the differential's statements
        /// with parameters, in a reasoning of their own, their records read with each run-time slot as its parameter's place.
        /// Generate mode reads none of them: lines 1 and 2 judge a form by the service's model, which reads no parameter's
        /// place, and line 35 judges a parameter's forms through the reader.
        /// </summary>
        public static readonly Lazy<RenderingCheckRun> WithParameters = new(() =>
        {
            var reasoning = new CosmosReasoning();
            return Over(RenderingInputs.Differential("parameters", CosmosDifferentialTests.ParameterisedStatements,
                RenderingInputs.Built([.. CosmosDifferentialTests.Containers.Select(c => c.WithReasoning(reasoning))])));
        });

        readonly Action<RenderingSet, TimeSpan>? Timed;

        /// <param name="memo">The memo, or one of its own.</param>
        /// <param name="graph">The S it checks in: the registry's, or a plant's of its own.</param>
        /// <param name="timed">Told each bundle's time from open to dispose, with its set (the cost line).</param>
        /// <param name="generated">Generate mode's run, whose schema the inputs plan in, read once each statement's checks are made; none where <c>null</c>.</param>
        public RenderingCheckRun(RenderingMemo? memo = null, RenderingGraph? graph = null, Action<RenderingSet, TimeSpan>? timed = null, RenderingGenerateRun? generated = null) =>
            (Memo, Graph, Timed, Generated) = (memo ?? new RenderingMemo(), graph ?? Measured, timed, generated);

        public RenderingMemo Memo { get; }

        /// <summary>Generate mode's run over every statement planned, where the run carries one.</summary>
        public RenderingGenerateRun? Generated { get; }

        /// <summary>Every conjunct a check holds, one row each, with what the check says.</summary>
        public ConcurrentQueue<Checked> Conjuncts { get; } = new();

        /// <summary>Every text captured at either site, once a text with its values inlined: what the reader is held to.</summary>
        public ConcurrentDictionary<string, (string Text, IReadOnlyList<CosmosParameter> Parameters, bool InFamily, IReadOnlyDictionary<string, string> Places)> Captured { get; } = new();

        /// <summary>Every conjunct's IR a site wrote, by its digest: the atoms the inputs load.</summary>
        public ConcurrentDictionary<string, SqlPredicate> Irs { get; } = new();

        /// <summary>
        /// What the cross-checks found: a conjunct written two ways with its values inlined, a <c>WHERE</c> that is not the
        /// conjunction of the texts its statements sent, or a text claimed that does not read back.
        /// </summary>
        public ConcurrentQueue<string> Mismatches { get; } = new();

        /// <summary>Text a <c>WHERE</c> holds that no site wrote: written outside the translator.</summary>
        public ConcurrentQueue<(string Input, string Name, string Text)> Outside { get; } = new();

        /// <summary>A statement admitted more than once, or one holding a conjunct S owns admitted while its plan was implemented.</summary>
        public ConcurrentQueue<(string Input, string Name, string Why)> Readmitted { get; } = new();

        /// <summary>How many statements were admitted, and how many of those first while implementing, owning nothing.</summary>
        public (long Statements, long UnownedAtImplementation) Admissions => (Interlocked.Read(ref _admissions), Interlocked.Read(ref _unownedAtImplementation));

        long _admissions, _unownedAtImplementation, _rows;

        /// <summary>The most rows any bundle's run left in its own scope, against <see cref="RenderingBundle.RowLimit"/> (line 39).</summary>
        public long MostRows => Interlocked.Read(ref _rows);

        /// <summary>A statement that failed to plan or to implement, or a check whose statements share no root.</summary>
        public ConcurrentQueue<(string Input, string Name, string Failure)> Failures { get; } = new();

        /// <summary>
        /// The census's occurrences of every statement's chosen plan (<see cref="OccurrenceCensus"/>), each with the index of
        /// its statement within its input: the digests' statements as source <c>a</c>, the partition run's as <c>c</c>.
        /// </summary>
        public ConcurrentQueue<(Occurrence Occurrence, int Index)> Occurrences { get; } = new();

        /// <summary>The logical expressions each corpus statement's planner registered, by the statement's name, with its text.</summary>
        public ConcurrentQueue<(string Name, string Sql, int Registered)> Registered { get; } = new();

        /// <summary>
        /// Checks every input; the corpus's share one harness and are planned one at a time, the rest two at a time. Where a
        /// generate run is given, the inputs plan in its schema (<see cref="RenderingGenerateRun.Reasoning"/>).
        /// </summary>
        public static RenderingCheckRun Over(IEnumerable<RenderingInputs.Statement> inputs, Action<RenderingSet, TimeSpan>? timed = null, RenderingGenerateRun? generated = null)
        {
            var run = new RenderingCheckRun(timed: timed, generated: generated);
            var all = inputs.ToList();
            foreach (var input in all.Where(i => i.Input == "corpus"))
                run.Plan(input);

            Parallel.ForEach(all.Where(i => i.Input != "corpus"), new ParallelOptions { MaxDegreeOfParallelism = 2 }, run.Plan);
            return run;
        }

        /// <summary>
        /// Checks a claim of a form for the conjunction of conjuncts, each with its own member of the form or none, under the
        /// asserted set and under <see cref="BesideSet"/>; memoised on the import the callback makes, which it
        /// is first asked with no bundle, for the report alone, and recording the atoms it stated beneath their strata.
        /// </summary>
        /// <param name="beside">
        /// Each plain root claimed beside the conjunct its anchored copy stands for (3B), with the text read over the
        /// parameter's own place: the twin rule copies a plain leaf's agreement with a form to its anchored copy, and in check
        /// mode a plain leaf meets a form only through a claim of its root, as the admission asks both roots in one bundle.
        /// </param>
        /// <param name="set">
        /// The set the claim is asserted under: <see cref="AssertedSet"/>, or for a text holding an anchored comparison the set
        /// its statement was planned under (3B), whose admission stood on the copy, an anchor place being written under a
        /// bounded set alone.
        /// </param>
        public (RenderingMemo.Entry Entry, ImportReport Import) Check(IReadOnlyList<SqlPredicate> conjuncts, ServiceForm form, IReadOnlyList<ServiceForm?> members,
            Verdict claim, Func<RenderingBundle?, ImportReport> import, IReadOnlyList<RenderingMemo.Beneath>? stated = null, IReadOnlyList<JsonFactRule>? rules = null,
            IReadOnlyList<(SqlPredicate Root, ServiceForm Form)>? beside = null, RenderingSet set = AssertedSet)
        {
            var ir = conjuncts.Count == 1 ? conjuncts[0] : new SqlPredicate.And(conjuncts);
            var report = import(null);
            var besides = beside ?? [];
            var key = new RenderingMemoKey(ir.Digest, report.Digest, form.Text + string.Concat(besides.Select(b => " beside " + b.Root.Digest + " " + b.Form.Text)), claim, set,
                RenderingAnswerMemo.DigestOf(Graph.Current()));
            return (Memo.GetOrAdd(key, id =>
            {
                var started = Stopwatch.GetTimestamp();
                var (asserted, run, alone, failure, what) = Bundle(set);
                Timed?.Invoke(set, Stopwatch.GetElapsedTime(started));
                started = Stopwatch.GetTimestamp();
                var (beside, besideRun, _, declined, _) = Bundle(BesideSet);
                Timed?.Invoke(BesideSet, Stopwatch.GetElapsedTime(started));
                return new RenderingMemo.Entry(id, key, asserted, run, beside, besideRun, alone, failure ?? declined, what);
            }), report);

            (RenderingVerdict, RenderingRun, IReadOnlyList<RenderingVerdict?>, Exception?, RenderingMemo.Claimed?) Bundle(RenderingSet asking)
            {
                using var bundle = Graph.Open(asking);
                var each = conjuncts.Select(bundle.Write).ToList();
                var root = bundle.Write(ir);
                var plain = besides.Select(b => (Term: bundle.Write(b.Root), b.Form)).ToList();
                import(bundle);
                bundle.Claim(root, form);
                foreach (var (term, own) in plain)
                    bundle.Claim(term, own);

                // A count limit, never time: descent and evaluation peel a junction a member at a time, so it grows with the form.
                var run = bundle.Run(CheckLimit([form, .. besides.Select(b => b.Form)]));
                for (var most = Interlocked.Read(ref _rows); bundle.Rows > most && Interlocked.CompareExchange(ref _rows, bundle.Rows, most) != most; most = Interlocked.Read(ref _rows))
                {
                }

                // No exact join (spec §5.1), read from S's rows: a conjunct its own written member was never offered to.
                var verdict = bundle.Read(root, form, claim);
                if (verdict is { Kind: RenderingVerdictKind.Unproven, Reason: null } && bundle.Failure is null
                    && each.Where((c, i) => members[i] is { } member && bundle.Scope.Check(bundle.Theory.Candidate.Of(c, RenderPosition.Pos, member)) == false).Any())
                    verdict = verdict with { Reason = "no exact join" };

                return (verdict, run, [.. each.Select((c, i) => members[i] is { } member ? bundle.Read(c, member, claim) : null)], bundle.Failure,
                    bundle.Failure is null && asking == set ? Claimed(bundle, conjuncts, form, members, stated ?? [], verdict.Refutation, rules) : null);
            }
        }

        /// <summary>
        /// What a bundle claimed and imported, read off its rows, the atoms stated beneath their strata, the value at each of a
        /// refutation's cells, and the declaration's rules, by which source A rules a document out.
        /// </summary>
        internal static RenderingMemo.Claimed Claimed(RenderingBundle bundle, IReadOnlyList<SqlPredicate> conjuncts, ServiceForm form, IReadOnlyList<ServiceForm?> members,
            IReadOnlyList<RenderingMemo.Beneath> stated, Refutation? refutation, IReadOnlyList<JsonFactRule>? rules)
        {
            var (scope, theory) = (bundle.Scope, bundle.Theory);
            IReadOnlyDictionary<object, T> Rows<T>(Function<JPath, T> table) => scope.Rows(table).ToDictionary(r => r.Keys[0], r => (T)r.Output!);
            var (values, chars) = (Rows(theory.Imported), Rows(theory.ImportedChars));
            var cells = refutation is null ? [] : Cells(bundle);
            return new(conjuncts, form, members, Rows(theory.Spelling).Where(s => values.ContainsKey(s.Key)).ToDictionary(s => s.Value, s => new RenderingMemo.Imported(values[s.Key], chars[s.Key])),
                stated, refutation?.Cells.Select(c => cells[c]).SelectMany(c => Witnessed(c.Path, c.Cell)).DistinctBy(w => w.Path).ToDictionary(w => w.Path, w => w.Witness), rules);
        }

        /// <summary>Checks another form, and its members, for what an entry claimed, over what it imported and stated.</summary>
        public RenderingMemo.Entry Recheck(RenderingMemo.Claimed claimed, ServiceForm form, IReadOnlyList<ServiceForm?> members) =>
            Check(claimed.Conjuncts, form, members, Verdict.Equal, bundle => Restate(bundle, claimed), claimed.Stated, claimed.Rules).Entry;

        /// <summary>Imports what a check imported into another bundle, and states what it stated, from a root of the same statements.</summary>
        internal static ImportReport Restate(RenderingBundle? bundle, RenderingMemo.Claimed claimed)
        {
            var root = new ImportSource(string.Join(ImportSource.Separator, claimed.Stated.Select(b => b.Source.Statement).Distinct().DefaultIfEmpty("recheck")), "recheck", 1);
            foreach (var (path, import) in claimed.Imports)
                bundle?.Import(root, CosmosEval.PathOf(path), import.Values, import.Chars);

            foreach (var beneath in claimed.Stated)
                bundle?.Assume(beneath.Source, beneath.Atom, beneath.Assumed);

            return new ImportReport(claimed.Imports.Count, 0, ValueSet<string>.Empty, string.Join(",", claimed.Imports.Select(i => RenderingImporter.Spell(CosmosEval.PathOf(i.Key), i.Value.Values, i.Value.Chars))
                .Concat(claimed.Stated.Select(b => b.Atom + " beneath " + RenderingImporter.Spell(CosmosEval.PathOf(b.Path), b.Assumed, ValueSet<string>.Empty)))), false);
        }

        /// <summary>
        /// The one node every statement of a check is imported from: their root, which assumes none of their conjuncts, and
        /// so none the check holds; <c>null</c> where two are rooted apart.
        /// </summary>
        internal static (Scope? Context, PredicateRules? Rules)? RootOf(IEnumerable<CosmosStatementScope> scopes)
        {
            var roots = scopes.Select(s => s.ContextFor(OracleLicence.Declaration)).ToList();
            return roots.All(r => ReferenceEquals(r.Context, roots[0].Context)) ? roots[0] : null;
        }

        void Plan(RenderingInputs.Statement input)
        {
            var recorder = new RenderingRecorder();
            var queries = new List<(string? Where, int From, int To)>();

            // The census and the count of registered expressions ride this pass (DESIGN.md, Differential testing): the
            // occurrence capture armed while the statement plans, and for a corpus statement its planner's registrations
            // counted.
            var heard = new OccurrenceRecorder();
            var counter = input.Input == "corpus" ? new RegisteredExpressionCounter() : null;
            var (source, index) = input.Input == "partitions" ? ("c", int.Parse(input.Name, System.Globalization.CultureInfo.InvariantCulture)) : ("a", -1);
            RelNode planned;
            using (recorder.Arm())
            {
                try
                {
                    using (heard.Arm())
                    using (counter is null ? null : org.apache.calcite.runtime.Hook.PLANNER.addThread(counter))
                        planned = input.Plan();
                }
                catch (Exception e)
                {
                    Failures.Enqueue((input.Input, input.Name, "plans: " + PlanDigests.Failure(e)));
                    Occurrences.Enqueue((OccurrenceCensus.Failed(source, input.Input, e), index));
                    return;
                }

                if (counter is not null)
                    Registered.Enqueue((input.Name, input.Sql, counter.Registered));

                recorder.Implementing = true;
                foreach (var cosmos in PlanDigests.Subtrees(planned, n => n is CosmosRel))
                {
                    if (PlannerHarness.TableOf(cosmos) is not CosmosTable table)
                        continue;

                    var from = recorder.Records.Count;
                    try
                    {
                        var implementor = new CosmosImplementor(cosmos.getCluster().getRexBuilder(), table.Container);
                        implementor.Visit(cosmos);
                        queries.Add((implementor.Query.Where, from, recorder.Records.Count));
                    }
                    catch (Exception e)
                    {
                        Failures.Enqueue((input.Input, input.Name, "implements: " + PlanDigests.Failure(e)));
                    }
                }
            }

            // A statement admits once, in planning: implementation finds admission's statement by its node and binding. The
            // unnest rule asks its element filter under a placeholder alias, so implementation admits that one afresh; its
            // element paths are opaque in the IR, so S owns none of it and the translator's answer is the one it gave.
            foreach (var admitted in recorder.Admissions.GroupBy(a => a.Statement))
            {
                Interlocked.Increment(ref _admissions);
                var owned = admitted.Key.Statement.Conjuncts.Any(RenderingFamily.Owns);
                if (admitted.Count() > 1 || owned && admitted.Any(a => a.Implementing))
                    Readmitted.Enqueue((input.Input, input.Name, $"{admitted.Count()} admissions, {admitted.Count(a => a.Implementing)} implementing: {admitted.Key.Statement.Digest}"));
                else if (admitted.Any(a => a.Implementing))
                    Interlocked.Increment(ref _unownedAtImplementation);
            }

            // Read after the statement, never during its planning: the importer opens nothing planning did not.
            var records = recorder.Records;
            foreach (var occurrence in OccurrenceCensus.Walk(source, input.Input, planned, heard.Heard, OccurrenceCensus.WeakenedOf(recorder)))
                Occurrences.Enqueue((occurrence, index));
            var statements = records.Select(r => r.Statement).Distinct().ToList();
            foreach (var record in records)
            {
                Captured.TryAdd(CosmosSqlFormReader.Inline(record.Text, record.Parameters), (record.Text, record.Parameters,
                    Parts(IrOf(record)).All(p => p is not (SqlPredicate.Opaque or SqlValue.Parameter)), PlacesOf([record])));
                Irs.TryAdd(IrOf(record).Digest, IrOf(record));
            }

            // A residual conjunct's weakening (site 3) is no text it was admitted as: since the switch (h15) S may admit a
            // conjunct in a round whose composite it then voids, and weaken it.
            foreach (var conjunct in records.Where(r => r.Site != 3).GroupBy(r => (r.Statement, r.Conjunct)).Where(g => g.Select(r => CosmosSqlFormReader.Inline(r.Text, r.Parameters)).Distinct().Count() > 1))
                Mismatches.Enqueue($"{input.Input} {input.Name}: conjunct {conjunct.Key.Conjunct} written as {string.Join(" and as ", conjunct.Select(r => r.Text).Distinct())}");

            var unit = 0;
            foreach (var (where, from, to) in queries)
            {
                var sent = records.Take(to).Skip(from).Where(r => r.Site == 2).ToList();
                Account(input, where, sent);
                if (sent.Count > 0)
                    CheckUnit(input, unit++, statements, sent, where!, [.. sent.SelectMany(r => r.Parameters).DistinctBy(p => p.Name)], sent.SelectMany(AnchoredSlots).ToHashSet(StringComparer.Ordinal));
            }

            // A statement never sent is claimed as Translate would write what its rounds admitted, each conjunct's names apart.
            foreach (var statement in statements.Where(s => records.Any(r => r.Statement == s && r.Site == 1) && records.All(r => r.Statement != s || r.Site != 2)))
            {
                var admitted = records.Where(r => r.Statement == statement && r.Site == 1).ToList();
                CheckUnit(input, unit++, statements, admitted,
                    Built(statement, i => admitted.FirstOrDefault(r => r.Conjunct == i) is { } r ? CosmosSqlFormReader.Rename(r.Text, "_" + i) : null),
                    [.. admitted.SelectMany(r => r.Parameters.Select(p => p with { Name = p.Name + "_" + r.Conjunct }))],
                    admitted.SelectMany(r => AnchoredSlots(r).Select(name => name + "_" + r.Conjunct)).ToHashSet(StringComparer.Ordinal));
            }

            // The split rule pushes S's weakening each time it is asked, and a residual conjunct renders one way from its statement's facts.
            foreach (var weakening in records.Where(r => r.Site == 3).DistinctBy(r => (r.Statement, r.Conjunct, CosmosSqlFormReader.Inline(r.Text, r.Parameters))))
                CheckWeakening(input, unit++, statements, weakening);

            // Generate mode's run reads what production's sites asked of S, after planning; and the statements none of whose
            // conjuncts rendered, which wrote none.
            var read = statements.Concat(recorder.Read.Except(statements)).ToList();
            if (Generated is { } generated)
                foreach (var statement in read)
                {
                    try
                    {
                        generated.Read(input, read.IndexOf(statement), statement);
                    }
                    catch (Exception e)
                    {
                        Failures.Enqueue((input.Input, input.Name, "generates: " + PlanDigests.Failure(e)));
                    }
                }

            GC.KeepAlive(records);
            GC.KeepAlive(read);
        }

        /// <summary>
        /// Checks a residual conjunct's weakening (spec §3.17): claimed as implied by the conjunct, and imported from the
        /// stratum it was rendered from, which assumes no conjunct but those the split rule pushes beside it, every one;
        /// or from the root, where the facts graph reads one of those otherwise than Calcite (<see cref="Saturation.FactsReadings.ReadExactly"/>).
        /// </summary>
        void CheckWeakening(RenderingInputs.Statement input, int unit, List<CosmosFilterStatement> statements, CaptureRecord record)
        {
            var (ir, read, statement) = (IrOf(record), ReadOf(record), record.Statement);
            var skip = Skip(record, read);
            var (entry, report, round) = ((RenderingMemo.Entry?)null, (ImportReport?)null, Enumerable.Range(0, statement.Conjuncts.Count).Max(statement.StratumOf) + 1);
            if (skip is null)
            {
                var node = statement.ScopeForCheck.AssumedIn(OracleLicence.RenderConjunct(record.Conjunct)).All(j => Saturation.FactsReadings.ReadExactly(statement.Statement.Conjuncts[j]))
                    ? statement.ScopeForCheck.ContextFor(OracleLicence.RenderConjunct(record.Conjunct)) : RootOf([statement.ScopeForCheck])!.Value;
                var source = new ImportSource(statement.Statement.Digest, "weakening", round);
                (entry, report) = Check([ir], read.Form, [read.Form], Verdict.Implies,
                    bundle => RenderingImporter.Import(bundle, source, node.Context, node.Rules, statement.DeclarationForCheck, ir.Paths), rules: statement.DeclarationForCheck.Rules);
            }

            Conjuncts.Enqueue(new Checked(input.Input, input.Name, unit, statements.IndexOf(statement), record.Conjunct, record.Site, ir.Digest, record.Text, skip, entry, 0, report,
                statement.DeclarationForCheck.IsConditional, round > 1, record.Text, record.Parameters));
        }

        /// <summary>
        /// Checks one text the service is asked, or would be, as one junction of every conjunct it holds: claimed as the
        /// reader reads the text, and imported from the statements' root. A conjunct skipped is written as an opaque term,
        /// which no form agrees with, so a junction that holds one is never proven: nothing the service reads beside a
        /// checked conjunct is left out of its check. A run-time slot reads as its parameter's place (3B), and a conjunct
        /// the reader rechecks, whose admission stands on its anchored copy, is that copy in the junction, its anchored
        /// comparisons read over the anchor place and its plain root claimed beside it with the text read over the
        /// parameter's own place.
        /// </summary>
        /// <param name="anchored">The value slots of the anchored comparisons the text holds, by the names it binds them under.</param>
        void CheckUnit(RenderingInputs.Statement input, int unit, List<CosmosFilterStatement> statements, List<CaptureRecord> held, string text,
            IReadOnlyList<CosmosParameter> parameters, IReadOnlySet<string> anchored)
        {
            var claimed = CosmosSqlFormReader.Read(text, parameters, places: PlacesOf(held), slots: true, anchors: anchored);
            if (claimed.Written != text)
            {
                Mismatches.Enqueue($"{input.Input} {input.Name}: {text} reads back as {claimed.Written}");
                return;
            }

            var reads = held.Select(r => ReadOf(r)).ToList();
            var skips = held.Select((r, i) => Skip(r, reads[i])).ToList();
            var (entry, report) = ((RenderingMemo.Entry?)null, (ImportReport?)null);
            if (skips.Any(s => s is null))
            {
                if (RootOf(held.Select(r => r.Statement.ScopeForCheck).Distinct()) is not { } root)
                {
                    Failures.Enqueue((input.Input, input.Name, "checks: two statements rooted apart"));
                    return;
                }

                var conjuncts = held.Select((r, i) => skips[i] is null ? RootOf(r) : new SqlPredicate.Opaque(-1 - i)).ToList();
                var beside = held.Where((r, i) => skips[i] is null && AnchoredSlots(r).Count > 0).Select(r => (IrOf(r), ReadOf(r, anchors: false).Form)).ToList();
                var source = new ImportSource(string.Join(ImportSource.Separator, held.Select(r => r.Statement.Statement.Digest).Distinct()), "declaration", 1);
                var beneath = Beneath(held, skips);
                ImportReport Import(RenderingBundle? bundle) => RenderingImporter.Import(bundle, source, root.Context, root.Rules, held[0].Statement.DeclarationForCheck,
                    conjuncts.SelectMany(c => c.Paths), beneath.Select(b => (b.Atom, b.Source, b.Node, b.Rules)));
                var stated = (Import(null).Stated ?? []).Select(s => beneath.First(b => b.Atom == s.Atom) is var b ? new RenderingMemo.Beneath(b.Conjunct, s.Atom, b.Source, s.Assumed, b.Assumes) : null!).ToList();
                (entry, report) = Check(conjuncts, claimed.Form, [.. reads.Select((r, i) => skips[i] is null ? r.Form : null)], Verdict.Equal, Import, stated, held[0].Statement.DeclarationForCheck.Rules,
                    beside, anchored.Count > 0 ? held[0].Statement.RenderingFor(null)?.Rendering.Set ?? AssertedSet : AssertedSet);
            }

            var (conditional, later) = (held[0].Statement.DeclarationForCheck.IsConditional, held.Any(r => r.Statement.StratumOf(r.Conjunct) > 1));
            for (var i = 0; i < held.Count; i++)
                Conjuncts.Enqueue(new Checked(input.Input, input.Name, unit, statements.IndexOf(held[i].Statement), held[i].Conjunct, held[i].Site, IrOf(held[i]).Digest,
                    held[i].Text, skips[i], skips[i] is null ? entry : null, i, report, conditional, later, text, parameters));
        }

        /// <summary>Holds each <c>WHERE</c> built to the conjunction of the texts its statements sent, as <c>Translate</c> writes one.</summary>
        void Account(RenderingInputs.Statement input, string? where, List<CaptureRecord> sent)
        {
            var rest = where ?? "";
            foreach (var group in sent.GroupBy(r => r.Statement))
            {
                var built = Built(group.Key, i => group.FirstOrDefault(r => r.Conjunct == i)?.Text);
                var at = rest.IndexOf(built, StringComparison.Ordinal);
                if (at < 0)
                    Mismatches.Enqueue($"{input.Input} {input.Name}: sent {built}, and the WHERE is {where}");
                else
                    rest = rest.Remove(at, built.Length);
            }

            if (rest.Replace("(", "").Replace(")", "").Replace(" AND ", "").Trim() is { Length: > 0 })
                Outside.Enqueue((input.Input, input.Name, rest));
        }

        static SqlPredicate IrOf(CaptureRecord record) => record.Statement.Statement.Conjuncts[record.Conjunct];

        /// <summary>
        /// Whether the rendering graph wrote a record: a residual conjunct's weakening, or a conjunct it owns, which since 3B's
        /// switch holds a parameter wherever the conjunct holds no opaque term and no <c>UUID</c> cast compared with one
        /// (<see cref="RenderingFamily.Owns(SqlPredicate)"/>).
        /// </summary>
        static bool Ours(CaptureRecord record) => record.Site == 3 || RenderingFamily.Owns(IrOf(record));

        /// <summary>
        /// The value slots of the anchored comparisons a record's text holds (3B): those the printer recorded with bands left
        /// out, read over the anchor place. One exact for every value leaves none out and is read over its parameter's own
        /// place, as it is sent, the keyset seek's equality among them.
        /// </summary>
        static IReadOnlySet<string> AnchoredSlots(CaptureRecord record) =>
            record.Comparisons.Where(c => c.Outside != JsonCharacterBand.None).Select(c => c.Parameter).ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// A record's text as the check reads it: each run-time slot as its parameter's place, and, where <paramref name="anchors"/>
        /// holds, each anchored comparison's value slot as its parameter's anchor place, as the admission's copy reads it (3B).
        /// </summary>
        static ReadForm ReadOf(CaptureRecord record, bool anchors = true) =>
            CosmosSqlFormReader.Read(record.Text, record.Parameters, places: PlacesOf([record]), slots: true, anchors: anchors ? AnchoredSlots(record) : null);

        /// <summary>
        /// The root a record is claimed against: the anchored copy its admission stands on, where the reader rechecks it (3B,
        /// <see cref="CosmosFilterRendering.Admitted"/>), and its own conjunct otherwise.
        /// </summary>
        static SqlPredicate RootOf(CaptureRecord record) =>
            AnchoredSlots(record).Count == 0 ? IrOf(record)
            : record.Statement.RenderingFor(null)?.Rendering.Admissions.GetValueOrDefault(record.Conjunct)?.Root
                ?? CosmosFilterRendering.AnchoredRootOf(IrOf(record), CosmosRendering.HoldsStrings) ?? IrOf(record);

        /// <summary>
        /// The computed places (h10) the records' conjuncts read, by each call the printer may write of them: what S's print
        /// of one, or of its weakening, is read back with (<see cref="CosmosSqlFormReader.PlacesOf"/>).
        /// </summary>
        internal static IReadOnlyDictionary<string, string> PlacesOf(IEnumerable<CaptureRecord> records) =>
            CosmosSqlFormReader.PlacesOf(records.SelectMany(r => IrOf(r).Computed));

        /// <summary>
        /// Each atom of a later round's conjunct, with the node the licence table rendered that conjunct from, where that
        /// stratum may be read beside its atoms: every conjunct it assumes is judged in this check and read by the facts
        /// graph as Calcite reads it (<see cref="Saturation.FactsReadings.ReadExactly"/>). A cell the stratum admits nothing of is then held only by
        /// documents a conjunct of the same junction drops in Calcite, and so, agreeing, at the service. An atom two
        /// conjuncts share is read beneath neither, since one of them may be what the other's stratum assumes.
        /// </summary>
        static List<(int Conjunct, SqlPredicate Atom, ImportSource Source, Scope? Node, PredicateRules? Rules, int[] Assumes)> Beneath(List<CaptureRecord> held, List<string?> skips)
        {
            var judged = Enumerable.Range(0, held.Count).Where(i => skips[i] is null).ToList();
            var shared = CosmosFilterRendering.SharedAtoms(judged.Select(i => IrOf(held[i])));
            var beneath = new List<(int, SqlPredicate, ImportSource, Scope?, PredicateRules?, int[])>();
            foreach (var i in judged)
            {
                var (statement, conjunct) = (held[i].Statement, held[i].Conjunct);
                var assumes = statement.ScopeForCheck.AssumedIn(OracleLicence.RenderConjunct(conjunct))
                    .Select(j => judged.FirstOrDefault(k => held[k].Statement == statement && held[k].Conjunct == j, -1)).ToArray();
                if (statement.StratumOf(conjunct) <= 1 || assumes.Any(k => k < 0 || Saturation.FactsReadings.ReadExactly(IrOf(held[k])) == false))
                    continue;

                var node = statement.ScopeForCheck.ContextFor(OracleLicence.RenderConjunct(conjunct));
                var source = new ImportSource(statement.Statement.Digest, "render conjunct " + conjunct, statement.StratumOf(conjunct));
                beneath.AddRange(CosmosFilterRendering.AtomsOf(IrOf(held[i])).Distinct().Where(a => shared.Contains(a) == false).Select(a => (i, a, source, node.Context, node.Rules, assumes)));
            }

            return beneath;
        }

        /// <summary>Each cell a bundle's outcomes cut, by its spelling, with its path: what a refutation's cells name.</summary>
        internal static Dictionary<string, (string Path, PathCell Cell)> Cells(RenderingBundle bundle) => bundle.Scope.Rows(bundle.Theory.Outcomes).Select(r => (CellOutcomes)r.Output!)
            .SelectMany(o => o.Cells.Select(at => (Spelled: o.Path + "=" + at.Cell.Text, o.Path, at.Cell))).DistinctBy(c => c.Spelled).ToDictionary(c => c.Spelled, c => (c.Path, c.Cell));

        /// <summary>
        /// The value a cell sets its path to, a pair's (h11) each side's: where its two strings are to lie in an order their
        /// own witnesses miss, the left is set from the right's, nudged by a unit, where the left's cell holds that.
        /// </summary>
        internal static IEnumerable<(string Path, string? Witness)> Witnessed(string path, PathCell cell)
        {
            if (cell is not PathCell.Pair pair || PlaceSpellings.Sides(path) is not var (left, right))
                return [(path, cell.Witness())];

            var (l, r) = (pair.Left.Witness(), pair.Right.Witness());
            if (pair.Order is int order && l is not null && r is not null && JsonValues.IsString(l) && JsonValues.IsString(r)
                && Math.Sign(string.CompareOrdinal(JsonValues.StringOf(l), JsonValues.StringOf(r))) != order)
            {
                var other = JsonValues.StringOf(r);
                string[] nudged = order switch { 0 => [other], < 0 => [.. other.Length > 0 ? [other[..^1]] : Array.Empty<string>(), ""], _ => [other + "\u0000", other + "a"] };
                l = nudged.Select(JsonValues.Of).FirstOrDefault(pair.Left.Contains) ?? l;
            }

            // Two numbers parted by value and by double (3B): where the witnesses miss the cell's two orders, two values found
            // about them and about 2^53 that each side holds and that lie as the cell says.
            if (pair is { Order: int o, Doubled: int d } && l is not null && r is not null && JsonValues.TryNumberOf(l, out var x) && JsonValues.TryNumberOf(r, out var y)
                && Lies(x, y, o, d) == false)
            {
                decimal[] steps = [0m, 1m, -1m, 2m, -2m, 0.5m, -0.5m, 0.00000000000000001m, -0.00000000000000001m];
                var about = new[] { x, y, 9007199254740992m, -9007199254740992m }.SelectMany(v => steps.Select(s => v + s)).Distinct().ToList();
                if (about.SelectMany(a => about.Select(b => ((decimal A, decimal B)?)(a, b)))
                    .FirstOrDefault(p => pair.Left.Contains(JsonValues.Of(p!.Value.A)) && pair.Right.Contains(JsonValues.Of(p.Value.B)) && Lies(p.Value.A, p.Value.B, o, d)) is { } found)
                    (l, r) = (JsonValues.Of(found.A), JsonValues.Of(found.B));
            }

            return left == right ? [(left, l)] : [(left, l), (right, r)];

            static bool Lies(decimal a, decimal b, int order, int doubled) => a.CompareTo(b) == order && Math.Sign(DoubleBound.Of(a).CompareTo(DoubleBound.Of(b))) == doubled;
        }

        /// <summary>
        /// Why a record is not judged, or <c>null</c> where it is: a text the translator wrote holding a parameter, in a
        /// conjunct it keeps since 3B's switch (one holding an opaque term or a <c>UUID</c> cast compared with a parameter);
        /// one whose conjunct holds an opaque term; or one the reader does not read back. A record the rendering graph wrote
        /// is judged with its slots read as its parameters' places (line 12, restated at the switch).
        /// </summary>
        internal static string? Skip(CaptureRecord record, ReadForm read) =>
            Ours(record) == false && (Parts(IrOf(record)).Any(p => p is SqlValue.Parameter) || record.Parameters.Any(p => p.Value is CosmosDynamicValue)) ? "parameter"
            : Parts(IrOf(record)).Any(p => p is SqlPredicate.Opaque) ? "outside the IR"
            : read.Written != record.Text || Opaque(read.Form) ? "unreadable"
            : null;

        internal static bool Opaque(ServiceForm form) => form.Kind == ServiceFormKind.Opaque || form.Members.Any(Opaque);

        internal static int Leaves(ServiceForm form) => form.Members.Count == 0 ? 1 : form.Members.Sum(Leaves);

        /// <summary>
        /// A check's count limit over the forms it claims: 64 iterations and 8 a leaf, since descent and evaluation peel a
        /// junction a member at a time, and the nested gathering of computed places every run's budget holds
        /// (<see cref="RenderingBundle.PlaceIterations"/>), which the facts graph reads beside S since the switch (h15).
        /// </summary>
        internal static int CheckLimit(IEnumerable<ServiceForm> forms) => 64 + RenderingBundle.PlaceIterations + 8 * forms.Sum(Leaves);

        /// <summary>Every predicate and value in the IR, depth first.</summary>
        static IEnumerable<object> Parts(SqlPredicate predicate) => predicate.Subterms.SelectMany(term => term switch
        {
            SqlPredicate.Compare c => Values(c.Left).Concat(Values(c.Right)),
            SqlPredicate.In i => Values(i.Value),
            SqlPredicate.IsNull n => Values(n.Value),
            SqlPredicate.IsDefined d => Values(d.Value),
            _ => [term],
        });

        static IEnumerable<object> Values(SqlValue value) => value switch
        {
            SqlValue.Cast c => Values(c.Value).Prepend(value),
            SqlValue.Call c => c.Operands.SelectMany(Values).Prepend(value),
            _ => [value],
        };

        /// <summary>
        /// The conjunction of a statement's texts as <c>Translate</c> writes it, those with none left out: every <c>AND</c>
        /// of the condition a parenthesised junction of what it holds, and one of a single member that member.
        /// </summary>
        static string Built(CosmosFilterStatement statement, Func<int, string?> text)
        {
            var next = 0;
            string? Walk(RexNode node)
            {
                if (node is not RexCall call || call.getKind() != SqlKind.AND)
                    return text(next++);

                var parts = Enumerable.Range(0, call.getOperands().size()).Select(i => Walk((RexNode)call.getOperands().get(i))).OfType<string>().ToList();
                return parts.Count switch { 0 => null, 1 => parts[0], _ => "(" + string.Join(" AND ", parts) + ")" };
            }

            return Walk(statement.Condition) ?? "";
        }

        /// <summary>
        /// One conjunct a check holds: its input, the check's number within it, its filter statement's number and its own
        /// index, the site its text was read from (2 where it was sent, 3 its weakening), its IR and text, why it was skipped,
        /// the check and its position in it, the check's import, whether the declaration has conditional rules the facts graph
        /// reads, and whether the check holds a conjunct a later round admitted, and the text the check claimed, with the
        /// values its parameters were bound to.
        /// </summary>
        public sealed record Checked(string Input, string Name, int Unit, int Statement, int Conjunct, int Site, string Ir, string Text, string? Skip,
            RenderingMemo.Entry? Entry, int Position, ImportReport? Import, bool Conditional, bool LaterRound,
            string? Claimed = null, IReadOnlyList<CosmosParameter>? Bound = null);

    }

}
