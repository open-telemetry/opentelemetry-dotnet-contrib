// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if !NETFRAMEWORK
using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

#if NET
using System.Text;
#endif
using OpenTelemetry.Internal;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.SqlClient.Implementation;

internal sealed class SqlClientDiagnosticListener : ListenerHandler
{
    public const string SqlDataBeforeExecuteCommand = "System.Data.SqlClient.WriteCommandBefore";
    public const string SqlMicrosoftBeforeExecuteCommand = "Microsoft.Data.SqlClient.WriteCommandBefore";

    public const string SqlDataAfterExecuteCommand = "System.Data.SqlClient.WriteCommandAfter";
    public const string SqlMicrosoftAfterExecuteCommand = "Microsoft.Data.SqlClient.WriteCommandAfter";

    public const string SqlDataWriteCommandError = "System.Data.SqlClient.WriteCommandError";
    public const string SqlMicrosoftWriteCommandError = "Microsoft.Data.SqlClient.WriteCommandError";

#if NET
    private const string ContextInfoParameterName = "@opentelemetry_traceparent";
    private const string SetContextSql = $"set context_info {ContextInfoParameterName}";
    private const string InjectedCommandsKey = "OpenTelemetry.Instrumentation.SqlClient.InjectedCommands";

    private const string IL2026Justification = "Client application usage will ensure that core types from usage are preserved.";
#endif

#if NET
    private static readonly object InjectedCommandMarker = new();
    private static readonly Lazy<ConditionalWeakTable<IDbCommand, object>> InjectedCommands = GetSharedInjectedCommands();
#endif

    private static ConcurrentDictionary<Type, Func<IDbConnection, IDictionary?>?>? retrieveStatisticsCache;

    private readonly PropertyFetcher<IDbCommand> commandFetcher = new("Command");
    private readonly PropertyFetcher<Exception> exceptionFetcher = new("Exception");
    private readonly PropertyFetcher<int> exceptionNumberFetcher = new("Number");
    private readonly PropertyFetcher<IDictionary> statisticsFetcher = new("Statistics");
    private readonly PropertyFetcher<string> operationFetcher = new("Operation");

    // A command has either a span or a start timestamp. Keep its snapshot and
    // duration state together and use weak keys because cancellation can omit completion.
    private ConditionalWeakTable<IDbCommand, PendingCommand>? pendingCommands;

    public SqlClientDiagnosticListener(string sourceName)
        : base(sourceName)
    {
    }

    public override bool SupportsNullActivity => true;

#if NET
    internal int PendingCommandCount => Volatile.Read(ref this.pendingCommands)?.Count() ?? 0;
#endif

