using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    using NodeReadings = ConditionalWeakTable<Scope, ConcurrentDictionary<(PredicateRules Rules, JsonDocumentPath Path, bool Chars), (PathValues? Values, ValueSet<string>? Chars, string Spelled)>>;

    /// <summary>
    /// S as production asks it: one generate bundle a question, of one statement round's roots, imported from the node the
    /// round renders from with later rounds' atoms stated beneath their strata, or one check bundle of a form claimed of a
    /// root (3B, a lookup's restriction); remembered by its content across statements, plans and generations, and declined,
    /// never thrown, where S cannot answer. Every filter a plan pushes asks it.
    /// </summary>
    /// <remarks>
    /// It decides whether an answer may be read and kept, never what it is: <c>DESIGN.md</c>, <i>The production oracle</i>.
    /// Production's are each schema's (<c>CosmosReasoning.Rendering</c>), and what one learns — its graph's generations,
    /// the answers and the readings — is that schema's alone.
    /// </remarks>
    internal sealed class RenderingOracle
    {

        /// <summary>
        /// Why a question declined: no generation answered within the wait, or a definition threw; the engine failed the
        /// bundle, or ran out of ids or epochs; a rule merged two terms or the run agreed and refuted one claim; or, of an
        /// image (<see cref="ImageOf"/>), the run stopped before the place was read.
        /// </summary>
        public const string Unavailable = "unavailable", Engine = "engine", Conflict = "conflict", Incomplete = "incomplete";

        /// <summary>How long a question waits for a generation where none answers: the first's build, or a spent one's successor.</summary>
        public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);

        readonly RenderingGraph _graph;
        readonly TimeSpan _wait;
        readonly int _remembered;
        readonly Func<int, int> _limit;
        readonly Func<RenderingQuestionKey, RenderingQuestionKey> _keyOf;
        long _hits, _bundles, _declines, _bridges;

        /// <param name="graph">The S it asks.</param>
        /// <param name="remembered">How many bundles' answers it remembers.</param>
        /// <param name="wait">How long a question waits for a generation where none answers.</param>
        /// <param name="limit">A run's iterations for its width; a test's stops a run short.</param>
        /// <param name="keyOf">How a key is filed; a plant's leaves out a value the import reads (G9), none in production.</param>
        public RenderingOracle(RenderingGraph graph, int remembered = 4096, TimeSpan? wait = null, Func<int, int>? limit = null, Func<RenderingQuestionKey, RenderingQuestionKey>? keyOf = null)
        {
            _graph = graph;
            _remembered = remembered;
            Memo = new RenderingAnswerMemo(remembered);
            _wait = wait ?? DefaultWait;
            _limit = limit ?? RenderingBundle.GenerateLimit;
            _keyOf = keyOf ?? (key => key);
        }

        /// <summary>The S it asks.</summary>
        internal RenderingGraph Graph => _graph;

        /// <summary>Whether S may answer: no definition has thrown.</summary>
        public bool Available => _graph.Available;

        /// <summary>The first generation's build: defined, its rows hashed and one question asked.</summary>
        public Task Ready => _graph.Ready;

        /// <summary>The current generation's use of its graph; none before the first is built.</summary>
        public GraphUsage? Usage => _graph.Usage;

        /// <summary>The current generation's rows hashed, what every key names its theory by; none before the first is built.</summary>
        public string? Digest => _graph.Digest;

        /// <summary>The answers remembered.</summary>
        public RenderingAnswerMemo Memo { get; }

        /// <summary>
        /// What each frozen node was read to hold of a path, spelled for a key (spec §6.1's lever): keyed weakly by the
        /// node, so a node collected takes its own along, and kept no longer than the oracle.
        /// </summary>
        internal NodeReadings Readings { get; } = new();

        /// <summary>
        /// What each statement's terms were answered, by set, the theory it answered under and the question: Volcano reads one
        /// condition as many nodes, each a statement of the same terms whose rounds ask the same questions of the same frozen
        /// nodes, so a question asked before is handed its answer without its key built. A node names its import within its
        /// terms, so the question's conjuncts and junctions by digest, their strata's nodes and the opaque readings are all the
        /// key's import reads. Keyed weakly by the terms, which F's memory bounds, and kept no longer than the oracle.
        /// </summary>
        internal ConditionalWeakTable<StatementTerms, ConcurrentDictionary<(RenderingSet Set, string Theory, string Question), RenderingBundleAnswer>> Answered { get; } = new();

        /// <summary>Questions the memo answered, bundles opened, and questions declined, since the oracle was made.</summary>
        public (long Hits, long Bundles, long Declines) Counts => (Interlocked.Read(ref _hits), Interlocked.Read(ref _bundles), Interlocked.Read(ref _declines));

        /// <summary>Of <see cref="Counts"/>' bundles, those the translator's bridge opened (<see cref="ImageOf"/>, <see cref="FoldOf"/>).</summary>
        public long Bridges => Interlocked.Read(ref _bridges);

        /// <summary>Starts the first generation's build on its dedicated thread, once, and returns at once.</summary>
        /// <remarks>Every table's <c>toRel</c> calls it: a schema's first plan starts its build.</remarks>
        public void Warm() => _graph.Warm();

        /// <summary>
        /// Generate mode's answer of each root, or check mode's of a form claimed of one, from one bundle: imported from
        /// <paramref name="root"/>, each atom <paramref name="beneath"/> names stated beneath its stratum, run, and read; the
        /// remembered answer where one is filed under the question's key, whether a generation answers or not. A decline is
        /// returned and counted, never remembered, and nothing throws: a node its owner let go, and so disposed, declines too,
        /// so the caller keeps the node's owner reachable (<see cref="CosmosStatementScope.ContextFor"/>).
        /// </summary>
        /// <param name="set">The set the statement is planned under.</param>
        /// <param name="roots">The pending conjuncts and the round's junctions.</param>
        /// <param name="opaques">The value each opaque predicate of the roots was read as (<see cref="PredicateStatement.Opaques"/>).</param>
        /// <param name="source">The statement, licence and round the import is the root of.</param>
        /// <param name="root">The node the round renders from, frozen.</param>
        /// <param name="rules">The rules the node ran; <c>null</c> where the statement knows nothing.</param>
        /// <param name="beneath">Each atom read where its conjunct was rendered: that stratum's source, node and rules.</param>
        /// <param name="opened">
        /// Told of the bundle a miss opened, once its roots are read and before it goes, with each root's term, the import, the
        /// run, and the time from opening it to its roots' answers: what a test's probe judges and the cost instrument counts,
        /// read off the one bundle that answered.
        /// </param>
        /// <param name="claim">
        /// A form claimed of one of the roots, which the bundle asks in check mode in place of generate mode (3B, a lookup's
        /// restriction): the gate judges the form alone, and the answer says the strongest verdict it holds at
        /// (<see cref="RenderingBundleAnswer.Claimed"/>). None for generate mode.
        /// </param>
        public RenderingBundleAnswer Ask(RenderingSet set, IReadOnlyList<SqlPredicate> roots, IReadOnlyDictionary<long, SqlValue>? opaques, ImportSource source,
            Scope? root, PredicateRules? rules, IReadOnlyList<(SqlPredicate Atom, ImportSource Source, Scope? Node, PredicateRules? Rules)>? beneath = null,
            Action<RenderingBundle, IReadOnlyList<Pred>, ImportReport, RenderingRun, TimeSpan>? opened = null, (SqlPredicate Root, ServiceForm Form)? claim = null)
        {
            if (claim is var (claimed, _) && roots.All(r => r.Digest != claimed.Digest))
                throw new ArgumentException("A form is claimed of a root the question does not ask.", nameof(claim));

            var started = Stopwatch.GetTimestamp();
            var paths = roots.SelectMany(r => r.Places).ToList();
            RenderingBundleAnswer? answer = null;
            var hit = false;
            ImportReport? import = null;
            try
            {
                // The import is spelled from the node alone: the declaration's mentions only count its defaults.
                import = RenderingImporter.Import(null, source, root, rules, null, paths, beneath, Readings, roots.SelectMany(r => r.Computed));
            }
            catch (Exception e) when (JsonFactTheory.IsEngineFailure(e))
            {
                answer = Declined(roots, Engine, e.GetType().Name + ": " + e.Message);
            }

            // A remembered answer needs no generation: every generation defined alike hashes alike, so a hit is served while
            // none answers, the first built or a successor building.
            if (import is not null && _graph.Digest is { } digest)
                answer = Memo.GetOrAdd(_keyOf(RenderingQuestionKey.Of(roots, opaques, import, set, digest, claim)), null, out hit);

            if (import is not null && answer is null)
            {
                if (_graph.TryCurrent(_wait, out var theory) == false)
                    answer = Declined(roots, Unavailable, _graph.Failure?.Message ?? "no generation within " + _wait);
                else
                {
                    var key = _keyOf(RenderingQuestionKey.Of(roots, opaques, import, set, RenderingAnswerMemo.DigestOf(theory), claim));
                    answer = Memo.GetOrAdd(key, () => Generated(key, theory, set, roots, opaques, source, root, rules, paths, beneath, opened, claim), out hit)!;
                }
            }

            // A waiter handed an answer another asker's bundle declined counts the decline alone.
            hit &= answer!.Declined is null;
            if (hit)
                Interlocked.Increment(ref _hits);
            else if (answer.Cost.Bundles > 0)
                Interlocked.Increment(ref _bundles);

            if (answer.Declined is not null)
                Interlocked.Increment(ref _declines);

            return answer with { Cost = (hit ? RenderingCost.None with { Hits = 1 } : answer.Cost) with { Elapsed = Stopwatch.GetElapsedTime(started) } };
        }

        /// <summary>
        /// One bundle's answers: declined on an engine failure, from opening the bundle to reading it, and a conflict, and
        /// running out of ids or epochs retires the generation.
        /// </summary>
        RenderingBundleAnswer Generated(RenderingQuestionKey key, RenderingTheory theory, RenderingSet set, IReadOnlyList<SqlPredicate> roots, IReadOnlyDictionary<long, SqlValue>? opaques,
            ImportSource source, Scope? root, PredicateRules? rules, List<JsonDocumentPath> paths, IReadOnlyList<(SqlPredicate, ImportSource, Scope?, PredicateRules?)>? beneath,
            Action<RenderingBundle, IReadOnlyList<Pred>, ImportReport, RenderingRun, TimeSpan>? opened, (SqlPredicate Root, ServiceForm Form)? claim)
        {
            var started = Stopwatch.GetTimestamp();
            RenderingBundleAnswer Failed(Exception e)
            {
                if (e is OverflowException)
                    theory.RanOut = true;

                return Declined(roots, Engine, e.GetType().Name + ": " + e.Message) with { Key = key, Cost = new(0, 1, 1, 0, TimeSpan.Zero) };
            }

            try
            {
                using var bundle = theory.Open(set);
                var asked = roots.DistinctBy(r => r.Digest).ToList();
                var terms = asked.Select(r => bundle.Write(r, opaques)).ToList();
                var import = RenderingImporter.Import(bundle, source, root, rules, null, paths, beneath, Readings, roots.SelectMany(r => r.Computed));
                if (claim is var (claimed, form))
                    return Checked(key, bundle, asked, terms, asked.FindIndex(r => r.Digest == claimed.Digest), form, import, opened, started, Failed);

                foreach (var term in terms)
                    bundle.Generate(term);

                var run = bundle.RunGenerateWithin(_limit(RenderingBundle.WidthOf(asked)));
                var answers = asked.Select((r, i) => (r.Digest, Answer: bundle.ReadBest(terms[i]))).ToDictionary(a => a.Digest, a => a.Answer);
                if (bundle.Failure is { } failure)
                    return Failed(failure);

                opened?.Invoke(bundle, terms, import, run, Stopwatch.GetElapsedTime(started));

                var declined = answers.Values.Any(a => a.Kind == RenderingVerdictKind.Conflict) ? Conflict : null;
                var spellings = asked.SelectMany(r => r.Computed).Distinct().Select(c => (Call: c, Spelling: bundle.SpellingOf(c)))
                    .Where(s => s.Spelling is not null).ToDictionary(s => s.Call, s => s.Spelling!.Value);
                var anchors = asked.SelectMany(r => r.Subterms).OfType<SqlPredicate.Compare>().SelectMany(c => new[] { c.Left, c.Right }).OfType<SqlValue.Anchored>()
                    .Select(a => a.Plain).Distinct().Select(p => (p.Ordinal, Chars: bundle.AnchorCharsOf(p))).Where(a => a.Chars is not null)
                    .ToDictionary(a => a.Ordinal, a => a.Chars!);
                return new(answers, declined, key, new(0, 1, declined is null ? 0 : 1, bundle.Iterations, TimeSpan.Zero), spellings, anchors);
            }
            catch (Exception e) when (JsonFactTheory.IsEngineFailure(e))
            {
                return Failed(e);
            }
        }

        /// <summary>
        /// Check mode's answer of one bundle (3B, a lookup's restriction): a form claimed of a root at <c>Pos</c>, run as the
        /// check runs, and read at both verdicts; the root's answer the claim's at <c>Equal</c>, with no best, and the
        /// strongest verdict the form holds at beside it, a proof holding of nothing, Calcite raising on every cell, read as
        /// none, as the lift reads one (<see cref="RenderingBundleAnswer.Claimed"/>).
        /// </summary>
        static RenderingBundleAnswer Checked(RenderingQuestionKey key, RenderingBundle bundle, List<SqlPredicate> asked, List<Pred> terms, int index, ServiceForm form,
            ImportReport import, Action<RenderingBundle, IReadOnlyList<Pred>, ImportReport, RenderingRun, TimeSpan>? opened, long started, Func<Exception, RenderingBundleAnswer> failed)
        {
            var claimed = terms[index];
            bundle.Claim(claimed, form);
            var run = bundle.Run();
            var (equal, implies) = (bundle.Read(claimed, form, Verdict.Equal), bundle.Read(claimed, form, Verdict.Implies));
            if (bundle.Failure is { } failure)
                return failed(failure);

            opened?.Invoke(bundle, terms, import, run, Stopwatch.GetElapsedTime(started));

            var answers = asked.Select((r, i) => (r.Digest, Answer: i == index
                ? new RenderingAnswer(equal.Kind, null, null, equal.Proof, equal.Reason)
                : new RenderingAnswer(RenderingVerdictKind.Unproven, null, null, null, "no form claimed"))).ToDictionary(a => a.Digest, a => a.Answer);
            var declined = equal.Kind == RenderingVerdictKind.Conflict || implies.Kind == RenderingVerdictKind.Conflict ? Conflict : null;
            Verdict? held = equal is { Kind: RenderingVerdictKind.Proven, Vacuous: false } ? Verdict.Equal
                : implies is { Kind: RenderingVerdictKind.Proven, Vacuous: false } ? Verdict.Implies : null;
            return new(answers, declined, key, new(0, 1, declined is null ? 0 : 1, bundle.Iterations, TimeSpan.Zero), Claimed: held);
        }

        /// <summary>
        /// S's image of a call (G6): the call written as <c>IS_DEFINED</c> over it, each path it reads and each call within it
        /// imported as the asker's facts hold them, run, and its place's import read. What the translator's column bridge asks
        /// of each call it writes, until S writes the column (h37); <c>null</c> where S gives the call no image, with why. The
        /// spelling S chose of the call where its function's rows give it more than one (<c>callspelling</c>, G6) is read off
        /// the same run. Asked, counted and remembered as every bridge question is (<see cref="Bridged"/>).
        /// </summary>
        /// <param name="set">The set the statement is planned under.</param>
        /// <param name="call">The call as the loader that reads places reads it, typed and spelled where it is a place.</param>
        /// <param name="read">What the asker's facts hold of a path: its values, and the classes its characters may be in.</param>
        /// <param name="chars">The classes the asker's facts hold a call's characters may be in.</param>
        public RenderingBridgeAnswer ImageOf(RenderingSet set, SqlValue.Call call, Func<JsonDocumentPath, (PathValues Values, ValueSet<string> Chars)> read,
            Func<SqlValue.Call, ValueSet<string>> chars) =>
            Bridged(set, new SqlPredicate.IsDefined(call), read, chars, (bundle, _, cost) => bundle.ImageOf(call) is { } image ? new(image, null, bundle.SpellingOf(call), null, cost) : null,
                "S gives it no image over what the facts hold of its operands");

        /// <summary>
        /// The case-insensitive affix S says a <c>LIKE</c> over a fold answers as (<c>foldedas</c>, G6): the <c>LIKE</c> written,
        /// each path and call in it imported as the asker's facts hold them, run, and read. What the translator writes such a
        /// <c>LIKE</c> as in a conjunct S does not own (one holding an opaque term, or a <c>UUID</c> cast compared with a
        /// parameter until h26) and in a column (until h37); <c>null</c> where S says none, with why. Asked, counted and
        /// remembered as every bridge question is (<see cref="Bridged"/>).
        /// </summary>
        /// <param name="set">The set the statement is planned under.</param>
        /// <param name="like">The <c>LIKE</c> as the loader that reads places reads it.</param>
        /// <param name="read">What the asker's facts hold of a path: its values, and the classes its characters may be in.</param>
        /// <param name="chars">The classes the asker's facts hold a call's characters may be in.</param>
        public RenderingBridgeAnswer FoldOf(RenderingSet set, SqlPredicate.Affix like, Func<JsonDocumentPath, (PathValues Values, ValueSet<string> Chars)> read,
            Func<SqlValue.Call, ValueSet<string>> chars) =>
            Bridged(set, like, read, chars, (bundle, term, cost) => bundle.FoldOf(term) is { } fold ? new(null, null, null, null, cost, fold) : null,
                "S says no case-insensitive affix answers it alike");

        /// <summary>
        /// One question of the translator's bridge (G6): the atom written in a bundle opened under the set, each path it reads
        /// and each call within it imported as the asker's facts hold them, run as the bridge runs
        /// (<see cref="RenderingBundle.RunBridge"/>), and S's answer read. Remembered under the theory, the set, the atom and
        /// the import, as a bundle's answer is, a decline never.
        /// </summary>
        /// <remarks>
        /// Counted as a bundle's question is (<see cref="Counts"/>): a remembered answer a hit, a run a bundle, and a question
        /// that found no generation within the wait, failed in the engine or whose run stopped short a decline, with its reason;
        /// its runs are <see cref="Bridges"/> too.
        /// </remarks>
        /// <param name="answerOf">S's answer read off the run, <c>null</c> where it gives none.</param>
        /// <param name="none">Why S gives none, where its run completed.</param>
        RenderingBridgeAnswer Bridged(RenderingSet set, SqlPredicate atom, Func<JsonDocumentPath, (PathValues Values, ValueSet<string> Chars)> read,
            Func<SqlValue.Call, ValueSet<string>> chars, Func<RenderingBundle, Pred, RenderingCost, RenderingBridgeAnswer?> answerOf, string none)
        {
            var started = Stopwatch.GetTimestamp();
            var paths = atom.Places.Select(p => (Path: p, Read: read(p))).ToList();
            var calls = atom.Computed.Select(c => (Call: c, Chars: chars(c))).ToList();
            RenderingBridgeAnswer Counted(RenderingBridgeAnswer answer)
            {
                if (answer.Cost.Hits > 0)
                    Interlocked.Increment(ref _hits);
                else if (answer.Cost.Bundles > 0)
                {
                    Interlocked.Increment(ref _bundles);
                    Interlocked.Increment(ref _bridges);
                }

                if (answer.Declined is not null)
                    Interlocked.Increment(ref _declines);

                return answer with { Cost = answer.Cost with { Elapsed = Stopwatch.GetElapsedTime(started) } };
            }

            if (_graph.TryCurrent(_wait, out var theory) == false)
                return Counted(new(null, "S is unavailable: " + (_graph.Failure?.Message ?? "no generation within " + _wait), null, Unavailable, RenderingCost.None with { Declines = 1 }));

            var key = string.Join("|", (IEnumerable<string>)[set.ToString(), RenderingAnswerMemo.DigestOf(theory), atom.Digest,
                .. paths.Select(p => RenderingImporter.Spell(p.Path, p.Read.Values, p.Read.Chars)),
                .. calls.Select(c => (c.Call.Type ?? "-") + ":" + (c.Call.Spelled ?? "-") + ":" + string.Join(",", c.Chars.AsEnumerable()))]);
            if (_bridged.TryGetValue(key, out var known))
                return Counted(known with { Cost = RenderingCost.None with { Hits = 1 } });

            RenderingBridgeAnswer answer;
            try
            {
                using var bundle = theory.Open(set);
                var term = bundle.Write(atom);
                var source = new ImportSource(atom.Digest, "column", 0);
                foreach (var (path, (values, classes)) in paths)
                    bundle.Import(source, path, values, classes);
                foreach (var (computed, classes) in calls)
                    bundle.ImportComputed(computed, classes);

                var run = bundle.RunBridge();
                var cost = new RenderingCost(0, 1, 0, bundle.Iterations, TimeSpan.Zero);
                answer = answerOf(bundle, term, cost)
                    ?? (bundle.Failure is { } failure ? Failed(failure, cost)
                    : run.StopReason != RunStopReason.Completed ? new(null, "S's run stopped: " + run.StopReason, null, Incomplete, cost with { Declines = 1 })
                    : new(null, none, null, null, cost));
            }
            catch (Exception e) when (JsonFactTheory.IsEngineFailure(e))
            {
                answer = Failed(e, new RenderingCost(0, 1, 0, 0, TimeSpan.Zero));
            }

            RenderingBridgeAnswer Failed(Exception e, RenderingCost cost)
            {
                if (e is OverflowException)
                    theory.RanOut = true;

                return new(null, "S declined: " + e.GetType().Name + ": " + e.Message, null, Engine, cost with { Declines = 1 });
            }

            // A decline is the run's, never the question's: only an answer S read is remembered, and the memo starts over when full.
            if (answer.Declined is null)
            {
                if (_bridged.Count >= _remembered)
                    _bridged.Clear();

                _bridged.TryAdd(key, answer);
            }

            return Counted(answer);
        }

        readonly ConcurrentDictionary<string, RenderingBridgeAnswer> _bridged = new(StringComparer.Ordinal);

        static RenderingBundleAnswer Declined(IReadOnlyList<SqlPredicate> roots, string reason, string why) => new(roots.DistinctBy(r => r.Digest)
            .ToDictionary(r => r.Digest, _ => new RenderingAnswer(RenderingVerdictKind.Unproven, null, null, null, "declined: " + reason + ": " + why)), reason, null, RenderingCost.None with { Declines = 1 });

        /// <summary>
        /// What one bundle answered of each root, by its digest; why it declined, where it did, in which case no answer is
        /// read as S's; the key it is filed under, none where S was unavailable; what the question cost, a remembered
        /// answer's its lookup alone; the spelling S chose of each computed place's call its roots read
        /// (<c>callspelling</c>, G6), which the printer writes, none for a call every spelling of whose function is one; and
        /// the classes each anchored parameter's anchor place holds, by its ordinal (3B), which the printer records the bands
        /// an anchored comparison leaves out from, none where S wrote no anchor place; and of a form claimed in check mode
        /// (3B, a lookup's restriction), the strongest verdict it holds at, <see cref="Verdict.Equal"/> or
        /// <see cref="Verdict.Implies"/>, none where it holds at neither, the bundle declined or the question was generate
        /// mode's.
        /// </summary>
        internal sealed record RenderingBundleAnswer(IReadOnlyDictionary<string, RenderingAnswer> Roots, string? Declined, RenderingQuestionKey? Key, RenderingCost Cost,
            IReadOnlyDictionary<SqlValue.Call, long>? Spellings = null, IReadOnlyDictionary<long, ValueSet<string>>? Anchors = null, Verdict? Claimed = null)
        {

            /// <summary>The answer of one root.</summary>
            public RenderingAnswer Of(SqlPredicate root) => Roots[root.Digest];

        }

    }

}
