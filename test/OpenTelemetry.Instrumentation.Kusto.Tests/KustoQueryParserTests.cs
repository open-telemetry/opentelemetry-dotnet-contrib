// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using OpenTelemetry.Instrumentation.Kusto.Implementation;

namespace OpenTelemetry.Instrumentation.Kusto.Tests;

public class KustoQueryParserTests
{
    public static TheoryData<string, string?, string?> QuerySummaryTestCases => new()
    {
        // Null / empty / invalid
        // NOTE: There's no objectively correct summary here. Queries with syntax errors omit the summary
        // (null) so we never emit unclassified tokens, and omit the query text (null) as well, because the
        // literal values in a query that did not parse cannot be reliably told apart from the rest of the query.
        {
            string.Empty,
            string.Empty,
            string.Empty
        },
        {
            " \t\n ",
            string.Empty,
            " \t\n "
        },
        {
            "this is not a valid query @#$%",
            null,
            null
        },
        {
            "StormEvents |",
            null,
            null
        },

        // Malformed query: literal values can land in skipped tokens, where they cannot be told apart from
        // the barewords around them.
        {
            "print x = {\"k\":\"SECRET\", \"n\":12345}",
            null,
            null
        },
        {
            "print x = {k:SECRET, n:12345}",
            null,
            null
        },

        // Malformed query: a string literal ends at a line break, so a value containing a raw line break leaves
        // the rest of that line, including the content of the literals that follow, to be parsed as query syntax
        // (as a name, a comment or a statement) instead of being redacted.
        {
            "Orders | where Note has 'gift\nwrap' and PartnerKey == 'SECRET' | take 20",
            null,
            null
        },
        {
            "Orders | where Note has \"gift\r\nwrap\" and PartnerKey == \"SECRET\" | take 20",
            null,
            null
        },
        {
            "Orders | where Note has 'gift\n// wrap' and PartnerKey == 'SECRET' | take 20",
            null,
            null
        },
        {
            ".set-or-append Matches <| Orders | where Note has 'gift\nwrap' and PartnerKey == 'SECRET'",
            null,
            null
        },
        {
            ".list blobs (h'https://account.blob.core.windows.net/container\n//;SECRET') MaxFiles=10",
            null,
            null
        },

        // The rest of the line can also parse as a query_parameters declaration, which must not cause the
        // query to be treated as parameterized and returned as it is.
        {
            "Orders | where Note has 'gift\ndeclare query_parameters(p:long)' and PartnerKey == 'SECRET' | take 20",
            null,
            null
        },

        // Simple table reference
        {
            "StormEvents",
            "StormEvents",
            "StormEvents"
        },

        // Print statement
        {
            "print number=42",
            "print",
            "print number=?"
        },

        // Pipes
        {
            "StormEvents | where State == 'FLORIDA'",
            "StormEvents | where",
            "StormEvents | where State == ?"
        },
        {
            "StormEvents | project State, EventType",
            "StormEvents | project",
            "StormEvents | project State, EventType"
        },
        {
            "StormEvents | summarize count() by State",
            "StormEvents | summarize",
            "StormEvents | summarize count() by State"
        },
        {
            "StormEvents | where State == 'FLORIDA' | project State, EventType | take 10",
            "StormEvents | where | project | take",
            "StormEvents | where State == ? | project State, EventType | take ?"
        },
        {
            "StormEvents | where State == 'CA' | extend NewCol = 1 | project State | summarize count() | order by count_",
            "StormEvents | where | extend | project | summarize | order",
            "StormEvents | where State == ? | extend NewCol = ? | project State | summarize count() | order by count_"
        },

        // Database function
        {
            "database('SampleDB').StormEvents",
            "StormEvents",
            "database(?).StormEvents"
        },

        // Let statement
        {
            "let threshold = 5; StormEvents | where DamageProperty > threshold",
            "StormEvents | where",
            "let threshold = ?; StormEvents | where DamageProperty > threshold"
        },
        {
            "let x = 10; let y = 20; StormEvents | take x",
            "StormEvents | take",
            "let x = ?; let y = ?; StormEvents | take x"
        },

        // Compound (adjacent) string literals must be redacted just like a single string literal.
        {
            "StormEvents | where State == \"AAA\" \"BBB\"",
            "StormEvents | where",
            "StormEvents | where State == ?"
        },
        {
            "print x = \"SE\" \"CRET\"",
            "print",
            "print x = ?"
        },

        // Parameterized queries are returned verbatim and NOT sanitized, per semconv [16]
        // (https://opentelemetry.io/docs/specs/semconv/db/database-spans/#sanitization-of-dbquerytext):
        // by parameterizing, the user signals that sensitive data is passed as parameter values, so the
        // static query text is captured as-is. This deliberately includes any inline literals, so the
        // mixed case below must stay verbatim even though the redaction visitors run.
        {
            "declare query_parameters(maxInjured:long = 90);\nStormEvents\n| where InjuriesDirect + InjuriesIndirect > maxInjured\n| where EventType = 1\n| project EpisodeId, EventType, totalInjuries = InjuriesDirect + InjuriesIndirect",
            "StormEvents | where | where | project",
            "declare query_parameters(maxInjured:long = 90);\nStormEvents\n| where InjuriesDirect + InjuriesIndirect > maxInjured\n| where EventType = 1\n| project EpisodeId, EventType, totalInjuries = InjuriesDirect + InjuriesIndirect"
        },
        {
            "declare query_parameters(p:long);\nStormEvents | where State == \"SECRETSTATE\" and Id == 12345",
            "StormEvents | where",
            "declare query_parameters(p:long);\nStormEvents | where State == \"SECRETSTATE\" and Id == 12345"
        },

        // Control-command inline data islands (raw rows after "<|") must be redacted; the command
        // structure is preserved.
        {
            ".ingest inline into table T <| 1,2,SECRETDATA",
            ".ingest",
            ".ingest inline into table T <| ?"
        },

        // The lexer ends the raw data at a comment marker, but everything after the "<|" is still data.
        {
            ".ingest inline into table T <| 1,https://host/p,SECRETDATA",
            ".ingest",
            ".ingest inline into table T <| ?"
        },
        {
            ".ingest inline into table T <| 1,2 // sample data\r\n  ",
            ".ingest",
            ".ingest inline into table T <| ?"
        },
        {
            ".ingest inline into table T <|//SECRETDATA",
            ".ingest",
            ".ingest inline into table T <| ?"
        },
        {
            ".ingest inline into table T <|\n//SECRETDATA\n1,2",
            ".ingest",
            ".ingest inline into table T <| ?"
        },
        {
            ".ingest inline into table T <| 1,2//SECRETDATA\n3,4//MORE",
            ".ingest",
            ".ingest inline into table T <| ?"
        },
        {
            ".ingest inline into table T [1,https://host/p,SECRETDATA\n]",
            ".ingest",
            ".ingest inline into table T [?]"
        },
        {
            ".ingest inline into table T [//SECRETDATA\n]",
            ".ingest",
            ".ingest inline into table T [?]"
        },
        {
            ".ingest inline into table T [\n//SECRETDATA\n1,2\n]",
            ".ingest",
            ".ingest inline into table T [?]"
        },

        // Empty data is replaced too, so that the output does not depend on whether there is any data.
        {
            ".ingest inline into table T <|",
            ".ingest",
            ".ingest inline into table T <| ?"
        },
        {
            ".ingest inline into table T []",
            ".ingest",
            ".ingest inline into table T [?]"
        },
        {
            ".ingest inline into table T <| ",
            ".ingest",
            ".ingest inline into table T <| ?"
        },
        {
            ".ingest inline into table T [ ]",
            ".ingest",
            ".ingest inline into table T [?]"
        },

        // A control command that takes a query after the "<|" keeps the structure of the query.
        {
            ".set-or-append T <| Orders | where State == 'SECRET'",
            ".set-or-append",
            ".set-or-append T <| Orders | where State == ?"
        },

        // A literal token held directly by a command node (not wrapped in a literal expression) must be
        // redacted too.
        {
            ".alter table T policy restricted_view_access true",
            ".alter",
            ".alter table T policy restricted_view_access ?"
        },

        // Control commands the grammar does not know parse, without a syntax error, to a flat token list.
        // Nothing in them can be told apart from a value, so they are redacted like a skipped region.
        {
            ".list blobs (h'https://account.blob.core.windows.net/container;SECRET') MaxFiles=10",
            string.Empty,
            ".? ? (?) ?=?"
        },
        {
            ".purge table T records in database D with (verificationtoken=h'SECRET') <| where Id == 'SECRET'",
            string.Empty,
            ".? ? ? ? in database ? with (?=?) <| where ? == ?"
        },
        {
            ".dup-next-ingest into T to h@'https://a.blob.core.windows.net/c;SECRET'",
            string.Empty,
            ".?-?-? ? ? to ?"
        },

        // Nested queries
        {
            "StormEvents | union OtherEvents",
            "StormEvents | union OtherEvents",
            "StormEvents | union OtherEvents"
        },
        {
            "StormEvents | join kind=inner (PopulationData) on State",
            "StormEvents | join PopulationData",
            "StormEvents | join kind=? (PopulationData) on State"
        },
        {
            "let threshold = 1000;\nStormEvents\n| where DamageProperty > threshold\n| join kind=inner (\n    PopulationData\n    | where Year == 2020\n) on State\n| summarize TotalDamage = sum(DamageProperty) by State\n| top 10 by TotalDamage",
            "StormEvents | where | join PopulationData | where | summarize | top",
            "let threshold = ?;\nStormEvents\n| where DamageProperty > threshold\n| join kind=? (\n    PopulationData\n    | where Year == ?\n) on State\n| summarize TotalDamage = sum(DamageProperty) by State\n| top ? by TotalDamage"
        },
        {
            "StormEvents | union WeatherEvents | where State == 'TX'",
            "StormEvents | union WeatherEvents | where",
            "StormEvents | union WeatherEvents | where State == ?"
        },

        // Control command
        {
            ".show databases",
            ".show",
            ".show databases"
        },

        // Range
        {
            "range x from 1 to 10 step 1",
            "range",
            "range x from ? to ? step ?"
        },
        {
            "StormEvents | where Value between (10 .. 100)",
            "StormEvents | where",
            "StormEvents | where Value between (? .. ?)"
        },

        // DataTable
        {
            "datatable(name:string, age:int) ['Alice', 30, 'Bob', 25]",
            "datatable",
            "datatable(name:string, age:int) [?, ?, ?, ?]"
        },

        // Query with newlines
        {
            "StormEvents\n| where State == 'FLORIDA'\n| project State, EventType\n| take 10",
            "StormEvents | where | project | take",
            "StormEvents\n| where State == ?\n| project State, EventType\n| take ?"
        },

        // Query with tabs
        {
            "StormEvents\t|\twhere\tState\t==\t'FLORIDA'",
            "StormEvents | where",
            "StormEvents\t|\twhere\tState\t==\t?"
        },

        // Comments
        // NOTE: Ideally comments would be stripped from sanitized queries, but Kusto.Language does not easily allow for
        // stripping embedded comments, so codifying the behavior for now. If this becomes a problem we can revisit.
        {
            "// Single line comment\nStormEvents | where State == 'TX'",
            "StormEvents | where",
            "// Single line comment\nStormEvents | where State == ?"
        },
        {
            "StormEvents | take 10 // Get first 10 rows",
            "StormEvents | take",
            "StormEvents | take ? // Get first 10 rows"
        },

        // Number parsing
        {
            "StormEvents | where Temperature < -10",
            "StormEvents | where",
            "StormEvents | where Temperature < ?"
        },
        {
            "StormEvents | where Value == -42.5",
            "StormEvents | where",
            "StormEvents | where Value == ?"
        },
        {
            "StormEvents | where Count > +100",
            "StormEvents | where",
            "StormEvents | where Count > ?"
        },
        {
            "StormEvents | where Value > 1.5e10",
            "StormEvents | where",
            "StormEvents | where Value > ?"
        },
        {
            "StormEvents | where Value < 3.14E-5",
            "StormEvents | where",
            "StormEvents | where Value < ?"
        },
        {
            "StormEvents | where Value == -2.5e+8",
            "StormEvents | where",
            "StormEvents | where Value == ?"
        },
        {
            // A signed literal is redacted as a whole, whether or not whitespace separates the sign from the value.
            "StormEvents | where Offset in (-1, - 2, +3, -4.5, -6d)",
            "StormEvents | where",
            "StormEvents | where Offset in (?, ?, ?, ?, ?)"
        },
        {
            // A unary operator on a non-literal operand must be preserved: only literals are redacted, so
            // stripping the sign here would change the query's meaning in the sanitized text.
            "StormEvents | where Value == -DeathsDirect",
            "StormEvents | where",
            "StormEvents | where Value == -DeathsDirect"
        },
        {
            "StormEvents | where Price == 123.456",
            "StormEvents | where",
            "StormEvents | where Price == ?"
        },

        // Mixed string and numeric literals
        {
            "StormEvents | where State == 'FL' and Temp > 90",
            "StormEvents | where",
            "StormEvents | where State == ? and Temp > ?"
        },

        // Double-quoted strings
        {
            "print text = \"Hello World\"",
            "print",
            "print text = ?"
        },

        // Empty strings
        {
            "StormEvents | where State != ''",
            "StormEvents | where",
            "StormEvents | where State != ?"
        },

        // Nested parentheses
        {
            "StormEvents | where (State == 'CA' and (Temp > 80))",
            "StormEvents | where",
            "StormEvents | where (State == ? and (Temp > ?))"
        },

        // Boolean literals
        {
            "StormEvents | where IsActive == true",
            "StormEvents | where",
            "StormEvents | where IsActive == ?"
        },
        {
            "StormEvents | where IsDeleted == false",
            "StormEvents | where",
            "StormEvents | where IsDeleted == ?"
        },
        {
            "print flag=true",
            "print",
            "print flag=?"
        },
        {
            "StormEvents | extend Active = false",
            "StormEvents | extend",
            "StormEvents | extend Active = ?"
        },

        // DateTime literals
        {
            "StormEvents | where StartTime > datetime(2020-01-01)",
            "StormEvents | where",
            "StormEvents | where StartTime > ?"
        },
        {
            "StormEvents | where EventTime >= datetime('2021-05-15T10:30:00Z')",
            "StormEvents | where",
            "StormEvents | where EventTime >= ?"
        },
        {
            "StormEvents | where timestamp > datetime(2023-12-25)",
            "StormEvents | where",
            "StormEvents | where timestamp > ?"
        },

        // TimeSpan/duration literals
        {
            "StormEvents | where Duration > 1h",
            "StormEvents | where",
            "StormEvents | where Duration > ?"
        },
        {
            "StormEvents | where StartTime < ago(7d)",
            "StormEvents | where",
            "StormEvents | where StartTime < ago(?)"
        },
        {
            "StormEvents | where TimeDiff < 30m",
            "StormEvents | where",
            "StormEvents | where TimeDiff < ?"
        },
        {
            "StormEvents | where Duration == 2.5h",
            "StormEvents | where",
            "StormEvents | where Duration == ?"
        },

        // GUID literals
        {
            "StormEvents | where Id == guid(12345678-1234-1234-1234-123456789012)",
            "StormEvents | where",
            "StormEvents | where Id == ?"
        },
        {
            "Users | where UserId == guid('a1b2c3d4-e5f6-4a5b-8c9d-0e1f2a3b4c5d')",
            "Users | where",
            "Users | where UserId == ?"
        },

        // Dynamic/JSON literals
        {
            "StormEvents | where Data == dynamic({\"key\":\"value\"})",
            "StormEvents | where",
            "StormEvents | where Data == ?"
        },
        {
            "StormEvents | extend Props = dynamic(['a', 'b', 'c'])",
            "StormEvents | extend",
            "StormEvents | extend Props = ?"
        },
        {
            "print obj=dynamic({\"x\":1,\"y\":2})",
            "print",
            "print obj=?"
        },

        // Binary/Hexadecimal literals
        {
            "StormEvents | where Flags == 0x1F",
            "StormEvents | where",
            "StormEvents | where Flags == ?"
        },
        {
            "StormEvents | where Mask == 0xFF00",
            "StormEvents | where",
            "StormEvents | where Mask == ?"
        },
        {
            "print hex=0xDEADBEEF",
            "print",
            "print hex=?"
        },

        // Interval literals
        {
            "StormEvents | where StartTime between (datetime(2007-07-27) .. ago(1d))",
            "StormEvents | where",
            "StormEvents | where StartTime between (? .. ago(?))"
        },

        // Materialized view
        {
            "database('*').materialized_view('ViewName') | where Condition == 'Value'",
            "materialized_view('ViewName') | where",
            "database(?).materialized_view(?) | where Condition == ?"
        },

        // Tabular let statements and 'as' aliases: the declared names are not table references. The summary
        // must not depend on the result schema either, which doubles at every step of these self-join chains.
        {
            "let v0 = datatable(a:long)[]; let v1 = v0 | join v0 on a; let v2 = v1 | join v1 on a; v2 | join (StormEvents) on a",
            "datatable | join | join | join StormEvents",
            "let v0 = datatable(a:long)[]; let v1 = v0 | join v0 on a; let v2 = v1 | join v1 on a; v2 | join (StormEvents) on a"
        },
        {
            "StormEvents | project a = 1 | as t0 | join t0 on a | as t1 | join t1 on a",
            "StormEvents | project | as | join | as | join",
            "StormEvents | project a = ? | as t0 | join t0 on a | as t1 | join t1 on a"
        },
        {
            "let x = StormEvents; x | take 5",
            "StormEvents | take",
            "let x = StormEvents; x | take ?"
        },

        // Only let statements, function parameters and 'as' aliases shadow a table: a column that happens to
        // share its name with a table does not.
        {
            "StormEvents | extend OtherEvents = 1 | union OtherEvents",
            "StormEvents | extend | union OtherEvents",
            "StormEvents | extend OtherEvents = ? | union OtherEvents"
        },
        {
            "StormEvents | union withsource=Source OtherEvents",
            "StormEvents | union OtherEvents",
            "StormEvents | union withsource=Source OtherEvents"
        },

        // Bindings are scoped: a let or 'as' alias in a function body is not visible after it, an 'as' alias in
        // the query is visible to later statements, and a qualified name never refers to a binding.
        {
            "let f = () { let inner = Source; inner | take 1 }; f() | join (inner) on k",
            "Source | take | join inner",
            "let f = () { let inner = Source; inner | take ? }; f() | join (inner) on k"
        },
        {
            "StormEvents | as z | count; z | count",
            "StormEvents | as | count | count",
            "StormEvents | as z | count; z | count"
        },
        {
            "StormEvents | join (OtherEvents | as z) on a | count; z | count",
            "StormEvents | join OtherEvents | as | count | count",
            "StormEvents | join (OtherEvents | as z) on a | count; z | count"
        },
        {
            "StormEvents | partition by State { OtherEvents | as z }; z | count",
            "StormEvents | partition OtherEvents | as z | count",
            "StormEvents | partition by State { OtherEvents | as z }; z | count"
        },
        {
            "StormEvents | partition by State (take 1 | as z); z | count",
            "StormEvents | partition take | as z | count",
            "StormEvents | partition by State (take ? | as z); z | count"
        },
        {
            "let f = () { StormEvents | as z | count }; f(); z | count",
            "StormEvents | as | count z | count",
            "let f = () { StormEvents | as z | count }; f(); z | count"
        },
        {
            "let x = 1; database('db').x | count",
            "x | count",
            "let x = ?; database(?).x | count"
        },

        // Member access on a scalar is not a qualified table name, so the property name is not summarized.
        {
            "let d = dynamic({\"customer_123\": 1}); let x = d.customer_123; print x",
            "print",
            "let d = ?; let x = d.customer_123; print x"
        },
        {
            "let d = dynamic({\"a\": {\"b\": 1}}); d.a.b | count",
            "| count",
            "let d = ?; d.a.b | count"
        },
        {
            "cluster('c').database('db').StormEvents | count",
            "StormEvents | count",
            "cluster(?).database(?).StormEvents | count"
        },
        {
            "StormEvents | join (database('db').OtherEvents) on a",
            "StormEvents | join OtherEvents",
            "StormEvents | join (database(?).OtherEvents) on a"
        },

        // The columns a scan declares extend its input schema, they are not bindings that can shadow a table.
        {
            "StormEvents | scan declare (OtherEvents:long = 0) with (step s: true;) | union OtherEvents",
            "StormEvents | scan | union OtherEvents",
            "StormEvents | scan declare (OtherEvents:long = ?) with (step s: ?;) | union OtherEvents"
        },
        {
            "declare query_parameters (OtherEvents:long = 0); StormEvents | union OtherEvents",
            "StormEvents | union",
            "declare query_parameters (OtherEvents:long = 0); StormEvents | union OtherEvents"
        },

        // Bindings made in a macro-expand body or a pattern body are not visible after it.
        {
            "macro-expand entity_group [StormEvents, OtherEvents] as X (let z = X; z | count); z | count",
            "macro-expand StormEvents OtherEvents X | count z | count",
            "macro-expand entity_group [StormEvents, OtherEvents] as X (let z = X; z | count); z | count"
        },
        {
            "declare pattern P = (arg:string) { ('x') = { let z = StormEvents; z | count }; }; z | count",
            "StormEvents | count z | count",
            "declare pattern P = (arg:string) { (?) = { let z = StormEvents; z | count }; }; z | count"
        },
        {
            "let z = StormEvents; macro-expand entity_group [OtherEvents] as X (z | count); z | count",
            "StormEvents macro-expand OtherEvents | count | count",
            "let z = StormEvents; macro-expand entity_group [OtherEvents] as X (z | count); z | count"
        },
        {
            "let StormEvents = StormEvents | take 1; StormEvents | count",
            "StormEvents | take | count",
            "let StormEvents = StormEvents | take ?; StormEvents | count"
        },

        // Table sources inside other tabular constructs.
        {
            "let t = materialize(StormEvents); t",
            "StormEvents",
            "let t = materialize(StormEvents); t"
        },
        {
            "let f = () { StormEvents }; f()",
            "StormEvents",
            "let f = () { StormEvents }; f()"
        },
        {
            "let v = view() { StormEvents | take 1 }; v",
            "StormEvents | take",
            "let v = view() { StormEvents | take ? }; v"
        },
        {
            "let g = entity_group [StormEvents, OtherEvents]; union g",
            "StormEvents OtherEvents union",
            "let g = entity_group [StormEvents, OtherEvents]; union g"
        },
        {
            "StormEvents | partition by State { OtherEvents }",
            "StormEvents | partition OtherEvents",
            "StormEvents | partition by State { OtherEvents }"
        },

        // Long query - tests 255 character truncation
        {
            "StormEvents | where State == 'CALIFORNIA' | extend NewColumn1 = 1 | extend NewColumn2 = 2 | extend NewColumn3 = 3 | extend NewColumn4 = 4 | extend NewColumn5 = 5 | extend NewColumn6 = 6 | extend NewColumn7 = 7 | extend NewColumn8 = 8 | extend NewColumn9 = 9 | extend NewColumn10 = 10 | extend NewColumn11 = 11 | extend NewColumn12 = 12 | extend NewColumn13 = 13 | extend NewColumn14 = 14 | extend NewColumn15 = 15 | extend NewColumn16 = 16 | extend NewColumn17 = 17 | extend NewColumn18 = 18 | extend NewColumn19 = 19 | extend NewColumn20 = 20 | extend NewColumn21 = 21 | extend NewColumn22 = 22 | extend NewColumn23 = 23 | extend NewColumn24 = 24 | extend NewColumn25 = 25 | extend NewColumn26 = 26 | extend NewColumn27 = 27",
            "StormEvents | where | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend | extend |",
            "StormEvents | where State == ? | extend NewColumn1 = ? | extend NewColumn2 = ? | extend NewColumn3 = ? | extend NewColumn4 = ? | extend NewColumn5 = ? | extend NewColumn6 = ? | extend NewColumn7 = ? | extend NewColumn8 = ? | extend NewColumn9 = ? | extend NewColumn10 = ? | extend NewColumn11 = ? | extend NewColumn12 = ? | extend NewColumn13 = ? | extend NewColumn14 = ? | extend NewColumn15 = ? | extend NewColumn16 = ? | extend NewColumn17 = ? | extend NewColumn18 = ? | extend NewColumn19 = ? | extend NewColumn20 = ? | extend NewColumn21 = ? | extend NewColumn22 = ? | extend NewColumn23 = ? | extend NewColumn24 = ? | extend NewColumn25 = ? | extend NewColumn26 = ? | extend NewColumn27 = ?"
        },
    };