    public override void OnEventWritten(string name, object? payload)
    {
        if (SqlClientInstrumentation.Instance.HandleManager.TracingHandles == 0
            && SqlClientInstrumentation.Instance.HandleManager.MetricHandles == 0)
        {
            // A disabled listener still releases tracked commands. Stop spans only
            // on completion, since starting a reused command can supersede an earlier
            // execution for which the provider did not send a completion event.
            var completed = IsCompletionEvent(name);
            if (Volatile.Read(ref this.pendingCommands) != null
                && (completed || name is SqlDataBeforeExecuteCommand or SqlMicrosoftBeforeExecuteCommand)
                && TryFetchCommand(this.commandFetcher, payload, out var command))
            {
                var pendingCommand = this.TakePendingCommand(command);
                if (completed && pendingCommand?.Activity is { } activity)
                {
                    SqlTelemetryHelper.StopActivity(activity);
                }
            }

            return;
        }

        var options = SqlClientInstrumentation.Instance.GetTracingOptions();
        switch (name)
        {
            case SqlDataBeforeExecuteCommand:
            case SqlMicrosoftBeforeExecuteCommand:
                {
                    if (!TryFetchCommand(this.commandFetcher, payload, out var command))
                    {
                        SqlClientInstrumentationEventSource.Log.NullPayload(nameof(SqlClientDiagnosticListener), name);
                        return;
                    }

#if NET
                    if (IsInjectedCommand(command))
                    {
                        return;
                    }
#endif

                    // Clear any earlier execution for this command before tracking it again.
                    Volatile.Read(ref this.pendingCommands)?.Remove(command);

                    // Snapshot the connection details before the command executes. A connection which
                    // breaks while the command executes is closed before the error event is written,
                    // after which its Database reverts to the initial catalog of its connection string
                    // rather than the database the command was executed against.
                    var connection = command.Connection;
                    var databaseName = connection?.Database;
                    var dataSource = (connection as DbConnection)?.DataSource;

                    // Metrics-only fast path: if the ActivitySource has no listeners then StartActivity
                    // will always return null and no trace will be produced. Skip the (relatively
                    // expensive) connection tag derivation, query sanitization, filtering and enrichment
                    // entirely and only capture the start timestamp needed to compute the metric duration,
                    // and the connection details, for the matching WriteCommandAfter/WriteCommandError event.
                    if (!SqlTelemetryHelper.ActivitySource.HasListeners())
                    {
                        this.TrackCommand(command, dataSource, databaseName);
                        return;
                    }

                    var startTags = SqlTelemetryHelper.GetTagListFromConnectionInfo(dataSource, databaseName, out var activityName);

                    var commandType = command.CommandType;
                    var commandText = command.CommandText;

                    switch (commandType)
                    {
                        case CommandType.StoredProcedure:
                            DatabaseSemanticConventionHelper.AddTagsForSamplingAndUpdateActivityNameForStoredProcedure(
                                ref startTags,
                                commandText,
                                ref activityName);
                            break;

                        case CommandType.Text:
                            DatabaseSemanticConventionHelper.AddTagsForSamplingAndUpdateActivityNameForQueryText(
                                ref startTags,
                                commandText,
                                ref activityName,
                                dialect: SqlProcessor.SqlDialect.SqlServer);
                            break;

                        case CommandType.TableDirect:
                        default:
                            break;
                    }

                    var activity = SqlTelemetryHelper.StartActivity(activityName, startTags);

                    if (activity == null)
                    {
                        // There is no listener or it decided not to sample the current request.
                        this.TrackCommand(command, dataSource, databaseName);
                        return;
                    }

                    var pendingCommand = this.TrackCommand(command, dataSource, databaseName, activity);

                    // Snapshot the connection's cumulative returned row count before the command
                    // executes so that the after-handler can compute the per-command delta. The
                    // baseline is only captured for the executions whose row count is complete by
                    // the time the command finishes, which is also what makes the after-handler
                    // skip the others.
                    if (options.RecordReturnedRows &&
                        activity.IsAllDataRequested &&
                        TryFetchOperation(this.operationFetcher, payload, out var operation) &&
                        IsRowCountAvailableWhenCommandCompletes(operation))
                    {
                        pendingCommand.ReturnedRowsBaseline = GetConnectionReturnedRows(command);
                    }

#if NET
                    if (options.EnableTraceContextPropagation &&
                        command.CommandType is CommandType.Text && connection is { State: ConnectionState.Open })
                    {
                        using var setContextCommand = connection.CreateCommand();
                        setContextCommand.Transaction = command.Transaction;
                        setContextCommand.CommandText = SetContextSql;
                        setContextCommand.CommandType = CommandType.Text;
                        var parameter = setContextCommand.CreateParameter();
                        parameter.ParameterName = ContextInfoParameterName;

                        var tracedflags = FormatActivityTraceFlags(activity.ActivityTraceFlags);
                        var traceparent = $"00-{activity.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-{tracedflags}";

                        parameter.DbType = DbType.Binary;
                        parameter.Value = Encoding.UTF8.GetBytes(traceparent);
                        setContextCommand.Parameters.Add(parameter);

                        var commands = InjectedCommands.Value;
                        commands.Add(setContextCommand, InjectedCommandMarker);
                        try
                        {
                            setContextCommand.ExecuteNonQuery();
                        }
                        finally
                        {
                            commands.Remove(setContextCommand);
                        }
                    }
#endif

                    if (activity.IsAllDataRequested)
                    {
                        try
                        {
                            if (options.Filter?.Invoke(command) == false)
                            {
                                SqlClientInstrumentationEventSource.Log.CommandIsFilteredOut(activity.OperationName);
                                activity.IsAllDataRequested = false;
                                activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
                                return;
                            }
                        }
                        catch (Exception ex)
                        {
                            SqlClientInstrumentationEventSource.Log.CommandFilterException(ex);
                            activity.IsAllDataRequested = false;
                            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
                            return;
                        }

                        if (options.SetDbQueryParameters)
                        {
                            SqlParameterProcessor.AddQueryParameters(activity, command);
                        }

                        try
                        {
                            options.EnrichWithSqlCommand?.Invoke(activity, command);
                        }
                        catch (Exception ex)
                        {
                            SqlClientInstrumentationEventSource.Log.EnrichmentException(ex);
                        }
                    }
                }

                break;
            case SqlDataAfterExecuteCommand:
            case SqlDataWriteCommandError:
            case SqlMicrosoftAfterExecuteCommand:
            case SqlMicrosoftWriteCommandError:
                {
                    if (!TryFetchCommand(this.commandFetcher, payload, out var command))
                    {
                        return;
                    }

#if NET
                    if (IsInjectedCommand(command))
                    {
                        return;
                    }
#endif

                    // Consume this execution before invoking any stop observers. A callback
                    // may start a later execution reusing the same command object.
                    if (this.TakePendingCommand(command) is not { } pendingCommand)
                    {
                        return;
                    }

                    var hasError = name is SqlDataWriteCommandError or SqlMicrosoftWriteCommandError;
                    var activity = pendingCommand.Activity;
                    if (activity == null && SqlClientInstrumentation.Instance.HandleManager.MetricHandles == 0)
                    {
                        return;
                    }

                    var duration = activity == null ? SqlTelemetryHelper.CalculateDurationFromTimestamp(pendingCommand.BeginTimestamp) : 0d;
                    CommandType? commandType = null;
                    string? commandText = null;
                    try
                    {
                        // Exception and stop observers can reuse the command before we record its duration.
                        var type = command.CommandType;
                        commandText = type is CommandType.StoredProcedure or CommandType.Text ? command.CommandText : null;
                        commandType = type;

                        if (activity?.IsAllDataRequested == true)
                        {
                            if (hasError)
                            {
                                if (TryFetchException(this.exceptionFetcher, payload, out var exception))
                                {
                                    activity.AddTag(SemanticConventions.AttributeErrorType, exception.GetType().FullName);

                                    if (TryFetchExceptionNumber(this.exceptionNumberFetcher, exception, out var exceptionNumber))
                                    {
                                        activity.AddTag(SemanticConventions.AttributeDbResponseStatusCode, exceptionNumber.ToString(CultureInfo.InvariantCulture));
                                    }

                                    activity.SetStatus(ActivityStatusCode.Error);

                                    if (options.RecordException)
                                    {
                                        activity.AddException(exception);
                                    }
                                }
                                else
                                {
                                    SqlClientInstrumentationEventSource.Log.NullPayload(nameof(SqlClientDiagnosticListener), name);
                                }
                            }
                            else if (options.RecordReturnedRows &&
                                     pendingCommand.ReturnedRowsBaseline is long baseline &&
                                     TryFetchStatistics(this.statisticsFetcher, payload, out var statistics) &&
                                     GetReturnedRowsDelta(baseline, statistics) is { } returnedRows)
                            {
                                activity.SetTag(SemanticConventions.AttributeDbResponseReturnedRows, returnedRows);
                            }
                        }
                    }
                    finally
                    {
                        if (activity != null)
                        {
                            SqlTelemetryHelper.StopActivity(activity);
                            duration = activity.Duration.TotalSeconds;
                        }

                        if (commandType is { } recordedCommandType)
                        {
                            this.RecordDuration(pendingCommand, recordedCommandType, commandText, duration, payload, hasError);
                        }
                    }
                }

                break;
            default:
                break;
        }
    }

#if NET
    private static bool IsInjectedCommand(IDbCommand? command)
        => command != null && InjectedCommands.IsValueCreated && InjectedCommands.Value.TryGetValue(command, out _);

