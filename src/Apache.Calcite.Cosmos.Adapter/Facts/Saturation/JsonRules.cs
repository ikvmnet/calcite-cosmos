using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Rendering;

using Eggnog;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Facts.Saturation
{

    /// <summary>
    /// The rules of JSON, defined once per graph and true of every document: what a root context holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Facts are about a path, and nearly all of them are conditional on the path being there.</b> A type, a domain, a
    /// disequality or a bound says what the value is <em>if</em> there is one; JSON Schema's own keywords mean exactly
    /// that, and an absent path satisfies every one of them. Only <see cref="Present"/>, <see cref="Absent"/> and
    /// <see cref="Contains"/> say whether something is there. Keeping the two apart is what lets two claims that cannot
    /// both describe one value — a string and an object — prove something: not a contradiction, but that the path is
    /// absent. It becomes a contradiction only beside presence.
    /// </para>
    /// <para>
    /// <b>A pattern path says something of every element.</b> <c>Each(p)</c> stands for every element of the array at
    /// <c>p</c>, and <c>Prop(Each(p), n)</c> for property <c>n</c> of every element. A pattern carries conditional facts and
    /// absence, never presence, and every concrete path it covers inherits them through <see cref="Instance"/>.
    /// </para>
    /// <para>
    /// <b>No rule makes a path.</b> Rules match paths that already exist, so saturation is over the paths a schema and
    /// a query mention, and it terminates: every lattice here only narrows.
    /// </para>
    /// </remarks>
    internal sealed class JsonRules
    {

        public JsonRules(EGraph graph)
        {
            Graph = graph;
            Paths = new PathVocabulary(graph);
            graph.Values.Register<Bound>("bound");
            graph.Values.Register<JsonClassMap>("class map");
            graph.Values.RegisterSet<JsonClassMap>();

            Present = graph.DefineRelation<JPath>("present");
            Absent = graph.DefineRelation<JPath>("absent");
            Types = graph.DefineFunction<JPath, ValueSet<string>>("types", ValueLattice.Intersect<string>());
            Dom = graph.DefineFunction<JPath, ValueSet<string>>("dom", ValueLattice.Intersect<string>());
            Ne = graph.DefineRelation<JPath, string>("ne");
            Lo = graph.DefineFunction<JPath, Bound>("lo", new ValueLattice<Bound>("stricter lower", Bound.StricterLower, Bound.WeakerLower));
            Hi = graph.DefineFunction<JPath, Bound>("hi", new ValueLattice<Bound>("stricter upper", Bound.StricterUpper, Bound.WeakerUpper));
            MinLength = graph.DefineFunction<JPath, long>("minLength", ValueLattice.Max<long>());
            MaxLength = graph.DefineFunction<JPath, long>("maxLength", ValueLattice.Min<long>());
            MinItems = graph.DefineFunction<JPath, long>("minItems", ValueLattice.Max<long>());
            MaxItems = graph.DefineFunction<JPath, long>("maxItems", ValueLattice.Min<long>());
            Closed = graph.DefineFunction<JPath, ValueSet<string>>("closed", ValueLattice.Intersect<string>());
            Required = graph.DefineRelation<JPath, string>("required");
            Contains = graph.DefineRelation<JPath, string>("contains");
            Instance = graph.DefineRelation<JPath, JPath>("instance");
            graph.Values.Register<decimal>("decimal");
            MultipleOf = graph.DefineFunction<JPath, decimal>("multipleOf", new ValueLattice<decimal>("least common multiple", Multiples.Lcm, Multiples.Gcd));
            Unique = graph.DefineRelation<JPath>("unique");
            MinProperties = graph.DefineFunction<JPath, long>("minProperties", ValueLattice.Max<long>());
            MaxProperties = graph.DefineFunction<JPath, long>("maxProperties", ValueLattice.Min<long>());
            PresentNames = graph.DefineFunction<JPath, ValueSet<string>>("presentNames", ValueLattice.Union<string>());
            RequiredNames = graph.DefineFunction<JPath, ValueSet<string>>("requiredNames", ValueLattice.Union<string>());
            ContainsAtLeast = graph.DefineFunction<JPath, string, long>("containsAtLeast", ValueLattice.Max<long>());
            ContainsAtMost = graph.DefineFunction<JPath, string, long>("containsAtMost", ValueLattice.Min<long>());
            NameMinLength = graph.DefineFunction<JPath, long>("nameMinLength", ValueLattice.Max<long>());
            NameMaxLength = graph.DefineFunction<JPath, long>("nameMaxLength", ValueLattice.Min<long>());
            Form = graph.DefineRelation<JPath, string>("form");
            Chars = graph.DefineFunction<JPath, ValueSet<string>>("chars", ValueLattice.Intersect<string>());
            FormChars = graph.DefineFunction<string, ValueSet<string>>("formChars", ValueLattice.Intersect<string>());
            Written = graph.DefineFunction<JPath, ValueSet<string>>("written", ValueLattice.Intersect<string>());
            StoredAs = graph.DefineFunction<ValueSet<JsonClassMap>>("storedAs", ValueLattice.Union<JsonClassMap>());
            CallDraws = graph.DefineFunction<string, ValueSet<long>>("callDraws", ValueLattice.Union<long>());
            CallMaps = graph.DefineFunction<string, ValueSet<JsonClassMap>>("callMaps", ValueLattice.Union<JsonClassMap>());
            CastsToText = graph.DefineFunction<string, ValueSet<string>>("castsToText", ValueLattice.Union<string>());
            // Read beside the terms by the vocabulary's type-test rule, which may read only terms and analyses (G7).
            TestKinds = graph.DefineFunction<string, ValueSet<string>>("testkinds", ValueLattice.Union<string>(), options: new TableOptions { Role = TableRole.Analysis });
            // Read beside the terms by the vocabulary's test rules, likewise (G8).
            TestReads = graph.DefineRelation<string, string>("testreads", new TableOptions { Role = TableRole.Analysis });
            Extension = graph.DefineRelation<JPath, string>("extension");
            Constant = graph.DefineRelation<JPath, string>("constant");

            Json = graph.DefineRuleset("json");
            JsonSchema = graph.DefineRuleset("json schema");

            // What Calcite makes of each reading, S's vocabulary too, settled once at the root (G7), over the values S registers;
            // the vocabulary registers the raw columns' own.
            graph.Values.RegisterEnum<CosmosValueClass>();
            graph.Values.RegisterEnum<CosmosServiceTest>();
            graph.Values.RegisterEnum<Truths>();
            graph.Values.Register<ReadingTable>("reading table");
            graph.Values.Register<LikeUnit>("like unit");
            Readings = new ReadingVocabulary(graph, TestKinds, TestReads);
            ReadingRules = graph.DefineRuleset("readings");
            Readings.Define(ReadingRules);

            DefineValues();
            DefineNumbers();
            DefineStrings();
            DefineObjects();
            DefineArrays();
            DefinePatterns();
            DefineMore();
            DefineContainsAndNames();
            DefineEquality();
            DefineGuarded();
        }

        public EGraph Graph { get; }

        /// <summary>Gets the rules of JSON: global to the graph, so they hold in every context.</summary>
        public Ruleset Json { get; }

        /// <summary>Gets the rules of JSON Schema: local to the JSON Schema context, so they hold in it and beneath it.</summary>
        public Ruleset JsonSchema { get; }

        /// <summary>
        /// What Calcite makes of each reading, as rules over its rows (G7): S's vocabulary, whose table the atom rules read, so
        /// the facts graph reads an atom's readings as S's cells do.
        /// </summary>
        public ReadingVocabulary Readings { get; }

        /// <summary>Gets the readings vocabulary's rules, which the root runs once over its rows.</summary>
        public Ruleset ReadingRules { get; }

        /// <summary>Gets the terms of a path, which the rendering graph defines too; forwarded below.</summary>
        public PathVocabulary Paths { get; }

        public Constructor<JPath> Root => Paths.Root;
        public Constructor<JPath, string, JPath> Prop => Paths.Prop;
        public Constructor<JPath, long, JPath> Index => Paths.Index;
        public Constructor<JPath, JPath> Each => Paths.Each;
        public Constructor<JPath, string, string, long, JPath> Yield => Paths.Yield;

        /// <summary>The path is there.</summary>
        public Relation<JPath> Present { get; }

        /// <summary>The path is not there.</summary>
        public Relation<JPath> Absent { get; }

        /// <summary>If the path is there, its type is one of these.</summary>
        public Function<JPath, ValueSet<string>> Types { get; }

        /// <summary>If the path is there, its value is one of these scalars.</summary>
        public Function<JPath, ValueSet<string>> Dom { get; }

        /// <summary>If the path is there, its value is not this.</summary>
        public Relation<JPath, string> Ne { get; }

        /// <summary>If the path holds a number, it is at least (or above) this.</summary>
        public Function<JPath, Bound> Lo { get; }

        /// <summary>If the path holds a number, it is at most (or below) this.</summary>
        public Function<JPath, Bound> Hi { get; }

        /// <summary>If the path holds a string, it is at least this long.</summary>
        public Function<JPath, long> MinLength { get; }

        /// <summary>If the path holds a string, it is at most this long.</summary>
        public Function<JPath, long> MaxLength { get; }

        /// <summary>If the path holds an array, it has at least this many elements.</summary>
        public Function<JPath, long> MinItems { get; }

        /// <summary>If the path holds an array, it has at most this many elements.</summary>
        public Function<JPath, long> MaxItems { get; }

        /// <summary>If the path holds an object, its properties are among these.</summary>
        public Function<JPath, ValueSet<string>> Closed { get; }

        /// <summary>If the path holds an object, it has this property.</summary>
        public Relation<JPath, string> Required { get; }

        /// <summary>The path holds an array with an element equal to this scalar.</summary>
        public Relation<JPath, string> Contains { get; }

        /// <summary>The first path is one of those the second, a pattern, stands for.</summary>
        public Relation<JPath, JPath> Instance { get; }

        /// <summary>If the path holds a number, it is a multiple of this.</summary>
        public Function<JPath, decimal> MultipleOf { get; }

        /// <summary>If the path holds an array, no two of its elements are equal.</summary>
        public Relation<JPath> Unique { get; }

        /// <summary>If the path holds an object, it has at least this many properties.</summary>
        public Function<JPath, long> MinProperties { get; }

        /// <summary>If the path holds an object, it has at most this many properties.</summary>
        public Function<JPath, long> MaxProperties { get; }

        /// <summary>Properties the path is known to have, all of them present.</summary>
        public Function<JPath, ValueSet<string>> PresentNames { get; }

        /// <summary>Properties the path has if it holds an object.</summary>
        public Function<JPath, ValueSet<string>> RequiredNames { get; }

        /// <summary>If the path holds an array, at least this many of its elements equal the scalar (<c>contains</c>, <c>minContains</c>).</summary>
        public Function<JPath, string, long> ContainsAtLeast { get; }

        /// <summary>If the path holds an array, at most this many of its elements equal the scalar (<c>maxContains</c>).</summary>
        public Function<JPath, string, long> ContainsAtMost { get; }

        /// <summary>If the path holds an object, every property name is at least this long (<c>propertyNames</c>).</summary>
        public Function<JPath, long> NameMinLength { get; }

        /// <summary>If the path holds an object, every property name is at most this long (<c>propertyNames</c>).</summary>
        public Function<JPath, long> NameMaxLength { get; }

        /// <summary>
        /// If the path holds a string, it is spelled in the named stored form: a canonical UUID, a fixed ISO-8601 shape.
        /// What a form is, the theory does not know; that it is a way of writing strings is all it reads.
        /// </summary>
        public Relation<JPath, string> Form { get; }

        /// <summary>
        /// If the path holds a string, the classes its characters may be in (<see cref="JsonValues.CharacterClasses"/>): the
        /// surrogates, the units from U+E000, the rest outside ASCII, what the service trims beside a space, and U+0000. A
        /// fact about the value like a type, and combined as one: a conjunction meets the sets, a case join unites them.
        /// </summary>
        public Function<JPath, ValueSet<string>> Chars { get; }

        /// <summary>
        /// The classes a stored form's strings may hold characters of, by the form's token: a statement about how a form is
        /// written, and about no document, stated beside the forms a declaration names.
        /// </summary>
        public Function<string, ValueSet<string>> FormChars { get; }

        /// <summary>
        /// If the path holds a string, the classes its characters were written in: what a declared <c>pattern</c> says,
        /// which is of the document a validator checked, and from which <see cref="Chars"/>, what is stored, is derived.
        /// </summary>
        public Function<JPath, ValueSet<string>> Written { get; }

        /// <summary>
        /// What the service stores of a string written in a class, by its measured rows (<c>CosmosAxiomRows.ReadStored</c>),
        /// every target's alike: the root's, assumed once, which the union holds.
        /// </summary>
        public Function<ValueSet<JsonClassMap>> StoredAs { get; }

        /// <summary>
        /// Which operands each function Calcite computes draws its value's characters from, by the loader's ordinals, and
        /// <c>FunctionKey.Every</c> where it draws from each alike (<see cref="StringCalls"/>): the root's, assumed once a
        /// function, which the union holds. A function with no row is one the theory reads no call of.
        /// </summary>
        public Function<string, ValueSet<long>> CallDraws { get; }

        /// <summary>
        /// What each function Calcite computes makes of an operand's classes beyond keeping them (<see cref="StringCalls"/>):
        /// the root's, assumed once a function, which the union holds.
        /// </summary>
        public Function<string, ValueSet<JsonClassMap>> CallMaps { get; }

        /// <summary>
        /// The kinds of value a cast to each SQL type writes as text holding the value's own characters
        /// (<see cref="StringCalls"/>): a string itself, and a number's or a boolean's digits, signs and letters, which hold
        /// no class. The root's, assumed once a type, which the union holds; a type with no row casts nothing to text here.
        /// </summary>
        public Function<string, ValueSet<string>> CastsToText { get; }

        /// <summary>
        /// The JSON kinds each type test is TRUE of in process, by its name (<c>Calcite.TypeTestsAreTheirBodies</c>, G7): the
        /// root's, assumed once a test, which the union holds, and which <see cref="PredicateVocabulary"/>'s type-test rule
        /// reads. A test with no row is no atom.
        /// </summary>
        public Function<string, ValueSet<string>> TestKinds { get; }

        /// <summary>
        /// The readings a one-place test's in-process body takes apart, with the reading it reads instead
        /// (<c>Calcite.TypeTestsAreTheirBodies</c>, G8): the root's, which <see cref="PredicateVocabulary"/>'s test rules read.
        /// A reading no row names, a cast's, is no test's atom.
        /// </summary>
        public Relation<string, string> TestReads { get; }

        /// <summary>
        /// If the path holds a value, it is what a host's own claim, named by a key, says it is. The theory reads nothing
        /// of it and derives nothing from it: what the value is in JSON's terms — an object, say — is stated beside it by
        /// the reader that read it, from the keywords that say so, and whether it is there is a presence like any other.
        /// No pattern inherits it, there being no claim of the kind a pattern carries.
        /// </summary>
        public Relation<JPath, string> Extension { get; }

        /// <summary>
        /// The path is there, and holds this value in every document: a presence and a domain of one together.
        /// </summary>
        public Relation<JPath, string> Constant { get; }

        readonly List<(string Name, Action<RuleBuilder> Define)> _schemaRules = new();

        /// <summary>Defines a rule of JSON: global to the graph, so it holds in every context.</summary>
        void Rule(string name, Action<RuleBuilder> define) => Json.DefineRule(name, define);

        /// <summary>
        /// Notes a rule of JSON Schema, to be defined in the context that holds them (<see cref="DefineSchemaRules"/>):
        /// it reads a fact that only a schema keyword states, or it is the machinery of a schema's conditional rules.
        /// </summary>
        void SchemaRule(string name, Action<RuleBuilder> define) => _schemaRules.Add((name, define));

        /// <summary>
        /// Defines the rules of JSON Schema as local rules of <paramref name="scope"/>, a child of the root, so that they
        /// hold in it and in every context beneath it and nowhere else. Called once, before the scope is frozen.
        /// </summary>
        /// <param name="scope">The JSON Schema context.</param>
        public void DefineSchemaRules(Scope scope)
        {
            foreach (var (name, define) in _schemaRules)
                scope.DefineRule(JsonSchema, name, define);
        }

        void DefineValues()
        {
            Rule("a value is of its own type", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(Dom.Of(p)));
                r.Then(Types.Of(p).Is(Compute.Of(d, TypesOf)));
            });
            Rule("a boolean is true or false", r =>
            {
                var (p, t) = r.Vars<JPath, ValueSet<string>>("p", "t");
                r.When(t.Is(Types.Of(p)));
                r.Where(t, x => x.IsSubsetOf(ValueSet.Of(BooleanType)));
                r.Then(Dom.Of(p).Is(ValueSet.Of(Of(true), Of(false))));
            });
            Rule("null is one value", r =>
            {
                var (p, t) = r.Vars<JPath, ValueSet<string>>("p", "t");
                r.When(t.Is(Types.Of(p)));
                r.Where(t, x => x.IsSubsetOf(ValueSet.Of(NullType)));
                r.Then(Dom.Of(p).Is(ValueSet.Of(NullValue)));
            });
            Rule("a disequality narrows a domain", r =>
            {
                var (p, v, d) = r.Vars<JPath, string, ValueSet<string>>("p", "v", "d");
                r.When(Ne.Of(p, v), d.Is(Dom.Of(p)));
                r.Where(Primitives.Contains<string>().Of(d, v));
                r.Then(Dom.Of(p).Is(Primitives.Remove<string>().Of(d, v)));
            });
            Rule("a value that is not null is of another type", r =>
            {
                var p = r.Var<JPath>("p");
                r.When(Ne.Of(p, NullValue));
                r.Then(Types.Of(p).Is(AllTypesBut(NullType)));
            });
            Rule("an absent path has no possible type", r =>
            {
                var p = r.Var<JPath>("p");
                r.When(Absent.Of(p));
                r.Then(Types.Of(p).Is(ValueSet.Of<string>()));
            });
            Rule("a path of no possible type is absent", r =>
            {
                var (p, t) = r.Vars<JPath, ValueSet<string>>("p", "t");
                r.When(t.Is(Types.Of(p)));
                r.Where(Primitives.IsEmpty<string>().Of(t));
                r.Then(Absent.Of(p));
            });
            // One value in every document: what a key that orders nothing and a partition key pinned both are. Not a
            // domain of one alone, which says what the path holds if it is there. The value is part of the fact, so that
            // what every case of a split proves is lifted only where every case holds the same one: two cases each
            // holding one value hold two between them.
            Rule("a present path of one value holds it in every document", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(Present.Of(p), d.Is(Dom.Of(p)));
                r.Where(d, x => x.Count == 1);
                r.Then(Constant.Of(p, Compute.Of(d, x => x[0])));
            });
            Rule("a path is not both absent and present", r =>
            {
                var p = r.Var<JPath>("p");
                r.When(Absent.Of(p), Present.Of(p));
                r.Then(Graph.Contradiction.Of());
            });
        }

        void DefineNumbers()
        {
            Rule("a lower bound narrows a domain", r =>
            {
                var (p, d, l) = r.Vars<JPath, ValueSet<string>, Bound>("p", "d", "l");
                r.When(d.Is(Dom.Of(p)), l.Is(Lo.Of(p)));
                r.Then(Dom.Of(p).Is(Compute.Of(d, l, AtLeast)));
            });
            Rule("an upper bound narrows a domain", r =>
            {
                var (p, d, h) = r.Vars<JPath, ValueSet<string>, Bound>("p", "d", "h");
                r.When(d.Is(Dom.Of(p)), h.Is(Hi.Of(p)));
                r.Then(Dom.Of(p).Is(Compute.Of(d, h, AtMost)));
            });
            // The reverse of the two above: what a path holds is one of its domain's values, so its numbers lie between
            // the least and the most of the domain's. Stated of every domain, as its characters are, and a domain only
            // narrows, so the bounds a context ends with are its last domain's. A domain holding no number says it holds
            // none, which its types say and every bound then holds of.
            Rule("a domain's numbers bound the path", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(Dom.Of(p)));
                r.Where(d, x => NumbersOf(x) is not null);
                r.Then(
                    Lo.Of(p).Is(Compute.Of(d, x => Bound.AtLeast(NumbersOf(x)!.Value.Least))),
                    Hi.Of(p).Is(Compute.Of(d, x => Bound.AtMost(NumbersOf(x)!.Value.Most))));
            });
            Rule("no number lies between crossed bounds", r =>
            {
                var (p, l, h) = r.Vars<JPath, Bound, Bound>("p", "l", "h");
                r.When(l.Is(Lo.Of(p)), h.Is(Hi.Of(p)));
                r.Where(l, h, Bound.NoNumberBetween);
                r.Then(Types.Of(p).Is(AllTypesBut(IntegerType, FractionType)));
            });
            Rule("no integer lies between bounds closer than one", r =>
            {
                var (p, l, h) = r.Vars<JPath, Bound, Bound>("p", "l", "h");
                r.When(l.Is(Lo.Of(p)), h.Is(Hi.Of(p)));
                r.Where(l, h, Bound.NoIntegerBetween);
                r.Then(Types.Of(p).Is(AllTypesBut(IntegerType)));
            });
        }

        void DefineStrings()
        {
            Rule("a minimum length narrows a domain", r =>
            {
                var (p, d, n) = r.Vars<JPath, ValueSet<string>, long>("p", "d", "n");
                r.When(d.Is(Dom.Of(p)), n.Is(MinLength.Of(p)));
                r.Then(Dom.Of(p).Is(Compute.Of(d, n, LengthAtLeast)));
            });
            Rule("a maximum length narrows a domain", r =>
            {
                var (p, d, n) = r.Vars<JPath, ValueSet<string>, long>("p", "d", "n");
                r.When(d.Is(Dom.Of(p)), n.Is(MaxLength.Of(p)));
                r.Then(Dom.Of(p).Is(Compute.Of(d, n, LengthAtMost)));
            });
            // The converse of the two above: a domain's strings bound how long a string the path holds can be, in UTF-16
            // units as the bounds count them. Only where the domain holds a string, a bound being about one; a domain
            // narrowing to none leaves the bound a wider one stated, which is still true of every string there is.
            Rule("a domain's strings bound the lengths of the path's", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(Dom.Of(p)));
                r.Where(d, domain => LengthsOf(domain) is not null);
                r.Then(MinLength.Of(p).Is(Compute.Of(d, domain => LengthsOf(domain)!.Value.Least)), MaxLength.Of(p).Is(Compute.Of(d, domain => LengthsOf(domain)!.Value.Most)));
            });
            Rule("no string has crossed lengths", r =>
            {
                var (p, l, h) = r.Vars<JPath, long, long>("p", "l", "h");
                r.When(l.Is(MinLength.Of(p)), h.Is(MaxLength.Of(p)));
                r.Where(Primitives.Greater.Of(l, h));
                r.Then(Types.Of(p).Is(AllTypesBut(StringType)));
            });
            SchemaRule("a stored form is a string or null", r =>
            {
                var (p, n) = r.Vars<JPath, string>("p", "n");
                r.When(Form.Of(p, n));
                r.Then(Types.Of(p).Is(Types(StringType, NullType)));
            });

            // What characters a string holds is a fact about it like its length: a value's are its own, and a domain's
            // strings say together which bands the path's may draw from; a domain of no string, that the path holds no
            // character at all. Stated of every domain, so that what a context holds is what its last domain says
            // whatever domains it passed through: a domain only narrows, and so do the bands of what it holds.
            Rule("a value's characters are its own", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(Dom.Of(p)));
                r.Then(Chars.Of(p).Is(Compute.Of(d, domain => CharactersOf(domain))));
            });
            // What a validator checked is the string as written, and the service does not store every string as it was
            // written: its rows say what a class written may be stored as (StoredAs; a lone surrogate written as a JSON
            // escape is stored as U+FFFD, Service.LoneSurrogateIsStoredAsReplacement). What is stored holds what was
            // written and what every row maps it to, at once, so the intersection never meets two rows apart.
            Rule("a string is stored as it was written, and as its rows store a class", r =>
            {
                var (p, w) = r.Vars<JPath, ValueSet<string>>("p", "w");
                var m = r.Var<ValueSet<JsonClassMap>>("m");
                r.When(w.Is(Written.Of(p)), m.Is(StoredAs.Of()));
                r.Then(Chars.Of(p).Is(Compute.Of(w, m, Mapped)));
            });
            SchemaRule("a stored form holds the characters it is written in", r =>
            {
                var (p, n, c) = r.Vars<JPath, string, ValueSet<string>>("p", "n", "c");
                r.When(Form.Of(p, n), c.Is(FormChars.Of(n)));
                r.Then(Chars.Of(p).Is(c));
            });
        }

        void DefineObjects()
        {
            Rule("a present property has a present object for a parent", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                r.When(Present.Of(c), c.Is(Prop.Of(p, n)));
                r.Then(Present.Of(p), Types.Of(p).Is(Types(ObjectType)));
            });
            Rule("an absent path has no properties", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                r.When(c.Is(Prop.Of(p, n)), Absent.Of(p));
                r.Then(Absent.Of(c));
            });
            Rule("only an object has properties", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                var t = r.Var<ValueSet<string>>("t");
                r.When(c.Is(Prop.Of(p, n)), t.Is(Types.Of(p)));
                r.Where(t, x => x.Contains(ObjectType) == false);
                r.Then(Absent.Of(c));
            });
            SchemaRule("a closed object has no other properties", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                var s = r.Var<ValueSet<string>>("s");
                r.When(c.Is(Prop.Of(p, n)), s.Is(Closed.Of(p)));
                r.Where(s, n, (allowed, name) => allowed.Contains(name) == false);
                r.Then(Absent.Of(c));
            });
            SchemaRule("a present object has its required properties", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                var t = r.Var<ValueSet<string>>("t");
                r.When(c.Is(Prop.Of(p, n)), Required.Of(p, n), Present.Of(p), t.Is(Types.Of(p)));
                r.Where(t, x => x.IsSubsetOf(Types(ObjectType)));
                r.Then(Present.Of(c));
            });
        }

        void DefineArrays()
        {
            Rule("a present element has a present array long enough to hold it", r =>
            {
                var (c, p, i) = r.Vars<JPath, JPath, long>("c", "p", "i");
                r.When(Present.Of(c), c.Is(Index.Of(p, i)));
                r.Then(Present.Of(p), Types.Of(p).Is(Types(ArrayType)), MinItems.Of(p).Is(Primitives.Add.Of(i, 1L)));
            });
            Rule("an absent path has no elements", r =>
            {
                var (c, p, i) = r.Vars<JPath, JPath, long>("c", "p", "i");
                r.When(c.Is(Index.Of(p, i)), Absent.Of(p));
                r.Then(Absent.Of(c));
            });
            Rule("only an array has elements", r =>
            {
                var (c, p, i) = r.Vars<JPath, JPath, long>("c", "p", "i");
                var t = r.Var<ValueSet<string>>("t");
                r.When(c.Is(Index.Of(p, i)), t.Is(Types.Of(p)));
                r.Where(t, x => x.Contains(ArrayType) == false);
                r.Then(Absent.Of(c));
            });
            Rule("an element beyond the most an array holds is absent", r =>
            {
                var (c, p, i) = r.Vars<JPath, JPath, long>("c", "p", "i");
                var h = r.Var<long>("h");
                r.When(c.Is(Index.Of(p, i)), h.Is(MaxItems.Of(p)));
                r.Where(Primitives.GreaterOrEqual.Of(i, h));
                r.Then(Absent.Of(c));
            });
            Rule("an element within the least a present array holds is present", r =>
            {
                var (c, p, i) = r.Vars<JPath, JPath, long>("c", "p", "i");
                var (l, t) = r.Vars<long, ValueSet<string>>("l", "t");
                r.When(c.Is(Index.Of(p, i)), Present.Of(p), t.Is(Types.Of(p)), l.Is(MinItems.Of(p)));
                r.Where(t, x => x.IsSubsetOf(Types(ArrayType)));
                r.Where(Primitives.Less.Of(i, l));
                r.Then(Present.Of(c));
            });
            Rule("no array has crossed lengths", r =>
            {
                var (p, l, h) = r.Vars<JPath, long, long>("p", "l", "h");
                r.When(l.Is(MinItems.Of(p)), h.Is(MaxItems.Of(p)));
                r.Where(Primitives.Greater.Of(l, h));
                r.Then(Types.Of(p).Is(AllTypesBut(ArrayType)));
            });
            Rule("an array holding a value is a present, non-empty array", r =>
            {
                var (p, v) = r.Vars<JPath, string>("p", "v");
                r.When(Contains.Of(p, v));
                r.Then(Present.Of(p), Types.Of(p).Is(Types(ArrayType)), MinItems.Of(p).Is(1L));
            });
            Rule("an array holds no value its elements cannot be", r =>
            {
                var (p, e, v) = r.Vars<JPath, JPath, string>("p", "e", "v");
                var d = r.Var<ValueSet<string>>("d");
                r.When(Contains.Of(p, v), e.Is(Each.Of(p)), d.Is(Dom.Of(e)));
                r.Where(d, v, (domain, value) => domain.Contains(value) == false);
                r.Then(Graph.Contradiction.Of());
            });
            Rule("an array holds no value of a type its elements cannot have", r =>
            {
                var (p, e, v) = r.Vars<JPath, JPath, string>("p", "e", "v");
                var t = r.Var<ValueSet<string>>("t");
                r.When(Contains.Of(p, v), e.Is(Each.Of(p)), t.Is(Types.Of(e)));
                r.Where(t, v, (types, value) => types.Contains(TypeOf(value)) == false);
                r.Then(Graph.Contradiction.Of());
            });
            Rule("an array holds nothing where no element can be there", r =>
            {
                var (p, e, v) = r.Vars<JPath, JPath, string>("p", "e", "v");
                r.When(Contains.Of(p, v), e.Is(Each.Of(p)), Absent.Of(e));
                r.Then(Graph.Contradiction.Of());
            });
        }

        void DefinePatterns()
        {
            Rule("an element is an instance of every element", r =>
            {
                var (c, e, p) = r.Vars<JPath, JPath, JPath>("c", "e", "p");
                var i = r.Var<long>("i");
                r.When(c.Is(Index.Of(p, i)), e.Is(Each.Of(p)));
                r.Then(Instance.Of(c, e));
            });
            // The element a traversal yields (Calcite.AVarcharArrayYieldsItsStringsAndNullsAsTheText): what is declared of every
            // element reaches it, and it holds only the kinds the row of its element type in its traversal's form says the
            // traversal yields (yieldkinds), a type or a form no row names narrowing nothing. Nothing makes it present, so
            // narrowed to no kind it is absent, and nothing is contradictory: Calcite's traversal raises first over an array
            // holding a kind the row does not name, in either plan of the correlate over an uncollect of the element alone, with
            // FILTER_CORRELATE or without: the form the row measures. A Yield is made only of a correlate's uncollect, never of
            // the one Calcite's decorrelation merges a traversal into, and Calcite's own plan of a statement holds that
            // correlate wherever the adapter's does, since the two share that decorrelation. A traversal written WITH ORDINALITY
            // yields the text of an element's rendering, which is no element of the array: no row names that form, so nothing
            // reads what reaches it, and a row for it must first keep the instance off it, or read it through a reading of the
            // rendering (TODO.md).
            Rule("an element a traversal yields is an instance of every element of its array", r =>
            {
                var (y, e, p) = r.Vars<JPath, JPath, JPath>("y", "e", "p");
                var (t, f, n) = r.Vars<string, string, long>("t", "f", "n");
                r.When(y.Is(Yield.Of(p, t, f, n)), e.Is(Each.Of(p)));
                r.Then(Instance.Of(y, e));
            });
            Rule("an element a traversal yields holds only what its traversal yields", r =>
            {
                var (y, p) = r.Vars<JPath, JPath>("y", "p");
                var (t, f, n) = r.Vars<string, string, long>("t", "f", "n");
                var k = r.Var<ValueSet<string>>("k");
                r.When(y.Is(Yield.Of(p, t, f, n)), k.Is(Readings.YieldKinds.Of(t, f)));
                r.Then(Types.Of(y).Is(k));
            });
            Rule("a property of an instance is an instance of the property", r =>
            {
                var (c, e, x, y) = r.Vars<JPath, JPath, JPath, JPath>("c", "e", "x", "y");
                var n = r.Var<string>("n");
                r.When(Instance.Of(c, e), x.Is(Prop.Of(c, n)), y.Is(Prop.Of(e, n)));
                r.Then(Instance.Of(x, y));
            });
            Rule("an element of an instance is an instance of the element", r =>
            {
                var (c, e, x, y) = r.Vars<JPath, JPath, JPath, JPath>("c", "e", "x", "y");
                var i = r.Var<long>("i");
                r.When(Instance.Of(c, e), x.Is(Index.Of(c, i)), y.Is(Index.Of(e, i)));
                r.Then(Instance.Of(x, y));
            });
            Rule("an element of an instance is an instance of every element of the pattern", r =>
            {
                var (c, e, x, y) = r.Vars<JPath, JPath, JPath, JPath>("c", "e", "x", "y");
                var i = r.Var<long>("i");
                r.When(Instance.Of(c, e), x.Is(Index.Of(c, i)), y.Is(Each.Of(e)));
                r.Then(Instance.Of(x, y));
            });
            Rule("every element of an instance is an instance of every element", r =>
            {
                var (c, e, x, y) = r.Vars<JPath, JPath, JPath, JPath>("c", "e", "x", "y");
                r.When(Instance.Of(c, e), x.Is(Each.Of(c)), y.Is(Each.Of(e)));
                r.Then(Instance.Of(x, y));
            });

            // What a pattern says of every path it stands for. Presence is not among them: a pattern says what each
            // element is if it is there, and that some are is said by the array's length.
            Inherit("types", Types);
            Inherit("dom", Dom);
            Inherit("lo", Lo);
            Inherit("hi", Hi);
            Inherit("minLength", MinLength);
            Inherit("maxLength", MaxLength);
            Inherit("chars", Chars);
            Inherit("minItems", MinItems);
            Inherit("maxItems", MaxItems);
            Inherit("closed", Closed, schema: true);
            Inherit("multipleOf", MultipleOf, schema: true);
            Inherit("minProperties", MinProperties, schema: true);
            Inherit("maxProperties", MaxProperties, schema: true);
            Inherit("nameMinLength", NameMinLength, schema: true);
            Inherit("nameMaxLength", NameMaxLength, schema: true);
            SchemaRule("an instance inherits a least count of a value", r =>
            {
                var (c, e, v) = r.Vars<JPath, JPath, string>("c", "e", "v");
                var n = r.Var<long>("n");
                r.When(Instance.Of(c, e), n.Is(ContainsAtLeast.Of(e, v)));
                r.Then(ContainsAtLeast.Of(c, v).Is(n));
            });
            SchemaRule("an instance inherits a most count of a value", r =>
            {
                var (c, e, v) = r.Vars<JPath, JPath, string>("c", "e", "v");
                var n = r.Var<long>("n");
                r.When(Instance.Of(c, e), n.Is(ContainsAtMost.Of(e, v)));
                r.Then(ContainsAtMost.Of(c, v).Is(n));
            });
            SchemaRule("an instance inherits uniqueness", r =>
            {
                var (c, e) = r.Vars<JPath, JPath>("c", "e");
                r.When(Instance.Of(c, e), Unique.Of(e));
                r.Then(Unique.Of(c));
            });
            SchemaRule("an instance inherits a stored form", r =>
            {
                var (c, e, n) = r.Vars<JPath, JPath, string>("c", "e", "n");
                r.When(Instance.Of(c, e), Form.Of(e, n));
                r.Then(Form.Of(c, n));
            });
            Rule("an instance inherits a disequality", r =>
            {
                var (c, e, v) = r.Vars<JPath, JPath, string>("c", "e", "v");
                r.When(Instance.Of(c, e), Ne.Of(e, v));
                r.Then(Ne.Of(c, v));
            });
            SchemaRule("an instance inherits a required property", r =>
            {
                var (c, e, n) = r.Vars<JPath, JPath, string>("c", "e", "n");
                r.When(Instance.Of(c, e), Required.Of(e, n));
                r.Then(Required.Of(c, n));
            });
            Rule("an instance inherits absence", r =>
            {
                var (c, e) = r.Vars<JPath, JPath>("c", "e");
                r.When(Instance.Of(c, e), Absent.Of(e));
                r.Then(Absent.Of(c));
            });
        }

        void DefineMore()
        {
            // Numbers: multipleOf, and a small integer range as the values it holds.
            SchemaRule("a multiple narrows a domain", r =>
            {
                var (p, d, m) = r.Vars<JPath, ValueSet<string>, decimal>("p", "d", "m");
                r.When(d.Is(Dom.Of(p)), m.Is(MultipleOf.Of(p)));
                r.Then(Dom.Of(p).Is(Compute.Of(d, m, Multiples.Only)));
            });
            SchemaRule("a multiple of a whole number is whole", r =>
            {
                var (p, m) = r.Vars<JPath, decimal>("p", "m");
                r.When(m.Is(MultipleOf.Of(p)));
                r.Where(m, x => x == decimal.Truncate(x));
                r.Then(Types.Of(p).Is(AllTypesBut(FractionType)));
            });
            SchemaRule("no multiple lies between bounds", r =>
            {
                var (p, m) = r.Vars<JPath, decimal>("p", "m");
                var (l, h) = r.Vars<Bound, Bound>("l", "h");
                r.When(m.Is(MultipleOf.Of(p)), l.Is(Lo.Of(p)), h.Is(Hi.Of(p)));
                r.Where(m, l, h, Multiples.NoneBetween);
                r.Then(Types.Of(p).Is(AllTypesBut(IntegerType, FractionType)));
            });
            Rule("an integer between near bounds is one of the integers between them", r =>
            {
                var (p, t) = r.Vars<JPath, ValueSet<string>>("p", "t");
                var (l, h) = r.Vars<Bound, Bound>("l", "h");
                r.When(t.Is(Types.Of(p)), l.Is(Lo.Of(p)), h.Is(Hi.Of(p)));
                r.Where(t, x => x.IsSubsetOf(ValueSet.Of(IntegerType)));
                r.Where(l, h, (lower, upper) => Multiples.IntegersBetween(lower, upper) is { Count: <= 64 });
                r.Then(Dom.Of(p).Is(Compute.Of(l, h, (lower, upper) => ValueSet.From(Multiples.IntegersBetween(lower, upper)!.Select(Of)))));
            });

            // Arrays: uniqueItems, and what an empty or impossible element says of its array.
            SchemaRule("a unique array is no longer than the values its elements can be", r =>
            {
                var (p, e) = r.Vars<JPath, JPath>("p", "e");
                var d = r.Var<ValueSet<string>>("d");
                r.When(Unique.Of(p), e.Is(Each.Of(p)), d.Is(Dom.Of(e)));
                r.Then(MaxItems.Of(p).Is(Primitives.Count<string>().Of(d)));
            });
            SchemaRule("two present elements of a unique array are not one value", r =>
            {
                var (p, a, b) = r.Vars<JPath, JPath, JPath>("p", "a", "b");
                var (i, j) = r.Vars<long, long>("i", "j");
                var (da, db) = r.Vars<ValueSet<string>, ValueSet<string>>("da", "db");
                r.When(Unique.Of(p), a.Is(Index.Of(p, i)), b.Is(Index.Of(p, j)), Present.Of(a), Present.Of(b), da.Is(Dom.Of(a)), db.Is(Dom.Of(b)));
                r.Where(Primitives.Less.Of(i, j));
                r.Where(da, db, (x, y) => x.Count == 1 && x.Equals(y));
                r.Then(Graph.Contradiction.Of());
            });
            Rule("an array whose elements cannot be there is empty", r =>
            {
                var (p, e) = r.Vars<JPath, JPath>("p", "e");
                r.When(e.Is(Each.Of(p)), Absent.Of(e));
                r.Then(MaxItems.Of(p).Is(0L));
            });
            Rule("an empty array has no element", r =>
            {
                var (p, e) = r.Vars<JPath, JPath>("p", "e");
                var h = r.Var<long>("h");
                r.When(e.Is(Each.Of(p)), h.Is(MaxItems.Of(p)));
                r.Where(h, x => x == 0);
                r.Then(Absent.Of(e));
            });
            Rule("an element an array must hold and cannot means no array", r =>
            {
                var (c, p, i) = r.Vars<JPath, JPath, long>("c", "p", "i");
                var l = r.Var<long>("l");
                r.When(c.Is(Index.Of(p, i)), Absent.Of(c), l.Is(MinItems.Of(p)));
                r.Where(Primitives.Less.Of(i, l));
                r.Then(Types.Of(p).Is(AllTypesBut(ArrayType)));
            });

            // Objects: what a required property that cannot be there says, and counting properties.
            SchemaRule("a required property that cannot be there means no object", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                r.When(c.Is(Prop.Of(p, n)), Required.Of(p, n), Absent.Of(c));
                r.Then(Types.Of(p).Is(AllTypesBut(ObjectType)));
            });
            SchemaRule("a closed object cannot require what it excludes", r =>
            {
                var (p, n) = r.Vars<JPath, string>("p", "n");
                var s = r.Var<ValueSet<string>>("s");
                r.When(Required.Of(p, n), s.Is(Closed.Of(p)));
                r.Where(s, n, (allowed, name) => allowed.Contains(name) == false);
                r.Then(Types.Of(p).Is(AllTypesBut(ObjectType)));
            });
            SchemaRule("a present property is counted", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                r.When(Present.Of(c), c.Is(Prop.Of(p, n)));
                r.Then(PresentNames.Of(p).Is(Primitives.Singleton<string>().Of(n)));
            });
            SchemaRule("a required property is counted", r =>
            {
                var (p, n) = r.Vars<JPath, string>("p", "n");
                r.When(Required.Of(p, n));
                r.Then(RequiredNames.Of(p).Is(Primitives.Singleton<string>().Of(n)));
            });
            SchemaRule("an object has no more properties than allowed", r =>
            {
                var (p, s) = r.Vars<JPath, ValueSet<string>>("p", "s");
                var m = r.Var<long>("m");
                r.When(s.Is(PresentNames.Of(p)), m.Is(MaxProperties.Of(p)));
                r.Where(s, m, (names, most) => names.Count > most);
                r.Then(Types.Of(p).Is(AllTypesBut(ObjectType)));
            });
            SchemaRule("an object requires no more properties than allowed", r =>
            {
                var (p, s) = r.Vars<JPath, ValueSet<string>>("p", "s");
                var m = r.Var<long>("m");
                r.When(s.Is(RequiredNames.Of(p)), m.Is(MaxProperties.Of(p)));
                r.Where(s, m, (names, most) => names.Count > most);
                r.Then(Types.Of(p).Is(AllTypesBut(ObjectType)));
            });
            SchemaRule("a closed object has no more properties than it names", r =>
            {
                var (p, s) = r.Vars<JPath, ValueSet<string>>("p", "s");
                var m = r.Var<long>("m");
                r.When(s.Is(Closed.Of(p)), m.Is(MinProperties.Of(p)));
                r.Where(s, m, (names, least) => names.Count < least);
                r.Then(Types.Of(p).Is(AllTypesBut(ObjectType)));
            });
            SchemaRule("no object has crossed property counts", r =>
            {
                var (p, l, h) = r.Vars<JPath, long, long>("p", "l", "h");
                r.When(l.Is(MinProperties.Of(p)), h.Is(MaxProperties.Of(p)));
                r.Where(Primitives.Greater.Of(l, h));
                r.Then(Types.Of(p).Is(AllTypesBut(ObjectType)));
            });
        }

        void DefineContainsAndNames()
        {
            // contains, minContains and maxContains, for a scalar the elements are compared with.
            SchemaRule("an array holding a value holds it at least once", r =>
            {
                var (p, v) = r.Vars<JPath, string>("p", "v");
                r.When(Contains.Of(p, v));
                r.Then(ContainsAtLeast.Of(p, v).Is(1L));
            });
            SchemaRule("an array holding a value n times is at least n long", r =>
            {
                var (p, v) = r.Vars<JPath, string>("p", "v");
                var n = r.Var<long>("n");
                r.When(n.Is(ContainsAtLeast.Of(p, v)));
                r.Then(MinItems.Of(p).Is(n));
            });
            SchemaRule("an array cannot hold a value its elements cannot be", r =>
            {
                var (p, e, v) = r.Vars<JPath, JPath, string>("p", "e", "v");
                var (n, d) = r.Vars<long, ValueSet<string>>("n", "d");
                r.When(n.Is(ContainsAtLeast.Of(p, v)), e.Is(Each.Of(p)), d.Is(Dom.Of(e)));
                r.Where(Primitives.GreaterOrEqual.Of(n, 1L));
                r.Where(d, v, (domain, value) => domain.Contains(value) == false);
                r.Then(Types.Of(p).Is(AllTypesBut(ArrayType)));
            });
            SchemaRule("an array cannot hold a value of a type its elements cannot have", r =>
            {
                var (p, e, v) = r.Vars<JPath, JPath, string>("p", "e", "v");
                var (n, t) = r.Vars<long, ValueSet<string>>("n", "t");
                r.When(n.Is(ContainsAtLeast.Of(p, v)), e.Is(Each.Of(p)), t.Is(Types.Of(e)));
                r.Where(Primitives.GreaterOrEqual.Of(n, 1L));
                r.Where(t, v, (types, value) => types.Contains(TypeOf(value)) == false);
                r.Then(Types.Of(p).Is(AllTypesBut(ArrayType)));
            });
            SchemaRule("an array cannot hold a value its elements are all not", r =>
            {
                var (p, e, v) = r.Vars<JPath, JPath, string>("p", "e", "v");
                var n = r.Var<long>("n");
                r.When(n.Is(ContainsAtLeast.Of(p, v)), e.Is(Each.Of(p)), Ne.Of(e, v));
                r.Where(Primitives.GreaterOrEqual.Of(n, 1L));
                r.Then(Types.Of(p).Is(AllTypesBut(ArrayType)));
            });
            SchemaRule("a unique array holds a value at most once", r =>
            {
                var (p, v) = r.Vars<JPath, string>("p", "v");
                var n = r.Var<long>("n");
                r.When(Unique.Of(p), n.Is(ContainsAtLeast.Of(p, v)));
                r.Then(ContainsAtMost.Of(p, v).Is(1L));
            });
            SchemaRule("no array holds a value more often than at most", r =>
            {
                var (p, v) = r.Vars<JPath, string>("p", "v");
                var (l, h) = r.Vars<long, long>("l", "h");
                r.When(l.Is(ContainsAtLeast.Of(p, v)), h.Is(ContainsAtMost.Of(p, v)));
                r.Where(Primitives.Greater.Of(l, h));
                r.Then(Types.Of(p).Is(AllTypesBut(ArrayType)));
            });
            SchemaRule("an array holding a value no times has no element equal to it", r =>
            {
                var (p, e, v) = r.Vars<JPath, JPath, string>("p", "e", "v");
                var h = r.Var<long>("h");
                r.When(h.Is(ContainsAtMost.Of(p, v)), e.Is(Each.Of(p)));
                r.Where(h, x => x == 0);
                r.Then(Ne.Of(e, v));
            });

            SchemaRule("an array holding a value no times has no element equal to it, element by element", r =>
            {
                var (p, c, v) = r.Vars<JPath, JPath, string>("p", "c", "v");
                var (i, h) = r.Vars<long, long>("i", "h");
                r.When(h.Is(ContainsAtMost.Of(p, v)), c.Is(Index.Of(p, i)));
                r.Where(h, x => x == 0);
                r.Then(Ne.Of(c, v));
            });

            // propertyNames, for the length of a name.
            SchemaRule("a property whose name is too short is absent", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                var l = r.Var<long>("l");
                r.When(c.Is(Prop.Of(p, n)), l.Is(NameMinLength.Of(p)));
                r.Where(n, l, (name, least) => name.Length < least);
                r.Then(Absent.Of(c));
            });
            SchemaRule("a property whose name is too long is absent", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                var h = r.Var<long>("h");
                r.When(c.Is(Prop.Of(p, n)), h.Is(NameMaxLength.Of(p)));
                r.Where(n, h, (name, most) => name.Length > most);
                r.Then(Absent.Of(c));
            });
        }

        void DefineEquality()
        {
            // Two paths holding one value are one class of path, so congruence makes their properties and elements one
            // too, and every fact about either is a fact about both. No value contains itself, so a path equal to one
            // of its own descendants holds nothing.
            Rule("a value is not one of its own properties", r =>
            {
                var (p, n) = r.Vars<JPath, string>("p", "n");
                r.When(p.Is(Prop.Of(p, n)));
                r.Then(Absent.Of(p));
            });
            Rule("a value is not one of its own elements", r =>
            {
                var (p, i) = r.Vars<JPath, long>("p", "i");
                r.When(p.Is(Index.Of(p, i)));
                r.Then(Absent.Of(p));
            });
        }

        /// <summary>A hidden discriminator: no place in any document, standing for which branch of a union applies.</summary>
        public Constructor<string, JPath> Ghost { get; private set; } = null!;

        /// <summary>A path a split may open one case per value of.</summary>
        public Relation<JPath> Discriminator { get; private set; } = null!;

        /// <summary>A path a query mentions.</summary>
        public Relation<JPath> Mentioned { get; private set; } = null!;

        /// <summary>
        /// A path whose facts bear on what a query mentions: the paths it mentions, the paths around them, and the
        /// paths a conditional rule's body reads where its head speaks of a relevant path. A query splits only on
        /// relevant discriminators.
        /// </summary>
        public Relation<JPath> Relevant { get; private set; } = null!;

        internal Relation<long, JPath> HeadPath { get; private set; } = null!;
        internal Relation<long, JPath> AtomPath { get; private set; } = null!;

        /// <summary>The split a schema's context opens on every discriminator, to lift what every branch implies.</summary>
        public SplitRule SchemaSplit { get; private set; } = null!;

        /// <summary>The split a query's context opens on discriminators it mentions.</summary>
        public SplitRule QuerySplit { get; private set; } = null!;

        /// <summary>The rules of JSON to saturation, without splitting.</summary>
        public Schedule Settle { get; private set; } = null!;

        public Schedule SchemaSaturation { get; private set; } = null!;

        public Schedule QuerySaturation { get; private set; } = null!;

        internal Relation<long, long> Step { get; private set; } = null!;
        internal Relation<long, long> Length { get; private set; } = null!;
        internal Relation<long> Done { get; private set; } = null!;
        internal Relation<JPath, string> Pinned { get; private set; } = null!;
        internal Relation<long, long, JPath> AtomPresent { get; private set; } = null!;
        internal Relation<long, long, JPath> AtomAbsent { get; private set; } = null!;
        internal Relation<long, long, JPath, string> AtomEqual { get; private set; } = null!;
        internal Relation<long, long, JPath, ValueSet<string>> AtomIn { get; private set; } = null!;
        internal Relation<long, long, JPath, ValueSet<string>> AtomType { get; private set; } = null!;
        internal Relation<long, long, JPath, string> AtomNe { get; private set; } = null!;
        internal Relation<long, JPath> HeadPresent { get; private set; } = null!;
        internal Relation<long, JPath> HeadAbsent { get; private set; } = null!;
        internal Relation<long, JPath, ValueSet<string>> HeadType { get; private set; } = null!;
        internal Relation<long, JPath, ValueSet<string>> HeadDom { get; private set; } = null!;
        internal Relation<long, JPath, string> HeadNe { get; private set; } = null!;
        internal Relation<long, JPath, Bound> HeadLo { get; private set; } = null!;
        internal Relation<long, JPath, Bound> HeadHi { get; private set; } = null!;
        internal Relation<long, JPath, long> HeadMinItems { get; private set; } = null!;
        internal Relation<long, JPath, long> HeadMaxItems { get; private set; } = null!;
        internal Relation<long, JPath, string> HeadRequired { get; private set; } = null!;
        internal Relation<long, JPath, ValueSet<string>> HeadClosed { get; private set; } = null!;
        internal Relation<long, JPath, string> HeadForm { get; private set; } = null!;
        internal Relation<long, JPath, ValueSet<string>> HeadChars { get; private set; } = null!;
        internal Relation<long, JPath, ValueSet<string>> HeadWritten { get; private set; } = null!;
        internal Relation<long, JPath, string> HeadExtension { get; private set; } = null!;

        /// <summary>
        /// A schema's conditional statements — a <c>oneOf</c> branch under its discriminator, an <c>if</c>/<c>then</c> —
        /// held as rows of the schema's context and read by these fixed rules, so that a query costs the rules it
        /// fires rather than the rules there are. Rule <c>r</c>'s body is a chain of atoms: <c>step(r, k)</c> says its
        /// first <c>k</c> hold, an atom keyed <c>(r, k)</c> extends it, and once it is complete the head rows of
        /// <c>r</c> become facts.
        /// </summary>
        void DefineGuarded()
        {
            var g = Graph;
            var local = new TableOptions { Lift = false };
            Ghost = g.DefineConstructor<string, JPath>("Ghost");
            Discriminator = g.DefineRelation<JPath>("discriminator");
            Mentioned = g.DefineRelation<JPath>("mentioned", local);
            Relevant = g.DefineRelation<JPath>("relevant", local);
            HeadPath = g.DefineRelation<long, JPath>("head_path", local);
            AtomPath = g.DefineRelation<long, JPath>("atom_path", local);
            Step = g.DefineRelation<long, long>("step", local);
            Length = g.DefineRelation<long, long>("length", local);
            Done = g.DefineRelation<long>("done", local);
            Pinned = g.DefineRelation<JPath, string>("pinned", local);
            AtomPresent = g.DefineRelation<long, long, JPath>("atom_present", local);
            AtomAbsent = g.DefineRelation<long, long, JPath>("atom_absent", local);
            AtomEqual = g.DefineRelation<long, long, JPath, string>("atom_equal", local);
            AtomIn = g.DefineRelation<long, long, JPath, ValueSet<string>>("atom_in", local);
            AtomType = g.DefineRelation<long, long, JPath, ValueSet<string>>("atom_type", local);
            AtomNe = g.DefineRelation<long, long, JPath, string>("atom_ne", local);
            HeadPresent = g.DefineRelation<long, JPath>("head_present", local);
            HeadAbsent = g.DefineRelation<long, JPath>("head_absent", local);
            HeadType = g.DefineRelation<long, JPath, ValueSet<string>>("head_types", local);
            HeadDom = g.DefineRelation<long, JPath, ValueSet<string>>("head_dom", local);
            HeadNe = g.DefineRelation<long, JPath, string>("head_ne", local);
            HeadLo = g.DefineRelation<long, JPath, Bound>("head_lo", local);
            HeadHi = g.DefineRelation<long, JPath, Bound>("head_hi", local);
            HeadMinItems = g.DefineRelation<long, JPath, long>("head_minItems", local);
            HeadMaxItems = g.DefineRelation<long, JPath, long>("head_maxItems", local);
            HeadRequired = g.DefineRelation<long, JPath, string>("head_required", local);
            HeadClosed = g.DefineRelation<long, JPath, ValueSet<string>>("head_closed", local);
            HeadForm = g.DefineRelation<long, JPath, string>("head_form", local);
            HeadChars = g.DefineRelation<long, JPath, ValueSet<string>>("head_chars", local);
            HeadWritten = g.DefineRelation<long, JPath, ValueSet<string>>("head_written", local);
            HeadExtension = g.DefineRelation<long, JPath, string>("head_extension", local);

            SchemaRule("a singleton domain pins its value", r =>
            {
                var (p, d) = r.Vars<JPath, ValueSet<string>>("p", "d");
                r.When(d.Is(Dom.Of(p)));
                r.Where(d, x => x.Count == 1);
                r.Then(Pinned.Of(p, Compute.Of(d, x => x[0])));
            });

            void Extends(string name, Func<RuleBuilder, Var<long>, Var<long>, Fact[]> atom, Action<RuleBuilder>? where = null) =>
                SchemaRule("a body is extended by " + name, r =>
                {
                    var (id, k) = r.Vars<long, long>("r", "k");
                    r.When(new[] { Step.Of(id, k) }.Concat(atom(r, id, k)).ToArray());
                    where?.Invoke(r);
                    r.Then(Step.Of(id, Primitives.Add.Of(k, 1L)));
                });

            Var<JPath> P(RuleBuilder r) => r.Var<JPath>("p");
            Extends("a present path", (r, id, k) => { var p = P(r); return new[] { AtomPresent.Of(id, k, p), Present.Of(p) }; });
            Extends("an absent path", (r, id, k) => { var p = P(r); return new[] { AtomAbsent.Of(id, k, p), Absent.Of(p) }; });
            Extends("a pinned value", (r, id, k) => { var p = P(r); var v = r.Var<string>("v"); return new[] { AtomEqual.Of(id, k, p, v), Pinned.Of(p, v) }; });
            SchemaRule("a body is extended by a domain within a set", r =>
            {
                var (id, k, p) = r.Vars<long, long, JPath>("r", "k", "p");
                var (s, d) = r.Vars<ValueSet<string>, ValueSet<string>>("s", "d");
                r.When(Step.Of(id, k), AtomIn.Of(id, k, p, s), d.Is(Dom.Of(p)));
                r.Where(Primitives.IsSubsetOf<string>().Of(d, s));
                r.Then(Step.Of(id, Primitives.Add.Of(k, 1L)));
            });
            SchemaRule("a body is extended by types within a set", r =>
            {
                var (id, k, p) = r.Vars<long, long, JPath>("r", "k", "p");
                var (s, t) = r.Vars<ValueSet<string>, ValueSet<string>>("s", "t");
                r.When(Step.Of(id, k), AtomType.Of(id, k, p, s), t.Is(Types.Of(p)));
                r.Where(Primitives.IsSubsetOf<string>().Of(t, s));
                r.Then(Step.Of(id, Primitives.Add.Of(k, 1L)));
            });
            SchemaRule("a body is extended by a stated disequality", r =>
            {
                var (id, k, p) = r.Vars<long, long, JPath>("r", "k", "p");
                var v = r.Var<string>("v");
                r.When(Step.Of(id, k), AtomNe.Of(id, k, p, v), Ne.Of(p, v));
                r.Then(Step.Of(id, Primitives.Add.Of(k, 1L)));
            });
            SchemaRule("a body is extended by a disequality a domain proves", r =>
            {
                var (id, k, p) = r.Vars<long, long, JPath>("r", "k", "p");
                var (v, d) = r.Vars<string, ValueSet<string>>("v", "d");
                r.When(Step.Of(id, k), AtomNe.Of(id, k, p, v), d.Is(Dom.Of(p)));
                r.Where(d, v, (domain, value) => domain.Contains(value) == false);
                r.Then(Step.Of(id, Primitives.Add.Of(k, 1L)));
            });
            SchemaRule("a complete body", r =>
            {
                var (id, n) = r.Vars<long, long>("r", "n");
                r.When(Step.Of(id, n), Length.Of(id, n));
                r.Then(Done.Of(id));
            });

            void Head<T>(string name, Relation<long, JPath, T> table, Func<Term<JPath>, Term<T>, Fact> fact) =>
                SchemaRule("a complete body states " + name, r =>
                {
                    var (id, p) = r.Vars<long, JPath>("r", "p");
                    var v = r.Var<T>("v");
                    r.When(Done.Of(id), table.Of(id, p, v));
                    r.Then(fact(p, v));
                });

            SchemaRule("a complete body states presence", r =>
            {
                var (id, p) = r.Vars<long, JPath>("r", "p");
                r.When(Done.Of(id), HeadPresent.Of(id, p));
                r.Then(Present.Of(p));
            });
            SchemaRule("a complete body states absence", r =>
            {
                var (id, p) = r.Vars<long, JPath>("r", "p");
                r.When(Done.Of(id), HeadAbsent.Of(id, p));
                r.Then(Absent.Of(p));
            });
            Head("types", HeadType, (p, v) => Types.Of(p).Is(v));
            Head("a domain", HeadDom, (p, v) => Dom.Of(p).Is(v));
            Head("a disequality", HeadNe, (p, v) => Ne.Of(p, v));
            Head("a lower bound", HeadLo, (p, v) => Lo.Of(p).Is(v));
            Head("an upper bound", HeadHi, (p, v) => Hi.Of(p).Is(v));
            Head("a least length", HeadMinItems, (p, v) => MinItems.Of(p).Is(v));
            Head("a most length", HeadMaxItems, (p, v) => MaxItems.Of(p).Is(v));
            Head("a required property", HeadRequired, (p, v) => Required.Of(p, v));
            Head("a closed object", HeadClosed, (p, v) => Closed.Of(p).Is(v));
            Head("a stored form", HeadForm, (p, v) => Form.Of(p, v));
            Head("characters", HeadChars, (p, v) => Chars.Of(p).Is(v));
            Head("written characters", HeadWritten, (p, v) => Written.Of(p).Is(v));
            Head("a host's claim", HeadExtension, (p, v) => Extension.Of(p, v));

            // What a query mentions is relevant, and so is what bears on it: a path's parent and array, the patterns it
            // is an instance of, and what a conditional rule reads where its head speaks of a relevant path. Not a
            // path's properties: every path is a property of the root, so that would make everything relevant. The
            // gate decides only where to split, so a split it skips proves less and never anything false.
            SchemaRule("a mentioned path is relevant", r =>
            {
                var p = r.Var<JPath>("p");
                r.When(Mentioned.Of(p));
                r.Then(Relevant.Of(p));
            });
            SchemaRule("the parent of a relevant path is relevant", r =>
            {
                var (c, p, n) = r.Vars<JPath, JPath, string>("c", "p", "n");
                r.When(Relevant.Of(c), c.Is(Prop.Of(p, n)));
                r.Then(Relevant.Of(p));
            });
            SchemaRule("the array of a relevant element is relevant", r =>
            {
                var (c, p, i) = r.Vars<JPath, JPath, long>("c", "p", "i");
                r.When(Relevant.Of(c), c.Is(Index.Of(p, i)));
                r.Then(Relevant.Of(p));
            });
            SchemaRule("the pattern of a relevant instance is relevant", r =>
            {
                var (c, e) = r.Vars<JPath, JPath>("c", "e");
                r.When(Relevant.Of(c), Instance.Of(c, e));
                r.Then(Relevant.Of(e));
            });
            SchemaRule("what a rule reads is relevant where what it states is", r =>
            {
                var (id, h, p) = r.Vars<long, JPath, JPath>("r", "h", "p");
                r.When(Relevant.Of(h), HeadPath.Of(id, h), AtomPath.Of(id, p));
                r.Then(Relevant.Of(p));
            });

            // One case per value a present discriminator can still hold: the cases cover the context, because the path
            // is there and its value is one of the domain's. What every case proves is lifted, and a case may split
            // again on a discriminator its own branch makes present.
            SchemaSplit = g.DefineDomainSplit<JPath, string>("discriminator", Dom, new[] { Discriminator, Present });
            QuerySplit = g.DefineDomainSplit<JPath, string>("relevant discriminator", Dom, new[] { Discriminator, Present, Relevant });
            Settle = Schedule.Saturate(Json, JsonSchema);
            SchemaSaturation = Schedule.Saturate(Settle, Schedule.Split(SchemaSplit, Schedule.Saturate(Settle, Schedule.Split(SchemaSplit, Settle))));
            QuerySaturation = Schedule.Saturate(Settle, Schedule.Split(QuerySplit, Schedule.Saturate(Settle, Schedule.Split(QuerySplit, Settle))));
        }

        void Inherit<T>(string name, Function<JPath, T> table, bool schema = false) =>
            (schema ? (Action<string, Action<RuleBuilder>>)SchemaRule : Rule)($"an instance inherits {name}", r =>
            {
                var (c, e) = r.Vars<JPath, JPath>("c", "e");
                var v = r.Var<T>("v");
                r.When(Instance.Of(c, e), v.Is(table.Of(e)));
                r.Then(table.Of(c).Is(v));
            });

    }

}
