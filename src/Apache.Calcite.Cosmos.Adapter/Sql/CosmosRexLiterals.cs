using System;

using Apache.Calcite.Cosmos.Adapter.Internal;
using Apache.Calcite.Cosmos.Facts;

using org.apache.calcite.rex;
using org.apache.calcite.sql.type;
using org.apache.calcite.util;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// Reads a Calcite literal as the CLR value the service is sent and compares as that value.
    /// </summary>
    /// <remarks>
    /// The translator's literal readers, moved so that the loader, the printer and the parameter binding read a literal
    /// as the translator binds it without building one. See DESIGN.md, <i>Verified against the emulator</i> and <i>The
    /// Rex readers, apart from the translator</i>.
    /// </remarks>
    internal static class CosmosRexLiterals
    {

        /// <summary>
        /// Converts a Calcite literal into the CLR value to bind.
        /// </summary>
        /// <remarks>
        /// A literal of a type <see cref="IsNeverSent"/> names is refused, and so is an exact number the service would
        /// read as another number (<see cref="TryGetExactNumberValue"/>). A geometry is bound as the GeoJSON object a
        /// geometry parameter is (#156).
        /// </remarks>
        /// <exception cref="CosmosTranslationException">The literal has no value the service can be sent.</exception>
        internal static object? GetLiteralValue(RexLiteral literal)
        {
            if (literal.isNull())
                return null;

            var type = literal.getTypeName();

            if (IsNeverSent(type))
                throw new CosmosTranslationException($"Unsupported literal type '{type.getName()}'.");

            if (type == SqlTypeName.BOOLEAN)
                return ((java.lang.Boolean)literal.getValue()).booleanValue();

            if (type == SqlTypeName.CHAR || type == SqlTypeName.VARCHAR)
                return literal.getValue() is NlsString s ? s.getValue() : literal.getValue()?.ToString();

            // Calcite is not consistent about the boxed representation of numeric literals:
            // exact literals arrive as BigDecimal, while those built through makeApproxLiteral
            // arrive as java.lang.Double. Accept either rather than assuming one.
            if (type == SqlTypeName.TINYINT || type == SqlTypeName.SMALLINT || type == SqlTypeName.INTEGER || type == SqlTypeName.BIGINT)
            {
                return literal.getValue() switch
                {
                    java.math.BigDecimal bd => bd.longValueExact(),
                    java.lang.Long l => l.longValue(),
                    java.lang.Integer i => (long)i.intValue(),
                    var v => throw new CosmosTranslationException($"Unexpected representation '{v?.GetType().Name}' for an integer literal."),
                };
            }

            if (type == SqlTypeName.DECIMAL)
                return TryGetExactNumberValue((java.math.BigDecimal)literal.getValue())
                    ?? throw new CosmosTranslationException($"No value the service can be sent compares there as the number {literal.getValue()}.");

            if (type == SqlTypeName.FLOAT || type == SqlTypeName.REAL || type == SqlTypeName.DOUBLE)
            {
                return literal.getValue() switch
                {
                    java.math.BigDecimal bd => bd.doubleValue(),
                    java.lang.Double d => d.doubleValue(),
                    java.lang.Float f => (double)f.floatValue(),
                    var v => throw new CosmosTranslationException($"Unexpected representation '{v?.GetType().Name}' for an approximate literal."),
                };
            }

            // A geography the plan already holds, which is what a connection makes of a constant one:
            // its reduction evaluates CLR_ST_GEOG_GEOMFROMGEOJSON('…') while planning and leaves the
            // shape as a literal, where a bare planner leaves the call for WriteGeographyLiteral. Bound
            // as the GeoJSON object a geometry parameter is bound as (#156), so the folded constant and
            // the bound one reach the service in one spelling.
            if (type == SqlTypeName.GEOMETRY && literal.getValue() is org.locationtech.jts.geom.Geometry geometry)
                return Client.CosmosJson.ToGeoJsonValue(geometry);

            throw new CosmosTranslationException($"Unsupported literal type '{type.getName()}'.");
        }

        /// <summary>
        /// Whether neither a literal nor a parameter of a type is sent, the value Calcite holds one in being no value the
        /// service compares as Calcite compares it: an interval, a count of its smallest unit, and a date or a time, a
        /// count of days or milliseconds, Cosmos JSON having no type for either; a <c>UUID</c>, a <c>BINARY</c> or a
        /// <c>VARBINARY</c>, a Java object (<c>UuidValue</c>, <c>ByteString</c>) the SDK writes as a JSON object; and a
        /// collection or a row, a Java list, map or row whose numbers the SDK writes as JSON objects, and whose
        /// comparison at the service nobody has shown to be Calcite's.
        /// </summary>
        /// <remarks>
        /// Read by <see cref="GetLiteralValue"/> and by the translator's parameter
        /// (<c>CosmosRexTranslator.WriteDynamicParam</c>), so a parameter is written as a literal of its type would be.
        /// A <c>UUID</c> compared with a path declared to spell one, and a date or an instant compared with a path declared
        /// to spell a calendar date and read with a cast, are written in that spelling, through a slot of their own, where
        /// the translator writes the comparison (<c>CosmosRexTranslator.TryWriteStoredUuidParameter</c>,
        /// <c>TryWriteStoredInstantParameter</c>).
        /// </remarks>
        /// <param name="type">The type of the literal or the parameter.</param>
        /// <returns><c>true</c> where neither is sent.</returns>
        internal static bool IsNeverSent(SqlTypeName type) =>
            SqlTypeName.INTERVAL_TYPES.contains(type) || SqlTypeName.DATETIME_TYPES.contains(type)
            || type == SqlTypeName.UUID || type == SqlTypeName.BINARY || type == SqlTypeName.VARBINARY
            || type == SqlTypeName.ARRAY || type == SqlTypeName.MULTISET || type == SqlTypeName.MAP || type == SqlTypeName.ROW;

        /// <summary>
        /// Converts an exact number into the CLR value the service compares as that number, or answers <c>null</c> where
        /// there is none.
        /// </summary>
        /// <remarks>
        /// A decimal reaches the service as a double, so it is sent wherever its double is right; a whole number whose double
        /// is another whole number is sent as a <c>long</c>, and a fraction or a number beyond a <c>long</c> as nothing. See
        /// DESIGN.md, <i>Verified against the emulator</i>.
        /// </remarks>
        /// <param name="value">The number.</param>
        /// <returns>A <see cref="decimal"/> or a <see cref="long"/>, or <c>null</c>.</returns>
        internal static object? TryGetExactNumberValue(java.math.BigDecimal value)
        {
            var approximate = value.doubleValue();

            if (double.IsInfinity(approximate))
                return null;

            try
            {
                if (Math.Floor(approximate) != approximate || new java.math.BigDecimal(approximate).compareTo(value) == 0)
                    return BigDecimalConverter.ToDecimal(value);

                return value.longValueExact();
            }
            catch (Exception e) when (e is java.lang.ArithmeticException or OverflowException)
            {
                // A fraction or a number beyond a long, which longValueExact refuses; or one beyond a decimal.
                return null;
            }
        }

        /// <summary>
        /// Returns the value a literal binds as a JSON scalar, or <c>null</c> for one the statement cannot bind.
        /// </summary>
        internal static JsonScalar? TryLiteralScalar(RexLiteral literal)
        {
            try
            {
                return JsonScalar.TryFrom(GetLiteralValue(literal), out var value) ? value : null;
            }
            catch (CosmosTranslationException)
            {
                return null;
            }
        }

    }

}
