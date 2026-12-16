using System.Collections.Generic;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Geography.Rel.Type;
using Apache.Calcite.Geography.Sql;

using FluentAssertions;

using org.apache.calcite.jdbc;
using org.apache.calcite.rex;
using org.apache.calcite.sql;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.type;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Sql
{

    public partial class CosmosRexTranslatorTests
    {

        /// <summary>
        /// The geography type on a column, and the translation of the operators over it.
        /// </summary>
        /// <remarks>
        /// The prefix is Calcite's problem rather than the service's. Calcite's own <c>ST_*</c> are planar and
        /// answer in the units of an unprojected system, so the geodesic reading needs a name of its own; the
        /// service has only the one reading and spells it unprefixed. There is no type telling the two apart —
        /// a geography and a geometry are the same type carried by the same class, and the operator's name is
        /// the whole of the marking. See <c>DESIGN.md</c>.
        /// </remarks>
        public class Geography
        {

            const string Point = "{\"type\":\"Point\",\"coordinates\":[0.5,0.25]}";

            readonly JavaTypeFactoryImpl _types = new();
            readonly RexBuilder _rex;
            readonly List<CosmosPath> _fields;

            public Geography()
            {
                _rex = new RexBuilder(_types);
                _fields = new List<CosmosPath>
                {
                    CosmosPath.Root("c").Property("location"),   // 0 — a geography
                    CosmosPath.Root("c").Property("n"),          // 1
                    CosmosPath.Root("c"),                        // 2 — the document, as DOC binds it
                };
            }

            CosmosRexTranslator Translator(CosmosContainerMetadata? container = null) => new(_rex, _fields, new CosmosParameterList(), container is null ? JsonFactSet.Empty : CosmosOracle.For(container.Facts).Declared, container: container);

            string Translate(SqlOperator op, params RexNode[] operands) => Translator().Translate(_rex.makeCall(op, operands));

            RexNode Geo() => _rex.makeInputRef(GeographyTypes.Of(_types), 0);

            RexNode Document() => _rex.makeInputRef(_types.createSqlType(SqlTypeName.VARCHAR), 2);

            RexNode Stored() => _rex.makeCall(GeographyOperatorTable.ClrStGeogGeomFromGeoJson,
                _rex.makeCall(SqlStdOperatorTable.JSON_QUERY,
                    Document(),
                    _rex.makeLiteral("$.location", _types.createSqlType(SqlTypeName.VARCHAR, 11))));

            RexNode Num() => _rex.makeInputRef(_types.createSqlType(SqlTypeName.DOUBLE), 1);

            RexNode Literal() => _rex.makeCall(GeographyOperatorTable.ClrStGeogGeomFromGeoJson, _rex.makeLiteral(Point, _types.createSqlType(SqlTypeName.VARCHAR, Point.Length)));

            // ── Translation ───────────────────────────────────────────────────────────

            /// <remarks>
            /// The prefix goes away because the service has only the one reading of a coordinate.
            /// </remarks>
            [Fact]
            public void TheDirectOperatorsDropTheirPrefix()
            {
                Translate(GeographyOperatorTable.ClrStGeogDistance, Geo(), Literal()).Should().Be($"ST_DISTANCE(c.location, {Point})");
                Translate(GeographyOperatorTable.ClrStGeogWithin, Geo(), Literal()).Should().Be($"ST_WITHIN(c.location, {Point})");
                Translate(GeographyOperatorTable.ClrStGeogIntersects, Geo(), Literal()).Should().Be($"ST_INTERSECTS(c.location, {Point})");
                Translate(GeographyOperatorTable.ClrStGeogIsValid, Geo()).Should().Be("ST_ISVALID(c.location)");
            }

            /// <summary>
            /// Cosmos has no <c>ST_DWITHIN</c>, so it is written as the comparison it is defined as.
            /// </summary>
            /// <remarks>
            /// Which is also the form the reference documents the spatial index as answering, so this is the
            /// shape the service wanted rather than a consolation.
            /// </remarks>
            [Fact]
            public void DWithinBecomesADistanceComparison()
            {
                Translate(GeographyOperatorTable.ClrStGeogDWithin, Geo(), Literal(), Num())
                    .Should().Be($"(ST_DISTANCE(c.location, {Point}) <= c.n)");

                var within = _rex.makeCall(GeographyOperatorTable.ClrStGeogDWithin, Geo(), Literal(), Num());
                Translate(SqlStdOperatorTable.NOT, within).Should().Be($"(NOT (ST_DISTANCE(c.location, {Point}) <= c.n))", "the service's NOT binds tighter than its comparisons");
            }

            /// <summary>
            /// A stored geography is null exactly where its <c>JSON_QUERY</c> is; and a constructor over <c>JSON_VALUE</c>,
            /// which is null over an object and the text of a string, names no path.
            /// </summary>
            [Fact]
            public void AConstructorIsNullWhereItsTextIs()
            {
                RexNode Over(SqlOperator accessor) => _rex.makeCall(accessor, Document(), _rex.makeLiteral("$.location", _types.createSqlType(SqlTypeName.VARCHAR, 11)));

                Translate(SqlStdOperatorTable.IS_NULL, Stored()).Should().Be(Translate(SqlStdOperatorTable.IS_NULL, Over(SqlStdOperatorTable.JSON_QUERY)));
                Translate(SqlStdOperatorTable.IS_NOT_NULL, Stored()).Should().Be(Translate(SqlStdOperatorTable.IS_NOT_NULL, Over(SqlStdOperatorTable.JSON_QUERY)));

                var valid = _rex.makeCall(GeographyOperatorTable.ClrStGeogIsValid, _rex.makeCall(GeographyOperatorTable.ClrStGeogGeomFromGeoJson, Over(SqlStdOperatorTable.JSON_VALUE)));
                Translator().Invoking(t => t.Translate(valid)).Should().Throw<CosmosTranslationException>();
            }

            /// <summary>
            /// A geography in a statement is the GeoJSON object; there is no constructor to translate.
            /// </summary>
            /// <remarks>
            /// Written out rather than parameterised. A string parameter would arrive as a string, and
            /// <c>ST_DISTANCE</c> over one is not the same query.
            /// </remarks>
            [Fact]
            public void AConstructorOverALiteralBecomesTheObject()
            {
                Translate(GeographyOperatorTable.ClrStGeogIsValid, Literal()).Should().Be($"ST_ISVALID({Point})");
            }

            /// <summary>
            /// A geography bound as a parameter is written where its cast stood, the value left to the
            /// execution (#187).
            /// </summary>
            /// <remarks>
            /// The validator keeps <c>CAST(? AS GEOMETRY)</c> over a parameter it has already typed
            /// <c>GEOMETRY</c>, so the cast converts nothing; the bind writes the geometry as GeoJSON
            /// (#156), which is the object a constant would have been written as.
            /// </remarks>
            [Fact]
            public void AGeographyParameterIsWrittenWhereItsCastStood()
            {
                var geometry = _types.createTypeWithNullability(_types.createSqlType(SqlTypeName.GEOMETRY), true);
                var parameter = _rex.makeDynamicParam(geometry, 0);

                var parameters = new CosmosParameterList();
                var translator = TranslatorRendering.Translator(_rex, _fields, parameters, JsonFactSet.Empty);

                translator.Translate(_rex.makeCall(GeographyOperatorTable.ClrStGeogDistance, Geo(), _rex.makeAbstractCast(geometry, parameter)))
                    .Should().Be("ST_DISTANCE(c.location, @p0)");

                parameters.Parameters.Should().ContainSingle().Which.Value.Should().Be(new CosmosDynamicValue(0) { TypeName = SqlTypeName.GEOMETRY });

                Translate(GeographyOperatorTable.ClrStGeogDistance, Geo(), parameter).Should().Be("ST_DISTANCE(c.location, @p0)",
                    "and bare, the same parameter");
            }

            /// <summary>
            /// A cast into a geography from text is a parse, which nothing here performs.
            /// </summary>
            [Fact]
            public void ACastIntoAGeographyFromTextIsDeclined()
            {
                var geometry = _types.createTypeWithNullability(_types.createSqlType(SqlTypeName.GEOMETRY), true);
                var text = _rex.makeDynamicParam(_types.createSqlType(SqlTypeName.VARCHAR), 0);

                Translator().TryTranslate(_rex.makeCall(GeographyOperatorTable.ClrStGeogDistance, Geo(), _rex.makeAbstractCast(geometry, text)), out _)
                    .Should().BeFalse();
            }

            /// <summary>
            /// A constructor over a computed string is declined rather than guessed at.
            /// </summary>
            /// <remarks>
            /// A literal is written out and a document path is written as the path; anything else would have to
            /// be evaluated to be rendered, and evaluating it is what the service is being asked to do. Such a
            /// call stays in process, where the geography package answers it.
            /// </remarks>
            [Fact]
            public void AConstructorOverAComputedStringIsDeclined()
            {
                var computed = _rex.makeCall(SqlStdOperatorTable.UPPER, _rex.makeInputRef(_types.createSqlType(SqlTypeName.VARCHAR), 1));
                var call = _rex.makeCall(GeographyOperatorTable.ClrStGeogIsValid,
                    _rex.makeCall(GeographyOperatorTable.ClrStGeogGeomFromGeoJson, computed));

                Translator().TryTranslate(call, out _).Should().BeFalse();
            }

            /// <summary>
            /// A geodesic call is refused over a container that reads its coordinates as a plane.
            /// </summary>
            /// <remarks>
            /// The Cosmos spelling is the unprefixed one, so what a rendered <c>ST_DISTANCE</c> means at the
            /// service is decided by <c>geospatialConfig</c> rather than by the name in the query. Over a
            /// planar container the service would answer the planar question in the units of the coordinate
            /// system, and say nothing about having done so — which is why this refuses while planning.
            /// </remarks>
            [Fact]
            public void APlanarContainerRefusesAGeodesicCall()
            {
                var planar = TestReasoning.Bind(new CosmosContainerMetadata("products", readsGeography: false));
                var call = _rex.makeCall(GeographyOperatorTable.ClrStGeogIsValid, Geo());

                Translator(planar).TryTranslate(call, out _).Should().BeFalse();

                var geodesic = TestReasoning.Bind(new CosmosContainerMetadata("products", readsGeography: true));
                Translator(geodesic).TryTranslate(call, out _).Should().BeTrue();
            }


            /// <summary>
            /// A stored geography reaches the service as the path, not as parsed-out text.
            /// </summary>
            /// <remarks>
            /// <c>CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c."DOC", '$.location'))</c> is how a shape in a document
            /// reaches an operator at all — no column is typed as a geometry, so it has to be parsed out of
            /// text. In process that is what happens. Pushed down it is not: Cosmos reads the property itself
            /// as the shape, so the text and the parsing are a round trip it never needed.
            /// </remarks>
            [Fact]
            public void AStoredGeographyPushesAsItsPath()
            {
                Translate(GeographyOperatorTable.ClrStGeogIsValid, Stored()).Should().Be("ST_ISVALID(c.location)");

                Translate(GeographyOperatorTable.ClrStGeogDWithin, Stored(), Literal(), Num())
                    .Should().Be($"(ST_DISTANCE(c.location, {Point}) <= c.n)");
            }


            /// <summary>
            /// The geometry type is a GeoJSON member, so it pushes as a path rather than as a function.
            /// </summary>
            /// <remarks>
            /// No spatial function is involved and no spatial index matters — the service reads a property.
            /// The two vocabularies agree for anything a container can hold: JTS also spells `LinearRing`,
            /// which GeoJSON has no member for, so a stored shape cannot be one.
            /// </remarks>
            [Fact]
            public void TheGeometryTypeIsAMemberOfTheShape()
            {
                Translate(GeographyOperatorTable.ClrStGeogGeometryType, Stored()).Should().Be("c.location.type");
            }

            /// <summary>
            /// A geometry built in the query has no path, so the member read is declined.
            /// </summary>
            /// <remarks>
            /// Which is also where the two vocabularies could have differed: a `LinearRing` cannot come out
            /// of a document, and this is the case that would have let one in.
            /// </remarks>
            [Fact]
            public void AConstructedGeometryHasNoTypeMemberToRead()
            {
                var call = _rex.makeCall(GeographyOperatorTable.ClrStGeogGeometryType, Literal());

                Translator().TryTranslate(call, out _).Should().BeFalse();
            }


            /// <summary>
            /// Serialising a stored geography is the property, read as the JSON the service sent.
            /// </summary>
            /// <remarks>
            /// The document already holds the GeoJSON, so parsing it into a geometry and writing it back out
            /// is a round trip. What comes back is an object where the projection is declared <c>VARCHAR</c>,
            /// which is the reading the <c>DOC</c> column takes and for the same reason.
            /// </remarks>
            [Fact]
            public void SerialisingAStoredGeographyIsTheProperty()
            {
                var call = _rex.makeCall(GeographyOperatorTable.ClrStGeogAsGeoJson, Stored());

                Translator().TranslateProjection(call, out var reading).Should().Be("c.location");
                reading.Should().Be(CosmosReading.Json);
            }

            /// <summary>
            /// Selecting a stored geography is the path, guarded as a <c>JSON_QUERY</c> is.
            /// </summary>
            /// <remarks>
            /// <para>
            /// The constructor disappears for the reason it does everywhere else — Cosmos reads the
            /// property as the shape — and <c>CosmosJson</c> puts it back, which until #149 it could
            /// not: there was no reading for <c>GEOMETRY</c> at all, so the column planned, rendered,
            /// executed and threw at the first row.
            /// </para>
            /// <para>
            /// The guard is the accessor's own, admitting the object and the array and excluding the
            /// scalar, because that is what the expression means in process — see
            /// <c>CalciteGeographyReadingMeasurementTests</c>.
            /// </para>
            /// </remarks>
            [Fact]
            public void SelectingAStoredGeographyIsTheGuardedPath()
            {
                Translator().TranslateProjection(Stored(), out var reading)
                    .Should().Be("(IS_OBJECT(c.location) OR IS_ARRAY(c.location) ? c.location : null)");

                reading.Should().Be(CosmosReading.Typed);
            }

            /// <summary>
            /// The predicate form stays bare, and the difference is deliberate.
            /// </summary>
            /// <remarks>
            /// A geography function consumes the object the path holds, so an operand carries no guard
            /// — see <c>CosmosRexTranslator.WriteCall</c>. A projected shape is the whole column and
            /// carries the accessor's. Held together in one test because reading either alone makes the
            /// other look like an oversight.
            /// </remarks>
            [Fact]
            public void AGeographyOperandStaysBareWhereAProjectedOneIsGuarded()
            {
                Translator().TranslateProjection(_rex.makeCall(GeographyOperatorTable.ClrStGeogIsValid, Stored()), out _)
                    .Should().Be("ST_ISVALID(c.location)");

                Translator().TranslateProjection(Stored(), out _)
                    .Should().Be("(IS_OBJECT(c.location) OR IS_ARRAY(c.location) ? c.location : null)");
            }

            /// <summary>
            /// A geography built in the query has no path, so the literal is written where the call
            /// stood and the reader converts what the statement carried.
            /// </summary>
            [Fact]
            public void SelectingAConstructedGeographyIsTheObjectItself()
            {
                Translator().TranslateProjection(Literal(), out var reading).Should().Be(Point);
                reading.Should().Be(CosmosReading.Typed);
            }

            /// <summary>
            /// A planar container refuses the projection as it refuses every other geodesic call.
            /// </summary>
            [Fact]
            public void APlanarContainerRefusesAProjectedGeography()
            {
                var planar = TestReasoning.Bind(new CosmosContainerMetadata("products", readsGeography: false));

                Translator(planar).TryTranslateProjection(Stored(), out _, out _).Should().BeFalse();
                Translator().TryTranslateProjection(Stored(), out _, out _).Should().BeTrue();
            }

            /// <summary>
            /// A geography built in the query has nothing stored to select, so it is serialised in process.
            /// </summary>
            [Fact]
            public void SerialisingAConstructedGeographyIsDeclined()
            {
                var call = _rex.makeCall(GeographyOperatorTable.ClrStGeogAsGeoJson, Literal());

                Translator().TryTranslateProjection(call, out _, out _).Should().BeFalse();
            }

            /// <summary>
            /// In a predicate the same call is declined: the column carries text where the path carries an
            /// object, and a comparison against one is not a comparison against the other.
            /// </summary>
            [Fact]
            public void SerialisingIsAProjectionOnly()
            {
                var call = _rex.makeCall(GeographyOperatorTable.ClrStGeogAsGeoJson, Stored());

                Translator().TryTranslate(call, out _).Should().BeFalse();
            }

        }

    }

}
