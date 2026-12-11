using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Sql;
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
    /// Calcite on one cell (<see cref="PredicateAtom.OnCell"/>, and <see cref="PredicateAtom.ParameterOn"/> for a comparison
    /// with a parameter), over <see cref="PredicateAtomTests"/>' grid, <c>BIGINT</c> and the casts it leaves out, and
    /// literals at the rounding boundaries, on the cells of five imports cut at nothing and where the reader's edges row
    /// cuts them.
    /// </summary>
    /// <remarks>
    /// A cell's answer holds of every value in it, as <see cref="IrEval"/> reads the value as each target returns it
    /// (<see cref="Documents.Returned"/>) through each reader the reading stands for: <c>RETURNING</c> and a column for <c>typed</c>, four columns for <c>raw</c> and its cast to text. It is
    /// within the coarse answer on the cell's state, but for what the coarse readings leave out (<c>TODO.md</c>), and a
    /// sub-cell's is within its cell's.
    /// </remarks>
    public sealed class PredicateAtomCellTests
    {

        const string Bigint = "typed:BIGINT";

        /// <summary>The typed readings a computed text place is read by, which read a string as the text does (<c>Calcite.TextPlacesCompareAsTheirStrings</c>).</summary>
        static readonly string[] TextPlaces = [PredicateAtom.TypedReader("VARCHAR"), PredicateAtom.TypedReader("CHAR")];

        /// <summary>The grid's readers, the typed text places, and a raw value and its cast to text through each column (rawtyped).</summary>
        static readonly string[] Readers = [.. PredicateAtomTests.Readers, Bigint, .. TextPlaces,
            .. PredicateAtom.RawColumns.SelectMany(column => new[] { PredicateAtom.RawReader, "cast:VARCHAR:raw" }
                .Select(reader => PredicateAtom.InColumn(reader, column)))];

        /// <summary>Literals where a number's double, its parse and a type's limits part cells.</summary>
        static readonly string[] Boundaries = [Of(9007199254740993m), Of(9007199254740994m), Of(0.1m), Of(2m), Of(2147483648m)];

        /// <summary>What an <c>ANY</c> renders the pool's numbers as, a long's digits and a double's spelling, beside the cast of a raw value to text.</summary>
        static readonly string[] Rendered = [Of("9007199254740993"), Of("9007199254740992"), Of("2147483648"), Of("0.1"), Of("9.007199254740992E15"), Of("9.007199254740994E15"), Of("2.147483648E9"), Of("1.0E30")];

        static readonly JsonDocumentPath A = JsonDocumentPath.Root.Property("a");

        /// <summary>
        /// Nothing known, a declared string, a non-negative integer, a domain, a value excluded, a fraction a decimal's cast
        /// to a double misses, and an integer past 2^53, which the emulator holds as its double where it is written with a
        /// point (<c>Service.IntegralNumbersReadBackAsHeld</c>).
        /// </summary>
        static readonly PathValues[] Imports =
        {
            PathValues.Anything,
            PathValues.OfKinds(ValueSet.Of(StringType)),
            PathValues.Meet(PathValues.OfKinds(ValueSet.Of(IntegerType)), PathValues.Above(Bound.AtLeast(0m))),
            PathValues.OneOf(ValueSet.Of(Of("30"), Of("x"), Of(30m), Of(2.5m), Of(true), NullValue)),
            PathValues.Meet(PathValues.AnythingThere, PathValues.Not(Of("x"))),
            PathValues.OneOf(ValueSet.Of(Of(9007199254740994.4m))),
            PathValues.OneOf(ValueSet.Of(Of(9007199254740993.0m))),
        };

        /// <summary>The values a cell is asked of, beside its witness: the grid's stored values and population D's.</summary>
        static readonly J?[] Pool = PredicateAtomTests.Stored.Select(PathCellTests.Decode).Concat(Declaration.Values)
            .Concat([new J.Num(9007199254740993m), new J.Num(9007199254740993.0m), new J.Num(9007199254740994.4m), new J.Num(0.1m), new J.Num(0.10000000000000001m), new J.Num(2m), new J.Num(2147483648m), new J.Str("2"), new J.Str("2.5")])
            .ToArray();

        /// <summary>The typed columns the loader types a field by beside the grid's: each reads a number as its own type.</summary>
        static readonly string[] Narrow = [PredicateAtom.TypedReader("FLOAT"), PredicateAtom.TypedReader("REAL"), PredicateAtom.TypedReader("TINYINT"), PredicateAtom.TypedReader("SMALLINT")];

        /// <summary>Every reading the loader builds: the cells' readers and the narrow typed columns.</summary>
        static readonly string[] KeptReaders = [.. Readers, .. Narrow];

        /// <summary>
        /// Beside the boundaries, the numbers a double holds only near, a decimal and a whole-valued fraction a double and an
        /// integer column read as a whole number, and the whole numbers about it.
        /// </summary>
        static readonly string[] KeptNumbers = [.. Boundaries, Of(0.10000000000000001m), Of(0.0000001m), Of(6.0000000000000001m), Of(6m), Of(5m), Of(127m), Of(128m)];

        /// <summary>Beside what an <c>ANY</c> renders the pool's numbers as, what the text of the narrow numbers renders: Java's spelling of a double.</summary>
        static readonly string[] KeptTexts = [.. Rendered, Of("0.10000000000000001"), Of("1.0E-7"), Of("6.0"), Of("6"), Of("6.0000000000000001")];

        /// <summary>The cells' pool, and the numbers a double holds only near and a whole-valued fraction.</summary>
        static readonly J?[] KeptPool = [.. Pool, new J.Num(0.0000001m), new J.Num(6.0000000000000001m), new J.Num(6m), new J.Num(127.5m), new J.Num(128m), new J.Str("0.1"), new J.Str("6.0"), new J.Str("1e-7")];

        /// <summary>
        /// Every value in a cell, read through every reader the atom's reading stands for, takes a truth value the cell's
        /// answer holds. A coin the evaluator tosses, where nothing was measured, leaves the case out, counted.
        /// </summary>
        [Fact]
        public void EveryCellAnswerHoldsOnItsValues()
        {
            var faults = new List<string>();
            var (asked, tossed) = (0, 0);
            var readers = new HashSet<string>();
            foreach (var atom in Atoms(boundaries: true))
            {
                var predicate = Predicate(atom);
                foreach (var cell in Partitions(atom).SelectMany(p => p.Coarse.Cells.Concat(p.Fine.Cells)))
                {
                    var answers = Cell(atom, cell);
                    foreach (var value in Inside(cell))
                        foreach (var returned in Documents.Returned(value))
                        foreach (var (typed, raw) in Modes(atom))
                        {
                            var world = new World(asked + tossed);
                            var truth = IrEval.Truth(predicate, Document(returned), world, typed, raw);
                            if (world.Tossed > 0)
                            {
                                tossed++;
                                continue;
                            }

                            asked++;
                            readers.Add(atom.Reader);
                            if ((answers & truth) == 0)
                                faults.Add($"{predicate} is {truth} of {PathCellTests.Show(value)}, returned as {PathCellTests.Show(returned)}, read {typed} {raw}, in {cell}, where the atom answers {answers}");
                        }
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{asked:N0} answers checked; {tossed:N0} left out, a coin tossed");
            faults.Should().BeEmpty();
            readers.Should().BeEquivalentTo(Readers, "every reading is checked on some value");
        }

        /// <summary>
        /// Where the column a typed reading stands for reads a value of a cell, the cell answers TRUE or FALSE beside any
        /// raise: <c>RETURNING</c> raising there is no leave to answer nothing. The plant answers a raise alone on an
        /// int-sized <c>BIGINT</c>, which <c>RETURNING</c> raises on and the column reads.
        /// </summary>
        [Fact]
        public void TypedCellsKeepTheValueBesideTheRaise()
        {
            Unkept((atom, cell) => atom.OnCell(cell, Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows)).Should().BeEmpty();
            Unkept((atom, cell) => atom.Reader == Bigint && cell is PathCell.Point { Value: var v } && TryNumberOf(v, out var x) && x >= int.MinValue && x <= int.MaxValue
                    ? Truths.Raises : atom.OnCell(cell, Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows))
                .Should().NotBeEmpty("the plant answers a raise alone where the column reads an int-sized BIGINT");
        }

        /// <summary>
        /// A cell answers within what the coarse reading answers on its state, but for the raises a raw and a typed reading
        /// leave out there, a <c>VARCHAR</c> column's read and a raw ordering, and a typed column, <c>DECIMAL</c>'s among them,
        /// over a structure; where a reading compares a number's double, which the coarse reading compares by value; and the
        /// cast of a raw value to text, which the coarse reading reads as an <c>ANY</c> renders it alone (<c>TODO.md</c>). A
        /// reading the rows call exact (<c>readsexactly</c>) is read so by neither (<see cref="EveryExactReadingAnswersAsItsCell"/>).
        /// </summary>
        [Fact]
        public void CellAnswersStayInsideTheCoarseAnswer()
        {
            var wider = new List<string>();
            foreach (var atom in Atoms(boundaries: true).Where(a => PredicateAtom.Columnless(a.Reader) != "cast:VARCHAR:raw"))
            {
                var leftOut = PredicateAtom.IsRaw(atom.Reader) || atom.Reader.StartsWith("typed:", StringComparison.Ordinal) ? Truths.Raises : Truths.None;
                foreach (var cell in Partitions(atom).SelectMany(p => p.Coarse.Cells.Concat(p.Fine.Cells)))
                    if ((Cell(atom, cell) & ~atom.On(cell.Coarse, FactsReadings.Rows) & ~leftOut & ~(Rounded(atom, cell) ? Truths.True | Truths.False | Truths.Unknown : 0)) != 0)
                        wider.Add($"{atom} answers {Cell(atom, cell)} on {cell}, and {atom.On(cell.Coarse, FactsReadings.Rows)} on its state");
            }

            wider.Should().BeEmpty();
        }

        /// <summary>
        /// Every reading the rows call exact (<c>Calcite.TheFactsGraphReadsTheseReadingsExactly</c>, <c>readsexactly</c>), a
        /// raw value by each column it is named with and as their union, beside the literals the grid compares it with, and
        /// beside a parameter under every comparison, is read by the facts graph as its cells answer: the coarse answer on a
        /// cell's state holds every truth the cell gives, and what a row of each truth can be
        /// (<see cref="PredicateAtom.Kept(bool, ReadingTable, RawTruths)"/>) admits every value Calcite gives that truth on,
        /// through every reader the reading stands for. So a stratum that assumes such an atom leaves out no document Calcite
        /// keeps. Coins are left out, counted; the rows call some reading coarse that this would hold. A presence test is
        /// held over every reading of the grid, its row keyed as a type test's is, whatever reads the path. Every reading the
        /// row names is asked, so one no atom here reads fails.
        /// </summary>
        [Fact, CosmosPins("Calcite.TheFactsGraphReadsTheseReadingsExactly")]
        public void EveryExactReadingAnswersAsItsCell()
        {
            var (inexact, (asked, tossed)) = (new List<string>(), (0, 0));
            var (keys, presences) = (new HashSet<string>(), new HashSet<string>());
            foreach (var atom in Atoms(boundaries: true).Concat(Readers.Select(PredicateAtom.IsDefined)).Concat(ParameterOrders(Readers)).Where(a => FactsReadings.ReadExactly(Predicate(a))))
            {
                // The row's reading the atom is read exactly by: a presence test's or a type test's, or its own.
                keys.Add(atom.Test == PredicateAtom.DefinedTest ? RenderingFamily.PresenceTest : atom.Kinds is not null ? RenderingFamily.TypeTest : atom.Reader);
                if (atom.Test == PredicateAtom.DefinedTest)
                    presences.Add(atom.Reader);

                foreach (var cell in Partitions(atom).SelectMany(p => p.Coarse.Cells.Concat(p.Fine.Cells)))
                {
                    if ((Cell(atom, cell) & ~atom.On(cell.Coarse, FactsReadings.Rows) & (Truths.True | Truths.False)) != 0)
                        inexact.Add($"{atom} answers {Cell(atom, cell)} on {cell}, and {atom.On(cell.Coarse, FactsReadings.Rows)} on its state");

                    foreach (var value in Inside(cell))
                        foreach (var (typed, raw) in Modes(atom))
                        {
                            var world = new World(asked + tossed);
                            var truth = IrEval.Truth(Predicate(atom), Document(value), world, typed, raw);
                            if (world.Tossed > 0)
                            {
                                tossed++;
                                continue;
                            }

                            asked++;
                            if (truth is Truths.True or Truths.False && PopulationD.Admits(atom.Kept(truth == Truths.True, FactsReadings.Rows, FactsReadings.Columns), value) == false)
                                inexact.Add($"{atom} is {truth} of {PathCellTests.Show(value)} read {typed} {raw}, which a row it keeps {truth} cannot be");
                        }
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{asked:N0} answers checked; {tossed:N0} left out, a coin tossed");
            inexact.Should().BeEmpty("a stratum resting on a reading called exact leaves out no document Calcite keeps");
            keys.Should().BeEquivalentTo(
                CosmosAxiomRows.ReadExactReadings(CosmosAxioms.All).Select(r => r.Reader).Distinct(), "every reading the row names is asked, a raw value by its column");
            presences.Should().BeEquivalentTo(Readers, "the presence tests' row names a presence test over any reading");
            CosmosAxiomRows.ReadExactReadings(CosmosAxioms.All).Should().Contain((RenderingFamily.PresenceTest, CosmosValueClass.None));
        }

        /// <summary>
        /// Every reading the loader builds, exact or not, beside the grid's literals, the boundaries and the numbers a double
        /// holds only near, keeps every value Calcite gives a truth value on: what a row taking that truth value can be
        /// (<see cref="PredicateAtom.Kept(bool, ReadingTable, RawTruths)"/>), over the facts graph's own rows and <c>rawunion</c>, admits every value the
        /// evaluator gives that truth on, through every reader the reading stands for. A comparison with a parameter is asked
        /// by every operator. So whatever the facts graph assumes of an atom leaves out no document Calcite keeps. Coins are
        /// left out, counted.
        /// </summary>
        [Fact]
        public void WhatEveryReadingKeepsHoldsEveryValueCalciteGivesThatTruthOn()
        {
            var (unkept, (asked, tossed)) = (new List<string>(), (0, 0));
            var readers = new HashSet<string>();
            var atoms = Atoms(KeptReaders, reader => PredicateAtom.IsRaw(reader) ? [.. KeptNumbers, .. KeptTexts] : Textual(reader) ? KeptTexts : KeptNumbers)
                .Concat(ParameterOrders(KeptReaders));
            foreach (var atom in atoms)
            {
                var kept = new[] { atom.Kept(false, FactsReadings.Rows, FactsReadings.Columns), atom.Kept(true, FactsReadings.Rows, FactsReadings.Columns) };
                var values = Spelled(KeptPool.Concat(Partitions(atom).SelectMany(p => p.Fine.Cells).Select(c => PathCellTests.Decode(c.Witness()))))
                    .DistinctBy(v => v is null ? "absent" : v.GetType().Name + Documents.Json(v));
                foreach (var value in values)
                    foreach (var (typed, raw) in Modes(atom))
                    {
                        var world = new World(asked + tossed);
                        var truth = IrEval.Truth(Predicate(atom), Document(value), world, typed, raw);
                        if (world.Tossed > 0)
                        {
                            tossed++;
                            continue;
                        }

                        asked++;
                        readers.Add(atom.Reader);
                        if (truth is Truths.True or Truths.False && PopulationD.Admits(kept[truth == Truths.True ? 1 : 0], value) == false)
                            unkept.Add($"{atom} is {truth} of {PathCellTests.Show(value)} read {typed} {raw}, which a row it keeps {truth} cannot be: {kept[truth == Truths.True ? 1 : 0]}");
                    }
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{asked:N0} answers checked; {tossed:N0} left out, a coin tossed");
            unkept.Should().BeEmpty("a stratum resting on any atom leaves out no document Calcite keeps");
            readers.Should().BeEquivalentTo(KeptReaders, "every reading is checked on some value");
        }

        /// <summary>Whether a reading is compared with a string alone: the text, a typed text place, and the cast of a raw value to text.</summary>
        static bool Textual(string reader) => PredicateAtom.Columnless(reader) is PredicateAtom.TextReader or "cast:VARCHAR:raw" || TextPlaces.Contains(reader);

        static bool Fractional(PathCell cell) => cell.Coarse is PredicateAtom.State.AnyNumber { Integral: false } || cell.Coarse is PredicateAtom.State.Scalar s && TypeOf(s.Value) == FractionType;

        /// <summary>
        /// Whether the coarse reading compares a number's value where Calcite compares its double: an integer type's column
        /// and <c>DECIMAL</c>'s clause, which read a number written with a point through it, a double, and the cast to a
        /// double, whose decimal the coarse reading converts by a cast that misses at rounding boundaries
        /// (<c>Renderings.DoubleOf</c>); and the raw value, whose box holds a number not written as a long as its double.
        /// </summary>
        static bool Rounded(PredicateAtom atom, PathCell cell) => (cell.Coarse is PredicateAtom.State.AnyNumber || cell.Coarse is PredicateAtom.State.Scalar { Value: var v } && IsNumber(v))
            && PredicateAtom.Columnless(atom.Reader) is "typed:INTEGER" or Bigint or "typed:DOUBLE" or "typed:DECIMAL" or "cast:DOUBLE:text" or PredicateAtom.RawReader;

        /// <summary>
        /// The raw reading's raises (<c>Calcite.RawNullIsSqlNull</c>): an ordering places a string by its units and a number
        /// in its box beside a <c>VARIANT</c>'s raise, and raises alone across types; an equality with a number is FALSE of
        /// another type, and TRUE or FALSE of a number a box may equal, the <c>VARIANT</c>'s being the literal's.
        /// </summary>
        [Fact]
        public void ARawReadingPlacesItsTypeAndRaisesAcrossTypes()
        {
            const Truths T = Truths.True, F = Truths.False, U = Truths.Unknown, R = Truths.Raises;
            var (below, around, thirty) = (PredicateAtom.Compare(PredicateAtom.RawReader, "<", Of("b")), PredicateAtom.Compare(PredicateAtom.RawReader, "<", Of(9007199254740993m)),
                PredicateAtom.Compare(PredicateAtom.RawReader, "=", Of(30m)));

            new[] { new PathCell.Point(Of("a")), new PathCell.Strings(Of("b"), null, ValueSet<string>.Empty, AllBands), new PathCell.Point(Of(7m)), (PathCell)new PathCell.Null() }
                .Select(c => below.OnCell(c, Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows)).Should().Equal(T | R, F | R, R, U | R);
            new[] { new PathCell.Point(Of(9007199254740992m)), new PathCell.Point(Of(9007199254740993m)), new PathCell.Point(Of(true)) }.Select(c => around.OnCell(c, Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows)).Should().Equal(T | R, T | F | R, R);
            new[] { new PathCell.Point(Of("30")), new PathCell.Point(Of(30m)), new PathCell.Point(Of(31m)), (PathCell)new PathCell.Null() }.Select(c => thirty.OnCell(c, Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows)).Should().Equal(F, T | F, F, U);
        }

        /// <summary>
        /// <c>RETURNING DECIMAL</c> reads a stored text as <c>BigDecimal</c> does, exactly at any length: <c>1e-50</c> is no
        /// zero, a text past 28 places no whole number, and an exponent past an <c>int</c> raises, as Java's parse does; beside
        /// the raise of the column a typed reading stands for too. A rendering is read as a decimal only where one holds it.
        /// </summary>
        [Fact]
        public void ADecimalReturningReadsATextExactlyPastADecimal()
        {
            const Truths T = Truths.True, F = Truths.False, R = Truths.Raises;
            Truths On(string op, decimal literal, string text) => PredicateAtom.Compare(PredicateAtom.TypedReader("DECIMAL"), op, Of(literal)).OnCell(new PathCell.Point(Of(text)), Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows);

            new[] { "1e-50", "-0.0e5", "0E99999999999" }.Select(t => On("=", 0m, t)).Should().Equal(F | R, T | R, R);
            new[] { "2.00000000000000000000000000001", "2.000000000000000000000000000000000", "200e-2" }.Select(t => On("=", 2m, t)).Should().Equal(F | R, T | R, T | R);
            new[] { "2.00000000000000000000000000001", "1.99999999999999999999999999999", "1e400", "-1e400" }.Select(t => On(">", 2m, t)).Should().Equal(T | R, F | R, T | R, F | R);

            Renderings.ParseDecimal("1e-50").Should().NotBe(Of(0m)).And.Match(n => IsExactNumber(n!) == false, "no decimal holds it");
            Renderings.ParseDecimal("2.00000000000000000000000000001").Should().Match(n => IsExactNumber(n!) == false);
            Renderings.ParseDecimal("2.50").Should().Be(Of(2.5m));
            Renderings.ParseDecimal("1e28").Should().Be(Of(10000000000000000000000000000m));
            (Renderings.TryExactNumber("1.0E-50", out _), Renderings.TryExactNumber("0.00000000000000000000000000001", out _), Renderings.TryExactNumber("2.50", out var x), x)
                .Should().Be((false, false, true, 2.5m), "a rendering is read as a decimal only where one holds it");
        }

        /// <summary>A cell cut at the atom's literals answers within the cell it lies in, cut at none.</summary>
        [Fact]
        public void ASubCellAnswersNoWider()
        {
            var wider = new List<string>();
            foreach (var atom in Atoms(boundaries: true))
                foreach (var (coarse, fine) in Partitions(atom))
                    foreach (var cell in fine.Cells)
                    {
                        var within = coarse.Cells.Single(c => c.Contains(cell.Witness()));
                        if ((Cell(atom, cell) & ~Cell(atom, within)) != 0)
                            wider.Add($"{atom} answers {Cell(atom, cell)} on {cell}, within {within}, which answers {Cell(atom, within)}");
                    }

            wider.Should().BeEmpty();
        }

        /// <summary>Every row a reading's cells rest on is the registry's.</summary>
        [Fact]
        public void EveryRowACellRestsOnIsRegistered()
        {
            var rests = Atoms().SelectMany(a => a.RestsOn(Rendering.ProbeRows.ReaderRows)).Distinct().ToList();

            rests.Should().NotBeEmpty();
            rests.Should().BeSubsetOf(CosmosAxioms.All.Select(r => r.Id));
        }

        /// <summary>
        /// The grid's atoms the loader builds, each literal of the kind its reading is compared with; and beside the numeric
        /// readings, the boundaries, which the coarse readings compare exactly where a double does not; and the type tests
        /// of the raw value, and <c>LIKE</c> of the text, of the typed text places, of a <c>VARCHAR</c> and a <c>CHAR</c>
        /// column's raw value and of the cast of the raw value to text.
        /// </summary>
        static IEnumerable<PredicateAtom> Atoms(bool boundaries = false) =>
            Atoms(Readers, reader => boundaries ? PredicateAtom.Columnless(reader) == "cast:VARCHAR:raw" ? Rendered : Boundaries : []);

        /// <summary>A comparison of each reading with a parameter under each operator but <c>=</c>, which the grid holds.</summary>
        static IEnumerable<PredicateAtom> ParameterOrders(string[] readers) =>
            readers.SelectMany(reader => new[] { "<>", "<", "<=", ">", ">=" }.Select(op => PredicateAtom.CompareParameter(reader, op)));

        /// <summary>The atoms over some readers, as <see cref="Atoms(bool)"/>, each reader compared with the literals <paramref name="beside"/> gives it.</summary>
        static IEnumerable<PredicateAtom> Atoms(string[] readers, Func<string, string[]> beside) => PredicateAtomTests.Grid(readers)
            .Concat(FactsReadings.TestKinds
                .Where(row => row.Test != "IS_DEFINED")
                .Select(row => PredicateAtom.TypeTest(PredicateAtom.RawReader, row.Test, row.Kinds)))
            .Concat(readers
                .Where(r => r is PredicateAtom.TextReader || PredicateAtom.Columnless(r) == "cast:VARCHAR:raw" || r == PredicateAtom.RawIn("VARCHAR") || r == PredicateAtom.RawIn("CHAR") || TextPlaces.Contains(r))
                .SelectMany(reader => Patterns.Select(pattern => PredicateAtom.Affix(reader, PredicateAtom.LikeTest, pattern))))
            .Concat(readers.SelectMany(reader => beside(reader)
                .SelectMany(literal => new[] { "=", "<", ">=" }.Select(op => PredicateAtom.Compare(reader, op, literal)))))
            .Where(atom => Literals(atom).All(literal => atom.Reader switch
        {
            // A VARCHAR or a CHAR column is raw beside a string alone: the loader casts it beside anything else.
            "raw:VARCHAR" or "raw:CHAR" => IsString(literal),
            _ when PredicateAtom.IsRaw(atom.Reader) => true,
            _ when PredicateAtom.Columnless(atom.Reader) is PredicateAtom.TextReader or "cast:VARCHAR:raw" || TextPlaces.Contains(atom.Reader) => IsString(literal),
            "typed:BOOLEAN" or "cast:BOOLEAN:text" => TypeOf(literal) == BooleanType,
            _ => IsNumber(literal),
        }));

        /// <summary><c>LIKE</c>'s patterns: whole, prefix, suffix, infix, every string, and two that F does not decide.</summary>
        static readonly string[] Patterns = ["30", "3%", "%0", "%r%", "%", "", "_0", @"a\%"];

        static IEnumerable<string> Literals(PredicateAtom atom) => new[] { atom.Operand }.OfType<string>().Concat(atom.Points ?? ValueSet<string>.Empty);

        /// <summary>Each import, with either set of classes, cut at nothing and where the reader's edges cut it (<see cref="CutPoints"/>).</summary>
        static IEnumerable<(CellPartition Coarse, CellPartition Fine)> Partitions(PredicateAtom atom)
        {
            var literals = CutPoints.Of(atom, ServiceForm.BareOf(SqlValue.Spell(A)), CosmosRendering.Definition.Edges.GetValueOrDefault(atom.Reader) ?? new(ValueSet<CutKind>.Empty, ValueSet<string>.Empty), FactsReadings.Rows);
            foreach (var values in Imports)
                foreach (var classes in new[] { AllBands, NoBand })
                    yield return (PathCell.Split(SqlValue.Spell(A), values, classes, ValueSet<CutPoint>.Empty), PathCell.Split(SqlValue.Spell(A), values, classes, literals));
        }

        /// <summary>The values a cell holds of its witness and the pool, each whole number in both its spellings.</summary>
        static IEnumerable<J?> Inside(PathCell cell) => Spelled(Pool.Append(PathCellTests.Decode(cell.Witness())))
            .Where(v => cell.Contains(PathCellTests.Encode(v)));

        /// <summary>Some values, each whole number in both its spellings.</summary>
        static IEnumerable<J?> Spelled(IEnumerable<J?> values) =>
            values.SelectMany(v => v is J.Num n && n.Value == decimal.Truncate(n.Value) ? new J?[] { new J.Num(NumberOf(Of(n.Value))), new J.Num(NumberOf(Of(n.Value)) + 0.0m) } : new[] { v });

        /// <summary>
        /// The readers a reading stands for, as the evaluator names them: <c>RETURNING</c> and a column for <c>typed</c>,
        /// but <c>DECIMAL</c>'s column, which was not measured; a <c>VARIANT</c>, an <c>ANY</c>, and beside strings alone
        /// a <c>VARCHAR</c>, for <c>raw</c> and its cast to text.
        /// </summary>
        static IEnumerable<(IrEval.TypedAs Typed, IrEval.RawAs? Raw)> Modes(PredicateAtom atom)
        {
            if (PredicateAtom.ColumnOf(atom.Reader) is { } column)
                return [(IrEval.TypedAs.Returning, IrEval.Named(column))];

            if (atom.Reader == "cast:VARCHAR:raw")
                return IrEval.RawModes(Predicate(atom)).Select(raw => (IrEval.TypedAs.Returning, raw));

            if (atom.Reader == PredicateAtom.RawReader)
                return new[] { IrEval.RawAs.Variant, IrEval.RawAs.Any, IrEval.RawAs.Varchar }
                    .Where(raw => raw != IrEval.RawAs.Varchar || Literals(atom).All(IsString))
                    .Select(raw => (IrEval.TypedAs.Returning, (IrEval.RawAs?)raw));

            if (atom.Reader.StartsWith("typed:", StringComparison.Ordinal) && atom.Reader != "typed:DECIMAL" && TextPlaces.Contains(atom.Reader) == false)
                return new[] { (IrEval.TypedAs.Returning, (IrEval.RawAs?)null), (IrEval.TypedAs.Column, null) };

            return new[] { (IrEval.TypedAs.Returning, (IrEval.RawAs?)null) };
        }

        /// <summary>
        /// Calcite on one cell as the atom's graph reads it: <see cref="PredicateAtom.OnCell"/>, and a comparison with a
        /// parameter, which only the facts graph reads an atom of, through <see cref="PredicateAtom.ParameterOn"/>, as its
        /// raise question does.
        /// </summary>
        static Truths Cell(PredicateAtom atom, PathCell cell) => atom.Parameter
            ? atom.ParameterOn(cell, Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows)
            : atom.OnCell(cell, Rendering.ProbeRows.Columns, Rendering.ProbeRows.ReaderRows);

        /// <summary>
        /// The cells of a typed atom on which its column reads a value of the cell but the answer holds neither TRUE nor
        /// FALSE.
        /// </summary>
        static List<string> Unkept(Func<PredicateAtom, PathCell, Truths> onCell)
        {
            var unkept = new List<string>();
            foreach (var atom in Atoms(boundaries: true).Where(a => a.Reader is "typed:INTEGER" or Bigint or "typed:DOUBLE" or "typed:BOOLEAN" && a.Parameter == false))
            {
                var column = new SqlValue.Typed(A, atom.Reader.Substring("typed:".Length));
                foreach (var cell in Partitions(atom).SelectMany(p => p.Coarse.Cells.Concat(p.Fine.Cells)))
                    if (Inside(cell).SelectMany(Documents.Returned).Any(v => IrEval.Read(column, Document(v), new World(0), IrEval.TypedAs.Column) is not (SqlDatum.Raised or SqlDatum.NullDatum))
                        && (onCell(atom, cell) & (Truths.True | Truths.False)) == 0)
                        unkept.Add($"{atom} answers {onCell(atom, cell)} on {cell}");
            }

            return unkept;
        }

        /// <summary>An atom as the IR's predicate over the path <c>a</c>.</summary>
        static SqlPredicate Predicate(PredicateAtom atom)
        {
            var value = Reading(atom.Reader);
            return atom.Test switch
            {
                _ when atom.Kinds is not null => new SqlPredicate.TypeTest(atom.Test, value),
                PredicateAtom.DefinedTest => new SqlPredicate.IsDefined(value),
                PredicateAtom.LikeTest => new SqlPredicate.Affix(atom.Test, value, StringOf(atom.Operand!)),
                PredicateAtom.NullTest => new SqlPredicate.IsNull(value),
                PredicateAtom.InTest => new SqlPredicate.In(value, atom.Points!),
                _ when atom.Parameter => new SqlPredicate.Compare(atom.Test, value, new SqlValue.Parameter(0, atom.Reader.Split(':') is [_, var type, ..] ? type : "VARCHAR")),
                _ => new SqlPredicate.Compare(atom.Test, value, new SqlValue.Literal(atom.Operand!)),
            };
        }

        static SqlValue Reading(string reader) => reader.Split(':', 3) switch
        {
            [PredicateAtom.TextReader] => new SqlValue.Text(A),
            [PredicateAtom.RawReader] => new SqlValue.Raw(A),
            [PredicateAtom.RawReader, var column] => new SqlValue.Raw(A) { Column = column },
            ["typed", var type] => new SqlValue.Typed(A, type),
            [_, var target, var inner] => new SqlValue.Cast(target, Reading(inner)),
            _ => throw new NotSupportedException(reader),
        };

        static J.Obj Document(J? value)
        {
            var properties = new SortedDictionary<string, J>(StringComparer.Ordinal);
            if (value is not null)
                properties["a"] = value;

            return new J.Obj(properties);
        }

    }

}
