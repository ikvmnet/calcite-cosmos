using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using FluentAssertions;

using org.apache.calcite.sql.type;

using Xunit;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// An evaluator reads how it reads, compares, raises over, parses and places a value from the modes its rows state, and the
    /// type's limits where its row is read (<c>Reading.Named</c>), never from the type's name: no evaluator's body names a type
    /// or reads its limits, every typed and parse evaluator answers as the modes it is given say, and an evaluator of a target
    /// no production row names answers as Calcite does in process from rows the test writes.
    /// </summary>
    public sealed class EvaluatorModesTests
    {

        const Truths T = Truths.True, F = Truths.False, U = Truths.Unknown, R = Truths.Raises;

        /// <summary>The row the test's own evaluator rows cite.</summary>
        const string Written = "Test.EvaluatorModes";

        /// <summary>Why rows stating a mode read within a type's range, of a type no range is given for, cannot be read.</summary>
        const string OutOfRange = "*within the range of a type no range is given for*";

        static readonly string Smallint = PredicateAtom.CastReader("SMALLINT", PredicateAtom.TextReader), Float = PredicateAtom.CastReader("FLOAT", PredicateAtom.TextReader);

        /// <summary>
        /// No evaluator reads a type by its name: the method bodies of <c>PredicateAtom.Reading</c> and of every type nested in
        /// it, the compiler's closures, local functions and state machines included, load no string that is a SQL type's name,
        /// case for case, or holds one between colons as a reader's name does, read no member of <see cref="SqlTypeName"/>,
        /// and call <see cref="PredicateAtom.IntegerLimits"/> nowhere but in <c>Reading.Named</c>, where the row is read and
        /// the limits are given to the evaluator as a parameter, neither themselves nor through a method outside them that
        /// calls it. The kinds' lowercase names are not type names.
        /// </summary>
        [Fact]
        public void NoEvaluatorReadsATypeByName()
        {
            var names = ((SqlTypeName[])SqlTypeName.values()).Select(type => type.name()).ToHashSet(StringComparer.Ordinal);
            var reading = typeof(PredicateAtom).GetNestedType("Reading", BindingFlags.Public | BindingFlags.NonPublic)!;
            var limits = (MethodDefinitionHandle)MetadataTokens.EntityHandle(typeof(PredicateAtom).GetMethod(nameof(PredicateAtom.IntegerLimits))!.MetadataToken);

            using var pe = new PEReader(File.OpenRead(typeof(PredicateAtom).Assembly.Location));
            var md = pe.GetMetadataReader();
            var evaluators = Nested(md, (TypeDefinitionHandle)MetadataTokens.EntityHandle(reading.MetadataToken)).ToHashSet();
            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var type in evaluators)
                foreach (var handle in md.GetTypeDefinition(type).GetMethods())
                {
                    var member = MemberOf(md, type, handle);
                    foreach (var (operand, token) in Operands(pe, md.GetMethodDefinition(handle)))
                    {
                        if (operand == OperandType.InlineString && md.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF)) is var text
                            && (names.Contains(text) || text.Split(':').Any(names.Contains)))
                            found.Add($"{member} loads \"{text}\"");

                        if (operand is not (OperandType.InlineField or OperandType.InlineMethod))
                            continue;

                        var used = MetadataTokens.EntityHandle(token);
                        if (OfSqlTypeName(md, used))
                            found.Add($"{member} reads SqlTypeName.{NameOf(md, used)}");

                        if (operand == OperandType.InlineMethod && used.Kind == HandleKind.MethodDefinition && member != "Reading.Named")
                        {
                            var called = (MethodDefinitionHandle)used;
                            if (called == limits)
                                found.Add($"{member} calls IntegerLimits");
                            else if (evaluators.Contains(md.GetMethodDefinition(called).GetDeclaringType()) == false
                                && Operands(pe, md.GetMethodDefinition(called)).Any(o => o.Operand == OperandType.InlineMethod && MetadataTokens.EntityHandle(o.Token) == (EntityHandle)limits))
                                found.Add($"{member} calls IntegerLimits through {NameOf(md, used)}");
                        }
                    }
                }

            string.Join(Environment.NewLine, found).Should().BeEmpty("an evaluator applies the modes its rows give it, and the limits Reading.Named reads where the row is read");
        }

        /// <summary>The operations of a method's body: each one's operand type, and its token or value where it is four bytes; none for a method with no body.</summary>
        static List<(OperandType Operand, int Token)> Operands(PEReader pe, MethodDefinition method)
        {
            var operands = new List<(OperandType, int)>();
            if (method.RelativeVirtualAddress == 0)
                return operands;

            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
            while (il.RemainingBytes > 0)
            {
                var first = il.ReadByte();
                var code = Codes[first == 0xFE ? (ushort)(0xFE00 | il.ReadByte()) : first];
                switch (code.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                        il.ReadByte();
                        break;
                    case OperandType.InlineVar:
                        il.ReadInt16();
                        break;
                    case OperandType.InlineI8 or OperandType.InlineR:
                        il.ReadInt64();
                        break;
                    case OperandType.InlineSwitch:
                        il.Offset += 4 * il.ReadInt32();
                        break;
                    default:
                        operands.Add((code.OperandType, il.ReadInt32()));
                        break;
                }
            }

            return operands;
        }

        /// <summary>Every operation code by its value.</summary>
        static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (OpCode)field.GetValue(null)!)
            .DistinctBy(code => code.Value).ToDictionary(code => (ushort)code.Value);

        /// <summary>Whether a field or method an operation uses is a member of <see cref="SqlTypeName"/>.</summary>
        static bool OfSqlTypeName(MetadataReader md, EntityHandle used) => used.Kind switch
        {
            HandleKind.MemberReference => md.GetMemberReference((MemberReferenceHandle)used).Parent is { Kind: HandleKind.TypeReference } parent
                && md.GetTypeReference((TypeReferenceHandle)parent) is var type && md.GetString(type.Namespace) == "org.apache.calcite.sql.type" && md.GetString(type.Name) == nameof(SqlTypeName),
            HandleKind.MethodSpecification => OfSqlTypeName(md, md.GetMethodSpecification((MethodSpecificationHandle)used).Method),
            _ => false,
        };

        /// <summary>The name of a field or method an operation uses.</summary>
        static string NameOf(MetadataReader md, EntityHandle used) => used.Kind switch
        {
            HandleKind.MemberReference => md.GetString(md.GetMemberReference((MemberReferenceHandle)used).Name),
            HandleKind.MethodDefinition => md.GetString(md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)used).GetDeclaringType()).Name) + "." + md.GetString(md.GetMethodDefinition((MethodDefinitionHandle)used).Name),
            HandleKind.FieldDefinition => md.GetString(md.GetFieldDefinition((FieldDefinitionHandle)used).Name),
            HandleKind.MethodSpecification => NameOf(md, md.GetMethodSpecification((MethodSpecificationHandle)used).Method),
            _ => used.Kind.ToString(),
        };

        /// <summary>A type and every type nested in it, at any depth.</summary>
        static IEnumerable<TypeDefinitionHandle> Nested(MetadataReader md, TypeDefinitionHandle type) =>
            md.GetTypeDefinition(type).GetNestedTypes().SelectMany(nested => Nested(md, nested)).Prepend(type);

        /// <summary>
        /// The member a method's body belongs to, by its declaring type: a lambda's, a local function's and a state machine's
        /// as the member the compiler wrote them for.
        /// </summary>
        static string MemberOf(MetadataReader md, TypeDefinitionHandle type, MethodDefinitionHandle handle)
        {
            var name = md.GetString(md.GetMethodDefinition(handle).Name);
            var member = Regex.Match(name, "^<([^>]+)>") is { Success: true } written ? written.Groups[1].Value
                : Regex.Match(md.GetString(md.GetTypeDefinition(type).Name), "^<([^>]+)>d__") is { Success: true } machine ? machine.Groups[1].Value
                : name;
            return OwnerOf(md, type) + "." + member;
        }

        /// <summary>A type's name, or for a type the compiler generated, its declaring type's.</summary>
        static string OwnerOf(MetadataReader md, TypeDefinitionHandle type)
        {
            var definition = md.GetTypeDefinition(type);
            var name = md.GetString(definition.Name);
            return name.StartsWith('<') ? OwnerOf(md, definition.GetDeclaringType()) : name;
        }

        /// <summary>
        /// Every mode is a row. Each evaluator the rows state modes of answers otherwise without any one of them, or
        /// with its magnitude or units moved, and without any of them decides less, never more, but for a target's measured
        /// facts. Each typed and parse evaluator the rows name, given another's modes and
        /// kinds, answers as that one does wherever both types' ranges hold the values, and otherwise than itself where
        /// the modes part, so its answers are its modes', never its type's; one given a mode read within a type's
        /// range, of a type no range is given for, fails the reading of its rows. A cast to <c>SMALLINT</c> and to
        /// <c>FLOAT</c>, which no production row names, built from rows the test writes stating the modes Calcite's own
        /// casts give, answers as Calcite does in process; the same readings built from rows stating another target's
        /// modes do not. A type is matched by its whole spelling: <c>DECIMAL(19, 4)</c> restating <c>DECIMAL</c>'s
        /// modes answers as <c>DECIMAL</c>'s evaluator, and with no mode row of its own is given none and fails the
        /// reading of its rows. So do rows stating a mode its evaluator has no reading for or two of one kind, a typed
        /// reading's of a type that holds numbers stating no way of reading one, and a number cast's stating no parse or two,
        /// or no rounding from where a double's unit is whole.
        /// </summary>
        [Fact]
        public void EveryModeIsARow()
        {
            EachModeIsRead();
            EachCastReadsAPointedIntegerFromItsRows();
            EachUnstatedModeDecidesLess();
            EachEvaluatorAnswersAsItsModes();
            AnEvaluatorOfAnUnnamedTargetAnswersAsCalcite();
            ATypeIsMatchedByItsWholeSpelling();
            ARowAnEvaluatorCannotReadFailsTheReading();
        }

        /// <summary>The readings' own cells: points of every class within <c>TINYINT</c>'s range, and cells of them.</summary>
        static readonly PathCell[] Small =
        [
            Point(0m), Point(7m), Point(-7m), Point(30m), Point(2.5m), Point(0.1m), Point(30.0000001m), Point("30"), Point(" 7"), Point("x"),
            Point("1990-01-01 00:00:00"), Point(true), Point(false), new PathCell.Null(), new PathCell.Absent(), new PathCell.Structure(ObjectType),
            new PathCell.Structure(ArrayType), new PathCell.Numbers(true, Bound.AtLeast(1m), Bound.AtMost(10m), ValueSet<string>.Empty),
            new PathCell.Numbers(false, Bound.Above(0.5m), Bound.Below(1m), ValueSet<string>.Empty),
        ];

        /// <summary>Points past every integer type's range but <c>BIGINT</c>'s, and past a double's exact integers, where boxes and parses part.</summary>
        static readonly PathCell[] Wide = [Point(2147483648m), Point(-2147483649m), Point(9007199254740993m), Point("2147483648"), Point("9007199254740993")];

        /// <summary>A reading's null test, and its comparisons with numbers, a string and a boolean within <c>TINYINT</c>'s range.</summary>
        static IEnumerable<PredicateAtom> Atoms(string reader) =>
        [
            PredicateAtom.IsNull(reader), .. new[] { PredicateAtom.Equal, PredicateAtom.NotEqual, PredicateAtom.Less, PredicateAtom.GreaterOrEqual }
                .Select(op => PredicateAtom.Compare(reader, op, Of(30m))),
            PredicateAtom.Compare(reader, PredicateAtom.Equal, Of(2.5m)), PredicateAtom.Compare(reader, PredicateAtom.Greater, Of(-7m)),
            PredicateAtom.Compare(reader, PredicateAtom.Equal, Of("30")), PredicateAtom.Compare(reader, PredicateAtom.Less, Of("30")),
            PredicateAtom.Compare(reader, PredicateAtom.Equal, Of(true)),
        ];

        /// <summary>
        /// Each typed and parse evaluator the rows name, given another's modes and kinds, answers as the other on every cell
        /// both types' ranges hold, and keeps what it keeps where the other reads no range; where the modes it was given part
        /// from its own, it answers otherwise than itself on some cell, past those ranges where they part there alone, as an
        /// int's box and a long's do. Given a mode read within a type's range, of a type no range is given for, it fails the
        /// reading of its rows.
        /// </summary>
        static void EachEvaluatorAnswersAsItsModes()
        {
            var named = CosmosAxiomRows.ReadCalciteEvaluators(CosmosAxioms.All).Where(e => e.Evaluator.Evaluator is CalciteEvaluator.Typed or CalciteEvaluator.NumberCast)
                .GroupBy(e => e.Evaluator).Select(g => (Reader: g.First().Reader, Evaluator: g.Key)).ToList();
            named.Should().HaveCount(12, "eight typed columns and four parse targets");

            foreach (var (reader, own) in named)
                foreach (var (_, other) in named.Where(n => n.Evaluator.Evaluator == own.Evaluator && n.Evaluator != own))
                {
                    var given = own with { Kinds = other.Kinds, Modes = other.Modes };
                    if (Ranged(other) && Ranged(own) == false)
                    {
                        FluentActions.Invoking(() => TableOf(reader, given)).Should().Throw<InvalidOperationException>($"{own} given {other}'s modes").WithMessage(OutOfRange);
                        continue;
                    }

                    var (table, theirs, mine) = (TableOf(reader, given), TableOf(reader, other), TableOf(reader, own));
                    Atoms(reader).SelectMany(atom => Small.Where(cell => atom.OnCell(cell, RawTruths.Empty, table) != atom.OnCell(cell, RawTruths.Empty, theirs))
                        .Select(cell => $"{atom} on {cell}: {atom.OnCell(cell, RawTruths.Empty, table)}, where {other} answers {atom.OnCell(cell, RawTruths.Empty, theirs)}"))
                        .Should().BeEmpty($"{own} given {other}'s modes and kinds");
                    if (given != own)
                        Atoms(reader).Should().Contain(atom => Small.Concat(Wide).Any(cell => atom.OnCell(cell, RawTruths.Empty, table) != atom.OnCell(cell, RawTruths.Empty, mine)),
                            $"{own} given {other}'s modes and kinds reads them");

                    if (Ranged(other) == false)
                        foreach (var atom in Atoms(reader))
                            foreach (var truth in new[] { true, false })
                                atom.Kept(truth, table, RawTruths.Empty).Should().Be(atom.Kept(truth, theirs, RawTruths.Empty), $"{atom} kept {truth} by {own} given {other}'s modes and kinds");
                }
        }

        /// <summary>
        /// Each mode an evaluator the registry names is read from its row: without it, and with another magnitude or other units
        /// where it carries them, the evaluator answers or keeps otherwise on some atom over some cell, or fails the reading of
        /// its rows. So none holds a mode its rows state as a constant of its own, the exact integers, where a double's unit is
        /// whole and the first units of a number's rendering among them, which every row states alike.
        /// </summary>
        static void EachModeIsRead()
        {
            var named = CosmosAxiomRows.ReadCalciteEvaluators(CosmosAxioms.All).Where(e => e.Evaluator.Modes.Count > 0)
                .GroupBy(e => e.Evaluator).Select(g => (Reader: g.First().Reader, Evaluator: g.Key)).ToList();
            named.Should().HaveCount(14, "eight typed columns, four parse targets, the text and the raw value's cast to it");

            foreach (var (reader, own) in named)
            {
                var answers = Answers(reader, own);
                foreach (var mode in own.Modes.AsEnumerable())
                {
                    var without = own.Modes.Except(ValueSet.Of(mode));
                    foreach (var modes in Moved(mode).Select(moved => without.Add(moved)).Prepend(without))
                        Answers(reader, own with { Modes = modes }).Should().NotEqual(answers, $"{own} given [{string.Join(",", modes.AsEnumerable())}] reads the modes it is given");
                }
            }
        }

        /// <summary>
        /// Where a number cast reads a stored integer as the emulator may return one written with a point, as its double from
        /// where its rows say a double's unit is whole, it reads that magnitude from its rows, as its window does, not only
        /// keeps by it: with <c>RoundsFrom</c> moved past 2^53, the cast to <c>DECIMAL</c> answers otherwise of a stored
        /// 2^52 + 1 compared with itself, on its cell and on its state, and the cast to <c>BIGINT</c> on a cell of integers
        /// past 2^53 compared with 2^53.
        /// </summary>
        static void EachCastReadsAPointedIntegerFromItsRows()
        {
            var casts = CosmosAxiomRows.ReadCalciteEvaluators(CosmosAxioms.All).Where(e => e.Evaluator.Evaluator == CalciteEvaluator.NumberCast)
                .GroupBy(e => e.Evaluator).ToDictionary(g => g.Key.Type, g => (Reader: g.First().Reader, Evaluator: g.Key));
            var past = new PathCell.Numbers(true, Bound.AtLeast(9007199254740993m), Bound.AtMost(9007199254740995m), ValueSet<string>.Empty);
            foreach (var (type, literal, cell) in new[] { ("DECIMAL", 4503599627370497m, Point(4503599627370497m)), ("BIGINT", 9007199254740992m, (PathCell)past) })
            {
                var (reader, own) = casts[type];
                var moved = own with { Modes = ValueSet.From(own.Modes.AsEnumerable().Select(mode => mode.Kind == ReadingModeKind.RoundsFrom ? ReadingMode.RoundsFrom(1L << 62) : mode)) };
                var (mine, theirs) = (TableOf(reader, own), TableOf(reader, moved));
                var atom = PredicateAtom.Compare(reader, PredicateAtom.Equal, Of(literal));
                atom.OnCell(cell, RawTruths.Empty, theirs).Should().NotBe(atom.OnCell(cell, RawTruths.Empty, mine), $"{atom} on {cell} by {moved} reads where it rounds from as its rows state it");
                if (cell is PathCell.Point { Value: var value })
                    atom.Over(PathValues.OneOf(ValueSet.Of(value)), theirs).Should().NotBe(atom.Over(PathValues.OneOf(ValueSet.Of(value)), mine), $"{atom} over {value} by {moved} reads where it rounds from as its rows state it");
            }
        }

        /// <summary>A mode carrying a magnitude or units, carrying others: 16, and a digit alone; none of any other.</summary>
        static ReadingMode[] Moved(ReadingMode mode) => mode.Kind switch
        {
            ReadingModeKind.RoundsFrom => [ReadingMode.RoundsFrom(16)],
            ReadingModeKind.ExactTo => [ReadingMode.ExactTo(16)],
            ReadingModeKind.FirstUnits => [ReadingMode.FirstUnits('0', '9')],
            _ => [],
        };

        /// <summary>
        /// What an evaluator of a reading answers over the cells, beside the registry's raw columns, of its atoms, of a comparison
        /// with 2^53 and of text compared with strings starting with <c>-</c> and with <c>x</c>, and what a row each truth keeps
        /// holds; and of the reading compared with itself over a pair past every integer type's range. The failure where its
        /// rows cannot be read.
        /// </summary>
        static List<object> Answers(string reader, ReadingEvaluator evaluator)
        {
            try
            {
                var (table, columns) = (TableOf(reader, evaluator), ProbeRows.Columns);
                return [.. Probed(reader).SelectMany(atom => Small.Concat(Wide).Select(cell => (object)atom.OnCell(cell, columns, table))
                        .Concat(new[] { true, false }.Select(truth => (object)atom.Kept(truth, table, columns)))),
                    Paired(reader).OnCell(PastEveryInteger, columns, table)];
            }
            catch (InvalidOperationException failed)
            {
                return [failed.Message];
            }
        }

        /// <summary>A reading's atoms, beside a comparison with 2^53 and of text compared with strings starting with <c>-</c> and with <c>x</c>.</summary>
        static IEnumerable<PredicateAtom> Probed(string reader) => Atoms(reader).Concat([PredicateAtom.Compare(reader, PredicateAtom.Equal, Of(9007199254740992m)),
            PredicateAtom.Compare(reader, PredicateAtom.Less, Of("-")), PredicateAtom.Compare(reader, PredicateAtom.Less, Of("x"))]);

        /// <summary>The reading compared with itself.</summary>
        static PredicateAtom Paired(string reader) => PredicateAtom.CompareReadings(reader, PredicateAtom.Equal, reader);

        /// <summary>A pair past every integer type's range, where a number cast reading a number by its value within the type shows it.</summary>
        static readonly PathCell PastEveryInteger = new PathCell.Pair(Point(9223372036854775808m), Point(1m));

        /// <summary>
        /// A mode left unstated decides less, never more: every proper subset of the modes stated of an evaluator the registry
        /// names, where its rows can be read from it, answers every truth the whole set answers on each cell beside the registry's
        /// raw columns, and keeps every value the whole set keeps; but where it leaves out the timestamp read or the
        /// <c>DECIMAL</c> column, which are a target's measured facts rather than narrowings. So a typed reading of a type
        /// that holds numbers states how it reads one, since with a box or a boolean point alone it would answer a raise alone
        /// over a number its column reads.
        /// </summary>
        static void EachUnstatedModeDecidesLess()
        {
            var named = CosmosAxiomRows.ReadCalciteEvaluators(CosmosAxioms.All).Where(e => e.Evaluator.Modes.Count > 0)
                .GroupBy(e => e.Evaluator).Select(g => (Reader: g.First().Reader, Evaluator: g.Key)).ToList();
            ReadingMode[] facts = [ReadingMode.ReadsTimestamp, ReadingMode.DecimalColumn];
            var (cells, columns) = (Small.Concat(Wide).ToList(), ProbeRows.Columns);
            var more = new List<string>();
            foreach (var (reader, own) in named)
            {
                var whole = TableOf(reader, own);
                var modes = own.Modes.AsEnumerable().ToArray();
                foreach (var subset in Enumerable.Range(0, (1 << modes.Length) - 1).Select(mask => ValueSet.From(modes.Where((_, i) => (mask & (1 << i)) != 0))))
                {
                    if (facts.Any(fact => own.Modes.Contains(fact) && subset.Contains(fact) == false))
                        continue;

                    var given = own with { Modes = subset };
                    ReadingTable table;
                    try
                    {
                        table = TableOf(reader, given);
                    }
                    catch (InvalidOperationException)
                    {
                        continue;
                    }

                    foreach (var atom in Probed(reader))
                    {
                        more.AddRange(cells.Where(cell => (atom.OnCell(cell, columns, whole) & ~atom.OnCell(cell, columns, table)) != 0)
                            .Select(cell => $"{given}: {atom} on {cell} answers {atom.OnCell(cell, columns, table)}, where {own} answers {atom.OnCell(cell, columns, whole)}"));
                        foreach (var truth in new[] { true, false })
                            more.AddRange(cells.Where(cell => Kept(atom.Kept(truth, whole, columns), cell) && Kept(atom.Kept(truth, table, columns), cell) == false)
                                .Select(cell => $"{given}: {atom} kept {truth} leaves out {cell}, which {own} keeps"));
                    }

                    if ((Paired(reader).OnCell(PastEveryInteger, columns, whole) & ~Paired(reader).OnCell(PastEveryInteger, columns, table)) != 0)
                        more.Add($"{given}: {Paired(reader)} on {PastEveryInteger} answers less than {own}");
                }
            }

            more.Should().BeEmpty("a mode left unstated decides less, never more");
        }

        /// <summary>Whether an evaluator reads a number within its type's range, by its value or its parse.</summary>
        static bool Ranged(ReadingEvaluator evaluator) => evaluator.Modes.Contains(ReadingMode.ByValue) || evaluator.Modes.Contains(ReadingMode.Saturates);

        /// <summary>
        /// A parse of a target no production row names answers as Calcite's cast does in process, from rows the test writes
        /// stating the modes that cast gives: <c>SMALLINT</c> parses an integer within its range, raising past it, and
        /// <c>FLOAT</c>, which Calcite runs as a double, parses a double, rounding from 2^52. Over stored strings of digits at
        /// and past the type's edges and across a double's units, each one rendering as itself on both targets, the cell's
        /// answer is Calcite's; over any other stored value it holds Calcite's on every form each target returns, and what a
        /// row it keeps holds is every value Calcite gives that truth on. The same readings evaluated as rows naming another
        /// target say, <c>INTEGER</c>'s limits for <c>SMALLINT</c> and <c>INTEGER</c>'s parse for <c>FLOAT</c>, answer
        /// otherwise than Calcite somewhere.
        /// </summary>
        static void AnEvaluatorOfAnUnnamedTargetAnswersAsCalcite()
        {
            using var connection = MaterialisedTable.Open();
            var smallint = Asked(connection, Smallint, "SMALLINT", [30m, 32767m, -32768m],
                ["0", "30", "32767", "32768", "-32768", "-32769"],
                [new J.Num(30m), new J.Num(30.0m), new J.Num(32767m), new J.Num(32768m), new J.Num(2.5m), new J.Str("+7"), new J.Str(" 7"), new J.Str("30.0"),
                    new J.Str("1990-01-01 00:00:00"), new J.Bool(true), new J.Null(), null, new J.Obj(new SortedDictionary<string, J>(StringComparer.Ordinal))]);
            Holds(smallint, Evaluator(Smallint, "SMALLINT", ReadingMode.ByValue, ReadingMode.Saturates, ReadingMode.RoundsFrom(1L << 52)), true);
            Holds(smallint, RegistryEvaluator(Smallint, "INTEGER"), false);

            var @float = Asked(connection, Float, "FLOAT", [0.1m, 4503599627370496m, 9007199254740992m, 9007199254740993m],
                ["0", "30", "4503599627370495", "4503599627370496", "4503599627370497", "9007199254740991", "9007199254740992", "9007199254740993",
                    "9007199254740994", "9007199254740995", "18014398509481985", "-9007199254740993"],
                [new J.Num(30.0m), new J.Num(0.1m), new J.Num(4503599627370497m), new J.Num(4503599627370496.5m), new J.Num(9007199254740993m), new J.Num(9007199254740994m),
                    new J.Str("0.1"), new J.Str("1e30"), new J.Str(" 7"), new J.Str("NaN"), new J.Bool(false), new J.Null(), null, new J.Arr([])]);
            Holds(@float, Evaluator(Float, "FLOAT", ReadingMode.ByDouble, ReadingMode.RoundsFrom(1L << 52)), true);
            Holds(@float, RegistryEvaluator(Float, "INTEGER"), false);
        }

        /// <summary>What Calcite answers of a reading compared with each literal by each operator over each stored value, on every form each target returns it in.</summary>
        static List<(PredicateAtom Atom, J? Value, PathCell Cell, bool Digits, Truths Calcite)> Asked(System.Data.Common.DbConnection connection, string reader, string type, decimal[] literals, string[] digits, J?[] others)
        {
            var stored = digits.Select(text => (Value: (J?)new J.Str(text), Digits: true)).Concat(others.Select(value => (Value: value, Digits: false)))
                .SelectMany(s => Documents.Returned(s.Value).Select(form => (s.Value, s.Digits, Form: form))).ToList();
            var table = MaterialisedTable.Of(stored.Select(s => s.Form is null ? "{}" : "{\"a\":" + Documents.Json(s.Form) + "}"));
            var ops = new[] { PredicateAtom.Equal, PredicateAtom.NotEqual, PredicateAtom.Less, PredicateAtom.GreaterOrEqual };
            return [.. ops.SelectMany(op => literals.Select(literal => (Op: op, Literal: literal))).SelectMany(c =>
                table.Values(connection, $"CAST(JSON_VALUE(\"d\", '$.a') AS {type}) {c.Op} {c.Literal.ToString(CultureInfo.InvariantCulture)}")
                    .Select((answer, i) => (PredicateAtom.Compare(reader, c.Op, Of(c.Literal)), stored[i].Value, CellOf(stored[i].Value), stored[i].Digits, TruthOf(answer))))];
        }

        /// <summary>
        /// Holds an evaluator of a reading to what Calcite answered of it, or, where it should not hold, that it answers
        /// otherwise than Calcite on some value.
        /// </summary>
        static void Holds(List<(PredicateAtom Atom, J? Value, PathCell Cell, bool Digits, Truths Calcite)> asked, ReadingEvaluator evaluator, bool holds)
        {
            var table = TableOf(asked[0].Atom.Reader, evaluator);
            var wrong = asked.Select(a => (a.Atom, a.Value, a.Digits, a.Calcite, Answer: a.Atom.OnCell(a.Cell, RawTruths.Empty, table)))
                .Where(a => a.Digits ? a.Answer != a.Calcite : (a.Answer & a.Calcite) == 0)
                .Select(a => $"{a.Atom} over {a.Value?.ToString() ?? "absent"}: {a.Answer}, where Calcite answers {a.Calcite}").ToList();
            if (holds == false)
            {
                wrong.Should().NotBeEmpty($"{evaluator} answers as another target's rows say, not as Calcite's cast of this one");
                return;
            }

            wrong.Should().BeEmpty($"{evaluator} answers as its rows say, as Calcite does");
            foreach (var (atom, value, cell, _, calcite) in asked.Where(a => a.Calcite is T or F))
                Kept(atom.Kept(calcite == T, table, RawTruths.Empty), cell).Should().BeTrue($"{atom} is {calcite} over {value?.ToString() ?? "absent"} in Calcite, so a row {evaluator} keeps so may hold it");
        }

        /// <summary>Whether what a path holds may be the cell's value.</summary>
        static bool Kept(PathValues kept, PathCell cell) => cell switch
        {
            PathCell.Point { Value: var v } => kept.Admits(v),
            PathCell.Null => kept.Admits(NullValue),
            PathCell.Absent => kept.IsPresent == false,
            PathCell.Structure { Type: var type } => kept.Kinds.Contains(type),
            _ => true,
        };

        /// <summary>
        /// A type is matched by its whole spelling: an evaluator of <c>DECIMAL(19, 4)</c> whose rows restate <c>DECIMAL</c>'s
        /// modes answers and keeps as <c>DECIMAL</c>'s on every cell; one no mode row names is given no other type's modes,
        /// <c>DECIMAL</c>'s included, and fails the reading of its rows in both graphs, as two evaluators for one reading do.
        /// </summary>
        static void ATypeIsMatchedByItsWholeSpelling()
        {
            const string scaled = "DECIMAL(19, 4)";
            var reader = PredicateAtom.TypedReader("DECIMAL");
            var own = CosmosAxiomRows.ReadCalciteEvaluators(CosmosAxioms.All).First(e => e.Reader == reader).Evaluator;
            var decimals = CosmosAxiomRows.ReadEvaluatorModes(CosmosAxioms.All).Where(m => m.Evaluator == CalciteEvaluator.NumberCast && m.Type == "DECIMAL").Select(m => m.Mode).ToArray();
            var restated = Evaluator(reader, scaled, decimals);
            (restated.Type, restated.Modes).Should().Be((scaled, own.Modes));

            var (mine, theirs) = (TableOf(reader, restated), TableOf(reader, own));
            var cells = Small.Concat([Point(9007199254740993m), Point(9223372036854775808m), Point(1.23456m), Point("1.23456"), Point("1e30"),
                new PathCell.Numbers(true, Bound.AtLeast(9007199254740992m), Bound.AtMost(9007199254740999m), ValueSet<string>.Empty)]).ToList();
            var atoms = Atoms(reader).Concat(new[] { 1.2345m, 9007199254740993m }.Select(literal => PredicateAtom.Compare(reader, PredicateAtom.Equal, Of(literal)))).ToList();
            foreach (var atom in atoms)
            {
                cells.Where(cell => atom.OnCell(cell, RawTruths.Empty, mine) != atom.OnCell(cell, RawTruths.Empty, theirs)).Should().BeEmpty($"{atom} by {restated} answers as by {own}");
                foreach (var truth in new[] { true, false })
                    atom.Kept(truth, mine, RawTruths.Empty).Should().Be(atom.Kept(truth, theirs, RawTruths.Empty), $"{atom} kept {truth}");
            }

            var unstated = PredicateAtom.TypedReader(scaled);
            var read = CosmosAxiomRows.ReadCalciteEvaluators([.. CosmosAxioms.All, Row(new(unstated, CalciteEvaluator.NumberCast, scaled))]).Single(e => e.Reader == unstated);
            read.Evaluator.Modes.AsEnumerable().Should().BeEmpty("no mode row names the type as it is spelled");
            foreach (var (graph, settle) in SettledWith((unstated, read.Evaluator, read.Row)))
                FluentActions.Invoking(settle).Should().Throw<RuleEvaluationException>(graph).WithInnerException<InvalidOperationException>()
                    .WithMessage($"The reading {unstated} is evaluated by *, of a type no row states a mode of.");
        }

        /// <summary>
        /// Rows an evaluator cannot read fail the reading of its rows rather than be evaluated as though they said less: a mode
        /// stated of an evaluator with no reading for it beside the others, a float's under the number cast of <c>REAL</c>,
        /// which reads a number by its value or its double alone, the timestamp read beside a double's parse, and a way of
        /// reading a number, a box or a boolean point stated of a typed reading of a type that holds no such value among them;
        /// two modes of one kind; a typed reading of a type that holds numbers whose rows state no way of reading one; a number
        /// cast whose rows state no parse, or two, or under any parse no rounding from where a double's unit is whole, which the
        /// service's read-back gives every parse; and a mode read within a type's range, of a type no range is given for.
        /// </summary>
        static void ARowAnEvaluatorCannotReadFailsTheReading()
        {
            var real = PredicateAtom.CastReader("REAL", PredicateAtom.TextReader);
            var (integer, bigint, @double, scaled) = (PredicateAtom.TypedReader("INTEGER"), PredicateAtom.TypedReader("BIGINT"), PredicateAtom.TypedReader("DOUBLE"), PredicateAtom.TypedReader("DECIMAL(19, 4)"));
            var boolean = PredicateAtom.TypedReader("BOOLEAN");
            foreach (var (reader, evaluator, why) in new[]
            {
                (Float, Evaluator(Float, "FLOAT", ReadingMode.ByDouble), "which reads one RoundsFrom where its rows state 0"),
                (Smallint, Evaluator(Smallint, "SMALLINT", ReadingMode.ByValue, ReadingMode.Saturates), "which reads one RoundsFrom where its rows state 0"),
                (scaled, Evaluator(scaled, "DECIMAL(19, 4)", ReadingMode.ParsesDecimal), "which reads one RoundsFrom where its rows state 0"),
                (Float, Evaluator(Float, "FLOAT", ReadingMode.ByDouble, ReadingMode.RoundsFrom(1L << 52), ReadingMode.RoundsFrom(1L << 53)), "which reads one RoundsFrom where its rows state 2"),
                (bigint, Evaluator(CalciteEvaluator.Typed, bigint, "BIGINT", ReadingMode.ByValue, ReadingMode.IntBox, ReadingMode.LongBox), "which reads one NumberBox where its rows state 2"),
                (PredicateAtom.TextReader, Evaluator(CalciteEvaluator.Text, PredicateAtom.TextReader, "", ReadingMode.FirstUnits('+', '9'), ReadingMode.FirstUnits('0', '9')), "which reads one FirstUnits where its rows state 2"),
                (real, Evaluator(real, "REAL", ReadingMode.ByFloat, ReadingMode.RoundsFrom(1L << 52)), "which has no reading for NumberReads=float"),
                (Float, Evaluator(Float, "FLOAT", ReadingMode.ByDouble, ReadingMode.RoundsFrom(1L << 52), ReadingMode.ReadsTimestamp), "which has no reading for ReadsTimestamp"),
                (Smallint, Evaluator(Smallint, "SMALLINT", ReadingMode.ByValue, ReadingMode.Saturates, ReadingMode.ExactTo(1L << 53)), "which has no reading for ExactTo=9007199254740992"),
                (Smallint, Evaluator(Smallint, "SMALLINT", ReadingMode.RoundsFrom(1L << 52)), "which reads one parse where its rows state 0"),
                (Smallint, Evaluator(Smallint, "SMALLINT", ReadingMode.ByValue, ReadingMode.Saturates, ReadingMode.ParsesDecimal), "which reads one parse where its rows state 2"),
                (integer, Evaluator(CalciteEvaluator.Typed, integer, "INTEGER", ReadingMode.ByValue, ReadingMode.Saturates), "which has no reading for Saturates"),
                (@double, Evaluator(CalciteEvaluator.Typed, @double, "DOUBLE", ReadingMode.ByDouble, ReadingMode.ExactTo(1L << 53)), "which has no reading for ExactTo=9007199254740992"),
                (integer, Evaluator(CalciteEvaluator.Typed, integer, "INTEGER", ReadingMode.IntBox, ReadingMode.RaisesOverDigits), "which has no reading for RaisesOverDigits"),
                (integer, Evaluator(CalciteEvaluator.Typed, integer, "INTEGER", ReadingMode.IntBox), "which reads one NumberReads where its rows state 0"),
                (integer, Evaluator(CalciteEvaluator.Typed, integer, "INTEGER", ReadingMode.BooleanPoint), "which has no reading for BooleanPoint"),
                (integer, Evaluator(CalciteEvaluator.Typed, integer, "INTEGER", ReadingMode.ByValue, ReadingMode.BooleanPoint), "which has no reading for BooleanPoint"),
                (boolean, Evaluator(CalciteEvaluator.Typed, boolean, "BOOLEAN", ReadingMode.BooleanPoint, ReadingMode.IntBox), "which has no reading for NumberBox=int"),
                (boolean, Evaluator(CalciteEvaluator.Typed, boolean, "BOOLEAN", ReadingMode.BooleanPoint, ReadingMode.ByDouble), "which has no reading for NumberReads=double"),
                (@double, Evaluator(CalciteEvaluator.Typed, @double, "DOUBLE", ReadingMode.ByDouble, ReadingMode.RaisesOverDigits, ReadingMode.IntBox), "which has no reading for RaisesOverDigits"),
                (PredicateAtom.TextReader, Evaluator(CalciteEvaluator.Text, PredicateAtom.TextReader, "", ReadingMode.FirstUnits('+', '9'), ReadingMode.ByValue), "which has no reading for NumberReads=value"),
                (PredicateAtom.RawReader, Evaluator(CalciteEvaluator.Raw, PredicateAtom.RawReader, "", ReadingMode.FirstUnits('+', '9')), "which has no reading for FirstUnits=+..9"),
            })
                FluentActions.Invoking(() => TableOf(reader, evaluator)).Should().Throw<InvalidOperationException>($"{evaluator} cannot be read").WithMessage($"The reading {reader} is evaluated by {evaluator}, {why}.");

            foreach (var (reader, evaluator) in new[]
            {
                (@double, Evaluator(CalciteEvaluator.Typed, @double, "DOUBLE", ReadingMode.ByValue)),
                (Float, Evaluator(Float, "FLOAT", ReadingMode.Saturates, ReadingMode.RoundsFrom(1L << 52))),
            })
                FluentActions.Invoking(() => TableOf(reader, evaluator)).Should().Throw<InvalidOperationException>($"{evaluator} cannot be read").WithMessage(OutOfRange);
        }

        /// <summary>The evaluator rows the test writes name for a reading: the number cast's of a type, with the modes they state of it.</summary>
        static ReadingEvaluator Evaluator(string reader, string type, params ReadingMode[] modes) => Evaluator(CalciteEvaluator.NumberCast, reader, type, modes);

        /// <summary>The evaluator rows the test writes name for a reading, of a type, with the modes they state of it.</summary>
        static ReadingEvaluator Evaluator(CalciteEvaluator evaluator, string reader, string type, params ReadingMode[] modes) =>
            CosmosAxiomRows.ReadCalciteEvaluators([Row(new(reader, evaluator, type), [.. modes.Select(mode => new CosmosEvaluatorMode(evaluator, type, mode))])]).Single().Evaluator;

        /// <summary>The evaluator of a reading where a row the test writes names the number cast of a type the registry's rows state the modes of.</summary>
        static ReadingEvaluator RegistryEvaluator(string reader, string type) =>
            CosmosAxiomRows.ReadCalciteEvaluators([.. CosmosAxioms.All, Row(new(reader, CalciteEvaluator.NumberCast, type))]).Single(e => e.Reader == reader).Evaluator;

        /// <summary>A row the test writes, naming an evaluator and stating modes.</summary>
        static CosmosAxiom Row(CosmosCalciteEvaluator evaluator, IReadOnlyList<CosmosEvaluatorMode>? modes = null) =>
            new(Written, "A row the test writes.", CosmosAxiomTarget.Calcite, new(2026, 12, 11), nameof(EveryModeIsARow), Evaluators: [evaluator], Modes: modes);

        /// <summary>A reading evaluated by an evaluator over every class, as the readings rules settle a row naming it.</summary>
        static ReadingTable TableOf(string reader, ReadingEvaluator evaluator) =>
            CosmosValueClasses.Cells.AsEnumerable().Select(kind => ReadingTable.EvaluatedBy(reader, kind, evaluator, Written)).Aggregate(ReadingTable.Union.Merge);

        /// <summary>
        /// Both graphs' readings settled from the registry's rows with these evaluator rows beside them: S defined, and the
        /// facts graph's root built.
        /// </summary>
        static IEnumerable<(string Graph, Action Settle)> SettledWith(params (string Reader, ReadingEvaluator Evaluator, string Row)[] added) =>
        [
            ("S", () => RenderingTheory.Define(ProbeRows.Measured with { CalciteEvaluators = [.. ProbeRows.Measured.CalciteEvaluators, .. added] })),
            ("the facts graph", () => new JsonContexts(CosmosReasoning.Rows with { Calcite = CosmosReasoning.Rows.Calcite with { Evaluators = [.. CosmosReasoning.Rows.Calcite.Evaluators, .. added] } })),
        ];

        /// <summary>The cell of a stored value, or of an absent path.</summary>
        static PathCell CellOf(J? value) => value switch
        {
            null => new PathCell.Absent(),
            J.Null => new PathCell.Null(),
            J.Num n => Point(n.Value),
            J.Str s => Point(s.Value),
            J.Bool b => Point(b.Value),
            J.Obj => new PathCell.Structure(ObjectType),
            J.Arr => new PathCell.Structure(ArrayType),
            _ => throw new NotSupportedException(value.GetType().Name),
        };

        /// <summary>What Calcite's value of a comparison is as a truth: a raise where the row's evaluation threw.</summary>
        static Truths TruthOf(object? answer) => answer switch
        {
            true => T,
            false => F,
            null => U,
            Exception => R,
            _ => throw new NotSupportedException(answer.GetType().Name),
        };

        static PathCell Point(decimal value) => new PathCell.Point(Of(value));

        static PathCell Point(string value) => new PathCell.Point(Of(value));

        static PathCell Point(bool value) => new PathCell.Point(Of(value));

    }

}
