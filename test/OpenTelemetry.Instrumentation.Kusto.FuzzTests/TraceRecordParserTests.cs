// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using FsCheck;
using FsCheck.Xunit;
using OpenTelemetry.Instrumentation.Kusto.Implementation;

namespace OpenTelemetry.Instrumentation.Kusto.FuzzTests;

public static class TraceRecordParserTests
{
    private const int MaxTest = 1_000;

    [Property(MaxTest = MaxTest)]
    public static void ParseRequestStart_Arbitrary_Input_Does_Not_Throw(NonEmptyString input)
    {
        // The parser returns a ref struct, which cannot cross a lambda boundary, so it is called directly;
        // an exception escaping the call fails the property.
        var parsed = TraceRecordParser.ParseRequestStart(input.Get.AsSpan(), input.Get.AsSpan());

        _ = parsed.QueryText.Length;
    }

    [Property(MaxTest = MaxTest)]
    public static void ParseException_Arbitrary_Input_Does_Not_Throw(NonEmptyString input)
    {
        var parsed = TraceRecordParser.ParseException(input.Get.AsSpan());

        _ = parsed.ErrorMessage.Length;
    }

    [Property(MaxTest = MaxTest)]
    public static void ParseRequestStart_Extracts_Trailing_Query_Text(NonEmptyString input)
    {
        // text= is documented to be the last field, so everything after it is the query text verbatim.
        var query = input.Get.Replace("\r", " ").Replace("\n", " ");
        var message = $"$$HTTPREQUEST[RestClient2]: Verb=POST, Uri=https://cluster.kusto.windows.net/, DatabaseName=NetDefaultDB, ClientRequestId=KD2RunQuery;1, text={query}";

        var parsed = TraceRecordParser.ParseRequestStart(message.AsSpan(), "KD2RunQuery;1".AsSpan());

        // A query that contains the client request id field is ambiguous, so no query text is returned for it.
        var expected = query.Contains(", ClientRequestId=KD2RunQuery;1", StringComparison.Ordinal) ? string.Empty : query;

        Assert.Equal(expected, parsed.QueryText.ToString());
    }

    [Property(MaxTest = MaxTest)]
    public static void ParseRequestStart_Query_Text_Is_Not_Taken_From_Client_Request_Id(NonEmptyString input)
    {
        // The client request id is written unescaped ahead of the query text; whatever it contains
        // (including ", text="), the query text is either the field that follows it or nothing. Nothing is
        // returned if the message is ambiguous, such as a client request id that repeats the client request id
        // field enough to exhaust the parser's comparison budget.
        var clientRequestId = input.Get;
        var message = $"$$HTTPREQUEST[RestClient2]: Verb=POST, Uri=https://cluster.kusto.windows.net/, DatabaseName=NetDefaultDB, ClientRequestId={clientRequestId}, text=StormEvents | take 10";

        var parsed = TraceRecordParser.ParseRequestStart(message.AsSpan(), clientRequestId.AsSpan());

        var queryText = parsed.QueryText.ToString();
        Assert.True(queryText.Length == 0 || queryText == "StormEvents | take 10");
    }

    [Property(MaxTest = MaxTest)]
    public static void ParseRequestStart_Unknown_Client_Request_Id_Never_Returns_Caller_Text(NonEmptyString input)
    {
        // Without the client request id the query text is either the real query or nothing,
        // whatever the caller-supplied client request id contains.
        var message = $"$$HTTPREQUEST[RestClient2]: Verb=POST, Uri=https://cluster.kusto.windows.net/, DatabaseName=NetDefaultDB, ClientRequestId={input.Get}, text=StormEvents | take 10";

        var parsed = TraceRecordParser.ParseRequestStart(message.AsSpan(), [], requestBodyTraced: true);

        var queryText = parsed.QueryText.ToString();
        Assert.True(queryText.Length == 0 || queryText == "StormEvents | take 10");
    }

    [Property(MaxTest = MaxTest)]
    public static void ParseRequestStart_Extracts_Database(NonEmptyString input)
    {
        var database = new string([.. input.Get.Where(char.IsLetterOrDigit).Take(32)]);
        if (string.IsNullOrEmpty(database))
        {
            database = "NetDefaultDB";
        }

        var message = $"$$HTTPREQUEST[RestClient2]: Verb=POST, Uri=https://cluster.kusto.windows.net/, DatabaseName={database}, text=StormEvents | take 10";

        var parsed = TraceRecordParser.ParseRequestStart(message.AsSpan(), []);

        Assert.Equal(database, parsed.Database.ToString());
    }

    [Property(MaxTest = MaxTest)]
    public static void ParseRequestStart_Database_Is_Not_Taken_From_Uri_Or_Client_Request_Id(NonEmptyString input, bool inUri, bool delimited)
    {
        // The URI and the client request id are written unescaped around the database name and may be supplied by
        // callers of the application; whatever they contain (including ", DatabaseName="), the database is either
        // the field of the request or nothing.
        var lookalike = $"{input.Get}{(delimited ? ", " : string.Empty)}DatabaseName={input.Get}";
        var mappingName = inUri ? lookalike : "StormEventsCsv";
        var clientRequestId = inUri ? "KD2RunQuery;1" : lookalike;
        var message = $"$$HTTPREQUEST[RestClient2]: Verb=POST, Uri=https://cluster.kusto.windows.net/v1/rest/ingest/NetDefaultDB/StormEvents?streamFormat=csv&mappingName={mappingName}, DatabaseName=NetDefaultDB, App=testhost, User=user, ClientVersion=Kusto.Dotnet.Client:{{14.2.4}}, ClientRequestId={clientRequestId}";

        var parsed = TraceRecordParser.ParseRequestStart(message.AsSpan(), clientRequestId.AsSpan());

        var database = parsed.Database.ToString();
        Assert.True(database.Length == 0 || database == "NetDefaultDB");
    }
}
