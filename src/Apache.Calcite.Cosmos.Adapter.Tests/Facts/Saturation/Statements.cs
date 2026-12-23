using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

using JsonFact = Apache.Calcite.Cosmos.Facts.JsonFact;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation
{

    /// <summary>
    /// Random filters over a declaration's paths, in the typed IR, of the shapes the loader builds: each reading compared
    /// with a literal of the kind it yields or with a parameter, a membership, a null test, a type test, <c>LIKE</c>, a
    /// <c>CASE</c> and the connectives.
    /// </summary>
    static class Statements
    {

        static readonly string[] Texts = { "30", "30.0", "true", "x", "", "1e30", "1.0E30", "abc", "7", "2.5", "k0", "k1" };

        static readonly decimal[] Numbers = { 30m, 7m, -1m, 0m, 2.5m, 10m };

        static readonly string[] Orderings = { PredicateAtom.Less, PredicateAtom.LessOrEqual, PredicateAtom.Greater, PredicateAtom.GreaterOrEqual };

        /// <summary>
        /// Draws a statement of one to four conjuncts. A third of them share an atom with another, so that one conjunct's
        /// facts meet another's terms: <c>a = 'x' AND NOT (a = 'x' AND b = 'y')</c>.
        /// </summary>
        public static IReadOnlyList<SqlPredicate> Draw(Random random, Declaration declaration)
        {
            var atoms = new List<SqlPredicate>();
            var conjuncts = new List<SqlPredicate>();
            for (var n = 1 + random.Next(4); n > 0; n--)
                conjuncts.Add(Predicate(random, declaration, 0, atoms));

            // Drawn after the rest, so what the stream drew before moves not.
            if (random.Next(2) == 0)
                conjuncts.Add(Besides(random));

            return conjuncts;
        }

        /// <summary>
        /// The columns <see cref="Besides"/> draws a raw value's from, a field's typed <c>VARIANT</c>, <c>ANY</c> or
        /// <c>VARCHAR</c>, three so that each seed's draw is kept. A <c>CHAR</c> column's raw value is read by
        /// <see cref="Placed"/>'s twins and by the cell grids.
        /// </summary>
        static readonly string[] BesideColumns = ["VARIANT", "ANY", "VARCHAR"];

        /// <summary>
        /// Draws a conjunct whose raise or window the reduce must read: a raw value in a named column against a parameter by
        /// an ordering or <c>&lt;&gt;</c>, as the loader builds a field, a <c>VARIANT</c>'s ordering failing to compile; a type
        /// or presence test of a <c>RETURNING</c> or of a raw value in a named column, which raise where the reading does and
        /// everywhere; a reading that compares doubles, floats or decimals against a number no double holds exactly, or casts
        /// the text to an integer against a whole one; or a reading that renders a number, the text, a raw value or its cast
        /// to text, against the texts the service and Java spell one as. Bare or negated.
        /// </summary>
        static SqlPredicate Besides(Random random)
        {
            var paths = new[] { Declaration.Kind, Declaration.A, Declaration.B, Declaration.N, Declaration.N, Declaration.V };
            var path = paths[random.Next(paths.Length)];
            string Column() => BesideColumns[random.Next(BesideColumns.Length)];
            SqlValue Returning() => new SqlValue.Typed(path, new[] { "INTEGER", "BIGINT", "DOUBLE", "DECIMAL", "BOOLEAN" }[random.Next(5)]);

            SqlPredicate drawn;
            switch (random.Next(3))
            {
                case 0:
                {
                    var column = Column();
                    var op = random.Next(5) == 0 ? PredicateAtom.NotEqual : Orderings[random.Next(Orderings.Length)];
                    drawn = new SqlPredicate.Compare(op, new SqlValue.Raw(path) { Column = column }, new SqlValue.Parameter(random.Next(2), column));
                    break;
                }

                case 1:
                {
                    SqlValue tested = random.Next(2) == 0 ? Returning() : new SqlValue.Raw(path) { Column = Column() };
                    drawn = random.Next(3) == 0 ? new SqlPredicate.IsDefined(tested) : new SqlPredicate.TypeTest(TypeTests[random.Next(TypeTests.Length)], tested);
                    break;
                }

                default:
                {
                    // A VARCHAR column is compared with a number through a cast, which the loader reads as no raw value.
                    var pool = Near;
                    SqlValue reading;
                    switch (random.Next(4))
                    {
                        case 0:
                            reading = new SqlValue.Typed(path, new[] { "DOUBLE", "FLOAT", "REAL", "INTEGER", "BIGINT", "DECIMAL" }[random.Next(6)]);
                            break;
                        case 1:
                            var target = new[] { "DOUBLE", "INTEGER", "BIGINT" }[random.Next(3)];
                            reading = new SqlValue.Cast(target, new SqlValue.Text(path));
                            pool = target == "DOUBLE" ? Near : Whole;
                            break;
                        case 2:
                            reading = new SqlValue.Raw(path) { Column = random.Next(2) == 0 ? "VARIANT" : "ANY" };
                            break;
                        default:
                            // The cast through no named column, as the rest of the population draws it: through a VARIANT the
                            // coarse verdicts read a number as its rendering where Calcite casts it to null (TODO.md, "The facts
                            // graph reads a text cast of a raw value as its rendering"), a wrong answer placed with that fix.
                            reading = random.Next(3) switch
                            {
                                0 => new SqlValue.Text(path),
                                1 => new SqlValue.Raw(path),
                                _ => new SqlValue.Cast("VARCHAR", new SqlValue.Raw(path)),
                            };
                            pool = NearTexts;
                            break;
                    }

                    drawn = random.Next(4) == 0
                        ? new SqlPredicate.In(reading, ValueSet.Of(pool[random.Next(pool.Length)].Value, pool[random.Next(pool.Length)].Value))
                        : new SqlPredicate.Compare(Op(random), reading, pool[random.Next(pool.Length)]);
                    break;
                }
            }

            return random.Next(4) == 0 ? new SqlPredicate.Not(drawn) : drawn;
        }

        /// <summary>Numbers no double holds exactly: two spellings of a tenth, a ten-millionth, and a fraction whose double is whole.</summary>
        static readonly SqlValue.Literal[] Near = [SqlValue.Of(0.1m), SqlValue.Of(0.10000000000000001m), SqlValue.Of(0.0000001m), SqlValue.Of(6.0000000000000001m)];

        /// <summary>Whole numbers a cast to an integer is compared with, one written with a point.</summary>
        static readonly SqlValue.Literal[] Whole = [SqlValue.Of(6m), SqlValue.Of(0m), SqlValue.Of(30m), SqlValue.Of(6.0m)];

        /// <summary>
        /// Texts a number may render as, or seem to: the service's digits of a whole double and Java's spelling of any other
        /// (6, 30, 0.1, 1.0E-7), and spellings neither returns (6.0 for a whole one, 0.10000000000000001, 1E-7).
        /// </summary>
        static readonly SqlValue.Literal[] NearTexts = [.. new[] { "0.1", "6", "6.0", "0.10000000000000001", "1E-7", "1.0E-7", "30", "30.0" }.Select(t => SqlValue.Of(t))];

        /// <summary>
        /// Draws one predicate, sharing an atom already drawn now and then.
        /// </summary>
        public static SqlPredicate Predicate(Random random, Declaration declaration, int depth, List<SqlPredicate> atoms)
        {
            var roll = random.Next(20);
            if (depth < 2 && roll < 4)
                return new SqlPredicate.Not(Predicate(random, declaration, depth + 1, atoms));

            if (depth < 2 && roll < 8)
            {
                var arms = Enumerable.Range(0, 2 + random.Next(2)).Select(_ => Predicate(random, declaration, depth + 1, atoms)).ToArray();
                var junction = random.Next(2) == 0 ? SqlPredicate.AllOf(arms) : SqlPredicate.AnyOf(arms);
                return junction;
            }

            if (roll == 8)
                return new SqlPredicate.Opaque(random.Next(3));

            // F learns nothing of a CASE, which it must read as it reads an opaque term; its ELSE now and then a constant.
            if (depth < 2 && roll == 9)
                return new SqlPredicate.Case(Predicate(random, declaration, depth + 1, atoms), Predicate(random, declaration, depth + 1, atoms),
                    random.Next(4) == 0 ? new SqlPredicate.Constant(random.Next(3) switch { 0 => true, 1 => false, _ => null }) : Predicate(random, declaration, depth + 1, atoms));

            if (atoms.Count > 0 && random.Next(3) == 0)
                return atoms[random.Next(atoms.Count)];

            var atom = Atom(random, declaration);
            atoms.Add(atom);
            return atom;
        }

        static SqlPredicate Atom(Random random, Declaration declaration)
        {
            var paths = new[] { Declaration.Kind, Declaration.A, Declaration.A, Declaration.B, Declaration.N, Declaration.N, Declaration.V, Declaration.O };
            var path = paths[random.Next(paths.Length)];
            var reading = Reading(random, path);

            var roll = random.Next(20);
            if (roll < 3)
                return new SqlPredicate.IsNull(reading);
            if (roll < 4)
                return new SqlPredicate.Not(new SqlPredicate.IsNull(reading));
            if (roll < 6)
                return new SqlPredicate.Compare(Op(random), reading, Parameter(random, reading));
            if (roll < 10)
                return new SqlPredicate.In(reading, ValueSet.From(Enumerable.Range(0, 1 + random.Next(3)).Select(_ => Literal(random, declaration, path, reading).Value)));
            if (roll == 17)
                return new SqlPredicate.TypeTest(TypeTests[random.Next(TypeTests.Length)], new SqlValue.Raw(path));
            if (roll == 18)
                return Affix(random, declaration, path);
            if (roll == 19)
                return new SqlPredicate.IsDefined(new SqlValue.Raw(path));

            return new SqlPredicate.Compare(Op(random), reading, Literal(random, declaration, path, reading));
        }

        static readonly string[] TypeTests = ["IS_NULL", "IS_STRING", "IS_NUMBER", "IS_BOOL", "IS_OBJECT", "IS_ARRAY", "IS_PRIMITIVE"];

        /// <summary>
        /// <c>LIKE</c> of the text accessor or the cast to text of a raw value, against a pattern made of a string the path
        /// may render as: itself, a prefix, a suffix or an infix, <c>%</c> alone, or one with <c>_</c>, which F does not
        /// decide; never a bracket, which the loader leaves opaque.
        /// </summary>
        static SqlPredicate Affix(Random random, Declaration declaration, JsonDocumentPath path)
        {
            SqlValue reading = random.Next(4) == 0 ? new SqlValue.Cast("VARCHAR", new SqlValue.Raw(path)) : new SqlValue.Text(path);
            var s = JsonValues.StringOf(Literal(random, declaration, path, reading).Value);
            var pattern = random.Next(8) switch
            {
                0 => s,
                1 => s + "%",
                2 => "%" + s,
                3 => "%" + (s.Length > 1 ? s[1..] : ""),
                4 => (s.Length > 0 ? s[..1] : "") + "%",
                5 => "%",
                6 => "_" + (s.Length > 0 ? s[1..] : ""),
                _ => "%" + (s.Length > 0 ? s[^1..] : "") + "%",
            };

            return new SqlPredicate.Affix(PredicateAtom.LikeTest, reading, pattern.Replace("[", "").Replace("]", ""));
        }

        /// <summary>
        /// Draws, from the stream of characters, conjuncts that compare a path with strings from all three bands: an
        /// equality, a membership, or a disjunction of two of them, over the text or the raw value. Half the time the
        /// strings are those the declaration's own domain of the path names, so that a filter and a declaration meet.
        /// </summary>
        /// <remarks>
        /// What a filter's <c>=</c> and <c>IN</c> say of a path's characters is the theory's to derive, per disjunct; these
        /// are what it is checked on, appended to what the trial's stream drew, which they leave as it was.
        /// </remarks>
        public static IEnumerable<SqlPredicate> Banded(Random bands, Declaration declaration)
        {
            if (bands.Next(2) == 0)
                yield break;

            var paths = new[] { Declaration.A, Declaration.B, Declaration.N };

            SqlPredicate Atom(JsonDocumentPath path)
            {
                var pool = declaration.BandedNames.TryGetValue(path, out var named) && bands.Next(2) == 0
                    ? named
                    : Declaration.BandedStrings.Append("x").Append("30").ToList();

                SqlValue reading = bands.Next(3) == 0 ? new SqlValue.Raw(path) : new SqlValue.Text(path);
                return bands.Next(2) == 0
                    ? new SqlPredicate.Compare(PredicateAtom.Equal, reading, SqlValue.Of(pool[bands.Next(pool.Count)]))
                    : new SqlPredicate.In(reading, ValueSet.From(Enumerable.Range(0, 1 + bands.Next(3)).Select(_ => SqlValue.Of(pool[bands.Next(pool.Count)]).Value)));
            }

            var first = paths[bands.Next(paths.Length)];
            yield return bands.Next(3) == 0
                ? SqlPredicate.AnyOf(new[] { Atom(first), Atom(bands.Next(3) == 0 ? paths[bands.Next(paths.Length)] : first) })
                : Atom(first);
        }

        /// <summary>
        /// Draws, from a stream of its own, what the correlate rule asks the raises question of beside a traversal: one to
        /// three conjuncts over one or two traversals of the declaration's scalar paths, which hold an array now and then,
        /// two of one array among them, and at least one over an element. Such a conjunct reads the element as the loader
        /// reads a column bound to one, its text written apart as a field or not: compared, a member, tested for null, matched,
        /// or cast to a number or a boolean; now and then through a reading no row measured of it, a raw value's, its cast to
        /// text or a <c>RETURNING</c>, or it reads an element of a type or a form no row names, <c>RETURNING INTEGER ARRAY</c>'s
        /// or one written <c>WITH ORDINALITY</c>; now and then beside a conjunct of the document in one disjunction. Any other
        /// is of the document: its text compared, or a conjunct the trial drew. Each negated now and then.
        /// </summary>
        public static IReadOnlyList<SqlPredicate> Traversed(Random random, Declaration declaration, IReadOnlyList<SqlPredicate> drawn)
        {
            var arrays = new[] { Declaration.A, Declaration.B, Declaration.N };
            var first = arrays[random.Next(arrays.Length)];
            var elements = new List<JsonDocumentPath>
            {
                random.Next(6) switch { 0 => first.Yielded("INTEGER", "ARRAY", 0), 1 => first.Yielded("VARCHAR", "ARRAY WITH ORDINALITY", 0), _ => first.Yielded("VARCHAR", "ARRAY", 0) },
            };
            if (random.Next(3) == 0)
                elements.Add((random.Next(2) == 0 ? first : arrays[random.Next(arrays.Length)]).Yielded("VARCHAR", "ARRAY", 1));

            SqlValue.Literal Text() => SqlValue.Of(random.Next(3) == 0 ? ElementTexts[random.Next(ElementTexts.Length)] : Texts[random.Next(Texts.Length)]);

            SqlPredicate Document()
            {
                var path = Declaration.Paths[random.Next(Declaration.Paths.Length)];
                var text = new SqlValue.Text(path);
                return random.Next(3) switch
                {
                    0 => new SqlPredicate.IsNull(text),
                    1 => new SqlPredicate.In(text, ValueSet.Of(Literal(random, declaration, path, text).Value, Literal(random, declaration, path, text).Value)),
                    _ => new SqlPredicate.Compare(Op(random), text, Literal(random, declaration, path, text)),
                };
            }

            SqlPredicate Element()
            {
                var element = elements[random.Next(elements.Count)];
                SqlValue text = random.Next(2) == 0 ? new SqlValue.Text(element) : new SqlValue.Text(element) { Form = PredicateAtom.FieldForm };
                switch (random.Next(14))
                {
                    case < 3:
                        return new SqlPredicate.Compare(Op(random), text, Text());
                    case 3:
                        return new SqlPredicate.In(text, ValueSet.Of(Text().Value, Text().Value));
                    case 4:
                        return new SqlPredicate.IsNull(text);
                    case 5:
                    {
                        var s = JsonValues.StringOf(Text().Value);
                        var pattern = random.Next(4) switch { 0 => s, 1 => s + "%", 2 => "%" + s, _ => "_" + (s.Length > 0 ? s[1..] : "") };
                        return new SqlPredicate.Affix(PredicateAtom.LikeTest, text, pattern.Replace("[", "").Replace("]", ""));
                    }

                    case < 11:
                    {
                        var target = new[] { "INTEGER", "BIGINT", "DOUBLE", "BOOLEAN" }[random.Next(4)];
                        var cast = new SqlValue.Cast(target, text);
                        return target == "BOOLEAN" ? new SqlPredicate.Compare(PredicateAtom.Equal, cast, SqlValue.Of(random.Next(2) == 0))
                            : random.Next(5) == 0 ? new SqlPredicate.IsNull(cast)
                            : new SqlPredicate.Compare(Op(random), cast, random.Next(2) == 0 ? Whole[random.Next(Whole.Length)] : SqlValue.Of(Numbers[random.Next(Numbers.Length)]));
                    }

                    case 11:
                        return random.Next(2) == 0 ? new SqlPredicate.Compare(PredicateAtom.Equal, new SqlValue.Raw(element), Text()) : new SqlPredicate.In(new SqlValue.Raw(element), ValueSet.Of(Text().Value, Text().Value));
                    case 12:
                        return new SqlPredicate.Compare(PredicateAtom.Equal, new SqlValue.Cast("VARCHAR", new SqlValue.Raw(element)), Text());
                    default:
                        return new SqlPredicate.Compare(PredicateAtom.Equal, new SqlValue.Typed(element, "VARCHAR"), Text());
                }
            }

            var conjuncts = new List<SqlPredicate>();
            for (var n = 1 + random.Next(3); n > 0; n--)
            {
                var conjunct = random.Next(8) switch
                {
                    < 5 => Element(),
                    5 => SqlPredicate.AnyOf([Element(), Document()]),
                    6 => Document(),
                    _ => drawn[random.Next(drawn.Count)],
                };

                conjuncts.Add(random.Next(5) == 0 ? new SqlPredicate.Not(conjunct) : conjunct);
            }

            if (conjuncts.All(c => IrEval.Elements(c).Count == 0))
                conjuncts.Add(Element());

            return conjuncts;
        }

        /// <summary>Texts an element a traversal yields is compared with: those a drawn array of strings holds (<see cref="Declaration.StringArrays"/>).</summary>
        static readonly string[] ElementTexts = ["1", "2", "30", "x", "7", "abc", " 30 ", "2.5", "true", "false", "1e30", ""];

        /// <summary>
        /// Draws, from a stream of its own, strings computed from the declaration's paths and from strings of every class:
        /// a concatenation, a case mapping, a window, a reversal, a repetition, a replacement, a trim and a conditional,
        /// nested two deep, as the loader reads a call of each. What the theory derives of their characters is checked on
        /// them (<see cref="PopulationD"/>).
        /// </summary>
        public static IReadOnlyList<SqlValue> Computed(Random random, Declaration declaration)
        {
            var paths = new[] { Declaration.A, Declaration.B, Declaration.N, Declaration.V };

            SqlValue Leaf()
            {
                if (random.Next(3) > 0)
                    return new SqlValue.Text(paths[random.Next(paths.Length)]);

                var pool = Declaration.BandedStrings.Append("x").Append("").Append(" a ").Concat(declaration.BandedNames.Values.SelectMany(named => named)).ToArray();
                return SqlValue.Of(pool[random.Next(pool.Length)]);
            }

            SqlValue Number(int least, int most) => SqlValue.Of((decimal)random.Next(least, most + 1));

            SqlValue Term(int depth)
            {
                if (depth == 0 || random.Next(4) == 0)
                    return Leaf();

                SqlValue Next() => Term(depth - 1);

                return random.Next(12) switch
                {
                    0 => new SqlValue.Call("||", [Next(), Next()]),
                    1 => new SqlValue.Call(StringCalls.ConcatFunction, [Next(), Next(), Next()]),
                    2 or 3 => new SqlValue.Call("UPPER", [Next()]),
                    4 => new SqlValue.Call("LOWER", [Next()]),
                    5 => new SqlValue.Call("SUBSTRING", [Next(), Number(-1, 3), Number(0, 3)]),
                    6 => new SqlValue.Call(random.Next(2) == 0 ? "LEFT" : "RIGHT", [Next(), Number(0, 2)]),
                    7 => new SqlValue.Call(StringCalls.Reverse, [Next()]),
                    8 => new SqlValue.Call("REPEAT", [Next(), Number(0, 2)]),
                    9 => new SqlValue.Call("REPLACE", [Next(), SqlValue.Of(random.Next(2) == 0 ? "a" : "x"), Next()]),
                    10 => new SqlValue.Call(new[] { "TRIM BOTH", "TRIM LEADING", "TRIM TRAILING" }[random.Next(3)], [SqlValue.Of(" "), Next()]),
                    _ => new SqlValue.Call("CASE", [Next(), Next()]),
                };
            }

            // Each case mapping over a string of one class, beside three terms drawn whole: the mapping is where a class
            // can be gained, and a term drawn whole reaches one over a single class only now and then.
            SqlValue Banded() => SqlValue.Of(Declaration.BandedStrings[random.Next(Declaration.BandedStrings.Length)]);

            return Enumerable.Range(0, 3).Select(_ => Term(2))
                .Append(new SqlValue.Call("UPPER", [Banded()]))
                .Append(new SqlValue.Call("LOWER", [Banded()]))
                .ToArray();
        }

        /// <summary>
        /// Draws, from a stream of its own, what S reads beyond a path's reading against a literal (h10 to h12): a computed
        /// place against a literal of its type, typed as the loader types one; two readings compared; and a raw value
        /// beside a literal of each class, its null test and its cast to text. Each bare, negated, beneath a guard, as a
        /// condition, or beside a sibling; never an opaque term or a parameter, since the roots are written straight to a
        /// bundle (<c>RenderingPopulationDTests</c>).
        /// </summary>
        public static IReadOnlyList<SqlPredicate> Placed(Random random, Declaration declaration)
        {
            var paths = new[] { Declaration.Kind, Declaration.A, Declaration.B, Declaration.N, Declaration.N, Declaration.V };
            JsonDocumentPath Path() => paths[random.Next(paths.Length)];
            string Ordering() => random.Next(3) == 0 ? (random.Next(2) == 0 ? PredicateAtom.Equal : PredicateAtom.NotEqual) : Orderings[random.Next(Orderings.Length)];
            SqlValue.Literal Text(JsonDocumentPath path) => Literal(random, declaration, path, new SqlValue.Text(path));
            SqlValue.Literal Number() => SqlValue.Of(Numbers[random.Next(Numbers.Length)]);

            SqlPredicate Against(SqlValue value, Func<SqlValue.Literal> literal) => random.Next(8) switch
            {
                0 => new SqlPredicate.IsNull(value),
                1 => new SqlPredicate.In(value, ValueSet.From(Enumerable.Range(0, 2).Select(_ => literal().Value))),
                _ => new SqlPredicate.Compare(Ordering(), value, literal()),
            };

            SqlPredicate Place()
            {
                var path = Path();
                SqlValue text = new SqlValue.Text(path);
                var (call, type) = random.Next(10) switch
                {
                    0 => (new SqlValue.Call("UPPER", [text]), "VARCHAR"),
                    1 => (new SqlValue.Call("LOWER", [text]), "VARCHAR"),
                    2 => (new SqlValue.Call(StringCalls.Reverse, [text]), "VARCHAR"),
                    3 => (new SqlValue.Call("TRIM BOTH", [SqlValue.Of(" "), text]), "VARCHAR"),
                    4 => (new SqlValue.Call("SUBSTRING", [text, SqlValue.Of((decimal)random.Next(1, 3)), SqlValue.Of((decimal)random.Next(1, 3))]), "VARCHAR"),
                    5 => (new SqlValue.Call("CHAR_LENGTH", [text]), "INTEGER"),
                    6 => (new SqlValue.Call("POSITION", [SqlValue.Of(random.Next(2) == 0 ? "3" : "x"), text]), "INTEGER"),
                    _ => (new SqlValue.Call(new[] { Apache.Calcite.Cosmos.Adapter.Sql.CosmosAxioms.Plus, Apache.Calcite.Cosmos.Adapter.Sql.CosmosAxioms.Minus, Apache.Calcite.Cosmos.Adapter.Sql.CosmosAxioms.Multiply, Apache.Calcite.Cosmos.Adapter.Sql.CosmosAxioms.Mod }[random.Next(4)], [new SqlValue.Typed(path, "INTEGER"), SqlValue.Of((decimal)random.Next(0, 3))]), "INTEGER"),
                };

                var place = Typed(call, type) ?? Typed(new SqlValue.Call("UPPER", [text]), "VARCHAR")!;
                return Against(place, type == "VARCHAR" ? () => Text(path) : Number);
            }

            SqlPredicate Pair()
            {
                var (p, q) = (Path(), Path());
                if (random.Next(3) > 0)
                    return new SqlPredicate.Compare(Ordering(), new SqlValue.Text(p), new SqlValue.Text(q));

                var type = new[] { "BIGINT", "INTEGER", "DOUBLE" }[random.Next(3)];
                return new SqlPredicate.Compare(Ordering(), new SqlValue.Typed(p, type), new SqlValue.Typed(q, type));
            }

            // A literal of each class beside a raw value: a VARCHAR column is raw beside a string alone, and raises over any
            // other kind there, which the agreement tolerates and only a cell's answer says.
            SqlPredicate Raw()
            {
                var path = Path();
                if (random.Next(4) == 0)
                    return Against(new SqlValue.Cast("VARCHAR", new SqlValue.Raw(path)), () => Text(path));

                Func<SqlValue.Literal> literal = random.Next(4) switch
                {
                    0 => () => SqlValue.Of(Texts[random.Next(Texts.Length)]),
                    1 => () => SqlValue.Of(random.Next(2) == 0),
                    2 => Number,
                    _ => () => Literal(random, declaration, path, new SqlValue.Raw(path)),
                };
                return Against(new SqlValue.Raw(path), literal);
            }

            var atoms = new[] { Place(), Place(), Pair(), Pair(), Raw(), Raw(), Raw() };
            var roots = atoms.Select(atom => random.Next(5) switch
            {
                0 => atom,
                1 => new SqlPredicate.Not(atom),
                2 => new SqlPredicate.Case(new SqlPredicate.IsDefined(new SqlValue.Raw(Path())), atom, new SqlPredicate.Constant(false)),
                3 => new SqlPredicate.Case(atom, new SqlPredicate.Constant(true), atoms[random.Next(atoms.Length)]),
                _ => SqlPredicate.AllOf([atom, atoms[random.Next(atoms.Length)]]),
            }).ToList();

            // Each raw atom again through one column, as a loading reading places names a field's (rawtyped), bare and
            // negated: drawn after the rest, so what the stream drew before moves not. A VARCHAR or a CHAR column is raw
            // beside a string alone, the loader casting it beside anything else.
            var twins = atoms.Skip(4).Select(atom => (atom, column: PredicateAtom.RawColumns[random.Next(PredicateAtom.RawColumns.Count)]))
                .Select(t => InColumn(t.atom, t.column is "VARCHAR" or "CHAR" && BesideNoString(t.atom) ? "ANY" : t.column));
            return [.. roots.Concat(twins.SelectMany(t => new[] { t, new SqlPredicate.Not(t) })).Distinct()];
        }

        static bool BesideNoString(SqlPredicate atom) => atom switch
        {
            SqlPredicate.Compare { Right: SqlValue.Literal l } => JsonValues.IsString(l.Value) == false,
            SqlPredicate.In i => i.Points.Any(p => JsonValues.IsString(p) == false),
            _ => false,
        };

        /// <summary>A raw atom with its raw value read through one column.</summary>
        static SqlPredicate InColumn(SqlPredicate atom, string column)
        {
            SqlValue In(SqlValue value) => value switch
            {
                SqlValue.Raw r => r with { Column = column },
                SqlValue.Cast { Value: SqlValue.Raw r } c => c with { Value = r with { Column = column } },
                _ => value,
            };

            return atom switch
            {
                SqlPredicate.Compare c => c with { Left = In(c.Left) },
                SqlPredicate.In i => i with { Value = In(i.Value) },
                SqlPredicate.IsNull n => n with { Value = In(n.Value) },
                _ => atom,
            };
        }

        /// <summary>
        /// A call typed as the loader types one under <c>places</c>: a function the rows name at the type, spelled, its
        /// operands a path's reading, a literal or a place; <c>null</c> where the loader would leave it untyped.
        /// </summary>
        static SqlValue.Call? Typed(SqlValue.Call call, string type)
        {
            static string? Spelling(SqlValue operand) => operand switch
            {
                SqlValue.Call c => c.Spelled,
                SqlValue.Literal l => l.Value,
                _ when operand.PathSpelled is JsonDocumentPath path => SqlValue.Spell(path),
                _ => null,
            };

            return Apache.Calcite.Cosmos.Adapter.Sql.CosmosFunctionSpellings.Spell(call, Spelling) is string spelled ? call with { Type = type, Spelled = spelled } : null;
        }

        static string Op(Random random) => random.Next(10) switch
        {
            < 4 => PredicateAtom.Equal,
            < 6 => PredicateAtom.NotEqual,
            _ => Orderings[random.Next(Orderings.Length)],
        };

        /// <summary>
        /// A reading of a path: the text accessor most often, then the raw value, a <c>RETURNING</c>, a numeric cast and
        /// the cast to text over a raw value.
        /// </summary>
        public static SqlValue Reading(Random random, JsonDocumentPath path) => random.Next(20) switch
        {
            < 9 => new SqlValue.Text(path),
            < 11 => new SqlValue.Raw(path),
            < 14 => new SqlValue.Typed(path, new[] { "INTEGER", "BIGINT", "DOUBLE", "DECIMAL", "BOOLEAN" }[random.Next(5)]),
            < 18 => new SqlValue.Cast(new[] { "INTEGER", "BIGINT", "DOUBLE" }[random.Next(3)], random.Next(3) == 0 ? new SqlValue.Raw(path) : new SqlValue.Text(path)),
            _ => new SqlValue.Cast("VARCHAR", new SqlValue.Raw(path)),
        };

        /// <summary>
        /// A literal of the kind the reading is compared with, half the time one the declaration names for the path — or,
        /// for a rendering, the text one renders as.
        /// </summary>
        public static SqlValue.Literal Literal(Random random, Declaration declaration, JsonDocumentPath path, SqlValue reading)
        {
            var named = declaration.Mentioned.TryGetValue(path, out var list) && list.Count > 0 && random.Next(3) > 0
                ? list[random.Next(list.Count)]
                : (JsonScalar?)null;

            switch (reading)
            {
                case SqlValue.Text or SqlValue.Cast { Target: "VARCHAR" }:
                    if (named is JsonScalar n && n.IsNull == false && IrEval.Rendering(Scalar(n)) is string rendered)
                        return SqlValue.Of(rendered);
                    return SqlValue.Of(path.Equals(Declaration.Kind) && random.Next(2) == 0 ? Declaration.Kinds[random.Next(Declaration.Kinds.Length)] : Texts[random.Next(Texts.Length)]);

                case SqlValue.Typed { Type: "BOOLEAN" }:
                    return SqlValue.Of(random.Next(2) == 0);

                case SqlValue.Raw:
                    if (named is JsonScalar any && any.IsNull == false)
                        return SqlValue.Of(any);
                    return random.Next(3) switch
                    {
                        0 => SqlValue.Of(Texts[random.Next(Texts.Length)]),
                        1 => SqlValue.Of(random.Next(2) == 0),
                        _ => SqlValue.Of(Numbers[random.Next(Numbers.Length)]),
                    };

                default:
                    if (named is JsonScalar number && number.ToClrValue() is decimal)
                        return SqlValue.Of(number);
                    return SqlValue.Of(Numbers[random.Next(Numbers.Length)]);
            }
        }

        static SqlValue Parameter(Random random, SqlValue reading) => new SqlValue.Parameter(random.Next(2), reading switch
        {
            SqlValue.Text or SqlValue.Cast { Target: "VARCHAR" } => "VARCHAR",
            SqlValue.Raw => "ANY",
            SqlValue.Typed { Type: "BOOLEAN" } => "BOOLEAN",
            SqlValue.Typed { Type: "DOUBLE" } or SqlValue.Cast { Target: "DOUBLE" } => "DOUBLE",
            _ => "INTEGER",
        });

        static J Scalar(JsonScalar value) => value.ToClrValue() switch
        {
            null => new J.Null(),
            bool b => new J.Bool(b),
            string s => new J.Str(s),
            decimal m => new J.Num(m),
            double d => new J.Huge(d),
            _ => throw new NotSupportedException(),
        };

    }

}
