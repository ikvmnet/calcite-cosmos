using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using Apache.Calcite.Cosmos.Facts.Rendering;

using Eggnog;

namespace Apache.Calcite.Cosmos.Facts.Saturation
{

    /// <summary>
    /// The rules of predicates over JSON documents, beside <see cref="JsonRules"/> in the same graph: what a filter that
    /// holds says of the paths it reads, and what the facts say of a filter. The terms and their analysis are
    /// <see cref="PredicateVocabulary"/>'s, which the rendering graph defines too; the rest is the facts graph's alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Predicates are terms, and nothing here is ever extracted.</b> Every constructor is unextractable, no rule
    /// unions two predicates or two values, and the only unions in the graph are <see cref="JsonRules"/>' path unions and
    /// the congruence they bring. What the host reads back is a value — a verdict, a fact about a path — never a term to
    /// execute. A rendering is the host's, and it is never in the graph.
    /// </para>
    /// <para>
    /// <b>Three rulesets, run as strata.</b> <see cref="Analyse"/> reads terms into atoms: the path a value reads and
    /// how, and the test made of it (<see cref="PredicateAtom"/>). <see cref="Establish"/> reads what a predicate that
    /// holds, or fails, says of its paths, and runs inside the theory's saturation and splits. <see cref="Decide"/> runs
    /// once those have settled, and states the verdicts: <see cref="AlwaysTrue"/>, <see cref="AlwaysFalse"/> and
    /// <see cref="NeverTrue"/>. The second and third are kept apart because UNKNOWN is not FALSE under <c>NOT</c>: a
    /// comparison over an absent path keeps no row, and neither does its negation.
    /// </para>
    /// <para>
    /// <b>A fourth asks of raises, apart from the verdicts.</b> <see cref="RaiseRules"/> runs only in a gated node, before
    /// anything is assumed (<see cref="Reduction"/>), and derives <see cref="NeverRaises"/>; <see cref="Establish"/>'s gate
    /// assumes what the node gates only where the WHERE never raises, so the node is contradictory only where no admitted
    /// document makes the WHERE TRUE and none makes it raise.
    /// </para>
    /// <para>
    /// <b>A verdict holds in every context beneath the one it was reached in.</b> Each condition a verdict rule reads
    /// only narrows as facts are added, so what holds of every document a context admits holds of every document a
    /// narrower one admits.
    /// </para>
    /// <para>
    /// <b>No rule names an operand shape.</b> What a comparison means on a stored value is <see cref="PredicateAtom"/>'s,
    /// in one place; the rules read atoms, and what a path may hold (<see cref="Possible"/>), and nothing finer.
    /// </para>
    /// </remarks>
    internal sealed class PredicateRules
    {

        static readonly ConditionalWeakTable<JsonRules, PredicateRules> Defined = new();

        /// <summary>The one type a string's characters speak of.</summary>
        static readonly ValueSet<string> Strings = ValueSet.Of(JsonValues.StringType);

        readonly PredicateWriter _writer;

        /// <summary>
        /// Returns the rules of predicates in a graph, defining them the first time they are asked for.
        /// </summary>
        /// <remarks>
        /// Defined after the graph's root is frozen, which a definition may be, and only where something asks: the oracle,
        /// and a question of a computed string's characters (<see cref="Characters"/>). Their rulesets run only in their
        /// own schedules, so a context the planner opens for itself pays nothing for them.
        /// </remarks>
        /// <param name="contexts">The graph and its rules of JSON.</param>
        /// <returns>The rules.</returns>
        public static PredicateRules Of(JsonContexts contexts) => Of(contexts.Rules);

        /// <inheritdoc cref="Of(JsonContexts)"/>
        /// <param name="json">The rules of JSON of the graph.</param>
        public static PredicateRules Of(JsonRules json)
        {
            lock (Defined)
            {
                if (Defined.TryGetValue(json, out var rules) == false)
                {
                    rules = new PredicateRules(json.Graph, json);
                    Defined.Add(json, rules);
                }

                return rules;
            }
        }

        PredicateRules(EGraph graph, JsonRules json)
        {
            Graph = graph;
            Json = json;
            Ir = new PredicateVocabulary(graph, json.Paths, json.Readings, parameterAtoms: true);

            var local = new TableOptions { Lift = false };
            var analysis = new TableOptions { Role = TableRole.Analysis };

            Holds = graph.DefineRelation<Pred, bool>("holds", local);
            Chosen = graph.DefineRelation<Pred, bool, long>("chosen", local);
            Arms = graph.DefineFunction<Pred, bool, ValueSet<long>>("arms", options: analysis);
            Arm = graph.DefineRelation<Pred, bool, long, Pred>("arm", analysis);
            Possible = graph.DefineFunction<JPath, PathValues>("possible", PathValues.Lattice, local);
            Declared = graph.DefineRelation<JPath>("declared", local);
            AlwaysTrue = graph.DefineRelation<Pred>("always true");
            AlwaysFalse = graph.DefineRelation<Pred>("always false");
            NeverTrue = graph.DefineRelation<Pred>("never true");
            Inexact = graph.DefineRelation<Pred>("inexact", analysis);

            // A value's characters: the facts graph's alone; the call terms they read are the vocabulary's.
            ValueChars = graph.DefineFunction<Val, ValueSet<string>>("value chars", ValueLattice.Intersect<string>());
            Walk = graph.DefineRelation<Val, long, Args>("walk", analysis);
            Drawn = graph.DefineFunction<Val, Args, ValueSet<string>>("drawn", ValueLattice.Intersect<string>());

            // The reduce's question: asserted by the gated nodes alone, settled before anything is assumed, never lifted.
            Gated = graph.DefineRelation<Pred, Pred>("gated", local);
            NeverRaises = graph.DefineRelation<Pred>("never raises", local);

            // Which predicates are never UNKNOWN, settled beside the raises: what a CASE's condition is where it is not TRUE.
            TwoValued = graph.DefineRelation<Pred>("two valued", local);
            _writer = new PredicateWriter(Ir, path => JsonFactEncoding.Path(path).ToTerm(json));

            Establish = graph.DefineRuleset("establish");
            Decide = graph.DefineRuleset("decide");
            Exactness = graph.DefineRuleset("exactness");
            Characters = graph.DefineRuleset("characters");
            RaiseRules = graph.DefineRuleset("raises");

            DefineEstablish();
            DefineSplit();
            DefineDecide();
            DefineExactness();
            DefineCharacters();
            DefineRaises();

            // A question of a value's characters is asked in a context made for it, which assumes nothing: it reads the
            // paths the value reads, as the rules of JSON derive them beneath the context, the value's own term, and
            // what each reading in it reads (the analysis), which the rules of characters join.
            CharacterSaturation = Schedule.Saturate(json.Json, json.JsonSchema, Analyse, Characters);

            ScheduleWith(ByArm);
        }

