using System.Collections.Generic;
using System.Linq;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Sql
{

    /// <summary>
    /// The names a member may have that the service might read as a word of its own: the words it reserves, the keywords its
    /// grammar and its documentation publish, and the words asked beside them that it reads as names.
    /// </summary>
    /// <remarks>
    /// Measured on 2026-12-24 on the emulator's EN20261123 and EN20261202, which answer alike, by the service's own parse
    /// and the SDK's, a name after a dot selected, compared, ordered by, grouped by, tested, beneath another member and
    /// above one, as a traversal's array and in its element, and in <c>FROM</c>: a name refused in one place is refused in
    /// each. No other word is, of every one of up to four letters in lower case and of up to three in upper, and of every
    /// string in the SDK's native parser. Azure was not asked.
    /// </remarks>
    internal static class CosmosReservedNames
    {

        /// <summary>The keywords the service refuses as a name in any case.</summary>
        public static readonly IReadOnlyList<string> Keywords = Words("""
            AND ARRAY AS ASC BETWEEN BY CASE CAST CONVERT CROSS DESC DISTINCT ELSE END ESCAPE EXISTS FOR FROM GROUP
            HAVING IN INNER INSERT INTO IS JOIN LEFT LIKE LIMIT NOT OFFSET ON OR ORDER OUTER OVER RIGHT SELECT SET THEN
            TOP UPDATE VALUE WHEN WHERE WITH
            """);

        /// <summary>The words the service refuses as a name in this case alone.</summary>
        public static readonly IReadOnlyList<string> Literals = Words("false Infinity NaN null true udf undefined");

        /// <summary>
        /// The keywords that both releases accept as a name, of those the SDK's grammar (<c>sql.g4</c>), the documentation or
        /// Microsoft's language service (<c>microsoft/vscode-cosmosdb</c>, <c>tokens.ts</c>) publishes.
        /// </summary>
        public static readonly IReadOnlyList<string> Accepted = Words("ALL FIRST LAST LET RANK ROOT");

        /// <summary>Every word the adapter writes in brackets.</summary>
        public static readonly IReadOnlyList<string> Reserved = [.. Keywords, .. Literals, .. Accepted];

        /// <summary>The words T-SQL reserves, or says ODBC or a later release may, that Cosmos SQL does not.</summary>
        static readonly IReadOnlyList<string> TransactSql = Words("""
            ABSOLUTE ACTION ADA ADD ADMIN AFTER AGGREGATE ALIAS ALLOCATE ALTER ANY ARE ASENSITIVE ASSERTION ASYMMETRIC
            AT ATOMIC AUTHORIZATION AVG BACKUP BEFORE BEGIN BINARY BIT BIT_LENGTH BLOB BOOLEAN BOTH BREADTH BREAK BROWSE
            BULK CALL CALLED CARDINALITY CASCADE CASCADED CATALOG CHAR CHARACTER CHARACTER_LENGTH CHAR_LENGTH CHECK
            CHECKPOINT CLASS CLOB CLOSE CLUSTERED COALESCE COLLATE COLLATION COLLECT COLUMN COMMIT COMPLETION COMPUTE
            CONDITION CONNECT CONNECTION CONSTRAINT CONSTRAINTS CONSTRUCTOR CONTAINS CONTAINSTABLE CONTINUE CORR
            CORRESPONDING COUNT COVAR_POP COVAR_SAMP CREATE CUBE CUME_DIST CURRENT CURRENT_CATALOG CURRENT_DATE
            CURRENT_DEFAULT_TRANSFORM_GROUP CURRENT_PATH CURRENT_ROLE CURRENT_SCHEMA CURRENT_TIME CURRENT_TIMESTAMP
            CURRENT_TRANSFORM_GROUP_FOR_TYPE CURRENT_USER CURSOR CYCLE DATA DATABASE DATE DAY DBCC DEALLOCATE DEC
            DECIMAL DECLARE DEFAULT DEFERRABLE DEFERRED DELETE DENY DEPTH DEREF DESCRIBE DESCRIPTOR DESTROY DESTRUCTOR
            DETERMINISTIC DIAGNOSTICS DICTIONARY DISCONNECT DISK DISTRIBUTED DOMAIN DOUBLE DROP DUMP DYNAMIC EACH
            ELEMENT EQUALS ERRLVL EVERY EXCEPT EXCEPTION EXEC EXECUTE EXIT EXTERNAL EXTRACT FETCH FILE FILLFACTOR FILTER
            FLOAT FOREIGN FORTRAN FOUND FREE FREETEXT FREETEXTTABLE FULL FULLTEXTTABLE FUNCTION FUSION GENERAL GET
            GLOBAL GO GOTO GRANT GROUPING HOLD HOLDLOCK HOST HOUR IDENTITY IDENTITYCOL IDENTITY_INSERT IF IGNORE
            IMMEDIATE INCLUDE INDEX INDICATOR INITIALIZE INITIALLY INOUT INPUT INSENSITIVE INT INTEGER INTERSECT
            INTERSECTION INTERVAL ISO ISOLATION ITERATE KEY KILL LABEL LANGUAGE LARGE LATERAL LEADING LESS LEVEL
            LIKE_REGEX LINENO LN LOAD LOCAL LOCALTIME LOCALTIMESTAMP LOCATOR LOWER MAP MATCH MAX MEMBER MERGE METHOD MIN
            MINUTE MOD MODIFIES MODIFY MODULE MONTH MULTISET NAMES NATIONAL NATURAL NCHAR NCLOB NEW NEXT NO NOCHECK
            NONCLUSTERED NONE NORMALIZE NOTE NULLIF NUMERIC OBJECT OCCURRENCES_REGEX OCTET_LENGTH ODBC OF OFF OFFSETS
            OLD ONLY OPEN OPENDATASOURCE OPENQUERY OPENROWSET OPENXML OPERATION OPTION ORDINALITY OUT OUTPUT OVERLAPS
            OVERLAY PAD PARAMETER PARAMETERS PARTIAL PARTITION PASCAL PATH PERCENT PERCENTILE_CONT PERCENTILE_DISC
            PERCENT_RANK PIVOT PLAN POSITION POSITION_REGEX POSTFIX PRECISION PREFIX PREORDER PREPARE PRESERVE PRIMARY
            PRINT PRIOR PRIVILEGES PROC PROCEDURE PUBLIC RAISERROR RANGE READ READS READTEXT REAL RECONFIGURE RECURSIVE
            REF REFERENCES REFERENCING REGR_AVGX REGR_AVGY REGR_COUNT REGR_INTERCEPT REGR_R2 REGR_SLOPE REGR_SXX
            REGR_SXY REGR_SYY RELATIVE RELEASE REPLICATION RESTORE RESTRICT RESULT RETURN RETURNS REVERT REVOKE ROLE
            ROLLBACK ROLLUP ROUTINE ROW ROWCOUNT ROWGUIDCOL ROWS RULE SAVE SAVEPOINT SCHEMA SCOPE SCROLL SEARCH SECOND
            SECTION SECURITYAUDIT SEMANTICKEYPHRASETABLE SEMANTICSIMILARITYDETAILSTABLE SEMANTICSIMILARITYTABLE
            SENSITIVE SEQUENCE SESSION SESSION_USER SETS SETUSER SHUTDOWN SIMILAR SIZE SMALLINT SOME SPACE SPECIFIC
            SPECIFICTYPE SQL SQLCA SQLCODE SQLERROR SQLEXCEPTION SQLSTATE SQLWARNING START STATE STATEMENT STATIC
            STATISTICS STDDEV_POP STDDEV_SAMP STRUCTURE SUBMULTISET SUBSTRING SUBSTRING_REGEX SUM SYMMETRIC SYSTEM
            SYSTEM_USER TABLE TABLESAMPLE TEMPORARY TERMINATE TEXTSIZE THAN TIME TIMESTAMP TIMEZONE_HOUR TIMEZONE_MINUTE
            TO TRAILING TRAN TRANSACTION TRANSLATE TRANSLATE_REGEX TRANSLATION TREAT TRIGGER TRIM TRUNCATE TRY_CONVERT
            TSEQUAL UESCAPE UNDER UNION UNIQUE UNKNOWN UNNEST UNPIVOT UPDATETEXT UPPER USAGE USE USER USING VALUES
            VARCHAR VARIABLE VARYING VAR_POP VAR_SAMP VIEW WAITFOR WHENEVER WHILE WIDTH_BUCKET WINDOW WITHIN WITHOUT
            WORK WRITE WRITETEXT XMLAGG XMLATTRIBUTES XMLBINARY XMLCAST XMLCOMMENT XMLCONCAT XMLDOCUMENT XMLELEMENT
            XMLEXISTS XMLFOREST XMLITERATE XMLNAMESPACES XMLPARSE XMLPI XMLQUERY XMLSERIALIZE XMLTABLE XMLTEXT
            XMLVALIDATE YEAR ZONE
            """);

        /// <summary>The service's functions.</summary>
        static readonly IReadOnlyList<string> Functions = Words("""
            ABS ACOS ARRAY_AVG ARRAY_CONCAT ARRAY_CONTAINS ARRAY_CONTAINS_ALL ARRAY_CONTAINS_ANY ARRAY_LENGTH ARRAY_MAX
            ARRAY_MEDIAN ARRAY_MIN ARRAY_SLICE ARRAY_SUM ASIN ATAN ATN2 CEILING CHOOSE CONCAT COS COT COUNTIF
            DateTimeAdd DateTimeBin DateTimeDiff DateTimeFromParts DateTimePart DateTimeToTicks DateTimeToTimestamp
            DCOUNT DEGREES DOCUMENTID ENDSWITH EXP FLOOR FullTextContains FullTextContainsAll FullTextContainsAny
            FullTextScore GetCurrentDateTime GetCurrentDateTimeStatic GetCurrentTicks GetCurrentTicksStatic
            GetCurrentTimestamp GetCurrentTimestampStatic IIF INDEX_OF IntAdd IntBitAnd IntBitLeftShift IntBitNot
            IntBitOr IntBitRightShift IntBitXor IntDiv IntMod IntMul IntSub IS_ARRAY IS_BOOL IS_DATETIME IS_DEFINED
            IS_FINITE_NUMBER IS_INTEGER IS_NULL IS_NUMBER IS_OBJECT IS_PRIMITIVE IS_STRING LastSubstringAfter
            LastSubstringBefore LENGTH LOG LOG10 LTRIM MakeList MakeSet NumberBin ObjectToArray PI POWER RADIANS RAND
            RegexExtract RegexExtractAll REGEXMATCH RegexReplace RegexReplaceAll REPLACE REPLICATE REVERSE ROUND RRF
            RTRIM SETINTERSECT SETUNION SIGN SIN SQRT SQUARE STARTSWITH StringEquals StringJoin StringSplit
            StringToArray StringToBoolean StringToNull StringToNumber StringToObject ST_AREA ST_DISTANCE ST_INTERSECTS
            ST_ISVALID ST_ISVALIDDETAILED ST_WITHIN SubstringAfter SubstringBefore TAN TicksToDateTime
            TimestampToDateTime ToString TRUNC VectorDistance
            """);

        /// <summary>The names the service refuses after a dot.</summary>
        public static readonly IReadOnlySet<string> Refused = Keywords.SelectMany(Forms).Concat(Literals).ToHashSet();

        /// <summary>Every name to ask the service, a word in each of its forms.</summary>
        public static readonly IReadOnlyList<string> Candidates = [.. Reserved.SelectMany(Forms).Concat(TransactSql.Concat(Functions).SelectMany(Cased)).Distinct()];

        /// <summary>A word as it is written here, in lower case, in upper case and capitalised.</summary>
        public static IEnumerable<string> Forms(string word) => Cased(word).Append(word.Substring(0, 1).ToUpperInvariant() + word.Substring(1).ToLowerInvariant()).Distinct();

        static string[] Cased(string word) => [word, word.ToLowerInvariant(), word.ToUpperInvariant()];

        static string[] Words(string words) => words.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries);

    }

}
