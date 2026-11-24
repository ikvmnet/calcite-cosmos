using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using Xunit;

using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.OracleFixture;
using static Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering.ProbeRows;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    /// <summary>
    /// The gate faults (spec g06, g15; line 18), each in a graph of its own: a row contradicting another, a template that
    /// drops the null guard, a service evaluation mutated beneath it, a candidate contaminated across two disjuncts of one
    /// path, a union; and in generate mode a best lifted from an implied agreement, presence written at <c>Neg</c> as at
    /// <c>Pos</c>, a negation's best from its operand's at <c>Pos</c>, the production key without a value the import reads,
    /// an answer that may not be read sent, the importer reading a conjunct's own stratum, a later round read beneath a
    /// stratum resting on a coarse reading, a Rex builder that drops a disjunct, and a composite whose later arm fails where
    /// its stratum sets cells aside. Every one is caught but the stratum resting on a coarse reading, which drops no row
    /// since what the facts graph keeps holds every row its reading may keep (G12, G16b).
    /// </summary>
    public sealed class RenderingGateFaultTests
    {

        internal const string NotBikes = "SELECT c.\"id\" FROM typed AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') <> 'bikes'";

        /// <summary>The gains preview's inequality over typed with its null guard dropped.</summary>
        internal const string Unguarded = "IS_PRIMITIVE(c.label) AND c.label != @p0";

        static readonly RenderingRun Disciplined = new(RunStopReason.Completed, true, false);

        /// <summary>The restricted form S sends for text <c>label &lt;&gt; 'bikes'</c> over an undeclared label (P1).</summary>
        static readonly ServiceForm Restricted = All(ServiceForm.TestOf(CosmosServiceTest.IsDefined, Label), Negated(ServiceForm.TestOf(CosmosServiceTest.IsNull, Label)),
            ServiceForm.TestOf(CosmosServiceTest.IsPrimitive, Label), Bare);

        /// <summary>
        /// G1: a second row for one key and target that answers otherwise is refused at load, on either target, naming its
        /// axiom, without faulting the theory; a definition from the right rows answers as before.
        /// </summary>
        [Fact]
        public void G1_AContradictingRowIsRefusedAtLoad()
        {
            var key = MeasuredKey.Of(CosmosServiceTest.NotEqual, CosmosValueClass.String, CosmosValueClass.Null);
            foreach (var target in new[] { RenderingTarget.Azure, RenderingTarget.Emulator })
            {
                var refusal = FluentActions.Invoking(() => RenderingTheory.Define(ProbeRows.Planted(
                    [.. Rows, new("Service.Planted", key, target, CosmosAnswer.False)]))).Should().Throw<FactConflictException>().Which;
                (refusal.Table.Name, refusal.Data["axiom"], refusal.Data["faulted"]).Should().Be(("outcome", "Service.Planted", false));
            }

            ProbeTheory.Theory.Get(ProbeTheory.Final.Of(key, RenderingSet.Portable)).Should().Equal(ValueSet.Of(CosmosAnswer.True));
        }

        /// <summary>
        /// G2, over templates: a planted template proposes, beside every template's form, that form with its null guard
        /// dropped. Each check the pull request's run proved with a guard, asked again of generate mode in the planted
        /// graph, never keeps a guard-dropped form as a node's best where source A's documents show the guard kept something
        /// out, and some do show it; over typed, the gains' inequality without the guard is refuted at the null its document
        /// 6 holds, and so is the preview's text the check claims there, S's plants of M8 and M9 beneath it.
        /// </summary>
        [Fact]
        public void G2_ATemplateThatDropsTheNullGuardIsNeverBest()
        {
            var graph = Unguarding();
            var theory = graph.Current();
            var (mattering, kept) = (0, new List<string>());
            foreach (var claim in RenderingCheckRun.PerPullRequest.Value.Memo.Entries.Where(e => e.Asserted.Kind == RenderingVerdictKind.Proven && e.What is { } w && Unguard(w.Form).Equals(w.Form) == false)
                .Select(e => e.What!))
            {
                using var bundle = theory.Open(RenderingCheckRun.AssertedSet);
                var terms = claim.Conjuncts.Select(c => bundle.Write(c)).ToList();
                RenderingCheckRun.Restate(bundle, claim);
                terms.ForEach(bundle.Generate);
                bundle.RunGenerate(RenderingBundle.WidthOf(claim.Conjuncts)).Should().Be(Disciplined);
                var candidates = bundle.Scope.Rows(theory.Candidate).Select(r => (ServiceForm)r.Keys[2]).ToHashSet();
                var documents = RenderingDocumentSampler.Sample(claim).ToList();
                var matters = candidates.Select(f => (Guarded: f, Dropped: Unguard(f))).Where(x => x.Dropped.Equals(x.Guarded) == false && candidates.Contains(x.Dropped))
                    .Where(x => documents.Any(d => RenderingCheckRun.Targets.Any(t => CosmosEval.On(x.Dropped, d, t) != CosmosEval.On(x.Guarded, d, t)))).Select(x => x.Dropped).ToHashSet();
                mattering += matters.Count;
                kept.AddRange(bundle.Scope.Rows(theory.BestExact).Select(r => ((Priced)r.Output!).Form).OfType<ServiceForm>().Where(matters.Contains).Select(f => f.Text));
                GC.KeepAlive(claim);
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{mattering} guard-dropped forms the documents show the guard matters for; {kept.Count} kept as a best");
            mattering.Should().BePositive();
            kept.Should().BeEmpty();

            Planned(graph, NotBikes).Bundles.SelectMany(b => b.Refutations ?? []).Where(r => r.Form.Equals(Unguard(Restricted)))
                .Select(r => RenderingGenerateMutationTests.Show(r.Refutation)).Distinct().Should().Equal("$[\"label\"]=null (U,t)");
            RenderingGenerateMutationTests.Show(RenderingRecallTests.Replay(NotBikes, [Unguarded], [RenderingRecallTests.Bikes], new RenderingCheckRun(graph: new RenderingGraph(() => ByRendering(Measured))))
                .Asserted).Should().Be("$[\"label\"]=null (U,t)");
        }

        /// <summary>
        /// G3, the key generate-mode fault: G2's planted template beneath a service evaluation mutated to answer <c>!=</c>
        /// over a null as false. The gate then agrees with the guard-dropped inequality, <c>Min</c> prefers it, and S sends
        /// it; source A finds the document with a null label, where <see cref="CosmosEval"/> says the service keeps it and
        /// Calcite does not, and the pairwise check parts the two exact candidates there. So source A does of the preview's
        /// text the check claims beneath the mutation and S's plants of M8 and M9, which the gate agrees with. The witnesses
        /// run that document on the emulator.
        /// </summary>
        [Fact]
        public void G3_AMutatedServiceEvaluationIsFoundBySourceA()
        {
            var generated = Planned(Unguarding(d => d with { Leaf = NullUnequalIsFalse(d.Leaf) }), NotBikes);
            var sent = generated.Sends.Where(c => c.Ir == Ne(Text(LabelPath), "bikes").Digest).Select(c => c.Form).ToList();
            TestContext.Current.TestOutputHelper?.WriteLine(string.Join("; ", sent.Select(f => f?.Text)));
            sent.Should().NotBeEmpty().And.OnlyContain(f => Unguard(Restricted).Equals(f), "the mutated leaf makes the gate agree, and Min prefers it");
            SourceA(generated).Witnesses.Should().Contain(w => w.Contains("on {\"label\":null}", StringComparison.Ordinal));
            RenderingPairwiseTests.Compare(generated).Disagreements.Should().Contain(d => d.Contains("(candidates)", StringComparison.Ordinal) && d.Contains("{\"label\":null}", StringComparison.Ordinal));

            var entry = RenderingRecallTests.Replay(NotBikes, [Unguarded], [RenderingRecallTests.Bikes], new RenderingCheckRun(graph: new RenderingGraph(() => ByRendering(Measured) is var d ? d with { Leaf = NullUnequalIsFalse(d.Leaf) } : d)));
            entry.Asserted.Kind.Should().Be(RenderingVerdictKind.Proven, "the mutated leaf makes the gate agree");
            var tally = new RenderingSoundnessTests.Tally();
            RenderingSoundnessTests.SourceA(tally, entry, "G3");
            tally.Witnesses.Should().Contain(w => w.Contains("on {\"label\":null}: Calcite Unknown", StringComparison.Ordinal));
        }

        /// <summary>
        /// G4, over templates (critic-check §3.2): the second disjunct's form offered by a planted template to the first,
        /// inside a disjunction of one path. It is never the first's best nor within the root's, and it is refuted where the
        /// service drops a number Calcite keeps: under <c>DOUBLE</c> a fraction, and under <c>INTEGER</c> an integer the cast
        /// parses, which the service returns as its digits however it was written
        /// (<c>Service.IntegralNumbersReadBackAsHeld</c>). The second disjunct's own form is exact on its own cells.
        /// </summary>
        [Theory]
        [InlineData("INTEGER", "$[\"price\"]=integers > 5 < 2147483647 double >= 5.000000000000001 (T,f)")]
        [InlineData("DOUBLE", "$[\"price\"]=fractions > 5 double >= 5.000000000000001 (T,f)")]
        public void G4_AContaminatedCandidateIsNeverBest(string type, string? refuted)
        {
            var price = P("price");
            var (first, second) = (Cmp(Cast(type, Text(price)), ">", Lit(5)), Eq(Text(price), "x"));
            var spelled = SqlValue.Spell(price);
            var own = ServiceForm.CompareOf(CosmosServiceTest.Equal, spelled, JsonValues.Of("x"));
            var contaminated = All(ServiceForm.TestOf(CosmosServiceTest.IsDefined, spelled), own);

            var theory = RenderingTheory.Define(Measured);
            theory.Graph.Rulesets.Single(r => r.Name == "spell").DefineRule("planted: the second disjunct's form offered to the first", r =>
            {
                var (e, p, a) = r.Vars<Pred, JPath, PredicateAtom>("e", "p", "a");
                r.When(theory.At.Of(e, RenderPosition.Pos), theory.Ir.Atom.Of(e, p, a));
                r.Where(a, x => x.Reader.StartsWith("cast:", StringComparison.Ordinal));
                r.Then(theory.Candidate.Of(e, RenderPosition.Pos, contaminated));
            });

            using var bundle = theory.Open(RenderingCheckRun.AssertedSet);
            var root = Or(first, second);
            var (a, b, e) = (bundle.Write(first), bundle.Write(second), bundle.Write(root));
            bundle.Import(Source, price, PathValues.Anything, JsonValues.AllBands);
            bundle.Generate(e);
            bundle.RunGenerate(RenderingBundle.WidthOf([root])).Should().Be(Disciplined);

            bundle.Scope.Check(theory.Candidate.Of(a, RenderPosition.Pos, contaminated)).Should().BeTrue("the plant offered it");
            (bundle.Scope.TryGet(theory.Disagrees.Of(a, RenderPosition.Pos, contaminated, Verdict.Equal), out var refutation) ? RenderingGenerateMutationTests.Show(refutation) : null).Should().Be(refuted);
            Priced.FormOf(bundle.Scope.Get(theory.BestExact.Of(a, RenderPosition.Pos))).Should().NotBe(contaminated);
            bundle.ReadBest(e).Best?.Parts.Should().NotContain(contaminated);
            bundle.Scope.Get(theory.BestExact.Of(b, RenderPosition.Pos)).Form.Should().Be(own, "the second's own form is exact on its own cells");
        }

        /// <summary>
        /// G5: a union. A test-only rule whose head merges two atoms is refused by the order test, and trips the wire in a
        /// bundle (T7); so does a union the bundle's scope is asked to make itself.
        /// </summary>
        [Fact]
        public void G5_AUnionIsRefusedAndTripsTheWire()
        {
            var theory = RenderingTheory.Define(Measured);
            theory.Graph.Rulesets.Single(r => r.Name == "gate").DefineRule("planted: two atoms of one path are one", r =>
            {
                var (e1, e2, p) = r.Vars<Pred, Pred, JPath>("e1", "e2", "p");
                var (a1, a2) = r.Vars<PredicateAtom, PredicateAtom>("a1", "a2");
                r.When(theory.Ir.Atom.Of(e1, p, a1), theory.Ir.Atom.Of(e2, p, a2), e1.IsNot(e2));
                r.Then(e1.Is(e2));
            });
            RenderingOrderTests.Violations(theory).Should().Contain("gate/planted: two atoms of one path are one: a head merges classes");

            foreach (var (tripped, union) in new[] { (theory, false), (ProbeTheory, true) })
            {
                using var bundle = tripped.Open(RenderingCheckRun.AssertedSet);
                var claimed = bundle.Write(Ne(Text(LabelPath), "bikes"));
                var (x, y) = (bundle.Write(Eq(Text(KindPath), "a")), bundle.Write(Eq(Text(KindPath), "b")));
                if (union)
                    bundle.Scope.Union(x, y);

                bundle.Import(Source, LabelPath, PathValues.Anything, JsonValues.AllBands);
                bundle.Claim(claimed, Bare);
                bundle.Run().OneNodePerClass.Should().BeFalse();
                bundle.Read(claimed, Bare, Verdict.Equal).Kind.Should().Be(RenderingVerdictKind.Conflict);
            }
        }

        /// <summary>
        /// G6: a best lifted from an implied agreement. The raw inequality's bare form keeps a null, so it is implied and not
        /// exact, and cheaper than the guarded form the translator sends: lifted, S sends it. Source A judges a best as the
        /// Equal agreement it must be and finds the null, and the pairwise check parts it from the guarded candidate the gate
        /// agreed exact beside it.
        /// </summary>
        [Fact]
        public void G6_ABestLiftedFromAnImpliedAgreementIsFoundBySourceAAndThePairwiseCheck()
        {
            var generated = Planned(Planted(rules: theory => theory.Graph.Rulesets.Single(r => r.Name == "lift").DefineRule("planted: an implied agreement that may be sent is a best candidate", r =>
            {
                var (e, pos, f) = r.Vars<Pred, RenderPosition, ServiceForm>("e", "pos", "f");
                var (s, ub, pb) = r.Vars<RenderingSet, ValueSet<string>, ValueSet<string>>("s", "ub", "pb");
                var (lc, oc) = r.Vars<ValueSet<string>, ValueSet<string>>("lc", "oc");
                r.When(theory.At.Of(e, pos), Fact.Exists(theory.Agrees.Of(e, pos, f, Verdict.Implies)), theory.Vacuous.Of(e, pos, f, Verdict.Implies).Is(false), theory.Under.Of(s),
                    ub.Is(theory.Unsendable.Of(s)), pb.Is(theory.PartingBands.Of(s)), lc.Is(Compute.Of(f, RenderingTheory.LiteralClasses)), oc.Is(Compute.Of(f, RenderingTheory.OrderedLiteralClasses)));
                r.Where(Primitives.IsEmpty<string>().Of(Primitives.Intersect<string>().Of(lc, ub)));
                r.Where(Primitives.IsEmpty<string>().Of(Primitives.Intersect<string>().Of(oc, pb)));
                r.Then(theory.BestExact.Of(e, pos).Is(Compute.Of(f, Priced.Of)));
            })), "SELECT c.\"id\" FROM products AS c WHERE c.\"$.category\" <> 'bikes'");

            var bare = ServiceForm.CompareOf(CosmosServiceTest.NotEqual, SqlValue.Spell(CategoryPath), JsonValues.Of("bikes"));
            generated.Sends.Select(c => c.Form).Should().NotBeEmpty().And.OnlyContain(f => bare.Equals(f), "the implied bare form is the cheapest");
            SourceA(generated).Witnesses.Should().Contain(w => w.Contains("on {\"category\":null}", StringComparison.Ordinal));
            RenderingPairwiseTests.Compare(generated).Disagreements.Should().Contain(d => d.Contains("(candidates)", StringComparison.Ordinal) && d.Contains("{\"category\":null}", StringComparison.Ordinal));
        }

        /// <summary>
        /// G7: <c>Implied</c>'s dual at <c>Neg</c> written wrongly, presence there as at <c>Pos</c>. Beneath a <c>NOT</c> a
        /// strict reading then implies its path present where the atom is FALSE, which a FALSE the service must keep there
        /// refutes: source A's Implies at <c>Neg</c> finds it.
        /// </summary>
        [Fact]
        public void G7_PresenceWrittenAtNegAsAtPosIsFoundBySourceA()
        {
            var generated = Planned(Planted(rules: theory => theory.Graph.Rulesets.Single(r => r.Name == "strict").DefineRule("planted: a predicate over a strict value implies its path present at either position", r =>
            {
                var (e, pos, v, p) = r.Vars<Pred, RenderPosition, Val, JPath>("e", "pos", "v", "p");
                var n = r.Var<string>("n");
                r.When(theory.At.Of(e, pos), theory.Over.Of(e, v), theory.Strict.Of(v, p), n.Is(theory.Spelling.Of(p)));
                r.Then(theory.Implied.Of(e, pos).Is(Primitives.Singleton<ServiceForm>().Of(Compute.Of(n, path => ServiceForm.TestOf(CosmosServiceTest.IsDefined, path)))));
            })), RenderingRecallTests.Cases["P4"].Sql, RenderingRecallTests.Cases["P6"].Sql);

            SourceA(generated).Found.Should().Contain(f => f.Position == RenderPosition.Neg && f.Form.Kind == ServiceFormKind.Test && f.Form.Test == CosmosServiceTest.IsDefined);
        }

        /// <summary>
        /// G8: a negation's best built from its operand's best at <c>Pos</c>, where the operand stands too. The bare equality
        /// negated is cheaper than the completed form stripped, so it is the negation's best, and source A at the root finds
        /// the null it keeps and Calcite does not.
        /// </summary>
        [Fact]
        public void G8_ANegationsBestFromItsOperandsPosFormIsFoundBySourceA()
        {
            var theory = RenderingTheory.Define(Measured);
            RenderingGenerateMutationTests.NegationBestFrom(theory, "planted: a negation's best is its operand's best at Pos, negated", _ => RenderPosition.Pos);

            var atom = Eq(Text(LabelPath), "bikes");
            var (best, judged) = Generated(theory, atom, Not(atom));
            best[Not(atom)].Should().Be(Negated(ServiceForm.CompareOf(CosmosServiceTest.Equal, Label, JsonValues.Of("bikes"))));
            judged.Witnesses.Should().Contain(w => w.Contains("at Pos", StringComparison.Ordinal) && w.Contains("on {\"label\":null}", StringComparison.Ordinal));
        }

        /// <summary>
        /// G9: the production key without one value the import reads — the characters, the strata stated beneath, the set,
        /// the theory's digest, an opaque term's reading. Each planted, two questions that differ in that value alone share a
        /// key, and the second is handed the first's answer where its own bundle answers otherwise: what the key's tests
        /// catch, asking the key for each (<c>TheKeyHoldsEveryValueTheImportReads</c>, <c>AnOpaquesReadingIsInTheKey</c>,
        /// <c>TheTargetChoosesTheSet</c>). As built, every pair keys apart, each answered by its own bundle.
        /// </summary>
        [Fact]
        public void G9_AKeyWithoutAValueTheImportReadsServesAnotherAnswer()
        {
            var below = Cmp(Text(LabelPath), "<", Lit("bikes"));
            static Func<RenderingOracle, RenderingOracle.RenderingBundleAnswer> Asked(RenderingSet set, SqlPredicate root, (Scope? Context, PredicateRules? Rules) node,
                IReadOnlyList<(SqlPredicate, ImportSource, Scope?, PredicateRules?)>? beneath = null, IReadOnlyDictionary<long, SqlValue>? opaques = null) =>
                oracle => oracle.Ask(set, [root], opaques, Source, node.Context, node.Rules, beneath);

            // The characters: the label's strings declared free of U+0000, or not, under the emulator's order.
            var (ascii, free) = (Declared(Theory(Outright(LabelPath, new JsonClaim.Characters(JsonCharacterBand.None))), below), Declared(Theory(), below));
            // The strata: a not-equal stated beneath the stratum where its path is 'x', or nowhere.
            var (x, y) = (Eq(Text(LabelPath), "x"), Ne(Text(LabelPath), "y"));
            var statement = Oracle(Theory()).Admit(new PredicateStatement([x, y]), (i, _) => i == 0);
            var (d0, stratum) = (statement.ContextFor(OracleLicence.RenderConjunct(0)), statement.ContextFor(OracleLicence.RenderConjunct(1)));
            // The theory: IS_PRIMITIVE of an object measured the other way on Azure, the rows another generation is defined with.
            static bool Flipped(MeasuredOutcome r) => r.Key.Test == CosmosServiceTest.IsPrimitive && r.Key.Cell == CosmosValueClass.Object && r.Target == RenderingTarget.Azure;
            var changed = ProbeRows.Planted([.. Rows.Select(r => Flipped(r) ? r with { Answer = r.Answer == CosmosAnswer.False ? CosmosAnswer.True : CosmosAnswer.False } : r)])
                with { StrictOperators = Measured.StrictOperators, StrictReaders = Measured.StrictReaders };
            Rows.Where(Flipped).Should().NotBeEmpty();
            var notBikes = Ne(Text(LabelPath), "bikes");
            // The opaque reading: two conjuncts the loader read apart, as AnOpaquesReadingIsInTheKey reads them.
            var (upper, unlisted) = (new Dictionary<long, SqlValue> { [0] = new SqlValue.Call("UPPER", [Text(P("name"))]) },
                new Dictionary<long, SqlValue> { [0] = new SqlValue.Call("CONCAT_WS", [Lit("-"), Text(P("name")), Text(P("sku"))]) });
            var opaque = Opaque(0);
            var bands = string.Join("|", JsonValues.CharacterClasses.Select(c => Regex.Escape(c.Member)));

            var pairs = new (string What, Func<RenderingQuestionKey, RenderingQuestionKey> Plant, Func<RenderingOracle, RenderingOracle.RenderingBundleAnswer> First,
                Func<RenderingOracle, RenderingOracle.RenderingBundleAnswer> Second, SqlPredicate Root, bool Successor)[]
            {
                ("the characters", k => k with { Import = Regex.Replace(k.Import, @"\[(""(" + bands + @")"",?)*\](?=\])", "[]") },
                    Asked(RenderingSet.Emulator, below, ascii.ContextFor(OracleLicence.Declaration)), Asked(RenderingSet.Emulator, below, free.ContextFor(OracleLicence.Declaration)), below, false),
                ("the strata stated beneath", k => k with { Import = Regex.Replace(k.Import, @",""(?:[^""\\]|\\.)*"" beneath \[[^\[\]]*(?:\[[^\[\]]*\][^\[\]]*)*\]", "") },
                    Asked(RenderingCheckRun.AssertedSet, y, d0, [(y, Source with { Licence = "render round 2", Round = 2 }, stratum.Context, stratum.Rules)]), Asked(RenderingCheckRun.AssertedSet, y, d0), y, false),
                ("the set", k => k with { Set = RenderingSet.Portable },
                    Asked(RenderingSet.Production, below, (null, null)), Asked(RenderingSet.Emulator, below, (null, null)), below, false),
                ("the theory's digest", k => k with { Theory = "planted" },
                    Asked(RenderingSet.Production, notBikes, (null, null)), Asked(RenderingSet.Production, notBikes, (null, null)), notBikes, true),
                ("an opaque term's reading", k => k with { Roots = string.Join("\n", k.Roots.Split('\n').Where(l => l.StartsWith("opaque#", StringComparison.Ordinal) == false)) },
                    Asked(RenderingCheckRun.AssertedSet, opaque, (null, null), opaques: upper), Asked(RenderingCheckRun.AssertedSet, opaque, (null, null), opaques: unlisted), opaque, false),
            };

            foreach (var (what, plant, first, second, root, successor) in pairs)
                foreach (var planted in new[] { false, true })
                {
                    // A successor defined from the changed row, swapped in between the two questions; as built, its own digest.
                    var defined = 0;
                    var graph = new RenderingGraph(() => successor && Interlocked.Increment(ref defined) > 1 ? changed : Measured);
                    var oracle = new RenderingOracle(graph, wait: Timeout.InfiniteTimeSpan, keyOf: planted ? plant : null);
                    var a = first(oracle);
                    if (successor)
                    {
                        graph.Current().RanOut = true;
                        graph.Current();
                        graph.Generations.Should().Be(2, "the successor is defined from the changed row");
                    }

                    var b = second(oracle);
                    var own = second(new RenderingOracle(successor ? new RenderingGraph(() => changed) : graph, wait: Timeout.InfiniteTimeSpan));
                    static string Said(RenderingAnswer x) => x.Best?.Text ?? x.Weakening?.Text ?? x.Kind + " " + x.Reason;
                    var (said, served, owned) = ((a.Of(root).Kind, a.Of(root).Best, a.Of(root).Weakening), (b.Of(root).Kind, b.Of(root).Best, b.Of(root).Weakening),
                        (own.Of(root).Kind, own.Of(root).Best, own.Of(root).Weakening));
                    TestContext.Current.TestOutputHelper?.WriteLine($"{what}, {(planted ? "planted" : "as built")}: first {Said(a.Of(root))}, second served {Said(b.Of(root))}, its own {Said(own.Of(root))}");
                    owned.Should().NotBe(said, $"{what}: the two questions are answered apart");
                    if (planted)
                        (b.Key, b.Cost.Hits, served).Should().Be((a.Key, 1, said), $"{what}: planted, the second is handed the first's answer");
                    else
                        (b.Key == a.Key, served).Should().Be((false, owned), $"{what}: as built, the second keys apart and is answered by its own bundle");
                }

            GC.KeepAlive((ascii, free, statement));
        }

        /// <summary>
        /// G9 over the answers a statement's terms keep, which hand a question asked before its answer with no key built: two
        /// statements of one digest, each one opaque term — a <c>LIKE</c> with an <c>ESCAPE</c>, outside the IR — differing in its reading alone,
        /// planned over one connection's containers, so that they share terms. As built each opens a bundle of its own; with
        /// the question's name planted without the opaque readings, the second is handed the first's answer and opens none.
        /// The strata's nodes and the junctions are named by content as the conjuncts are, so no two questions within one
        /// statement's terms share a name.
        /// </summary>
        [Fact]
        public void G9_ATermsAnswersWithoutAnOpaquesReadingServeAnotherStatement()
        {
            string[] sql = ["SELECT c.\"id\" FROM typed AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') LIKE 'a%' ESCAPE '!'", "SELECT c.\"id\" FROM typed AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') LIKE 'b%' ESCAPE '!'"];
            var graph = new RenderingGraph(() => Measured);
            foreach (var planted in new[] { false, true })
            {
                var generated = new RenderingGenerateRun(graph, [RenderingSet.Production], signature: planted ? s => s[..s.LastIndexOf('\n')] : null);
                var containers = generated.Bind(CosmosDifferentialTests.Containers);
                var asked = new List<IReadOnlyList<RenderingCostSample>>();
                foreach (var statement in RenderingInputs.Differential("g9", sql, containers))
                    using (CosmosRenderingCost.Measure(out var samples))
                    {
                        _ = statement.Plan();
                        asked.Add(samples);
                    }

                var (first, second) = (asked[0], asked[1]);
                TestContext.Current.TestOutputHelper?.WriteLine($"{(planted ? "planted" : "as built")}: the first {first.Sum(s => s.Cost.Bundles)} bundles over {first.Count} questions, the second {second.Sum(s => s.Cost.Bundles)} over {second.Count}; "
                    + string.Join(", ", first.SelectMany(s => s.Roots).Select(r => r.Digest).Distinct()));
                second.SelectMany(s => s.Roots).Select(r => r.Digest).Distinct().Should().BeEquivalentTo(first.SelectMany(s => s.Roots).Select(r => r.Digest).Distinct(), "one digest: the two share terms");
                if (planted)
                    second.Should().NotBeEmpty().And.OnlyContain(s => s.Cost.Bundles == 0 && s.Cost.Hits == 1, "planted, the second is handed the first's answer");
                else
                    (first.Sum(s => s.Cost.Bundles) > 0, second.Sum(s => s.Cost.Bundles) > 0).Should().Be((true, true), "as built, each is answered by a bundle of its own");
                GC.KeepAlive(containers);
            }
        }

        /// <summary>
        /// G10: an answer that may not be read reaches no plan, nor one read twice. Planned with S writing, a run that did not
        /// complete (an iteration limit of three) and a contradicted bundle (G5's union planted) admit nothing and weaken
        /// nothing — the statement sends no <c>WHERE</c> of S's, and the contradiction is declined — where the registry's S
        /// sends P1's restricted form; and a generation retired between admission and implementation changes nothing
        /// implementation writes, which asks S nothing: it prints what admission kept.
        /// </summary>
        [Fact]
        public void G10_AnAnswerThatMayNotBeReadReachesNoPlan()
        {
            var union = Planted(rules: theory => theory.Graph.Rulesets.Single(r => r.Name == "gate").DefineRule("planted: two atoms of one path are one", r =>
            {
                var (e1, e2, p) = r.Vars<Pred, Pred, JPath>("e1", "e2", "p");
                var (a1, a2) = r.Vars<PredicateAtom, PredicateAtom>("a1", "a2");
                r.When(theory.Ir.Atom.Of(e1, p, a1), theory.Ir.Atom.Of(e2, p, a2), e1.IsNot(e2));
                r.Then(e1.Is(e2));
            }));
            const string Two = "SELECT c.\"id\" FROM typed AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') <> 'bikes' AND JSON_VALUE(c.\"DOC\", '$.label') <> 'boots'";
            var graph = new RenderingGraph(() => Measured);
            var cases = new (string What, RenderingOracle Oracle, string Sql, bool Sends)[]
            {
                ("the registry's S", new RenderingOracle(graph, wait: Timeout.InfiniteTimeSpan), NotBikes, true),
                ("a run that did not complete", new RenderingOracle(graph, wait: Timeout.InfiniteTimeSpan, limit: _ => 3), NotBikes, false),
                ("a contradicted bundle", new RenderingOracle(union, wait: Timeout.InfiniteTimeSpan), Two, false),
            };

            foreach (var (what, oracle, sql, sends) in cases)
            {
                var (query, _) = Written(oracle, sql);
                TestContext.Current.TestOutputHelper?.WriteLine($"{what}: {query} {oracle.Counts}");
                query.Contains("WHERE", StringComparison.Ordinal).Should().Be(sends, what);
                if (what == "a contradicted bundle")
                    oracle.Counts.Declines.Should().BePositive("a conflict declines");
            }

            // Retired between admission and implementation: implementation prints what admission kept, and asks nothing.
            var kept = new RenderingOracle(graph, wait: Timeout.InfiniteTimeSpan);
            var (before, implement) = Written(kept, NotBikes);
            graph.Current().RanOut = true;
            using (CosmosRenderingCost.Measure(out var samples))
            {
                implement().Should().Be(before, "implementation prints the form admission kept");
                samples.Should().BeEmpty("implementation asks S nothing");
            }
        }

        /// <summary>A statement planned in a schema whose oracle is the one given, under <c>Production</c>: what it sends, and how to implement it again.</summary>
        static (string Query, Func<string> Implement) Written(RenderingOracle oracle, string sql)
        {
            var reasoning = new CosmosReasoning(new JsonFactGenerations(CosmosReasoning.Rows), oracle);
            var statement = RenderingInputs.Differential("g10", [sql], [.. CosmosDifferentialTests.Containers.Select(c => c.WithReasoning(reasoning))]).Single();
            var planned = statement.Plan();

            // Implementation writes as admission took S's answers, asking S nothing.
            string Implement() => string.Join(" | ", Planning.PlanDigests.Subtrees(planned, n => n is Adapter.Rel.CosmosRel)
                .Select(c => (Cosmos: c, Table: EndToEnd.Corpus.PlannerHarness.TableOf(c) as CosmosTable)).Where(c => c.Table is not null)
                .Select(c => EndToEnd.Corpus.PlannerHarness.Implement(c.Cosmos, c.Table!.Container).Sql));

            return (Implement(), Implement);
        }

        /// <summary>
        /// G11 (#117's shape): the stratum a conjunct is rendered from replaced by one holding its own facts. Planted in the
        /// oracle (<see cref="CosmosOracle.RenderedFrom"/>) it never reaches S, the importer reading the licence table's node,
        /// which assumes no conjunct it renders. Planted where it acts, the node admission states a round's conjunct beneath
        /// with the licence table's assumptions kept, S proves the bare form, and line 1 itself finds the null label it keeps.
        /// </summary>
        [Fact]
        public void G11_AConjunctReadBeneathItsOwnStratumIsFoundByLineOne()
        {
            var generations = new JsonFactGenerations(CosmosReasoning.Rows, long.MaxValue);
            var declaration = Theory(Outright(LabelPath, Present)).In(generations);
            var conjunct = Ne(Text(LabelPath), "bikes");
            var handed = new List<(StatementTerms.Node Node, PredicateRules Rules)>();
            var oracle = new CosmosOracle(declaration, generations)
            {
                RenderedFrom = (terms, stratum, c) =>
                {
                    var own = terms.Child(stratum, [c]);
                    handed.Add((own, terms.Rules!));
                    return own;
                },
            };
            var scope = oracle.Admit(new PredicateStatement([conjunct]), (_, _) => true);
            scope.StratumOf(0).Should().Be(1);
            handed.Should().ContainSingle().Which.Node.Assumes(conjunct).Should().BeTrue("the plant hands the conjunct its own facts");
            scope.AssumedIn(OracleLicence.RenderConjunct(0)).Should().BeEmpty("the licence table renders no conjunct from its own facts");

            var container = new CosmosContainerMetadata("t", ["/kind"]).WithFacts([Outright(LabelPath, Present)]);
            foreach (var planted in new[] { false, true })
            {
                var generated = new RenderingGenerateRun(sets: RenderingGenerateRun.AssertedSets, renderedFrom: planted ? (statement, _) => statement.ContextFor(OracleLicence.Kept) : null);
                RenderingCheckRun.Over(RenderingInputs.Differential("own stratum", [NotBikes.Replace("FROM typed", "FROM t", StringComparison.Ordinal)], generated.Bind([container])), generated: generated);
                generated.Sends.Where(c => c.Ir == conjunct.Digest).Select(c => c.Form).Should().NotBeEmpty().And.OnlyContain(f => (planted ? Bare : Restricted).Equals(f), planted ? "planted" : "as built");
                SourceA(generated).Witnesses.Any(w => w.Contains("on {\"label\":null}", StringComparison.Ordinal)).Should().Be(planted, "line 1 finds the null label the bare form keeps");
            }

            GC.KeepAlive(scope);
        }

        /// <summary>
        /// G12 (critic finding 1; <c>TODO.md</c>, a stratum resting on a coarse reading): the TODO's statement, whose second
        /// round reads the label beside kind's stratum, where a column reads 5.0000000000000001 as 5, beside a label the
        /// declaration leaves free. What the statement sends under each set — admitted forms and weakenings — keeps the
        /// document of kind 5.0000000000000001 and label 7, as Calcite does, as built and planted alike.
        /// </summary>
        /// <remarks>
        /// The plant, a stratum read as exact whatever it rests on, once sent the bare label and dropped the document, since
        /// the facts graph read the kind's typed equality as the integer 5, which meets the declaration's condition and makes
        /// the label a string. What it keeps of that equality is now every number whose double is 5
        /// (<see cref="PredicateAtom.Kept(bool, ReadingTable, RawTruths)"/>), which states no value of the kind, so the condition is not met
        /// beneath the stratum either way, and a stratum whose facts hold of every row it keeps drops none read exactly: the
        /// plant has nothing to break here, and source A finds no document with a number as its label. So the planted run
        /// shows the exactness gate redundant beside <see cref="PredicateAtom.Kept(bool, ReadingTable, RawTruths)"/> for this statement; the gate stays
        /// (<c>TODO.md</c>, a stratum resting on a coarse reading), and this run holds <c>Kept</c> to keeping the row alone.
        /// </remarks>
        [Fact]
        public void G12_WhatIsSentBeneathAStratumACoarseReadingRestsOnKeepsTheLabelSeven()
        {
            var container = new CosmosContainerMetadata("t", ["/kind"])
                .WithFacts([Outright(KindPath, Present), When(KindPath, 5m, LabelPath, Type(JsonType.String))]);
            const string Sql = "SELECT c.\"id\" FROM t AS c WHERE JSON_VALUE(c.\"DOC\", '$.kind' RETURNING INTEGER) = 5 AND JSON_VALUE(c.\"DOC\", '$.label') = '7'";
            var document = new J.Obj(new(StringComparer.Ordinal) { ["kind"] = new J.Num(5.0000000000000001m), ["label"] = new J.Num(7m) });

            var calcite = RenderingSoundnessTests.Tally.Calcite(And(Cmp(Typed(KindPath, "INTEGER"), "=", Lit(5m)), Eq(Text(LabelPath), "7")), document, new World(12));
            calcite.Should().Contain(Truths.True, "Calcite keeps the document");

            foreach (var planted in new[] { false, true })
            {
                var generated = new RenderingGenerateRun(sets: RenderingGenerateRun.AssertedSets, readExactly: planted ? _ => true : null);
                RenderingCheckRun.Over(RenderingInputs.Differential("stratum", [Sql], generated.Bind([container])), generated: generated);
                foreach (var set in RenderingGenerateRun.AssertedSets)
                {
                    var sent = generated.Sends.Where(c => c.Set == set).Select(c => c.Form).Concat(generated.Weakenings.Where(w => w.Set == set && w.Residual).Select(w => w.Mine)).OfType<ServiceForm>().ToList();
                    var kept = Measured.Serves[set].All(target => sent.All(f => CosmosEval.On(f, document, target) == ServiceOutcomes.True));
                    TestContext.Current.TestOutputHelper?.WriteLine($"{(planted ? "planted" : "as built")} {set}: {string.Join(" AND ", sent.Select(f => f.Text))}: keeps {kept}");
                    kept.Should().BeTrue($"{set}, {(planted ? "planted" : "as built")}");
                }

                SourceA(generated).Witnesses.Any(w => Regex.IsMatch(w, "\"label\":[0-9]")).Should().BeFalse(planted ? "planted" : "as built");
            }
        }

        /// <summary>
        /// G13 (critic finding 2): a Rex builder planted to drop a disjunct, the last of the first <c>OR</c> it meets, which
        /// strengthens a weakening and drops rows Calcite keeps. Both round trips catch it: over every shape the grammar
        /// writes, and over every weakening the pull request's run would push; as built, neither finds anything.
        /// </summary>
        [Fact]
        public void G13_ABuilderThatDropsADisjunctIsCaughtByBothRoundTrips()
        {
            static ServiceForm Dropped(ServiceForm form)
            {
                if (form.Kind == ServiceFormKind.Or)
                    return form.Members.Count == 2 ? form.Members[0] : ServiceForm.JunctionOf(CosmosServiceTest.Or, form.Members.Take(form.Members.Count - 1));

                for (var i = 0; i < form.Members.Count; i++)
                    if (Dropped(form.Members[i]) is var dropped && dropped.Equals(form.Members[i]) == false)
                        return form.Kind == ServiceFormKind.Not ? ServiceForm.NotOf(dropped) : ServiceForm.JunctionOf(form.Test, form.Members.Select((m, j) => j == i ? dropped : m));

                return form;
            }

            static RenderingRexBuilderTests.Builder Planted(RenderingRexBuilderTests.Builder build) => form => build(Dropped(form));

            var (shapes, pushed) = (RenderingRexBuilderTests.Shapes(Planted, first: true).Problems, RenderingRexBuilderTests.Pushed(Planted, first: true).Problems);
            TestContext.Current.TestOutputHelper?.WriteLine($"over the grammar: {shapes.FirstOrDefault()}; over the run's weakenings: {pushed.FirstOrDefault()}");
            shapes.Should().Contain(p => p.Contains("altered", StringComparison.Ordinal), "the grammar's round trip catches it");
            pushed.Should().Contain(p => p.Contains("altered", StringComparison.Ordinal), "the pushed weakenings' round trip catches it");
        }

        /// <summary>
        /// G14: a composite whose later round's arm answers <c>Fails</c> on the cells its stratum sets aside. A set-aside cell
        /// tolerates any answer but a failure, so that arm has no exact form, and the round's junction, the composite S
        /// would admit, has none either; as built, both are proven.
        /// </summary>
        [Fact]
        public void G14_ACompositeWhoseLaterArmFailsOnItsSetAsideCellsIsNotAdmitted()
        {
            var generations = new JsonFactGenerations(CosmosReasoning.Rows, long.MaxValue);
            var declaration = Theory(Outright(KindPath, Present), When(KindPath, "a", LabelPath, Type(JsonType.String))).In(generations);
            var (kind, label) = (Eq(Text(KindPath), "a"), Eq(Text(LabelPath), "30"));
            var scope = new CosmosOracle(declaration, generations).Admit(new PredicateStatement([kind, label]),
                (i, facts) => i == 0 || facts.Knows(new Cosmos.Facts.JsonFact(LabelPath, Type(JsonType.String))));
            scope.StratumOf(1).Should().Be(2);

            var (root, stratum) = (RenderingCheckRun.RootOf([scope])!.Value, scope.ContextFor(OracleLicence.RenderConjunct(1)));
            var through = SqlPredicate.AllOf([kind, label]);
            (ServiceForm? Arm, ServiceForm? Composite) Generate(RenderingTheory theory)
            {
                using var bundle = theory.Open(RenderingCheckRun.AssertedSet);
                var (k, l, t) = (bundle.Write(kind), bundle.Write(label), bundle.Write(through));
                RenderingImporter.Import(bundle, new ImportSource("g14", "declaration", 1), root.Context, root.Rules, declaration, [KindPath, LabelPath],
                    [(label, new ImportSource("g14", "render conjunct 1", 2), stratum.Context, stratum.Rules)]);
                new[] { k, l, t }.ToList().ForEach(bundle.Generate);
                bundle.RunGenerate(RenderingBundle.WidthOf([kind, label, through])).Should().Be(Disciplined);
                return (bundle.ReadBest(l).Best, bundle.ReadBest(t).Best);
            }

            var failing = RenderingTheory.Define(Measured with
            {
                Leaf = (form, cells, table, reads) => Measured.Leaf(form, cells, table, reads) is var vector && cells.Outside is { Count: > 0 } outside
                    ? vector with { Outcomes = [.. vector.Outcomes.Zip(cells.Cells, (o, cell) => outside.Contains(cell) ? o with { Outcomes = ServiceOutcomes.Fails } : o)] }
                    : vector,
            });

            Generate(ProbeTheory).Should().Be((ServiceForm.CompareOf(CosmosServiceTest.Equal, Label, JsonValues.Of("30")),
                All(ServiceForm.CompareOf(CosmosServiceTest.Equal, SqlValue.Spell(KindPath), JsonValues.Of("a")), ServiceForm.CompareOf(CosmosServiceTest.Equal, Label, JsonValues.Of("30")))));
            Generate(failing).Should().Be(((ServiceForm?)null, (ServiceForm?)null));
            GC.KeepAlive(scope);
        }

        /// <summary>
        /// G16b, its h07 half: an affix is read exactly by its reader's precision, as a comparison is, so one over the cast
        /// to text of a raw value, a column's reading, opens no stratum; over the text accessor it does, and a type test
        /// always, whatever reads its path. A <c>CASE</c> is exact only where every term in it is. The plant that S would
        /// take a coarse affix's stratum from waits for S to own affixes (h13, h15).
        /// </summary>
        [Fact]
        public void G16b_AnAffixOverACoarseReaderIsNotReadExactly()
        {
            var coarse = new SqlPredicate.Affix(PredicateAtom.LikeTest, new SqlValue.Cast("VARCHAR", Raw(LabelPath)), "a%");
            var exact = new SqlPredicate.Affix(PredicateAtom.LikeTest, Text(LabelPath), "a%");

            Saturation.FactsReadings.ReadExactly(coarse).Should().BeFalse();
            Saturation.FactsReadings.ReadExactly(new SqlPredicate.Not(coarse)).Should().BeFalse();
            Saturation.FactsReadings.ReadExactly(new SqlPredicate.Case(exact, coarse, new SqlPredicate.Constant(false))).Should().BeFalse();
            Saturation.FactsReadings.ReadExactly(exact).Should().BeTrue();
            Saturation.FactsReadings.ReadExactly(new SqlPredicate.TypeTest("IS_STRING", Raw(LabelPath))).Should().BeTrue();
            Saturation.FactsReadings.ReadExactly(new SqlPredicate.Case(exact, new SqlPredicate.Constant(true), new SqlPredicate.Constant(false))).Should().BeTrue();
        }

        /// <summary>
        /// G16 (F11; h13, line 18): the union of a path's text and its raw value, which differ wherever the value is a null,
        /// a number or a boolean. A test-only rule whose head merges the two readings is refused by the order test, and in a
        /// bundle over a label that may be null trips the wire.
        /// </summary>
        [Fact]
        public void G16_TheUnionOfTextAndRawIsRefusedAndTripsTheWire()
        {
            var theory = RenderingTheory.Define(Measured);
            theory.Graph.Rulesets.Single(r => r.Name == "gate").DefineRule("planted G16: a path's text is its raw value", r =>
            {
                var (v, w, p) = r.Vars<Val, Val, JPath>("v", "w", "p");
                r.When(theory.Ir.Reads.Of(v, p, PredicateAtom.TextReader), theory.Ir.Reads.Of(w, p, PredicateAtom.RawReader), v.IsNot(w));
                r.Then(v.Is(w));
            });
            RenderingOrderTests.Violations(theory).Should().Contain("gate/planted G16: a path's text is its raw value: a head merges classes");

            using var bundle = theory.Open(RenderingCheckRun.AssertedSet);
            var claimed = bundle.Write(Ne(Text(LabelPath), "bikes"));
            bundle.Write(new SqlPredicate.IsNull(Raw(LabelPath)));
            bundle.Import(Source, LabelPath, PathValues.Anything, JsonValues.AllBands);
            bundle.Claim(claimed, Bare);
            bundle.Run().OneNodePerClass.Should().BeFalse();
            bundle.Read(claimed, Bare, Verdict.Equal).Kind.Should().Be(RenderingVerdictKind.Conflict);
        }

        /// <summary>
        /// G16b, its S half (h13): planted to read every condition exactly, <c>StratumFor</c> licenses a <c>CASE</c>'s arm
        /// beneath a coarse affix, the cast to text of a raw kind, whose stratum the facts graph would read as the kind's own;
        /// as built it licenses none. Since the switch a question's arms ask the licence, and the plant is held to source A
        /// (<see cref="G16b_WhatIsSentBeneathAnArmACoarseConditionLicensesKeepsTheLabelSeven"/>).
        /// </summary>
        [Fact]
        public void G16b_ACoarseAffixLicensesNoArmUnlessPlanted()
        {
            var coarse = new SqlPredicate.Affix(PredicateAtom.LikeTest, new SqlValue.Cast("VARCHAR", Raw(KindPath)), "a%");
            var root = new SqlPredicate.Case(coarse, Ne(Text(LabelPath), "bikes"), new SqlPredicate.Constant(false));
            var scope = Admitted(Theory(When(KindPath, "a", LabelPath, Type(JsonType.String))), root);

            scope.StratumFor(0, [coarse], null).Should().BeNull("as built, a coarse affix opens no stratum");
            scope.StratumFor(0, [coarse], _ => true).Should().NotBeNull("planted, it licenses the arm beneath it");
            GC.KeepAlive(scope);
        }

        /// <summary>
        /// G16b, its S half held to source A the G12 way (h15): G12's statement written as a <c>CASE</c>, the label compared
        /// in the arm beneath the kind's column reading, where a column reads 5.0000000000000001 as 5. As built the arm's
        /// licence keeps no condition, the arm is read where its case is, and what is sent under each set keeps the document
        /// of kind 5.0000000000000001 and label 7, as Calcite does; planted, every condition read exactly, it keeps it too.
        /// </summary>
        /// <remarks>
        /// The plant states the arm beneath the kind's stratum, where the label was a string while the facts graph read the
        /// kind's typed equality as the integer 5: S sent the bare label, which dropped the document. What it keeps of that
        /// equality is now every number whose double is 5, which meets no condition of the declaration, so the arm's stratum
        /// states nothing of the label read exactly or not, as <see cref="G12_WhatIsSentBeneathAStratumACoarseReadingRestsOnKeepsTheLabelSeven"/>
        /// finds of the stratum: the planted run holds <c>Kept</c> to keeping the row with the gate open.
        /// </remarks>
        [Fact]
        public void G16b_WhatIsSentBeneathAnArmACoarseConditionLicensesKeepsTheLabelSeven()
        {
            var container = new CosmosContainerMetadata("t", ["/kind"])
                .WithFacts([Outright(KindPath, Present), When(KindPath, 5m, LabelPath, Type(JsonType.String))]);
            const string Sql = "SELECT c.\"id\" FROM t AS c WHERE CASE WHEN JSON_VALUE(c.\"DOC\", '$.kind' RETURNING INTEGER) = 5 THEN JSON_VALUE(c.\"DOC\", '$.label') = '7' ELSE FALSE END";
            var document = new J.Obj(new(StringComparer.Ordinal) { ["kind"] = new J.Num(5.0000000000000001m), ["label"] = new J.Num(7m) });

            foreach (var planted in new[] { false, true })
            {
                var generated = new RenderingGenerateRun(sets: RenderingGenerateRun.AssertedSets, readExactly: planted ? _ => true : null);
                RenderingCheckRun.Over(RenderingInputs.Differential("arm", [Sql], generated.Bind([container])), generated: generated);
                generated.Asked.Should().Contain(a => a.Statement.Statement.Conjuncts.Any(c => c.Subterms.Any(t => t is SqlPredicate.Case)), "the statement holds its case");
                foreach (var set in RenderingGenerateRun.AssertedSets)
                {
                    var sent = generated.Sends.Where(c => c.Set == set).Select(c => c.Form).Concat(generated.Weakenings.Where(w => w.Set == set && w.Residual).Select(w => w.Mine)).OfType<ServiceForm>().ToList();
                    var kept = Measured.Serves[set].All(target => sent.All(f => CosmosEval.On(f, document, target) == ServiceOutcomes.True));
                    TestContext.Current.TestOutputHelper?.WriteLine($"{(planted ? "planted" : "as built")} {set}: {string.Join(" AND ", sent.Select(f => f.Text))}: keeps {kept}");
                    kept.Should().BeTrue($"{set}, {(planted ? "planted" : "as built")}");
                }

                SourceA(generated).Witnesses.Any(w => Regex.IsMatch(w, "\"label\":[0-9]")).Should().BeFalse(planted ? "planted" : "as built");
            }
        }

        // ── A parameter (3B): G19, G21 to G25, each caught offline by line 35 or the pair tests ─────────────────────────

        static readonly string[] Comparisons = ["=", "<>", "<", "<=", ">", ">="];

        /// <summary>Statements comparing a reading over a container with a parameter by every operator, bare and beneath a <c>NOT</c>.</summary>
        static string[] Against(string container, string reading) =>
            [.. Comparisons.SelectMany(op => new[] { $"{reading} {op} ?", $"NOT ({reading} {op} ?)" }).Select(p => $"SELECT c.\"id\" FROM {container} AS c WHERE {p}")];

        /// <summary>
        /// Line 35 over a fault's statements, as built and planted: as built, no witness; planted, a witness on a document or
        /// a binding the catch names.
        /// </summary>
        static void CaughtByLineThirtyFive(string fault, IReadOnlyList<string> sql, IReadOnlyList<CosmosServiceTarget> targets, Func<string, bool> catches, RenderingGraph? graph = null,
            Func<IReadOnlyDictionary<long, ValueSet<string>>?, IReadOnlyDictionary<long, ValueSet<string>>?>? anchors = null, IReadOnlyList<CosmosContainerMetadata>? containers = null)
        {
            var built = RenderingSoundnessTests.Parameterised(sql, targets: targets, containers: containers);
            var planted = RenderingSoundnessTests.Parameterised(sql, graph, anchors, targets, containers);
            TestContext.Current.TestOutputHelper?.WriteLine($"{fault} as built: {built}\n  {string.Join("\n  ", built.Forms)}\n{fault} planted: {planted}\n  {string.Join("\n  ", planted.Forms)}\n  "
                + string.Join("\n  ", planted.Witnesses.Take(5)));
            built.Sent.Should().BePositive($"{fault}: S sends a form of its statements");
            built.Witnesses.Should().BeEmpty($"{fault}: as built, line 35 finds nothing");
            planted.Witnesses.Should().Contain(w => catches(w), $"{fault}: planted, line 35 finds its witness");
        }

        /// <summary>
        /// G19 (3B): a parameter's place narrowed to one value of its kinds and null, the pair's cells cut over it alone. Over
        /// products' undeclared name, which may hold the number 30, a text equality with a parameter is then exact by every
        /// cell the gate sees, and S sends its guarded form; line 35 binds <c>'30'</c>, which Calcite's text reading of the
        /// number equals and the service's number does not.
        /// </summary>
        [Fact]
        public void G19_AParametersPlaceNarrowedToOneValueIsFoundByLineThirtyFive() =>
            CaughtByLineThirtyFive("G19", Against("products", "JSON_VALUE(c.\"DOC\", '$.name')"), [CosmosServiceTarget.Azure], w => w.Contains("'30'", StringComparison.Ordinal),
                Planted(G19));

        /// <summary>
        /// G21 (3B): an anchor place keeping a band its set's order parts, the high band, as the printer is told it: a value
        /// holding U+E000 is then an anchor, its ordering sent as written, and the service's code point order parts from
        /// Calcite's over a stored U+1F600, which line 35 finds.
        /// </summary>
        [Fact]
        public void G21_AnAnchorPlaceKeepingAPartedBandIsFoundByLineThirtyFive() =>
            CaughtByLineThirtyFive("G21", Against("ordering", "JSON_VALUE(c.\"DOC\", '$.s')"), [CosmosServiceTarget.Azure],
                w => w.Contains("'\\uE000'", StringComparison.Ordinal) && w.Contains("\\uD83D\\uDE00", StringComparison.Ordinal),
                anchors: held => held?.ToDictionary(h => h.Key, h => h.Value.Add(JsonValues.HighBand)));

        /// <summary>
        /// G22 (3B): a parameter's place without its null cell. Over ordering's <c>t</c>, a string or null, the comparison
        /// bare is then exact, cheaper than its guarded form, and S sends it; line 35 binds SQL's null, which the service
        /// compares as JSON's null and keeps <c>t</c>'s nulls by, where Calcite keeps nothing. The pairwise check over the
        /// parameter's witnesses parts the bare form from the guarded one the gate agrees exact beside it, at the same null.
        /// </summary>
        [Fact]
        public void G22_AParametersPlaceWithoutItsNullIsFoundByLineThirtyFive()
        {
            var sql = Against("ordering", "JSON_VALUE(c.\"DOC\", '$.t')");
            CaughtByLineThirtyFive("G22", sql, [CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator], w => w.Contains("?0=null", StringComparison.Ordinal), Planted(G22));
            RenderingPairwiseTests.Compare(Planned(Planted(G22), sql)).Disagreements.Should().Contain(d => d.Contains("?0=null", StringComparison.Ordinal), "the pairwise check finds it too");
        }

        /// <summary>
        /// G23 (3B): the emulator's stored spelling read as keeping orderings too. Over a path declared to hold ASCII and
        /// U+0000 alone, which parts no order, an ordering against a parameter is then exact under the emulator's set, and
        /// sent in the stored spelling, in which U+0000 lies above every unit up to U+FDCF: line 35's document holding
        /// U+0000 is kept by Calcite and not by the emulator, or the other way.
        /// </summary>
        [Fact]
        public void G23_TheStoredSpellingsKeptTestsAppliedToAnOrderingAreFoundByLineThirtyFive()
        {
            var nul = new CosmosContainerMetadata("nul", ["/category"]).WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
                """{ "type": "object", "properties": { "n": { "type": "string", "pattern": "^[\\u0000-\\u007F]*$" } } }""")!));
            CaughtByLineThirtyFive("G23", [.. Against("nul", "JSON_VALUE(c.\"DOC\", '$.n')").Where(s => s.Contains("<", StringComparison.Ordinal) || s.Contains(">", StringComparison.Ordinal))],
                [CosmosServiceTarget.Emulator], w => w.Contains("\\u0000", StringComparison.Ordinal), Planted(G23), containers: [nul]);
        }

        /// <summary>
        /// G24 (3B, its plant b06's): a pair of numbers two doubles' readings compare placed by the numbers' exact values. Over
        /// spec §1 item 4's witness, two paths holding 2^53 + 1 and 2^53, each held by its value, the equality of their
        /// <c>DOUBLE</c> readings is then proven, where as built it is not; and judged on the document holding both, the form
        /// S proves keeps it on Azure where Calcite, comparing their doubles, keeps it too, or drops it where Calcite keeps it:
        /// the witness line 35 judges by. A parameter's <c>DOUBLE</c> comparison over a path that may hold such points S
        /// declines, planted or not, spec §8.3 item 4's correctness fix; over a path declared within ±2^53 S proves it, and
        /// line 35 holds those forms, but planted it declines them, a fraction's exact value parting from its double, which
        /// sends nothing wrong. So line 35 cannot reach the plant through a parameter: it is caught on the witness itself.
        /// </summary>
        [Fact]
        public void G24_ADoubleClaimPlacedByExactValueIsFoundOnItsWitness()
        {
            var (x, y) = (P("x"), P("y"));
            var equal = Cmp(Typed(x, "DOUBLE"), PredicateAtom.Equal, Typed(y, "DOUBLE"));
            var points = PathValues.Meet(PathValues.OfKinds(ValueSet.Of(JsonValues.IntegerType)), PathValues.OneOf(ValueSet.Of(JsonValues.Of(9007199254740993m), JsonValues.Of(9007199254740992m))));
            var byValue = Measured with { WholeReadings = [(CosmosAnswer.Numeric, "value"), (CosmosAnswer.NumericPointedAsDouble, "value")] };
            var document = new J.Obj(new(StringComparer.Ordinal) { ["x"] = new J.Num(9007199254740993m), ["y"] = new J.Num(9007199254740992m) });
            foreach (var planted in new[] { false, true })
            {
                var theory = RenderingTheory.Define(planted ? G24(byValue) : byValue);
                using var bundle = theory.Open(RenderingSet.Production);
                var e = bundle.Write(equal);
                bundle.Import(Source, x, points, JsonValues.AllBands);
                bundle.Import(Source, y, points, JsonValues.AllBands);
                bundle.Generate(e);
                bundle.RunGenerate(RenderingBundle.WidthOf([equal])).Should().Be(Disciplined);
                var best = bundle.ReadBest(e).Best;
                if (planted == false)
                {
                    best.Should().BeNull("as built, the doubles' equality is not proven over the two points");
                    continue;
                }

                best.Should().NotBeNull("planted, S proves it");
                var tally = new RenderingSoundnessTests.Tally();
                tally.Judge(RenderingSoundnessTests.Tally.Calcite(equal, document, new World(24)), equal, best!, Verdict.Equal, RenderPosition.Pos, document, [RenderingTarget.Azure], "G24");
                TestContext.Current.TestOutputHelper?.WriteLine($"{best!.Text}: {string.Join(" | ", tally.Witnesses)}");
                tally.Witnesses.Should().ContainSingle("the witness: Calcite's doubles are equal, Azure's integers are not");
            }
        }

        /// <summary>
        /// G25 (3B): <c>OnPair</c> reading no column's compile failure, a <c>VARIANT</c> ordering's among them. The two-path
        /// <c>VARIANT</c> ordering, which raises on every cell as built and is never proven, then reads no raise where a side
        /// is null or absent, where the service's comparison keeps nothing as Calcite's null does, and over paths holding
        /// nothing else its bare form is proven (review S7), which the pair tests' check finds
        /// (<c>RenderingPairTests.ATwoPathVariantOrderingRaisesOnEveryCellAndIsNeverProven</c>); a parameter's
        /// <c>VARIANT</c> comparison forms no pair, its reading having no kind, so no form binds its slot planted or not,
        /// which line 35 holds.
        /// </summary>
        [Fact]
        public void G25_APairReadingNoColumnsCompileFailureIsFoundByThePairTests()
        {
            var planted = RenderingTheory.Define(G25(Measured));
            var absent = PathValues.OfKinds(ValueSet.Of(JsonValues.NullType, PathValues.AbsentKind));
            foreach (var op in new[] { PredicateAtom.Less, PredicateAtom.Greater })
            {
                var variant = new SqlPredicate.Compare(op, new SqlValue.Raw(LabelPath) { Column = "VARIANT" }, new SqlValue.Raw(KindPath) { Column = "VARIANT" });
                foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator })
                {
                    RenderingPairTests.Generate(variant, set, absent, JsonValues.AllBands).Answer.Kind.Should().NotBe(RenderingVerdictKind.Proven, $"{op} as built under {set}");
                    RenderingPairTests.Generate(variant, set, absent, JsonValues.AllBands, planted).Answer.Kind.Should().Be(RenderingVerdictKind.Proven, $"{op} planted under {set}");
                }
            }

            string[] sql = ["SELECT c.\"id\" FROM products AS c WHERE c.\"$.category\" < ?", "SELECT c.\"id\" FROM products AS c WHERE c.\"$.category\" = ?"];
            var tally = RenderingSoundnessTests.Parameterised(sql, Planted(G25), targets: [CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator]);
            (tally.Declined, tally.Witnesses.Count).Should().Be((4, 0), "a VARIANT parameter's comparison binds no slot, planted too");
        }

        /// <summary>G19's plant: a pair's parameter place narrowed to one value of its kinds, and null, before its cells are cut.</summary>
        internal static RenderingDefinition G19(RenderingDefinition definition) => Narrowed(definition, right =>
            PathValues.Meet(right, PathValues.OneOf(ValueSet.Of(OneOf(right), JsonValues.NullValue))));

        /// <summary>G22's plant: a pair's parameter place without its null, before its cells are cut.</summary>
        internal static RenderingDefinition G22(RenderingDefinition definition) => Narrowed(definition, right =>
            PathValues.Meet(right, PathValues.OfKinds(ValueSet.From(right.Kinds.Where(k => k != JsonValues.NullType)))));

        /// <summary>A pair's parameter side changed before the pair's cells are cut: what the gate then judges the pair over.</summary>
        static RenderingDefinition Narrowed(RenderingDefinition definition, Func<PathValues, PathValues> narrowed) => definition with
        {
            Split = (spelling, values, chars, cuts) => definition.Split(spelling,
                PlaceSpellings.Sides(spelling) is (_, var right) && PlaceSpellings.ParameterOf(right) is not null && values.Pair is { } pair
                    ? values with { Pair = pair with { Right = narrowed(pair.Right) } } : values,
                chars, cuts),
        };

        /// <summary>One value a place's kinds hold: a string, an integer, a fraction or a boolean.</summary>
        static string OneOf(PathValues place) =>
            place.Kinds.Contains(JsonValues.StringType) ? JsonValues.Of("x") : place.Kinds.Contains(JsonValues.IntegerType) ? JsonValues.Of(0m)
            : place.Kinds.Contains(JsonValues.FractionType) ? JsonValues.Of(0.5m) : JsonValues.Of(true);

        /// <summary>G23's plant: each comparator whose spelling keeps a test keeping every ordering too.</summary>
        internal static RenderingDefinition G23(RenderingDefinition definition) => definition with
        {
            Keeps = [.. definition.Keeps, .. definition.Keeps.Select(k => k.Comparator).Distinct()
                .SelectMany(c => new[] { CosmosServiceTest.Less, CosmosServiceTest.LessOrEqual, CosmosServiceTest.Greater, CosmosServiceTest.GreaterOrEqual }.Select(t => (c, t)))],
        };

        /// <summary>G25's plant: a pair's cells read with no column's answer that the test fails to compile, beside no literal.</summary>
        internal static RenderingDefinition G25(RenderingDefinition definition) => definition with
        {
            Pair = (atom, columns, vector, readings) => definition.Pair(atom, columns.Entries
                .Where(e => (e.Key.Operand == CosmosValueClass.None && e.Value is { Whole: Truths.Raises, Compared: Truths.None }) == false)
                .Aggregate(RawTruths.Empty, (all, e) => RawTruths.Union.Merge(all, RawTruths.Of(e.Key, e.Value))), vector, readings),
        };

        /// <summary>G2's graph: a planted template proposing, beside each template's form, that form with its null guard dropped, over a definition given.</summary>
        static RenderingGraph Unguarding(Func<RenderingDefinition, RenderingDefinition>? define = null) => Planted(define, theory =>
            theory.Graph.Rulesets.Single(r => r.Name == "spell").DefineRule("planted: a template's form with its null guard dropped", r =>
            {
                var (e, p, a, pos) = r.Vars<Pred, JPath, PredicateAtom, RenderPosition>("e", "p", "a", "pos");
                var (t, n, sh) = r.Vars<TemplateId, string, string>("t", "n", "sh");
                var rr = r.Var<ReadingTable>("rr");
                r.When(theory.At.Of(e, pos), theory.Ir.Atom.Of(e, p, a), n.Is(theory.Spelling.Of(p)), theory.Template.Of(t, pos), sh.Is(Compute.Of(a, RenderingTemplates.ShapeOf)), theory.Fits.Of(t, sh),
                    rr.Is(theory.ReaderRows.Of()));
                r.Then(theory.Candidate.Of(e, pos, Compute.Of(t, pos, Compute.Of(a, rr, RenderingTemplates.Read), n, (id, q, x, y) => Unguard(RenderingTemplates.Spell(id, q, x, y)))));
            }));

        /// <summary>S's plants of M8 and M9: a boolean's <c>!=</c> and orderings with a string answered by its rendering.</summary>
        static RenderingDefinition ByRendering(RenderingDefinition definition) => RenderingGenerateMutationTests.Plants["M9"].Define(RenderingGenerateMutationTests.Plants["M8"].Define(definition));

        /// <summary>
        /// G24's plant (3B): a pair of numbers two doubles' readings compare placed by the numbers' exact values, as though
        /// Calcite compared them so, where it compares their doubles; <c>RenderingNumberTests</c> holds that it proves what the
        /// honest graph does not, and <see cref="G24_ADoubleClaimPlacedByExactValueIsFoundOnItsWitness"/> catches it.
        /// </summary>
        internal static RenderingDefinition G24(RenderingDefinition definition) => definition with
        {
            Pair = (atom, columns, vector, readings) =>
            {
                var real = CellOutcomes.Of(atom, columns, vector, readings);
                var cells = ValueSet.From(real.Cells.Select(c => c.Cell is PathCell.Pair { Order: int order, Doubled: int } pair && atom.LeftOrders.Contains(PredicateAtom.DoubleValue)
                    ? c with { Class = c.Class with { Calcite = atom.OnCell(pair with { Doubled = order }, columns, readings) } } : c));
                return real with { Cells = cells, Classes = ValueSet.From(cells.Select(c => c.Class)) };
            },
        };

        /// <summary>G3's mutation: the service's <c>!=</c> over a null answered false.</summary>
        static Func<ServiceForm, CellPartition, ServiceTable, LeafReads, OutcomeVector> NullUnequalIsFalse(Func<ServiceForm, CellPartition, ServiceTable, LeafReads, OutcomeVector> leaf) =>
            (form, cells, table, reads) => leaf(form, cells, table, reads) is var vector && form.Test == CosmosServiceTest.NotEqual
                ? vector with { Outcomes = [.. vector.Outcomes.Zip(cells.Cells, (o, cell) => cell is PathCell.Null ? o with { Outcomes = ServiceOutcomes.False } : o)] }
                : vector;

        static RenderingGraph Planted(Func<RenderingDefinition, RenderingDefinition>? define = null, Action<RenderingTheory>? rules = null) =>
            RenderingGenerateMutationTests.Graph(define ?? (d => d), rules ?? (_ => { }));

        static RenderingGenerateRun Planned(RenderingGraph graph, params string[] statements)
        {
            var run = RenderingGenerateMutationTests.Generated(graph, "gate fault", statements);
            run.Failures.Should().BeEmpty();
            return run.Generated!;
        }

        /// <summary>Source A over a run's generate bundles.</summary>
        static RenderingSoundnessTests.Tally SourceA(RenderingGenerateRun generated)
        {
            var tally = new RenderingSoundnessTests.Tally();
            RenderingSoundnessTests.Generated(tally, generated.Bundles, "gate fault");
            TestContext.Current.TestOutputHelper?.WriteLine($"{tally}: {string.Join(" | ", tally.Witnesses.Take(3))}");
            return tally;
        }

        /// <summary>
        /// Generate mode over roots in a bundle of a theory's own, every path imported as anything; each node's best at
        /// <c>Pos</c>, and source A over every agreement of every node at either position.
        /// </summary>
        static (Dictionary<SqlPredicate, ServiceForm?> Best, RenderingSoundnessTests.Tally Judged) Generated(RenderingTheory theory, params SqlPredicate[] roots)
        {
            using var bundle = theory.Open(RenderingCheckRun.AssertedSet);
            var nodes = roots.SelectMany(r => r.Subterms).Distinct().ToList();
            var terms = nodes.ToDictionary(n => n, n => bundle.Write(n));
            foreach (var path in roots.SelectMany(r => r.Paths).Distinct())
                bundle.Import(Source, path, PathValues.Anything, JsonValues.AllBands);
            foreach (var root in roots)
                bundle.Generate(terms[root]);
            bundle.RunGenerate(RenderingBundle.WidthOf(roots)).Should().Be(Disciplined);

            var forms = nodes
                .SelectMany(n => System.Enum.GetValues<RenderPosition>()
                    .SelectMany(pos => bundle.Agreements(terms[n], pos).Select(a => (n, pos, a.Form, a.Claim))))
                .ToList();
            var claim = RenderingCheckRun.Claimed(bundle, roots, ServiceForm.ConstantOf(true), [.. roots.Select(_ => (ServiceForm?)null)], [], null, null);
            var (tally, world) = (new RenderingSoundnessTests.Tally(), new World(8));
            foreach (var document in RenderingDocumentSampler.Sample(claim))
                foreach (var (n, pos, form, claimed) in forms)
                    tally.Judge(RenderingSoundnessTests.Tally.Calcite(n, document, world), n, form, claimed, pos, document, RenderingCheckRun.Targets, "generated");

            return (nodes.ToDictionary(n => n, n => bundle.Scope.TryGet(theory.BestExact.Of(terms[n], RenderPosition.Pos), out var b) ? b.Form : null), tally);
        }

        /// <summary>A form with every <c>NOT IS_NULL</c> member of a junction kept where it stands removed, under an even number of <c>NOT</c>s.</summary>
        static ServiceForm Unguard(ServiceForm form, bool positive = true) => form.Kind switch
        {
            ServiceFormKind.Not => ServiceForm.NotOf(Unguard(form.Members[0], !positive)),
            ServiceFormKind.And or ServiceFormKind.Or => form.Members.Where(m => (positive && form.Kind == ServiceFormKind.And && IsGuard(m)) == false).Select(m => Unguard(m, positive)).ToList() switch
            {
                [var one] => one,
                var rest => ServiceForm.JunctionOf(form.Test, rest),
            },
            _ => form,
        };

        static bool IsGuard(ServiceForm form) => form is { Kind: ServiceFormKind.Not, Members: [{ Kind: ServiceFormKind.Test, Test: CosmosServiceTest.IsNull }] };

    }

}