        /// <summary>
        /// Schedules the rules around a split over a junction's arms: <see cref="ByArm"/>, or, in a graph a checker owns, a
        /// variant of it planted to be caught.
        /// </summary>
        /// <param name="arms">The split over arms.</param>
        internal void ScheduleWith(SplitRule arms)
        {
            var json = Json;

            // A question pays for the rules of JSON, JSON Schema and what predicates establish on every iteration, and
            // for the verdicts once, after the facts have settled. Arms split before discriminators, two deep: a
            // disjunction spelled per kind lifts the kinds its arms name, and a discriminator then opens a case only for
            // each of those, where split together it opened one for every kind the declaration has. Within an arm both
            // may split again; within a discriminator's case only a discriminator, as JsonRules.QuerySaturation does.
            var settle = Schedule.Saturate(json.Json, json.JsonSchema, Analyse, Establish);
            var inArm = Schedule.Saturate(settle, Schedule.Split(arms, settle), Schedule.Split(json.QuerySplit, settle));
            var inDiscriminator = Schedule.Saturate(settle, Schedule.Split(json.QuerySplit, settle));
            QuerySaturation = Schedule.Saturate(settle, Schedule.Split(arms, inArm), Schedule.Split(json.QuerySplit, inDiscriminator));
            Saturation = Schedule.Sequence(QuerySaturation, Schedule.Saturate(Decide, Exactness));

            // A context that assumes nothing learns nothing a split could prove that its parent's split has not lifted:
            // it reads its new terms, the paths they mention, and the verdicts.
            Answer = Schedule.Sequence(Schedule.Saturate(json.Json, json.JsonSchema, Analyse), Schedule.Saturate(Decide, Exactness));

            // A gated node judges raises over what the declaration alone allows, before anything is assumed, then runs as
            // any node does, its gate assuming what the WHERE gates where the WHERE never raises. The raises ruleset never
            // runs again, so nothing assumed reaches what it derived.
            var unassumed = Schedule.Sequence(Answer, Schedule.Saturate(RaiseRules));
            Reduction = Schedule.Sequence(unassumed, Saturation);
        }

        public EGraph Graph { get; }

        /// <summary>Gets the rules of JSON the predicates read paths in.</summary>
        public JsonRules Json { get; }

        /// <summary>Gets the terms of a predicate and their analysis, which the rendering graph defines too.</summary>
        public PredicateVocabulary Ir { get; }

        public Constructor<Pred, Pred, Pred> And => Ir.And;
        public Constructor<Pred, Pred, Pred> Or => Ir.Or;
        public Constructor<Pred, Pred> Not => Ir.Not;
        public Relation<Pred, string> Point => Ir.Point;
        public Relation<Pred, JPath, PredicateAtom> Atom => Ir.Atom;
        public Ruleset Analyse => Ir.Analyse;

        /// <summary>
        /// The predicate takes this truth value on every row the context admits: TRUE for a conjunct the context assumes,
        /// FALSE beneath a negation that holds. Never lifted: it says what a case chose, not what every case proves.
        /// </summary>
        public Relation<Pred, bool> Holds { get; }

        /// <summary>The arm a case of <see cref="ByArm"/> chose for a junction taking a truth value.</summary>
        public Relation<Pred, bool, long> Chosen { get; }

        /// <summary>
        /// The arms of a junction that decide it at a truth value — a disjunction's at TRUE, a conjunction's at FALSE —
        /// numbered: stated by the host beside the term, flattened over its right-nesting.
        /// </summary>
        public Function<Pred, bool, ValueSet<long>> Arms { get; }

        /// <summary>One numbered arm of a junction.</summary>
        public Relation<Pred, bool, long, Pred> Arm { get; }

        /// <summary>
        /// What a path an atom reads, or <c>D0</c> declares, may hold, gathered from the theory's tables into one value.
        /// </summary>
        public Function<JPath, PathValues> Possible { get; }

        /// <summary>The paths a declaration mentions: defined in every graph, with rows only in its <c>D0</c>.</summary>
        public Relation<JPath> Declared { get; }

        /// <summary>
        /// Assume the first predicate where the WHERE, the second, raises on no row the context admits
        /// (<see cref="NeverRaises"/>). Asserted only by a gated node: the reduce's, of the WHERE itself, and the never-read
        /// arm's, of what the arm's question assumes. Never lifted.
        /// </summary>
        public Relation<Pred, Pred> Gated { get; }

        /// <summary>
        /// Calcite raises on no document the context admits, nor fails to compile: judged by <see cref="RaiseRules"/>
        /// before anything is assumed, read by the gate alone and by no verdict. Never lifted.
        /// </summary>
        public Relation<Pred> NeverRaises { get; }

        /// <summary>
        /// Calcite answers TRUE or FALSE, never UNKNOWN, on every document the context admits that it does not raise on:
        /// judged beside <see cref="NeverRaises"/>, before anything is assumed, and read by the rule that makes a
        /// <c>CASE</c>'s condition FALSE where it is not TRUE. Never lifted.
        /// </summary>
        public Relation<Pred> TwoValued { get; }

        /// <summary>The predicate is TRUE of every row the context admits.</summary>
        public Relation<Pred> AlwaysTrue { get; }

        /// <summary>The predicate is FALSE, never UNKNOWN, of every row the context admits.</summary>
        public Relation<Pred> AlwaysFalse { get; }

        /// <summary>The predicate is FALSE or UNKNOWN of every row the context admits: it keeps none.</summary>
        public Relation<Pred> NeverTrue { get; }

        /// <summary>
        /// The predicate holds an atom the facts graph reads otherwise than Calcite (<see cref="PredicateAtom.ReadExactly"/>):
        /// a stratum assuming it may say of the documents what is not so, and a statement's later rounds rest on none
        /// (<c>StatementTerms.ReadsExactly</c>). Of the terms and the root's rows alone, alike in every context.
        /// </summary>
        public Relation<Pred> Inexact { get; }

        /// <summary>
        /// If the value is a string, the classes its characters may be in: the theory's <c>chars</c>, said of a value
        /// rather than a path. A conjunction meets two, as it meets a path's.
        /// </summary>
        public Function<Val, ValueSet<string>> ValueChars { get; }

        /// <summary>The operands of a call, from a position on: an analysis of terms alone, which the rules walk.</summary>
        public Relation<Val, long, Args> Walk { get; }

        /// <summary>The classes a call's value draws from its operands from a point in them on.</summary>
        public Function<Val, Args, ValueSet<string>> Drawn { get; }

        /// <summary>What a value's characters are: of a reading, a literal, and a call of a function the theory reads.</summary>
        public Ruleset Characters { get; }

