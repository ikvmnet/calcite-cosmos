using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;

using org.apache.calcite.rex;
using org.apache.calcite.sql;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// A filter as the predicate oracle reads it: its conjuncts loaded, admitted stratum by stratum — those the rendering
    /// graph owns by it, the rest by the translator — and every question a rule asks of it answered from the facts the
    /// question's licence admits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>No rule chooses the facts it reads.</b> Each question a filter's rules ask is one of a few kinds, and the kind
    /// names the facts (<see cref="CosmosStatementScope"/>, the licence table):
    /// </para>
    /// <list type="table">
    /// <item><term>whether a conjunct renders, and how (<see cref="Renders"/>, <see cref="IsAdmitted"/>,
    /// <see cref="FactsFor"/>, <see cref="Translate"/>)</term><description>the stratum before the one that admitted it, or
    /// for one no stratum admitted, the last: what its siblings applied beside it establish, never what it does</description></item>
    /// <item><term>a contradiction, the text sent made <c>FALSE</c> and the request not sent
    /// (<see cref="IsContradictory"/>)</term><description>the WHERE as one conjunction, assumed only where the WHERE raises
    /// on no document the declaration admits: so that the statement keeps nothing and fails on nothing</description></item>
    /// <item><term>whether anything the statement holds raises (<see cref="RaisesNothing"/>)</term><description>nothing:
    /// <c>FALSE</c> gated on the WHERE, held only where nothing in the WHERE raises on a document the declaration
    /// admits</description></item>
    /// <item><term>a conjunct deleted as redundant (<see cref="Redundant"/>)</term><description>the siblings still kept,
    /// never the conjunct itself, one deletion at a time; and for one that reaches the service, only siblings that reach it
    /// too; of them, only those the facts graph reads exactly; and only a conjunct it reads exactly</description></item>
    /// <item><term>a comparison lowered onto its stored form (<see cref="Siblings"/>)</term><description>every sibling the
    /// deletions keep that the facts graph reads exactly, never the conjunct itself</description></item>
    /// <item><term>the arm of a <c>CASE</c> inside a conjunct (<see cref="Within"/>)</term><description>every sibling the
    /// deletions keep that the facts graph reads exactly, and the leading conditions the arm is read under that it reads
    /// exactly</description></item>
    /// <item><term>an arm of a <c>CASE</c> never read, written <c>FALSE</c> (<see cref="NeverWithin"/>)</term><description>what
    /// the arm's question assumes of the statement as written, a sibling the deletions drop among them, each assumed only
    /// where the WHERE as written raises on no document the declaration admits, or for a projected <c>CASE</c> condition no
    /// predicate of the projected expression</description></item>
    /// <item><term>a weakening already applied (<see cref="IsApplied"/>)</term><description>every admitted conjunct, what
    /// the filters beneath apply — beneath a projection too, each read over the relation it reads — and the weakenings
    /// pushed before it, and the declaration</description></item>
    /// <item><term>a clause after the filter: a projection, a sort, a grouping, a lookup's key (<see cref="After"/>,
    /// <see cref="CosmosRowFacts"/>)</term><description>the last stratum: every admitted conjunct, which the service applies
    /// before the clause reads a row, or beside the key's restriction</description></item>
    /// <item><term>what the rows the filter keeps satisfy, for a reader that rewrites nothing: a constraint's scope, a
    /// self-join's key (<see cref="Proves"/>, <see cref="Kept"/>)</term><description>every conjunct</description></item>
    /// <item><term>what a side with no filter proves, and a reader that names no filter (<see cref="Declares"/>,
    /// <see cref="CosmosOracle.Declared"/>)</term><description>the declaration</description></item>
    /// </list>
    /// <para>
    /// <b>Remembered by the condition itself.</b> A rule is asked the same filter many times — each time Volcano matches it,
    /// and again when it is implemented — and a condition is an immutable node the planner hands back unchanged, so a
    /// statement is remembered against the node, with the binding it was read through, and released with it. What the
    /// oracle remembers beneath it is keyed by the statement's digest, so two nodes spelling one filter share contexts.
    /// </para>
    /// <para>
    /// <b>Its strata are opened only where asked.</b> A contradiction, a rewrite's siblings and a key's pins need no
    /// stratum; a render, a deletion beside what reaches the service and a clause after the filter do. The statement has one
    /// scope, whose rounds run the first time something asks of them, and a second only where the rewrite deletes a
    /// conjunct: the statement the deletions leave, whose siblings a lowering reads.
    /// </para>
    /// </remarks>
    internal sealed class CosmosFilterStatement
    {

        /// <summary>
        /// The statements read off each condition, by container and then binding: a condition stands in more than one
        /// filter only where a rule copies one over another input.
        /// </summary>
        /// <remarks>
        /// Weak on the container as well as the condition. A statement reaches its container's reasoning, and a public
        /// caller, or <see cref="Declares"/> over a builder that outlives its plan, may pass a condition that lives for the
        /// process, such as a builder's cached <c>TRUE</c>; so a condition that outlives a table keeps none of it.
        /// </remarks>
        static readonly ConditionalWeakTable<RexNode, ConditionalWeakTable<CosmosContainerMetadata, List<CosmosFilterStatement>>> Read = new();

        readonly IReadOnlyList<CosmosPath?> _fields;
        readonly IReadOnlyList<CosmosReading> _readings;
        readonly CosmosContainerMetadata _container;
        readonly RexBuilder _rexBuilder;
        readonly string _rootAlias;
        readonly CosmosPredicateLoader.Loading _loading;
        readonly RexNode? _gate;
        readonly object _lock = new();
        bool[]? _owned;

        /// <summary>S's side of the admission under the set it is proven under, then each a test's probe asks beside it; none where a test turned S off.</summary>
        List<CosmosFilterRendering>? _renderings;
        CosmosStatementScope? _scope;
        IReadOnlyList<int>? _redundant;
        bool? _contradictory;
        JsonFactSet?[]? _siblings;
        (CosmosStatementScope Scope, int[] Index)? _remaining;

        CosmosFilterStatement(RexNode condition, IReadOnlyList<CosmosPath?> fields, IReadOnlyList<CosmosReading> readings, CosmosContainerMetadata container, RexBuilder rexBuilder, string rootAlias, RexNode? gate)
        {
            Condition = condition;
            _fields = fields;
            _readings = readings;
            _container = container;
            _rexBuilder = rexBuilder;
            _rootAlias = rootAlias;
            _gate = gate;
            _loading = new CosmosPredicateLoader.Loading(fields, readings, rootAlias);

            Conjuncts = ConjunctsOf(condition);
            Statement = _loading.Statement(Conjuncts);
        }

        /// <summary>
        /// Reads a condition's conjuncts as the translator writes a conjunction: every <c>AND</c> taken apart, depth first
        /// and left to right, and everything else a conjunct.
        /// </summary>
        /// <remarks>
        /// Not <c>RelOptUtil.conjunctions</c>, which drops what Calcite calls always true — a literal <c>TRUE</c>, and an
        /// <c>IS NOT NULL</c> over a column it types as never null — which the translator still writes, and must still
        /// render, and the rules must still be told renders.
        /// </remarks>
        internal static IReadOnlyList<RexNode> ConjunctsOf(RexNode condition)
        {
            var conjuncts = new List<RexNode>();
            Decompose(condition, conjuncts);
            return conjuncts;
        }

        static void Decompose(RexNode node, List<RexNode> conjuncts)
        {
            if (node is RexCall call && call.getKind() == SqlKind.AND)
            {
                for (var i = 0; i < call.getOperands().size(); i++)
                    Decompose((RexNode)call.getOperands().get(i), conjuncts);

                return;
            }

            conjuncts.Add(node);
        }

        /// <summary>
        /// Returns the statement a filter's condition is, read through its input's binding: the same one each time the
        /// same condition is asked about through the same binding.
        /// </summary>
        /// <param name="condition">The condition.</param>
        /// <param name="fields">The ordinal-to-path binding of the filtered input.</param>
        /// <param name="readings">How each field is read back, or <c>null</c> where every field is read as its type.</param>
        /// <param name="container">The container, whose declaration the oracle reasons from.</param>
        /// <param name="rexBuilder">A builder over the condition's types, for the translator.</param>
        /// <param name="rootAlias">The alias bound to the container.</param>
        /// <param name="gate">What a <c>FALSE</c> written in the condition may stop Calcite evaluating, or <c>null</c> for
        /// the condition itself: for a projected <c>CASE</c> condition, every predicate of its expression. The reduce and
        /// a never-read arm assume only where nothing in it raises.</param>
        /// <returns>The statement.</returns>
        public static CosmosFilterStatement Of(RexNode condition, IReadOnlyList<CosmosPath?> fields, IReadOnlyList<CosmosReading>? readings, CosmosContainerMetadata container, RexBuilder rexBuilder, string rootAlias = CosmosImplementor.DefaultRootAlias, RexNode? gate = null)
        {
            if (condition is null)
                throw new ArgumentNullException(nameof(condition));
            if (fields is null)
                throw new ArgumentNullException(nameof(fields));
            if (container is null)
                throw new ArgumentNullException(nameof(container));

            readings ??= Array.Empty<CosmosReading>();

            var read = Read.GetOrCreateValue(condition).GetOrCreateValue(container);
            lock (read)
            {
                // The builder too: the strata render through it, and a statement a reader made over a builder of its own
                // is no statement for a rule's translator to render.
                foreach (var statement in read)
                    if (ReferenceEquals(statement._rexBuilder, rexBuilder) && statement._rootAlias == rootAlias
                        && statement._fields.SequenceEqual(fields) && statement._readings.SequenceEqual(readings) && Equals(statement._gate, gate))
                        return statement;

                var made = new CosmosFilterStatement(condition, fields, readings, container, rexBuilder, rootAlias, gate);
                read.Add(made);
                return made;
            }
        }

        /// <summary>
        /// Gets the condition.
        /// </summary>
        public RexNode Condition { get; }

        /// <summary>
        /// Gets the condition's top-level conjuncts: every <c>AND</c> taken apart, depth first.
        /// </summary>
        public IReadOnlyList<RexNode> Conjuncts { get; }

        /// <summary>
        /// Gets the conjuncts in the IR, parallel to <see cref="Conjuncts"/>: one reading, which both graphs read since the
        /// switch (h15).
        /// </summary>
        public PredicateStatement Statement { get; }

        CosmosOracle Oracle => CosmosOracle.For(_container.Facts);

        /// <summary>
        /// Gets S as the container's schema asks it: its reasoning's oracle, bound wherever F was asked of the statement.
        /// </summary>
        /// <exception cref="ArgumentException">The container is bound to no schema's reasoning.</exception>
        internal RenderingOracle Rendering => (_container.Reasoning ?? throw JsonFactTheory.Unbound()).Rendering;

        /// <summary>
        /// The statement, admitted stratum by stratum the first time a question asks of a stratum.
        /// </summary>
        CosmosStatementScope Scope
        {
            get
            {
                lock (_lock)
                    return _scope ??= Oracle.Admit(Statement, Render, _gate is null ? null : _loading.Read(_gate));
            }
        }

        /// <summary>
        /// One round of admission: S asked once a round of the conjuncts it owns (<see cref="CosmosFilterRendering"/>), which
        /// it answers alone, its "no" included (O2, O8), and after the last round says whether its admissions stand; the
        /// translator asked of each other pending conjunct, in order, from the node the round hands it.
        /// </summary>
        AdmissionRound.Answer Render(AdmissionRound round)
        {
            // The rendering check's: the rounds ran, which a statement none of whose conjuncts rendered says here alone.
            if (CosmosRenderingCapture.Armed)
                CosmosRenderingCapture.Observer?.Read(this, round);

            var ours = Rendered(round);
            if (CosmosOccurrenceCapture.Armed)
                TellRendered(round, ours);

            if (round.Closing)
                return new([], ours);

            var translated = new List<int>();
            foreach (var i in round.Pending)
            {
                if (_renderings is not null && Owned(i))
                    continue;

                var parameters = new CosmosParameterList();
                var written = Translator(round.NodeFor(i).View, parameters).TryTranslateConjunct(Conjuncts[i], out var text);
                if (CosmosOccurrenceCapture.Armed)
                    CosmosOccurrenceCapture.Observer?.Asked(CosmosOccurrenceCapture.Filter, "conjunct", Conjuncts[i], written ? "written by the translator" : "refused by the translator", null);

                if (written == false)
                    continue;

                if (CosmosRenderingCapture.Armed)
                    CosmosRenderingCapture.Observer?.Admitted(this, i, text!, parameters);

                translated.Add(i);
            }

            return new(translated, ours);
        }

        /// <summary>
        /// S asked of a round under the statement's own set, whose admissions it hands back, and under each set a test's probe
        /// asks beside it; the capture told of each admission as S's print, as it is told of the translator's text.
        /// </summary>
        IReadOnlyList<int> Rendered(AdmissionRound round)
        {
            if (_renderings is null)
            {
                // A statement's admission is asked of S from its first round, unless a test turned its schema's S off.
                if (round is not { Number: 1, Again: false, Closing: false } || _container.Reasoning is { RenderingOff: true })
                    return [];

                _owned ??= [.. Statement.Conjuncts.Select(RenderingFamily.Owns)];
                // Only the statement's own set's declines are counted: what a host's plan pays.
                var probe = _container.Reasoning?.Probe;
                _renderings = [.. new[] { CosmosRendering.SetFor(_container.ServiceTarget) }.Concat(probe?.Sets ?? []).Distinct()
                    .Select((set, n) => new CosmosFilterRendering(this, set, probe, _owned, n == 0 ? _container.Name : null))];
            }

            var ours = _renderings[0].Answer(round, _scope!);
            foreach (var other in _renderings.Skip(1))
                other.Answer(round, _scope!);

            if (round.Closing == false && CosmosRenderingCapture.Armed)
                foreach (var i in ours)
                {
                    var parameters = new CosmosParameterList();
                    CosmosRenderingCapture.Observer?.Admitted(this, i, Print(i, _renderings[0].Admissions[i].Form, parameters, _renderings[0].Admissions[i].Spellings, _renderings[0].Admissions[i].Anchors), parameters);
                }

            return ours;
        }

        /// <summary>
        /// The census's (<see cref="CosmosOccurrenceCapture"/>): S's answer under the statement's own set for each owned
        /// conjunct a round asked it of, admitted or the verdict's kind, or the answer's decline, with the reason S gave.
        /// </summary>
        void TellRendered(AdmissionRound round, IReadOnlyList<int> ours)
        {
            if (round.Closing || _renderings is not [var own, ..] || own.Rounds is not [.., var last] || last.Number != round.Number)
                return;

            foreach (var i in last.Asked)
            {
                var digest = Statement.Conjuncts[i].Digest;
                var (outcome, reason) = last.Answer.Declined is { } declined ? ("declined", declined)
                    : ours.Contains(i) ? ("proved", null)
                    : last.Answer.Roots.TryGetValue(digest, out var answer) ? (answer.Kind == RenderingVerdictKind.Proven ? "proven, not printed" : answer.Kind.ToString().ToLowerInvariant(), answer.Reason)
                    : ("not asked", null);
                CosmosOccurrenceCapture.Observer?.Asked(CosmosOccurrenceCapture.Filter, "conjunct", Conjuncts[i], outcome, reason);
            }
        }

        /// <summary>Whether S owns a conjunct: syntactic on the IR, never S's answer (<see cref="RenderingFamily.Owns(SqlPredicate)"/>).</summary>
        bool Owned(int conjunct) => (_owned ??= [.. Statement.Conjuncts.Select(RenderingFamily.Owns)])[conjunct];

        /// <summary>
        /// Prints a form S chose for a conjunct, or its weakening, into a list: over each place the conjunct reads, a computed
        /// one's operands among them, and each path what an opaque term of it was read as reads; a computed place (h10) as its
        /// call, in the spelling S chose of it, or where S chose none the one every call of its function takes; and each
        /// parameter the conjunct holds (3B) bound as its own <c>RexDynamicParam</c> types it, its values strings where S's
        /// type kinds say so, and an anchored one's left-out bands every class its anchor place holds none of.
        /// </summary>
        /// <param name="conjunct">The conjunct.</param>
        /// <param name="form">The form.</param>
        /// <param name="parameters">The list it is bound into.</param>
        /// <param name="spellings">The spelling S chose of each computed place's call.</param>
        /// <param name="anchors">The classes each anchored parameter's anchor place holds, by its ordinal, as S answered.</param>
        /// <param name="weakening">Whether the form is the conjunct's weakening, which Calcite's filter above rechecks.</param>
        internal string Print(int conjunct, ServiceForm form, CosmosParameterList parameters, IReadOnlyDictionary<SqlValue.Call, long>? spellings = null,
            IReadOnlyDictionary<long, Eggnog.ValueSet<string>>? anchors = null, bool weakening = false)
        {
            var read = Statement.Conjuncts[conjunct];
            var opaque = read.Subterms.OfType<SqlPredicate.Opaque>().SelectMany(o => Statement.Opaques.TryGetValue(o.Id, out var value) ? value.PathsRead : []);
            var paths = read.Places.Concat(opaque).Distinct().ToDictionary(SqlValue.Spell);
            var computed = read.Computed.Where(c => c.Spelled is not null).DistinctBy(c => c.Spelled).ToDictionary(c => c.Spelled!);
            var slots = CosmosParameterSlots.In(Conjuncts[conjunct]).ToDictionary(p => p.Key, p => new RenderingPrinter.Slot(p.Value,
                CosmosRendering.HoldsStrings(p.Value.TypeName?.getName() ?? "ANY"),
                anchors is not null && anchors.TryGetValue(p.Key, out var held) ? JsonCharacterBand.Any & ~Facts.Saturation.JsonValues.ClassMask(held) : null));
            return RenderingPrinter.Print(form, paths, _rootAlias, parameters, CosmosRendering.StoresSpelled(_container.ServiceTarget), computed,
                spellings is null ? null : call => spellings.TryGetValue(call, out var spelling) ? spelling : null, slots, weakening);
        }

        /// <summary>
        /// Whether the printer writes a form S chose for a conjunct, in the spellings S chose: legality, read before S's
        /// admission stands, so that implementation never meets a form it cannot print for a plan Volcano chose. A form
        /// reading a parameter anywhere but on a comparison's right side or in a null test, or an anchored one anywhere but
        /// on an ordering's right side that <c>AND</c> and <c>OR</c> alone lead to, is none (3B).
        /// </summary>
        internal bool Prints(int conjunct, ServiceForm form, IReadOnlyDictionary<SqlValue.Call, long>? spellings = null, IReadOnlyDictionary<long, Eggnog.ValueSet<string>>? anchors = null,
            bool weakening = false)
        {
            try
            {
                _ = Print(conjunct, form, new CosmosParameterList(), spellings, anchors, weakening);
                return true;
            }
            catch (Exception e) when (e is CosmosTranslationException or InvalidOperationException or ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// S's verdict on a form C# would write for a conjunct, claimed at <c>Pos</c> in check mode under the statement's own
        /// set, from the declaration (3B, spec §3.8, a lookup's restriction): the strongest of <see cref="Verdict.Equal"/> and
        /// <see cref="Verdict.Implies"/> it holds at; none where it holds at neither, S declines, the conjunct is the
        /// translator's or a test turned S off. Asked of the schema's oracle and remembered there as the admission's questions
        /// are, a test's probe told of its bundle as of theirs, opening no stratum.
        /// </summary>
        internal Verdict? Claims(int conjunct, ServiceForm form)
        {
            if (_container.Reasoning is null or { RenderingOff: true } || Owned(conjunct) == false)
                return null;

            lock (_lock)
                return new CosmosFilterRendering(this, CosmosRendering.SetFor(_container.ServiceTarget), _container.Reasoning.Probe, _owned!, _container.Name).Claims(Scope, conjunct, form);
        }

        /// <summary>The form S chose for a conjunct it admitted, which implementation prints; none where S was asked nothing.</summary>
        internal ServiceForm? Form(int conjunct) => RenderingFor(null) is { } r && Scope.StratumOf(conjunct) > 0 ? r.Resolution.Forms.GetValueOrDefault(conjunct) : null;

        /// <summary>
        /// S's side of the admission under a set, the statement's own where none is named, resolved: read once the rounds are
        /// done, as at implementation, the closing bundle opened then where one answers the weakenings; none where the
        /// statement asked S nothing.
        /// </summary>
        internal (CosmosFilterRendering Rendering, CosmosFilterRendering.Resolution Resolution)? RenderingFor(RenderingSet? set)
        {
            lock (_lock)
            {
                _ = Scope.Residual;
                return _renderings?.FirstOrDefault(r => set is null || r.Set == set) is { } rendering ? (rendering, rendering.Resolve(Scope)) : null;
            }
        }

        /// <summary>
        /// S's weakening of a residual conjunct under a set, the statement's own where none is named, and the Rex the split
        /// rule pushes for it (<see cref="RenderingRexBuilder"/>): none where S gave none, or the builder writes none.
        /// </summary>
        internal (ServiceForm? Form, RexNode? Rex) WeakeningOf(int conjunct, RenderingSet? set = null)
        {
            var form = RenderingFor(set)?.Resolution.Weakenings.GetValueOrDefault(conjunct);
            return (form, form is null ? null : RenderingRexBuilder.Build(form, _rexBuilder, AccessorsOf(conjunct), ParametersOf(conjunct)));
        }

        /// <summary>
        /// S's weakening of a residual conjunct as the printer writes it, in the spellings S chose: what the split rule's
        /// capture is told; none where S gave none or the printer writes none.
        /// </summary>
        internal string? PrintWeakening(int conjunct, CosmosParameterList parameters)
        {
            var resolution = RenderingFor(null)?.Resolution;
            if (resolution?.Weakenings.GetValueOrDefault(conjunct) is not { } form || Prints(conjunct, form, resolution.Spellings, weakening: true) == false)
                return null;

            return Print(conjunct, form, parameters, resolution.Spellings, weakening: true);
        }

        /// <summary>Each path a conjunct reads, by its spelling, and its accessor: what the Rex builder writes its weakening over.</summary>
        internal IReadOnlyDictionary<string, RenderingRexBuilder.Accessor> AccessorsOf(int conjunct) => _loading.AccessorsOf(Conjuncts[conjunct], _rexBuilder);

        /// <summary>Each parameter a conjunct holds, its own <c>RexDynamicParam</c> by its ordinal: what the Rex builder writes a comparison with one against (3B).</summary>
        internal IReadOnlyDictionary<long, RexDynamicParam> ParametersOf(int conjunct) => CosmosParameterSlots.ParametersIn(Conjuncts[conjunct]);

        /// <summary>The statement's scope, for the rendering check's importer.</summary>
        internal CosmosStatementScope ScopeForCheck => Scope;

        /// <summary>The declaration the statement reasons from, for the rendering check's importer.</summary>
        internal JsonFactTheory DeclarationForCheck => Oracle.Theory;

        /// <summary>The builder the strata render through, for the rendering check's Rex builder round trip.</summary>
        internal RexBuilder RexBuilderForCheck => _rexBuilder;

        /// <summary>The binding the conjuncts read their fields through, for the rendering check's in-process judge of a weakening.</summary>
        internal (IReadOnlyList<CosmosPath?> Fields, IReadOnlyList<CosmosReading> Readings) BindingForCheck => (_fields, _readings);

        /// <summary>
        /// The statement the declared-fact rewrite leaves of this one, through the same binding, or this one where nothing
        /// was rewritten: for the rendering check's rewrite test. Nothing in planning calls it.
        /// </summary>
        internal CosmosFilterStatement RewrittenForCheck => CosmosFactRewriter.Rewrite(Condition, _fields, _container, _rootAlias, _rexBuilder, _readings) is var rewritten
            && ReferenceEquals(rewritten, Condition) == false ? Of(rewritten, _fields, _readings, _container, _rexBuilder, _rootAlias) : this;

        CosmosRexTranslator Translator(JsonFactSet facts, CosmosParameterList parameters) =>
            new(_rexBuilder, _fields, parameters, facts, null, _container, _readings);

        // ── Rendering (L2) ───────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Gets whether every conjunct renders, each from the stratum before the one that admitted it: whether the filter
        /// pushes whole.
        /// </summary>
        public bool Renders => Scope.Residual.Count == 0;

        /// <summary>
        /// Determines whether a stratum admitted a conjunct: whether it reaches the service.
        /// </summary>
        public bool IsAdmitted(int conjunct) => StratumOf(conjunct) > 0;

        /// <summary>
        /// Whether the condition renders and the service never fails over its form on a document of the scan: every
        /// conjunct's form is one S proved, whose agreement allows no failure on any cell the question imports from the
        /// declaration's root, a set-aside one among them (<c>AgreementRows</c>). A conjunct the translator writes carries
        /// no such proof. Read where a filter is conjoined onto a <c>WHERE</c> (<see cref="CosmosClauses.Where"/>).
        /// </summary>
        public bool FailureFree => Renders && Enumerable.Range(0, Conjuncts.Count).All(i => Form(i) is not null);

        /// <summary>
        /// Gets whether the reader may recheck a row of the statement (<see cref="CosmosClauses.Recheck"/>): some conjunct S
        /// admitted stands in a form comparing a path with a parameter's anchor place, which the printer records for the
        /// reader beside its bound (3B). Read off the admissions, so it is exact: a conjunct the translator writes records
        /// none since it refuses an anchored verdict, and a fallback entry for a value no target can be sent sets nothing.
        /// </summary>
        public bool Rechecks => Enumerable.Range(0, Conjuncts.Count).Any(i => Form(i) is { } form && form.Subforms.Any(f => f.Kind == ServiceFormKind.ComparePaths && PlaceSpellings.IsAnchor(f.Right)));

        /// <summary>
        /// What a filter may send of its condition, the one choice <see cref="Rel.CosmosFilter.Sent"/> and
        /// <see cref="MayRecheck"/> both read: the rendering form
        /// (<see cref="CosmosFactRewriter.Rewrite(RexNode?, IReadOnlyList{CosmosPath?}?, CosmosContainerMetadata?, string, RexBuilder, IReadOnlyList{CosmosReading}?)"/>),
        /// a conjunct it deletes left out, with its statement where the rewrite changed the condition into something but
        /// <c>TRUE</c>; and whether the condition as it is is sent in its place. It is not where the rewrite left it as it is
        /// or kept every row, nor where the form renders and fails on nothing, whatever stands beneath; it is where the form
        /// does not render; and where the form fails on something, it is only where a <c>WHERE</c> stands beneath, which the
        /// filter's own text then joins (<c>null</c>). Legality: which of two texts may be written.
        /// </summary>
        /// <param name="condition">The filter's condition.</param>
        /// <param name="fields">The binding of the filtered input.</param>
        /// <param name="readings">How each field is read back.</param>
        /// <param name="container">The container it reads.</param>
        /// <param name="rexBuilder">A builder over the condition's types.</param>
        /// <param name="rootAlias">The alias the statement reads the document under.</param>
        internal static (RexNode Form, CosmosFilterStatement? Statement, bool? Condition) Sending(RexNode condition, IReadOnlyList<CosmosPath?> fields,
            IReadOnlyList<CosmosReading>? readings, CosmosContainerMetadata container, RexBuilder rexBuilder, string rootAlias = CosmosImplementor.DefaultRootAlias)
        {
            var rendered = CosmosFactRewriter.Rewrite(condition, fields, container, rootAlias, rexBuilder, readings);
            if (ReferenceEquals(rendered, condition) || rendered is RexLiteral literal && literal.isAlwaysTrue())
                return (rendered, null, false);

            var statement = Of(rendered, fields, readings, container, rexBuilder, rootAlias);
            return (rendered, statement, statement.Renders == false ? true : statement.FailureFree ? false : null);
        }

        /// <summary>
        /// Determines whether the reader may recheck a row a filter's condition keeps: <see cref="Rechecks"/> of each
        /// statement the filter may send (<see cref="Sending"/>), so that a clause above the filter is decided by what is
        /// written; and <c>false</c>, building no statement, for a condition holding no parameter.
        /// </summary>
        /// <param name="condition">The filter's condition.</param>
        /// <param name="fields">The binding of the filtered input.</param>
        /// <param name="readings">How each field is read back.</param>
        /// <param name="container">The container it reads, or <c>null</c> where the input binds none.</param>
        /// <param name="rexBuilder">A builder over the condition's types.</param>
        internal static bool MayRecheck(RexNode condition, IReadOnlyList<CosmosPath?> fields, IReadOnlyList<CosmosReading> readings, CosmosContainerMetadata? container, RexBuilder rexBuilder)
        {
            if (container is null || CosmosParameterSlots.In(condition).Count == 0)
                return false;

            var (form, statement, instead) = Sending(condition, fields, readings, container, rexBuilder);
            if (ReferenceEquals(form, condition))
                return Of(condition, fields, readings, container, rexBuilder).Rechecks;

            return instead != true && statement is { Rechecks: true }
                || instead != false && Of(condition, fields, readings, container, rexBuilder).Rechecks;
        }

        /// <summary>
        /// Returns the round that admitted a conjunct, counting from one, or zero where none did: one renders from the
        /// declaration alone, and each round after from what the rounds before it admitted.
        /// </summary>
        public int StratumOf(int conjunct) => Scope.StratumOf(conjunct);

        /// <summary>
        /// Returns the facts a conjunct is rendered from: the stratum before the one that admitted it, or the last for one
        /// no stratum admitted. A weakening of a conjunct left above is rendered from them too, beside every admitted one.
        /// </summary>
        public JsonFactSet FactsFor(int conjunct) => Scope.Facts(OracleLicence.RenderConjunct(conjunct));

        /// <summary>
        /// Returns a translator that renders a conjunct from the facts its licence admits.
        /// </summary>
        public CosmosRexTranslator TranslatorFor(int conjunct, CosmosParameterList parameters) => Translator(FactsFor(conjunct), parameters);

        /// <summary>
        /// Renders the condition, each conjunct from its own stratum, as the translator renders a conjunction: a chain of
        /// <c>AND</c> as written, and each conjunct within it on its own.
        /// </summary>
        /// <param name="parameters">Receives the bound values, in the order the conjuncts are written.</param>
        /// <returns>The Cosmos SQL text.</returns>
        /// <exception cref="CosmosTranslationException">A conjunct has no rendering from the facts its licence admits.</exception>
        public string Translate(CosmosParameterList parameters)
        {
            var builder = new StringBuilder();
            var next = 0;

            void Write(RexNode node)
            {
                if (node is RexCall call && call.getKind() == SqlKind.AND)
                {
                    builder.Append('(');
                    for (var i = 0; i < call.getOperands().size(); i++)
                    {
                        if (i > 0)
                            builder.Append(" AND ");

                        Write((RexNode)call.getOperands().get(i));
                    }

                    builder.Append(')');
                    return;
                }

                // Decompose reads a nested AND depth first, left to right: the order written here, which the node at
                // each index says.
                var conjunct = next++;
                System.Diagnostics.Debug.Assert(ReferenceEquals(Conjuncts[conjunct], node), "Translate walks the conjuncts Decompose read, in its order.");
                // A conjunct S admitted prints the form it chose, no bundle and no question; the translator writes the rest.
                var text = Form(conjunct) is { } form && RenderingFor(null)?.Resolution is var resolution
                    ? Print(conjunct, form, parameters, resolution?.Spellings, resolution?.Anchors)
                    : TranslatorFor(conjunct, parameters).TranslateConjunct(node);
                builder.Append(text);
                if (CosmosRenderingCapture.Armed)
                    CosmosRenderingCapture.Observer?.Written(this, conjunct, text, parameters);
            }

            Write(Condition);
            return builder.ToString();
        }

        // ── The clauses after it: every admitted conjunct (L1) ───────────────────────────────────────────────────────

        /// <summary>
        /// Gets the conjuncts a stratum admitted, in the IR: those the service applies.
        /// </summary>
        public IEnumerable<SqlPredicate> Admitted => Statement.Conjuncts.Where((_, i) => IsAdmitted(i));

        /// <summary>
        /// Returns what holds of every row the filter's admitted conjuncts keep, for a clause the service applies after
        /// them: the last stratum.
        /// </summary>
        /// <param name="licence">The clause asking: a projection, a sort, a grouping or a key.</param>
        /// <returns>The facts.</returns>
        public JsonFactSet After(OracleLicence licence) =>
            licence.ReadsKeptRows
                ? Scope.Facts(licence)
                : throw new ArgumentException("Only a projection, a sort, a grouping or a key reads the rows a filter kept.", nameof(licence));

        // ── The reduce: the WHERE, where it raises nowhere; strengthening: every conjunct ─────────────────────────────

        /// <summary>
        /// Gets whether the WHERE keeps nothing and fails on nothing: no document the declaration admits makes it TRUE, and
        /// none makes anything in it raise (<see cref="OracleLicence.Reduce"/>), so that the service answers it with no
        /// document and the request need not be sent.
        /// </summary>
        public bool IsContradictory
        {
            get
            {
                lock (_lock)
                    return _contradictory ??= Scope.IsContradictory(OracleLicence.Reduce);
            }
        }

        /// <summary>
        /// Gets whether nothing the statement holds raises on a document the declaration admits
        /// (<see cref="OracleLicence.Raises"/>): what the correlate rule asks of the conjuncts a transposition would newly
        /// evaluate, loaded as this statement's condition, joined by an <c>AND</c> and never simplified, so that no conjunct
        /// is folded away before the facts graph reads it.
        /// </summary>
        /// <remarks>
        /// It opens no stratum, as a contradiction needs none, and so asks nothing of the renderer: a statement read through
        /// a binding with the element a traversal yields, which no request can spell, is asked this and nothing that renders.
        /// </remarks>
        public bool RaisesNothing => Scope.IsContradictory(OracleLicence.Raises);

        /// <summary>
        /// Gets what holds of every row the filter keeps, every conjunct assumed: what a strengthening may read, and a
        /// reader of those rows that rewrites nothing.
        /// </summary>
        public JsonFactSet Kept => Scope.Facts(OracleLicence.Kept);

        // ── A reader that rewrites nothing: routing, a point read's pins ─────────────────────────────────────────────

        /// <summary>
        /// Returns the facts a licence admits, for a reader that rewrites nothing and names its licence: routing, every
        /// conjunct; a point read, the pins alone.
        /// </summary>
        internal JsonFactSet FactsUnder(OracleLicence licence) => Scope.Facts(licence);

        /// <summary>
        /// Determines whether the facts a licence admits admit no document.
        /// </summary>
        internal bool KeepsNothingUnder(OracleLicence licence) => Scope.IsContradictory(licence);

        /// <summary>
        /// Decides one of the conjuncts from the facts a licence admits: whether a point read's pins make it true.
        /// </summary>
        internal Apache.Calcite.Cosmos.Facts.Saturation.Truth Decide(int conjunct, OracleLicence licence) => Scope.Decide(conjunct, licence);

        /// <summary>
        /// Determines whether every row the filter keeps satisfies a predicate: whether, where every conjunct and the
        /// declaration hold, it always does.
        /// </summary>
        /// <remarks>
        /// <para>
        /// What a self-join asks of a constraint scoped by a predicate: the constraint holds among the documents its
        /// predicate admits, and a pair of documents is inside it only where each side's filter proves the predicate of
        /// the document it reads. Nothing is rewritten, so the conjuncts' own facts are among those asked: the question
        /// is about the rows the filter keeps (<see cref="OracleLicence.Kept"/>).
        /// </para>
        /// <para>
        /// Read through the filter's own loading, so that a term the two share is one term, whether the oracle can take
        /// it apart or not: a filter proves a conjunct it holds before any run, <c>UPPER(x) = 'A'</c> among them. The
        /// implication checker this replaced reached that by standing a column for each term, and decided
        /// <c>type = 'A'</c> proves <c>type IN ('A', 'B')</c> by Calcite's reading of a comparison of columns; the
        /// oracle decides it by what <c>type</c> may hold, which reaches the declaration too.
        /// </para>
        /// </remarks>
        /// <param name="predicate">The predicate, over the filter's binding.</param>
        /// <returns><c>true</c> where every row the filter keeps satisfies it.</returns>
        public bool Proves(RexNode predicate) =>
            Scope.Judge(_loading.Read(predicate ?? throw new ArgumentNullException(nameof(predicate))), OracleLicence.Kept).AlwaysTrue;

        /// <summary>
        /// Determines whether every document the container keeps satisfies a predicate: what a side with no filter
        /// proves, which is what the declaration does (L0).
        /// </summary>
        /// <remarks>
        /// Asked of the filter a side with none has, <c>TRUE</c>, under the declaration's licence: read through a loading of
        /// the binding as any statement is, and remembered as one.
        /// </remarks>
        /// <param name="predicate">The predicate, over the binding.</param>
        /// <param name="fields">The binding.</param>
        /// <param name="readings">How each field is read.</param>
        /// <param name="container">The container.</param>
        /// <param name="rexBuilder">A builder over the predicate's types.</param>
        /// <returns><c>true</c> where every document satisfies it.</returns>
        public static bool Declares(RexNode predicate, IReadOnlyList<CosmosPath?> fields, IReadOnlyList<CosmosReading>? readings, CosmosContainerMetadata container, RexBuilder rexBuilder)
        {
            var everything = Of(rexBuilder.makeLiteral(true), fields, readings, container, rexBuilder);
            return everything.Scope.Judge(everything._loading.Read(predicate ?? throw new ArgumentNullException(nameof(predicate))), OracleLicence.Declaration).AlwaysTrue;
        }

        // ── Deletion, every exact sibling, and lowering, every exact sibling kept (L3) ───────────────────────────────

        /// <summary>
        /// Gets the conjuncts that may be deleted, removed one at a time so that two duplicates do not delete each other.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The oracle's own answer, which asks only where something could decide a conjunct
        /// (<see cref="CosmosStatementScope.RedundantConjuncts"/>).
        /// </para>
        /// <para>
        /// <b>What reaches the service is no weaker for a deletion.</b> A conjunct the strata admit is deleted only where the
        /// admitted siblings imply it (<see cref="OracleLicence.DeleteConjunct"/>): deleted for a sibling left above, whose
        /// weakening is all that goes down, an exact <c>label IS NOT NULL</c> beside <c>label &lt;&gt; 'zzz'</c> stopped
        /// reaching the service, and the null, the array and the object it excludes crossed the wire for the recheck to
        /// drop. The strata are the condition's as written: a sibling admitted only once the rewrite lowers it counts as one
        /// left above, and the conjunct is kept, which is never wrong.
        /// </para>
        /// <para>
        /// <b>Only on siblings the facts graph reads exactly, and only of a conjunct it reads exactly.</b> What a sibling
        /// establishes through a reading <c>Calcite.TheFactsGraphReadsTheseReadingsExactly</c> does not name rests on its
        /// reading's <c>Kept</c> alone, so a conjunct only such a sibling implies is sent: the presence S writes beside the
        /// text alternatives, one arm of which reads the text's cast to <c>DOUBLE</c>. A conjunct read so is sent too,
        /// whose own verdict is no more measured.
        /// </para>
        /// </remarks>
        public IReadOnlyList<int> Redundant
        {
            get
            {
                lock (_lock)
                    return _redundant ??= Scope.RedundantConjuncts();
            }
        }

        /// <summary>
        /// Returns what every other conjunct the rewrite keeps and the facts graph reads exactly establishes, beside
        /// the declaration: the facts a comparison inside this conjunct is lowered onto its stored form by.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A lowering is an equivalence where its fact holds, and the facts hold wherever the siblings do — which is every
        /// row the filter keeps, since the conjunct is decided only where they hold. The conjunct's own facts are not
        /// among them: a comparison never certifies its own stored form. Nor are a coarse sibling's, which rest on its
        /// reading's <c>Kept</c> alone: a UUID comparison whose stored form only the partition key's cast to text would
        /// establish is not lowered, and is rechecked where it is not sent.
        /// </para>
        /// <para>
        /// <b>The siblings the rewrite keeps, not every sibling.</b> A deletion and a lowering are each sound on the
        /// statement they are asked of, and the rewrite does both: the second is asked of the statement the first leaves.
        /// Asked of every sibling, a conjunct deleted because this one implies it would lend this one
        /// its facts — the conjunct certifying itself through a sibling it had made redundant, the shape #117 forbids one
        /// step removed — and the lowering would be an equivalence only where a conjunct no longer applied holds.
        /// </para>
        /// <para>
        /// <b>A conjunct the deletions drop is lowered in the planning form alone</b>
        /// (<see cref="CosmosFactRewriter.Planned"/>), which deletes nothing: every sibling as written stands beside it there,
        /// so it leans on every one the facts graph reads exactly.
        /// </para>
        /// </remarks>
        public JsonFactSet Siblings(int conjunct)
        {
            lock (_lock)
            {
                var (scope, index) = Remaining;
                _siblings ??= new JsonFactSet?[Conjuncts.Count];
                return _siblings[conjunct] ??= index[conjunct] >= 0
                    ? scope.Facts(OracleLicence.Siblings(index[conjunct]))
                    : Scope.Facts(OracleLicence.Siblings(conjunct));
            }
        }

        /// <summary>
        /// The statement the rewrite leaves: every conjunct <see cref="Redundant"/> does not delete, and where each of the
        /// condition's conjuncts stands in it.
        /// </summary>
        (CosmosStatementScope Scope, int[] Index) Remaining
        {
            get
            {
                lock (_lock)
                {
                    if (_remaining is { } remains)
                        return remains;

                    var redundant = Redundant;
                    var index = new int[Conjuncts.Count];
                    var remaining = new List<RexNode>();

                    for (var i = 0; i < Conjuncts.Count; i++)
                    {
                        index[i] = redundant.Contains(i) ? -1 : remaining.Count;
                        if (index[i] >= 0)
                            remaining.Add(Conjuncts[i]);
                    }

                    // Nothing deleted, nothing to read again: the statement is the one every question so far was asked of.
                    var scope = redundant.Count == 0 ? Scope : Oracle.Admit(_loading.Statement(remaining));
                    return (_remaining = (scope, index)).Value;
                }
            }
        }

        // ── Inside a CASE: the kept siblings and the arm's conditions ────────────────────────────────────────────────

        /// <summary>
        /// Returns what holds where an arm of a <c>CASE</c> inside a conjunct is read: every sibling the rewrite keeps that
        /// the facts graph reads exactly, and the leading conditions the arm is read under that it reads exactly.
        /// </summary>
        /// <remarks>A conjunct the deletions drop is read in the planning form alone, beside every sibling as written the facts
        /// graph reads exactly, as <see cref="Siblings"/> reads it.</remarks>
        /// <param name="conjunct">The conjunct the <c>CASE</c> is part of.</param>
        /// <param name="conditions">The conditions of the arms it is nested in, outermost first.</param>
        public JsonFactSet Within(int conjunct, IReadOnlyList<RexNode> conditions)
        {
            var (scope, index) = Remaining;
            var read = conditions.Select(_loading.Read).ToArray();
            return index[conjunct] >= 0 ? scope.Facts(OracleLicence.Arm(index[conjunct], read)) : Scope.Facts(OracleLicence.Arm(conjunct, read));
        }

        /// <summary>
        /// Determines whether an arm of a <c>CASE</c> is read under conditions its siblings contradict, so that it is never
        /// read and the <c>CASE</c> answers its <c>ELSE</c>, and nothing in the WHERE as written raises, so that a
        /// <c>FALSE</c> written for it in the text sent answers as the arm does (<see cref="OracleLicence.NeverRead"/>).
        /// </summary>
        /// <remarks>
        /// Of the statement as written, not the one the deletions leave. A deleted conjunct is no longer evaluated, and
        /// where the <c>FALSE</c> then decides the filter, a gate that never saw it answered no rows where it raises.
        /// Assuming it is sound, as it is not for a lowering (<see cref="Siblings"/>): the <c>FALSE</c> stands only in a
        /// positive position, so the rewritten conjunct is true only where the conjunct as written is, which with the kept
        /// siblings implies every deleted one.
        /// </remarks>
        public bool NeverWithin(int conjunct, IReadOnlyList<RexNode> conditions) =>
            Scope.IsContradictory(OracleLicence.NeverRead(conjunct, conditions.Select(_loading.Read).ToArray()));

        // ── A weakening beside what is applied ───────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Determines whether a weakening is one of this statement's own conjuncts, read through its loading: the split
        /// rule pushes none, since a weakening a filter of pushed weakenings did not admit is weakened there, and where to
        /// itself would be pushed under that filter for ever (h15). Equal, not implied: every weakening its own conjunct
        /// implies, which is not applied.
        /// </summary>
        public bool IsOwn(RexNode weakening) => Statement.Conjuncts.Contains(_loading.Read(weakening));

        /// <summary>
        /// Determines whether a weakening pushed beside this statement adds nothing to what is applied there: its admitted
        /// conjuncts, what the filters beneath apply, beneath a projection too, and the weakenings pushed before it, and the
        /// declaration.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A weakening is derived from a conjunct left above, and the filter above is what the split rule matches next;
        /// answered no where it is applied, the same weakening is pushed under itself for ever. And one the declaration
        /// implies — a definedness test of a path every document holds — restricts nothing, and pushed it only makes a
        /// filter a host may plan in process, where the service's test has no body.
        /// </para>
        /// <para>
        /// Which of this statement's conjuncts count is the licence's (<see cref="OracleLicence.Applied"/>): the admitted
        /// ones. What lies beneath is the plan's, which the rule walks. Over the same binding it is read through this
        /// statement's loading, so a weakening spelled as a conjunct beneath is that conjunct's term. So it rests on nothing
        /// the engine might not finish: a predicate a scope assumes is always true there, read off what the scope assumes
        /// before any run (<see cref="StatementTerms"/>), and so is anything a scope that keeps no row is asked. What a run
        /// adds is what the conjuncts beneath imply beyond spelling the weakening themselves. Each is assumed however the
        /// facts graph reads it, exactly or coarsely: a wrong answer here only declines a push, never a row, so the rule that
        /// a conjunct is deleted only beside siblings it reads exactly does not reach it.
        /// </para>
        /// <para>
        /// <b>Beneath a projection, through the rows it reads.</b> Every row a projection returns is a row its input
        /// returned, so what a filter beneath it applies holds of the document behind each; but it is written over the
        /// input's ordinals, not this statement's. Each such conjunct is read through a reader of the relation it reads
        /// (<see cref="CosmosPredicateLoader.Loading.Through"/>), in this statement's numbering: a path it reads is this
        /// statement's term, and what the loader cannot read is numbered beside that relation, never one of this
        /// statement's opaque terms. Assumed, it can only make a weakening applied that was not, so a push is declined,
        /// never added. Where the projection's columns carry everything such a conjunct reads, it is also written over
        /// them: over this statement's rows it is among <paramref name="beneath"/>, read through this statement's loading,
        /// so that a typed or text column is one term above the projection and beneath it, and one node the loader cannot
        /// read one term; over the rows of a projection met beneath another, beside the relation that projection is met
        /// in (<see cref="BoundConjunct"/>).
        /// </para>
        /// </remarks>
        /// <param name="weakening">The weakening.</param>
        /// <param name="beneath">What the filters beneath apply, what a filter beneath a projection there applies written
        /// over its columns, and the weakenings pushed before this one, over the same binding.</param>
        /// <param name="across">What the filters beneath a projection apply, each conjunct beside the relation it reads and
        /// that relation's binding.</param>
        /// <returns><c>true</c> where the weakening adds nothing to what is applied.</returns>
        public bool IsApplied(RexNode weakening, IReadOnlyList<RexNode> beneath, IReadOnlyList<BoundConjunct>? across = null)
        {
            var verdict = Scope.Judge(_loading.Read(weakening), OracleLicence.Applied(beneath.Select(_loading.Read)
                .Concat((across ?? Array.Empty<BoundConjunct>()).Select(b => _loading.Through(b.Relation, b.Fields, b.Readings).Read(b.Conjunct)))
                .ToArray()));
            return verdict.AlwaysTrue || verdict.Contradictory;
        }

        /// <summary>
        /// A conjunct a filter beneath a projection applies, beside the relation it reads and that relation's binding, which
        /// it is read through (<see cref="IsApplied"/>).
        /// </summary>
        /// <param name="Conjunct">The conjunct, over the relation's rows.</param>
        /// <param name="Relation">The relation the conjunct reads, compared by reference: the projection's input, or, where
        /// it is written over the columns of a projection met beneath another, the relation that projection is met in. Two
        /// projections over one input read one set of rows.</param>
        /// <param name="Fields">The ordinal-to-path binding of that relation.</param>
        /// <param name="Readings">How each of those fields is read.</param>
        internal readonly record struct BoundConjunct(RexNode Conjunct, object Relation, IReadOnlyList<CosmosPath?> Fields, IReadOnlyList<CosmosReading> Readings);

    }

}