    private static Lazy<ConditionalWeakTable<IDbCommand, object>> GetSharedInjectedCommands()
    {
        // A named slot gives every load context the same lock for publishing the registry.
        lock (Thread.GetNamedDataSlot(InjectedCommandsKey))
        {
            if (AppContext.GetData(InjectedCommandsKey) is Lazy<ConditionalWeakTable<IDbCommand, object>> commands)
            {
                return commands;
            }

            // Use framework types and the default factory so the registry can outlive this assembly.
            var created = new Lazy<ConditionalWeakTable<IDbCommand, object>>();
            AppContext.SetData(InjectedCommandsKey, created);
            return created;
        }
    }
#endif

    private static string FormatActivityTraceFlags(ActivityTraceFlags flags)
    {
        // If new enum values are added in the future the Fallback path will ensure
        // that the handling is functionally correct, but the switch should be updated
        // to include the new value(s) for better readability and performance where possible.
        return flags switch
        {
            ActivityTraceFlags.None => "00",
            ActivityTraceFlags.Recorded => "01",
            (ActivityTraceFlags)2 => "02",
            ActivityTraceFlags.Recorded | ActivityTraceFlags.RandomTraceId => "03",
            _ => Fallback((byte)flags),
        };

        static string Fallback(byte flags)
        {
            // IDE0302 suppressed as benchmarking showed that the explicitly stackalloc'd variant was more performant
#pragma warning disable IDE0302 // Simplify collection initialization
            Span<char> buffer = stackalloc char[2];
#pragma warning restore IDE0302 // Simplify collection initialization

            buffer[0] = GetHexChar(flags >> 4);
            buffer[1] = GetHexChar(flags & 0xF);

            return buffer.ToString();

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static char GetHexChar(int value)
            {
                return (char)(value + (value < 10 ? '0' : 'a' - 10));
            }
        }
    }

#if NET
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = IL2026Justification)]
#endif
    private static bool TryFetchCommand(
        PropertyFetcher<IDbCommand> fetcher,
        object? payload,
        [NotNullWhen(true)] out IDbCommand? command)
        => fetcher.TryFetch(payload, out command) && command != null;

