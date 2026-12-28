using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Sql;

using FluentAssertions;

using org.apache.calcite.sql.type;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Client
{

    /// <summary>
    /// Covers the reading of a returned JSON value into the representation Calcite holds a value of that
    /// SQL type in.
    /// </summary>
    /// <remarks>
    /// The assertions are mostly about the <em>type</em> of what comes back rather than its value, and
    /// that is the point. A row of CLR primitives would compile and then fail at the first Calcite
    /// operator that casts, which is a long way from here; asserting the box is what keeps that from
    /// being discovered at run time.
    /// </remarks>
    public class CosmosJsonTests
    {

        static JsonElement Value(string json) => JsonDocument.Parse(json).RootElement;

        static object? Read(string json, SqlTypeName typeName) => CosmosJson.GetValue(Value(json), typeName);

        // ── What this reads at all ──────────────────────────────────────────────────

        /// <summary>
        /// <c>CanRead</c> answers for every SQL type exactly what <c>GetValue</c> does, and the list
        /// is Calcite's rather than one written here.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>This is what makes <c>CanRead</c> a claim about the reader rather than a second list
        /// beside it.</b> The two are separate switches on purpose — the reader is on the per-value
        /// path and a table of delegates would price every row for a question asked once per
        /// statement — so the thing that keeps them the same switch is this walk over
        /// <c>SqlTypeName.values()</c>. A type added to one and not the other fails here, which is the
        /// failure this whole guard exists to move earlier.
        /// </para>
        /// <para>
        /// The probe value is a JSON string, so a readable type may still refuse it — reading
        /// <c>"x"</c> as an <c>INTEGER</c> is a failure about the <em>value</em>. Only the
        /// <em>no reading</em> message is the answer being compared, which is why that message has one
        /// spelling and both sides use it.
        /// </para>
        /// <para>
        /// Calcite carried 57 type names when this was written and 32 of them have no reading here:
        /// thirteen intervals, four unsigned integers, three further temporal spellings, and the rest
        /// internal things no column is ever typed. None of them is reachable through a pushed
        /// projection today — <c>GEOMETRY</c> was, which is #149 — so what this pins is the boundary
        /// rather than a live gap.
        /// </para>
        /// </remarks>
        [Fact]
        public void EveryTypeAgreesWithWhatCanReadSays()
        {
            var values = (SqlTypeName[])SqlTypeName.values();

            values.Should().HaveCountGreaterThan(40, "this walks Calcite's own enumeration rather than a list of its own");

            foreach (var type in values)
            {
                bool hasReading;

                try
                {
                    CosmosJson.GetValue(Value("\"x\""), type);
                    hasReading = true;
                }
                catch (CosmosMaterializationException e)
                {
                    // A readable type may still refuse this particular value; only the absence of a
                    // reading is what is being compared.
                    hasReading = e.Message.Contains("No Cosmos JSON reading") == false;
                }

                CosmosJson.CanRead(type).Should().Be(hasReading, "for " + type.name());
            }
        }

        /// <summary>
        /// A collection is readable only where its element type is, the failure otherwise arriving one
        /// level down.
        /// </summary>
        /// <remarks>
        /// The elements are held as Calcite holds them, none read to its type — see
        /// <see cref="ShouldHoldAnArraysElementsAsCalcitesOwnPathReadDoes"/> — but an element type with no
        /// reading is still an unreadable column, and the reader refuses it as <c>CanRead</c> does, an
        /// empty array's too. Where no element type is given there is nothing to refuse.
        /// </remarks>
        [Fact]
        public void ACollectionIsReadableOnlyWhereItsElementIs()
        {
            CosmosJson.CanRead(SqlTypeName.ARRAY, SqlTypeName.VARCHAR).Should().BeTrue();
            CosmosJson.CanRead(SqlTypeName.ARRAY, SqlTypeName.INTERVAL_DAY).Should().BeFalse();
            CosmosJson.CanRead(SqlTypeName.MULTISET, SqlTypeName.INTERVAL_DAY).Should().BeFalse();

            CosmosJson.CanRead(SqlTypeName.ARRAY).Should().BeTrue("an element type nobody named has nothing to refuse");

            var act = () => CosmosJson.GetValue(Value("[]"), SqlTypeName.ARRAY, SqlTypeName.INTERVAL_DAY);
            act.Should().Throw<CosmosMaterializationException>("the reader and CanRead agree").WithMessage("*No Cosmos JSON reading*");
        }

        /// <summary>
        /// <c>CanRefuse</c> says of every readable type what the reader does: whether some value of the
        /// kind it reads is refused; and of a collection of each, whether some element is.
        /// </summary>
        /// <remarks>
        /// A refusal of the kind — <c>"x"</c> read as an <c>INTEGER</c>, "Expected a JSON number" — is
        /// not one: the service's guard sends such a value as null. A refusal of the value is the rest,
        /// and the values tried are the ones each reading has a refusal for: 2^63 written whole, 1E+19
        /// and 42.5 for the integral widths, text that is no date, UUID, GeoJSON or base64. A
        /// collection's guard is the collection's, <c>(IS_ARRAY(c.x) ? c.x : null)</c>, so an element of
        /// another kind arrives as it is: each value is tried as an array's one element, and none is
        /// refused, the array being held as Calcite holds it.
        /// </remarks>
        [Fact]
        public void EveryTypeAgreesWithWhatCanRefuseSays()
        {
            string[] values =
            [
                "9223372036854775808", "1e19", "42.5", "1e308", "-0.0", "0",
                "\"x\"", "\"!!\"", "\"\"", "\"2026-10-20\"", "\"12:00:00\"",
                "true", "{}", "{\"type\":\"Point\"}", "[]", "[1.5]", "[\"x\"]",
            ];

            foreach (var type in (SqlTypeName[])SqlTypeName.values())
            {
                if (CosmosJson.CanRead(type) == false)
                {
                    CosmosJson.CanRefuse(type).Should().BeTrue("a type with no reading refuses everything: " + type.name());
                    CosmosJson.CanRefuse(SqlTypeName.ARRAY, type).Should().BeTrue("nor has a collection of it: " + type.name());
                    continue;
                }

                var refused = values.Where(json => RefusesTheValue(json, type, null)).ToList();
                CosmosJson.CanRefuse(type).Should().Be(refused.Count > 0, $"for {type.name()}, which refused {string.Join(", ", refused)}");

                foreach (var collection in new[] { SqlTypeName.ARRAY, SqlTypeName.MULTISET })
                {
                    var elements = values.Where(json => RefusesAnElement("[" + json + "]", collection, type)).ToList();
                    CosmosJson.CanRefuse(collection, type).Should().Be(elements.Count > 0, $"for {collection.name()} of {type.name()}, which refused the elements {string.Join(", ", elements)}");
                }
            }

            RefusesAnElement("[1]", SqlTypeName.ARRAY, SqlTypeName.VARCHAR).Should().BeFalse("an element is held as Calcite holds it, and converted where Calcite reads it");
            CosmosJson.CanRefuse(SqlTypeName.ARRAY).Should().BeFalse("an element type nobody named refuses nothing");

            static bool RefusesAnElement(string json, SqlTypeName type, SqlTypeName component)
            {
                try
                {
                    CosmosJson.GetValue(Value(json), type, component);
                    return false;
                }
                catch (CosmosMaterializationException)
                {
                    return true;
                }
            }

            static bool RefusesTheValue(string json, SqlTypeName type, SqlTypeName? component)
            {
                try
                {
                    CosmosJson.GetValue(Value(json), type, component);
                    return false;
                }
                catch (CosmosMaterializationException e)
                {
                    return e.Message.StartsWith("Expected a", StringComparison.Ordinal) == false;
                }
            }
        }

        /// <remarks>
        /// The two types a container has to earn, asserted by name because each arrived with a defect
        /// of its own: #150 for the UUID's box, #149 for the geography's absence.
        /// </remarks>
        [Fact]
        public void TheEarnedTypesAreReadable()
        {
            CosmosJson.CanRead(SqlTypeName.UUID).Should().BeTrue();
            CosmosJson.CanRead(SqlTypeName.GEOMETRY).Should().BeTrue();
        }

        /// <remarks>
        /// A promoted declared-path column is typed <c>VARIANT</c> (ikvmnet/calcite-cosmos#163), and
        /// Calcite's runtime carries a VARIANT column as a
        /// <c>org.apache.calcite.runtime.variant.VariantValue</c> — the raw object an <c>ANY</c> value is
        /// throws when a predicate over the column is evaluated in process rather than pushed. Each
        /// scalar the service holds at a partition key reads as one; a JSON null is SQL NULL and reads
        /// as a bare null.
        /// </remarks>
        [Fact]
        public void AVariantScalarReadsAsAVariantValue()
        {
            foreach (var json in new[] { "\"bikes\"", "30", "30.5", "true", "false" })
                Read(json, SqlTypeName.VARIANT)
                    .Should().BeAssignableTo<org.apache.calcite.runtime.variant.VariantValue>("for " + json);

            Read("null", SqlTypeName.VARIANT).Should().BeNull("a JSON null is SQL NULL, carried as a bare null");
        }

        // -- Writing a geography back out ----------------------------------------------------------

        /// <summary>
        /// A geometry converts to the GeoJSON object a Cosmos statement means by a geography.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The other direction of <c>GetGeography</c>, and the one a bound parameter needs: a
        /// geography in a statement <em>is</em> a GeoJSON object, so a constant is written into the
        /// SQL as one and a parameter has to be bound as the same thing. Left as the geometry, the
        /// SDK's serializer wrote the IKVM object graph instead (#154).
        /// </para>
        /// <para>
        /// Nested dictionaries and lists rather than one serializer's own tree, because which
        /// serializer the client carries is the caller's choice — asserted through both.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("{\"type\":\"Point\",\"coordinates\":[-111.5,38.3]}")]
        [InlineData("{\"type\":\"Polygon\",\"coordinates\":[[[0.0,0.0],[1.0,0.0],[1.0,1.0],[0.0,1.0],[0.0,0.0]]]}")]
        [InlineData("{\"type\":\"GeometryCollection\",\"geometries\":[{\"type\":\"Point\",\"coordinates\":[1.0,2.0]},{\"type\":\"LineString\",\"coordinates\":[[0.0,0.0],[1.0,1.0]]}]}")]
        public void AGeometryWritesAsItsGeoJson(string geoJson)
        {
            var geometry = Apache.Calcite.Geography.Runtime.GeographyFunctions.FromGeoJson(geoJson);
            var value = CosmosJson.ToGeoJsonValue(geometry);

            Newtonsoft.Json.JsonConvert.SerializeObject(value).Should().Be(geoJson);

            using var round = System.Text.Json.JsonDocument.Parse(
                Newtonsoft.Json.JsonConvert.SerializeObject(value));

            CosmosJson.GetValue(round.RootElement, SqlTypeName.GEOMETRY)
                .Should().BeAssignableTo<org.locationtech.jts.geom.Geometry>()
                .Which.equalsExact(geometry).Should().BeTrue("what is sent is what would be read back");
        }

        /// <summary>
        /// The <c>crs</c> member the writer adds is dropped, and only at the top level because that is
        /// the only place it appears.
        /// </summary>
        /// <remarks>
        /// <c>AsGeoJson</c> writes <c>"crs":{"type":"name","properties":{"name":"EPSG:4326"}}</c>
        /// beside the shape. A geography is WGS84 and has no second reference system to be in, so it
        /// says nothing; what decides it is that the constant form — whose every emitted shape has been
        /// executed against an account — carries the caller's own text and no <c>crs</c>. Sending one
        /// where the working spelling sends none would be a second convention, tested nowhere.
        /// </remarks>
        [Fact]
        public void TheReferenceSystemMemberIsDropped()
        {
            var geometry = Apache.Calcite.Geography.Runtime.GeographyFunctions.FromGeoJson(
                "{\"type\":\"Point\",\"coordinates\":[-111.5,38.3]}");

            Apache.Calcite.Geography.Runtime.GeographyFunctions.AsGeoJson(geometry)
                .Should().Contain("crs", "the writer adds one, which is what this is about");

            CosmosJson.ToGeoJsonValue(geometry).Should().BeOfType<Dictionary<string, object?>>()
                .Which.Should().NotContainKey("crs");
        }

        [Fact]
        public void NoGeometryAtAllIsRefused()
        {
            var act = () => CosmosJson.ToGeoJsonValue(null!);

            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void NoTypeAtAllIsNotReadable()
        {
            CosmosJson.CanRead((SqlTypeName?)null).Should().BeFalse();
            CosmosJson.CanRead((org.apache.calcite.rel.type.RelDataType?)null).Should().BeFalse();
        }

        [Fact]
        public void ShouldReadStringAsString()
        {
            Read("\"widget\"", SqlTypeName.VARCHAR).Should().Be("widget");
        }

        [Fact]
        public void ShouldReadBooleanAsJavaBoolean()
        {
            Read("true", SqlTypeName.BOOLEAN).Should().BeOfType<java.lang.Boolean>().And.Be(java.lang.Boolean.TRUE);
        }

        [Fact]
        public void ShouldReadIntegerAsJavaInteger()
        {
            Read("42", SqlTypeName.INTEGER).Should().BeOfType<java.lang.Integer>().And.Be(java.lang.Integer.valueOf(42));
        }

        [Fact]
        public void ShouldReadBigintAsJavaLong()
        {
            Read("1717171717", SqlTypeName.BIGINT).Should().BeOfType<java.lang.Long>().And.Be(java.lang.Long.valueOf(1717171717L));
        }

        [Fact]
        public void ShouldReadDoubleAsJavaDouble()
        {
            Read("1.5", SqlTypeName.DOUBLE).Should().BeOfType<java.lang.Double>().And.Be(java.lang.Double.valueOf(1.5d));
        }

        /// <remarks>
        /// A Cosmos number is an IEEE double, so an integral column legitimately arrives with a fractional
        /// part written out. It is the same value and reads as one.
        /// </remarks>
        [Fact]
        public void ShouldReadWholeNumberWithFractionalNotationAsInteger()
        {
            Read("42.0", SqlTypeName.INTEGER).Should().Be(java.lang.Integer.valueOf(42));
        }

        /// <remarks>
        /// Rounding here would answer a question the query did not ask. Refusing is the only reading that
        /// cannot be silently wrong.
        /// </remarks>
        [Fact]
        public void ShouldRefuseFractionalNumberAsInteger()
        {
            var act = () => Read("42.5", SqlTypeName.INTEGER);
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*not a whole number*");
        }

        [Fact]
        public void ShouldRefuseNumberOutsideTheRangeOfItsType()
        {
            var act = () => Read("2147483648", SqlTypeName.INTEGER);
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*outside the range*");
        }

        /// <remarks>
        /// <para>
        /// What a document written with 2^63 or 2^63 + 1 reads back as: Azure stores an integer outside
        /// int64 as a double and prints it <c>9.223372036854776E+18</c>, and the emulator returns the
        /// document whole as it was written. Neither is a <c>BIGINT</c>. The double 2^63 used to pass the
        /// range check, which compared with <c>(double)long.MaxValue</c> — 2^63 itself — and the cast
        /// then saturated it to <c>9223372036854775807</c>, a number the document does not hold.
        /// </para>
        /// <para>
        /// The same bound holds for every reading that comes through it, a <c>TIMESTAMP</c> stored as a
        /// number among them.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("9.223372036854776E+18", "BIGINT")]
        [InlineData("9223372036854775808", "BIGINT")]
        [InlineData("9223372036854775809", "BIGINT")]
        [InlineData("9223372036854775808.0", "BIGINT")]
        [InlineData("1E+19", "BIGINT")]
        [InlineData("1.8446744073709552E+19", "BIGINT")]
        [InlineData("-9.223372036854778E+18", "BIGINT")]
        [InlineData("9.223372036854776E+18", "TIMESTAMP")]
        [InlineData("2147483648.0", "INTEGER")]
        [InlineData("-2147483649.0", "INTEGER")]
        [InlineData("2147483648.0", "DATE")]
        [InlineData("32768.0", "SMALLINT")]
        [InlineData("128.0", "TINYINT")]
        public void ShouldRefuseAWholeDoubleOutsideTheRangeOfItsType(string json, string typeName)
        {
            var act = () => Read(json, SqlTypeName.valueOf(typeName));
            act.Should().Throw<CosmosMaterializationException>().WithMessage($"*'{json}' is outside the range of {typeName}*");
        }

        /// <remarks>
        /// And each width's own extremes still read, written as a double or as an integer. The least is
        /// -2^(k-1), which a double holds exactly: Azure prints -9223372036854775809, written, as
        /// <c>-9.223372036854776E+18</c>, which is <c>long.MinValue</c> exactly, so that reads.
        /// </remarks>
        [Theory]
        [InlineData("9223372036854775807", "BIGINT", 9223372036854775807L)]
        [InlineData("-9223372036854775808", "BIGINT", -9223372036854775808L)]
        [InlineData("-9.223372036854776E+18", "BIGINT", -9223372036854775808L)]
        [InlineData("9.223372036854775E+18", "BIGINT", 9223372036854774784L)]
        [InlineData("2147483647.0", "INTEGER", 2147483647L)]
        [InlineData("-2147483648.0", "INTEGER", -2147483648L)]
        [InlineData("32767.0", "SMALLINT", 32767L)]
        [InlineData("-128.0", "TINYINT", -128L)]
        public void ShouldReadAWholeNumberAtTheExtremesOfItsType(string json, string typeName, long expected)
        {
            var read = Read(json, SqlTypeName.valueOf(typeName));
            ((java.lang.Number)read!).longValue().Should().Be(expected);
        }

        /// <remarks>
        /// Built from the digits JSON carried rather than from a double, which is the whole point of a
        /// decimal.
        /// </remarks>
        [Fact]
        public void ShouldReadDecimalLosslessly()
        {
            Read("0.1234567890123456789012345", SqlTypeName.DECIMAL)
                .Should().BeOfType<java.math.BigDecimal>()
                .And.Subject.ToString().Should().Be("0.1234567890123456789012345");
        }

        /// <remarks>
        /// A container is schemaless and a property may hold a number where the plan expected text.
        /// Coercing it would make the row type a suggestion rather than a declaration.
        /// </remarks>
        [Fact]
        public void ShouldRefuseNumberAsString()
        {
            var act = () => Read("42", SqlTypeName.VARCHAR);
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*Expected a JSON string*");
        }

        [Fact]
        public void ShouldReadNullAsNull()
        {
            Read("null", SqlTypeName.VARCHAR).Should().BeNull();
        }

        /// <remarks>
        /// <para>
        /// Cosmos has no UUID type, so a column the plan types one is a string property whose spelling
        /// a container's declared facts pinned. The box is <c>org.apache.calcite.util.UuidValue</c>
        /// because that is what Calcite holds a <c>UUID</c> in, and the conversion is Calcite's own
        /// — <c>UuidValue.fromString</c>, which is the method <c>BuiltInMethod.UUID_FROM_STRING</c>
        /// names — so a pushed projection and the in-process cast it replaced cannot answer
        /// differently.
        /// </para>
        /// <para>
        /// <b>The class is asserted and not just the value</b>, because the two are indistinguishable
        /// everywhere but the one place it mattered: reading as the <c>java.util.UUID</c> inside the
        /// wrapper gave the right value in the wrong box, which only a single-column row ever cast
        /// (#150). See
        /// <see cref="Rel.Convert.CosmosToClrCursorConverterTests.ShouldReadALoneUuidColumn"/>.
        /// </para>
        /// </remarks>
        [Fact]
        public void ShouldReadStringAsUuidValue()
        {
            Read("\"123e4567-e89b-12d3-a456-426614174000\"", SqlTypeName.UUID)
                .Should().BeOfType<org.apache.calcite.util.UuidValue>()
                .And.Be(org.apache.calcite.util.UuidValue.fromString("123e4567-e89b-12d3-a456-426614174000"));
        }

        /// <remarks>
        /// Either spelling reads, which is what lets a container written in uppercase be projected on
        /// the same terms as one written in lowercase. The value is the same value.
        /// </remarks>
        [Fact]
        public void ShouldReadEitherSpellingAsTheSameUuid()
        {
            Read("\"123E4567-E89B-12D3-A456-426614174000\"", SqlTypeName.UUID)
                .Should().Be(org.apache.calcite.util.UuidValue.fromString("123e4567-e89b-12d3-a456-426614174000"));
        }

        /// <summary>
        /// Every shape <c>CosmosStoredForms</c> recognises reads back, which is what lets a projection
        /// hand the stored text over untouched.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the measurement the brace and hyphenless forms rest on, and it is a claim about
        /// the <em>reader</em> rather than about the pattern table: <c>CosmosRexTranslator</c> renders
        /// <c>CAST(&lt;path&gt; AS UUID)</c> as the raw path, so whatever a form admits has to be
        /// something this converts. All four shapes are, in either case.
        /// </para>
        /// <para>
        /// The two refused are why <c>urn:uuid:</c> and the parenthesised spelling are not forms: each
        /// is as canonical and as sortable as the others, and a projection over one would raise at
        /// read time rather than answer.
        /// </para>
        /// </remarks>
        [Fact]
        public void ShouldReadEverySpellingThisRecognises()
        {
            var expected = org.apache.calcite.util.UuidValue.fromString("0123456f-89ab-7cde-8f01-23456789abcd");

            foreach (var text in new[]
            {
                "0123456f-89ab-7cde-8f01-23456789abcd",
                "{0123456f-89ab-7cde-8f01-23456789abcd}",
                "0123456f89ab7cde8f0123456789abcd",
                "{0123456f89ab7cde8f0123456789abcd}",
                "0123456F-89AB-7CDE-8F01-23456789ABCD",
                "{0123456F89AB7CDE8F0123456789ABCD}",
            })
                Read($"\"{text}\"", SqlTypeName.UUID).Should().Be(expected, "for " + text);

            foreach (var text in new[]
            {
                "urn:uuid:0123456f-89ab-7cde-8f01-23456789abcd",
                "(0123456f-89ab-7cde-8f01-23456789abcd)",
            })
            {
                var act = () => Read($"\"{text}\"", SqlTypeName.UUID);

                act.Should().Throw<CosmosMaterializationException>("for " + text);
            }
        }

        [Fact]
        public void ShouldReadNullAsNullUuid()
        {
            Read("null", SqlTypeName.UUID).Should().BeNull();
        }

        /// <remarks>
        /// A document contradicting the declaration is the one thing the fact model cannot check in
        /// advance, so it fails rather than answering a null the query would take for a missing value.
        /// Calcite's own cast fails over the same input, which is the agreement that matters.
        /// </remarks>
        [Fact]
        public void ShouldRefuseAStringThatIsNotAUuid()
        {
            var act = () => Read("\"bikes\"", SqlTypeName.UUID);
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*not one*");
        }

        [Fact]
        public void ShouldRefuseANumberAsUuid()
        {
            var act = () => Read("30", SqlTypeName.UUID);
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*Expected a JSON string*");
        }

        [Fact]
        public void ShouldReadObjectAsJavaMapPreservingDocumentOrder()
        {
            var map = (java.util.Map)Read("""{ "b": 1, "a": "x" }""", SqlTypeName.MAP)!;

            map.size().Should().Be(2);
            map.get("a").Should().Be("x");
            map.get("b").Should().Be(java.lang.Long.valueOf(1L));
            ((string)map.keySet().toArray()[0]).Should().Be("b");
        }

        [Fact]
        public void ShouldReadArrayAsJavaList()
        {
            const string json = """[ 1, "two", null ]""";

            Held(Read(json, SqlTypeName.ARRAY)).Should().Equal(Held(CalcitesPathRead(json)));
        }

        /// <summary>
        /// A collection holds, element for element, the value and the Java class Calcite's own
        /// <c>JSON_QUERY</c> holds over the same text, whatever element type the plan declared.
        /// </summary>
        /// <remarks>
        /// Calcite converts an element where it reads one and not here, so an element that contradicts
        /// the declared type is held and not refused: <c>2</c> in a <c>VARCHAR ARRAY</c>, 2.5 or an object in
        /// an <c>INTEGER ARRAY</c>. The expected list is Calcite's path read of the same text, taken as
        /// the test runs, so no class is named here and the test follows the build as the reading does.
        /// </remarks>
        [Theory]
        [InlineData("VARCHAR", """[ "a", 2 ]""")]
        [InlineData("INTEGER", """[ 1, 3000000000, 9223372036854775808, 2.5, true, null, { "a": 1 }, [ 1 ] ]""")]
        [InlineData("VARIANT", """[ "a", 1, { "a": 1 } ]""")]
        [InlineData("ANY", """[ 1, { "a": [ 1, 1.0 ] } ]""")]
        public void ShouldHoldAnArraysElementsAsCalcitesOwnPathReadDoes(string component, string json)
        {
            Held(CosmosJson.GetValue(Value(json), SqlTypeName.ARRAY, SqlTypeName.valueOf(component))).Should().Equal(Held(CalcitesPathRead(json)));
        }

        /// <summary>
        /// What Calcite's <c>JSON_QUERY</c> of the whole text returns under the plain accessor's clauses, through its own path
        /// read: the structure a <c>RETURNING</c> collection holds, or the text the plain accessor writes of it where
        /// <paramref name="written"/> says so.
        /// </summary>
        internal static object? CalcitesPathRead(string json, bool written = false) =>
            new org.apache.calcite.runtime.JsonFunctions.StatefulFunction().jsonQuery(json, "$", org.apache.calcite.sql.SqlJsonQueryWrapperBehavior.WITHOUT_ARRAY,
                org.apache.calcite.sql.SqlJsonQueryEmptyOrErrorBehavior.NULL, org.apache.calcite.sql.SqlJsonQueryEmptyOrErrorBehavior.NULL, written);

        /// <summary>The elements of a list, each with the Java class it is held in, and those inside one that holds others.</summary>
        internal static List<string> Held(object? list) => [.. ((java.util.List)list!).toArray().Select(Shown)];

        static string Shown(object? value) => value switch
        {
            null => "null",
            java.util.List list => "[" + string.Join(", ", list.toArray().Select(Shown)) + "]",
            java.util.Map map => "{" + string.Join(", ", map.entrySet().toArray().Cast<java.util.Map.Entry>().Select(e => Shown(e.getKey()) + "=" + Shown(e.getValue()))) + "}",
            _ => value.GetType().Name + ":" + value,
        };

        /// <summary>
        /// The box a <c>VARIANT</c> is read into rounds, where it is cast to a whole number, as the mode the reader was handed
        /// says, and as Calcite's default type system does, toward zero, where it was handed none.
        /// </summary>
        [Theory]
        [InlineData("2.5", "DOWN", 2L)]
        [InlineData("2.9", "DOWN", 2L)]
        [InlineData("-2.5", "DOWN", -2L)]
        [InlineData("-0.5", "DOWN", 0L)]
        [InlineData("2.1", "UP", 3L)]
        [InlineData("-2.1", "UP", -3L)]
        public void AVariantsBoxRoundsAsTheReaderIsTold(string json, string mode, long whole)
        {
            var rounding = java.math.RoundingMode.valueOf(mode);
            var row = Value("{\"n\":" + json + "}");
            long Whole(object? box) => ((java.lang.Long)((org.apache.calcite.runtime.variant.VariantValue)box!).cast(
                new org.apache.calcite.runtime.rtti.BasicSqlTypeRtti(org.apache.calcite.runtime.rtti.RuntimeTypeInformation.RuntimeSqlTypeName.BIGINT))).longValue();

            Whole(CosmosJson.GetProperty(row, "n", SqlTypeName.VARIANT, null, null, rounding)).Should().Be(whole);
            Whole(CosmosJson.GetPath(row, CosmosPath.Root("c").Property("n").Segments, SqlTypeName.VARIANT, null, rounding)).Should().Be(whole);
            Whole(CosmosJson.GetValue(Value(json), SqlTypeName.VARIANT, null, rounding)).Should().Be(whole);

            if (mode == "DOWN")
            {
                Whole(CosmosJson.GetProperty(row, "n", SqlTypeName.VARIANT)).Should().Be(whole);
                Whole(CosmosJson.GetPath(row, CosmosPath.Root("c").Property("n").Segments, SqlTypeName.VARIANT)).Should().Be(whole);
                Whole(CosmosJson.GetValue(Value(json), SqlTypeName.VARIANT)).Should().Be(whole);
            }
        }

        /// <summary>
        /// A JSON fragment reads as the text Calcite's own <c>JSON_QUERY</c> writes of it, at every depth: the members in the
        /// order they stand in, no character escaped but those JSON has to escape, a number spelled as Java spells it, the
        /// last of a member written twice, and no space.
        /// </summary>
        /// <remarks>
        /// Each is held to the text written out here and to what Calcite's function answers, the reader being that function's
        /// parse and write.
        /// </remarks>
        [Theory]
        [InlineData("""{"t":"é","u":"<>&"}""", """{"t":"é","u":"<>&"}""")]
        [InlineData("""{"t":"it's"}""", """{"t":"it's"}""")]
        [InlineData("""{"t":"a+b"}""", """{"t":"a+b"}""")]
        [InlineData("""{"t":"say \"x\""}""", """{"t":"say \"x\""}""")]
        [InlineData("""{"t":"😀"}""", """{"t":"😀"}""")]
        [InlineData("""{"t":"\u2028"}""", "{\"t\":\"\u2028\"}")]
        [InlineData("""{"t":"\u0001"}""", """{"t":"\u0001"}""")]
        [InlineData("""{"n":0.0001}""", """{"n":1.0E-4}""")]
        [InlineData("""{"n":10000000.5}""", """{"n":1.00000005E7}""")]
        [InlineData("""{"n":1E+30}""", """{"n":1.0E30}""")]
        [InlineData("""{"n":1.50}""", """{"n":1.5}""")]
        [InlineData("""{"n":-0.0}""", """{"n":-0.0}""")]
        [InlineData("""{"n":10000000000000000000}""", """{"n":10000000000000000000}""")]
        [InlineData("""{"a":1,"a":2}""", """{"a":2}""")]
        [InlineData("""[1, 2 ,{"x":null}]""", """[1,2,{"x":null}]""")]
        [InlineData("""{"it's":{"z":0.0001,"é":["a+b",1.50]},"a":1}""", """{"it's":{"z":1.0E-4,"é":["a+b",1.5]},"a":1}""")]
        [InlineData("{}", "{}")]
        [InlineData("[]", "[]")]
        public void AJsonFragmentReadsAsTheTextCalcitesOwnJsonQueryWrites(string json, string written)
        {
            CosmosJson.GetJsonTextProperty(Value("{\"o\":" + json + "}"), "o").Should().Be(written);
            CalcitesPathRead(json, written: true).Should().Be(written);
        }

        [Fact]
        public void ShouldReadNestedStructureUnderAny()
        {
            var map = (java.util.Map)Read("""{ "inner": { "n": 2 }, "list": [ true ] }""", SqlTypeName.ANY)!;

            ((java.util.Map)map.get("inner")).get("n").Should().Be(java.lang.Long.valueOf(2L));
            ((java.util.List)map.get("list")).get(0).Should().Be(java.lang.Boolean.TRUE);
        }

        /// <remarks>
        /// A whole JSON number reads as a Long so that an identifier or a count does not surface as a
        /// double. The choice is the value's, there being no schema to consult.
        /// </remarks>
        [Fact]
        public void ShouldReadWholeNumberUnderAnyAsLong()
        {
            Read("7", SqlTypeName.ANY).Should().BeOfType<java.lang.Long>();
            Read("7.25", SqlTypeName.ANY).Should().BeOfType<java.lang.Double>();
        }

        /// <remarks>
        /// Calcite's internal encoding, not a date object: days since 1970-01-01.
        /// </remarks>
        [Fact]
        public void ShouldReadIsoDateAsDayCount()
        {
            Read("\"1970-01-11\"", SqlTypeName.DATE).Should().Be(java.lang.Integer.valueOf(10));
        }

        [Fact]
        public void ShouldReadIsoTimestampAsEpochMilliseconds()
        {
            Read("\"1970-01-01T00:00:01Z\"", SqlTypeName.TIMESTAMP).Should().Be(java.lang.Long.valueOf(1000L));
        }

        /// <remarks>
        /// Cosmos elides a property whose value is undefined, so absence is the ordinary case rather than
        /// an exceptional one, and reads as SQL NULL.
        /// </remarks>
        [Fact]
        public void ShouldReadAbsentPropertyAsNull()
        {
            CosmosJson.GetProperty(Value("""{ "id": "a" }"""), "missing", SqlTypeName.VARCHAR).Should().BeNull();
        }

        [Fact]
        public void ShouldReadPresentPropertyByName()
        {
            CosmosJson.GetProperty(Value("""{ "id": "a" }"""), "id", SqlTypeName.VARCHAR).Should().Be("a");
        }

        [Fact]
        public void ShouldRefuseARowThatIsNotAnObject()
        {
            var act = () => CosmosJson.GetProperty(Value("42"), "id", SqlTypeName.VARCHAR);
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*Expected a JSON object for the row*");
        }

        // ── Rendering a value as text ────────────────────────────────────────────
        //
        // What a projection that dropped a CAST(… AS VARCHAR) reads back with. The expected strings
        // are not this method's invention: each is what the in-process plan returns for that document,
        // measured against the emulator, and the table is in DESIGN.md. A change here that these do
        // not catch is a change the differential oracle will.

        [Fact]
        public void ShouldRenderAStringAsItself()
        {
            CosmosJson.GetText(Value("\"bikes\"")).Should().Be("bikes");
        }

        [Fact]
        public void ShouldRenderAnIntegralNumberWithoutAFraction()
        {
            CosmosJson.GetText(Value("30")).Should().Be("30");
        }

        [Fact]
        public void ShouldRenderAFractionalNumberAsJavaDoes()
        {
            CosmosJson.GetText(Value("30.7")).Should().Be("30.7");
        }

        /// <remarks>
        /// Java's rendering of a double, not the JSON text: <c>1e30</c> arrives written that way and
        /// comes back as <c>1.0E30</c>, which is what the in-process cast returns.
        /// </remarks>
        [Fact]
        public void ShouldRenderALargeNumberInJavaNotation()
        {
            CosmosJson.GetText(Value("1e30")).Should().Be("1.0E30");
        }

        /// <remarks>
        /// Lower case, which is Java's and not SQL's — a <c>BOOLEAN</c> column renders <c>TRUE</c>.
        /// This is a rendering of an <c>ANY</c> value and follows the box it is held in.
        /// </remarks>
        [Fact]
        public void ShouldRenderABooleanInLowerCase()
        {
            CosmosJson.GetText(Value("true")).Should().Be("true");
        }

        /// <remarks>
        /// Java's collection rendering rather than JSON's: no quotes, and a space after each comma.
        /// </remarks>
        [Fact]
        public void ShouldRenderAnArrayAsAJavaList()
        {
            CosmosJson.GetText(Value("""["x","y"]""")).Should().Be("[x, y]");
        }

        [Fact]
        public void ShouldRenderAnObjectAsAJavaMap()
        {
            CosmosJson.GetText(Value("""{ "v": "bikes" }""")).Should().Be("{v=bikes}");
        }

        [Fact]
        public void ShouldRenderJsonNullAsNull()
        {
            CosmosJson.GetText(Value("null")).Should().BeNull();
        }

        [Fact]
        public void ShouldRenderAnAbsentPropertyAsNull()
        {
            CosmosJson.GetTextProperty(Value("""{ "id": "a" }"""), "missing").Should().BeNull();
        }

        [Fact]
        public void ShouldRenderAPresentPropertyByName()
        {
            CosmosJson.GetTextProperty(Value("""{ "n": 30 }"""), "n").Should().Be("30");
        }

        [Fact]
        public void ShouldRefuseARowThatIsNotAnObjectWhenRendering()
        {
            var act = () => CosmosJson.GetTextProperty(Value("42"), "id");
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*Expected a JSON object for the row*");
        }

        /// <remarks>
        /// The reading is per ordinal and does not change what a declared column does: a <c>VARCHAR</c>
        /// column reached the ordinary way still refuses a number rather than coercing it, which is what
        /// keeps the row type from becoming a suggestion.
        /// </remarks>
        [Fact]
        public void RenderingDoesNotLoosenTheTypedReading()
        {
            var act = () => CosmosJson.GetValue(Value("30"), SqlTypeName.VARCHAR);
            act.Should().Throw<CosmosMaterializationException>().WithMessage("*Expected a JSON string*");
        }

        // ── Text that is not UTF-8 ──────────────────────────────────────────────────

        /// <summary>
        /// Parses JSON text in which each <c>&lt;HH HH&gt;</c> stands for those raw bytes, as Azure stores and
        /// returns what a client wrote that way (<c>Service.MalformedTextIsStoredAsWritten</c>).
        /// </summary>
        static JsonElement Bytes(string template)
        {
            var bytes = new List<byte>();

            // Text between the groups is encoded a run at a time, so that a pair of surrogates is one character.
            for (var at = 0; at < template.Length;)
            {
                var open = template.IndexOf('<', at);
                if (open < 0)
                    open = template.Length;

                bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(template[at..open]));
                if (open == template.Length)
                    break;

                var close = template.IndexOf('>', open);
                foreach (var hex in template[(open + 1)..close].Split(' '))
                    bytes.Add(Convert.ToByte(hex, 16));

                at = close + 1;
            }

            // Parsing does not decode, so the document is accepted as the service's page is.
            return JsonDocument.Parse(bytes.ToArray()).RootElement.Clone();
        }

        /// <summary>
        /// The document column, read as the text the service sent, refuses a document holding bytes that are not
        /// UTF-8, and says which column, which document, where in it, and which bytes: the decoder's own error named
        /// none of them.
        /// </summary>
        [Fact]
        public void TheDocumentColumnRefusesTextThatIsNotUtf8ByName()
        {
            var row = Bytes("""{"DOC":{"id":"raw","pk":"a","s":"x<ED A0 80>y"},"id":"raw"}""");

            var act = () => CosmosJson.GetJsonProperty(row, "DOC", ["id"]);

            act.Should().Throw<CosmosMaterializationException>()
                .WithMessage("""Column 'DOC' of document "raw" holds text that is not UTF-8 at $.s: the bytes ED A0 80 in "x\xED\xA0\x80y". Cosmos DB stores the bytes*""")
                .WithInnerException<InvalidOperationException>();
        }

        /// <summary>
        /// Where the row holds no column bound to the <c>id</c>, the document column's own <c>id</c> names it.
        /// </summary>
        [Fact]
        public void TheDocumentIsNamedFromInsideTheDocumentColumn()
        {
            var row = Bytes("""{"DOC":{"id":"raw","s":"<FF>"}}""");

            var act = () => CosmosJson.GetJsonProperty(row, "DOC", ["DOC", "id"]);

            act.Should().Throw<CosmosMaterializationException>().WithMessage("""Column 'DOC' of document "raw" holds text that is not UTF-8 at $.s: the bytes FF in "\xFF".*""");
        }

        /// <summary>
        /// Every invalid sequence Azure was measured to store as written is refused, by every reading that decodes a
        /// string: a WTF-8 surrogate of either half, a CESU-8 pair, a byte no sequence begins with, an overlong form
        /// and a lone continuation byte (<c>reports/verify-bytes.md</c> §2.1). A lenient decoder reads each as one to
        /// six U+FFFD, which compares nothing like the bytes the service compares.
        /// </summary>
        [Theory]
        [InlineData("x<ED A0 80>y", "ED A0 80")]
        [InlineData("<ED B0 80>", "ED B0 80")]
        [InlineData("<ED A0 BD ED B8 80>", "ED A0 BD ED B8 80")]
        [InlineData("x<FF>y", "FF")]
        [InlineData("<C0 AF>", "C0 AF")]
        [InlineData("<80>", "80")]
        [InlineData("é<80>", "80")]
        public void EveryReadingRefusesEveryInvalidSequenceByName(string text, string invalid)
        {
            var row = Bytes("{\"id\":\"bad\",\"s\":\"" + text + "\"}");
            var expected = $"Column 's' of document \"bad\" holds text that is not UTF-8 at $: the bytes {invalid} in *";

            ((Action)(() => CosmosJson.GetProperty(row, "s", SqlTypeName.VARCHAR, null, ["id"]))).Should().Throw<CosmosMaterializationException>().WithMessage(expected);
            ((Action)(() => CosmosJson.GetProperty(row, "s", SqlTypeName.ANY, null, ["id"]))).Should().Throw<CosmosMaterializationException>().WithMessage(expected);
            ((Action)(() => CosmosJson.GetProperty(row, "s", SqlTypeName.VARIANT, null, ["id"]))).Should().Throw<CosmosMaterializationException>().WithMessage(expected);
            ((Action)(() => CosmosJson.GetProperty(row, "s", SqlTypeName.TIMESTAMP, null, ["id"]))).Should().Throw<CosmosMaterializationException>().WithMessage(expected);
            ((Action)(() => CosmosJson.GetTextProperty(row, "s", ["id"]))).Should().Throw<CosmosMaterializationException>().WithMessage(expected);
            ((Action)(() => CosmosJson.GetJsonProperty(row, "s", ["id"]))).Should().Throw<CosmosMaterializationException>().WithMessage(expected);
        }

        /// <summary>
        /// A property name is text too, and reading an object as a map decodes its names.
        /// </summary>
        [Fact]
        public void AnObjectRefusesANameThatIsNotUtf8()
        {
            var row = Bytes("""{"o":{"ok":1,"k<FF>":2}}""");

            var act = () => CosmosJson.GetProperty(row, "o", SqlTypeName.MAP, null);

            act.Should().Throw<CosmosMaterializationException>().WithMessage("""Column 'o' holds text that is not UTF-8 at $, in a property name: the bytes FF in "k\xFF".*""");
        }

        /// <summary>
        /// A JSON fragment holding text that is not UTF-8 is refused by name, as every other reading refuses it, where a
        /// lenient writer would answer an escaped U+FFFD for each byte; one of valid text is written.
        /// </summary>
        [Fact]
        public void AJsonFragmentRefusesTextThatIsNotUtf8RatherThanReplacingIt()
        {
            var row = Bytes("""{"id":"nested","o":{"n":[1,{"t":"x<ED A0 80>y"}]},"p":{"t":"é"}}""");

            var act = () => CosmosJson.GetJsonTextProperty(row, "o", ["id"]);

            act.Should().Throw<CosmosMaterializationException>().WithMessage("""Column 'o' of document "nested" holds text that is not UTF-8 at $.n[1].t: the bytes ED A0 80 in "x\xED\xA0\x80y".*""");
            CosmosJson.GetJsonTextProperty(row, "p", ["id"]).Should().NotContain("\uFFFD");
        }

        /// <summary>
        /// A point read's row is the document, so its <c>id</c> is known whatever the statement selects, and the path
        /// read is what is named.
        /// </summary>
        [Fact]
        public void APointReadNamesThePathAndTheDocument()
        {
            var document = Bytes("""{"id":"cesu","o":{"a b":["ok","<ED A0 BD ED B8 80>"]}}""");
            Apache.Calcite.Cosmos.Adapter.Sql.CosmosPathSegment[] path = [Apache.Calcite.Cosmos.Adapter.Sql.CosmosPathSegment.Property("o"), Apache.Calcite.Cosmos.Adapter.Sql.CosmosPathSegment.Property("a b")];

            var act = () => CosmosJson.GetPath(document, path, SqlTypeName.ARRAY, SqlTypeName.VARCHAR);

            act.Should().Throw<CosmosMaterializationException>().WithMessage("""The path '$.o['a b']' of document "cesu" holds text that is not UTF-8 at $[1]: the bytes ED A0 BD ED B8 80 in*""");
        }

        /// <summary>
        /// The element a traversal yields is no step a point read can walk: reaching one is refused as the defect it is,
        /// since only the correlate rule's question binds one.
        /// </summary>
        [Fact]
        public void APointReadRefusesTheElementATraversalYields()
        {
            var document = Bytes("""{"id":"1","tags":["a"]}""");
            Apache.Calcite.Cosmos.Adapter.Sql.CosmosPathSegment[] path = [Apache.Calcite.Cosmos.Adapter.Sql.CosmosPathSegment.Property("tags"), Apache.Calcite.Cosmos.Adapter.Sql.CosmosPathSegment.Yielded("VARCHAR", "ARRAY", 0)];

            var act = () => CosmosJson.GetPath(document, path, SqlTypeName.VARCHAR);

            act.Should().Throw<InvalidOperationException>().WithMessage("*element a traversal yields, which a document read cannot address*");
        }

        /// <summary>
        /// Text that is UTF-8 everywhere still reads, its escapes decoded, and so does a value that holds no text.
        /// </summary>
        [Fact]
        public void TextThatIsUtf8StillReads()
        {
            var row = Bytes("""{"s":"a\u00e9\ud83d\ude00<C3 A9>","n":42}""");

            CosmosJson.GetProperty(row, "s", SqlTypeName.VARCHAR).Should().Be("aé\U0001F600é");
            CosmosJson.GetProperty(row, "n", SqlTypeName.INTEGER).Should().Be(java.lang.Integer.valueOf(42));
        }

        /// <summary>
        /// A long text is shown around its first invalid byte, cut where a sequence starts.
        /// </summary>
        [Fact]
        public void ALongTextIsShownAroundItsFirstInvalidByte()
        {
            var row = Bytes("{\"s\":\"" + new string('a', 100) + "<FF>" + new string('é', 100) + "\"}");

            var act = () => CosmosJson.GetProperty(row, "s", SqlTypeName.VARCHAR);

            act.Should().Throw<CosmosMaterializationException>().WithMessage("*the bytes FF in \"…" + new string('a', 32) + "\\xFF" + new string('é', 16) + "…\"*");
        }

    }

}
