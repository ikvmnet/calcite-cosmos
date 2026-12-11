using System;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using Xunit;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// Bugs planted in the predicate oracle, each of which <see cref="PopulationD"/> must catch within the trials a run of
    /// the suite pays for: what the checker is worth is what it finds when something is wrong.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Each plant is a variant of a rule, in a graph of its own.</b> A test makes a <see cref="JsonFactGenerations"/>
    /// no planner reads, defines the predicate rules there, and adds the faulty rule beside the right one — which for a
    /// rule that only adds facts is the same fault as replacing it — or schedules a faulty split in place of the guarded
    /// one, or hands the renderer the wrong stratum. Nothing else the suite runs sees the plant.
    /// </para>
    /// <para>
    /// The six of Stage 1's plan, and a seventh that only C5 sees: a union of two predicates, which is the trap a
    /// property of a context written as a property of a term becomes under congruence. An eighth is a declaration's
    /// rather than a rule's: the characters one kind's <c>pattern</c> states, read of every kind. Five more are the
    /// characters' own: a value's read narrower than it is — its surrogates, its characters outside ASCII below them,
    /// those the service trims, or U+0000 left out — and an arm's stated of its disjunction. And two are the
    /// theory's rules of a domain: its numbers read as bounding the path above their least, and a domain of one read as
    /// one value in every document without the path's presence. Another is <c>D0</c>'s: a declared path read as there.
    /// Two are the reduce's, which only the stronger check of a statement made FALSE sees: the gate without its guard, and
    /// a disjunction read as raising nowhere its left side raises nowhere. And three are the rows of the element a traversal
    /// yields, which only the raises question's check sees, beside a traversal: the element narrowed to a null alone, read
    /// through a reading no row measured of it, and a traversal written <c>WITH ORDINALITY</c> read as the measured form.
    /// </para>
    /// </remarks>
    public sealed class PlantedBugTests
    {

        /// <summary>The trials a plant must be caught within: a run of the suite's.</summary>
        const int Within = PredicateSoundnessTests.Trials;

        /// <summary>
        /// A rendering's preimage read as exact: an equality with text is decided TRUE where every value its path may
        /// hold is one the preimage admits. A number whose double is the text's is in the preimage, which reads no spelling,
        /// and need not render as the text: a stored 30 is in that of <c>'30.0'</c>, and the service returns it as
        /// <c>30</c>.
        /// </summary>
        /// <remarks>
        /// The facts graph's tables are read before the plant, not in its filter: building them builds a graph, which no
        /// filter may.
        /// </remarks>
        [Fact]
        public void ATooWidePreimageRowIsCaught()
        {
            var (rows, columns) = (FactsReadings.Rows, FactsReadings.Columns);
            Caught(Planted(rules =>
                rules.Decide.DefineRule("planted: an equality with text holds where the path holds only its preimage", r =>
                {
                    var (e, p, a, x) = r.Vars<Pred, JPath, PredicateAtom, PathValues>("e", "p", "a", "x");
                    r.When(rules.Atom.Of(e, p, a), x.Is(rules.Possible.Of(p)));
                    r.Where(a, x, (atom, values) => atom.Reader == PredicateAtom.TextReader && atom.Parameter == false && atom.Test is PredicateAtom.Equal or PredicateAtom.InTest
                        && values.IsPresent && values.Values is { Count: > 0 } held && atom.Kept(true, rows, columns) is var preimage && held.All(preimage.Admits));
                    r.Then(rules.AlwaysTrue.Of(e));
                })));
        }

        /// <summary>
        /// A disjunction that holds read as each of its arms holding: an arm's facts established from what only weakens
        /// it.
        /// </summary>
        [Fact]
        public void EstablishingFromAWeakeningIsCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: a disjunction that holds holds on both sides", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(rules.Holds.Of(e, true), e.Is(rules.Or.Of(a, b)));
                r.Then(rules.Holds.Of(a, true), rules.Holds.Of(b, true));
            })));

        /// <summary>
        /// Never-true read beneath a <c>NOT</c>: a comparison that is UNKNOWN on some row keeps none, and neither does its
        /// negation.
        /// </summary>
        [Fact]
        public void ReadingNeverTrueBeneathANotIsCaught() => Caught(Planted(rules =>
            rules.Decide.DefineRule("planted: not of what is never true is always true", r =>
            {
                var (e, a) = r.Vars<Pred, Pred>("e", "a");
                r.When(e.Is(rules.Not.Of(a)), rules.NeverTrue.Of(a));
                r.Then(rules.AlwaysTrue.Of(e));
            })));

        /// <summary>
        /// The split over a junction's arms without its <c>holds</c> guard: every disjunction a context holds a term of
        /// splits, whether or not it holds, and what all its arms prove is lifted into a context that never assumed it.
        /// </summary>
        [Fact]
        public void ADisjunctSplitWithoutItsGuardIsCaught() => Caught(Planted(rules =>
        {
            var unguarded = rules.Graph.DefineSplit("planted: which arm decides any junction", s =>
            {
                var (o, t, n) = s.Vars<Pred, bool, ValueSet<long>>("o", "t", "n");
                s.When(n.Is(rules.Arms.Of(o, t)));
                var i = s.Cases("i", n);
                s.Key(o, t);
                s.Assume(rules.Chosen.Of(o, t, i));
            });
            rules.ScheduleWith(unguarded);
        }));

        /// <summary>
        /// An axiom row that contradicts the measurement: the text accessor's null test read as FALSE of an object and an
        /// array, which <c>JSON_VALUE</c> answers SQL null for — root cause A of the soundness review, as a row of the
        /// table, in both of the directions a row is read.
        /// </summary>
        [Fact]
        public void AContradictingAxiomRowIsCaught() => Caught(Planted(rules =>
        {
            rules.Establish.DefineRule("planted: a text null test that holds says the path holds no structure", r =>
            {
                var (e, p, a) = r.Vars<Pred, JPath, PredicateAtom>("e", "p", "a");
                r.When(rules.Holds.Of(e, true), rules.Atom.Of(e, p, a));
                r.Where(a, atom => atom.Reader == PredicateAtom.TextReader && atom.Test == PredicateAtom.NullTest);
                r.Then(rules.Json.Types.Of(p).Is(ValueSet.Of(NullType)));
            });
            rules.Decide.DefineRule("planted: a text null test over a present path that is no null is false", r =>
            {
                var (e, p, a, x) = r.Vars<Pred, JPath, PredicateAtom, PathValues>("e", "p", "a", "x");
                r.When(rules.Atom.Of(e, p, a), x.Is(rules.Possible.Of(p)));
                r.Where(a, x, (atom, values) => atom.Reader == PredicateAtom.TextReader && atom.Test == PredicateAtom.NullTest
                    && values.IsPresent && values.Kinds.Contains(NullType) == false);
                r.Then(rules.AlwaysFalse.Of(e));
            });
        }));

        /// <summary>
        /// A stratum that hands a conjunct its own facts to render from: #117's self-certification, in the strata loop
        /// rather than in a rule.
        /// </summary>
        [Fact]
        public void AStratumAdmittingAConjunctWithItsOwnFactsIsCaught()
        {
            var generations = new JsonFactGenerations(CosmosReasoning.Rows);
            Caught(theory => new CosmosOracle(theory, generations) { RenderedFrom = (terms, stratum, conjunct) => terms.Child(stratum, new[] { conjunct }) });
        }

        /// <summary>
        /// A claim of a string's characters that one kind's branch makes, read as made of every kind: the shape of a
        /// discriminated union's pattern taken for the meet. What population D checks the characters a declared
        /// <c>pattern</c> states by.
        /// </summary>
        [Fact]
        public void AGuardedCharactersClaimReadOfEveryKindIsCaught()
        {
            var generations = new JsonFactGenerations(CosmosReasoning.Rows);
            Caught(theory => new CosmosOracle(new JsonFactTheory(theory.Rules.Select(rule =>
                rule.Head.Claim is JsonClaim.Characters ? JsonFactRule.Unconditional(rule.Head) : rule)), generations), "fact");
        }

        /// <summary>
        /// A value's characters read by the unit's high band alone, a supplementary character's surrogates left out: what a
        /// domain of an <c>enum</c>, a <c>const</c> or a filter's <c>=</c> and <c>IN</c> says of a path, stated narrower
        /// than the strings it names.
        /// </summary>
        [Fact]
        public void AValuesCharactersReadWithoutItsSurrogatesAreCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: a value's characters are its units from U+E000", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(rules.Json.Dom.Of(p)));
                r.Then(rules.Json.Chars.Of(p).Is(Compute.Of(d, domain => CharactersOf(domain).Remove(SurrogateBand))));
            })), "fact");

        /// <summary>
        /// A value's characters read without those outside ASCII below the surrogates: what a domain says of a path stated
        /// narrower than the strings it names, ß or the Kelvin sign read as ASCII, which would let a case mapping push.
        /// </summary>
        [Fact]
        public void AValuesCharactersReadAsAsciiBelowTheSurrogatesAreCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: a value's characters below U+D800 are ASCII", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(rules.Json.Dom.Of(p)));
                r.Then(rules.Json.Chars.Of(p).Is(Compute.Of(d, domain => CharactersOf(domain).Remove(NonAsciiBand))));
            })), "fact");

        /// <summary>
        /// A value's characters read without those the service trims: a tab or U+00A0 in a domain left out of what it says
        /// of a path, which would let a trim push.
        /// </summary>
        [Fact]
        public void AValuesCharactersReadWithoutWhatTheServiceTrimsAreCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: a value's characters are none the service trims", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(rules.Json.Dom.Of(p)));
                r.Then(rules.Json.Chars.Of(p).Is(Compute.Of(d, domain => CharactersOf(domain).Remove(TrimmedClass))));
            })), "fact");

        /// <summary>
        /// A value's characters read without U+0000: a domain holding one stated of a path as holding none, which would let
        /// a <c>REPLACE</c>, or a <c>LIKE</c> the service answers as a <c>CONTAINS</c>, push over a string they read only
        /// part of.
        /// </summary>
        [Fact]
        public void AValuesCharactersReadWithoutItsNulAreCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: a value's characters hold no U+0000", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(rules.Json.Dom.Of(p)));
                r.Then(rules.Json.Chars.Of(p).Is(Compute.Of(d, domain => CharactersOf(domain).Remove(NulClass))));
            })), "fact");

        /// <summary>
        /// A call's characters read off its first operand alone: a concatenation said to hold what its left side holds, as
        /// a C# conjunction of questions that stopped at the first would, which the theory's join over every operand does
        /// not.
        /// </summary>
        [Fact]
        public void ACallsCharactersReadOffItsFirstOperandAloneAreCaught() => Caught(Planted(rules =>
            rules.Characters.DefineRule("planted: a call holds what its first operand holds", r =>
            {
                var (v, a, t, x) = r.Vars<Val, Args, Args, Args>("v", "a", "t", "x");
                var (h, f, c) = r.Vars<Val, string, ValueSet<string>>("h", "f", "c");
                r.When(rules.Walk.Of(v, 0L, a), a.Is(rules.Ir.Operand.Of(h, t)), v.Is(rules.Ir.Call.Of(f, x)), c.Is(rules.ValueChars.Of(h)));
                r.Where(f, function => function is "||" or StringCalls.ConcatFunction or "CASE");
                r.Then(rules.ValueChars.Of(v).Is(c));
            })), "computed");

        /// <summary>
        /// An upper-case mapping read as keeping every class where it was: Java's full mapping takes U+FB13, from U+E000,
        /// to Armenian letters below U+D800, which a string from the high band then holds.
        /// </summary>
        [Fact]
        public void AnUpperCaseMappingReadAsKeepingItsClassesIsCaught() => Caught(Planted(rules =>
            rules.Characters.DefineRule("planted: an upper-case mapping holds what it maps", r =>
            {
                var (v, a, t) = r.Vars<Val, Args, Args>("v", "a", "t");
                var (h, c) = r.Vars<Val, ValueSet<string>>("h", "c");
                r.When(v.Is(rules.Ir.Call.Of("UPPER", a)), a.Is(rules.Ir.Operand.Of(h, t)), c.Is(rules.ValueChars.Of(h)));
                r.Then(rules.ValueChars.Of(v).Is(c));
            })), "computed");

        /// <summary>
        /// A domain's numbers read as bounding the path from above their least: the rule that bounds a path by its
        /// domain, off by the least member itself, which a document holding it refutes.
        /// </summary>
        [Fact]
        public void ADomainsBoundStricterThanItsLeastIsCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: a domain's numbers lie above its least", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(rules.Json.Dom.Of(p)));
                r.Where(d, x => NumbersOf(x) is not null);
                r.Then(rules.Json.Lo.Of(p).Is(Compute.Of(d, x => Bound.Above(NumbersOf(x)!.Value.Least))));
            })), "fact");

        /// <summary>
        /// A domain of one read as one value in every document, the presence left out: what a declared <c>const</c> on a
        /// property no <c>required</c> names says, read as a sort key that orders nothing and a partition key pinned.
        /// </summary>
        [Fact]
        public void AConstantWithoutItsPresenceIsCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: a path of one value holds it in every document", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(rules.Json.Dom.Of(p)));
                r.Where(d, x => x.Count == 1);
                r.Then(rules.Json.Constant.Of(p, Compute.Of(d, x => x[0])));
            })), "fact");

        /// <summary>
        /// What one arm of a disjunction that holds says of a path's characters, stated of the disjunction: a filter's
        /// <c>OR</c> narrowing the characters where it should widen them.
        /// </summary>
        /// <remarks>The facts graph's tables are read before the plant, as <see cref="ATooWidePreimageRowIsCaught"/> reads them.</remarks>
        [Fact]
        public void AnArmsCharactersStatedOfItsDisjunctionAreCaught()
        {
            var (rows, columns) = (FactsReadings.Rows, FactsReadings.Columns);
            Caught(Planted(rules =>
                rules.Establish.DefineRule("planted: a disjunction that holds holds its left arm's characters", r =>
                {
                    var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                    var (p, k) = r.Vars<JPath, PredicateAtom>("p", "k");
                    r.When(rules.Holds.Of(e, true), e.Is(rules.Or.Of(a, b)), rules.Atom.Of(a, p, k));
                    r.Where(k, atom => atom.Kept(true, rows, columns).Values is not null);
                    r.Then(rules.Json.Chars.Of(p).Is(Compute.Of(k, atom => CharactersOf(atom.Kept(true, rows, columns).Values!))));
                })), "fact");
        }

        /// <summary>
        /// A union of two predicates: a conjunction with an arm the context decides always true made one class with its
        /// other arm. Right of every row the context keeps, and wrong of the rows it does not — a property of the context
        /// written as one of the term, which only local validation over every declared document sees.
        /// </summary>
        [Fact]
        public void AUnionOfTwoPredicatesIsCaughtByLocalValidation() => Caught(Planted(rules =>
        {
            foreach (var left in new[] { true, false })
                rules.Decide.DefineRule($"planted: a conjunction whose {(left ? "left" : "right")} side is always true is its other side", r =>
                {
                    var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                    r.When(e.Is(rules.And.Of(a, b)), rules.AlwaysTrue.Of(left ? a : b));
                    r.Then(e.Is(left ? b : a));
                });
        }), "c5");

        /// <summary>
        /// <c>D0</c> stating that every path the declaration mentions is there: a <c>possible</c> row of
        /// <see cref="PathValues.AnythingThere"/> where its rule writes <see cref="PathValues.Anything"/>, which a document
        /// without an optional path refutes.
        /// </summary>
        [Fact]
        public void ADeclaredPathReadAsThereInD0IsCaught() => Caught(Planted(rules =>
            rules.Decide.DefineRule("planted: a path the declaration states a fact of is there", r =>
            {
                var p = r.Var<JPath>("p");
                r.When(rules.Declared.Of(p));
                r.Then(rules.Possible.Of(p).Is(PathValues.AnythingThere));
            })), "possible");

        /// <summary>
        /// The type test's rule with its atom read as <c>IS_DEFINED</c>'s beside its own: a type test taken for the path's
        /// presence, so that one FALSE says the path is absent, which a document holding another kind there refutes.
        /// </summary>
        [Fact]
        public void ATypeTestReadAsPresenceIsCaught() => Caught(Planted(rules =>
            rules.Analyse.DefineRule("planted: a type test is the atom of its path's presence", r =>
            {
                var (e, v, p) = r.Vars<Pred, Val, JPath>("e", "v", "p");
                var (t, k) = r.Vars<string, string>("t", "k");
                r.When(e.Is(rules.Ir.TypeTest.Of(t, v)), rules.Ir.Reads.Of(v, p, k));
                r.Then(rules.Atom.Of(e, p, Compute.Of(k, PredicateAtom.IsDefined)));
            })));

        /// <summary>
        /// The affix's rule with its pattern's leading <c>%</c> dropped beside its own: a suffix or an infix read as a
        /// prefix, so that <c>'%ikes'</c> is FALSE of a path holding <c>bikes</c>.
        /// </summary>
        [Fact]
        public void AnAffixReadWithoutItsLeadingWildcardIsCaught() => Caught(Planted(rules =>
            rules.Analyse.DefineRule("planted: an affix's pattern starts at its first character that is no %", r =>
            {
                var (e, v, p) = r.Vars<Pred, Val, JPath>("e", "v", "p");
                var (op, c, k) = r.Vars<string, string, string>("op", "c", "k");
                r.When(e.Is(rules.Ir.Affix.Of(op, v, c)), rules.Ir.Reads.Of(v, p, k));
                r.Where(c, pattern => pattern.StartsWith('%'));
                r.Then(rules.Atom.Of(e, p, Compute.Of(k, op, c, (reader, test, pattern) => PredicateAtom.Affix(reader, test, pattern.TrimStart('%')))));
            })));

        /// <summary>
        /// The gate without its guard: what a gated node gates assumed whether or not the WHERE raises, so that a
        /// statement whose conjuncts contradict the declaration is made FALSE where Calcite would fail on a document.
        /// </summary>
        [Fact]
        public void AGateThatAssumesWhereTheWhereMayRaiseIsCaught() => Caught(Planted(rules =>
            rules.Establish.DefineRule("planted: an assumption the WHERE gates holds", r =>
            {
                var (e, w) = r.Vars<Pred, Pred>("e", "w");
                r.When(rules.Gated.Of(e, w));
                r.Then(rules.Holds.Of(e, true));
            })), "reduce");

        /// <summary>
        /// A disjunction read as raising nowhere its left side raises nowhere: Calcite reads both sides of an
        /// <c>OR</c> whose left is not TRUE, so a raise on the right is the statement's.
        /// </summary>
        [Fact]
        public void ADisjunctionReadAsRaisingWhereItsLeftSideDoesIsCaught() => Caught(Planted(rules =>
            rules.RaiseRules.DefineRule("planted: a disjunction raises nowhere its left side raises nowhere", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(rules.Or.Of(a, b)), rules.NeverRaises.Of(a));
                r.Then(rules.NeverRaises.Of(e));
            })), "reduce");

        /// <summary>
        /// The element a <c>VARCHAR</c> traversal yields narrowed to a null alone, its row's kinds stated so
        /// (<c>yieldkinds("VARCHAR", "ARRAY")</c> a null): a cast of it then reads as never raising, which an element Calcite
        /// does not parse refutes.
        /// </summary>
        [Fact]
        public void AnElementATraversalYieldsNarrowedToANullAloneIsCaught() =>
            Caught(Seeded(CosmosReasoning.Rows.Calcite with { YieldKinds = [("VARCHAR", "ARRAY", NullType)] }), "raises");

        /// <summary>
        /// The element a <c>VARCHAR</c> traversal yields read, beside its text, as a raw value, a reading whose cast rows say
        /// a cast never raises (<c>Calcite.CastOfARawValueToText</c>), its row naming it (<c>yieldreads</c>): the row measured
        /// the element as the text alone, so a raw reading of it, compared or cast to text, is none Calcite was measured to
        /// give, and is said never to raise.
        /// </summary>
        [Fact]
        public void AnElementATraversalYieldsReadThroughAReadingNoRowMeasuredOfItIsCaught() =>
            Caught(Seeded(CosmosReasoning.Rows.Calcite with { YieldReads = [.. CosmosReasoning.Rows.Calcite.YieldReads, ("VARCHAR", "ARRAY", PredicateAtom.RawReader)] }), "raises");

        /// <summary>
        /// The element a <c>VARCHAR</c> traversal written <c>WITH ORDINALITY</c> yields given the measured form's kinds and
        /// reading, as rows of its own form: no row measured that form, which yields every element, an object's or an array's
        /// rendering among them, so a reading of it said never to raise is none Calcite was measured to give.
        /// </summary>
        [Fact]
        public void AnElementOfATraversalWithOrdinalityReadAsTheMeasuredFormsIsCaught() =>
            Caught(Seeded(CosmosReasoning.Rows.Calcite with
            {
                YieldKinds = [.. CosmosReasoning.Rows.Calcite.YieldKinds, .. CosmosReasoning.Rows.Calcite.YieldKinds.Select(y => (y.Type, y.Form + " WITH ORDINALITY", y.Kind))],
                YieldReads = [.. CosmosReasoning.Rows.Calcite.YieldReads, .. CosmosReasoning.Rows.Calcite.YieldReads.Select(y => (y.Type, y.Form + " WITH ORDINALITY", y.Reader))],
            }), "raises");

        /// <summary>
        /// The predicate rules of a graph of the test's own, seeded with Calcite's rows of its own beside the stored forms'.
        /// </summary>
        static Func<JsonFactTheory, CosmosOracle> Seeded(CalciteRows rows)
        {
            var generations = new JsonFactGenerations(CosmosReasoning.Rows with { Calcite = rows }, long.MaxValue);
            return theory => new CosmosOracle(theory, generations);
        }

        /// <summary>
        /// The predicate rules of a graph of the test's own, planted.
        /// </summary>
        static Func<JsonFactTheory, CosmosOracle> Planted(Action<PredicateRules> plant)
        {
            var generations = new JsonFactGenerations(CosmosReasoning.Rows, long.MaxValue);
            plant(PredicateRules.Of(generations.Current.Contexts));
            return theory => new CosmosOracle(theory, generations);
        }

        /// <summary>
        /// Runs the checker until it fails, and requires that it does within a run's trials — by the named check, where
        /// one is named.
        /// </summary>
        static void Caught(Func<JsonFactTheory, CosmosOracle> oracle, string? by = null)
        {
            var checker = new PopulationD(oracle);
            for (var trial = 0; trial < Within; trial++)
            {
                var report = checker.Run(PredicateSoundnessTests.Seed + trial);
                if (report.Failures.Count == 0 || by is not null && report.Failures.All(f => f.Check != by))
                    continue;

                var first = report.Failures.First(f => by is null || f.Check == by);
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"caught in trial {trial} of {Within}, by {string.Join(", ", report.Failures.Select(f => f.Check).Distinct())}: [{first.Check}] {first.Message}");
                return;
            }

            Assert.Fail($"the plant survived {Within} trials" + (by is null ? "" : $" of the {by} check"));
        }

    }

}