#if NET
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = IL2026Justification)]
#endif
    private static bool TryFetchException(
        PropertyFetcher<Exception> fetcher,
        object? payload,
        [NotNullWhen(true)] out Exception? exception)
        => fetcher.TryFetch(payload, out exception);

#if NET
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = IL2026Justification)]
#endif
    private static bool TryFetchExceptionNumber(
        PropertyFetcher<int> fetcher,
        Exception exception,
        out int number)
        => fetcher.TryFetch(exception, out number);

#if NET
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = IL2026Justification)]
#endif
    private static bool TryFetchStatistics(
        PropertyFetcher<IDictionary> fetcher,
        object? payload,
        [NotNullWhen(true)] out IDictionary? statistics)
        => fetcher.TryFetch(payload, out statistics) && statistics != null;

#if NET
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = IL2026Justification)]
#endif
    private static bool TryFetchOperation(
        PropertyFetcher<string> fetcher,
        object? payload,
        [NotNullWhen(true)] out string? operation)
        => fetcher.TryFetch(payload, out operation) && operation != null;

    // The connection statistics are only updated as the response from the server is consumed, which
    // for the reader-based executions (ExecuteReader and ExecuteXmlReader) happens once the command
    // has completed and the activity has already been stopped. The row counts observed when those
    // commands complete therefore do not describe the rows the operation returns, so the row counts
    // are only used for the executions which consume the response before the command completes:
    // ExecuteNonQuery (rows affected) and ExecuteScalar (the single row that is read).
    //
    // SqlClient derives the operation name from the name of the member which wrote the event (using
    // CallerMemberName), so the members which implement the asynchronous overloads are matched by
    // looking for the relevant substring rather than by an exact name. For example, executing a
    // command with ExecuteNonQueryAsync() reports InternalExecuteNonQueryAsync for the before event
    // and CleanupAfterExecuteNonQueryAsync for the after event.
    private static bool IsRowCountAvailableWhenCommandCompletes(string operation) =>
        operation.Contains("NonQuery", StringComparison.Ordinal) ||
        operation.Contains("Scalar", StringComparison.Ordinal);

    // Both System.Data.SqlClient.SqlConnection and Microsoft.Data.SqlClient.SqlConnection
    // expose a public RetrieveStatistics() method that returns an IDictionary snapshot of
    // the connection's cumulative statistics. We look the method up once per concrete
    // connection type and cache a delegate so that subsequent calls avoid repeated
    // reflection lookups.
    private static long GetConnectionReturnedRows(IDbCommand command)
    {
        var connection = command.Connection;
        if (connection == null)
        {
            return 0L;
        }

        try
        {
            retrieveStatisticsCache ??= [];
            var retrieve = retrieveStatisticsCache.GetOrAdd(connection.GetType(), CreateRetrieveStatisticsDelegate);
            if (retrieve?.Invoke(connection) is IDictionary stats && stats["SelectRows"] is long selectRows)
            {
                return selectRows;
            }
        }
        catch
        {
            // Statistics not available from this connection type; baseline defaults to zero.
        }

        return 0L;
    }

