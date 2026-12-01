using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;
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
    /// Generate mode's values (spec g02): the templates spell a form for every pair they are asked of, or the inert
    /// sentinel, and the translator's own spelling where it writes one; a price orders totally; the weakening's assembly
    /// joins, flattens and folds as Kleene's identities say; and the primitives that hold what may be sent and what the Rex
    /// builder writes follow their rows.
    /// </summary>
    public sealed class RenderingTemplatesTests
    {

        static readonly string Path = SqlValue.Spell(LabelPath), Other = SqlValue.Spell(KindPath);

        /// <summary>
        /// Statements whose one conjunct the translator writes, each with the template whose form its text is: those whose
        /// reader, test and position no one-atom conjunct of the check run sends, which the run's own conjuncts hold the rest of.
        /// </summary>
        /// <summary>
        /// Every template at both positions over every atom the inputs load and a synthetic atom of every shape and literal
        /// beside them spells without throwing; and every pair the rows ask spells a form, not the sentinel, over a plain
        /// atom of the shape.
        /// </summary>
        [Fact]
        public void SpellIsTotal()
        {
            var loaded = AtomsOf(RenderingCheckRun.PerPullRequest.Value.Irs.Values);
            loaded.Should().NotBeEmpty();
            var atoms = loaded.Concat(Synthetic(plain: false).Select(a => (a, Path))).ToList();
            var thrown = new List<string>();
            foreach (var (atom, path) in atoms)
                foreach (var id in System.Enum.GetValues<TemplateId>())
                    foreach (var pos in System.Enum.GetValues<RenderPosition>())
                    {
                        try
                        {
                            ProbeRows.Spell(id, pos, atom, path);
                        }
                        catch (Exception e)
                        {
                            thrown.Add($"{id} at {pos} over {atom}: {e.Message}");
                        }
                    }

            thrown.Should().BeEmpty();

            var asked = Synthetic(plain: true)
                .SelectMany(atom => Measured.Fits
                    .Where(fit => fit.Shape == RenderingTemplates.ShapeOf(atom))
                    .SelectMany(fit => RenderingTemplateRows.Templates
                        .Where(row => row.Item1 == fit.Item1)
                        .Select(row => (Id: fit.Item1, Pos: row.Item2, Atom: atom))));
            asked.Should().NotBeEmpty();
            asked.Where(a => ProbeRows.Spell(a.Id, a.Pos, a.Atom, Path).Kind == ServiceFormKind.Opaque).Select(a => $"{a.Id} at {a.Pos} over {a.Atom}").Should().BeEmpty();
            TestContext.Current.TestOutputHelper?.WriteLine($"{loaded.Count} atoms loaded, {atoms.Count} in all; {asked.Count()} pairs asked of plain atoms; {Measured.Fits.Count} fits rows");
        }

        /// <summary>
        /// S's vocabulary reads no atom of a comparison with a parameter of what it reads, by any operator, over the text, a
        /// <c>RETURNING</c> or a raw value, where the facts graph's vocabulary reads one of its path: S reads the comparison
        /// as an atom of the pair of the path and the parameter's place, where the reading is of a kind (3B), and a raw value
        /// through no column, of none, pairs with nothing.
        /// </summary>
        [Fact]
        public void SReadsAComparisonWithAParameterAsAnAtomOfItsPairAlone()
        {
            foreach (var op in new[] { "=", "<>", "<", "<=", ">", ">=" })
                foreach (var (value, type, paired) in new[] { (Text(LabelPath), "VARCHAR", true), (Typed(LabelPath, "BIGINT"), "BIGINT", true), (Raw(LabelPath), "VARCHAR", false) })
                {
                    var compared = Cmp(value, op, Param(0, type));
                    Saturation.PredicateVocabularyTests.AtomsIn(compared).Should().ContainSingle(compared.ToString()).Which.Parameter.Should().BeTrue();
                    AtomsOf([compared]).Should().BeEmpty(compared.ToString());

                    using var bundle = ProbeTheory.Open(RenderingCheckRun.AssertedSet);
                    bundle.Write(compared);
                    bundle.Run().StopReason.Should().Be(Eggnog.RunStopReason.Completed);
                    var atoms = bundle.Scope.Rows(ProbeTheory.Ir.Atom).Select(r => (PredicateAtom)r.Keys[2]).ToList();
                    if (paired)
                        atoms.Should().ContainSingle(compared.ToString()).Which.Against.Should().Be(PredicateAtom.ParameterReader(type));
                    else
                        atoms.Should().BeEmpty("the raw value through no column is of no kind");
                }
        }

        /// <summary>
        /// The parameter templates spell a comparison with a parameter over its pair's spelling, the path's and the
        /// parameter's own (3B): beside the parameter's null test, at <c>Pos</c> where it is not null and beneath a <c>NOT</c>
        /// where it is; restricted to the path holding a value of the reading's type and the parameter not null; completed;
        /// and the literal's string branch with the parameter for its literal, at <c>Pos</c> over a text reading's inequality
        /// or ordering. Every <c>fits</c> row naming a parameter's reading is asked of a pair of its shape and spells a form, not
        /// the sentinel; and none names a parameter's reading on the left, since no atom the loader builds has one there.
        /// </summary>
        [Fact]
        public void TheParameterTemplatesSpellTheComparisonBesideTheParametersNullTest()
        {
            var (parameter, pair) = (PlaceSpellings.Parameter(0), PlaceSpellings.Of(Path, PlaceSpellings.Parameter(0)));
            var atom = PredicateAtom.CompareReadings(PredicateAtom.TextReader, PredicateAtom.NotEqual, PredicateAtom.ParameterReader("VARCHAR"));
            var (core, unbound) = (ServiceForm.ComparePathsOf(CosmosServiceTest.NotEqual, Path, parameter), ServiceForm.TestOf(CosmosServiceTest.IsNull, parameter));
            var (defined, isNull, primitive) = (ServiceForm.TestOf(CosmosServiceTest.IsDefined, Path), ServiceForm.TestOf(CosmosServiceTest.IsNull, Path), ServiceForm.TestOf(CosmosServiceTest.IsPrimitive, Path));
            ProbeRows.Spell(TemplateId.ComparePaths, RenderPosition.Pos, atom, pair).Should().Be(core);
            ProbeRows.Spell(TemplateId.ParameterGuarded, RenderPosition.Pos, atom, pair).Should().Be(All(Negated(unbound), core));
            ProbeRows.Spell(TemplateId.ParameterGuarded, RenderPosition.Neg, atom, pair).Should().Be(Any(core, unbound));
            ProbeRows.Spell(TemplateId.ParameterRestricted, RenderPosition.Pos, atom, pair).Should().Be(All(defined, Negated(isNull), primitive, Negated(unbound), core));
            ProbeRows.Spell(TemplateId.ParameterCompleted, RenderPosition.Neg, atom, pair).Should().Be(Any(core, isNull, Negated(defined), Negated(primitive), unbound));
            ProbeRows.Spell(TemplateId.ParameterStringBranch, RenderPosition.Pos, atom, pair).Should().Be(All(defined, Any(Negated(ServiceForm.TestOf(CosmosServiceTest.IsString, Path)), core)),
                "the literal's string branch with the parameter for its literal");
            ProbeRows.Spell(TemplateId.ParameterGuarded, RenderPosition.Pos, PredicateAtom.Compare(PredicateAtom.TextReader, PredicateAtom.NotEqual, JsonValues.Of("x")), Path).Kind
                .Should().Be(ServiceFormKind.Opaque, "a parameter template spells no comparison with a literal");

            Measured.Fits.Should().NotContain(f => f.Shape.StartsWith(PredicateAtom.ParameterReaders + ":", StringComparison.Ordinal), "no atom has a parameter's reading on the left");
            var asked = Measured.Fits.Where(f => f.Shape.Contains(RenderingTemplates.ReadingKind + PredicateAtom.ParameterReaders + ":", StringComparison.Ordinal)).ToList();
            asked.Select(f => f.Item1).Distinct().Should().BeEquivalentTo([TemplateId.ComparePaths, TemplateId.ParameterGuarded, TemplateId.ParameterRestricted, TemplateId.ParameterCompleted,
                TemplateId.ParameterStringBranch]);
            foreach (var (id, shape) in asked)
            {
                var parts = shape.Split('/');
                var fitted = PredicateAtom.CompareReadings(parts[0], parts[1], parts[2].Substring(RenderingTemplates.ReadingKind.Length));
                foreach (var pos in RenderingTemplateRows.Templates.Where(t => t.Item1 == id).Select(t => t.Item2))
                    ProbeRows.Spell(id, pos, fitted, pair).Kind.Should().NotBe(ServiceFormKind.Opaque, $"{id} at {pos} over {shape}");
            }
        }

        /// <summary>
        /// Every one-atom conjunct the check run's statements send — S's print — is the form some template spells for that
        /// atom, most of them the one the translator wrote it by, A1–A4, beneath its <c>NOT</c> where an atom stands at
        /// <c>Neg</c>. Since the switch (h15) the translator writes no atom S reads: S's vocabulary reads no atom of a comparison
        /// with a parameter (<see cref="SReadsAComparisonWithAParameterAsAnAtomOfItsPairAlone"/>), whose conjunct the translator
        /// writes until the switch, and an opaque conjunct holds none. S sends a
        /// <c>CASE</c>, a constant, a comparison of two readings and an atom over a computed place too, which hold no one atom
        /// of one path a template spells: their forms are its rules'.
        /// </summary>
        [Fact]
        public void EverySentAtomIsATemplatesForm()
        {
            var run = RenderingCheckRun.PerPullRequest.Value;
            var sent = run.Conjuncts.Where(c => c.Site == 2 && c.Skip is null && Atom(run.Irs[c.Ir]) is not (SqlPredicate.And or SqlPredicate.Or or SqlPredicate.Not or SqlPredicate.Opaque))
                .DistinctBy(c => c.Ir + " " + c.Text).Where(c => Atom(run.Irs[c.Ir]) is var atom && atom.Subterms.Any(t => t is SqlPredicate.Case or SqlPredicate.Constant) == false
                    && atom.Computed.Any() == false && AtomsOf([atom]).Count == 1)
                .Select(c => (c.Input, c.Name, c.Text, Ir: run.Irs[c.Ir], Forms: Respelled(run.Irs[c.Ir], c.Text, c.Bound!))).ToList();
            var other = sent.Where(c => c.Forms.Spelled.Equals(c.Forms.Read) == false).ToList();
            TestContext.Current.TestOutputHelper?.WriteLine($"{sent.Count} one-atom conjuncts sent, {other.Count} by another template than the translator's: " + string.Join("; ", other.Select(c => $"{c.Input} {c.Name} {c.Text}")));
            sent.Should().HaveCountGreaterThan(100);
            other.Where(c => System.Enum.GetValues<TemplateId>().Any(id => Spelled(c.Ir, id, c.Ir is SqlPredicate.Not ? RenderPosition.Neg : RenderPosition.Pos).Text == c.Forms.Read.Text) == false)
                .Select(c => $"{c.Input} {c.Name}: {c.Text} read {c.Forms.Read}, no template's").Should().BeEmpty();
        }

        /// <summary>A conjunct's atom: itself, or beneath one <c>NOT</c>.</summary>
        static SqlPredicate Atom(SqlPredicate conjunct) => conjunct is SqlPredicate.Not not ? not.Operand : conjunct;

        /// <summary>The template the translator writes an atom's conjunct by: the inequality and the null test by their own, the rest bare at <c>Pos</c> and completed at <c>Neg</c>.</summary>
        static TemplateId Template(SqlPredicate conjunct) => (conjunct is SqlPredicate.Not, Atom(conjunct)) switch
        {
            (_, SqlPredicate.IsNull) => TemplateId.NullTest,
            (false, SqlPredicate.Compare { Op: PredicateAtom.NotEqual }) => TemplateId.Restricted,
            (true, SqlPredicate.Compare { Op: not PredicateAtom.NotEqual } or SqlPredicate.In) => TemplateId.Completed,
            _ => TemplateId.Bare,
        };

        static ServiceForm Spelled(SqlPredicate conjunct, TemplateId template, RenderPosition pos)
        {
            var (atom, path) = AtomsOf([Atom(conjunct)]).Single();
            return ProbeRows.Spell(template, pos, atom, path);
        }

        /// <summary>What the template spells for a conjunct's atom at its position, beside the text read back, beneath its <c>NOT</c> at <c>Neg</c>.</summary>
        static (ServiceForm Spelled, ServiceForm Read) Respelled(SqlPredicate conjunct, string text, IReadOnlyList<Adapter.Sql.CosmosParameter> parameters)
        {
            var (pos, read) = (conjunct is SqlPredicate.Not ? RenderPosition.Neg : RenderPosition.Pos, CosmosSqlFormReader.Read(text, parameters).Form);
            return (Spelled(conjunct, Template(conjunct), pos), pos == RenderPosition.Neg ? ServiceForm.Strip(read) : read);
        }

        /// <summary>
        /// No template writes two string orderings of one path: the pair <c>parted</c> rule reads only a claim's
        /// <c>conjunct</c> rows, so a template that wrote a range would never be held to <c>Range</c>.
        /// </summary>
        [Fact]
        public void NoTemplateWritesTwoOrderingsOfOnePath() => Synthetic(plain: false)
            .SelectMany(atom => System.Enum.GetValues<TemplateId>()
                .SelectMany(id => System.Enum.GetValues<RenderPosition>()
                    .Select(pos => ProbeRows.Spell(id, pos, atom, Path))))
            .Where(f => f.Subforms.Count(g => RenderingPrimitives.StringOrdering.Function(g)) > 1).Select(f => f.Text).Should().BeEmpty();

        /// <summary>
        /// A price orders by nodes, then text, a total order agreeing with equality, every real price below
        /// <see cref="Priced.None"/>; a form's nodes count its leaves, its negations and its connectives.
        /// </summary>
        [Fact]
        public void PricedIsATotalOrder()
        {
            var (a, b) = (ServiceForm.CompareOf(CosmosServiceTest.Equal, Path, JsonValues.Of("a")), ServiceForm.TestOf(CosmosServiceTest.IsDefined, Path));
            var forms = new[] { a, b, ServiceForm.NotOf(b), All(b, a), Any(b, ServiceForm.NotOf(a)), All(b, Any(a, b), ServiceForm.NotOf(a)), ServiceForm.ConstantOf(true) };
            forms.Select(f => f.Nodes).Should().Equal(1, 1, 2, 3, 4, 8, 1);

            var prices = forms.Select(Priced.Of).Append(Priced.None).Append(new Priced(9, a)).Append(Priced.None with { }).ToList();
            foreach (var p in prices)
                foreach (var q in prices)
                {
                    (p.CompareTo(q) == 0).Should().Be(p.Equals(q), $"{p} against {q}");
                    Math.Sign(p.CompareTo(q)).Should().Be(-Math.Sign(q.CompareTo(p)));
                    foreach (var r in prices.Where(r => p.CompareTo(q) <= 0 && q.CompareTo(r) <= 0))
                        p.CompareTo(r).Should().BeLessThanOrEqualTo(0, $"{p} ≤ {q} ≤ {r}");
                }

            prices.Where(p => p.Form is not null).Should().OnlyContain(p => p.CompareTo(Priced.None) < 0);
            prices.Order().Select(p => p.Form?.Text).Should().Equal(a.Text, b.Text, "true", "(NOT " + b.Text + ")", All(b, a).Text, Any(b, ServiceForm.NotOf(a)).Text, forms[5].Text, a.Text, null, null);
            (RenderingPrimitives.PricedIsReal.Function(Priced.None), RenderingPrimitives.PricedIsReal.Function(Priced.Of(a))).Should().Be((false, true));
            Priced.FormOf(Priced.None).Kind.Should().Be(ServiceFormKind.Opaque);
            Priced.FormOf(Priced.Of(a)).Should().Be(a);

            var implied = ValueSet.Of(a, ServiceForm.NotOf(b));
            foreach (var p in prices)
                (RenderingPrimitives.BestIsImplied.Function(p, implied), RenderingPrimitives.BestIsNotImplied.Function(p, implied)).Should().Be(
                    (p.Form is { } f && implied.Contains(f), p.Form is not { } g || implied.Contains(g) == false), p.ToString());
        }

        /// <summary>
        /// A junction is written as its arms stand (<see cref="ServiceForm.Paired"/>), a best's and a weakening's alike, and
        /// what S's regroup and units rules rewrite it to, the cheapest kept (<see cref="Priced.Cheapest"/>), flattens a member
        /// of its connective, keeps one of each part in the arms' order and folds Kleene's constants at either position:
        /// fewer nodes where a copy or a constant goes, fewer groups where a junction is flattened (G4). A leaf's implied set
        /// is gathered in order by its position's connective, its identity where it is empty.
        /// </summary>
        [Fact]
        public void APairRegroupedAndFoldedFlattensKeepsOnePerPartAndFoldsConstants()
        {
            var (a, b, c) = (ServiceForm.TestOf(CosmosServiceTest.IsDefined, Path), ServiceForm.CompareOf(CosmosServiceTest.NotEqual, Path, JsonValues.Of("x")), ServiceForm.TestOf(CosmosServiceTest.IsString, Path));
            var (yes, no) = (ServiceForm.ConstantOf(true), ServiceForm.ConstantOf(false));
            var (and, or) = (CosmosServiceTest.And, CosmosServiceTest.Or);

            foreach (var (connective, l, m, joined) in new[]
            {
                (and, All(a, b), All(b, c), All(a, b, c)), (and, a, Any(b, c), All(a, Any(b, c))), (or, Any(c, a), All(a, b), Any(c, a, All(a, b))),
                (and, b, b, b), (and, All(a, b), a, All(a, b)), (or, Any(a, Any(b, c)), c, Any(a, b, c)),
                (and, yes, a, a), (and, a, no, no), (or, no, a, a), (or, a, yes, yes), (and, yes, yes, yes), (or, no, no, no), (and, no, yes, no),
            })
            {
                var paired = ServiceForm.Paired(connective, l, m);
                paired.Members.Should().Equal([l, m], "a junction is the arms as they stand");
                Rewritten(paired).Should().Be(joined, $"{l} {connective} {m}");
                if (joined.Equals(paired) == false)
                    Priced.Of(joined).CompareTo(Priced.Of(paired)).Should().BeNegative($"{joined} is priced below {paired}");

                if (new[] { joined, l, m }.Any(f => f.Subforms.Any(s => s.Kind == ServiceFormKind.Constant)))
                    continue;

                var grouped = RenderingPrimitives.FormIsGrouped.Function(paired);
                (grouped ? ServiceForm.Regrouped(paired) : paired).Should().Be(joined, $"{paired} regrouped");
            }

            ServiceForm.Paired(CosmosServiceTest.Not, a, b).Kind.Should().Be(ServiceFormKind.Opaque, "only a junction pairs");
            ServiceForm.Gathered(CosmosServiceTest.Not, ValueSet.Of(a, b), true).Kind.Should().Be(ServiceFormKind.Opaque, "only a junction gathers");

            // Flattened, a junction has as many nodes and one group fewer; with a copy gone, fewer nodes too.
            var (nested, flat) = (All(a, All(b, c)), All(a, b, c));
            (nested.Nodes, nested.Groups, flat.Nodes, flat.Groups).Should().Be((5, 2, 5, 1));
            Priced.Of(flat).CompareTo(Priced.Of(nested)).Should().BeNegative("of one size, the flatter is kept, whatever its text");
            Priced.Of(All(b, All(c, a))).CompareTo(Priced.Of(All(b, c, a))).Should().BePositive();

            var notNull = ServiceForm.NotOf(ServiceForm.TestOf(CosmosServiceTest.IsNull, Path));
            var implied = ValueSet.Of(b, a, All(a, notNull, b));
            ServiceForm.Gathered(and, implied, true).Members.Should().Equal([.. implied], "gathered as they stand, in the set's order");
            Rewritten(ServiceForm.Gathered(and, implied, true)).Should().Be(All([.. implied.AsEnumerable().SelectMany(f => f.Kind == ServiceFormKind.And ? f.Flat : [f]).Distinct()]));
            Rewritten(ServiceForm.Gathered(or, implied, false)).Should().Be(Any([.. implied]));
            (ServiceForm.Gathered(and, ValueSet<ServiceForm>.Empty, true), ServiceForm.Gathered(or, ValueSet<ServiceForm>.Empty, false)).Should().Be((yes, no));
            ServiceForm.Gathered(or, ValueSet.Of(a), false).Should().Be(a);
        }

        /// <summary>
        /// What S's units and regroup rules rewrite a junction to at one node, the cheapest kept as the weakening's lattice
        /// keeps it: every regrouping of a grouped form and every fold of one holding a unit of its connective, from Kleene's
        /// rows (<see cref="KleeneTables.Units"/>), until none is new.
        /// </summary>
        static ServiceForm Rewritten(ServiceForm form)
        {
            var (seen, frontier) = (new HashSet<ServiceForm> { form }, new Queue<ServiceForm>([form]));
            while (frontier.TryDequeue(out var f))
            {
                var next = KleeneTables.Units.Where(u => RenderingPrimitives.FormHeads.Function(f, u.Connective) && RenderingPrimitives.FormHolds.Function(f, ServiceForm.ConstantOf(u.Constant)))
                    .Select(u => ServiceForm.Unit(f, u.Constant, u.Absorbs));
                if (RenderingPrimitives.FormIsGrouped.Function(f))
                    next = next.Append(ServiceForm.Regrouped(f));

                foreach (var g in next.Where(seen.Add))
                    frontier.Enqueue(g);
            }

            return seen.Aggregate(Priced.Cheapest.Merge);
        }

        /// <summary>Negating folds both constants and strips one <c>NOT</c>; presence is <c>IS_DEFINED</c>, beneath a <c>NOT</c> its negation.</summary>
        [Fact]
        public void NegatedFoldsBothConstants()
        {
            var a = ServiceForm.TestOf(CosmosServiceTest.IsDefined, Path);
            (ServiceForm.Negated(ServiceForm.ConstantOf(true)), ServiceForm.Negated(ServiceForm.ConstantOf(false))).Should().Be((ServiceForm.ConstantOf(false), ServiceForm.ConstantOf(true)));
            (ServiceForm.Negated(a), ServiceForm.Negated(ServiceForm.NotOf(a))).Should().Be((ServiceForm.NotOf(a), a));
            (ServiceForm.Presence(Path, RenderPosition.Pos), ServiceForm.Presence(Path, RenderPosition.Neg)).Should().Be((a, ServiceForm.NotOf(a)));
        }

        /// <summary>
        /// A literal with an unpaired surrogate is never sendable, at any depth, as <c>CosmosEncodable</c> says of it; a
        /// string ordering whose literal holds a supplementary or a high-band character is not either, and is beside an
        /// equality, which parts no range. What S's lifts read, each set's from the rows its rules read (G1): the classes no
        /// parameter is sent holding on a target the set serves (<c>Service.LoneSurrogateParameterIsNeverSent</c>), and the
        /// bands its string comparators rank apart (<c>Service.StringOrderIsCodePoint</c>), against a form's literals.
        /// </summary>
        [Fact]
        public void ALoneSurrogateLiteralIsNotSendable()
        {
            foreach (var set in new[] { RenderingSet.Production, RenderingSet.Emulator, RenderingSet.Portable })
            {
                var (unsendable, bands) = (ProbeTheory.Theory.Get(ProbeTheory.Unsendable.Of(set)), ProbeTheory.Theory.Get(ProbeTheory.PartingBands.Of(set)));
                unsendable.AsEnumerable().Should().Equal([JsonValues.UnpairedClass], set.ToString());
                bands.AsEnumerable().Should().BeEquivalentTo([JsonValues.SurrogateBand, JsonValues.HighBand], set.ToString());
                AreSendable(form => RenderingTheory.LiteralClasses(form).Overlaps(unsendable) == false && RenderingTheory.OrderedLiteralClasses(form).Overlaps(bands) == false);
            }

            ProbeTheory.Theory.Get(ProbeTheory.Unsendable.Of(RenderingSet.Calcite)).IsEmpty.Should().BeTrue("Calcite is sent nothing");
        }

        static void AreSendable(Func<ServiceForm, bool> sendable)
        {
            bool Sendable(CosmosServiceTest op, string literal, bool nested = false) =>
                sendable(nested ? Any(ServiceForm.TestOf(CosmosServiceTest.IsNull, Path), ServiceForm.CompareOf(op, Path, JsonValues.Of(literal))) : ServiceForm.CompareOf(op, Path, JsonValues.Of(literal)));

            foreach (var text in new[] { "\uD800", "a\uDC00", "\uDE00\uD83D", "x\uD83D" })
            {
                (JsonValues.IsEncodable(text), CosmosEncodable.IsEncodable(text)).Should().Be((false, false));
                (Sendable(CosmosServiceTest.Equal, text), Sendable(CosmosServiceTest.Equal, text, nested: true)).Should().Be((false, false), text);
                sendable(ServiceForm.InOf(Path, ValueSet.Of(JsonValues.Of("ok"), JsonValues.Of(text)))).Should().BeFalse();
            }

            foreach (var text in new[] { "", "bikes", "a😀b", "", "é" })
                (JsonValues.IsEncodable(text), CosmosEncodable.IsEncodable(text), Sendable(CosmosServiceTest.Equal, text)).Should().Be((true, true, true), text);

            (Sendable(CosmosServiceTest.Less, "a😀b"), Sendable(CosmosServiceTest.GreaterOrEqual, "", nested: true), Sendable(CosmosServiceTest.Greater, "ébikes"))
                .Should().Be((false, false, true), "a supplementary or high-band bound may part the orders; one of U+0080 to U+D7FF does not");
            sendable(ServiceForm.CompareOf(CosmosServiceTest.Less, Path, JsonValues.Of(30m))).Should().BeTrue();
        }

        /// <summary>
        /// The Rex builder writes a string comparison over any reader, an ordering over a <c>VARIANT</c> field among them, a
        /// number over a <c>RETURNING</c> of a number type,
        /// never over a cast of the text nor <c>RETURNING DECIMAL</c>, which parse a string the service compares as none, a
        /// boolean over <c>RETURNING BOOLEAN</c> alone, every type test over any reading, a call's among them; a comparison with
        /// a parameter (3B) through the text or the raw value cast to <c>VARCHAR</c>, and only beside <c>NOT IS_STRING</c> of its
        /// path in an <c>OR</c>, never bare, beside <c>IS_STRING</c> in an <c>AND</c>, against an anchor or beside its null test,
        /// and no test of a parameter; constants and the connectives over them; nothing else. What Calcite answers of a member
        /// written over a field or a call is not the grammar's: the filter beneath proves the Rex again and drops what it declines.
        /// </summary>
        [Fact]
        public void RexWritableFollowsTheGrammar()
        {
            bool Writes(ServiceForm form, string reader) => RenderingPrimitives.RexWritable.Function(form, PredicateAtom.IsNull(reader), RenderingRexGrammar.Written);
            ServiceForm Compare(string literal) => ServiceForm.CompareOf(CosmosServiceTest.Greater, Path, literal);
            var (text, raw, integer, boolean, cast) = (PredicateAtom.TextReader, PredicateAtom.RawReader, PredicateAtom.TypedReader("INTEGER"), PredicateAtom.TypedReader("BOOLEAN"),
                PredicateAtom.CastReader("DOUBLE", PredicateAtom.TextReader));
            var (parameter, anchored) = (ServiceForm.ComparePathsOf(CosmosServiceTest.NotEqual, Path, PlaceSpellings.Parameter(0)), ServiceForm.ComparePathsOf(CosmosServiceTest.Less, Path, PlaceSpellings.Anchor(0)));
            var (notString, defined) = (ServiceForm.NotOf(ServiceForm.TestOf(CosmosServiceTest.IsString, Path)), ServiceForm.TestOf(CosmosServiceTest.IsDefined, Path));

            var (s, n, f, t) = (JsonValues.Of("x"), JsonValues.Of(30m), JsonValues.Of(2.5m), JsonValues.Of(true));
            var cases = new (ServiceForm Form, string Reader, bool Writes)[]
            {
                (Compare(s), text, true), (Compare(s), raw, true), (Compare(s), integer, true), (Compare(s), cast, true),
                (Compare(n), integer, true), (Compare(f), PredicateAtom.TypedReader("DOUBLE"), true), (Compare(f), cast, false), (Compare(n), PredicateAtom.TypedReader("DECIMAL"), false),
                (Compare(n), PredicateAtom.CastReader("INTEGER", PredicateAtom.TextReader), false),
                (Compare(n), text, false), (Compare(n), raw, false), (Compare(n), boolean, false), (Compare(n), PredicateAtom.CastReader("VARCHAR", raw), false),
                (Compare(t), boolean, true), (Compare(t), raw, false), (Compare(t), text, false), (Compare(JsonValues.NullValue), raw, false),
                (ServiceForm.InOf(Path, ValueSet.Of(s, JsonValues.Of("y"))), raw, true), (ServiceForm.InOf(Path, ValueSet.Of(s, n)), raw, false), (ServiceForm.InOf(Path, ValueSet.Of(s, n)), integer, true),
                (ServiceForm.ConstantOf(false), raw, true), (ServiceForm.BareOf(Path), boolean, false), (ServiceForm.OpaqueOf("IS_STRING(c.x)", ValueSet.Of(Path)), raw, false),
                (All(ServiceForm.TestOf(CosmosServiceTest.IsNumber, Path), Any(ServiceForm.NotOf(Compare(n)), ServiceForm.ConstantOf(true))), integer, true),
                (All(ServiceForm.TestOf(CosmosServiceTest.IsNumber, Path), Any(ServiceForm.NotOf(Compare(n)), ServiceForm.ConstantOf(true))), cast, false),
                (All(ServiceForm.TestOf(CosmosServiceTest.IsNumber, Path), Any(ServiceForm.NotOf(Compare(n)), ServiceForm.BareOf(Path))), integer, false),
                (ServiceForm.TestOf(CosmosServiceTest.IsNull, Path), PredicateAtom.RawIn("VARIANT"), true), (ServiceForm.TestOf(CosmosServiceTest.IsDefined, Path), PredicateAtom.RawIn("VARCHAR"), true),
                (ServiceForm.TestOf(CosmosServiceTest.IsString, Path), PredicateAtom.CastReader("VARCHAR", PredicateAtom.RawIn("VARIANT")), true),
                (Any(ServiceForm.NotOf(ServiceForm.TestOf(CosmosServiceTest.IsNull, Path)), Compare(s)), PredicateAtom.RawIn("VARIANT"), true), (Compare(s), PredicateAtom.RawIn("VARIANT"), true),
                (ServiceForm.CompareOf(CosmosServiceTest.Equal, Path, s), PredicateAtom.RawIn("VARIANT"), true), (ServiceForm.CompareOf(CosmosServiceTest.NotEqual, Path, s), PredicateAtom.RawIn("VARIANT"), true),
                (Compare(s), PredicateAtom.RawIn("ANY"), true),
                (ServiceForm.TestOf(CosmosServiceTest.IsDefined, Path), PredicateAtom.CallReaders, true),
                (parameter, text, false), (Any(notString, parameter), text, true), (Any(notString, parameter), PredicateAtom.CastReader("VARCHAR", raw), false),
                (All(defined, Any(notString, parameter)), text, true), (Any(notString, parameter), raw, false), (Any(notString, parameter), integer, false),
                (All(ServiceForm.TestOf(CosmosServiceTest.IsString, Path), parameter), text, false), (Any(notString, anchored), text, false),
                (Any(ServiceForm.NotOf(ServiceForm.TestOf(CosmosServiceTest.IsString, Other)), parameter), text, false),
                (Any(notString, ServiceForm.ComparePathsOf(CosmosServiceTest.NotEqual, Path, Other)), text, false),
                (ServiceForm.TestOf(CosmosServiceTest.IsNull, PlaceSpellings.Parameter(0)), text, false),
                (Any(notString, All(ServiceForm.NotOf(ServiceForm.TestOf(CosmosServiceTest.IsNull, PlaceSpellings.Parameter(0))), parameter)), text, false),
            };

            cases.Select(c => (c.Form.Text, c.Reader, Writes(c.Form, c.Reader))).Should().Equal(cases.Select(c => (c.Form.Text, c.Reader, c.Writes)));
            RenderingRexGrammar.Written.Tests.Should().BeEquivalentTo(System.Enum.GetValues<CosmosServiceTest>().Where(test => test is >= CosmosServiceTest.IsDefined and <= CosmosServiceTest.IsArray),
                "every IS_* test the translator writes has an in-process body");
            RenderingRexGrammar.Written.Tests.Where(test => Writes(ServiceForm.TestOf(test, Path), raw) == false).Should().BeEmpty();
            Apache.Calcite.Cosmos.Adapter.Metadata.CosmosRendering.Definition.TestReads.Select(t => t.Reader).Append(PredicateAtom.ElementReader)
                .Where(reader => RenderingRexGrammar.Written.Tests.Any(test => Writes(ServiceForm.TestOf(test, Path), reader) == false)).Should().BeEmpty(
                    "no reading is kept from a test by what its body answers, the filter beneath's to prove");
        }

        /// <summary>The sentinels are inert: claimed for an atom, neither agrees nor is refuted, at either verdict.</summary>
        [Fact]
        public void TheSentinelsAgreeWithNothingAndAreRefutedByNothing()
        {
            var atom = Ne(OracleFixture.Text(LabelPath), "bikes");
            foreach (var sentinel in new[] { Priced.FormOf(Priced.None), ProbeRows.Spell(TemplateId.BooleanAlternatives, RenderPosition.Neg, PredicateAtom.Compare(PredicateAtom.TextReader, "<>", JsonValues.Of("bikes")), Label) })
            {
                sentinel.Kind.Should().Be(ServiceFormKind.Opaque);
                var (equal, implies) = Check(atom, sentinel);
                (equal.Kind, implies.Kind).Should().Be((RenderingVerdictKind.Unproven, RenderingVerdictKind.Unproven), sentinel.Text);
            }
        }

        /// <summary>Each atom of the conjuncts with its path's spelling, read by S's own analysis in a bundle of its own.</summary>
        internal static IReadOnlyList<(PredicateAtom Atom, string Path)> AtomsOf(IEnumerable<SqlPredicate> conjuncts)
        {
            var theory = ProbeTheory;
            using var bundle = theory.Open(RenderingCheckRun.AssertedSet);
            foreach (var conjunct in conjuncts)
                bundle.Write(conjunct);

            bundle.Scope.Run(Schedule.Saturate(theory.Ir.Analyse));
            var spelled = bundle.Scope.Rows(theory.Spelling).ToDictionary(r => r.Keys[0], r => (string)r.Output!);
            return [.. bundle.Scope.Rows(theory.Ir.Atom).Select(r => ((PredicateAtom)r.Keys[2], spelled[r.Keys[1]])).Distinct()];
        }

        /// <summary>
        /// An atom of every reader, test and kind of operand; plain, one ordinary literal of each kind, or with the literals
        /// that test the edges of numbers and the band and surrogate filters beside them.
        /// </summary>
        static IEnumerable<PredicateAtom> Synthetic(bool plain)
        {
            var readers = Measured.Edges.Keys.Concat(new[] { PredicateAtom.CastReader("INTEGER", PredicateAtom.RawReader), "typed:DATE" });
            var literals = plain ? new[] { JsonValues.Of("bikes"), JsonValues.Of("true"), JsonValues.Of(30m), JsonValues.Of(true) }
                : new[] { "bikes", "false", "", "\uD800", "x", "a😀" }.Select(JsonValues.Of)
                    .Concat(new[] { 0m, 2.5m, -1m, 9007199254740993m, decimal.MaxValue, decimal.MinValue, 0.1m, 1.9999999999999999m }.Select(JsonValues.Of))
                    .Concat([JsonValues.Of(true), JsonValues.Of(false), JsonValues.NullValue, JsonValues.Of(1e300)]);
            var points = plain ? [ValueSet.Of(JsonValues.Of("bikes"), JsonValues.Of("shoes"))]
                : new[] { ValueSet<string>.Empty, ValueSet.Of(JsonValues.Of("a")), ValueSet.Of(JsonValues.Of("a"), JsonValues.Of(2m), JsonValues.Of(true)) };

            foreach (var reader in readers)
            {
                foreach (var op in new[] { "=", "<>", "<", "<=", ">", ">=" })
                    foreach (var literal in literals)
                        yield return PredicateAtom.Compare(reader, op, literal);

                foreach (var set in points)
                    yield return PredicateAtom.In(reader, set);

                yield return PredicateAtom.IsNull(reader);
                yield return PredicateAtom.IsDefined(reader);
            }
        }

    }

}
