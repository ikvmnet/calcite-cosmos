using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// S's side of one filter statement's admission under one set (spec §4.4, §5.2): asked once a round in one bundle,
    /// imported from the statement's root, every pending conjunct a root beside the round's junctions <c>Through(k)</c> and
    /// <c>Before(k)</c>, each later round's atoms stated beneath <see cref="CosmosStatementScope.StratumFor"/>; what it
    /// admitted, the composite, and each residual's weakening, read from a bundle a round opened or one closing bundle.
    /// The scope takes the admissions of the statement's own set; a set a test's probe asks beside it follows its rounds.
    /// </summary>
    /// <remarks>
    /// Legality only: which conjuncts S is asked, beneath which stratum, which bundle answers, and whether the printer
    /// writes what it answered; every answer is S's (<c>DESIGN.md</c>, <i>The production path</i>). Made and asked under
    /// its statement's lock.
    /// </remarks>
    internal sealed class CosmosFilterRendering
    {

        /// <summary>
        /// The sites that ask: admission's rounds (A), a weakening's closing bundle the split rule opens (W), and a form claimed
        /// of a conjunct in check mode (C), a lookup's restriction (3B).
        /// </summary>
        public const string Admission = "A", Weakening = "W", Claim = "C";

        readonly CosmosFilterStatement _statement;
        readonly ICosmosRenderingProbe? _probe;
        readonly bool[] _owned;
        readonly SqlPredicate?[] _anchored;
        readonly string? _countAs;
        StatementTerms? _terms;
        string? _opaques;
        readonly Dictionary<int, Admitted> _admitted = [];
        readonly List<Round> _rounds = [];
        bool _again;
        (RenderingOracle.RenderingBundleAnswer? Bundle, Question? Closing)? _composite;
        Resolution? _resolved;

        /// <param name="statement">The statement admitted.</param>
        /// <param name="set">The set it is proven under here.</param>
        /// <param name="probe">A test's probe of the admission (<see cref="CosmosReasoning.Probe"/>); none in production.</param>
        /// <param name="owned">Whether S owns each conjunct (<see cref="RenderingFamily.Owns(SqlPredicate)"/>).</param>
        /// <param name="countAs">The container a decline is counted under (<see cref="Client.CosmosInstrumentation.RenderingDeclines"/>): where S writes the statement under this set; none for a set a probe asks beside it.</param>
        internal CosmosFilterRendering(CosmosFilterStatement statement, RenderingSet set, ICosmosRenderingProbe? probe, bool[] owned, string? countAs)
        {
            (_statement, Set, _probe, _owned, _countAs) = (statement, set, probe, owned, countAs);
            _anchored = [.. statement.Statement.Conjuncts.Select((c, i) => owned[i] ? AnchoredRootOf(c, CosmosRendering.HoldsStrings) : null)];
        }

        /// <summary>The set the statement is proven under here.</summary>
        public RenderingSet Set { get; }

        /// <summary>The rounds S was asked, in order: the rounds run again where its composite was not proven, if they ran.</summary>
        public IReadOnlyList<Round> Rounds => _rounds;

        /// <summary>What S admitted in the rounds, by conjunct, before the composite is read: void where it is not proven.</summary>
        public IReadOnlyDictionary<int, Admitted> Admissions => _admitted;

        IReadOnlyList<SqlPredicate> Conjuncts => _statement.Statement.Conjuncts;

        /// <summary>
        /// One round: S asked of the round's owned pending conjuncts, from the root, and those it proved admitted by it; on
        /// the closing call, all of them where their composite is proven and printed, and none where not; on a round run
        /// again, none.
        /// </summary>
        public IReadOnlyList<int> Answer(AdmissionRound round, CosmosStatementScope scope)
        {
            _terms ??= scope.Terms;

            // After the last round, the residuals are S's owned ones it did not prove and the others no round admitted.
            if (round.Closing)
            {
                _composite = Composite(scope, round.Node, [.. Enumerable.Range(0, Conjuncts.Count).Where(i => _owned[i] ? _admitted.ContainsKey(i) == false : round.Pending.Contains(i))]);
                return _composite.Value.Bundle is { } bundle && Standing(bundle) is not null ? [.. _admitted.Keys.Order()] : [];
            }

            // The rounds run again from the root: what S admitted before is void, and it admits nothing now.
            if (round is { Again: true, Number: 1 })
            {
                Count(Client.CosmosInstrumentation.RenderingReasons.Composite);
                _again = true;
                _admitted.Clear();
                _rounds.Clear();
            }

            var asked = round.Again ? [] : round.Pending.Where(i => _owned[i] && _admitted.ContainsKey(i) == false).ToArray();
            var planted = _probe?.RenderedFrom;
            var stratum = StratumOf(scope.StratumFor(round.Node, _admitted.ContainsKey, _probe?.ReadExactly));
            var strata = round.Pending.Where(i => _admitted.ContainsKey(i) == false).ToDictionary(i => i, i => planted?.Invoke(scope, i) is { } node
                ? new Stratum(round.Number + 1, node.Context, [.. Enumerable.Range(0, Conjuncts.Count).Except(round.Pending)]) : stratum);
            foreach (var (i, a) in _admitted)
                strata[i] = a.Stratum;

            var question = QuestionOf(Admission, scope, strata, [[.. _admitted.Keys.Concat(asked)], round.Number > 1 ? [.. _admitted.Keys] : null], asked);
            var answer = Ask(question);
            // Legality, per conjunct: a form the printer does not write is never admitted, so it voids no other's.
            var admitted = new List<int>();
            foreach (var i in asked)
                if (Read(Conjuncts[i], _anchored[i], answer, best => _statement.Prints(i, best, answer.Spellings, answer.Anchors)) is var (root, form))
                {
                    admitted.Add(i);
                    _admitted[i] = new(round.Number, form, strata[i], answer.Spellings, root, answer.Anchors);
                }

            _rounds.Add(new(round.Number, round.Pending, asked, question, answer));
            return admitted;
        }

        /// <summary>
        /// What S's admission came to, read once the rounds are done: whether it voided S's admissions, the forms that stand,
        /// the conjuncts left residual, and each one's weakening, read from the round after S's last admission that holds
        /// them all, or from one closing bundle (and from round 1's, where the composite was voided).
        /// </summary>
        public Resolution Resolve(CosmosStatementScope scope)
        {
            if (_resolved is { } resolved)
                return resolved;

            // The scope asked the composite after the last round and, where it failed, ran the rounds again, whose own rounds
            // answer the weakenings; under a set asked beside, the composite is read here, and voids its admissions alone.
            List<int> Residual(Func<int, bool> s) => [.. Enumerable.Range(0, Conjuncts.Count).Where(i => _owned[i] ? s(i) == false : scope.StratumOf(i) == 0)];
            var (bundle, closing) = _composite ?? (_again ? default : Composite(scope, scope.Stopped, Residual(_admitted.ContainsKey)));
            var standing = _admitted.Count > 0 && bundle is not null ? Standing(bundle) : null;
            var voided = _again == false && _admitted.Count > 0 && standing is null;
            var forms = standing ?? new Dictionary<int, ServiceForm>();
            var residual = Residual(forms.ContainsKey);

            // Round 1 asks every conjunct from the root, so where the composite voids S's admissions it answers the weakenings.
            var answering = voided ? _rounds[0] : _rounds.LastOrDefault(r => _admitted.Values.All(a => a.Round < r.Number) && residual.All(r.Pending.Contains));
            var (question, answer) = voided || closing is null || _again ? (answering?.Question, answering?.Answer) : (closing, bundle);
            if (residual.Count > 0 && answer is null)
                (question, answer) = Close(scope, scope.Stopped, residual, Weakening);

            var weakenings = residual.Where(i => answer is not null && answer.Roots.ContainsKey(Conjuncts[i].Digest) && answer.Of(Conjuncts[i]).Weakening is not null)
                .ToDictionary(i => i, i => answer!.Of(Conjuncts[i]).Weakening!);
            // A call's spelling is its own and the rows', whichever bundle chose it; so is what an anchor place holds (3B).
            var spellings = new Dictionary<SqlValue.Call, long>();
            foreach (var (call, spelling) in (bundle?.Spellings ?? new Dictionary<SqlValue.Call, long>()).Concat(answer?.Spellings ?? new Dictionary<SqlValue.Call, long>()))
                spellings.TryAdd(call, spelling);

            var anchors = new Dictionary<long, ValueSet<string>>();
            foreach (var (ordinal, held) in (bundle?.Anchors ?? new Dictionary<long, ValueSet<string>>()).Concat(answer?.Anchors ?? new Dictionary<long, ValueSet<string>>()))
                anchors.TryAdd(ordinal, held);

            return _resolved = new(voided || _again, forms, residual, question, answer, weakenings, spellings, anchors);
        }

        /// <summary>
        /// S's verdict on a form C# would write for a conjunct, claimed at <c>Pos</c> in check mode (3B, spec §3.8, a lookup's
        /// restriction): the conjunct asked from the root alone, as round 1 asks it, beside no other, and the strongest verdict
        /// the form holds at; none where S proves it at neither or declines. Asked, remembered and counted as every question
        /// is, the form named in the question's signature.
        /// </summary>
        public Verdict? Claims(CosmosStatementScope scope, int conjunct, ServiceForm form)
        {
            _terms ??= scope.Terms;
            var question = QuestionOf(Claim, scope, new Dictionary<int, Stratum?> { [conjunct] = null }, []);
            return Ask(question with { Signature = question.Signature + "\nclaims " + form.Text, Claim = (Conjuncts[conjunct], form) }).Claimed;
        }

        /// <summary>
        /// The bundle that holds the composite (§5.2): the round's of <c>Through(k)</c>, the last round S admitted in, where it
        /// admitted all it was asked; else the round's after, of <c>Before</c>; else one closing bundle, which answers the
        /// weakenings too, and its question.
        /// </summary>
        (RenderingOracle.RenderingBundleAnswer?, Question?) Composite(CosmosStatementScope scope, StatementTerms.Node stopped, IReadOnlyList<int> residual)
        {
            if (_admitted.Count == 0)
                return (null, null);

            // The round asked the junction of the roots it then held, an earlier admission's own or copy and each conjunct it
            // asked by its own: it is the composite only where every conjunct admitted in it stands on its own root (3B).
            var junction = Junction(_admitted.Keys)!.Digest;
            var last = _rounds.Single(r => r.Number == _admitted.Values.Max(a => a.Round));
            if (last.Asked.All(_admitted.ContainsKey) && last.Answer.Roots.ContainsKey(junction))
                return (last.Answer, null);

            if (_rounds.FirstOrDefault(r => r.Number == last.Number + 1) is { } after && after.Answer.Roots.ContainsKey(junction))
                return (after.Answer, null);

            var (question, answer) = Close(scope, stopped, residual, Admission);
            return (answer, question);
        }

        /// <summary>
        /// The forms S's admissions are sent as, where they stand: their junction proven in the bundle that holds it, each
        /// conjunct's best there — the arms the <c>best</c> rule joined into the composite's, so that what is sent is the one
        /// form S proved for the whole <c>WHERE</c> (spec §2) — and each written by the printer; none otherwise. The junction
        /// and each best are of the roots the admissions stand on, a conjunct's own or its anchored copy (3B), so the composite
        /// S proves is the conjunction of what is sent.
        /// </summary>
        IReadOnlyDictionary<int, ServiceForm>? Standing(RenderingOracle.RenderingBundleAnswer bundle)
        {
            if (Junction(_admitted.Keys) is not { } junction || bundle.Roots.TryGetValue(junction.Digest, out var composite) == false || composite is not { Kind: RenderingVerdictKind.Proven })
                return null;

            var forms = _admitted.ToDictionary(a => a.Key, a => bundle.Roots.TryGetValue(a.Value.Root.Digest, out var stands) ? stands.Best : null);
            return forms.All(f => f.Value is { } form && Sent(Conjuncts[f.Key], _admitted[f.Key].Root, form, best => _statement.Prints(f.Key, best, bundle.Spellings, bundle.Anchors)))
                ? forms.ToDictionary(f => f.Key, f => f.Value!) : null;
        }

        /// <summary>
        /// Whether a form S proved of a root a conjunct's admission stands on may be sent for it: the printer writes it, and
        /// where the root is the anchored copy every comparison of it with an anchor place stands where the reader rechecks it
        /// (<see cref="AnchorsStand(ServiceForm)"/>). Read of the round's best and of the composite's, whichever bundle holds it.
        /// </summary>
        internal static bool Sent(SqlPredicate own, SqlPredicate root, ServiceForm form, Func<ServiceForm, bool> prints) =>
            (root.Digest == own.Digest || AnchorsStand(form)) && prints(form);

        /// <summary>
        /// The three-way verdict of a conjunct asked (3B, spec §3.4), read off two of S's answers to two questions: its own
        /// root proven, exact for every value; otherwise its anchored copy proven, exact for every anchor value, its best's
        /// anchored comparisons standing beneath <c>AND</c> and <c>OR</c> alone; otherwise neither, and the conjunct's own
        /// weakening is site W's. The stronger proof is taken where both hold, a form exact for every value needing no test
        /// at the bind; each only where the printer writes its form. The root the admission stands on, and its form.
        /// </summary>
        /// <param name="own">The conjunct.</param>
        /// <param name="copy">Its anchored root, where it has one (<see cref="AnchoredRootOf"/>).</param>
        /// <param name="answer">The bundle that answered both.</param>
        /// <param name="prints">Whether the printer writes a form for the conjunct (<see cref="CosmosFilterStatement.Prints"/>).</param>
        internal static (SqlPredicate Root, ServiceForm Form)? Read(SqlPredicate own, SqlPredicate? copy, RenderingOracle.RenderingBundleAnswer answer, Func<ServiceForm, bool> prints)
        {
            if (answer.Of(own) is { Kind: RenderingVerdictKind.Proven, Best: { } exact } && Sent(own, own, exact, prints))
                return (own, exact);

            if (copy is not null && answer.Roots.TryGetValue(copy.Digest, out var anchored) && anchored is { Kind: RenderingVerdictKind.Proven, Best: { } best } && Sent(own, copy, best, prints))
                return (copy, best);

            return null;
        }

        /// <summary>
        /// The anchored root S is asked of beside a conjunct (3B, spec §3.4): the conjunct with each parameter a comparison
        /// standing at <c>Pos</c> beneath <c>AND</c> and <c>OR</c> alone compares, of a type whose values are strings, read
        /// as an anchor (<see cref="SqlValue.Anchored"/>); none unless an ordering against such a parameter stands so, where
        /// the reader can recheck it. A comparison beneath a <c>NOT</c> or in a <c>CASE</c> keeps its parameter: no anchor
        /// can stand there, and the facts graph, which reads no anchor, is asked of a <c>CASE</c>'s conditions; so the copy
        /// proves its conjunct where that comparison is exact for every value and the ordering beside it for every anchor. A
        /// cost cut, which declines nothing S proves: over the anchor place an equality agrees exactly where it agrees over the
        /// parameter's own, a pair the set's order parts being placed below or above and never equal, so a conjunct none of
        /// whose orderings against such a parameter stands has an anchored root S proves no more of than its own.
        /// </summary>
        /// <param name="conjunct">The conjunct, as the loader read it.</param>
        /// <param name="holdsStrings">Whether a SQL type's values are strings, as S's type kinds say (<see cref="CosmosRendering.HoldsStrings"/>).</param>
        internal static SqlPredicate? AnchoredRootOf(SqlPredicate conjunct, Func<string, bool> holdsStrings)
        {
            bool Anchors(SqlPredicate.Compare c) => c.Right is SqlValue.Parameter { Type: var type } && holdsStrings(type);
            if (OrderingsOf(conjunct, standing: true).Any(o => o.Standing && Anchors(o.Compare)) == false)
                return null;

            // Each junction built anew, in the digest order an anchor's spelling may change: a record's copy would carry the
            // digest its original spelled.
            SqlPredicate Anchored(SqlPredicate p) => p switch
            {
                SqlPredicate.And a => SqlPredicate.AllOf(a.Arms.Select(Anchored)),
                SqlPredicate.Or o => SqlPredicate.AnyOf(o.Arms.Select(Anchored)),
                SqlPredicate.Compare { Right: SqlValue.Parameter parameter } c when Anchors(c) => new SqlPredicate.Compare(c.Op, c.Left, new SqlValue.Anchored(parameter)),
                _ => p,
            };

            return Anchored(conjunct);
        }

        /// <summary>Each comparison of a predicate that orders, and whether it stands at <c>Pos</c> beneath <c>AND</c> and <c>OR</c> alone.</summary>
        static IEnumerable<(SqlPredicate.Compare Compare, bool Standing)> OrderingsOf(SqlPredicate predicate, bool standing) => predicate switch
        {
            SqlPredicate.And a => a.Arms.SelectMany(x => OrderingsOf(x, standing)),
            SqlPredicate.Or o => o.Arms.SelectMany(x => OrderingsOf(x, standing)),
            SqlPredicate.Not n => OrderingsOf(n.Operand, false),
            SqlPredicate.Case c => new[] { c.Condition, c.Then, c.Else }.SelectMany(x => OrderingsOf(x, false)),
            SqlPredicate.Beneath b => OrderingsOf(b.Leaf, false),
            SqlPredicate.Compare { Op: SqlPredicate.Compare.Less or SqlPredicate.Compare.LessOrEqual or SqlPredicate.Compare.Greater or SqlPredicate.Compare.GreaterOrEqual } c => [(c, standing)],
            _ => [],
        };

        /// <summary>
        /// Whether every comparison of a form with a parameter's anchor place (<see cref="PlaceSpellings.Anchor"/>) stands
        /// beneath <c>AND</c> and <c>OR</c> alone, where the reader rechecks a row two-valued (3B). A null test of one reads
        /// the slot's presence alone, the guard, and stands anywhere; no other test of one stands anywhere.
        /// </summary>
        internal static bool AnchorsStand(ServiceForm form) => AnchorsStand(form, standing: true);

        static bool AnchorsStand(ServiceForm form, bool standing) => form.Kind switch
        {
            ServiceFormKind.And or ServiceFormKind.Or => form.Members.All(m => AnchorsStand(m, standing)),
            ServiceFormKind.ComparePaths => standing || PlaceSpellings.IsAnchor(form.Right) == false,
            ServiceFormKind.Test => form.Test == CosmosServiceTest.IsNull || PlaceSpellings.IsAnchor(form.Path) == false,
            _ => form.Members.All(m => AnchorsStand(m, false)),
        };

        /// <summary>One closing bundle: the residuals stated beneath <c>StratumFor</c> of where the rounds stopped, S's admissions beneath their own, and <c>Before</c>.</summary>
        (Question, RenderingOracle.RenderingBundleAnswer) Close(CosmosStatementScope scope, StatementTerms.Node stopped, IReadOnlyList<int> residual, string site)
        {
            var final = StratumOf(scope.StratumFor(stopped, _admitted.ContainsKey, _probe?.ReadExactly));
            var strata = residual.ToDictionary(i => i, _ => final);
            foreach (var (i, a) in _admitted)
                strata[i] = a.Stratum;

            var question = QuestionOf(site, scope, strata, [[.. _admitted.Keys]]);
            return (question, Ask(question));
        }

        Stratum? StratumOf((StatementTerms.Node Node, int Depth, IReadOnlyList<int> Assumes) stratum) =>
            stratum.Depth == 0 ? null : new(stratum.Depth + 1, stratum.Node.Scope, stratum.Assumes, stratum.Node.Key, stratum.Node);

        /// <summary>The junction of conjuncts, each by the root its admission stands on (3B), or its own where it is not admitted.</summary>
        SqlPredicate? Junction(IEnumerable<int> conjuncts) => conjuncts.Distinct().Order().ToList() is { Count: > 0 } all ? SqlPredicate.AllOf(all.Select(RootOf)) : null;

        /// <summary>The root a conjunct's admission stands on, its own or its anchored copy (3B); its own where it is not admitted.</summary>
        SqlPredicate RootOf(int conjunct) => _admitted.TryGetValue(conjunct, out var admitted) ? admitted.Root : Conjuncts[conjunct];

        /// <summary>
        /// Every root a question asks of a conjunct (3B): its own; and its anchored copy where it is asked and has one, or
        /// where its admission stands on it, the copy's leaves taking their plain twins' agreements in the one bundle.
        /// </summary>
        IReadOnlyList<SqlPredicate> RootsOf(int conjunct, IReadOnlyCollection<int> asking) =>
            _admitted.TryGetValue(conjunct, out var admitted) ? admitted.Root.Digest == Conjuncts[conjunct].Digest ? [Conjuncts[conjunct]] : [Conjuncts[conjunct], admitted.Root]
            : asking.Contains(conjunct) && _anchored[conjunct] is { } copy ? [Conjuncts[conjunct], copy]
            : [Conjuncts[conjunct]];

        /// <summary>
        /// A question: its conjuncts and the junctions of those given beside them as roots, imported from the root, each
        /// conjunct's atoms stated beneath its stratum but an atom two conjuncts share, since one may be what the other's
        /// stratum assumes; its computed atoms likewise, each path its call reads stated there (G6); and each leaf of one path
        /// a case reads beneath an arm stated beneath the arm's licence (<see cref="CosmosStatementScope.StratumFor(int, IReadOnlyList{SqlPredicate}, Func{SqlPredicate, bool}?)"/>),
        /// the conjunct's node beneath the arm's conditions the facts graph reads exactly, but an arm two conjuncts open, which
        /// the bundle opens once for both (h15).
        /// </summary>
        Question QuestionOf(string site, CosmosStatementScope scope, IReadOnlyDictionary<int, Stratum?> strata, IEnumerable<IReadOnlyCollection<int>?> junctions,
            IReadOnlyCollection<int>? asking = null)
        {
            List<int> conjuncts = [.. strata.Keys.Order()];
            var joined = junctions.Select(j => j is null ? null : Junction(j)).ToList();
            // A conjunct's roots are read as one, its anchored copy's atoms stated beneath its stratum as its own are (3B).
            var each = conjuncts.ToDictionary(i => i, i => RootsOf(i, asking ?? []));
            var read = conjuncts.ToDictionary(i => i, i => SqlPredicate.AllOf(each[i]));
            var roots = conjuncts.SelectMany(i => each[i]).Concat(joined.OfType<SqlPredicate>()).DistinctBy(r => r.Digest).ToList();
            var shared = SharedAtoms(conjuncts.Select(i => read[i]));
            shared.UnionWith(SharedComputedAtoms(conjuncts.Select(i => read[i])));
            var digest = _statement.Statement.Digest;
            var (root, rules) = scope.ContextFor(OracleLicence.Declaration);
            var stated = conjuncts.Where(i => strata[i] is not null).SelectMany(i => AtomsOf(read[i]).Concat(ComputedAtomsOf(read[i])).Distinct().Where(a => shared.Contains(a) == false)
                .Select(a => new Stated(i, a, strata[i]!, new ImportSource(digest, "render round " + strata[i]!.Round, strata[i]!.Round)))).ToList();
            var arms = conjuncts.SelectMany(i => RenderingBundle.ArmsOf(read[i]).Select(a => (Conjunct: i, a.Leaf, a.Conditions, Key: RenderingBundle.KeyOf(a.Conditions)))).ToList();
            var opened = arms.GroupBy(a => a.Key).Where(g => g.Select(a => a.Conjunct).Distinct().Count() == 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var arm in arms.Where(a => opened.Contains(a.Key) && a.Leaf.Paths.Count() == 1 && (RenderingBundle.IsComputed(a.Leaf) == false || RenderingBundle.ReadsAParameter(a.Leaf))).DistinctBy(a => (a.Leaf.Digest, a.Key)))
                if (scope.StratumFor(arm.Conjunct, arm.Conditions, _probe?.ReadExactly) is { Given: { } given } && strata[arm.Conjunct] is var at
                    && scope.Terms.Child(at?.At ?? scope.Terms.Root, given) is { Scope: not null } node)
                    stated.Add(new Stated(arm.Conjunct, arm.Leaf, new Stratum(at?.Round ?? 1, node.Scope, at?.Assumes ?? [], node.Key, node),
                        new ImportSource(digest, "render arm", 1, Arm: arm.Conditions)));

            _opaques ??= string.Join(";", _statement.Statement.Opaques.OrderBy(o => o.Key).Select(o => o.Key + "=" + o.Value));
            var signature = string.Join(",", conjuncts.Select(i => string.Join("|", each[i].Select(r => r.Digest)) + "@" + strata[i]?.Key)) + "\n" + string.Join(",", joined.Select(j => j?.Digest ?? "-")) + "\n" + _opaques;
            return new(site, Set, conjuncts, roots, strata, stated, new ImportSource(digest, "declaration", 1), root, rules, signature);
        }

        /// <summary>The atoms of a conjunct that read one path: what a cell of it is cut for, and what a stratum is stated beneath.</summary>
        internal static IEnumerable<SqlPredicate> AtomsOf(SqlPredicate conjunct) =>
            conjunct.Subterms.Where(t => t is not (SqlPredicate.And or SqlPredicate.Or or SqlPredicate.Not or SqlPredicate.Opaque) && t.Paths.Count() == 1);

        /// <summary>
        /// The atoms of a conjunct over a computed place (<see cref="RenderingBundle.IsComputed"/>, <see cref="SqlPredicate.Computed"/>):
        /// each stated beneath its stratum with every path its call reads, where S gathers the call's operands (G6).
        /// </summary>
        internal static IEnumerable<SqlPredicate> ComputedAtomsOf(SqlPredicate conjunct) =>
            conjunct.Subterms.Where(t => t is not (SqlPredicate.And or SqlPredicate.Or or SqlPredicate.Not or SqlPredicate.Opaque or SqlPredicate.Beneath) && RenderingBundle.IsComputed(t) && t.Computed.Any());

        /// <summary>The computed atoms two conjuncts share, which neither's stratum is stated beneath, as <see cref="SharedAtoms"/>.</summary>
        internal static IEnumerable<SqlPredicate> SharedComputedAtoms(IEnumerable<SqlPredicate> conjuncts) =>
            conjuncts.SelectMany(c => ComputedAtomsOf(c).Distinct()).GroupBy(a => a).Where(g => g.Count() > 1).Select(g => g.Key);

        /// <summary>The atoms two conjuncts share, which neither's stratum is stated beneath, since one may be what the other's assumes: production's rule and check mode's.</summary>
        internal static HashSet<SqlPredicate> SharedAtoms(IEnumerable<SqlPredicate> conjuncts) =>
            [.. conjuncts.SelectMany(c => AtomsOf(c).Distinct()).GroupBy(a => a).Where(g => g.Count() > 1).Select(g => g.Key)];

        /// <summary>
        /// Asks S a question through the statement's schema's oracle, or hands it the answer a statement of the same terms was
        /// given there under the theory now current (<see cref="RenderingOracle.Answered"/>); a test's plant, which reads a
        /// node no key names, is asked afresh, and a decline is never kept. A question claiming a form is asked in check mode.
        /// </summary>
        RenderingOracle.RenderingBundleAnswer Ask(Question q)
        {
            var (started, oracle, signature) = (Stopwatch.GetTimestamp(), _statement.Rendering, _probe?.Signature?.Invoke(q.Signature) ?? q.Signature);
            var answered = _probe is null or { RenderedFrom: null, ReadExactly: null } && _terms is not null ? oracle.Answered.GetValue(_terms, _ => new()) : null;
            if (answered is not null && oracle.Digest is { } current && answered.TryGetValue((Set, current, signature), out var known))
                return Counted(q, CosmosRendering.Reused(oracle, q.Roots, known, Stopwatch.GetElapsedTime(started)));

            var answer = CosmosRendering.Ask(oracle, Set, q.Roots, _statement.Statement.Opaques, q.Source, q.Root, q.Rules,
                [.. q.Beneath.Select(b => (b.Atom, b.Source, b.Stratum.Node, q.Rules))],
                _probe is { } probe ? (bundle, terms, import, run, elapsed) => probe.Opened(_statement, q, bundle, terms, import, run, elapsed) : null, q.Claim);

            // Filed under the theory the answer was computed under, which a generation swapped in meanwhile does not change.
            if (answered is not null && answer.Declined is null && answer.Key is { } key)
                answered.TryAdd((Set, key.Theory, signature), answer);

            return Counted(q, answer);
        }

        /// <summary>
        /// An answer, counted where it declines a question S writes the statement by: a bundle that declined, or a run that
        /// stopped before a conjunct asked was read; each leaves those conjuncts in process with no weakening (O8).
        /// </summary>
        RenderingOracle.RenderingBundleAnswer Counted(Question q, RenderingOracle.RenderingBundleAnswer answer)
        {
            if (_countAs is not null && (answer.Declined ?? (q.Conjuncts.Any(i => answer.Of(Conjuncts[i]).Kind == RenderingVerdictKind.Incomplete) ? Client.CosmosInstrumentation.RenderingReasons.Incomplete : null)) is { } reason)
                Count(reason);

            return answer;
        }

        /// <summary>Counts one decline of the statement's, under its container, where S writes it.</summary>
        void Count(string reason)
        {
            if (_countAs is not null)
                Client.CosmosInstrumentation.RenderingDeclines.Add(1, new KeyValuePair<string, object?>("cosmos.container", _countAs), new KeyValuePair<string, object?>("cosmos.rendering.reason", reason));
        }

        /// <summary>
        /// A conjunct S admitted: in which round, its form, the stratum its atoms were stated beneath, none for the root, the
        /// spelling the round's bundle chose of each computed place's call (<see cref="RenderingOracle.RenderingBundleAnswer.Spellings"/>),
        /// the root it stands on, its own or its anchored copy (3B), of which the composite is asked, and what each anchor
        /// place of the round's bundle holds (<see cref="RenderingOracle.RenderingBundleAnswer.Anchors"/>).
        /// </summary>
        internal sealed record Admitted(int Round, ServiceForm Form, Stratum? Stratum, IReadOnlyDictionary<SqlValue.Call, long>? Spellings, SqlPredicate Root,
            IReadOnlyDictionary<long, ValueSet<string>>? Anchors = null);

        /// <summary>
        /// A later round's stratum, or an arm's: the round it renders, its node in the facts graph, the conjuncts it assumes,
        /// by index, the node's name within its terms, and the node, beneath which an arm of its conjunct is read; none of
        /// the last two for a plant's.
        /// </summary>
        internal sealed record Stratum(int Round, Scope? Node, IReadOnlyList<int> Assumes, string? Key = null, StatementTerms.Node? At = null);

        /// <summary>An atom of a conjunct stated beneath its stratum, and the source it is stated from.</summary>
        internal sealed record Stated(int Conjunct, SqlPredicate Atom, Stratum Stratum, ImportSource Source);

        /// <summary>
        /// One question to S: the site, the set, the conjuncts (by index) and roots, each conjunct's stratum, the atoms
        /// stated beneath, and the root it is imported from; what names it within its statement's terms; and the form it
        /// claims of a root in check mode, a lookup's restriction (3B), none for generate mode.
        /// </summary>
        internal sealed record Question(string Site, RenderingSet Set, IReadOnlyList<int> Conjuncts, IReadOnlyList<SqlPredicate> Roots, IReadOnlyDictionary<int, Stratum?> Strata,
            IReadOnlyList<Stated> Beneath, ImportSource Source, Scope? Root, PredicateRules? Rules, string Signature, (SqlPredicate Root, ServiceForm Form)? Claim = null);

        /// <summary>A round asked: its number, its pending conjuncts and those S was asked, the question and what S answered.</summary>
        internal sealed record Round(int Number, IReadOnlyList<int> Pending, IReadOnlyList<int> Asked, Question Question, RenderingOracle.RenderingBundleAnswer Answer);

        /// <summary>
        /// What S's admission came to: whether it voided S's admissions; the forms that stand, by conjunct, the composite's
        /// arms; the residual conjuncts; the question and answer the weakenings were read from; each residual's weakening,
        /// none where S gave none; the spelling S chose of each computed place's call they read, which the printer writes; and
        /// what each anchor place of those bundles holds, by its parameter's ordinal (3B), which the printer reads an anchored
        /// comparison's left-out bands off.
        /// </summary>
        internal sealed record Resolution(bool Voided, IReadOnlyDictionary<int, ServiceForm> Forms, IReadOnlyList<int> Residual,
            Question? WeakeningQuestion, RenderingOracle.RenderingBundleAnswer? WeakeningAnswer, IReadOnlyDictionary<int, ServiceForm> Weakenings,
            IReadOnlyDictionary<SqlValue.Call, long>? Spellings = null, IReadOnlyDictionary<long, ValueSet<string>>? Anchors = null);

    }

}
