// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using OpenTelemetry.Trace;
using ActivitySourceFactory = OpenTelemetry.Trace.ActivitySourceFactory;

namespace OpenTelemetry.Instrumentation.SqlClient.Implementation;

/// <summary>
/// Helper class to hold common properties used by both SqlClientDiagnosticListener on .NET Core
/// and SqlEventSourceListener on .NET Framework.
/// </summary>
internal sealed class SqlTelemetryHelper
{
    public const string MicrosoftSqlServerDbSystemName = "microsoft.sql_server";

    public static readonly Version SemanticConventionsVersion = new(1, 45, 0);
    public static readonly ActivitySource ActivitySource = ActivitySourceFactory.Create<SqlTelemetryHelper>(SemanticConventionsVersion);
    public static readonly Meter Meter = Metrics.MeterFactory.Create<SqlTelemetryHelper>(SemanticConventionsVersion);

    public static readonly Histogram<double> DbClientOperationDuration = Meter.CreateHistogram(
        "db.client.operation.duration",
        unit: "s",
        description: "Duration of database client operations.",
        advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.001, 0.005, 0.01, 0.05, 0.1, 0.5, 1, 5, 10] });

    public static TagList GetTagListFromConnectionInfo(string? dataSource, string? databaseName, out string activityName)
    {
        activityName = MicrosoftSqlServerDbSystemName;

        TagList tags = default;

        tags.Add(SemanticConventions.AttributeDbSystemName, MicrosoftSqlServerDbSystemName);

        if (dataSource != null)
        {
            var connectionDetails = SqlConnectionDetails.ParseFromDataSource(dataSource);

            if (databaseName is { Length: > 0 })
            {
                var dbNamespace = connectionDetails.GetDbNamespace(databaseName);
                tags.Add(SemanticConventions.AttributeDbNamespace, dbNamespace);
                activityName = dbNamespace;
            }

            var serverAddress = connectionDetails.ServerHostName ?? connectionDetails.ServerIpAddress;
            if (!string.IsNullOrEmpty(serverAddress))
            {
                tags.Add(SemanticConventions.AttributeServerAddress, serverAddress);
                if (connectionDetails.BoxedPort is { } port)
                {
                    tags.Add(SemanticConventions.AttributeServerPort, port);
                }

                if (activityName == MicrosoftSqlServerDbSystemName)
                {
                    activityName = connectionDetails.ServerAddressAndPort!;
                }
            }
        }
        else if (databaseName is { Length: > 0 })
        {
            tags.Add(SemanticConventions.AttributeDbNamespace, databaseName);
            activityName = databaseName;
        }

        return tags;
    }

    public static Activity? StartActivity(string name, TagList tags)
    {
        var current = Activity.Current;
        if (current is { IsStopped: true })
        {
            return StartActivityWithRestoredExecutionContext(name, tags);
        }

        // Completion can run in another execution context. Detach the command here so that
        // subsequent commands cannot inherit it from their caller.
        var activity = ActivitySource.CreateActivity(name, ActivityKind.Client, default(ActivityContext), tags);
        if (activity == null)
        {
            return null;
        }

        try
        {
            return StartCommandActivity(activity);
        }
        finally
        {
            RestoreCurrent(current, activity);
        }
    }

    /// <summary>
    /// Stops the activity of a command and preserves an unrelated current activity when it completes.
    /// </summary>
    /// <param name="activity">The activity of the command.</param>
    public static void StopActivity(Activity activity)
    {
        // Stopping an activity sets the current activity to its parent, which is not necessarily the
        // current activity of the execution context which the command completes on.
        var current = Activity.Current;
        var isCurrent = ReferenceEquals(current, activity);

        try
        {
            if (!isCurrent && current is { IsStopped: true })
            {
                RunWithRestoredExecutionContext(activity.Stop);
                return;
            }

            try
            {
                activity.Stop();
            }
            finally
            {
                if (!isCurrent)
                {
                    RestoreCurrent(current, activity.Parent);
                }
                else if (activity.IsStopped && ReferenceEquals(Activity.Current, activity))
                {
                    // A throwing stop observer can prevent Activity.Stop from unwinding this span.
                    RestoreCurrent(activity.Parent, activity);
                }
            }
        }
        catch (Exception ex)
        {
            // The duration is already set when Activity.Stop notifies observers. Let the completion
            // handler record its metric even if an observer fails.
            SqlClientInstrumentationEventSource.Log.UnknownErrorProcessingEvent(nameof(SqlTelemetryHelper), nameof(StopActivity), ex);
        }
    }

    internal static double CalculateDurationFromTimestamp(long begin)
        => Stopwatch.GetElapsedTime(begin).TotalSeconds;

    private static Activity? StartActivityWithRestoredExecutionContext(string name, TagList tags)
    {
        Activity? activity = null;
        RunWithRestoredExecutionContext(() =>
        {
            if (ActivitySource.CreateActivity(name, ActivityKind.Client, default(ActivityContext), tags) is { } created)
            {
                activity = StartCommandActivity(created);
            }
        });

        return activity;
    }

    private static Activity StartCommandActivity(Activity activity)
    {
        try
        {
            return activity.Start();
        }
        catch
        {
            if (activity.Id != null && !activity.IsStopped)
            {
                // ActivityStarted can throw after the span becomes current but before the
                // command can track it. Close it without exporting a partially initialized span.
                activity.IsAllDataRequested = false;
                activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
                StopActivity(activity);
            }

            throw;
        }
    }

    private static void RestoreCurrent(Activity? current, Activity? introduced)
    {
        Activity.Current = current;

        // A listener or a concurrent operation can stop a previously live caller. The public setter
        // refuses stopped activities. If it could not restore the caller, clear the activity this
        // operation introduced instead of leaving it attached to the caller's context.
        if (current is { IsStopped: true }
            && !ReferenceEquals(current, introduced)
            && ReferenceEquals(Activity.Current, introduced))
        {
            Activity.Current = null;
        }
    }

    private static void RunWithRestoredExecutionContext(Action action)
    {
        // The public Activity.Current setter cannot restore a stopped activity. Run the callback
        // synchronously in a copy-on-write execution context, as at the start of an async method.
        // The builder restores the original context even if execution context flow is suppressed.
        var callback = new ActivityCallback(action);
        AsyncTaskMethodBuilder.Create().Start(ref callback);
    }

    private readonly struct ActivityCallback(Action action) : IAsyncStateMachine
    {
        public void MoveNext() => action();

        public void SetStateMachine(IAsyncStateMachine stateMachine) => throw new NotSupportedException();
    }
}