        /// <summary>
        /// What a context made for a question of a value's characters runs: the rules of JSON and of JSON Schema over
        /// the paths it reads, the analysis of what each reading in it reads, and the rules of characters.
        /// </summary>
        public Schedule CharacterSaturation { get; }

        /// <summary>What a predicate that takes a truth value says of the paths it reads.</summary>
        public Ruleset Establish { get; }

        /// <summary>What the facts say of a predicate: one stratum, run after they settle.</summary>
        public Ruleset Decide { get; }

        /// <summary>Which predicates hold an atom read otherwise than Calcite reads it (<see cref="Inexact"/>), run beside <see cref="Decide"/>.</summary>
        public Ruleset Exactness { get; }

        /// <summary>
        /// Which predicates raise on nothing the context admits (<see cref="NeverRaises"/>): an atom by the cells of every
        /// state its path may hold, and each connective whose operands all never raise. Run only in
        /// <see cref="Reduction"/>'s unassumed stage, never in a split.
        /// </summary>
        public Ruleset RaiseRules { get; }

        /// <summary>The split over the arms of a junction that takes the truth value its arms decide.</summary>
        public SplitRule ByArm { get; private set; } = null!;

        /// <summary>
        /// The rules of JSON, of JSON Schema, of analysis and of what predicates establish, saturated, with the theory's
        /// split on relevant discriminators and this split over arms, two deep.
        /// </summary>
        public Schedule QuerySaturation { get; private set; } = null!;

        /// <summary><see cref="QuerySaturation"/>, then the verdicts to saturation.</summary>
        public Schedule Saturation { get; private set; } = null!;

        /// <summary>
        /// What a context that assumes nothing runs: the rules of JSON, of JSON Schema and of analysis over its new
        /// terms, without a split, then the verdicts. A question asked of a frozen context is answered in one.
        /// </summary>
        public Schedule Answer { get; private set; } = null!;

        /// <summary>
        /// What a gated node runs: <see cref="Answer"/> and <see cref="RaiseRules"/> before anything is assumed, then
        /// <see cref="Saturation"/>, whose gate assumes what the WHERE gates where the WHERE never raises. Contradictory only
        /// where the declaration admits no document, or the gate fired and what it assumed contradicts the declaration.
        /// </summary>
        public Schedule Reduction { get; private set; } = null!;

        void DefineEstablish()
        {
            var json = Json;

            // The gate: what a gated node assumes holds only where the WHERE raises on no row, which the unassumed stage
            // settled (Reduction); every other node asserts no gated row, so the rule is silent there.
            Establish.DefineRule("an assumption the WHERE gates holds where the WHERE raises on no row", r =>
            {
                var (e, w) = r.Vars<Pred, Pred>("e", "w");
                r.When(Gated.Of(e, w), NeverRaises.Of(w));
                r.Then(Holds.Of(e, true));
            });

            Establish.DefineRule("a conjunction that holds holds on both sides", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(Holds.Of(e, true), e.Is(And.Of(a, b)));
                r.Then(Holds.Of(a, true), Holds.Of(b, true));
            });
            Establish.DefineRule("a disjunction that fails fails on both sides", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(Holds.Of(e, false), e.Is(Or.Of(a, b)));
                r.Then(Holds.Of(a, false), Holds.Of(b, false));
            });
            Establish.DefineRule("a negation takes the other truth value of its operand", r =>
            {
                var (e, a) = r.Vars<Pred, Pred>("e", "a");
                var t = r.Var<bool>("t");
                r.When(Holds.Of(e, t), e.Is(Not.Of(a)));
                r.Then(Holds.Of(a, Compute.Of(t, x => x == false)));
            });
            Establish.DefineRule("the chosen arm takes the junction's truth value", r =>
            {
                var (o, b) = r.Vars<Pred, Pred>("o", "b");
                var (t, i) = r.Vars<bool, long>("t", "i");
                r.When(Chosen.Of(o, t, i), Arm.Of(o, t, i, b));
                r.Then(Holds.Of(b, t));
            });
            Establish.DefineRule("a predicate is not both true and false of a row", r =>
            {
                var e = r.Var<Pred>("e");
                r.When(Holds.Of(e, true), Holds.Of(e, false));
                r.Then(Graph.Contradiction.Of());
            });

            // A truth value is what it says: FALSE assumed is no row; and UNKNOWN is neither true nor false.
            Establish.DefineRule("a truth value holds as nothing but itself", r =>
            {
                var (e, s) = r.Vars<Pred, string>("e", "s");
                var t = r.Var<bool>("t");
                r.When(Holds.Of(e, t), e.Is(Ir.Truth.Of(s)));
                r.Where(s, t, (name, truth) => name != (truth ? "true" : "false"));
                r.Then(Graph.Contradiction.Of());
            });
            Establish.DefineRule("TRUE and FALSE hold as themselves", r =>
            {
                var (e, s) = r.Vars<Pred, string>("e", "s");
                r.When(e.Is(Ir.Truth.Of(s)));
                r.Where(s, name => name is "true" or "false");
                r.Then(Holds.Of(e, Compute.Of(s, name => name == "true")));
            });

            // A CASE takes its THEN's truth value where its condition is TRUE, and its ELSE's where it is FALSE or UNKNOWN
            // (Calcite.TruthTestsAreCases reads a truth test so). So where it takes a value its THEN does not, its
            // condition is not TRUE, which a two-valued condition (TwoValued, the unassumed stage's) makes FALSE; and where
            // its ELSE does not, its condition is TRUE.
            Establish.DefineRule("a CASE whose condition holds true takes its THEN's truth value", r =>
            {
                var (e, c, t, f) = r.Vars<Pred, Pred, Pred, Pred>("e", "c", "t", "f");
                var x = r.Var<bool>("x");
                r.When(Holds.Of(e, x), e.Is(Ir.Case.Of(c, t, f)), Holds.Of(c, true));
                r.Then(Holds.Of(t, x));
            });
            Establish.DefineRule("a CASE whose condition holds false takes its ELSE's truth value", r =>
            {
                var (e, c, t, f) = r.Vars<Pred, Pred, Pred, Pred>("e", "c", "t", "f");
                var x = r.Var<bool>("x");
                r.When(Holds.Of(e, x), e.Is(Ir.Case.Of(c, t, f)), Holds.Of(c, false));
                r.Then(Holds.Of(f, x));
            });
            Establish.DefineRule("a CASE taking another truth value than its THEN has a two-valued condition false", r =>
            {
                var (e, c, t, f) = r.Vars<Pred, Pred, Pred, Pred>("e", "c", "t", "f");
                var (x, y) = r.Vars<bool, bool>("x", "y");
                r.When(Holds.Of(e, x), e.Is(Ir.Case.Of(c, t, f)), Holds.Of(t, y), TwoValued.Of(c));
                r.Where(x, y, (taken, then) => taken != then);
                r.Then(Holds.Of(c, false));
            });
            Establish.DefineRule("a CASE taking another truth value than its ELSE has its condition true", r =>
            {
                var (e, c, t, f) = r.Vars<Pred, Pred, Pred, Pred>("e", "c", "t", "f");
                var (x, y) = r.Vars<bool, bool>("x", "y");
                r.When(Holds.Of(e, x), e.Is(Ir.Case.Of(c, t, f)), Holds.Of(f, y));
                r.Where(x, y, (taken, otherwise) => taken != otherwise);
                r.Then(Holds.Of(c, true));
            });

