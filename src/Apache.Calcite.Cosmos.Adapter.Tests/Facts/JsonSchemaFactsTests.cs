using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Facts;

using FluentAssertions;
using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts
{

    /// <summary>
    /// A declared schema, compiled to rules, asked the questions a rewrite asks.
    /// </summary>
    /// <remarks>
    /// The shape that makes this worth having: one container holding two kinds of document,
    /// discriminated by a property, where only one kind carries the path a fact is declared for. A
    /// fact about that path is unusable until the query has proven which kind it is filtering.
    /// </remarks>
    public class JsonSchemaFactsTests
    {

        static readonly JsonDocumentPath Type = JsonDocumentPath.Root.Property("type");
        static readonly JsonDocumentPath Data = JsonDocumentPath.Root.Property("data");
        static readonly JsonDocumentPath ParkId = Data.Property("parkId");
        static readonly JsonDocumentPath At = Data.Property("at");

        static IReadOnlyList<JsonFactRule> Read(string json) =>
            CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(json));

        /// <summary>The facts a schema states, assembled into the theory a container would ask.</summary>
        static JsonFactTheory Compile(string json) => new(Read(json));

        // -- A declared geography ---------------------------------------------------------------

        static readonly JsonDocumentPath Location = JsonDocumentPath.Root.Property("location");

        static JsonFactSet Facts(string json) => Compile(json).Derive(null);

        /// <summary>
        /// A location's subschema pinning a point with bounded ordinates, required by its parent.
        /// </summary>
        const string RequiredPoint = """
            { "type": "object",
              "required": ["location"],
              "properties": { "location": { "type": "object", "required": ["type", "coordinates"],
                "properties": {
                  "type": { "const": "Point" },
                  "coordinates": { "type": "array", "minItems": 2, "maxItems": 3,
                    "prefixItems": [ { "type": "number", "minimum": -180, "maximum": 180 },
                                     { "type": "number", "minimum": -90, "maximum": 90 } ] } } } } }
            """;

        /// <summary>
        /// The same subschema, the location not required.
        /// </summary>
        const string OptionalPoint = """
            { "type": "object",
              "properties": { "location": { "type": "object", "required": ["type", "coordinates"],
                "properties": {
                  "type": { "const": "Point" },
                  "coordinates": { "type": "array", "minItems": 2, "maxItems": 3,
                    "prefixItems": [ { "type": "number", "minimum": -180, "maximum": 180 },
                                     { "type": "number", "minimum": -90, "maximum": 90 } ] } } } } }
            """;

        /// <summary>
        /// <c>Point</c> schema with bounded ordinates beside an object type, at a path its parent requires, declares that
        /// the path holds a geography.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The one claim here JSON's own cannot state: measured against an account,
        /// <c>{"type":"Point","coordinates":[999,999]}</c> validates against every GeoJSON subschema anyone could write
        /// and the service still answers undefined for a distance over it. So it is read off the subschema's structure,
        /// the container's word, believed, as every claim here is.
        /// </para>
        /// <para>
        /// What it buys is <c>CosmosServiceOrder</c>'s distance reading: a distance over such a path is
        /// neither null nor undefined, so the <c>ORDER BY</c> reaches the service under Calcite's
        /// default placement rather than only under <c>LOW</c>.
        /// </para>
        /// </remarks>
        [Fact]
        public void ASchemaPinningAPointDeclaresAGeography()
        {
            Facts(RequiredPoint).IsAlwaysGeography(Location).Should().BeTrue();
        }

        /// <remarks>
        /// An object type alone is the claim that is <em>not</em> enough, and the distinction is the
        /// whole point: an object that is not a shape is a perfectly good object, and a distance over
        /// it is undefined at the service.
        /// </remarks>
        [Fact]
        public void AnObjectTypeAloneDeclaresNoGeography()
        {
            Facts("""
            { "type": "object",
              "required": ["location"],
              "properties": { "location": { "type": "object" } } }
            """)
                .IsAlwaysGeography(Location).Should().BeFalse();
        }

        /// <remarks>
        /// A format beside a scalar type constrains nothing this can use, and reading it anyway would
        /// claim of a string that the service can measure it — the same shape as a pattern written
        /// beside no declared type.
        /// </remarks>
        [Fact]
        public void ASchemaLeavingTheCoordinatesUnboundedDeclaresNone()
        {
            Facts("""
            { "type": "object",
              "properties": { "location": { "type": "object", "required": ["type"], "properties": { "type": { "const": "Point" } } } } }
            """)
                .IsAlwaysGeography(Location).Should().BeFalse();
        }

        /// <summary>
        /// A declared geography is there where its parent requires it, and an object because its subschema says so.
        /// </summary>
        /// <remarks>
        /// Each from the keyword that says it, read by the schema reader: <c>required</c> for the presence and
        /// <c>"type": "object"</c> for the type. The geography adds neither.
        /// </remarks>
        [Fact]
        public void ADeclaredGeographyIsPresentWhereRequiredAndAnObject()
        {
            var facts = Facts(RequiredPoint);

            facts.Knows(new JsonFact(Location, new JsonClaim.Present())).Should().BeTrue();
            facts.Knows(new JsonFact(Location, new JsonClaim.OfType(JsonType.Object))).Should().BeTrue();
            facts.HasOneScalarType(Location).Should().BeFalse("a shape is not a scalar");
        }

        /// <summary>
        /// A geography says what the value is where there is one, and nothing of whether there is: not required, the
        /// location may be absent, and is no geography in every document.
        /// </summary>
        /// <remarks>
        /// The claim used to carry a presence of its own, on the ground that no geography is absent; but a document
        /// without the property conforms to a schema that does not require it, and its distance arrives undefined,
        /// which the service sorts first and Calcite's default placement last. So an optional location's distance was
        /// sorted at the service under <c>NullCollation.HIGH</c>, and under a <c>LIMIT</c> the document lacking one
        /// displaced a located row.
        /// </remarks>
        [Fact]
        public void AnOptionalGeographyIsNotThereInEveryDocument()
        {
            var facts = Facts(OptionalPoint);

            facts.Knows(new JsonFact(Location, new CosmosGeography())).Should().BeTrue("the value, where there is one, is a point");
            facts.Knows(new JsonFact(Location, new JsonClaim.Present())).Should().BeFalse("nothing requires it");
            facts.IsAlwaysGeography(Location).Should().BeFalse();
        }

        /// <summary>
        /// A nullable union of a point and a null keeps the geography only where the value is there and is not null.
        /// </summary>
        [Fact]
        public void ANullablePointIsAGeographyOnlyWhereItIsNotNull()
        {
            var facts = Compile("""
            { "type": "object",
              "required": ["location"],
              "properties": { "location": { "anyOf": [ { "type": "null" }, { "type": "object", "required": ["type", "coordinates"],
                "properties": {
                  "type": { "const": "Point" },
                  "coordinates": { "type": "array", "minItems": 2, "maxItems": 3,
                    "prefixItems": [ { "type": "number", "minimum": -180, "maximum": 180 },
                                     { "type": "number", "minimum": -90, "maximum": 90 } ] } } } ] } } }
            """);

            facts.Derive(null).IsAlwaysGeography(Location).Should().BeFalse("a null is no geography");
            facts.Derive(new[] { new JsonFact(Location, new JsonClaim.NotEqualTo(JsonScalar.Null)) }).IsAlwaysGeography(Location).Should().BeTrue();
        }

        /// <summary>
        /// A subschema that does not say its value is an object proves no geography: <c>properties</c> and
        /// <c>required</c> are vacuous for anything else, so a string conforms to it.
        /// </summary>
        [Fact]
        public void APointSchemaWithoutAnObjectTypeDeclaresNone()
        {
            Facts("""
            { "type": "object",
              "required": ["location"],
              "properties": { "location": { "required": ["type", "coordinates"],
                "properties": {
                  "type": { "const": "Point" },
                  "coordinates": { "type": "array", "minItems": 2, "maxItems": 3,
                    "prefixItems": [ { "type": "number", "minimum": -180, "maximum": 180 },
                                     { "type": "number", "minimum": -90, "maximum": 90 } ] } } } } }
            """)
                .IsAlwaysGeography(Location).Should().BeFalse();
        }

        static JsonFact Equals(JsonDocumentPath path, JsonScalar value) => new(path, new JsonClaim.EqualTo(value));

        /// <summary>
        /// What a query's equality establishes: the value, and that the path is there, which every row a comparison
        /// keeps has. A discriminator's value selects a branch only where the discriminator is there.
        /// </summary>
        static JsonFact[] Proved(JsonDocumentPath path, JsonScalar value) => new[] { Equals(path, value), new JsonFact(path, new JsonClaim.Present()) };

        const string Parks = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$defs": {
            "uuidLower": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" }
          },
          "oneOf": [
            {
              "type": "object",
              "required": ["type"],
              "properties": {
                "type": { "const": "Park" },
                "data": { "type": "object", "required": ["id"], "properties": { "id": { "$ref": "#/$defs/uuidLower" } } }
              }
            },
            {
              "type": "object",
              "required": ["type"],
              "properties": {
                "type": { "const": "ParkMap" },
                "data": {
                  "type": "object",
                  "required": ["parkId"],
                  "properties": {
                    "parkId": { "$ref": "#/$defs/uuidLower" },
                    "at": { "type": "string", "format": "date-time",
                            "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$" }
                  }
                }
              }
            }
          ],
          "x-cosmos-note": "an unknown keyword is ignored, not refused"
        }
        """;

        [Fact]
        public void AFactUnderADiscriminatorNeedsTheDiscriminatorProven()
        {
            var theory = Compile(Parks);

            theory.Derive(null).RepresentationOf(ParkId).Should().BeNull(
                "a Park does not carry parkId at all, so nothing about it is known unconditionally");

            theory.Derive(Proved(Type, "Park")).RepresentationOf(ParkId).Should().BeNull();

            theory.Derive(Proved(Type, "ParkMap")).RepresentationOf(ParkId)
                .Should().Be(CosmosUuidForms.CanonicalLower,
                    "the discriminator selects the branch, and the branch is where the pattern was declared");
        }

        [Fact]
        public void AReferenceIsFollowedToWhereThePatternIsDeclared()
        {
            // The pattern is not in the branch; it is in $defs, reached through a $ref.
            Compile(Parks).Derive(Proved(Type, "ParkMap")).RepresentationOf(ParkId)
                .Should().Be(CosmosUuidForms.CanonicalLower);
        }

        [Fact]
        public void RequiredIsRead_AndIsAboutTheChild()
        {
            var derived = Compile(Parks).Derive(Proved(Type, "ParkMap"));

            derived.Knows(new JsonFact(ParkId, new JsonClaim.Present())).Should().BeFalse(
                "required constrains an object and says nothing where there is no object, so a nested one waits on its parent");

            Compile(Parks)
                .Derive(Proved(Type, "ParkMap").Append(new JsonFact(Data, new JsonClaim.Present())))
                .Knows(new JsonFact(ParkId, new JsonClaim.Present())).Should().BeTrue("and holds once the parent is known to be there");
            derived.Knows(new JsonFact(Type, new JsonClaim.Present())).Should().BeTrue();
            derived.Knows(new JsonFact(At, new JsonClaim.Present())).Should().BeFalse(
                "properties says what a value is, not that there is one; only required says that");

            Compile(Parks).Derive(Proved(Type, "Park"))
                .Knows(new JsonFact(ParkId, new JsonClaim.Present())).Should().BeFalse();
        }

        /// <summary>
        /// A date at one fixed shape and a canonical UUID both preserve order, each on its own
        /// argument about the stored alphabet.
        /// </summary>
        /// <remarks>
        /// The UUID half was the other way round until CALCITE-7716 made the engine's comparison
        /// unsigned in 1.43; <c>CalciteUuidOrderingMeasurementTests</c> is what says it is so, and
        /// <see cref="CosmosUuidForms.CanonicalLower"/> records what the claim now rests on.
        /// That the two bits remain independent is shown by the forms that still separate on them —
        /// an unpadded integer, and an instant at mixed precision.
        /// </remarks>
        [Fact]
        public void ADateAtOneFixedShapeAndACanonicalUuidBothPreserveOrder()
        {
            var derived = Compile(Parks).Derive(Proved(Type, "ParkMap"));

            derived.RepresentationOf(At)!.Value.PreservesOrder.Should().BeTrue(
                "one fixed ISO-8601 UTC shape sorts lexically the way it sorts chronologically");

            derived.RepresentationOf(ParkId)!.Value.PreservesOrder.Should().BeTrue(
                "a canonical lowercase spelling draws from 0-9a-f alone, over which ordinal text order is the unsigned 128-bit order the engine compares in");

            derived.RepresentationOf(ParkId)!.Value.PreservesEquality.Should().BeTrue();

            CosmosNumericForms.IntegerUnpadded.PreservesEquality.Should().BeTrue();
            CosmosNumericForms.IntegerUnpadded.PreservesOrder.Should().BeFalse(
                "'9' sorts after '42', so the two properties are still carried separately");
        }

        /// <summary>
        /// A confined UUID and a plain one are recognised as different forms, and under the unsigned
        /// comparison both preserve order.
        /// </summary>
        /// <remarks>
        /// The confined row is kept because it is what survives <c>calcite.uuid.unsigned.comparison</c>
        /// being turned off — see <see cref="CosmosUuidForms.CanonicalLowerSortable"/>. Which
        /// pattern yields which form is therefore still worth pinning, even where the licence is now
        /// the same.
        /// </remarks>
        [Fact]
        public void AFirstDigitConfinedUuidAndAPlainOneAreDistinctFormsAndBothSort()
        {
            const string Sortable = """
            { "type": "object", "properties": {
                "v7": { "type": "string", "pattern": "^[0-7][0-9a-f]{7}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" },
                "v4": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" },
                "loose": { "type": "string", "pattern": "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$" }
            } }
            """;

            var derived = Compile(Sortable).Derive(null);

            derived.RepresentationOf(JsonDocumentPath.Root.Property("v7")).Should().Be(CosmosUuidForms.CanonicalLowerSortable);
            derived.RepresentationOf(JsonDocumentPath.Root.Property("v4")).Should().Be(CosmosUuidForms.CanonicalLower);

            CosmosUuidForms.CanonicalLowerSortable.PreservesOrder.Should().BeTrue("the confinement licenses the order under either comparison");
            CosmosUuidForms.CanonicalLower.PreservesOrder.Should().BeTrue("and the unsigned comparison licenses it without one");

            derived.RepresentationOf(JsonDocumentPath.Root.Property("loose")).Should().BeNull(
                "a case-insensitive class is a different language and gets no entry, which is the whole point of recognising rather than probing");
        }

        /// <summary>
        /// Uppercase is as canonical as lowercase, and the two differ only in what a comparison has to
        /// render its literal into.
        /// </summary>
        /// <summary>
        /// The keywords that bear on a stored form, in combination.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Written as a table because the interactions are the whole difficulty and each was got wrong
        /// once. A <c>pattern</c> constrains a string and is vacuous for anything else, so it says
        /// nothing without a type. A <c>format</c> is an annotation and says nothing at all. Two types
        /// beside each other state only what both agree on. And a nullable string is still a string
        /// wherever it is not null, which is a weaker claim rather than no claim.
        /// </para>
        /// <para>
        /// The two type columns are the point of the nullability axis: a consumer that does not care
        /// whether a null is there asks the weaker question and gets an answer, while one that does
        /// care is not told something the schema did not say.
        /// </para>
        /// </remarks>
        [Fact]
        public void TheKeywordsThatBearOnAStoredFormInCombination()
        {
            const string Uuid = "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";
            const string Loose = "^[0-9a-fA-F]{8}-.*$";

            var lower = CosmosUuidForms.CanonicalLower;

            //     the subschema for $.v                                  form    string  string-or-null
            var cases = new (string Subschema, CosmosRepresentation? Form, bool Strict, bool OrNull)[]
            {
                ("{}",                                                    null,   false,  false),
                ("{ 'type': 'string' }",                                  null,   true,   true),
                ("{ 'type': 'string', 'pattern': 'P' }",                  lower,  true,   true),
                ("{ 'pattern': 'P' }",                                    null,   false,  false),
                ("{ 'format': 'uuid' }",                                  null,   false,  false),
                ("{ 'format': 'uuid', 'pattern': 'P' }",                  null,   false,  false),
                ("{ 'type': 'string', 'format': 'uuid' }",                null,   true,   true),
                ("{ 'type': 'string', 'format': 'uuid', 'pattern': 'P' }", lower, true,   true),

                // Nullable, both spellings. A weaker type claim, and the form survives: a null is not
                // a string and so is not a counterexample to how the strings are written.
                ("{ 'type': ['string','null'], 'pattern': 'P' }",         lower,  false,  true),
                ("{ 'type': 'string', 'nullable': true, 'pattern': 'P' }", lower, false,  true),
                ("{ 'type': ['null','string'] }",                         null,   false,  true),
                ("{ 'type': 'string', 'nullable': false, 'pattern': 'P' }", lower, true,  true),

                // And the third spelling, as a union with a branch admitting only null. The same
                // statement as the two above, so the same answer; #172.
                ("{ 'anyOf': [ { 'type': 'null' }, { 'type': 'string', 'pattern': 'P' } ] }", lower, false, true),
                ("{ 'oneOf': [ { 'type': 'string', 'pattern': 'P' }, { 'const': null } ] }",   lower, false, true),
                ("{ 'anyOf': [ { 'enum': [null] }, { 'type': 'string' } ] }",                   null,  false, true),
                ("{ 'anyOf': [ { 'type': ['null'] }, { '$ref': '#/$defs/u' } ] }",              lower, false, true),

                // A third branch is a real union again, and a null branch carrying anything not read
                // is not taken for one; both fall back to the meet. Over a number it is nothing. Over the
                // unread keyword it is the nullable answer after all, found by entailment (#175): a
                // keyword not read can only narrow the branch, which still admits nothing but null.
                ("{ 'anyOf': [ { 'type': 'null' }, { 'type': 'string', 'pattern': 'P' }, { 'type': 'number' } ] }", null, false, false),
                ("{ 'anyOf': [ { 'type': 'null', 'x-other': 1 }, { 'type': 'string', 'pattern': 'P' } ] }",          lower, false, true),

                // Two real types agree on nothing, so neither is stated and the pattern goes with them.
                ("{ 'type': ['string','number'], 'pattern': 'P' }",       null,   false,  false),

                // A type that is not a string, and a pattern that is not one this knows.
                ("{ 'type': 'integer', 'pattern': 'P' }",                 null,   false,  false),
                ("{ 'type': 'string', 'pattern': 'L' }",                  null,   true,   true),
            };

            var v = JsonDocumentPath.Root.Property("v");

            foreach (var (subschema, form, strict, orNull) in cases)
            {
                var json = ("{ '$defs': { 'u': { 'type': 'string', 'pattern': 'P' } }, 'properties': { 'v': " + subschema + " } }")
                    .Replace("'P'", "\"" + Uuid + "\"")
                    .Replace("'L'", "\"" + Loose + "\"")
                    .Replace('\'', '"');

                var derived = Compile(json).Derive(null);

                derived.RepresentationOf(v).Should().Be(form, "form for " + subschema);
                derived.Knows(new JsonFact(v, new JsonClaim.OfType(JsonType.String)))
                    .Should().Be(strict, "strict string for " + subschema);
                derived.Knows(new JsonFact(v, new JsonClaim.OfType(JsonType.String, OrNull: true)))
                    .Should().Be(orNull, "string-or-null for " + subschema);
            }
        }

        /// <summary>
        /// A pattern beside no declared type states nothing, because a pattern constrains a string and
        /// is vacuous for everything else.
        /// </summary>
        /// <remarks>
        /// The same shape as <c>properties</c> being vacuous for an absent path, one level over: a
        /// document storing the number 30 conforms to a bare <c>pattern</c>, and a stored form would
        /// have claimed the value is a string -- which is what deletes the guard admitting non-strings
        /// from a comparison that still has to decide one.
        /// </remarks>
        [Fact]
        public void APatternStatesNothingWithoutADeclaredStringType()
        {
            var reference = JsonDocumentPath.Root.Property("ref");
            const string Uuid = "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";

            Compile("""{ "properties": { "ref": { "pattern": "PATTERN" } } }""".Replace("PATTERN", Uuid))
                .Derive(null).RepresentationOf(reference).Should().BeNull(
                    "a document storing a number conforms to it, and would have been claimed a string");

            Compile("""{ "properties": { "ref": { "type": "string", "pattern": "PATTERN" } } }""".Replace("PATTERN", Uuid))
                .Derive(null).RepresentationOf(reference).Should().Be(CosmosUuidForms.CanonicalLower,
                    "and says it once the type is there to make it say anything");
        }

        /// <summary>
        /// The spellings people actually write, which vary along more axes than the shape does.
        /// </summary>
        /// <remarks>
        /// Each row here was found in a published schema, a validator guide or the uuid package own
        /// documentation. They describe the same handful of languages and are written a dozen ways.
        /// </remarks>
        [Fact]
        public void TheSpellingsInTheWildAreRecognised()
        {
            var lower = CosmosUuidForms.CanonicalLower;
            var upper = CosmosUuidForms.CanonicalUpper;
            var sortable = CosmosUuidForms.CanonicalLowerSortable;

            var recognised = new (string Pattern, CosmosRepresentation? Expected)[]
            {
                // The class written the other way round, which is as common as the first.
                ("^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$", lower),
                ("^[A-F0-9]{8}-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{12}$", upper),

                // Every RFC version nibble, and the ranges of them: the five RFC 4122 defined, the
                // eight RFC 9562 does, and a pair from a writer that generates both.
                ("^[a-f0-9]{8}-[a-f0-9]{4}-1[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$", lower),
                ("^[0-9a-f]{8}-[0-9a-f]{4}-5[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", lower),
                ("^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", lower),
                ("^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", lower),
                ("^[0-9a-f]{8}-[0-9a-f]{4}-[45][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", lower),

                // The variant class written out of order, and written as ranges — one set, four
                // spellings.
                ("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[ba98][0-9a-f]{3}-[0-9a-f]{12}$", lower),
                ("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[8-9a-b][0-9a-f]{3}-[0-9a-f]{12}$", lower),

                // The hex class spelled out rather than ranged.
                ("^[0-9abcdef]{8}-[0-9abcdef]{4}-[0-9abcdef]{4}-[0-9abcdef]{4}-[0-9abcdef]{12}$", lower),

                // The nil-UUID alternation the uuid package documents, which is registered as the
                // plain row rather than the confined one: the nil value's variant nibble is 0 rather
                // than 8-b, so it is on the other side of the sign the confinement argument needs.
                ("(?:^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[a-f0-9]{4}-[a-f0-9]{12}$)|(?:^0{8}-0{4}-0{4}-0{4}-0{12}$)", lower),
                ("(?:^[a-f0-9]{8}-[a-f0-9]{4}-5[a-f0-9]{3}-[a-f0-9]{4}-[a-f0-9]{12}$)|(?:^0{8}-0{4}-0{4}-0{4}-0{12}$)", lower),

                // First digit confined, so the high half keeps its sign and the order is usable.
                ("^[0-7][a-f0-9]{7}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$", sortable),

                // Whitespace, which ECMA-262 matches as itself: a space where a form has none is another
                // language, and a document conforming to it holds no UUID the form spells.
                ("^[0-9a-f]{8} -[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", null),
                ("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12} $", null),

                // And the ones that must stay unrecognised. Case-insensitive throughout, and mixed in
                // the variant nibble alone -- both admit two spellings of one value.
                ("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", null),
                ("^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-4[a-fA-F0-9]{3}-[89abAB][a-fA-F0-9]{3}-[a-fA-F0-9]{12}$", null),
                ("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89abAB][0-9a-f]{3}-[0-9a-f]{12}$", null),

                // Unanchored, which admits a conforming value with anything around it.
                ("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", null),

                // And the range that looks like the set it is not: [8-f] spans 0x38-0x66, so it
                // admits A-F beside a-f and punctuation between them.
                ("^[8-f][0-9a-f]{7}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", null),
            };

            foreach (var (pattern, expected) in recognised)
                CosmosStoredForms.Recognise(pattern).Should().Be(expected, "for " + pattern);
        }

        /// <summary>
        /// The temporal shapes, across every axis a fixed spelling can vary along.
        /// </summary>
        /// <remarks>
        /// Each row is a language whose every field is the same width in every value, which is the
        /// whole of what makes its lexical order chronological. The shape itself does not matter —
        /// which is why they are generated rather than chosen between.
        /// </remarks>
        [Fact]
        public void EveryFixedTemporalShapeIsRecognisedAndSortable()
        {
            foreach (var pattern in new[]
            {
                // Every fraction width, including the nine digits a Java or Go writer produces and the
                // seven the round-trip format specifier does.
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{1}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{6}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{7}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{9}Z$",

                // The zero offset written out, and no zone at all.
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\+00:00$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}\+00:00$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}$",

                // The basic format, and minute precision.
                @"^[0-9]{8}T[0-9]{6}Z$",
                @"^[0-9]{8}T[0-9]{6}\.[0-9]{3}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}$",

                // Calendar and clock shapes that store only part of an instant.
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}$",
                @"^[0-9]{8}$",
                @"^[0-9]{4}-[0-9]{2}$",
                @"^[0-9]{2}:[0-9]{2}:[0-9]{2}$",
                @"^[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}$",
                @"^[0-9]{2}:[0-9]{2}$",

                // The same languages written the other common way: \d for the class, and the run
                // spelled out rather than counted.
                @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$",
                @"^\d\d\d\d-\d\d-\d\dT\d\d:\d\d:\d\d\.\d\d\dZ$",
                @"^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$",
            })
            {
                var recognised = CosmosStoredForms.Recognise(pattern);

                recognised.Should().NotBeNull("for " + pattern);
                recognised!.Value.PreservesOrder.Should().BeTrue("a fixed width sorts chronologically, for " + pattern);
                recognised.Value.PreservesEquality.Should().BeTrue("and has one spelling per value, for " + pattern);
            }
        }

        /// <summary>
        /// The shapes that vary, which are the ones the ordering argument fails for.
        /// </summary>
        /// <remarks>
        /// Each admits two widths for one path, and the wider sorts below the narrower wherever the
        /// character that follows the fraction outranks <c>'.'</c>. The .NET SDK's default serializer
        /// writes the first of these, which is why it is the common case rather than the exotic one.
        /// </remarks>
        [Fact]
        public void AShapeThatVariesIsNotRecognised()
        {
            foreach (var pattern in new[]
            {
                // An optional fraction, and a fraction of a range of widths -- the SDK's own output.
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{1,7}Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]+Z$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]*Z$",

                // An offset that is not pinned to zero, which orders two instants by their local
                // clocks rather than by when they happened.
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}[+-][0-9]{2}:[0-9]{2}$",
                @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(Z|\+00:00)$",

                // Unanchored, which admits a conforming value with anything around it.
                @"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z",
            })
                CosmosStoredForms.Recognise(pattern).Should().BeNull("for " + pattern);
        }

        /// <summary>
        /// A space-separated instant is not recognised, and a space is no longer read away.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <c>2024-01-15 12:30:00Z</c> is as fixed as its <c>T</c> spelling and would sort exactly as
        /// well — Python's <c>isoformat(sep=' ')</c> and a good many SQL exports write it. Whitespace was
        /// once stripped before a pattern was matched against the forms' spellings, which made the pattern
        /// indistinguishable from one with no separator at all; a space is a character in unextended
        /// ECMA-262, the dialect JSON Schema specifies, and the reader of a pattern reads it as one. What
        /// is left is defining the form, which no table does yet: unrecognised is the safe direction, the
        /// comparison staying in process.
        /// </para>
        /// </remarks>
        [Fact]
        public void ASpaceSeparatedInstantIsNotYetRecognised()
        {
            CosmosStoredForms.Recognise(@"^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}Z$")
                .Should().BeNull("no form is registered with a space for its separator");
            CosmosStoredForms.Recognise(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2} Z$")
                .Should().BeNull("a space beside a form's spelling is another language");
            CosmosStoredForms.Recognise(@"^[0-9]{5} $")
                .Should().BeNull("and a fixed width with one after it is no fixed width of digits");
        }

        /// <summary>
        /// Each form writes a literal in its own spelling, and refuses a value it cannot hold.
        /// </summary>
        [Fact]
        public void EachTemporalFormWritesItsOwnSpelling()
        {
            var value = new System.DateTime(2024, 1, 15, 12, 30, 0, System.DateTimeKind.Utc);

            string? Render(string pattern) =>
                CosmosStoredForms.RenderDateTime(CosmosStoredForms.Recognise(pattern)!.Value, value);

            Render(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$").Should().Be("2024-01-15T12:30:00Z");
            Render(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{7}Z$").Should().Be("2024-01-15T12:30:00.0000000Z");
            Render(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{9}Z$").Should().Be("2024-01-15T12:30:00.000000000Z",
                "nine digits is seven padded, which holds every value a DateTime carries");
            Render(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\+00:00$").Should().Be("2024-01-15T12:30:00+00:00");
            Render(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}$").Should().Be("2024-01-15T12:30:00");
            Render(@"^[0-9]{8}T[0-9]{6}Z$").Should().Be("20240115T123000Z");
            Render(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}Z$").Should().Be("2024-01-15T12:30Z");

            // Values that do not land on the form are refused rather than truncated.
            Render(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}$").Should().BeNull("the value carries a time of day");
            Render(@"^[0-9]{4}-[0-9]{2}$").Should().BeNull("and a day the year-month form does not store");

            // A clock with no date holds no instant at all, so nothing is written into one -- while it
            // is still recognised, which is what licenses a sort over it.
            Render(@"^[0-9]{2}:[0-9]{2}:[0-9]{2}$").Should().BeNull("writing an instant here would drop the date");

            var midnight = new System.DateTime(2024, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);
            CosmosStoredForms.RenderDateTime(CosmosStoredForms.Recognise(@"^[0-9]{4}-[0-9]{2}$")!.Value, midnight)
                .Should().Be("2024-01", "a value that does land on the form is written");
        }

        [Fact]
        public void AnUppercaseSpellingIsCanonicalToo()
        {
            const string Upper = """
            { "properties": { "ref": { "type": "string",
                "pattern": "^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[89AB][0-9A-F]{3}-[0-9A-F]{12}$" } } }
            """;

            var reference = JsonDocumentPath.Root.Property("ref");
            var derived = Compile(Upper).Derive(null);

            derived.RepresentationOf(reference).Should().Be(CosmosUuidForms.CanonicalUpper);

            // And the two are different forms, not one form read twice: a container is written one way
            // or the other, and a schema admitting both spellings is canonical at neither.
            Compile("""
            { "properties": { "ref": { "type": "string",
                "pattern": "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$" } } }
            """).Derive(null).RepresentationOf(reference).Should().BeNull();

            // The first hex digit decides ordering the same way it does in lowercase, 0-9 sorting
            // before A-F as it sorts before a-f.
            Compile("""
            { "properties": { "ref": { "type": "string",
                "pattern": "^[0-7][0-9A-F]{7}-[0-9A-F]{4}-7[0-9A-F]{3}-[89AB][0-9A-F]{3}-[0-9A-F]{12}$" } } }
            """).Derive(null).RepresentationOf(reference).Should().Be(CosmosUuidForms.CanonicalUpperSortable);
        }

        [Fact]
        public void AnUndiscriminatedBranchYieldsOnlyWhatEveryBranchAgreesOn()
        {
            const string Vague = """
            { "anyOf": [
                { "properties": { "a": { "type": "string" }, "b": { "type": "integer" } } },
                { "properties": { "a": { "type": "string" }, "b": { "type": "boolean" } } }
            ] }
            """;

            var derived = Compile(Vague).Derive(null);

            derived.Knows(new JsonFact(JsonDocumentPath.Root.Property("a"), new JsonClaim.OfType(JsonType.String)))
                .Should().BeTrue("both branches say so");

            derived.Knows(new JsonFact(JsonDocumentPath.Root.Property("b"), new JsonClaim.OfType(JsonType.Integer)))
                .Should().BeFalse("only one branch says so, and nothing selects it");
        }

        /// <summary>
        /// Links of three kinds, discriminated by <c>data.type</c>: two identifiers that are canonical
        /// UUIDs in the kinds that carry them and null in the kinds that do not.
        /// </summary>
        const string Links = """
        {
          "$defs": {
            "uuid": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" }
          },
          "properties": {
            "data": {
              "type": "object",
              "required": ["type"],
              "oneOf": [
                { "properties": { "type": { "const": "park" }, "data": { "required": ["parkId"],          "properties": { "parkId": { "$ref": "#/$defs/uuid" }, "mapId": { "type": "null" } } } } },
                { "properties": { "type": { "const": "map"  }, "data": { "required": ["parkId", "mapId"], "properties": { "parkId": { "$ref": "#/$defs/uuid" }, "mapId": { "$ref": "#/$defs/uuid" } } } } },
                { "properties": { "type": { "const": "spot" }, "data": { "required": ["location"],        "properties": { "parkId": { "type": "null" },   "mapId": { "type": "null" } } } } }
              ]
            }
          }
        }
        """;

        static readonly JsonDocumentPath LinkType = JsonDocumentPath.Root.Property("data").Property("type");
        static readonly JsonDocumentPath LinkParkId = JsonDocumentPath.Root.Property("data").Property("data").Property("parkId");
        static readonly JsonDocumentPath LinkMapId = JsonDocumentPath.Root.Property("data").Property("data").Property("mapId");

        /// <summary>
        /// What every branch of a discriminated union entails holds of every document, whichever kind
        /// it is: a query over every kind proves no discriminator and still gets it. #175.
        /// </summary>
        /// <remarks>
        /// <c>"a canonical UUID"</c> and <c>null</c> are not one claim, and both entail
        /// <c>"a string or null"</c> and the stored form, which says how the strings are written and
        /// nothing about whether one is there.
        /// </remarks>
        [Fact]
        public void ADiscriminatedUnionStatesItsMeetUnguarded()
        {
            var derived = Compile(Links).Derive(null);

            derived.RepresentationOf(LinkParkId).Should().Be(CosmosUuidForms.CanonicalLower, "every kind writes parkId so, or holds null");
            derived.RepresentationOf(LinkMapId).Should().Be(CosmosUuidForms.CanonicalLower);
            derived.Knows(new JsonFact(LinkParkId, new JsonClaim.OfType(JsonType.String, OrNull: true))).Should().BeTrue();
            derived.Knows(new JsonFact(LinkParkId, new JsonClaim.OfType(JsonType.String))).Should().BeFalse("a spot holds null");

            derived.Knows(new JsonFact(LinkType, new JsonClaim.OneOf(new JsonScalar[] { "park", "map", "spot" }))).Should().BeTrue(
                "the discriminator's own values join into a domain every kind is in");
        }

        /// <summary>
        /// And the per-kind facts stay as they were: proving the kind still proves what that kind says.
        /// </summary>
        [Fact]
        public void ADiscriminatedUnionKeepsItsPerBranchFacts()
        {
            var map = Compile(Links).Derive(Proved(LinkType, "map"));
            map.Knows(new JsonFact(LinkMapId, new JsonClaim.OfType(JsonType.String))).Should().BeTrue();

            var spot = Compile(Links).Derive(Proved(LinkType, "spot"));
            spot.Knows(new JsonFact(LinkMapId, new JsonClaim.EqualTo(null))).Should().BeTrue();
        }

        /// <summary>
        /// A condition meets only the same condition: <c>parkId</c> is required in two kinds and not in
        /// the third, so nothing says it is there for every link.
        /// </summary>
        [Fact]
        public void AConditionStatedInOnlySomeBranchesIsNotInTheMeet()
        {
            var derived = Compile(Links).Derive(new[]
            {
                new JsonFact(JsonDocumentPath.Root.Property("data"), new JsonClaim.Present()),
                new JsonFact(JsonDocumentPath.Root.Property("data").Property("data"), new JsonClaim.Present()),
            });

            derived.Knows(new JsonFact(LinkParkId, new JsonClaim.Present())).Should().BeFalse("a spot need not carry one");
        }

        /// <summary>
        /// A branch silent about a path leaves the union saying nothing about it, however much the others
        /// agree.
        /// </summary>
        [Fact]
        public void ABranchSilentAboutAPathTakesItOutOfTheMeet()
        {
            var derived = Compile("""
            { "anyOf": [
                { "properties": { "v": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" } } },
                { "properties": { "v": { "type": "null" } } },
                { "properties": { "w": { "type": "null" } } }
            ] }
            """).Derive(null);

            derived.RepresentationOf(JsonDocumentPath.Root.Property("v")).Should().BeNull("the third branch admits a v of any kind");
        }

        /// <summary>
        /// An undiscriminated union meets by entailment too: a string, a null and a constant string
        /// share no claim, and all three are a string or null.
        /// </summary>
        [Fact]
        public void AnUndiscriminatedUnionMeetsByEntailment()
        {
            var v = JsonDocumentPath.Root.Property("v");
            var derived = Compile("""
            { "properties": { "v": { "anyOf": [ { "type": "string" }, { "type": "null" }, { "const": "A" } ] } } }
            """).Derive(null);

            derived.Knows(new JsonFact(v, new JsonClaim.OfType(JsonType.String, OrNull: true))).Should().BeTrue();
            derived.Knows(new JsonFact(v, new JsonClaim.OfType(JsonType.String))).Should().BeFalse();
        }

        /// <summary>
        /// A value claim from the non-null branch of a nullable union is widened to admit the null.
        /// </summary>
        /// <remarks>
        /// A constant in the branch is not a constant of the union: the null is the other value it
        /// can hold. So it is read as a domain of the two, which still refutes everything else.
        /// </remarks>
        [Fact]
        public void ANullableUnionWidensAConstantToADomainWithNull()
        {
            var v = JsonDocumentPath.Root.Property("v");
            var derived = Compile("""
            { "properties": { "v": { "anyOf": [ { "type": "null" }, { "const": "A" } ] } } }
            """).Derive(null);

            derived.Knows(new JsonFact(v, new JsonClaim.EqualTo("A"))).Should().BeFalse("a null is admitted too");
            derived.Knows(new JsonFact(v, new JsonClaim.OneOf(new JsonScalar[] { "A", null }))).Should().BeTrue();
            derived.Knows(new JsonFact(v, new JsonClaim.NotEqualTo("B"))).Should().BeTrue();
        }

        /// <summary>
        /// A presence read from the non-null branch of a nullable union holds only where the value is
        /// not the null.
        /// </summary>
        /// <remarks>
        /// <c>required</c> inside the object branch is guarded by the object being there, and a null
        /// is there too — <c>IS_DEFINED</c> is true of it — while nothing below it is. So the parent's
        /// presence is not enough, and the rule waits for the value to be shown not null.
        /// </remarks>
        [Fact]
        public void ANullableObjectRequiresItsChildrenOnlyWhereItIsNotNull()
        {
            var o = JsonDocumentPath.Root.Property("o");
            var k = o.Property("k");
            var theory = Compile("""
            { "properties": { "o": { "anyOf": [ { "type": "null" },
                                                { "type": "object", "required": ["k"], "properties": { "k": { "type": "string" } } } ] } } }
            """);

            var present = new JsonFact(o, new JsonClaim.Present());
            var notNull = new JsonFact(o, new JsonClaim.NotEqualTo(null));

            theory.Derive(new[] { present }).Knows(new JsonFact(k, new JsonClaim.Present()))
                .Should().BeFalse("a null at o is present and has no k");
            theory.Derive(new[] { present, notNull }).Knows(new JsonFact(k, new JsonClaim.Present()))
                .Should().BeTrue();

            theory.Derive(null).Knows(new JsonFact(o, new JsonClaim.OfType(JsonType.Object, OrNull: true)))
                .Should().BeTrue();
            theory.Derive(null).Knows(new JsonFact(k, new JsonClaim.OfType(JsonType.String)))
                .Should().BeTrue("a claim about a value below is vacuous, not false, where there is no value");
        }

        /// <summary>
        /// A required child is stated beneath its parent only where what applies at the parent admits
        /// an object: under its presence where it admits nothing else, under its presence and its
        /// inequality to null where it admits a null beside, and not at all where it admits a text, a
        /// number, a boolean or an array, or says nothing of what it admits.
        /// </summary>
        /// <remarks>
        /// <c>required</c> constrains an object and says nothing of anything in its place, so a null or
        /// a text at <c>p</c> conforms with no <c>q</c>. Each spelling is the parent's own: its
        /// <c>type</c>, OpenAPI's <c>nullable</c>, an <c>anyOf</c> or a <c>oneOf</c> holding the
        /// <c>required</c> or beside it, an <c>allOf</c> holding it or beside it, a <c>$ref</c> to an
        /// object, to an object or null, and to an untyped schema, a <c>then</c> whose <c>if</c> reads
        /// a <c>const</c>, an <c>enum</c> or a <c>type</c> the parent's own keywords make known, and a
        /// discriminated union, whose meet drops the discriminator. The inequality alone is met by an
        /// absent <c>p</c>, and states nothing.
        /// </remarks>
        [Theory]
        [InlineData("""{ "type": "object", "required": ["q"] }""", true, true)]
        [InlineData("""{ "type": ["object", "null"], "required": ["q"] }""", false, true)]
        [InlineData("""{ "type": "object", "nullable": true, "required": ["q"] }""", false, true)]
        [InlineData("""{ "required": ["q"] }""", false, false)]
        [InlineData("""{ "type": ["object", "string"], "required": ["q"] }""", false, false)]
        [InlineData("""{ "type": "string", "required": ["q"] }""", false, false)]
        [InlineData("""{ "anyOf": [ { "type": "null" }, { "type": "object", "required": ["q"] } ] }""", false, true)]
        [InlineData("""{ "anyOf": [ { "type": "null" }, { "required": ["q"] } ] }""", false, false)]
        [InlineData("""{ "anyOf": [ { "type": "null" }, { "type": "object" } ], "required": ["q"] }""", false, true)]
        [InlineData("""{ "oneOf": [ { "type": "string" }, { "type": "object" } ], "required": ["q"] }""", false, false)]
        [InlineData("""{ "allOf": [ { "type": "object" }, { "required": ["q"] } ] }""", true, true)]
        [InlineData("""{ "type": ["object", "null"], "allOf": [ { "required": ["q"] } ] }""", false, true)]
        [InlineData("""{ "allOf": [ { "required": ["q"] } ] }""", false, false)]
        [InlineData("""{ "type": "object", "anyOf": [ { "required": ["q"] } ] }""", true, true)]
        [InlineData("""{ "type": ["object", "null"], "oneOf": [ { "required": ["q"] } ] }""", false, true)]
        [InlineData("""{ "$ref": "#/$defs/object" }""", true, true)]
        [InlineData("""{ "$ref": "#/$defs/nullable" }""", false, true)]
        [InlineData("""{ "$ref": "#/$defs/untyped" }""", false, false)]
        [InlineData("""{ "allOf": [ { "$ref": "#/$defs/objectType" }, { "required": ["q"] } ] }""", true, true)]
        [InlineData("""{ "properties": { "kind": { "const": "a" } }, "if": { "properties": { "kind": { "const": "a" } } }, "then": { "required": ["q"] } }""", false, false)]
        [InlineData("""{ "type": ["object", "null"], "properties": { "kind": { "const": "a" } }, "if": { "properties": { "kind": { "const": "a" } } }, "then": { "required": ["q"] } }""", false, true)]
        [InlineData("""{ "properties": { "kind": { "enum": ["a", "b"] } }, "if": { "properties": { "kind": { "enum": ["a", "b"] } } }, "then": { "required": ["q"] } }""", false, false)]
        [InlineData("""{ "properties": { "kind": { "type": "string" } }, "if": { "properties": { "kind": { "type": "string" } } }, "then": { "required": ["q"] } }""", false, false)]
        [InlineData("""{ "type": ["object", "null"], "properties": { "kind": { "type": "string" } }, "if": { "properties": { "kind": { "type": "string" } } }, "then": { "required": ["q"] } }""", false, true)]
        [InlineData("""{ "anyOf": [ { "properties": { "kind": { "const": "a" } }, "required": ["q"] }, { "properties": { "kind": { "const": "b" } }, "required": ["q"] } ] }""", false, false)]
        [InlineData("""{ "type": ["object", "null"], "anyOf": [ { "properties": { "kind": { "const": "a" } }, "required": ["q"] }, { "properties": { "kind": { "const": "b" } }, "required": ["q"] } ] }""", false, true)]
        [InlineData("""{ "type": ["string", "null"], "required": ["q"] }""", false, false)]
        public void ARequiredChildIsStatedOnlyWhereItsParentIsAnObject(string parent, bool wherePresent, bool whereNotNull)
        {
            var p = JsonDocumentPath.Root.Property("p");
            var q = new JsonFact(p.Property("q"), new JsonClaim.Present());
            var theory = Compile($$"""
            { "type": "object",
              "$defs": {
                "object": { "type": "object", "required": ["q"] },
                "nullable": { "type": ["object", "null"], "required": ["q"] },
                "untyped": { "required": ["q"] },
                "objectType": { "type": "object" } },
              "properties": { "p": {{parent}} } }
            """);

            var present = new JsonFact(p, new JsonClaim.Present());
            var notNull = new JsonFact(p, new JsonClaim.NotEqualTo(null));

            theory.Derive(new[] { present }).Knows(q).Should().Be(wherePresent, "beneath {0}, where p is there", parent);
            theory.Derive(new[] { present, notNull }).Knows(q).Should().Be(whereNotNull, "beneath {0}, where p is there and not null", parent);
            theory.Derive(new[] { notNull }).Knows(q).Should().BeFalse("beneath {0}, where p is not null and may be absent", parent);
        }

        /// <summary>
        /// The same two levels down: the child of a parent that may be null waits on that parent shown
        /// not null, its own parent an object the document requires.
        /// </summary>
        [Fact]
        public void ARequiredChildTwoLevelsDownWaitsOnItsOwnParent()
        {
            var p = JsonDocumentPath.Root.Property("o").Property("p");
            var q = new JsonFact(p.Property("q"), new JsonClaim.Present());
            var theory = Compile("""
            { "type": "object", "required": ["o"],
              "properties": { "o": { "type": "object", "required": ["p"],
                "properties": { "p": { "type": ["object", "null"], "required": ["q"], "properties": { "q": { "enum": ["abc"] } } } } } } }
            """);

            theory.Derive(null).Knows(new JsonFact(p, new JsonClaim.Present())).Should().BeTrue("the document requires o, an object, and o requires p");
            theory.Derive(null).Knows(q).Should().BeFalse("p may be null");
            theory.Derive(new[] { new JsonFact(p, new JsonClaim.NotEqualTo(null)) }).Knows(q).Should().BeTrue();
        }

        /// <summary>
        /// A required child within its parent's <c>dependentSchemas</c>, its <c>else</c>, or a <c>then</c>
        /// whose <c>if</c> requires a child, is stated under the parent's presence, whatever the parent is
        /// declared: each applies only where a child of the parent is there, which only an object has.
        /// </summary>
        [Theory]
        [InlineData("""{ "dependentSchemas": { "a": { "required": ["q"] } } }""")]
        [InlineData("""{ "type": ["object", "null"], "dependentSchemas": { "a": { "required": ["q"] } } }""")]
        [InlineData("""{ "type": "object", "dependentSchemas": { "a": { "required": ["q"] } } }""")]
        [InlineData("""{ "if": { "properties": { "a": { "const": "x" } } }, "else": { "required": ["q"] } }""")]
        [InlineData("""{ "type": ["object", "null"], "if": { "properties": { "a": { "const": "x" } } }, "else": { "required": ["q"] } }""")]
        [InlineData("""{ "if": { "required": ["a"] }, "then": { "required": ["q"] } }""")]
        [InlineData("""{ "type": ["object", "null"], "if": { "required": ["a"] }, "then": { "required": ["q"] } }""")]
        public void ARequiredChildWhereAChildOfItsParentIsThereIsStatedAsOfAnObject(string parent)
        {
            var p = JsonDocumentPath.Root.Property("p");
            var a = new JsonFact(p.Property("a"), new JsonClaim.Present());
            var q = new JsonFact(p.Property("q"), new JsonClaim.Present());
            var theory = Compile($$"""{ "type": "object", "properties": { "p": {{parent}} } }""");

            theory.Derive(new[] { new JsonFact(p, new JsonClaim.Present()) }).Knows(q).Should().BeFalse("beneath {0}, where p.a may be absent", parent);
            theory.Derive(new[] { a, new JsonFact(p.Property("a"), new JsonClaim.NotEqualTo("x")) }).Knows(q).Should().BeTrue("beneath {0}, where p.a is there and not x", parent);
        }

        /// <summary>
        /// <c>k</c> and <c>p</c> required, <c>p</c> declared at the root as given, beside the keywords given.
        /// </summary>
        static string Beside(string p, string keywords) =>
            $$"""{ "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["z"] }, "p": {{p}} }, {{keywords}} }""";

        /// <summary><c>q</c>, the one text <c>"abc"</c>, required of <c>p</c>.</summary>
        const string RequiresQ = """{ "properties": { "q": { "const": "abc" } }, "required": ["q"] }""";

        /// <summary>A required <c>p</c> declared as given.</summary>
        static string Holding(string p, string defs = "") => $$"""{ "type": "object", {{defs}} "required": ["p"], "properties": { "p": {{p}} } }""";

        /// <summary>The branch of kind <c>a</c>, requiring <c>q</c>, with any keyword given beside.</summary>
        static string KindA(string beside = "") =>
            $$"""{ {{beside}} "properties": { "kind": { "const": "a" }, "q": { "const": "abc" } }, "required": ["kind", "q"] }""";

        /// <summary>The branch of kind <c>b</c>, requiring <c>r</c>.</summary>
        const string KindB = """{ "properties": { "kind": { "const": "b" }, "r": { "const": "xyz" } }, "required": ["kind", "r"] }""";

        /// <summary>
        /// <c>p</c> declared at the root as given and requiring <c>b</c>, and a <c>oneOf</c> discriminated by <c>k</c>
        /// whose branches each require <c>p</c> and, of it, <c>c</c>.
        /// </summary>
        static string Tied(string type) => $$"""
            { "type": "object", "required": ["k"],
              "properties": { "k": { "enum": ["a", "b"] }, "p": { {{type}} "properties": { "b": { "enum": ["true", "12"] }, "c": { "enum": ["true", "12"] } }, "required": ["b"] } },
              "oneOf": [ { "properties": { "k": { "const": "a" }, "p": { "properties": { "b": { "const": "true" }, "c": { "const": "12" } }, "required": ["c"] } }, "required": ["p"] },
                         { "properties": { "k": { "const": "b" }, "p": { "properties": { "b": { "const": "12" }, "c": { "const": "true" } }, "required": ["c"] } }, "required": ["p"] } ] }
            """;

        const string AOfKindA = "$.p.kind present, $.p.kind = \"a\", $.p present => ";
        const string AOfKindB = "$.p.kind present, $.p.kind = \"b\", $.p present => ";

        /// <summary>
        /// Each declaration: its name, its schema, and every rule whose head is a presence, spelled as
        /// <see cref="Spelled(JsonFactRule)"/> spells one.
        /// </summary>
        public static TheoryData<string, string, string[]> Presences => new()
        {
            { "an allOf's required, p an object", Beside("""{ "type": "object" }""", $$""" "allOf": [ { "properties": { "p": {{RequiresQ}} } } ] """),
                ["$.k present", "$.p present", "$.p present => $.p.q present"] },
            { "an allOf's required, p an object or null", Beside("""{ "type": ["object", "null"] }""", $$""" "allOf": [ { "properties": { "p": {{RequiresQ}} } } ] """),
                ["$.k present", "$.p present", "$.p present, $.p <> null => $.p.q present"] },
            { "an allOf's required, p untyped", Beside("{}", $$""" "allOf": [ { "properties": { "p": {{RequiresQ}} } } ] """),
                ["$.k present", "$.p present"] },
            { "an allOf's required, p an object or a text", Beside("""{ "type": ["object", "string"] }""", $$""" "allOf": [ { "properties": { "p": {{RequiresQ}} } } ] """),
                ["$.k present", "$.p present"] },
            { "a then's required, p an object", Beside("""{ "type": "object" }""", $$""" "if": { "properties": { "k": { "const": "z" } } }, "then": { "properties": { "p": {{RequiresQ}} } } """),
                ["$.k present", "$.p present", "$.k = \"z\", $.p present => $.p.q present"] },
            { "a then's required, p an object or null", Beside("""{ "type": ["object", "null"] }""", $$""" "if": { "properties": { "k": { "const": "z" } } }, "then": { "properties": { "p": {{RequiresQ}} } } """),
                ["$.k present", "$.p present", "$.k = \"z\", $.p present, $.p <> null => $.p.q present"] },
            { "a then's required, p untyped", Beside("{}", $$""" "if": { "properties": { "k": { "const": "z" } } }, "then": { "properties": { "p": {{RequiresQ}} } } """),
                ["$.k present", "$.p present"] },
            { "a then's required, p an object or a text", Beside("""{ "type": ["object", "string"] }""", $$""" "if": { "properties": { "k": { "const": "z" } } }, "then": { "properties": { "p": {{RequiresQ}} } } """),
                ["$.k present", "$.p present"] },
            { "a required beneath a type only a then declares", Beside(RequiresQ, """ "if": { "properties": { "k": { "const": "z" } } }, "then": { "properties": { "p": { "type": "object" } } } """),
                ["$.k present", "$.p present"] },
            { "a required beneath a type only an else declares", Beside(RequiresQ, """ "if": { "properties": { "k": { "const": "z" } } }, "else": { "properties": { "p": { "type": "object" } } } """),
                ["$.k present", "$.p present"] },
            { "a required beneath a type only a dependentSchemas declares", Beside(RequiresQ, """ "dependentSchemas": { "w": { "properties": { "p": { "type": "object" } } } } """),
                ["$.k present", "$.p present"] },
            { "a required beneath a type only an anyOf branch declares", Beside(RequiresQ, """ "anyOf": [ { "properties": { "p": { "type": "object" } } }, { "required": ["w"] } ] """),
                ["$.k present", "$.p present"] },
            { "a required beneath a type only a oneOf branch declares", Beside(RequiresQ, """ "oneOf": [ { "properties": { "p": { "type": "object" } } }, { "required": ["w"] } ] """),
                ["$.k present", "$.p present"] },
            { "a required beneath a type only an if declares", Beside(RequiresQ, """ "if": { "properties": { "p": { "type": "object" } }, "required": ["p"] }, "then": { "properties": { "k": { "const": "z" } } } """),
                ["$.k present", "$.p present"] },
            { "a required beneath a type only a not declares", Beside(RequiresQ, """ "not": { "properties": { "p": { "type": "object" } }, "required": ["p"] } """),
                ["$.k present", "$.p present"] },
            { "a required beside a type a referenced allOf branch declares", Beside(RequiresQ, """ "allOf": [ { "$ref": "#/$defs/typed" } ], "$defs": { "typed": { "properties": { "p": { "type": "object" } } } } """),
                ["$.k present", "$.p present", "$.p present => $.p.q present"] },
            { "a required beside a type a nested allOf declares", Beside(RequiresQ, """ "allOf": [ { "allOf": [ { "properties": { "p": { "type": "object" } } } ] } ] """),
                ["$.k present", "$.p present", "$.p present => $.p.q present"] },
            { "a then's required beside a type a referenced allOf branch declares, p an object or null", Beside("{}", $$"""
                "allOf": [ { "$ref": "#/$defs/typed" } ], "$defs": { "typed": { "properties": { "p": { "type": ["object", "null"] } } } },
                "if": { "properties": { "k": { "const": "z" } } }, "then": { "properties": { "p": {{RequiresQ}} } }
                """),
                ["$.k present", "$.p present", "$.k = \"z\", $.p present, $.p <> null => $.p.q present"] },
            { "an allOf's required two levels down", $$"""
                { "type": "object", "required": ["o"], "properties": { "o": { "type": "object", "required": ["p"], "properties": { "p": { "type": "object" } } } },
                  "allOf": [ { "properties": { "o": { "properties": { "p": {{RequiresQ}} } } } } ] }
                """,
                ["$.o present", "$.o present => $.o.p present", "$.o.p present => $.o.p.q present"] },
            { "a discriminated oneOf, p untyped", Holding($$"""{ "oneOf": [ {{KindA()}}, {{KindB}} ] }"""),
                ["$.p present", AOfKindA + "$.p.kind present", AOfKindA + "$.p.q present", AOfKindB + "$.p.kind present", AOfKindB + "$.p.r present", "$.p present => $.p.kind present"] },
            { "a discriminated oneOf, p an object or null", Holding($$"""{ "type": ["object", "null"], "oneOf": [ {{KindA()}}, {{KindB}} ] }"""),
                ["$.p present", AOfKindA + "$.p.kind present", AOfKindA + "$.p.q present", AOfKindB + "$.p.kind present", AOfKindB + "$.p.r present", "$.p present => $.p.kind present"] },
            { "a discriminated oneOf, p an object or a text", Holding($$"""{ "type": ["object", "string"], "oneOf": [ {{KindA()}}, {{KindB}} ] }"""),
                ["$.p present", AOfKindA + "$.p.kind present", AOfKindA + "$.p.q present", AOfKindB + "$.p.kind present", AOfKindB + "$.p.r present", "$.p present => $.p.kind present"] },
            { "a discriminated oneOf, a branch typed", Holding($$"""{ "oneOf": [ {{KindA("\"type\": \"object\",")}}, {{KindB}} ] }"""),
                ["$.p present", AOfKindA + "$.p.kind present", AOfKindA + "$.p.q present", AOfKindB + "$.p.kind present", AOfKindB + "$.p.r present"] },
            { "a discriminated anyOf, p untyped", Holding($$"""{ "anyOf": [ {{KindA()}}, {{KindB}} ] }"""),
                ["$.p present", AOfKindA + "$.p.kind present", AOfKindA + "$.p.q present", AOfKindB + "$.p.kind present", AOfKindB + "$.p.r present"] },
            { "an undiscriminated oneOf, p untyped", Holding("""{ "oneOf": [ { "required": ["q", "a"] }, { "required": ["q", "b"] } ] }"""),
                ["$.p present", "$.p present => $.p.q present"] },
            { "a required beside a oneOf one of whose branches admits every non-object", Holding("""{ "required": ["q"], "oneOf": [ { "type": "string" }, { "properties": { "q": { "type": "string" } } } ] }"""),
                ["$.p present"] },
            { "a required beside a oneOf one of whose branches is an allOf of a text", Holding("""{ "required": ["q"], "oneOf": [ { "allOf": [ { "type": "string" } ] }, { "properties": { "q": { "type": "string" } } } ] }"""),
                ["$.p present"] },
            { "a required beside a oneOf one of whose branches is an allOf of a text between two requireds", Holding("""{ "required": ["q"], "oneOf": [ { "allOf": [ { "required": ["a"] }, { "type": "string" }, { "required": ["b"] } ] }, { "properties": { "q": { "type": "string" } } } ] }"""),
                ["$.p present"] },
            { "a required beside a oneOf one of whose branches is a text beside a $ref", Holding("""{ "required": ["q"], "oneOf": [ { "$ref": "#/$defs/O", "type": "string" }, { "properties": { "q": { "type": "string" } } } ] }""", """ "$defs": { "O": { "required": ["a"] } }, """),
                ["$.p present"] },
            { "a required beside a oneOf one of whose branches is a $ref to a text", Holding("""{ "required": ["q"], "oneOf": [ { "$ref": "#/$defs/T" }, { "properties": { "q": { "type": "string" } } } ] }""", """ "$defs": { "T": { "type": "string" } }, """),
                ["$.p present"] },
            { "a discriminated oneOf at the root, p an object", Tied("\"type\": \"object\","),
                ["$.k present", "$.p present => $.p.b present", "$.k present, $.k = \"a\" => $.p present", "$.k present, $.k = \"a\", $.p present => $.p.c present",
                 "$.k present, $.k = \"b\" => $.p present", "$.k present, $.k = \"b\", $.p present => $.p.c present", "$.p present", "$.p present => $.p.c present"] },
            { "a discriminated oneOf at the root, p an object or null", Tied("\"type\": [\"object\", \"null\"],"),
                ["$.k present", "$.p present, $.p <> null => $.p.b present", "$.k present, $.k = \"a\" => $.p present",
                 "$.k present, $.k = \"a\", $.p present, $.p <> null => $.p.c present", "$.k present, $.k = \"b\" => $.p present",
                 "$.k present, $.k = \"b\", $.p present, $.p <> null => $.p.c present", "$.p present", "$.p present, $.p <> null => $.p.c present"] },
            { "a discriminated oneOf at the root, p untyped", Tied(""),
                ["$.k present", "$.k present, $.k = \"a\" => $.p present", "$.k present, $.k = \"b\" => $.p present", "$.p present"] },
            { "an untyped object requiring a child", """
                { "type": "object", "properties": { "k": { "enum": ["x", "y"] }, "o": { "properties": { "a": { "enum": ["abc", "x"] } }, "required": ["a"] } }, "required": ["k", "o"] }
                """,
                ["$.k present", "$.o present"] },
        };

        /// <summary>
        /// A rule as its body's facts, then the fact that follows; one with no body as that fact alone.
        /// </summary>
        static string Spelled(JsonFactRule rule) =>
            rule.Body.Count == 0 ? Spelled(rule.Head) : string.Join(", ", rule.Body.Select(Spelled)) + " => " + Spelled(rule.Head);

        static string Spelled(JsonFact fact) => fact.Claim switch
        {
            JsonClaim.Present => $"{fact.Path} present",
            JsonClaim.EqualTo equal => $"{fact.Path} = {equal.Value}",
            JsonClaim.NotEqualTo unequal => $"{fact.Path} <> {unequal.Value}",
            JsonClaim.OneOf domain => $"{fact.Path} in [{string.Join(", ", domain.Values)}]",
            JsonClaim.OfType { OrNull: false } typed => $"{fact.Path} : {typed.Type}",
            var claim => $"{fact.Path} {claim}",
        };

        /// <summary>
        /// A required child is stated where its parent is shown an object other than by its own type: by a type the
        /// root's <c>properties</c> declares beside a <c>required</c> in an <c>allOf</c> branch's or a <c>then</c>'s
        /// <c>properties</c>, by the discriminator a branch's guard holds, a child only an object has, and by a
        /// <c>oneOf</c> two of whose branches admit every value that is not an object, so that such a value fails it.
        /// Beside each, the same shapes where nothing shows it state no more.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Each set is every rule whose head is a presence, exactly. The parent typed an object or null states the
        /// child under its inequality to null too, and untyped or an object or a text states nothing; a type only an
        /// <c>if</c>, a <c>not</c>, a <c>then</c>, an <c>else</c>, a <c>dependentSchemas</c> or a union's branch
        /// declares may not hold, so it shows nothing to a <c>required</c> in the root's own <c>properties.p</c>, and
        /// one an <c>allOf</c> branch declares does, through a <c>$ref</c> and nested. A discriminated branch's own
        /// children are stated under its discriminator, beneath an untyped parent and beside a branch typed an object
        /// alike, but the meet drops the discriminator: so the branches' shared <c>required</c> holds of the parent
        /// wherever it is present only under a <c>oneOf</c> two of whose branches admit every non-object, whatever type
        /// is declared beside it; beside a <c>oneOf</c> of a branch that admits a text alone, its <c>type</c> bare, in an
        /// <c>allOf</c> alone or between two others, beside a <c>$ref</c> or in what one names, and one that admits every
        /// non-object, which a number validates, a <c>required</c> states nothing. The first <c>allOf</c>, <c>then</c> and
        /// discriminated <c>oneOf</c>, the first at the root and the untyped object are declarations measured as written.
        /// </para>
        /// </remarks>
        [Theory]
        [MemberData(nameof(Presences))]
        public void ARequiredChildIsStatedWhereAnotherNodeOrAUnionShowsItsParentAnObject(string name, string schema, string[] presences)
        {
            Read(schema).Where(rule => rule.Head.Claim is JsonClaim.Present).Select(Spelled).Distinct()
                .Should().BeEquivalentTo(presences, "{0} states these present and no others", name);
        }

        /// <summary>
        /// <c>p</c> an object, beside the keywords given and what their references name: <c>C</c>, a <c>k</c> of
        /// <c>"z"</c>; <c>Z</c>, that value alone; <c>S</c>, it or a 5; <c>Any</c>, which constrains nothing; and
        /// <c>B</c>, a reference to <c>C</c>.
        /// </summary>
        static string Referring(string keywords) => $$"""
            { "type": "object", "properties": { "p": { "type": "object" } }, {{keywords}},
              "$defs": { "C": { "properties": { "k": { "const": "z" } } }, "Z": { "const": "z" }, "S": { "enum": ["z", 5] },
                         "Any": { "title": "anything" }, "B": { "$ref": "#/$defs/C" } } }
            """;

        /// <summary>An <c>if</c> as given, whose branch requires <c>q</c> of <c>p</c>.</summary>
        static string Choosing(string condition, string branch = "then") =>
            Referring($$""" "if": {{condition}}, "{{branch}}": { "properties": { "p": {{RequiresQ}} } } """);

        const string WhereKIsZ = "$.k = \"z\", $.p present => $.p.q present";

        /// <summary>
        /// Each declaration: its name, its schema, and every rule whose head is a presence or an inequality, spelled as
        /// <see cref="Spelled(JsonFactRule)"/> spells one.
        /// </summary>
        public static TheoryData<string, string, string[]> References => new()
        {
            { "an if of a $ref alone", Choosing("""{ "$ref": "#/$defs/C" }"""), [WhereKIsZ] },
            { "an if of a $ref beside a title", Choosing("""{ "$ref": "#/$defs/C", "title": "of kind z" }"""), [WhereKIsZ] },
            { "an if of a $ref beside a required", Choosing("""{ "$ref": "#/$defs/C", "required": ["m"] }"""), ["$.k = \"z\", $.m present, $.p present => $.p.q present"] },
            { "an if of a $ref beside a keyword not read", Choosing("""{ "$ref": "#/$defs/C", "minProperties": 3 }"""), [] },
            { "an if of a $ref beside a required, over a child of the document", Referring(""" "if": { "$ref": "#/$defs/C", "required": ["m"] }, "then": { "required": ["x"] } """),
                ["$.k = \"z\", $.m present => $.x present"] },
            { "an if whose property is a $ref alone", Choosing("""{ "properties": { "k": { "$ref": "#/$defs/Z" } } }"""), [WhereKIsZ] },
            { "an if whose property is a $ref beside a type", Choosing("""{ "properties": { "k": { "$ref": "#/$defs/S", "type": "string" } } }"""),
                ["$.k in [\"z\", 5], $.k : String, $.p present => $.p.q present"] },
            { "an if of a $ref to a $ref", Choosing("""{ "$ref": "#/$defs/B" }"""), [] },
            { "an if of a $ref to itself", Choosing("""{ "$ref": "#/if" }"""), [] },
            { "an if of a $ref that is no text", Choosing("""{ "$ref": 5 }"""), [] },
            { "an if whose property is a $ref that is no text", Choosing("""{ "properties": { "k": { "$ref": 5 } } }"""), [] },
            { "the else of an if of a $ref alone", Choosing("""{ "$ref": "#/$defs/C" }""", "else"), ["$.k present, $.k <> \"z\", $.p present => $.p.q present"] },
            { "the else of an if of a $ref beside a required", Choosing("""{ "$ref": "#/$defs/C", "required": ["m"] }""", "else"), [] },
            { "the else of an if of a $ref that constrains nothing beside a value", Choosing("""{ "$ref": "#/$defs/Any", "properties": { "k": { "const": "z" } } }""", "else"), [] },
            { "a not of a $ref alone", Referring(""" "not": { "$ref": "#/$defs/C" } """), ["$.k present", "$.k <> \"z\""] },
            { "a not of a $ref beside a required", Referring(""" "not": { "$ref": "#/$defs/C", "required": ["m"] } """), [] },
            { "a not whose property is a $ref alone", Referring(""" "not": { "properties": { "k": { "$ref": "#/$defs/Z" } } } """), ["$.k present", "$.k <> \"z\""] },
            { "a not whose property is a $ref beside a type", Referring(""" "not": { "properties": { "k": { "$ref": "#/$defs/S", "type": "string" } } } """), [] },
        };

        /// <summary>
        /// What stands beside a <c>$ref</c> applies with what the reference names, as 2020-12 has it, so an <c>if</c> is
        /// read as both and a <c>not</c> of both states nothing.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Dropping what stands beside loses a claim where the schema holds and invents one where it is a condition or is
        /// negated: <c>{ "$ref": "#/$defs/C", "required": ["m"] }</c> does not hold of a document with no <c>m</c>, whose
        /// <c>p</c> the <c>then</c> says nothing of, and its <c>not</c> holds of one whose <c>k</c> is <c>"z"</c>. A
        /// <c>$ref</c> alone, or beside a title, reads as what it names.
        /// </para>
        /// <para>
        /// Draft 7 drops what stands beside a <c>$ref</c>, and an <c>else</c> read from an equality standing beside one that
        /// constrains nothing would be stated of documents whose <c>if</c> holds there: it states nothing.
        /// </para>
        /// </remarks>
        [Theory]
        [MemberData(nameof(References))]
        public void AConditionAndANotAreReadWithWhatStandsBesideAReference(string name, string schema, string[] claims)
        {
            Read(schema).Where(rule => rule.Head.Claim is JsonClaim.Present or JsonClaim.NotEqualTo).Select(Spelled).Distinct()
                .Should().BeEquivalentTo(claims, "{0} states these and no others", name);
        }

        [Fact]
        public void IfThenIsReadAsAGuard()
        {
            const string Conditional = """
            {
              "if": { "properties": { "kind": { "const": "map" } } },
              "then": { "properties": { "at": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } } }
            }
            """;

            var theory = Compile(Conditional);
            var at = JsonDocumentPath.Root.Property("at");

            theory.Derive(null).RepresentationOf(at).Should().BeNull();
            theory.Derive(Proved(JsonDocumentPath.Root.Property("kind"), "map")).RepresentationOf(at)
                .Should().Be(CosmosTemporalForms.Iso8601Date);
        }

        [Fact]
        public void AConditionCarryingAnythingNotUnderstoodContributesNothing()
        {
            // The condition is "kind is 'map' AND serial matches ^S". Reading only the first half
            // would be a weaker guard, and a weaker guard applies the branch's facts to documents the
            // schema never promised them for.
            const string PartlyUnderstood = """
            {
              "if": { "properties": { "kind": { "const": "map" }, "serial": { "pattern": "^S" } } },
              "then": { "properties": { "at": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } } }
            }
            """;

            var at = JsonDocumentPath.Root.Property("at");

            Compile(PartlyUnderstood).Derive(Proved(JsonDocumentPath.Root.Property("kind"), "map"))
                .RepresentationOf(at).Should().BeNull(
                    "the whole condition has to be understood, or the guard is weaker than the schema's");
        }

        [Fact]
        public void AnElseIsReachableWhenTheConditionIsOneEquality()
        {
            const string Conditional = """
            {
              "if": { "properties": { "kind": { "const": "map" } } },
              "then": { "properties": { "at": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } } },
              "else": { "properties": { "at": { "type": "integer" } } }
            }
            """;

            var at = JsonDocumentPath.Root.Property("at");
            var kind = JsonDocumentPath.Root.Property("kind");
            var theory = Compile(Conditional);

            theory.Derive(Proved(kind, "trail")).Knows(new JsonFact(at, new JsonClaim.OfType(JsonType.Integer)))
                .Should().BeTrue("an equality to a different value discharges the negative premise");

            theory.Derive(Proved(kind, "map")).Knows(new JsonFact(at, new JsonClaim.OfType(JsonType.Integer)))
                .Should().BeFalse();
        }

        [Fact]
        public void AnEnumIsADomainAndADiscriminatorIsAValue()
        {
            const string Enumerated = """
            { "type": "object", "properties": { "status": { "enum": ["open", "closed"] } } }
            """;

            var status = JsonDocumentPath.Root.Property("status");
            var derived = Compile(Enumerated).Derive(null);

            derived.Knows(new JsonFact(status, new JsonClaim.OneOf(new JsonScalar[] { "open", "closed" }))).Should().BeTrue();
            derived.Knows(new JsonFact(status, new JsonClaim.OfType(JsonType.String))).Should().BeTrue(
                "every member is a string, so the type follows from the domain");
            derived.Knows(new JsonFact(status, new JsonClaim.NotEqualTo("archived"))).Should().BeTrue();
        }

        /// <summary>
        /// <c>minimum</c> and <c>maximum</c> bound a number, in 2019-09's spelling of the exclusive forms and in
        /// Draft 4's, which OpenAPI 3.0 writes.
        /// </summary>
        [Fact]
        public void ABoundIsReadInEitherSpelling()
        {
            var n = JsonDocumentPath.Root.Property("n");

            var numbered = Compile("""{ "properties": { "n": { "minimum": 1, "exclusiveMaximum": 10 } } }""").Derive(null);
            numbered.Knows(new JsonFact(n, new JsonClaim.LowerBound(1))).Should().BeTrue();
            numbered.Knows(new JsonFact(n, new JsonClaim.LowerBound(1, Exclusive: true))).Should().BeFalse("1 itself is admitted");
            numbered.Knows(new JsonFact(n, new JsonClaim.UpperBound(10, Exclusive: true))).Should().BeTrue();
            numbered.Knows(new JsonFact(n, new JsonClaim.Present())).Should().BeFalse("a bound says nothing of whether there is a number");

            var flagged = Compile("""{ "properties": { "n": { "minimum": 1, "exclusiveMinimum": true, "maximum": 10 } } }""").Derive(null);
            flagged.Knows(new JsonFact(n, new JsonClaim.LowerBound(1, Exclusive: true))).Should().BeTrue();
            flagged.Knows(new JsonFact(n, new JsonClaim.UpperBound(10))).Should().BeTrue();
            flagged.Knows(new JsonFact(n, new JsonClaim.UpperBound(10, Exclusive: true))).Should().BeFalse("the flag beside minimum is about minimum");
        }

        /// <summary>
        /// A bound binds numbers only, so a union of a string and a bounded number is bounded, and a union of two
        /// bounds is bounded on each side both state.
        /// </summary>
        [Fact]
        public void AUnionMeetsOnTheBoundsEveryBranchSatisfies()
        {
            var n = JsonDocumentPath.Root.Property("n");

            var stringOrNumber = Compile("""{ "properties": { "n": { "anyOf": [ { "type": "string" }, { "type": "number", "minimum": 0 } ] } } }""").Derive(null);
            stringOrNumber.Knows(new JsonFact(n, new JsonClaim.LowerBound(0))).Should().BeTrue("a string is no number, and the number is at least 0");

            var two = Compile("""{ "properties": { "n": { "anyOf": [ { "minimum": 0 }, { "minimum": 5, "maximum": 10 } ] } } }""").Derive(null);
            two.Knows(new JsonFact(n, new JsonClaim.LowerBound(0))).Should().BeTrue();
            two.Knows(new JsonFact(n, new JsonClaim.LowerBound(5))).Should().BeFalse("the first branch admits 1");
            two.Knows(new JsonFact(n, new JsonClaim.UpperBound(10))).Should().BeFalse("and 11");

            var nullable = Compile("""{ "properties": { "n": { "anyOf": [ { "type": "null" }, { "type": "integer", "maximum": 10 } ] } } }""").Derive(null);
            nullable.Knows(new JsonFact(n, new JsonClaim.UpperBound(10))).Should().BeTrue("a null is no number for the bound to refuse");
            nullable.Knows(new JsonFact(n, new JsonClaim.OfType(JsonType.Integer, OrNull: true))).Should().BeTrue();
        }

        /// <summary>
        /// A schema built in code holds CLR numbers, and each converts to its own type alone: an <c>int</c> is no
        /// decimal. It reads as the same schema parsed, where it used to throw out of the reader and lose the whole
        /// declaration.
        /// </summary>
        [Fact]
        public void NumbersBuiltInCodeReadAsTheSameNumbersParsed()
        {
            var n = JsonDocumentPath.Root.Property("n");
            var x = JsonDocumentPath.Root.Property("x");
            var status = JsonDocumentPath.Root.Property("status");

            var built = new System.Text.Json.Nodes.JsonObject
            {
                ["properties"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["n"] = new System.Text.Json.Nodes.JsonObject { ["minimum"] = 1L, ["maximum"] = 10 },
                    ["x"] = new System.Text.Json.Nodes.JsonObject { ["exclusiveMaximum"] = 2.5 },
                    ["status"] = new System.Text.Json.Nodes.JsonObject { ["enum"] = new System.Text.Json.Nodes.JsonArray(1, 2, 3) },
                },
            };

            var derived = new JsonFactTheory(CosmosSchemaRecognition.ReadFrom(built)).Derive(null);

            derived.Knows(new JsonFact(n, new JsonClaim.LowerBound(1))).Should().BeTrue();
            derived.Knows(new JsonFact(n, new JsonClaim.UpperBound(10))).Should().BeTrue();
            derived.Knows(new JsonFact(x, new JsonClaim.UpperBound(2.5m, Exclusive: true))).Should().BeTrue();
            derived.Knows(new JsonFact(status, new JsonClaim.OneOf(new JsonScalar[] { 1m, 2m, 3m }))).Should().BeTrue();
        }

        /// <summary>
        /// The same for a string: a <c>Guid</c> built in code is written as a string and is no string to convert to.
        /// </summary>
        [Fact]
        public void AStringBuiltInCodeReadsAsTheSameStringParsed()
        {
            var id = JsonDocumentPath.Root.Property("id");
            var guid = System.Guid.Parse("123e4567-e89b-12d3-a456-426614174000");

            var built = new System.Text.Json.Nodes.JsonObject
            {
                ["properties"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = new System.Text.Json.Nodes.JsonObject { ["const"] = guid },
                },
            };

            new JsonFactTheory(CosmosSchemaRecognition.ReadFrom(built)).Derive(null)
                .Knows(new JsonFact(id, new JsonClaim.EqualTo(guid.ToString()))).Should().BeTrue();
        }

        /// <summary>
        /// An OpenAPI discriminator, which is how a generated document writes a multi-type container:
        /// the branches are bare references that repeat no <c>const</c>, and a mapping says which
        /// value selects which.
        /// </summary>
        [Fact]
        public void AnOpenApiDiscriminatorSelectsABranchThroughItsMapping()
        {
            const string Mapped = """
            {
              "$defs": {
                "Order": { "properties": { "placed": { "type": "string" } } },
                "Shipment": { "properties": { "ref": { "type": "string",
                              "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" } } }
              },
              "oneOf": [ { "$ref": "#/$defs/Order" }, { "$ref": "#/$defs/Shipment" } ],
              "discriminator": {
                "propertyName": "kind",
                "mapping": { "order": "#/$defs/Order", "shipment": "#/$defs/Shipment" }
              }
            }
            """;

            var theory = Compile(Mapped);
            var reference = JsonDocumentPath.Root.Property("ref");
            var kind = JsonDocumentPath.Root.Property("kind");

            theory.Derive(null).RepresentationOf(reference).Should().BeNull();
            theory.Derive(Proved(kind, "order")).RepresentationOf(reference).Should().BeNull();
            theory.Derive(Proved(kind, "shipment")).RepresentationOf(reference)
                .Should().Be(CosmosUuidForms.CanonicalLower);
        }

        /// <summary>
        /// And with no mapping, OpenAPI's implicit rule: the value is the schema's own name.
        /// </summary>
        [Fact]
        public void AnOpenApiDiscriminatorWithNoMappingUsesTheSchemaName()
        {
            const string Implicit = """
            {
              "$defs": {
                "Order": { "properties": { "placed": { "type": "string" } } },
                "Shipment": { "properties": { "ref": { "type": "string",
                              "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" } } }
              },
              "oneOf": [ { "$ref": "#/$defs/Order" }, { "$ref": "#/$defs/Shipment" } ],
              "discriminator": { "propertyName": "kind" }
            }
            """;

            Compile(Implicit).Derive(Proved(JsonDocumentPath.Root.Property("kind"), "Shipment"))
                .RepresentationOf(JsonDocumentPath.Root.Property("ref"))
                .Should().Be(CosmosUuidForms.CanonicalLower);
        }

        /// <summary>
        /// A nested <c>$id</c> moves the base a reference resolves against, so the same pointer names
        /// a different node on either side of it.
        /// </summary>
        /// <remarks>
        /// The case that once made the adapter follow nothing in such a schema: resolved against the
        /// root, <c>inner</c>'s <c>#/$defs/d</c> would reach the root's <c>d</c> and state a uuid
        /// form for a path declared as a date — facts about the wrong path rather than none.
        /// </remarks>
        [Fact]
        public void ANestedIdRebasesTheReferencesBeneathIt()
        {
            const string Rebased = """
            {
              "$defs": {
                "d": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" },
                "inner": { "$id": "https://example.test/inner",
                           "$defs": { "d": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } },
                           "type": "object", "properties": { "x": { "$ref": "#/$defs/d" } } }
              },
              "properties": { "u": { "$ref": "#/$defs/d" }, "at": { "$ref": "https://example.test/inner" } }
            }
            """;

            var derived = Compile(Rebased).Derive(null);

            derived.RepresentationOf(JsonDocumentPath.Root.Property("u")).Should().Be(CosmosUuidForms.CanonicalLower);
            derived.RepresentationOf(JsonDocumentPath.Root.Property("at").Property("x"))
                .Should().Be(CosmosTemporalForms.Iso8601Date, "under inner's $id the pointer names inner's own $defs");
        }

        /// <summary>
        /// A bundle — the shape JsonSchema.Net's <c>SchemaRegistry.CreateBundle</c> writes — is
        /// followed across the resources embedded in it.
        /// </summary>
        /// <remarks>
        /// Nothing in it is root-relative: the root's <c>$ref</c> is an absolute URI, and the reference
        /// inside one resource names another by a URI relative to its own <c>$id</c>.
        /// </remarks>
        [Fact]
        public void ABundledSchemaIsFollowedAcrossItsResources()
        {
            const string Bundle = """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "$id": "https://example.com/schemas/links.bundle.json",
              "$ref": "https://example.com/schemas/links.schema.json",
              "$defs": {
                "https://example.com/schemas/links.schema.json": {
                  "$id": "https://example.com/schemas/links.schema.json",
                  "type": "object",
                  "required": ["guid"],
                  "properties": { "guid": { "$ref": "common.schema.json#/$defs/uuid" } }
                },
                "https://example.com/schemas/common.schema.json": {
                  "$id": "https://example.com/schemas/common.schema.json",
                  "$defs": {
                    "uuid": { "type": "string", "pattern": "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" }
                  }
                }
              }
            }
            """;

            var guid = JsonDocumentPath.Root.Property("guid");
            var derived = Compile(Bundle).Derive(null);

            derived.RepresentationOf(guid).Should().Be(CosmosUuidForms.CanonicalLower);
            derived.Knows(new JsonFact(guid, new JsonClaim.Present())).Should().BeTrue();
        }

        /// <summary>
        /// A reference to a document that is not in this one costs only the facts behind it.
        /// </summary>
        /// <remarks>
        /// That it is not <em>fetched</em> is the resolver's removing the library's loaders, and this
        /// does not show it: an unreachable host fails the same way either way.
        /// </remarks>
        [Fact]
        public void ARemoteReferenceLosesOnlyItself()
        {
            const string Remote = """
            {
              "properties": {
                "elsewhere": { "$ref": "https://example.invalid/schemas/date.json" },
                "here": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" }
              }
            }
            """;

            var derived = Compile(Remote).Derive(null);

            derived.RepresentationOf(JsonDocumentPath.Root.Property("elsewhere")).Should().BeNull();
            derived.RepresentationOf(JsonDocumentPath.Root.Property("here")).Should().Be(CosmosTemporalForms.Iso8601Date);
        }

        const string DatePattern = "^[0-9]{4}-[0-9]{2}-[0-9]{2}$";

        /// <summary>
        /// A reference may name a node by an anchor rather than a pointer: <c>$anchor</c> from 2019-09,
        /// and before it an <c>$id</c> of the form <c>#name</c>.
        /// </summary>
        [Theory]
        [InlineData("https://json-schema.org/draft/2020-12/schema", "\"$anchor\": \"day\"")]
        [InlineData("http://json-schema.org/draft-07/schema#", "\"$id\": \"#day\"")]
        public void AnAnchorNamesTheNodeItSitsOn(string dialect, string anchor)
        {
            var schema = $$"""
            {
              "$schema": "{{dialect}}",
              "definitions": { "d": { {{anchor}}, "type": "string", "pattern": "{{DatePattern}}" } },
              "properties": { "at": { "$ref": "#day" } }
            }
            """;

            Compile(schema).Derive(null).RepresentationOf(JsonDocumentPath.Root.Property("at"))
                .Should().Be(CosmosTemporalForms.Iso8601Date);
        }

        /// <summary>
        /// A pointer token carrying a <c>/</c> or a <c>~</c> is escaped, and is unescaped before it names
        /// a member.
        /// </summary>
        [Fact]
        public void APointerUnescapesItsTokens()
        {
            var schema = $$"""
            {
              "$defs": { "a/b~c": { "type": "string", "pattern": "{{DatePattern}}" } },
              "properties": { "at": { "$ref": "#/$defs/a~1b~0c" } }
            }
            """;

            Compile(schema).Derive(null).RepresentationOf(JsonDocumentPath.Root.Property("at"))
                .Should().Be(CosmosTemporalForms.Iso8601Date);
        }

        /// <summary>
        /// An <c>$id</c> inside a <c>const</c> is a string in a value, not a resource a reference can
        /// name.
        /// </summary>
        [Fact]
        public void AnIdInsideDataIsNotAResource()
        {
            var schema = $$"""
            {
              "properties": {
                "sample": { "const": { "$id": "https://example.test/fake", "type": "string", "pattern": "{{DatePattern}}" } },
                "at": { "$ref": "https://example.test/fake" }
              }
            }
            """;

            Compile(schema).Derive(null).RepresentationOf(JsonDocumentPath.Root.Property("at"))
                .Should().BeNull("a const holds data, and nothing in data is a schema");
        }

        [Fact]
        public void ARecursiveReferenceTerminates()
        {
            const string Recursive = """
            {
              "$defs": { "node": { "type": "object", "properties": { "child": { "$ref": "#/$defs/node" },
                                                                     "id": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } } } },
              "$ref": "#/$defs/node"
            }
            """;

            var theory = Compile(Recursive);

            theory.Rules.Should().NotBeEmpty();
            theory.Derive(null).RepresentationOf(JsonDocumentPath.Root.Property("id"))
                .Should().Be(CosmosTemporalForms.Iso8601Date);
        }

        /// <summary>
        /// The two keywords that key a constraint on a property merely being there, and the one shape
        /// of <c>not</c> whose negation is a conjunction.
        /// </summary>
        [Fact]
        public void PresenceKeyedConditionalsAndANegationAreRead()
        {
            var a = JsonDocumentPath.Root.Property("a");
            var b = JsonDocumentPath.Root.Property("b");
            var k = JsonDocumentPath.Root.Property("k");

            // dependentRequired: b is there whenever a is, and not before.
            var dependent = Compile("""{ "dependentRequired": { "a": ["b"] } }""");

            dependent.Derive(null).Knows(new JsonFact(b, new JsonClaim.Present())).Should().BeFalse();
            dependent.Derive(new[] { new JsonFact(a, new JsonClaim.Present()) })
                .Knows(new JsonFact(b, new JsonClaim.Present())).Should().BeTrue();

            // dependentSchemas: the same trigger, carrying a whole subschema.
            var schemas = Compile("""
            { "dependentSchemas": { "a": { "properties": { "b": { "type": "string",
                "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } } } } }
            """);

            schemas.Derive(null).RepresentationOf(b).Should().BeNull();
            schemas.Derive(new[] { new JsonFact(a, new JsonClaim.Present()) }).RepresentationOf(b)
                .Should().Be(CosmosTemporalForms.Iso8601Date);

            // not: failing {properties: {k: {const: "A"}}} means k is there and is not "A" -- the
            // negation of the schema, which is vacuous on an absent k, rather than of the atom.
            var negated = Compile("""{ "not": { "properties": { "k": { "const": "A" } } } }""").Derive(null);

            negated.Knows(new JsonFact(k, new JsonClaim.Present())).Should().BeTrue();
            negated.Knows(new JsonFact(k, new JsonClaim.NotEqualTo("A"))).Should().BeTrue();
            negated.Knows(new JsonFact(k, new JsonClaim.NotEqualTo("B"))).Should().BeFalse();

            // Two constraints under a not is a disjunction over which of them failed, and yields none.
            Compile("""{ "not": { "properties": { "k": { "const": "A" }, "j": { "const": "B" } } } }""")
                .Derive(null).Knows(new JsonFact(k, new JsonClaim.Present())).Should().BeFalse();

            // A not inside a property constrains that property's object, which a document need not have:
            // its k is there only where the object is.
            var o = JsonDocumentPath.Root.Property("o");
            var nested = Compile("""{ "properties": { "o": { "not": { "properties": { "k": { "const": "A" } } } } } }""");

            nested.Derive(null).Knows(new JsonFact(o.Property("k"), new JsonClaim.Present())).Should().BeFalse("a document without o satisfies the schema");
            nested.Derive(new[] { new JsonFact(o, new JsonClaim.Present()) }).Knows(new JsonFact(o.Property("k"), new JsonClaim.Present())).Should().BeTrue();
            nested.Derive(new[] { new JsonFact(o, new JsonClaim.Present()) }).Knows(new JsonFact(o.Property("k"), new JsonClaim.NotEqualTo("A"))).Should().BeTrue();
        }

        /// <summary>
        /// Keywords that constrain nothing this model can state, and one that quietly unstates a type.
        /// </summary>
        [Fact]
        public void WhatIsNotInterpretedStatesNothing()
        {
            // OpenAPI 3.0 puts nullability beside the type rather than inside it.
            Compile("""{ "properties": { "a": { "type": "string", "nullable": true } } }""")
                .Derive(null).Knows(new JsonFact(JsonDocumentPath.Root.Property("a"), new JsonClaim.OfType(JsonType.String)))
                .Should().BeFalse("a stored null conforms to it, so the type is not what the schema claimed");

            // 2020-12 spells the same thing as a union, and a union states only what its members agree on.
            Compile("""{ "properties": { "a": { "type": ["string", "null"] } } }""")
                .Derive(null).Knows(new JsonFact(JsonDocumentPath.Root.Property("a"), new JsonClaim.OfType(JsonType.String)))
                .Should().BeFalse();

            // $defs is a place to put schemas, not a constraint on the document, so nothing under it
            // becomes a fact about a path of the same name.
            Compile("""{ "$defs": { "a": { "type": "string" } } }""")
                .Derive(null).Knows(new JsonFact(JsonDocumentPath.Root.Property("a"), new JsonClaim.OfType(JsonType.String)))
                .Should().BeFalse();

            // Constraints with no claim in the model, and applicators not interpreted, are ignored
            // rather than refused -- a schema carrying them still yields what it does say.
            var mixed = Compile("""
            {
              "properties": { "a": { "type": "string", "minLength": 3 },
                              "b": { "type": "integer", "minimum": 0 } },
              "additionalProperties": false,
              "patternProperties": { "^x": { "type": "string" } },
              "dependentRequired": { "a": ["b"] },
              "not": { "properties": { "c": { "type": "string" } } }
            }
            """).Derive(null);

            mixed.Knows(new JsonFact(JsonDocumentPath.Root.Property("a"), new JsonClaim.OfType(JsonType.String))).Should().BeTrue();
            mixed.Knows(new JsonFact(JsonDocumentPath.Root.Property("b"), new JsonClaim.OfType(JsonType.Integer))).Should().BeTrue();
            mixed.Knows(new JsonFact(JsonDocumentPath.Root.Property("c"), new JsonClaim.OfType(JsonType.String))).Should().BeFalse(
                "a negated schema states nothing, and reading it as though it did would invert the claim");
        }

        [Fact]
        public void AnUnreadableSchemaIsNoFactsRatherThanAFailure()
        {
            CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("[]"))
                .Should().BeEmpty("a declaration meant to add pushdowns must never be a reason a query stops working");

            Compile("""{ "type": "object", "properties": { "a": { "minimum": 3, "maxLength": 9 } } }""")
                .Derive(null).RepresentationOf(JsonDocumentPath.Root.Property("a")).Should().BeNull();
        }

        /// <summary>
        /// Two types beside each other state what both agree on, and an integer and a number agree on
        /// a number. Two disjoint types still state nothing. #217.
        /// </summary>
        [Theory]
        [InlineData("""["integer", "number"]""", true)]
        [InlineData("""["number", "integer"]""", true)]
        [InlineData("""["integer", "number", "null"]""", true)]
        [InlineData("""["string", "number"]""", false)]
        public void AnIntegerBesideANumberIsANumber(string types, bool number)
        {
            var path = JsonDocumentPath.Root.Property("n");
            var facts = Facts("""{ "properties": { "n": { "type": """ + types + """ } } }""");

            facts.Knows(new JsonFact(path, new JsonClaim.OfType(JsonType.Number, OrNull: true))).Should().Be(number, types);
        }


    }

}
