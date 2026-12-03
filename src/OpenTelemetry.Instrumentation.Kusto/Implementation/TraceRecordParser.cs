// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Buffers;
#endif

namespace OpenTelemetry.Instrumentation.Kusto.Implementation;

/// <summary>
/// Class that parses the delimited messages in <see cref="global::Kusto.Cloud.Platform.Utils.TraceRecord"/> instances.
/// </summary>
internal class TraceRecordParser
{
#if NET
    private static readonly SearchValues<char> Delimiters = SearchValues.Create([',', '\n']);
#else
    private static readonly char[] Delimiters = [',', '\n'];
#endif

    /// <summary>
    /// Parses the message the Kusto client writes when it starts an HTTP request.
    /// </summary>
    /// <param name="message">The trace message.</param>
    /// <param name="clientRequestId">
    /// The client request id written to the message, if it is known. When it is empty, the id is not known and the
    /// query text is only returned if it can be located without it.
    /// </param>
    /// <param name="requestBodyTraced">
    /// Whether the client is known to write the query text to the message. Only used when
    /// <paramref name="clientRequestId"/> is empty.
    /// </param>
    /// <returns>The parsed message.</returns>
    public static ParsedRequestStart ParseRequestStart(ReadOnlySpan<char> message, ReadOnlySpan<char> clientRequestId, bool requestBodyTraced = false)
    {
        var uri = ExtractValueBetween(message, "Uri=").ToString();
        _ = Uri.TryCreate(uri, UriKind.Absolute, out var parsed);
        var queryText = ExtractQueryText(message, clientRequestId, requestBodyTraced);

        // The query text, when it is returned, is the end of the message. When the client request id is known it
        // is only returned if it follows that field, so no other field is within it and it can be left out of the
        // search. When the id is not known, the query text is inferred and so may include the genuine database
        // name, so the whole message must be searched.
        var database = ExtractDatabase(clientRequestId.IsEmpty ? message : message.Slice(0, message.Length - queryText.Length));

        // The port is only recorded when it is not the default port for the scheme.
        var port = parsed is { IsDefaultPort: false } ? parsed.Port : (int?)null;

        return new ParsedRequestStart(parsed?.DnsSafeHost, port, database, queryText);
    }

    public static ParsedException ParseException(ReadOnlySpan<char> message)
    {
        var errorMessage = ExtractValueBetween(message, "ErrorMessage=", newlineOnly: true);
        var errorType = ExtractValueBetween(message, "Exception object created: ", newlineOnly: true);
        return new ParsedException(errorMessage, errorType);
    }

    private static ReadOnlySpan<char> ExtractDatabase(ReadOnlySpan<char> message)
    {
        const string Field = ", DatabaseName=";

        // The URI is written unescaped ahead of the database name and can contain values supplied by callers of
        // the application (e.g. the table and mapping names of a streaming ingestion), as can the fields written
        // after it (e.g. ClientRequestId), so any of them could contain the text of the DatabaseName field.
        // The client always writes the genuine field, so if there is more than one candidate it is ambiguous
        // which one is genuine, so return nothing.
        var remaining = message.SliceAfter(Field);
        return remaining.Contains(Field, StringComparison.Ordinal) ? [] : ExtractValueBetween(message, Field);
    }