#if NET
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = IL2026Justification)]
#endif
    private static Func<IDbConnection, IDictionary?>? CreateRetrieveStatisticsDelegate(Type connectionType)
    {
        var method = connectionType.GetMethod("RetrieveStatistics", Type.EmptyTypes);
        return method == null
            ? null
            : connection => method.Invoke(connection, null) as IDictionary;
    }

    // db.response.returned_rows describes the rows the operation returned, so only the
    // connection's SelectRows counter is used. The statistics also report the number of rows
    // affected by data manipulation commands (IduRows), but rows affected by an
    // INSERT/UPDATE/DELETE are not rows returned by it, so that counter is deliberately
    // ignored: a command which returns no rows reports 0, including when it affected rows.
    //
    // The counter is cumulative for the lifetime of the connection, so the pre-command
    // baseline is subtracted to obtain the number of rows returned by this command.
    private static long? GetReturnedRowsDelta(long baseline, IDictionary statistics)
        => statistics["SelectRows"] is long selectRows ? selectRows - baseline : null;

    private static bool IsCompletionEvent(string name) =>
        name is SqlDataAfterExecuteCommand or SqlDataWriteCommandError
            or SqlMicrosoftAfterExecuteCommand or SqlMicrosoftWriteCommandError;

    private PendingCommand TrackCommand(IDbCommand command, string? dataSource, string? databaseName, Activity? activity = null)
    {
        var commands = Volatile.Read(ref this.pendingCommands);
        if (commands == null)
        {
            var created = new ConditionalWeakTable<IDbCommand, PendingCommand>();
            commands = Interlocked.CompareExchange(ref this.pendingCommands, created, null) ?? created;
        }

        var pendingCommand = new PendingCommand(dataSource, databaseName, activity);
#if NET
        commands.AddOrUpdate(command, pendingCommand);
#else
        commands.Add(command, pendingCommand);
#endif
        return pendingCommand;
    }

    private PendingCommand? TakePendingCommand(IDbCommand command)
    {
        var commands = Volatile.Read(ref this.pendingCommands);
        if (commands == null)
        {
            return null;
        }

#if NET
        return commands.Remove(command, out var pendingCommand) ? pendingCommand : null;
#else
        return commands.TryGetValue(command, out var pendingCommand) && commands.Remove(command) ? pendingCommand : null;
#endif
    }

    private void RecordDuration(
        PendingCommand pendingCommand,
        CommandType commandType,
        string? commandText,
        double duration,
        object? payload,
        bool hasError)
    {
        if (SqlClientInstrumentation.Instance.HandleManager.MetricHandles == 0)
        {
            return;
        }

        // Derive metric dimensions from the command and its connection snapshot.
        // Activity processors and enrichment must not be able to change them.
        var tags = SqlTelemetryHelper.GetTagListFromConnectionInfo(
            pendingCommand.DataSource,
            pendingCommand.DatabaseName,
            out var ignored);

        if (commandType is CommandType.StoredProcedure)
        {
            DatabaseSemanticConventionHelper.AddTagsForSamplingAndUpdateActivityNameForStoredProcedure(
                ref tags,
                commandText,
                ref ignored);
        }
        else if (commandType is CommandType.Text)
        {
            var querySummary = SqlProcessor.GetSanitizedSql(commandText, SqlProcessor.SqlDialect.SqlServer).DbQuerySummary;
            if (!string.IsNullOrEmpty(querySummary))
            {
                tags.Add(SemanticConventions.AttributeDbQuerySummary, querySummary);
            }
        }

        if (hasError && TryFetchException(this.exceptionFetcher, payload, out var exception))
        {
            tags.Add(SemanticConventions.AttributeErrorType, exception.GetType().FullName);

            if (TryFetchExceptionNumber(this.exceptionNumberFetcher, exception, out var exceptionNumber))
            {
                tags.Add(SemanticConventions.AttributeDbResponseStatusCode, exceptionNumber.ToString(CultureInfo.InvariantCulture));
            }
        }

        SqlTelemetryHelper.DbClientOperationDuration.Record(duration, tags);
    }

    private sealed class PendingCommand(string? dataSource, string? databaseName, Activity? activity)
    {
        public Activity? Activity { get; } = activity;

        public long BeginTimestamp { get; } = activity == null ? Stopwatch.GetTimestamp() : 0;

        public string? DataSource { get; } = dataSource;

        public string? DatabaseName { get; } = databaseName;

        public long? ReturnedRowsBaseline { get; set; }
    }
}
#endif
