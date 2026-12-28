using System;
using System.Collections.Generic;
using System.Linq;

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Apache.Calcite.Cosmos.Facts
{

    /// <summary>
    /// A JSON Schema, read as a source of facts about a container's documents.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One source among others.</b> What a model file declares is not the only thing knowable about
    /// a container — what the service guarantees about the properties it maintains itself is knowable
    /// too — so this yields <em>rules</em> rather than a theory, and
    /// <see cref="JsonFactTheory"/> is what a container assembles out of every source it has. They
    /// have to end up in one theory rather than several: a rule's body may be satisfied by a fact
    /// another source stated, and only a context holding both fires it.
    /// </para>
    /// <para>
    /// The walk carries a <em>guard</em> — the facts that must hold for the branch being walked to be
    /// the one that applies — and every fact it reads becomes a rule with that guard as its body. A
    /// schema with no conditionals produces rules with empty bodies, which is the ordinary case and
    /// costs a dictionary hit to consult.
    /// </para>
    /// <para>
    /// <b>Everything here loses facts rather than inventing them.</b> A keyword that is not understood
    /// is ignored, not refused, so a richer schema stays legal and yields what can be read from it. The
    /// places that matter are called out below, because each one is a point where being clever would be
    /// unsound rather than merely incomplete.
    /// </para>
    /// <para>
    /// See <c>DESIGN.md</c> under <em>Reading a schema: recognition, not inference</em> for the keyword table and the reasoning behind each entry.
    /// </para>
    /// </remarks>
    public static class JsonSchemaFacts
    {

        /// <summary>
        /// Reads the facts a declared schema states.
        /// </summary>
        /// <param name="schema">The schema document, as the tree the model delivered.</param>
        /// <param name="recognisers">
        /// What to recognise beyond JSON Schema's own vocabulary — a stored form from a pattern, a claim
        /// of the caller's own from a subschema — or <c>null</c> for nothing.
        /// </param>
        /// <returns>The rules, which may be empty where nothing could be read.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="schema"/> is <c>null</c>.</exception>
        public static IReadOnlyList<JsonFactRule> ReadFrom(JsonNode schema, JsonSchemaRecognisers? recognisers = null)
        {
            if (schema is null)
                throw new ArgumentNullException(nameof(schema));

            recognisers ??= JsonSchemaRecognisers.None;

            var rules = new List<JsonFactRule>();
            var resolver = new JsonSchemaResolver(schema);

            // The document is an object, and what every path is read out of.
            Walk(schema, JsonDocumentPath.Root, Array.Empty<JsonFact>(), Kinds.Object, Array.Empty<JsonNode>(), true, rules, resolver, recognisers, new HashSet<string>(StringComparer.Ordinal));

            return rules;
        }

        /// <summary>
        /// Reads every fact one schema node states about <paramref name="path"/>, under
        /// <paramref name="guard"/>, and recurses into the nodes below it; <paramref name="enclosing"/>
        /// is what the nodes it came through, or the nodes beside it, admit at the path, or what its
        /// guard shows, which this one narrows (<see cref="Admitted"/>); <paramref name="beside"/> is
        /// the nodes that apply at the path wherever this one does, whose own children apply wherever
        /// this one's do (<see cref="Applying"/>); and <paramref name="descend"/> is whether it goes
        /// below the path, which a discriminated branch walked again as of an object does not: what
        /// lies below reads the same in both walks.
        /// </summary>
        static void Walk(
            JsonNode? node,
            JsonDocumentPath path,
            IReadOnlyList<JsonFact> guard,
            Kinds enclosing,
            IReadOnlyList<JsonNode> beside,
            bool descend,
            List<JsonFactRule> rules,
            JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers,
            HashSet<string> visiting)
        {
            if (node is null || node is not JsonObject)
                return;

            // A reference is followed rather than inlined, and a cycle stops here. A recursive schema
            // is legal and describes an unbounded document; the facts on the way round are already
            // recorded, and going round again would not add one. The guard is keyed by where the
            // reference lands rather than by how it is spelled: in a bundle the same text names
            // different targets from different resources, and different texts name the same one.
            if (Text(node, "$ref") is not null)
            {
                if (resolver.Resolve(node, out var location) is not JsonNode target || visiting.Add(location!) == false)
                    return;

                Walk(target, path, guard, enclosing, beside, descend, rules, resolver, recognisers, visiting);
                visiting.Remove(location!);
                return;
            }

            void State(JsonClaim claim) => rules.Add(new JsonFactRule(guard, new JsonFact(path, claim)));

            var declared = ReadType(node);
            var admitted = enclosing & Admitted(node, resolver);
            var within = Extend(beside, node);

            if (declared is var (type, orNull))
                State(new JsonClaim.OfType(type, orNull));

            if (node.TryMember("const", out var constant) && TryLiteral(constant, out var constantValue))
                State(new JsonClaim.EqualTo(constantValue));

            if (ReadEnum(node) is IReadOnlyList<JsonScalar> domain)
                State(new JsonClaim.OneOf(domain));

            // A bound constrains a number and is vacuous for anything else, which is what a bound claim
            // says, so it is read beside no type and without one.
            foreach (var bound in ReadBounds(node))
                State(bound);

            // A pattern constrains a string and is vacuous for anything else, so one written beside no
            // declared type says nothing: a document storing the number 30 at that path conforms to it.
            // Reading it as a stored form anyway would claim the value is a string -- Represents entails
            // as much -- and the guard that admits a non-string would then be dropped from a comparison
            // that still has to decide one. The same shape as properties being vacuous for an absent
            // path, one level over.
            if (declared?.Type == JsonType.String && recognisers.StringPattern?.Invoke(Text(node, "pattern")) is IJsonStoredForm form)
                State(new JsonClaim.Represents(form));

            // Claims the caller reads off a subschema whole: the adapter's geography, proven from a pinned
            // GeoJSON shape, which JSON Schema's own claims cannot state and which says what the value is if
            // there is one, as they do; and the characters a pattern lets
            // a string hold, which they can, read by the caller's reader of the pattern language -- beside
            // any type, being vacuous for anything but a string, as the pattern is. See
            // JsonSchemaRecognisers.
            if (recognisers.Subschema?.Invoke(node) is { } recognised)
                foreach (var claim in recognised)
                    State(claim);

            // required names the children that are there whenever this object is. The claim is about
            // the child, and it is conditional on the parent: `required` constrains an object, and
            // says nothing at all where there is no object to constrain -- a null, a text, a number, a
            // boolean or an array conforms to it with no child. So a nested one carries the parent's
            // own presence in its guard, which chains the whole way up, where what applies at the
            // parent admits an object alone; its presence and its inequality to null, as AdmitNull
            // writes them, where it admits a null beside; and nothing at all where it admits anything
            // else or says nothing of what it admits. The document itself needs no such guard, being
            // an object and what every path is read out of.
            if (ReadRequired(node) is { Count: > 0 } required && (path.IsRoot || (admitted & Kinds.Other) == 0))
            {
                var carrier = path.IsRoot
                    ? guard
                    : (admitted & Kinds.Null) == 0
                        ? Extend(guard, new JsonFact(path, new JsonClaim.Present()))
                        : Extend(Extend(guard, new JsonFact(path, new JsonClaim.Present())), new JsonFact(path, new JsonClaim.NotEqualTo(null)));

                foreach (var name in required)
                    rules.Add(new JsonFactRule(carrier, new JsonFact(path.Property(name), new JsonClaim.Present())));
            }

            // A child is walked with what every node that applies at it wherever this one's subschema does
            // admits there: that subschema, and the same property's subschema of each node applying here
            // wherever this one does. So a type the root's properties declare is read beside a required in
            // an allOf branch's or a then's properties, as the same type beside it would be.
            if (descend && node.Get("properties") is JsonObject properties)
            {
                var applying = Applying(within, resolver);

                foreach (var (name, subschema) in properties)
                {
                    var alike = applying.Select(other => other.Get("properties").Get(name)).OfType<JsonNode>().ToList();
                    var shown = alike.Aggregate(Kinds.Any, (kinds, other) => kinds & Admitted(other, resolver));

                    Walk(subschema, path.Property(name), guard, shown, alike, true, rules, resolver, recognisers, visiting);
                }
            }

            // allOf is a conjunction: every branch applies, so every branch's facts hold under the
            // same guard.
            if (node.Get("allOf") is JsonNode all && all is JsonArray)
                for (var i = 0; i < all.Size(); i++)
                    Walk(all.At(i), path, guard, admitted, within, descend, rules, resolver, recognisers, visiting);

            WalkBranches(node.Get("oneOf"), node, path, guard, admitted, within, descend, rules, resolver, recognisers, visiting);
            WalkBranches(node.Get("anyOf"), node, path, guard, admitted, within, descend, rules, resolver, recognisers, visiting);
            WalkConditional(node, path, guard, admitted, within, descend, rules, resolver, recognisers, visiting);
            WalkDependencies(node, path, guard, admitted, within, descend, rules, resolver, recognisers, visiting);
            WalkNegation(node, path, guard, rules, resolver, recognisers);
        }

        /// <summary>
        /// Returns every node that applies at a path wherever the nodes given do: each of them, a
        /// reference followed in its place and its siblings dropped as the walk drops them, and every
        /// <c>allOf</c> branch of each, at any depth.
        /// </summary>
        /// <remarks>
        /// Not a union's branch, which applies only where it validates, nor a <c>then</c>, an
        /// <c>else</c> or a <c>dependentSchemas</c>, which apply only under their conditions. Those are
        /// walked with the node they came through among the nodes beside them, since it applies wherever
        /// they do. Nor an <c>if</c>, which applies only where it validates too, nor a <c>not</c>, which
        /// must fail.
        /// </remarks>
        /// <param name="nodes">The nodes.</param>
        /// <param name="resolver">Resolves a reference.</param>
        static List<JsonNode> Applying(IReadOnlyList<JsonNode> nodes, JsonSchemaResolver resolver)
        {
            var seen = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
            var applying = new List<JsonNode>();

            void Add(JsonNode? node)
            {
                if (node is not JsonObject || seen.Add(node) == false)
                    return;

                if (Text(node, "$ref") is not null)
                {
                    Add(resolver.Resolve(node, out _));
                    return;
                }

                applying.Add(node);

                if (node.Get("allOf") is JsonArray all)
                    for (var i = 0; i < all.Count; i++)
                        Add(all.At(i));
            }

            foreach (var node in nodes)
                Add(node);

            return applying;
        }

        /// <summary>
        /// What a value may be, as far as <c>required</c> asks of its parent: an object, which it
        /// constrains; a null, of which it says nothing and which the parent's inequality to null rules
        /// out; or anything else, of which it says nothing either and which no guard of the claim rules
        /// out.
        /// </summary>
        [Flags]
        enum Kinds
        {
            None = 0,
            Object = 1,
            Null = 2,

            /// <summary>A string, a number, a boolean or an array.</summary>
            Other = 4,

            Any = Object | Null | Other,
        }

        /// <summary>
        /// Returns what a subschema admits by its own keywords, as far as <c>required</c> asks of its
        /// parent.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Its <c>type</c>, read as <see cref="ReadType"/> reads one, narrowed by every <c>allOf</c>
        /// branch and by some branch of an <c>anyOf</c> and of a <c>oneOf</c>, each applying beside it at
        /// the same path. A reference is followed, and its siblings are dropped as the walk drops them.
        /// </para>
        /// <para>
        /// <b>A value two branches of a <c>oneOf</c> admit fails it.</b> So where two of them each admit
        /// every value that is not an object (<see cref="AdmitsEveryNonObject"/>), a null, a text, a
        /// number, a boolean and an array all fail it, and what it admits is an object.
        /// </para>
        /// <para>
        /// <b>What is not read admits anything:</b> no type, two types no one type holds, a cycle, a
        /// reference that resolves to nothing. A <c>required</c> beneath it then states nothing unless
        /// another node at its path, or its guard, shows it an object, which loses a claim and invents
        /// none.
        /// </para>
        /// </remarks>
        /// <param name="node">The subschema.</param>
        /// <param name="resolver">Resolves a reference.</param>
        /// <param name="following">The references followed to reach it, which a cycle meets again.</param>
        static Kinds Admitted(JsonNode? node, JsonSchemaResolver resolver, HashSet<string>? following = null)
        {
            if (node is null || node is not JsonObject)
                return Kinds.Any;

            if (Text(node, "$ref") is not null)
            {
                following ??= new HashSet<string>(StringComparer.Ordinal);
                if (resolver.Resolve(node, out var location) is not JsonNode target || following.Add(location!) == false)
                    return Kinds.Any;

                var reached = Admitted(target, resolver, following);
                following.Remove(location!);
                return reached;
            }

            var admitted = ReadType(node) switch
            {
                (JsonType.Object, false) => Kinds.Object,
                (JsonType.Object, true) => Kinds.Object | Kinds.Null,
                (JsonType.Null, _) => Kinds.Null,
                (_, false) => Kinds.Other,
                (_, true) => Kinds.Other | Kinds.Null,
                null => Kinds.Any,
            };

            if (node.Get("allOf") is JsonNode all && all is JsonArray)
                for (var i = 0; i < all.Size(); i++)
                    admitted &= Admitted(all.At(i), resolver, following);

            foreach (var keyword in new[] { "anyOf", "oneOf" })
            {
                if (node.Get(keyword) is not JsonNode branches || branches is not JsonArray || branches.Size() == 0)
                    continue;

                var some = Kinds.None;
                var everyNonObject = 0;
                for (var i = 0; i < branches.Size(); i++)
                {
                    some |= Admitted(branches.At(i), resolver, following);

                    if (AdmitsEveryNonObject(branches.At(i), resolver))
                        everyNonObject++;
                }

                if (keyword == "oneOf" && everyNonObject >= 2)
                    some &= Kinds.Object;

                admitted &= some;
            }

            return admitted;
        }

        /// <summary>
        /// Determines whether a subschema admits every value that is not an object, a null among them:
        /// whether each of its keywords constrains an object alone or constrains nothing.
        /// </summary>
        /// <remarks>
        /// Read whole, the way a condition is: a keyword not named here may constrain something else,
        /// and the subschema is then not taken for one, which loses a claim and invents none. A
        /// reference is followed and its siblings are read too, since 2020-12 applies them; every
        /// <c>allOf</c> branch must be one as well; a cycle is none.
        /// </remarks>
        /// <param name="node">The subschema.</param>
        /// <param name="resolver">Resolves a reference.</param>
        /// <param name="following">The references followed to reach it, which a cycle meets again.</param>
        static bool AdmitsEveryNonObject(JsonNode? node, JsonSchemaResolver resolver, HashSet<string>? following = null)
        {
            if (node is not JsonObject obj)
                return false;

            foreach (var (keyword, value) in obj)
            {
                switch (keyword)
                {
                    case "properties":
                    case "required":
                    case "additionalProperties":
                    case "patternProperties":
                    case "propertyNames":
                    case "minProperties":
                    case "maxProperties":
                    case "dependentRequired":
                    case "dependentSchemas":
                    case "unevaluatedProperties":
                    case "$comment":
                    case "title":
                    case "description":
                        break;

                    case "allOf" when value is JsonArray all:
                        for (var i = 0; i < all.Count; i++)
                            if (AdmitsEveryNonObject(all.At(i), resolver, following) == false)
                                return false;

                        break;

                    case "$ref":
                        following ??= new HashSet<string>(StringComparer.Ordinal);
                        if (resolver.Resolve(node, out var location) is not JsonNode target || following.Add(location!) == false)
                            return false;

                        var reached = AdmitsEveryNonObject(target, resolver, following);
                        following.Remove(location!);
                        if (reached == false)
                            return false;

                        break;

                    default:
                        return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Walks the two keywords that key a constraint on a property merely being there.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <c>dependentRequired</c> says which children come together; <c>dependentSchemas</c> says
        /// what else holds once one of them appears. Both are conditionals whose condition is a
        /// presence, which the guard already expresses, so neither needs anything new.
        /// </para>
        /// <para>
        /// Neither carries the parent's presence the way <c>required</c> has to. The trigger is a
        /// child of this object, and a child cannot be there unless the object is — so the guard
        /// already says everything the vacuity would have needed, and the subschema is walked as of an
        /// object whatever the parent admits.
        /// </para>
        /// </remarks>
        static void WalkDependencies(
            JsonNode node,
            JsonDocumentPath path,
            IReadOnlyList<JsonFact> guard,
            Kinds enclosing,
            IReadOnlyList<JsonNode> beside,
            bool descend,
            List<JsonFactRule> rules,
            JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers,
            HashSet<string> visiting)
        {
            if (node.Get("dependentRequired") is JsonObject dependent)
            {
                foreach (var (trigger, names) in dependent)
                {
                    if (names is not JsonArray)
                        continue;

                    var when = Extend(guard, new JsonFact(path.Property(trigger), new JsonClaim.Present()));

                    for (var i = 0; i < names.Size(); i++)
                        if (names.At(i).Text() is string name)
                            rules.Add(new JsonFactRule(when, new JsonFact(path.Property(name), new JsonClaim.Present())));
                }
            }

            if (node.Get("dependentSchemas") is JsonObject schemas)
                foreach (var (trigger, subschema) in schemas)
                    Walk(subschema, path, Extend(guard, new JsonFact(path.Property(trigger), new JsonClaim.Present())), enclosing & Kinds.Object, beside, descend, rules, resolver, recognisers, visiting);
        }

        /// <summary>
        /// Reads a <c>not</c>, in the one shape whose negation is a conjunction.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The negation has to be taken of the schema, not of the atoms read from it.</b>
        /// <c>{properties: {k: {const: "A"}}}</c> is satisfied by a document with no <c>k</c> at all,
        /// so failing it means <c>k</c> is there <em>and</em> is not <c>"A"</c> — two positive claims.
        /// Negating the atom instead would give "absent or not A", a disjunction with no conjunctive
        /// body and a weaker statement than the truth.
        /// </para>
        /// <para>
        /// Which is also why almost nothing else qualifies. Failing a <c>type</c> needs a claim that a
        /// value is not of a type, failing a <c>required</c> needs one that a path is absent, and
        /// failing a schema with two constraints is a disjunction over which of them failed. One
        /// property constrained by one <c>const</c> or one <c>enum</c> is the whole of what this
        /// reads; anything else yields nothing.
        /// </para>
        /// <para>
        /// <b>A reference counts as a constraint, and what stands beside it as another.</b> 2020-12
        /// applies both, so a <c>not</c> of a reference with a <c>required</c> beside it holds where
        /// either fails, which is a disjunction again.
        /// </para>
        /// </remarks>
        static void WalkNegation(
            JsonNode node,
            JsonDocumentPath path,
            IReadOnlyList<JsonFact> guard,
            List<JsonFactRule> rules,
            JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers)
        {
            // One keyword at every step, as written and as followed.
            if (node.Get("not") is not JsonObject { Count: 1 } refused || resolver.Follow(refused) is not JsonObject { Count: 1 } negated)
                return;

            if (negated.Get("properties") is not JsonObject { Count: 1 } properties)
                return;

            var (name, property) = properties.First();
            if (property is not JsonObject { Count: 1 } || resolver.Follow(property) is not JsonObject { Count: 1 } subschema)
                return;

            var child = path.Property(name);
            var excluded = new List<JsonScalar>();

            if (subschema.TryMember("const", out var constant) && TryLiteral(constant, out var value))
                excluded.Add(value);
            else if (ReadEnum(subschema) is IReadOnlyList<JsonScalar> domain)
                excluded.AddRange(domain);
            else
                return;

            // Failing the inner schema means the property is there and is none of what it named -- of an
            // object that is there: `properties` constrains nothing where there is no object, so a nested
            // one carries the object's presence alone: a value that is no object satisfies the inner
            // schema, and so fails the `not`.
            var carrier = path.IsRoot
                ? guard
                : Extend(guard, new JsonFact(path, new JsonClaim.Present()));

            rules.Add(new JsonFactRule(carrier, new JsonFact(child, new JsonClaim.Present())));

            foreach (var member in excluded)
                rules.Add(new JsonFactRule(carrier, new JsonFact(child, new JsonClaim.NotEqualTo(member))));
        }

        /// <summary>
        /// Returns a guard with one more fact in it, or the nodes beside a walk with one more node.
        /// </summary>
        static IReadOnlyList<T> Extend<T>(IReadOnlyList<T> list, T item)
        {
            var extended = new List<T>(list.Count + 1);
            extended.AddRange(list);
            extended.Add(item);

            return extended;
        }

        /// <summary>
        /// Walks a <c>oneOf</c> or <c>anyOf</c>, which is only useful where a discriminator says which
        /// branch a document is in.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Discriminated.</b> Where every branch pins the same property to a different <c>const</c>,
        /// proving that property's value proves which branch applies — under <c>oneOf</c> because
        /// exactly one matches and the others are refuted, under <c>anyOf</c> because at least one does
        /// and only one can. So the branch is walked with the property's presence and that equality
        /// added to the guard: a <c>const</c> is vacuous for an absent property, so where it is absent
        /// nothing is refuted and nothing is proven. The meet drops the discriminator, so the branch is
        /// walked with what the parent admits; where what the branch admits there is more than an object
        /// it is walked again as of an object, the property being one of its children, and what only
        /// that walk states holds under the discriminator and is kept from the meet.
        /// </para>
        /// <para>
        /// <b>Undiscriminated.</b> Nothing selects a branch, so the only facts that hold are the ones
        /// every branch states — the meet. Taking a branch's facts on their own would be claiming what
        /// only one alternative says. The theory reasons about alternatives by splitting on a
        /// discriminator, and an undiscriminated union has none until the reader names a hidden one.
        /// Only the facts each branch states directly are intersected; a conditional nested inside an
        /// undiscriminated branch is dropped, which loses facts and stays sound.
        /// </para>
        /// <para>
        /// <b>Nullable.</b> Where every branch but one admits only <c>null</c>, the union is that one
        /// branch made nullable — the commonest way 2020-12 spells an optional value, and the same
        /// statement <c>"type": [X, "null"]</c> makes beside the branch's keywords. The meet would
        /// read nothing, <c>{ "type": "null" }</c> sharing no fact with anything; reading the branch
        /// instead is an equivalence rather than a weakening, provided each fact it states is widened
        /// to admit the null — see <see cref="AdmitNull"/>.
        /// </para>
        /// </remarks>
        static void WalkBranches(
            JsonNode? branches,
            JsonNode parent,
            JsonDocumentPath path,
            IReadOnlyList<JsonFact> guard,
            Kinds enclosing,
            IReadOnlyList<JsonNode> beside,
            bool descend,
            List<JsonFactRule> rules,
            JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers,
            HashSet<string> visiting)
        {
            if (branches is null || branches is not JsonArray || branches.Size() == 0)
                return;

            if (FindDiscriminator(branches, parent, resolver, recognisers) is string discriminator)
            {
                var walked = new List<Branch>();

                for (var i = 0; i < branches.Size(); i++)
                {
                    // The branch as written, not as resolved: a mapping names its target by the
                    // reference, which following it would have thrown away.
                    if (branches.At(i) is not JsonNode branch || DiscriminatorValue(branch, parent, discriminator, resolver, recognisers) is not JsonScalar value)
                        continue;

                    // The discriminator there, and holding the branch's value. A document without it may be in any
                    // branch whose other constraints it meets, so the value alone selects nothing.
                    var at = path.Property(discriminator);
                    var selected = Extend(Extend(guard, new JsonFact(at, new JsonClaim.Present())), new JsonFact(at, new JsonClaim.EqualTo(value)));
                    var stated = new List<JsonFactRule>();

                    // Walked with what applies at the parent, though the discriminator there shows an object: the
                    // meet below drops it from the guard, and would carry a required child to a text in its place.
                    Walk(branches.At(i), path, selected, enclosing, beside, descend, stated, resolver, recognisers, visiting);

                    rules.AddRange(stated);
                    walked.Add(new Branch(selected.Count, stated));

                    // So where the branch may be something else, it is walked again as of an object, its guard
                    // holding the discriminator, and what that walk states beyond the first is kept from the meet.
                    // It stays at the path, what lies below reading the same in both, so it doubles nothing there.
                    var alone = enclosing & Admitted(branch, resolver);
                    if ((alone & Kinds.Object) == 0 || alone == Kinds.Object)
                        continue;

                    var shown = new List<JsonFactRule>();
                    Walk(branches.At(i), path, selected, Kinds.Object, beside, false, shown, resolver, recognisers, visiting);

                    rules.AddRange(shown.Where(rule => stated.Any(first => first.Head.Equals(rule.Head) && first.Body.SequenceEqual(rule.Body)) == false));
                }

                // And what every branch states holds of every document, whichever branch it is in:
                // the per-branch facts pay only where a query proves the discriminator, and a query
                // over every kind proves none (#175). Only where every branch was read -- a branch
                // left out is one the meet would be claiming for without having asked.
                if (walked.Count == branches.Size())
                    rules.AddRange(Meet(walked, guard));

                return;
            }

            if (NullableBranch(branches, resolver, recognisers) is JsonNode nullable)
            {
                var stated = new List<JsonFactRule>();
                Walk(nullable, path, guard, enclosing, beside, descend, stated, resolver, recognisers, visiting);

                foreach (var rule in stated)
                    if (AdmitNull(rule, path) is JsonFactRule widened)
                        rules.Add(widened);

                return;
            }

            var each = new List<Branch>();

            for (var i = 0; i < branches.Size(); i++)
            {
                var stated = new List<JsonFactRule>();
                Walk(branches.At(i), path, guard, enclosing, beside, descend, stated, resolver, recognisers, visiting);
                each.Add(new Branch(guard.Count, stated));
            }

            rules.AddRange(Meet(each, guard));
        }

        /// <summary>
        /// One branch of a union as walked: how long the guard it was walked under is, and what it
        /// stated.
        /// </summary>
        /// <remarks>
        /// A branch's guard is its parent's extended — by the discriminator's value where there is one —
        /// and every rule the walk wrote begins with it, <see cref="Extend"/> only ever appending. What
        /// follows it is what the branch made the fact conditional on.
        /// </remarks>
        readonly record struct Branch(int Guard, List<JsonFactRule> Stated);

        /// <summary>
        /// Returns the facts every branch of a union entails, under the parent's guard.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Why it holds unguarded.</b> Under <c>oneOf</c> or <c>anyOf</c> some branch applies to every
        /// valid document, so a claim every branch entails holds whichever applies. A discriminator does
        /// not weaken that; it only adds a way to know which.
        /// </para>
        /// <para>
        /// <b>By entailment, not equality (#175).</b> <c>"a string"</c> in one branch and <c>null</c> in
        /// another share no claim, and both entail <c>"a string or null"</c>, which is one claim and not a
        /// disjunction. So the candidates are each branch's claims, each type widened to admit a null, and
        /// at each path the domain joining every constant and domain the branches name; a candidate is
        /// kept where every branch has a claim entailing it. Every candidate kept is kept, not only the
        /// strongest: a consumer asking for a type by shape rather than through entailment should find
        /// it beside the stored form that entails it.
        /// </para>
        /// <para>
        /// <b>A conditional counts only against the same condition.</b> A branch's rule is compared by
        /// what it adds to the branch's own guard, so a <c>required</c> inside every branch — conditional
        /// on its parent object being there — meets the same <c>required</c> in the others, and nothing
        /// meets a condition only one branch states.
        /// </para>
        /// </remarks>
        static List<JsonFactRule> Meet(List<Branch> branches, IReadOnlyList<JsonFact> guard)
        {
            var meet = new List<JsonFactRule>();

            if (branches.Count == 0)
                return meet;

            static IReadOnlyList<JsonFact> Relative(JsonFactRule rule, int guard)
            {
                var relative = new List<JsonFact>();
                for (var i = guard; i < rule.Body.Count; i++)
                    relative.Add(rule.Body[i]);

                return relative;
            }

            static bool Same(IReadOnlyList<JsonFact> left, IReadOnlyList<JsonFact> right)
            {
                if (left.Count != right.Count)
                    return false;

                foreach (var fact in left)
                    if (Contains(right, fact) == false)
                        return false;

                return true;
            }

            static bool Contains(IReadOnlyList<JsonFact> facts, JsonFact fact)
            {
                foreach (var candidate in facts)
                    if (candidate.Equals(fact))
                        return true;

                return false;
            }

            var stated = new List<List<(IReadOnlyList<JsonFact> Condition, JsonFact Head)>>();
            foreach (var branch in branches)
            {
                var list = new List<(IReadOnlyList<JsonFact>, JsonFact)>();
                foreach (var rule in branch.Stated)
                    list.Add((Relative(rule, branch.Guard), rule.Head));

                stated.Add(list);
            }

            // The candidates, in the order the branches state them so the result is stable.
            var candidates = new List<(IReadOnlyList<JsonFact> Condition, JsonFact Head)>();

            void Offer(IReadOnlyList<JsonFact> condition, JsonFact head)
            {
                foreach (var (c, h) in candidates)
                    if (h.Equals(head) && Same(c, condition))
                        return;

                candidates.Add((condition, head));
            }

            foreach (var list in stated)
            {
                foreach (var (condition, head) in list)
                {
                    Offer(condition, head);

                    if (head.Claim is JsonClaim.OfType { OrNull: false } typed)
                        Offer(condition, new JsonFact(head.Path, typed with { OrNull = true }));

                    // The domain joining every value the branches pin this path to, under this
                    // condition: a branch saying "park" and one saying "map" both entail it.
                    var values = new List<JsonScalar>();
                    foreach (var other in stated)
                    {
                        foreach (var (c, h) in other)
                        {
                            if (h.Path.Equals(head.Path) == false || Same(c, condition) == false)
                                continue;

                            if (h.Claim is JsonClaim.EqualTo equal && JsonClaim.OneOf.Contains(values, equal.Value) == false)
                                values.Add(equal.Value);
                            else if (h.Claim is JsonClaim.OneOf domain)
                                foreach (var value in domain.Values)
                                    if (JsonClaim.OneOf.Contains(values, value) == false)
                                        values.Add(value);
                        }
                    }

                    if (values.Count > 0)
                        Offer(condition, new JsonFact(head.Path, new JsonClaim.OneOf(values)));
                }
            }

            foreach (var (condition, head) in candidates)
            {
                var everywhere = true;

                foreach (var list in stated)
                {
                    var entailed = false;
                    foreach (var (c, h) in list)
                    {
                        if (Same(c, condition) && h.Entails(head))
                        {
                            entailed = true;
                            break;
                        }
                    }

                    if (entailed == false)
                    {
                        everywhere = false;
                        break;
                    }
                }

                if (everywhere)
                {
                    var body = new List<JsonFact>(guard);
                    body.AddRange(condition);
                    meet.Add(new JsonFactRule(body, head));
                }
            }

            return meet;
        }

        /// <summary>
        /// Returns the one branch of a union that admits more than <c>null</c>, where every other
        /// branch admits only <c>null</c>; otherwise <c>null</c>.
        /// </summary>
        /// <param name="branches">The branches.</param>
        /// <param name="resolver">Resolves a branch written as a reference.</param>
        /// <returns>The branch as written, so a reference in it is still followed by the walk.</returns>
        static JsonNode? NullableBranch(JsonNode branches, JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers)
        {
            JsonNode? remaining = null;
            var nulls = 0;

            for (var i = 0; i < branches.Size(); i++)
            {
                if (branches.At(i) is not JsonNode branch)
                    return null;

                if (AdmitsOnlyNull(resolver.Follow(branch)))
                {
                    nulls++;
                    continue;
                }

                if (remaining is not null)
                    return null;

                remaining = branch;
            }

            return nulls > 0 ? remaining : null;
        }

        /// <summary>
        /// Determines whether a subschema admits <c>null</c> and nothing else.
        /// </summary>
        /// <remarks>
        /// Recognised whole, the way a condition is: <c>{ "type": "null" }</c>, <c>{ "const": null }</c>
        /// or an <c>enum</c> of nothing but <c>null</c>, with only annotations beside. A branch carrying
        /// anything more is not taken for one, which leaves the union to the meet and loses facts rather
        /// than inventing them.
        /// </remarks>
        /// <param name="node">The subschema, already followed.</param>
        /// <returns><c>true</c> where the only value it admits is a JSON null.</returns>
        static bool AdmitsOnlyNull(JsonNode? node)
        {
            if (node is not JsonObject obj)
                return false;

            var constrained = false;

            foreach (var (keyword, value) in obj)
            {
                switch (keyword)
                {
                    case "type" when ReadType(node) is (JsonType.Null, _):
                    case "type" when value is JsonArray && value.Size() == 1 && value.At(0).Text() == "null":
                    case "const" when value is null:
                    case "enum" when ReadEnum(node) is IReadOnlyList<JsonScalar> domain && OnlyNulls(domain):
                        constrained = true;
                        break;

                    case "$comment":
                    case "title":
                    case "description":
                        break;

                    default:
                        return false;
                }
            }

            return constrained;

            static bool OnlyNulls(IReadOnlyList<JsonScalar> domain)
            {
                foreach (var member in domain)
                    if (member.IsNull == false)
                        return false;

                return true;
            }
        }

        /// <summary>
        /// Widens a rule read from the non-null branch of a nullable union so that it holds of the
        /// null too, or returns <c>null</c> where it cannot.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A claim about the union's own value</b> has to admit the null: a type becomes its
        /// <c>OrNull</c>, a constant and a domain gain <c>null</c> as a member, and a disequality
        /// already holds of a null unless it excluded one. A stored form already admits a null —
        /// it says how the strings are written and nothing about whether one is there — and so does
        /// a claim of what characters a string holds.
        /// </para>
        /// <para>
        /// <b>A claim that something is there</b> does not survive a null at all. A <c>required</c>
        /// child and a <c>not</c>'s property are each true of the object the branch describes and
        /// false of a null standing in its place, where nothing below is present; and so is a
        /// consumer's claim about the union's own value, a geography, which no null is. So those rules
        /// are kept under two more conditions, that the union's value is there and is not null — a
        /// disequality alone holds of an absent path too, which no branch describes. Everything else
        /// below is a claim about a value <em>if there is one</em>, which a null makes vacuous rather
        /// than false.
        /// </para>
        /// </remarks>
        static JsonFactRule? AdmitNull(JsonFactRule rule, JsonDocumentPath path)
        {
            if (rule.Head.Claim is JsonClaim.Present || rule.Head.Claim is JsonClaim.Extension && rule.Head.Path.Equals(path))
                return new JsonFactRule(Extend(Extend(rule.Body, new JsonFact(path, new JsonClaim.Present())), new JsonFact(path, new JsonClaim.NotEqualTo(null))), rule.Head);

            if (rule.Head.Path.Equals(path) == false)
                return rule;

            JsonClaim? widened = rule.Head.Claim switch
            {
                JsonClaim.OfType typed => typed with { OrNull = true },
                JsonClaim.EqualTo { Value.IsNull: true } equal => equal,
                JsonClaim.EqualTo equal => new JsonClaim.OneOf(new[] { equal.Value, JsonScalar.Null }),
                JsonClaim.OneOf domain when JsonClaim.OneOf.Contains(domain.Values, JsonScalar.Null) => domain,
                JsonClaim.OneOf domain => new JsonClaim.OneOf(new List<JsonScalar>(domain.Values) { JsonScalar.Null }),
                JsonClaim.NotEqualTo { Value.IsNull: true } => null,
                JsonClaim.NotEqualTo unequal => unequal,
                JsonClaim.Represents represents => represents,

                // A bound binds a number and holds of a null already, and what characters a string holds binds strings.
                JsonClaim.LowerBound bound => bound,
                JsonClaim.UpperBound bound => bound,
                JsonClaim.Characters characters => characters,
                JsonClaim.Written written => written,
                _ => null,
            };

            return widened is null ? null : new JsonFactRule(rule.Body, new JsonFact(path, widened));
        }

        /// <summary>
        /// Walks <c>if</c>/<c>then</c>/<c>else</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The <c>if</c> has to be understood whole.</b> Its constraints are a conjunction, so
        /// reading a subset of them yields a <em>weaker</em> condition — and a weaker guard would apply
        /// the <c>then</c> branch's facts to documents the schema never promised them for. That is the
        /// one place in this file where being incomplete would be unsound rather than merely lossy, so
        /// a condition carrying anything not understood contributes nothing at all.
        /// </para>
        /// <para>
        /// <b>The <c>else</c> needs a single condition.</b> Its guard is the negation of the
        /// <c>if</c>, and the negation of a conjunction is a disjunction, which has no conjunctive
        /// body. Where the condition is one equality on a property the negation is the property there
        /// and unequal — an absent one satisfies the <c>if</c> — and the branch is usable; otherwise it
        /// is dropped.
        /// </para>
        /// </remarks>
        static void WalkConditional(
            JsonNode node,
            JsonDocumentPath path,
            IReadOnlyList<JsonFact> guard,
            Kinds enclosing,
            IReadOnlyList<JsonNode> beside,
            bool descend,
            List<JsonFactRule> rules,
            JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers,
            HashSet<string> visiting)
        {
            if (node.Get("if") is not JsonNode condition)
                return;

            var atoms = new List<JsonFact>();
            if (TryConditionAtoms(condition, path, resolver, recognisers, atoms) == false)
                return;

            if (node.Get("then") is JsonNode then)
            {
                // A condition that requires a child keeps its presence in the guard, which only an object has,
                // so the branch is walked as of one. A condition on values alone holds of a text in the
                // parent's place, a value claim being vacuous where the child is absent, and the parent's own
                // keywords may prove those values.
                var extended = new List<JsonFact>(guard);
                extended.AddRange(atoms);
                var admitted = atoms.Any(atom => atom.Claim is JsonClaim.Present) ? enclosing & Kinds.Object : enclosing;
                Walk(then, path, extended, admitted, beside, descend, rules, resolver, recognisers, visiting);
            }

            if (node.Get("else") is JsonNode otherwise && atoms.Count == 1 && atoms[0].Claim is JsonClaim.EqualTo equality)
            {
                // Failing it is the property there and something else: where it is absent the condition holds
                // vacuously, and the then branch applies. A property there makes this an object, so the
                // branch is walked as of one.
                var extended = new List<JsonFact>(guard) { new(atoms[0].Path, new JsonClaim.Present()), new(atoms[0].Path, new JsonClaim.NotEqualTo(equality.Value)) };
                Walk(otherwise, path, extended, enclosing & Kinds.Object, beside, descend, rules, resolver, recognisers, visiting);
            }
        }

        /// <summary>
        /// Reads the whole of an <c>if</c> condition as facts a query could establish, or fails.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Understood: <c>properties</c> whose subschemas carry only <c>const</c>, <c>enum</c> or
        /// <c>type</c>, <c>required</c>, and a <c>$ref</c> to such a condition. Anything else — a
        /// <c>pattern</c>, a numeric bound, a nested conditional, a reference to a reference — fails the
        /// whole condition, for the reason <see cref="WalkConditional"/> gives.
        /// </para>
        /// <para>
        /// <b>A reference is read with what stands beside it</b>, here and in a property's subschema:
        /// 2020-12 applies both, and the target alone would be the subset that makes a weaker guard.
        /// Draft 7 drops what stands beside, which leaves the guard stronger than the schema's and so
        /// still sound; and the target must give an atom of its own, so that an <c>else</c> never rests
        /// on an equality Draft 7 drops.
        /// </para>
        /// </remarks>
        /// <param name="condition">The condition.</param>
        /// <param name="path">The path it is asked at.</param>
        /// <param name="resolver">Resolves a reference standing in the way.</param>
        /// <param name="found">Collects the atoms read.</param>
        /// <returns><c>true</c> where every keyword was understood and at least one atom came of it.</returns>
        static bool TryConditionAtoms(JsonNode condition, JsonDocumentPath path, JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers, List<JsonFact> found)
        {
            if (condition is not JsonObject obj)
                return false;

            var before = found.Count;

            foreach (var (keyword, value) in obj)
            {
                switch (keyword)
                {
                    case "$ref" when resolver.Resolve(condition, out _) is JsonNode target && Text(target, "$ref") is null:
                        if (TryConditionAtoms(target, path, resolver, recognisers, found) == false)
                            return false;

                        break;

                    case "properties" when value is JsonObject properties:
                        foreach (var (name, subschema) in properties)
                        {
                            if (subschema is null)
                                return false;

                            if (TryPropertyCondition(subschema, path.Property(name), resolver, recognisers, found) == false)
                                return false;
                        }

                        break;

                    case "required" when value is JsonArray:
                        for (var i = 0; i < value.Size(); i++)
                            if (value.At(i).Text() is string name)
                                found.Add(new JsonFact(path.Property(name), new JsonClaim.Present()));
                            else
                                return false;

                        break;

                    // Carried by every schema and constraining nothing.
                    case "$comment":
                    case "title":
                    case "description":
                        break;

                    default:
                        return false;
                }
            }

            return found.Count > before;
        }

        /// <summary>
        /// Reads the whole of one property subschema inside a condition, or fails.
        /// </summary>
        /// <param name="subschema">The subschema constraining the property.</param>
        /// <param name="path">The path the property is at.</param>
        /// <param name="resolver">Resolves a reference standing in the way.</param>
        /// <param name="found">Collects the atoms read.</param>
        /// <returns><c>true</c> where every keyword was understood and at least one atom came of it.</returns>
        static bool TryPropertyCondition(JsonNode subschema, JsonDocumentPath path, JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers, List<JsonFact> found)
        {
            if (subschema is not JsonObject obj)
                return false;

            var before = found.Count;

            foreach (var (keyword, value) in obj)
            {
                switch (keyword)
                {
                    case "$ref" when resolver.Resolve(subschema, out _) is JsonNode target && Text(target, "$ref") is null:
                        if (TryPropertyCondition(target, path, resolver, recognisers, found) == false)
                            return false;

                        break;

                    // A null here is the JSON null the const names, the member being there.
                    case "const" when TryLiteral(value, out var constant):
                        found.Add(new JsonFact(path, new JsonClaim.EqualTo(constant)));
                        break;

                    case "enum" when ReadEnum(subschema) is IReadOnlyList<JsonScalar> domain:
                        found.Add(new JsonFact(path, new JsonClaim.OneOf(domain)));
                        break;

                    case "type" when ReadType(subschema) is var (type, orNull):
                        found.Add(new JsonFact(path, new JsonClaim.OfType(type, orNull)));
                        break;

                    case "$comment":
                    case "title":
                    case "description":
                        break;

                    default:
                        return false;
                }
            }

            return found.Count > before;
        }

        /// <summary>
        /// Returns the property that says which branch a document is in, or <c>null</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Two ways a schema says it, and real documents use both. A branch may pin the property with
        /// a <c>const</c> of its own, which is plain JSON Schema and needs no OpenAPI. Or an OpenAPI
        /// <c>discriminator</c> names the property and a <c>mapping</c> says which value selects which
        /// branch — which is how a generated document writes it, the branches being bare <c>$ref</c>s
        /// that repeat nothing.
        /// </para>
        /// <para>
        /// <b>The second leans on the discriminator being a declaration.</b> Where a branch carries a
        /// <c>const</c>, proving the property refutes every other branch and <c>oneOf</c> does the rest.
        /// A mapping proves nothing that way — validation alone could not tell the branches apart — so
        /// what licenses it is that the author said so, which is the same footing the whole schema is
        /// trusted on.
        /// </para>
        /// <para>
        /// Either way no two branches may be selected by the same value: branches a discriminator
        /// cannot tell apart are not discriminated.
        /// </para>
        /// </remarks>
        static string? FindDiscriminator(JsonNode branches, JsonNode parent, JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers)
        {
            if (parent.Get("discriminator")?.Get("propertyName") is JsonNode named && named.Text() is not null)
                return Pins(branches, parent, named.Text(), resolver, recognisers) ? named.Text() : null;

            var first = resolver.Follow(branches.At(0));
            if (first?.Get("properties") is not JsonNode properties || properties is not JsonObject)
                return null;

            foreach (var (name, _) in (JsonObject)properties)
                if (Pins(branches, parent, name, resolver, recognisers))
                    return name;

            return null;
        }

        /// <summary>
        /// Determines whether one property selects a different branch for each of them.
        /// </summary>
        /// <param name="branches">The branches.</param>
        /// <param name="parent">The node carrying them, and any discriminator.</param>
        /// <param name="name">The candidate property.</param>
        /// <param name="resolver">Resolves a branch written as a reference.</param>
        /// <returns><c>true</c> where every branch is selected, and no two by the same value.</returns>
        static bool Pins(JsonNode branches, JsonNode parent, string name, JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers)
        {
            var seen = new List<JsonScalar>();

            for (var i = 0; i < branches.Size(); i++)
            {
                if (branches.At(i) is not JsonNode branch)
                    return false;

                if (DiscriminatorValue(branch, parent, name, resolver, recognisers) is not JsonScalar value || JsonClaim.OneOf.Contains(seen, value))
                    return false;

                seen.Add(value);
            }

            return true;
        }

        /// <summary>
        /// Returns the value of <paramref name="name"/> that selects this branch, or <c>null</c>.
        /// </summary>
        /// <remarks>
        /// The branch's own <c>const</c> first, and an OpenAPI mapping second. A mapping entry names
        /// its target either as a reference or as the bare schema name, and both spellings are in use;
        /// where no entry names this branch, OpenAPI's implicit rule applies and the value is the
        /// schema's own name — the last segment of the reference.
        /// </remarks>
        static JsonScalar? DiscriminatorValue(JsonNode branch, JsonNode parent, string name, JsonSchemaResolver resolver, JsonSchemaRecognisers recognisers)
        {
            if (resolver.Follow(branch)?.Get("properties")?.Get(name) is JsonNode declared &&
                resolver.Follow(declared)?.Get("const") is JsonNode constant &&
                TryLiteral(constant, out var value) && value.IsNull == false)
                return value;

            if (parent.Get("discriminator") is not JsonNode discriminator ||
                discriminator.Get("propertyName")?.Text() != name ||
                Text(branch, "$ref") is not string reference)
                return null;

            if (discriminator.Get("mapping") is JsonObject mapping)
            {
                foreach (var (selector, named) in mapping)
                {
                    var target = named.Text();

                    if (target == reference || target == LastSegment(reference))
                        return selector;
                }
            }

            return LastSegment(reference);
        }

        /// <summary>
        /// The schema name a reference ends in, which OpenAPI uses when no mapping names a branch.
        /// </summary>
        /// <param name="reference">The reference.</param>
        /// <returns>The last segment, or the whole of it where there is no separator.</returns>
        static string LastSegment(string reference)
        {
            var slash = reference.LastIndexOf('/');
            return slash < 0 ? reference : reference.Substring(slash + 1);
        }

        /// <summary>
        /// Reads a <c>type</c>, and whether a null is admitted beside it.
        /// </summary>
        /// <param name="node">The schema node.</param>
        /// <returns>The type and whether a null is admitted, or <c>null</c> where none is stated or two types are.</returns>
        internal static (JsonType Type, bool OrNull)? ReadType(JsonNode node)
        {
            // OpenAPI 3.0 writes nullability beside the type; 2020-12 writes it inside, as a union with
            // "null". Both are the same statement and neither is an absence of type -- a nullable
            // string is still a string wherever it is not null, which is what a stored form is about
            // and what every comparison here decides on.
            var orNull = node.Get("nullable").Boolean() == true;
            var type = node.Get("type");

            if (type is not null && type is JsonArray)
            {
                string? single = null;

                for (var i = 0; i < type.Size(); i++)
                {
                    var name = type.At(i)?.Text();

                    if (name == "null")
                    {
                        orNull = true;
                        continue;
                    }

                    // Two types beside each other state only what both agree on: the wider, where
                    // one lies beneath the other -- `["integer", "number"]` is a number -- and
                    // otherwise nothing.
                    if (single is not null)
                    {
                        if (Parse(single) is not JsonType held || Parse(name ?? "") is not JsonType next)
                            return null;

                        if (next.IsA(held))
                            continue;

                        if (held.IsA(next) == false)
                            return null;
                    }

                    single = name;
                }

                return single is null ? null : Parse(single) is JsonType parsed ? (parsed, orNull) : null;
            }

            if (type is null || type.Text() is null)
                return null;

            return Parse(type.Text()!) is JsonType only ? (only, orNull) : null;
        }

        static JsonType? Parse(string name) => name switch
        {
            "string" => JsonType.String,
            "integer" => JsonType.Integer,
            "number" => JsonType.Number,
            "boolean" => JsonType.Boolean,
            "object" => JsonType.Object,
            "array" => JsonType.Array,
            "null" => JsonType.Null,
            _ => null,
        };

        /// <summary>
        /// Reads <c>minimum</c>, <c>maximum</c> and their exclusive forms as bounds.
        /// </summary>
        /// <remarks>
        /// <c>exclusiveMinimum</c> is a number of its own from 2019-09, and before that a flag making
        /// <c>minimum</c> exclusive; OpenAPI 3.0 writes the flag and 3.1 the number. Both are read, and
        /// where both a <c>minimum</c> and a numeric <c>exclusiveMinimum</c> are given, both are bounds and
        /// the stricter is what binds. A bound no decimal holds is not read.
        /// </remarks>
        /// <param name="node">The schema node.</param>
        /// <returns>The bounds, which may be none.</returns>
        internal static IEnumerable<JsonClaim> ReadBounds(JsonNode node)
        {
            if (Number(node, "minimum") is decimal minimum)
                yield return new JsonClaim.LowerBound(minimum, node.Get("exclusiveMinimum").Boolean() == true);

            if (Number(node, "exclusiveMinimum") is decimal above)
                yield return new JsonClaim.LowerBound(above, Exclusive: true);

            if (Number(node, "maximum") is decimal maximum)
                yield return new JsonClaim.UpperBound(maximum, node.Get("exclusiveMaximum").Boolean() == true);

            if (Number(node, "exclusiveMaximum") is decimal below)
                yield return new JsonClaim.UpperBound(below, Exclusive: true);

            static decimal? Number(JsonNode node, string keyword) =>
                node.TryMember(keyword, out var member) && member is JsonValue && TryLiteral(member, out var value) && value.ToClrValue() is decimal number
                    ? number
                    : null;
        }

        /// <summary>
        /// Reads <c>required</c> as the names it lists.
        /// </summary>
        /// <remarks>
        /// The one reading of the keyword, which the walk and a consumer's recogniser share: a name that is not a string
        /// is no name, and anything but an array lists none.
        /// </remarks>
        /// <param name="node">The schema node.</param>
        /// <returns>The names, which may be none.</returns>
        internal static IReadOnlyList<string> ReadRequired(JsonNode node)
        {
            if (node.Get("required") is not JsonArray required)
                return Array.Empty<string>();

            var names = new List<string>(required.Count);
            for (var i = 0; i < required.Count; i++)
                if (required.At(i).Text() is string name)
                    names.Add(name);

            return names;
        }

        /// <summary>
        /// Reads the one value a subschema admits, written as a <c>const</c> or as an <c>enum</c> of one member.
        /// </summary>
        /// <remarks>
        /// The two say the same thing, and a schema in draft-07 has only the second. Read by the readers the walk reads
        /// each keyword with, so a consumer's recogniser reads a constant as the walk states it.
        /// </remarks>
        /// <param name="node">The schema node.</param>
        /// <param name="value">The value.</param>
        /// <returns><c>true</c> where the subschema admits one value and it is a scalar.</returns>
        internal static bool TryReadConstant(JsonNode node, out JsonScalar value)
        {
            if (node.TryMember("const", out var constant))
                return TryLiteral(constant, out value);

            if (ReadEnum(node) is { Count: 1 } domain)
            {
                value = domain[0];
                return true;
            }

            value = JsonScalar.Null;
            return false;
        }

        /// <summary>
        /// Reads an <c>enum</c> as a domain of scalars.
        /// </summary>
        /// <remarks>
        /// All or nothing: a domain carrying an object or an array is one nothing here can compare
        /// against, and half of it would be a claim the schema did not make.
        /// </remarks>
        /// <param name="node">The schema node.</param>
        /// <returns>The domain, or <c>null</c>.</returns>
        static IReadOnlyList<JsonScalar>? ReadEnum(JsonNode node)
        {
            if (node.Get("enum") is not JsonNode domain || domain is not JsonArray || domain.Size() == 0)
                return null;

            var values = new List<JsonScalar>(domain.Size());

            for (var i = 0; i < domain.Size(); i++)
            {
                if (TryLiteral(domain.At(i), out var value) == false)
                    return null;

                values.Add(value);
            }

            return values;
        }

        /// <summary>
        /// Reads a keyword whose value is a string.
        /// </summary>
        /// <param name="node">The schema node.</param>
        /// <param name="keyword">The keyword.</param>
        /// <returns>The text, or <c>null</c> where the keyword is absent or is not a string.</returns>
        static string? Text(JsonNode node, string keyword) => node.Get(keyword).Text();

        /// <summary>
        /// Reads a JSON literal as the scalar a claim holds.
        /// </summary>
        /// <remarks>
        /// <c>null</c> is the JSON null: a caller asks only of a member it knows is there, which is
        /// how a JSON null and a missing member are told apart. A number is read from its text as an
        /// exact <see cref="decimal"/> wherever one can hold it — a schema's <c>1.5</c> is then the
        /// <c>1.5</c> a query writes, and an integer too large for a <see cref="long"/> is not wrapped
        /// into another number — and as a <see cref="double"/> only beyond a decimal's range. A literal
        /// built in code reads as the same literal parsed.
        /// </remarks>
        static bool TryLiteral(JsonNode? node, out JsonScalar value)
        {
            value = JsonScalar.Null;

            if (node is null)
                return true;

            if (node is not JsonValue literal)
                return false;

            // A parsed literal is its text. One built in code holds the CLR value it was given and converts to that
            // type alone -- an int maximum is no decimal, a Guid const no string -- so it is written out and read
            // back, as the same literal parsed.
            var text = literal.TryGetValue<JsonElement>(out var parsed) ? parsed : JsonSerializer.SerializeToElement(literal);

            switch (text.ValueKind)
            {
                case JsonValueKind.String:
                    value = text.GetString()!;
                    return true;
                case JsonValueKind.True:
                    value = true;
                    return true;
                case JsonValueKind.False:
                    value = false;
                    return true;
                case JsonValueKind.Number when text.TryGetDecimal(out var exact):
                    value = exact;
                    return true;
                case JsonValueKind.Number:
                    value = text.GetDouble();
                    return true;
                default:
                    return false;
            }
        }

    }

}