            // What an atom taking a truth value says of the path it reads: what PredicateAtom.Kept says every such row
            // holds there, and no more, each reading read by its rows and a cast of a raw value by its column's answer
            // (rawunion). A comparison's own rendering preimage is the most it states, so it never states what would make
            // itself exact.
            Establish.DefineRule("an atom that takes a truth value only where its path is there says it is there", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).IsPresent);
                r.Then(json.Present.Of(p));
            });
            Establish.DefineRule("an atom that takes a truth value says what types its path may hold", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Types.Count < JsonValues.AllTypes.Count);
                r.Then(json.Types.Of(p).Is(Compute.Of(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Types)));
            });
            Establish.DefineRule("an atom that takes a truth value says what values its path may hold", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Values is not null);
                r.Then(json.Dom.Of(p).Is(Compute.Of(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Values!)));
            });
            // A preimage's cases are met with the types its path may hold before they are joined (PredicateAtom.Kept), so a
            // number's window beside a declared string leaves the string's value rather than any string.
            Establish.DefineRule("an atom that takes a truth value says what values its path may hold among the types it may hold", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                var c = r.Var<(ReadingTable, RawTruths)>("c");
                var y = r.Var<ValueSet<string>>("y");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()),
                    c.Is(Compute.Of(w, u, (table, columns) => (table, columns))), y.Is(json.Types.Of(p)));
                r.Where(a, t, c, y, (atom, truth, read, types) => atom.Kept(truth, read.Item1, read.Item2, types).Values is not null);
                r.Then(json.Dom.Of(p).Is(Compute.Of(a, t, c, y, (atom, truth, read, types) => atom.Kept(truth, read.Item1, read.Item2, types).Values!)));
            });
            // A string's characters are a fact of the strings alone, so the preimage's strings say them whatever else it keeps.
            Establish.DefineRule("an atom that takes a truth value says what characters its path's strings may hold", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns, Strings).Values is not null);
                r.Then(json.Chars.Of(p).Is(Compute.Of(a, t, w, u, (atom, truth, table, columns) => JsonValues.CharactersOf(atom.Kept(truth, table, columns, Strings).Values!))));
            });
            Establish.DefineRule("an atom that takes a truth value says how small a number its path may hold", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Lower is not null);
                r.Then(json.Lo.Of(p).Is(Compute.Of(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Lower!.Value)));
            });
            Establish.DefineRule("an atom that takes a truth value says how large a number its path may hold", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Upper is not null);
                r.Then(json.Hi.Of(p).Is(Compute.Of(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns).Upper!.Value)));
            });
            Establish.DefineRule("an atom that takes a truth value says which of its points its path does not hold", r =>
            {
                var (e, p, a, t) = r.Vars<Pred, JPath, PredicateAtom, bool>("e", "p", "a", "t");
                var v = r.Var<string>("v");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                var k = r.Var<PathValues>("k");
                r.When(Holds.Of(e, t), Atom.Of(e, p, a), Point.Of(e, v), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()),
                    k.Is(Compute.Of(a, t, w, u, (atom, truth, table, columns) => atom.Kept(truth, table, columns))));
                r.Where(k, v, (kept, point) => kept.Excluded.Contains(point));
                r.Then(json.Ne.Of(p, v));
            });

            // A rule of JSON the theory's own rules leave out, because nothing the planner states needed it: a domain
            // stated beside narrower types keeps its members of those types. A preimage meets a declared type here. Read
            // for the paths an atom reads, which are where a predicate states a domain, and not for every path the
            // declaration speaks of, which a rule defined after it was frozen would otherwise read again in every context.
            Establish.DefineRule("a domain an atom's path holds keeps only values of a type the path may hold", r =>
            {
                var (e, p, a) = r.Vars<Pred, JPath, PredicateAtom>("e", "p", "a");
                var (d, t) = r.Vars<ValueSet<string>, ValueSet<string>>("d", "t");
                r.When(Atom.Of(e, p, a), d.Is(json.Dom.Of(p)), t.Is(json.Types.Of(p)));
                r.Where(d, t, (domain, types) => domain.Any(v => types.Contains(JsonValues.TypeOf(v)) == false));
                r.Then(json.Dom.Of(p).Is(Compute.Of(d, t, (domain, types) => domain.Where(v => types.Contains(JsonValues.TypeOf(v))))));
            });
        }

        /// <summary>
        /// One case per arm of a junction taking the truth value its arms decide: a disjunction that holds holds by some
        /// arm, and a conjunction that fails fails by some arm, so the cases cover the context. What every case proves
        /// is lifted, and an arm the facts contradict drops out of the lift.
        /// </summary>
        void DefineSplit()
        {
            ByArm = Graph.DefineSplit("which arm decides the junction", s =>
            {
                var (o, t, n) = s.Vars<Pred, bool, ValueSet<long>>("o", "t", "n");
                s.When(Holds.Of(o, t), n.Is(Arms.Of(o, t)));
                var i = s.Cases("i", n);
                s.Key(o, t);
                s.Assume(Chosen.Of(o, t, i));
            });
        }

        /// <summary>
        /// What a value's characters are, as a path's are (<see cref="JsonRules.Chars"/>): the text and the raw value
        /// of a path hold the path's where they read the path (<see cref="PredicateVocabulary.Reads"/>, of an element
        /// where the readings an index reads as of a path name it), through its column too, as does its cast to text
        /// where the path holds a kind the cast's row names (<see cref="JsonRules.CastsToText"/>); a literal its own;
        /// and a call what it draws from its operands, by the rows of <see cref="StringCalls"/> the root holds
        /// (<see cref="JsonRules.CallDraws"/>, <see cref="JsonRules.CallMaps"/>). A parameter, a reading no rule here
        /// reads (<c>JSON_QUERY</c>, and a <c>RETURNING</c> of a type that is not a character type) and a call of a
        /// function no row names hold anything: nothing is stated of them.
        /// </summary>
        /// <remarks>
        /// A call's operands are walked from the first, so that each is known by its position, and drawn from the last: what
        /// a call draws from an operand on is the image of that operand's classes, where its function's row names the
        /// operand or every one, beside what it draws from the operands after it, and what it draws from the rest alone where
        /// the row names neither. Every row only narrows, as the characters of what is read narrow, so the run terminates
        /// over the terms it was given.
        /// </remarks>
        void DefineCharacters()
        {
            var json = Json;
            var ir = Ir;

            // The text and the raw value hold their path's characters where they read their path as they access it
            // (reads): of a path holding an element, where the readings an index reads as of a path name them
            // (asofapath). One asofapath does not name reads the element reading, which no rule here reads, so nothing
            // is said of what it holds. JSON_QUERY and a RETURNING of a type that is not a character type read their
            // path too, but no rule here reads their characters.
            Characters.DefineRule("a reading of a path as text holds the path's characters", r =>
            {
                // The text of a number or a boolean is digits, signs and letters, which hold no class.
                var (v, p, c) = r.Vars<Val, JPath, ValueSet<string>>("v", "p", "c");
                r.When(v.Is(ir.Text.Of(p)), ir.Reads.Of(v, p, PredicateAtom.TextReader), c.Is(json.Chars.Of(p)));
                r.Then(ValueChars.Of(v).Is(c));
            });
            Characters.DefineRule("the value a path holds holds the path's characters", r =>
            {
                var (v, p, c) = r.Vars<Val, JPath, ValueSet<string>>("v", "p", "c");
                r.When(v.Is(ir.Raw.Of(p)), ir.Reads.Of(v, p, PredicateAtom.RawReader), c.Is(json.Chars.Of(p)));
                r.Then(ValueChars.Of(v).Is(c));
            });

            // A reading written apart, a field's, an item's, a cast's to ANY, is the value its reading is (h15b), where
            // it reads what its reading reads: of a path holding an element it reads the element reading, whatever its
            // reading reads.
            Characters.DefineRule("a reading written apart holds its reading's characters", r =>
            {
                var (v, w, p) = r.Vars<Val, Val, JPath>("v", "w", "p");
                var (f, k) = r.Vars<string, string>("f", "k");
                var c = r.Var<ValueSet<string>>("c");
                r.When(v.Is(ir.Apart.Of(f, w)), ir.Reads.Of(v, p, k), ir.Reads.Of(w, p, k), c.Is(ValueChars.Of(w)));
                r.Then(ValueChars.Of(v).Is(c));
            });

            // The value read through the column a loading that reads places names is the same value (rawtyped): what S's
            // computed places and the translator's bridge ask of a call over one. F's statements never write one.
            Characters.DefineRule("the value a path holds, read through its column, holds the path's characters", r =>
            {
                var (v, p, c) = r.Vars<Val, JPath, ValueSet<string>>("v", "p", "c");
                var (n, k) = r.Vars<string, string>("n", "k");
                r.When(v.Is(ir.RawIn.Of(p, n)), k.Is(Compute.Of(n, PredicateAtom.RawIn)), ir.Reads.Of(v, p, k), c.Is(json.Chars.Of(p)));
                r.Then(ValueChars.Of(v).Is(c));
            });

            // Which casts write a value as text, and of which kinds, are the root's rows (StringCalls.TextCasts): a scalar's
            // text holds its own characters, an object's the JSON of everything in it, which nothing here bounds.
            Characters.DefineRule("the cast to text of a scalar a path holds holds the path's characters", r =>
            {
                var (v, w, p) = r.Vars<Val, Val, JPath>("v", "w", "p");
                var (t, c, k, s) = r.Vars<string, ValueSet<string>, ValueSet<string>, ValueSet<string>>("t", "c", "k", "s");
                r.When(v.Is(ir.Cast.Of(t, w)), w.Is(ir.Raw.Of(p)), ir.Reads.Of(w, p, PredicateAtom.RawReader), s.Is(json.CastsToText.Of(t)),
                    c.Is(json.Chars.Of(p)), k.Is(json.Types.Of(p)));
                r.Where(Primitives.IsSubsetOf<string>().Of(k, s));
                r.Then(ValueChars.Of(v).Is(c));
            });
            Characters.DefineRule("the cast to text of a scalar a path holds, read through its column, holds the path's characters", r =>
            {
                var (v, w, p) = r.Vars<Val, Val, JPath>("v", "w", "p");
                var (t, c, k, s) = r.Vars<string, ValueSet<string>, ValueSet<string>, ValueSet<string>>("t", "c", "k", "s");
                var (n, rd) = r.Vars<string, string>("n", "rd");
                r.When(v.Is(ir.Cast.Of(t, w)), w.Is(ir.RawIn.Of(p, n)), rd.Is(Compute.Of(n, PredicateAtom.RawIn)), ir.Reads.Of(w, p, rd),
                    s.Is(json.CastsToText.Of(t)), c.Is(json.Chars.Of(p)), k.Is(json.Types.Of(p)));
                r.Where(Primitives.IsSubsetOf<string>().Of(k, s));
                r.Then(ValueChars.Of(v).Is(c));
            });
            Characters.DefineRule("a literal holds its own characters", r =>
            {
                var (v, s) = r.Vars<Val, string>("v", "s");
                r.When(v.Is(ir.Literal.Of(s)));
                r.Then(ValueChars.Of(v).Is(Compute.Of(s, value => JsonValues.CharactersOf(value))));
            });

            // The walk is the call's shape alone, an analysis of its terms; what it draws is the rows', joined below.
            Characters.DefineRule("a call walks its operands from the first", r =>
            {
                var (v, f, a) = r.Vars<Val, string, Args>("v", "f", "a");
                r.When(v.Is(ir.Call.Of(f, a)));
                r.Then(Walk.Of(v, 0L, a));
            });
            Characters.DefineRule("the walk steps past an operand", r =>
            {
                var (v, a, t) = r.Vars<Val, Args, Args>("v", "a", "t");
                var (i, h) = r.Vars<long, Val>("i", "h");
                r.When(Walk.Of(v, i, a), a.Is(ir.Operand.Of(h, t)));
                r.Then(Walk.Of(v, Primitives.Add.Of(i, 1L), t));
            });
            Characters.DefineRule("a call of a function a row names draws nothing past its last operand", r =>
            {
                var (v, a, x) = r.Vars<Val, Args, Args>("v", "a", "x");
                var (i, f) = r.Vars<long, string>("i", "f");
                var n = r.Var<ValueSet<long>>("n");
                r.When(Walk.Of(v, i, a), a.Is(ir.NoOperands.Of()), v.Is(ir.Call.Of(f, x)), n.Is(json.CallDraws.Of(f)));
                r.Then(Drawn.Of(v, a).Is(JsonValues.NoBand));
            });
            Characters.DefineRule("a call draws nothing from an operand its function's row names not, nor every one", r =>
            {
                var (v, a, t, x) = r.Vars<Val, Args, Args, Args>("v", "a", "t", "x");
                var (i, h, f, d) = r.Vars<long, Val, string, ValueSet<string>>("i", "h", "f", "d");
                var n = r.Var<ValueSet<long>>("n");
                r.When(Walk.Of(v, i, a), a.Is(ir.Operand.Of(h, t)), v.Is(ir.Call.Of(f, x)), d.Is(Drawn.Of(v, t)), n.Is(json.CallDraws.Of(f)));
                r.Where(Primitives.IsEmpty<long>().Of(Primitives.Intersect<long>().Of(n,
                    Primitives.Union<long>().Of(Primitives.Singleton<long>().Of(i), Primitives.Singleton<long>().Of(Rendering.FunctionKey.Every)))));
                r.Then(Drawn.Of(v, a).Is(d));
            });
            Characters.DefineRule("a call draws an operand its function's row names, as the function maps it", r =>
            {
                var (v, a, t, x) = r.Vars<Val, Args, Args, Args>("v", "a", "t", "x");
                var (i, h, f) = r.Vars<long, Val, string>("i", "h", "f");
                var (c, d) = r.Vars<ValueSet<string>, ValueSet<string>>("c", "d");
                var m = r.Var<ValueSet<JsonClassMap>>("m");
                var n = r.Var<ValueSet<long>>("n");
                r.When(Walk.Of(v, i, a), a.Is(ir.Operand.Of(h, t)), v.Is(ir.Call.Of(f, x)), c.Is(ValueChars.Of(h)), d.Is(Drawn.Of(v, t)), m.Is(json.CallMaps.Of(f)), n.Is(json.CallDraws.Of(f)));
                r.Where(Primitives.Contains<long>().Of(n, i));
                r.Then(Drawn.Of(v, a).Is(Compute.Of(c, m, d, StringCalls.Drawn)));
            });
            Characters.DefineRule("a call draws every operand of a function whose row names every one, as the function maps it", r =>
            {
                var (v, a, t, x) = r.Vars<Val, Args, Args, Args>("v", "a", "t", "x");
                var (i, h, f) = r.Vars<long, Val, string>("i", "h", "f");
                var (c, d) = r.Vars<ValueSet<string>, ValueSet<string>>("c", "d");
                var m = r.Var<ValueSet<JsonClassMap>>("m");
                var n = r.Var<ValueSet<long>>("n");
                r.When(Walk.Of(v, i, a), a.Is(ir.Operand.Of(h, t)), v.Is(ir.Call.Of(f, x)), c.Is(ValueChars.Of(h)), d.Is(Drawn.Of(v, t)), m.Is(json.CallMaps.Of(f)), n.Is(json.CallDraws.Of(f)));
                r.Where(Primitives.Contains<long>().Of(n, Rendering.FunctionKey.Every));
                r.Then(Drawn.Of(v, a).Is(Compute.Of(c, m, d, StringCalls.Drawn)));
            });
            Characters.DefineRule("a call holds what it draws from its operands", r =>
            {
                var (v, f, a) = r.Vars<Val, string, Args>("v", "f", "a");
                var d = r.Var<ValueSet<string>>("d");
                r.When(v.Is(ir.Call.Of(f, a)), d.Is(Drawn.Of(v, a)));
                r.Then(ValueChars.Of(v).Is(d));
            });
        }

        /// <summary>Builds a value's term, as every conjunct's values are built (<see cref="PredicateWriter.Value"/>).</summary>
        public ConstructorTerm<Val> Term(SqlValue value) => _writer.Value(value);

        void DefineDecide()
        {
            var json = Json;

            // What a path an atom reads may hold, as one value, so that a verdict reads one row. Each fact narrows it.
            Decide.DefineRule("a path an atom reads may hold what nothing has ruled out", r =>
            {
                var (e, p, a) = r.Vars<Pred, JPath, PredicateAtom>("e", "p", "a");
                r.When(Atom.Of(e, p, a));
                r.Then(Possible.Of(p).Is(PathValues.Anything));
            });
            Decide.DefineRule("a path that is there is not absent", r =>
            {
                var (p, x) = r.Vars<JPath, PathValues>("p", "x");
                r.When(x.Is(Possible.Of(p)), json.Present.Of(p));
                r.Then(Possible.Of(p).Is(PathValues.AnythingThere));
            });
            Decide.DefineRule("a path holds a value of a type it may hold", r =>
            {
                var (p, x, t) = r.Vars<JPath, PathValues, ValueSet<string>>("p", "x", "t");
                r.When(x.Is(Possible.Of(p)), t.Is(json.Types.Of(p)));
                r.Then(Possible.Of(p).Is(Compute.Of(t, PathValues.OfTypes)));
            });
            Decide.DefineRule("a path holds a value of its domain", r =>
            {
                var (p, x, d) = r.Vars<JPath, PathValues, ValueSet<string>>("p", "x", "d");
                r.When(x.Is(Possible.Of(p)), d.Is(json.Dom.Of(p)));
                r.Then(Possible.Of(p).Is(Compute.Of(d, PathValues.OneOf)));
            });
            Decide.DefineRule("a path does not hold a value it is unequal to", r =>
            {
                var (p, x, v) = r.Vars<JPath, PathValues, string>("p", "x", "v");
                r.When(x.Is(Possible.Of(p)), json.Ne.Of(p, v));
                r.Then(Possible.Of(p).Is(Compute.Of(v, PathValues.Not)));
            });
            Decide.DefineRule("a path holds no number below its lower bound", r =>
            {
                var (p, x, l) = r.Vars<JPath, PathValues, Bound>("p", "x", "l");
                r.When(x.Is(Possible.Of(p)), l.Is(json.Lo.Of(p)));
                r.Then(Possible.Of(p).Is(Compute.Of(l, PathValues.Above)));
            });
            Decide.DefineRule("a path holds no number above its upper bound", r =>
            {
                var (p, x, h) = r.Vars<JPath, PathValues, Bound>("p", "x", "h");
                r.When(x.Is(Possible.Of(p)), h.Is(json.Hi.Of(p)));
                r.Then(Possible.Of(p).Is(Compute.Of(h, PathValues.Below)));
            });

            // An atom's verdict, read off what its path may hold.
            Decide.DefineRule("an atom true of everything its path may hold is always true", r =>
            {
                var (e, p, a, x) = r.Vars<Pred, JPath, PredicateAtom, PathValues>("e", "p", "a", "x");
                var w = r.Var<ReadingTable>("w");
                r.When(Atom.Of(e, p, a), x.Is(Possible.Of(p)), w.Is(json.Readings.ReaderRows.Of()));
                r.Where(a, x, w, (atom, values, table) => atom.AlwaysTrue(values, table));
                r.Then(AlwaysTrue.Of(e));
            });
            Decide.DefineRule("an atom false of everything its path may hold is always false", r =>
            {
                var (e, p, a, x) = r.Vars<Pred, JPath, PredicateAtom, PathValues>("e", "p", "a", "x");
                var w = r.Var<ReadingTable>("w");
                r.When(Atom.Of(e, p, a), x.Is(Possible.Of(p)), w.Is(json.Readings.ReaderRows.Of()));
                r.Where(a, x, w, (atom, values, table) => atom.AlwaysFalse(values, table));
                r.Then(AlwaysFalse.Of(e));
            });
            Decide.DefineRule("an atom true of nothing its path may hold is never true", r =>
            {
                var (e, p, a, x) = r.Vars<Pred, JPath, PredicateAtom, PathValues>("e", "p", "a", "x");
                var w = r.Var<ReadingTable>("w");
                r.When(Atom.Of(e, p, a), x.Is(Possible.Of(p)), w.Is(json.Readings.ReaderRows.Of()));
                r.Where(a, x, w, (atom, values, table) => atom.NeverTrue(values, table));
                r.Then(NeverTrue.Of(e));
            });

            // What a context assumes it has decided, whatever its atoms can be said to mean: an opaque predicate, or an
            // equality of two numbers no atom calls equal across numeric types, holds on every row a context assuming it
            // admits. Read where the verdicts are, after the splits: what holds inside a case is the case's choice, and
            // is never lifted to be read here.
            Decide.DefineRule("a predicate that holds true of every row is always true", r =>
            {
                var e = r.Var<Pred>("e");
                r.When(Holds.Of(e, true));
                r.Then(AlwaysTrue.Of(e));
            });
            Decide.DefineRule("a predicate that holds false of every row is always false", r =>
            {
                var e = r.Var<Pred>("e");
                r.When(Holds.Of(e, false));
                r.Then(AlwaysFalse.Of(e));
            });

            // The connectives, in Kleene's logic. FALSE is never UNKNOWN, so what is always false is never true; the
            // converse does not hold, and nothing here reads NeverTrue beneath a NOT.
            Decide.DefineRule("what is always false is never true", r =>
            {
                var e = r.Var<Pred>("e");
                r.When(AlwaysFalse.Of(e));
                r.Then(NeverTrue.Of(e));
            });
            Decide.DefineRule("not of what is always false is always true", r =>
            {
                var (e, a) = r.Vars<Pred, Pred>("e", "a");
                r.When(e.Is(Not.Of(a)), AlwaysFalse.Of(a));
                r.Then(AlwaysTrue.Of(e));
            });
            Decide.DefineRule("not of what is always true is always false", r =>
            {
                var (e, a) = r.Vars<Pred, Pred>("e", "a");
                r.When(e.Is(Not.Of(a)), AlwaysTrue.Of(a));
                r.Then(AlwaysFalse.Of(e));
            });
            Decide.DefineRule("a conjunction of truths is true", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(And.Of(a, b)), AlwaysTrue.Of(a), AlwaysTrue.Of(b));
                r.Then(AlwaysTrue.Of(e));
            });
            Decide.DefineRule("a disjunction of what is never true is never true", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(Or.Of(a, b)), NeverTrue.Of(a), NeverTrue.Of(b));
                r.Then(NeverTrue.Of(e));
            });
            Decide.DefineRule("a disjunction of falsehoods is false", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(Or.Of(a, b)), AlwaysFalse.Of(a), AlwaysFalse.Of(b));
                r.Then(AlwaysFalse.Of(e));
            });

            foreach (var left in new[] { true, false })
            {
                var side = left ? "left" : "right";
                Decide.DefineRule($"a conjunction whose {side} side is never true is never true", r =>
                {
                    var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                    r.When(e.Is(And.Of(a, b)), NeverTrue.Of(left ? a : b));
                    r.Then(NeverTrue.Of(e));
                });
                Decide.DefineRule($"a conjunction whose {side} side is always false is always false", r =>
                {
                    var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                    r.When(e.Is(And.Of(a, b)), AlwaysFalse.Of(left ? a : b));
                    r.Then(AlwaysFalse.Of(e));
                });
                Decide.DefineRule($"a disjunction whose {side} side is always true is always true", r =>
                {
                    var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                    r.When(e.Is(Or.Of(a, b)), AlwaysTrue.Of(left ? a : b));
                    r.Then(AlwaysTrue.Of(e));
                });
            }
        }

        /// <summary>
        /// Defines which predicates the facts graph reads otherwise than Calcite (<see cref="Inexact"/>): one holding an atom
        /// whose reading the rows do not say it reads exactly beside its operand's class, and each connective holding one.
        /// What a stratum assuming a predicate knows of the documents it learns from the predicate's atoms alone
        /// (<see cref="DefineEstablish"/>), so a predicate holding none — a presence test, two readings compared, an opaque
        /// term, a call no reading reads — is read as exactly as the stratum above it.
        /// </summary>
        void DefineExactness()
        {
            Exactness.DefineRule("an atom the facts graph reads otherwise than Calcite is read inexactly", r =>
            {
                var (e, p, a) = r.Vars<Pred, JPath, PredicateAtom>("e", "p", "a");
                var x = r.Var<ValueSet<(string, CosmosValueClass)>>("x");
                r.When(Atom.Of(e, p, a), x.Is(Json.Readings.ReadsExactly.Of()));
                r.Where(a, x, (atom, exact) => atom.ReadExactly(exact) == false);
                r.Then(Inexact.Of(e));
            });

            foreach (var left in new[] { true, false })
            {
                var side = left ? "left" : "right";
                Exactness.DefineRule($"a conjunction whose {side} side is read inexactly is read inexactly", r =>
                {
                    var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                    r.When(e.Is(And.Of(a, b)), Inexact.Of(left ? a : b));
                    r.Then(Inexact.Of(e));
                });
                Exactness.DefineRule($"a disjunction whose {side} side is read inexactly is read inexactly", r =>
                {
                    var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                    r.When(e.Is(Or.Of(a, b)), Inexact.Of(left ? a : b));
                    r.Then(Inexact.Of(e));
                });
            }

            Exactness.DefineRule("a negation of what is read inexactly is read inexactly", r =>
            {
                var (e, a) = r.Vars<Pred, Pred>("e", "a");
                r.When(e.Is(Not.Of(a)), Inexact.Of(a));
                r.Then(Inexact.Of(e));
            });

            foreach (var (part, name) in new[] { (0, "condition"), (1, "THEN"), (2, "ELSE") })
                Exactness.DefineRule($"a CASE whose {name} is read inexactly is read inexactly", r =>
                {
                    var (e, c, t, f) = r.Vars<Pred, Pred, Pred, Pred>("e", "c", "t", "f");
                    r.When(e.Is(Ir.Case.Of(c, t, f)), Inexact.Of(part switch { 0 => c, 1 => t, _ => f }));
                    r.Then(Inexact.Of(e));
                });
        }

        /// <summary>
        /// Defines which predicates raise on nothing the context admits (<see cref="NeverRaises"/>), bottom-up: an atom by
        /// <see cref="PredicateAtom.RaisesOver"/>, which reads the cells of every state its path may hold, the facts graph's
        /// reading rows and the raw columns' answers, and counts an undecided answer as a raise; then each connective,
        /// since Calcite raises in one only where an operand raises (<c>Calcite.ConnectivesAreKleene</c>). An opaque term,
        /// a comparison no atom reads and any other constructor get no row, so a WHERE holding one may raise.
        /// </summary>
        /// <remarks>
        /// An <c>atom</c> row is its predicate's whole reading, as the verdict rules rest on too. Read where only
        /// <see cref="Answer"/> has run, so <see cref="Possible"/> is what the declaration alone allows.
        /// </remarks>
        void DefineRaises()
        {
            var json = Json;

            RaiseRules.DefineRule("an atom that raises on nothing its path may hold never raises", r =>
            {
                var (e, p, a, x) = r.Vars<Pred, JPath, PredicateAtom, PathValues>("e", "p", "a", "x");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Atom.Of(e, p, a), x.Is(Possible.Of(p)), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, x, u, w, (atom, values, columns, table) => atom.RaisesOver(values, columns, table) == false);
                r.Then(NeverRaises.Of(e));
            });
            RaiseRules.DefineRule("a truth value never raises", r =>
            {
                var (e, s) = r.Vars<Pred, string>("e", "s");
                r.When(e.Is(Ir.Truth.Of(s)));
                r.Then(NeverRaises.Of(e));
            });
            RaiseRules.DefineRule("a negation raises nowhere its operand raises nowhere", r =>
            {
                var (e, a) = r.Vars<Pred, Pred>("e", "a");
                r.When(e.Is(Not.Of(a)), NeverRaises.Of(a));
                r.Then(NeverRaises.Of(e));
            });
            RaiseRules.DefineRule("a conjunction raises nowhere both its sides raise nowhere", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(And.Of(a, b)), NeverRaises.Of(a), NeverRaises.Of(b));
                r.Then(NeverRaises.Of(e));
            });
            RaiseRules.DefineRule("a disjunction raises nowhere both its sides raise nowhere", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(Or.Of(a, b)), NeverRaises.Of(a), NeverRaises.Of(b));
                r.Then(NeverRaises.Of(e));
            });
            RaiseRules.DefineRule("a CASE raises nowhere its condition and both its arms raise nowhere", r =>
            {
                var (e, c, t, f) = r.Vars<Pred, Pred, Pred, Pred>("e", "c", "t", "f");
                r.When(e.Is(Ir.Case.Of(c, t, f)), NeverRaises.Of(c), NeverRaises.Of(t), NeverRaises.Of(f));
                r.Then(NeverRaises.Of(e));
            });

            // Which predicates are never UNKNOWN (TwoValued), bottom-up as the raises: an atom by its cells over every state
            // its path may hold (PredicateAtom.UnknownOver), TRUE and FALSE, and each connective of two-valued operands,
            // since Kleene's connectives answer UNKNOWN only of an UNKNOWN (Calcite.ConnectivesAreKleene); a CASE takes its
            // THEN's or its ELSE's value, so it is two-valued where both are.
            RaiseRules.DefineRule("an atom UNKNOWN of nothing its path may hold is two-valued", r =>
            {
                var (e, p, a, x) = r.Vars<Pred, JPath, PredicateAtom, PathValues>("e", "p", "a", "x");
                var w = r.Var<ReadingTable>("w");
                var u = r.Var<RawTruths>("u");
                r.When(Atom.Of(e, p, a), x.Is(Possible.Of(p)), w.Is(json.Readings.ReaderRows.Of()), u.Is(json.Readings.RawUnion.Of()));
                r.Where(a, x, u, w, (atom, values, columns, table) => atom.UnknownOver(values, columns, table) == false);
                r.Then(TwoValued.Of(e));
            });
            RaiseRules.DefineRule("TRUE and FALSE are two-valued", r =>
            {
                var (e, s) = r.Vars<Pred, string>("e", "s");
                r.When(e.Is(Ir.Truth.Of(s)));
                r.Where(s, name => name is "true" or "false");
                r.Then(TwoValued.Of(e));
            });
            RaiseRules.DefineRule("a negation of a two-valued predicate is two-valued", r =>
            {
                var (e, a) = r.Vars<Pred, Pred>("e", "a");
                r.When(e.Is(Not.Of(a)), TwoValued.Of(a));
                r.Then(TwoValued.Of(e));
            });
            RaiseRules.DefineRule("a conjunction of two-valued predicates is two-valued", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(And.Of(a, b)), TwoValued.Of(a), TwoValued.Of(b));
                r.Then(TwoValued.Of(e));
            });
            RaiseRules.DefineRule("a disjunction of two-valued predicates is two-valued", r =>
            {
                var (e, a, b) = r.Vars<Pred, Pred, Pred>("e", "a", "b");
                r.When(e.Is(Or.Of(a, b)), TwoValued.Of(a), TwoValued.Of(b));
                r.Then(TwoValued.Of(e));
            });
            RaiseRules.DefineRule("a CASE whose arms are two-valued is two-valued", r =>
            {
                var (e, c, t, f) = r.Vars<Pred, Pred, Pred, Pred>("e", "c", "t", "f");
                r.When(e.Is(Ir.Case.Of(c, t, f)), TwoValued.Of(t), TwoValued.Of(f));
                r.Then(TwoValued.Of(e));
            });
        }

        /// <summary>
        /// Defines <c>D0</c>'s one rule: every path the declaration mentions gets a <see cref="Possible"/> row, which
        /// <see cref="Decide"/>'s other rules narrow as they narrow an atom's. Local, so active only in <c>D0</c> and
        /// beneath it, where the <see cref="Declared"/> rows are inherited and it derives nothing new.
        /// </summary>
        internal void DefineDeclaredPossible(Scope d0) =>
            d0.DefineRule(Decide, "a path the declaration states a fact of may hold what nothing has ruled out", r =>
            {
                var p = r.Var<JPath>("p");
                r.When(Declared.Of(p));
                r.Then(Possible.Of(p).Is(PathValues.Anything));
            });

    }

}