    private static ReadOnlySpan<char> ExtractQueryText(ReadOnlySpan<char> message, ReadOnlySpan<char> clientRequestId, bool requestBodyTraced)
    {
        const string TextField = ", text=";

        // Query text may have embedded delimiters, however it is always the last field in the message.
        // The fields written before it (DatabaseName, ClientRequestId) are not escaped and may be supplied by
        // callers of the application, so they may contain "text=" themselves. Rather than searching for it, step
        // over the ClientRequestId field, whose value is known, and only accept the query text if the "text="
        // field immediately follows it. If the message does not have that shape, no query text is returned.
        var remaining = message.SliceAfter(", ClientRequestId=");

        if (clientRequestId.IsEmpty)
        {
            // The id is not known (the client request id may be overridden within an existing Kusto activity), so
            // the "text=" field can only be trusted if there is no other candidate. If the client request id or
            // the query itself contains ", text=" it is ambiguous which one starts the query, so return nothing.
            // Without the query text in the message, any ", text=" present must have been supplied by the caller.
            if (!requestBodyTraced)
            {
                return [];
            }

            var queryText = remaining.SliceAfter(TextField);
            return queryText.Contains(TextField, StringComparison.Ordinal) ? [] : queryText;
        }

        if (!remaining.StartsWith(clientRequestId))
        {
            return [];
        }

        // The database name is also written unescaped, ahead of the client request id, so it could contain what
        // looks like the client request id field (including one that overlaps the genuine field), or the query
        // could. The genuine field always follows, so if the same field appears again anywhere after the one found
        // it is ambiguous which one is genuine, so return nothing. This is checked before stepping over the id or
        // the IP addresses, as those steps could otherwise consume the genuine field.
        if (ContainsClientRequestIdField(remaining, clientRequestId))
        {
            return [];
        }

        remaining = remaining.Slice(clientRequestId.Length);

        // The client may write the IP addresses of the server between the ClientRequestId and text fields.
        if (remaining.StartsWith(", IpAddresses=("))
        {
            remaining = remaining.SliceAfter(")");
        }

        return remaining.StartsWith(TextField) ? remaining.Slice(TextField.Length) : [];
    }

    private static bool ContainsClientRequestIdField(ReadOnlySpan<char> span, ReadOnlySpan<char> clientRequestId)
    {
        const string Field = ", ClientRequestId=";

        // The client request id is caller controlled, so it can be made of repeated copies of the field name, which
        // makes every candidate match a long prefix of the id before it fails. Comparing each candidate in full would
        // then take time proportional to the product of the lengths of the id and the message. Bound the total number
        // of characters compared to the length of the message, and treat the message as ambiguous when it is
        // exceeded. Messages that are not crafted to cause this have few candidates that mismatch quickly.
        var budget = span.Length;

        int index;
        while ((index = span.IndexOf(Field)) >= 0)
        {
            span = span.Slice(index + Field.Length);

            var length = Math.Min(span.Length, clientRequestId.Length);
            var matched = 0;

            while (matched < length && span[matched] == clientRequestId[matched])
            {
                matched++;
            }

            if (matched == clientRequestId.Length)
            {
                return true;
            }

            budget -= matched + 1;

            if (budget < 0)
            {
                return true;
            }
        }

        return false;
    }

    private static ReadOnlySpan<char> ExtractValueBetween(ReadOnlySpan<char> haystack, ReadOnlySpan<char> needle, bool newlineOnly = false)
    {
        var remaining = haystack.SliceAfter(needle);

        // Comma-delimited messages separate fields with commas, but newline-delimited messages (e.g. exception
        // payloads) can have values that legitimately contain commas, so those must only be split on newline.
        var endIndex = newlineOnly ? remaining.IndexOf('\n') : remaining.IndexOfAny(Delimiters);
        if (endIndex < 0)
        {
            endIndex = remaining.Length;
        }

        var result = remaining.Slice(0, endIndex);
        result = result.Trim(); // Trim to specifically handle newlines, which may be multiple characters

        return result;
    }

    internal readonly ref struct ParsedRequestStart
    {
        public readonly string? ServerAddress;
        public readonly int? ServerPort;
        public readonly ReadOnlySpan<char> Database;
        public readonly ReadOnlySpan<char> QueryText;

        public ParsedRequestStart(string? serverAddress, int? serverPort, ReadOnlySpan<char> database, ReadOnlySpan<char> queryText)
        {
            this.ServerAddress = serverAddress;
            this.ServerPort = serverPort;
            this.Database = database;
            this.QueryText = queryText;
        }
    }

    internal readonly ref struct ParsedException
    {
        public readonly ReadOnlySpan<char> ErrorMessage;
        public readonly ReadOnlySpan<char> ErrorType;

        public ParsedException(ReadOnlySpan<char> errorMessage, ReadOnlySpan<char> errorType)
        {
            this.ErrorMessage = errorMessage;
            this.ErrorType = errorType;
        }
    }
}