    [Fact]
    public void Process_SelfJoinChain_DoesNotPerformSemanticAnalysis()
    {
        // Each step of the chain doubles the schema semantic analysis computes, so doing that analysis here
        // would take exponentially more time and memory with every step. The chain is kept short enough that,
        // even if analysis were reintroduced, the test still completes (allocating tens of MB) and fails the
        // allocation guard, instead of exhausting the memory of the test process. With only the syntax tree
        // processed the query allocates about 50 KB.
        const int Steps = 16;

        var query = new System.Text.StringBuilder("let v0 = datatable(a:long)[];");
        for (var i = 1; i <= Steps; i++)
        {
            query.Append("let v").Append(i).Append(" = v").Append(i - 1).Append(" | join v").Append(i - 1).Append(" on a;");
        }

        query.Append('v').Append(Steps);

#if NET
        const long MaxAllocatedBytes = 4 * 1024 * 1024;

        // Warm up so that one-off initialization (JIT, caches) is not counted.
        _ = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, query.ToString());

        var before = GC.GetAllocatedBytesForCurrentThread();
#endif

        var info = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, query.ToString());

        Assert.StartsWith("datatable | join", info.Summarized, StringComparison.Ordinal);
        Assert.NotNull(info.Sanitized);

#if NET
        // Allocations of the thread are not available on .NET Framework, where the shorter chain only bounds
        // the damage if analysis is reintroduced.
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < MaxAllocatedBytes, $"Processing allocated {allocated:N0} bytes.");
#endif
    }

    [Fact]
    public void Process_NeitherSummaryNorSanitizationRequested_ReturnsNothing()
    {
        var info = KustoProcessor.Process(shouldSummarize: false, shouldSanitize: false, "StormEvents | where State == 'TEXAS'");

        Assert.Null(info.Summarized);
        Assert.Null(info.Sanitized);
    }

    [Theory]
    [InlineData(
        ".execute database script <| .ingest inline into table T <| 1,2\n.create-merge table U(id:long)",
        ".execute database script <| .ingest inline into table T <| ?\n.create-merge table U(id:long)")]
    [InlineData(
        ".execute database script <| .ingest inline into table T <| 1,2 // sample data\r\n  .ingest inline into table U <| 3,4",
        ".execute database script <| .ingest inline into table T <| ?\r\n  .ingest inline into table U <| ?")]
    [InlineData(
        ".execute database script <| .ingest inline into table T <|",
        ".execute database script <| .ingest inline into table T <| ?")]
    public void Process_InlineDataInScript_PreservesFollowingCommands(string script, string expectedSanitized)
    {
        var info = KustoProcessor.Process(shouldSummarize: false, shouldSanitize: true, script);

        Assert.Equal(expectedSanitized, info.Sanitized);
    }

    [Fact]
    public void Process_EmptyInlineDataInScriptFollowedByCommand_IsNotRecorded()
    {
        // The "<|" of the empty data is followed directly by the next command, which is the same text as a
        // command nested in the text of another, and only one of those is parsed, so there is no query text.
        var script = ".execute database script <| .ingest inline into table T <|\n.create-merge table U(id:long)";

        var info = KustoProcessor.Process(shouldSummarize: false, shouldSanitize: true, script);

        Assert.Null(info.Sanitized);
    }

    [Theory]
    [MemberData(nameof(QuerySummaryTestCases))]
    public void GenerateQuerySummary_ReturnsExpectedSummary(string query, string? expectedSummary, string? expectedSanitizedQuery)
    {
        var info = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, query);

        Assert.Equal(expectedSummary, info.Summarized);
        Assert.Equal(expectedSanitizedQuery, info.Sanitized);
    }

    [Theory]
    [InlineData("T | where ", "f(")]
    [InlineData("T | where ", "(")]
    [InlineData("T | where ", "not(")]
    public void GenerateQuerySummary_DeeplyNestedUnterminatedQuery_CompletesInReasonableTime(string prefix, string repeated)
    {
        // An unterminated nest of calls or brackets produces a syntax diagnostic for every unclosed level.
        // Materializing the diagnostics to check whether there are any costs time proportional to the nesting
        // depth for each of them, so quadratic in the length of the query.
        var query = prefix + string.Concat(Enumerable.Repeat(repeated, 32_000));

        // Warm up so that one-off initialization (JIT, caches) is not counted.
        _ = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, prefix + string.Concat(Enumerable.Repeat(repeated, 200)));

        // Sanitization does nothing more than parse a query with syntax errors, so it is the baseline for
        // how long processing the query takes on this machine and runtime, which parsing dominates.
        var stopwatch = Stopwatch.StartNew();
        _ = KustoProcessor.Process(shouldSummarize: false, shouldSanitize: true, query);
        var baseline = stopwatch.Elapsed;

        stopwatch.Restart();
        var info = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: false, query);
        var elapsed = stopwatch.Elapsed;

        // The query has syntax errors, so there is no summary.
        Assert.Null(info.Summarized);

        // Summarizing costs about the same as the baseline, as both are dominated by parsing.
        var limit = TimeSpan.FromTicks(3 * baseline.Ticks) + TimeSpan.FromSeconds(1);
        Assert.True(elapsed < limit, $"Summarizing took {elapsed}, but sanitizing took {baseline}.");
    }

    [Fact]
    public void GenerateQuerySummary_ManyMaterializedViewCallsAfterTruncation_CompletesInReasonableTime()
    {
        // A long list followed by many materialized_view() calls: the summary is full after a handful of calls,
        // so the remaining calls must not be rendered, as rendering each one is proportional to its position.
        const int Length = 800_000;
        var query = "Events | where Id in (1" + string.Concat(Enumerable.Repeat(",1", Length / 4)) + string.Concat(Enumerable.Repeat(",materialized_view()", Length / 40)) + ")";

        var stopwatch = Stopwatch.StartNew();
        var info = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: false, query);
        stopwatch.Stop();

        // The summary holds as many whole calls as fit within the 255 character limit.
        Assert.Equal("Events | where " + string.Concat(Enumerable.Repeat("materialized_view() ", 12)).TrimEnd(), info.Summarized);

        // Without the fix this takes at least tens of seconds, with it the cost is dominated by parsing (~1 second).
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"Summarizing took {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData("Logs | where Message has 'x'\n;", "let g=(){")]
    [InlineData("print ", "datatable(a:(a:")]
    [InlineData("print ", "toscalar T | sort title=")]
    [InlineData("print ", "typeof(")]
    [InlineData("T | ", "union (")]
    [InlineData("T | ", "fork (")]
    [InlineData("T | ", "fork a=")]
    [InlineData("T | ", "facet by a with ")]
    [InlineData("T | ", "partition by a (")]
    [InlineData("T | ", "mv-apply a on (")]
    [InlineData("T | ", "make-graph a --> b with (")]
    [InlineData("T | ", "graph-match (a) where ")]
    [InlineData("T | ", "macro-expand ")]
    [InlineData("", "(T | where a in 1) | union ")]
    [InlineData("T | where ", "((((((((((((((((((((((((((((((((")]
    [InlineData(".show tables; T | ", "macro-expand ")]
    [InlineData(".show tables; T | ", "facet by a with ")]
    [InlineData(".set T <| T | ", "macro-expand ")]
    public void Process_TextNestedTooDeeplyToParse_IsNotParsed(string prefix, string repeated)
    {
        var query = prefix + string.Concat(Enumerable.Repeat(repeated, 30_000));

        // The parser would overflow the stack, which ends the process, so this is on a thread with a small stack
        // (the parser needs well over a megabyte for these).
        var info = RunWithSmallStack(() => KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, query));

        Assert.Null(info.Summarized);
        Assert.Null(info.Sanitized);
    }

    [Theory]
    [InlineData(".show tables | where x in (", "1 in (", 16, true)]
    [InlineData(".execute database script <| ", ".execute database script <| ", 14, false)]
    [InlineData(".set T <| ", ".set T <| ", 400, false)]
    public void Process_CommandNestedTooDeeplyToParse_IsNotParsed(string prefix, string repeated, int count, bool closeBrackets)
    {
        // Without a limit the time to parse these doubles with each level, taking from seconds to minutes.
        var query = prefix + string.Concat(Enumerable.Repeat(repeated, count)) + "1" + new string(')', closeBrackets ? count : 0);

        var stopwatch = Stopwatch.StartNew();
        var info = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, query);
        stopwatch.Stop();

        Assert.Null(info.Summarized);
        Assert.Null(info.Sanitized);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Processing took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void Process_QueryNestedWithinLimits_IsProcessed()
    {
        var query = "T | where a in (" + string.Concat(Enumerable.Repeat("(", 30)) + "1" + new string(')', 30) + ") | union (U | where b == 'secret')";

        var info = RunWithSmallStack(() => KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, query));

        Assert.Equal("T | where | union U | where", info.Summarized);
        Assert.NotNull(info.Sanitized);
        Assert.DoesNotContain("secret", info.Sanitized, StringComparison.Ordinal);
        Assert.EndsWith(") | union (U | where b == ?)", info.Sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void Process_BracketsInLiteralsAndComments_AreNotCounted()
    {
        var brackets = new string('(', 500);
        var query = $"T // {brackets}\n| where a == '{brackets}' and b == \"{brackets}\"";

        var info = KustoProcessor.Process(shouldSummarize: true, shouldSanitize: true, query);

        Assert.Equal("T | where", info.Summarized);
        Assert.Equal($"T // {brackets}\n| where a == ? and b == ?", info.Sanitized);
    }

    private static T RunWithSmallStack<T>(Func<T> func)
    {
        T? result = default;
        Exception? exception = null;

        var thread = new Thread(
            () =>
            {
                try
                {
                    result = func();
                }
                catch (Exception ex)
                {
                    exception = ex;
                }
            },
            maxStackSize: 1024 * 1024);

        thread.Start();
        thread.Join();

        if (exception != null)
        {
            throw new InvalidOperationException("The function threw an exception.", exception);
        }

        return result!;
    }
}
