// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Data;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using Microsoft.Data.SqlClient;
using OpenTelemetry.Instrumentation.SqlClient.Implementation;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.SqlClient.Tests;

[Collection("SqlClient")]
public class SqlClientTraceContextPropagationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PropagationSkipsOnlyTheInternallyCreatedCommand(bool matchingCommandText, bool changeOptionsDuringInjection)
    {
        var activities = new List<Activity>();
        var metrics = new List<Metric>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSqlClientInstrumentation(options => options.EnableTraceContextPropagation = true)
            .AddInMemoryExporter(activities)
            .Build();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddSqlClientInstrumentation()
            .AddInMemoryExporter(metrics)
            .Build();
        using var connection = new PropagationConnection(changeOptionsDuringInjection);
        using var command = new FakeDbCommand
        {
            CommandType = CommandType.Text,
            CommandText = "select 1",
            Connection = connection,
        };

        if (matchingCommandText)
        {
            command.CommandText = "set context_info @opentelemetry_traceparent";
        }

        MockCommandExecutor.ExecuteCommand(command, SqlClientLibrary.MicrosoftDataSqlClient, statistics: null);

        var activity = Assert.Single(activities);
        Assert.True(activity.IsStopped);
        Assert.Equal($"00-{activity.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-{(byte)activity.ActivityTraceFlags:x2}", connection.TraceParent);

        Assert.True(meterProvider.ForceFlush());
        var metric = Assert.Single(metrics, metric => metric.Name == "db.client.operation.duration");
        foreach (var point in metric.GetMetricPoints())
        {
            Assert.Equal(1, point.GetHistogramCount());
        }
    }

    [Fact]
    public void InstrumentationCopiesSkipEachOthersInjectedCommands()
    {
        _ = RunInCollectibleContext(ExecuteWithCollectibleInstrumentation);
    }

    [Fact]
    public void SharedInjectedCommandsDoNotRetainTheInstrumentationAssembly()
    {
        var reference = RunInCollectibleContext(static assembly =>
        {
            var listenerType = assembly.GetType(typeof(SqlClientDiagnosticListener).FullName!, throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(listenerType.TypeHandle);
        });
        for (var i = 0; i < 10 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunInCollectibleContext(Action<Assembly> execute)
    {
        var context = new AssemblyLoadContext("SqlClient propagation test", isCollectible: true);
        try
        {
            using var assemblyStream = typeof(SqlClientTraceContextPropagationTests).Assembly
                .GetManifestResourceStream("CollectibleInstrumentation.dll");
            Assert.NotNull(assemblyStream);
            execute(context.LoadFromStream(assemblyStream));
        }
        finally
        {
            context.Unload();
        }

        return new(context, trackResurrection: true);
    }

    private static void ExecuteWithCollectibleInstrumentation(Assembly assembly)
    {
        var activities = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddSqlClientInstrumentation(options => options.EnableTraceContextPropagation = true)
            .AddInMemoryExporter(activities)
            .Build();
        using var source = new DiagnosticListener(SqlClientInstrumentation.SqlClientDiagnosticListenerName);

        var instrumentationType = assembly.GetType(typeof(SqlClientInstrumentation).FullName!, throwOnError: true)!;
        using var instrumentation = (IDisposable)instrumentationType
            .GetField(nameof(SqlClientInstrumentation.Instance), BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var optionsType = assembly.GetType(typeof(SqlClientTraceInstrumentationOptions).FullName!, throwOnError: true)!;
        var options = Activator.CreateInstance(optionsType);
        optionsType.GetProperty(nameof(SqlClientTraceInstrumentationOptions.EnableTraceContextPropagation), BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(options, true);
        using var handle = (IDisposable)instrumentationType
            .GetMethod(nameof(SqlClientInstrumentation.AddTracingHandle), BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(instrumentation, [options])!;

        var telemetryType = assembly.GetType(typeof(SqlTelemetryHelper).FullName!, throwOnError: true)!;
        using var activitySource = (ActivitySource)telemetryType.GetField(nameof(SqlTelemetryHelper.ActivitySource))!.GetValue(null)!;
        using var meter = (Meter)telemetryType.GetField(nameof(SqlTelemetryHelper.Meter))!.GetValue(null)!;
        var eventSourceType = assembly.GetType(typeof(SqlClientInstrumentationEventSource).FullName!, throwOnError: true)!;
        using var eventSource = (EventSource)eventSourceType.GetField(nameof(SqlClientInstrumentationEventSource.Log))!.GetValue(null)!;

        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var connection = new PropagationConnection(changeOptionsDuringInjection: false, injected => PublishExecution(source, injected));
        using var command = new FakeDbCommand
        {
            CommandType = CommandType.Text,
            CommandText = "select 1",
            Connection = connection,
        };

        PublishExecution(source, command);

        Assert.False(connection.AttemptedRecursiveInjection);
        Assert.Equal(2, connection.InjectionCount);
        Assert.Equal(2, activities.Count);
        Assert.All(activities, activity => Assert.True(activity.IsStopped));
    }

    private static void PublishExecution(DiagnosticListener source, IDbCommand command)
    {
        var payload = new { Command = command };
        source.Write(SqlClientDiagnosticListener.SqlMicrosoftBeforeExecuteCommand, payload);
        source.Write(SqlClientDiagnosticListener.SqlMicrosoftAfterExecuteCommand, payload);
    }

    private sealed class PropagationConnection(bool changeOptionsDuringInjection, Action<IDbCommand>? executeCommand = null) : FakeDbConnection
    {
        private readonly Action<IDbCommand> publishCommand = executeCommand
            ?? (static command => MockCommandExecutor.ExecuteCommand(command, SqlClientLibrary.MicrosoftDataSqlClient, statistics: null));

        private bool publishingPropagation;

        public string? TraceParent { get; private set; }

        public int InjectionCount { get; private set; }

        public bool AttemptedRecursiveInjection { get; private set; }

        public override ConnectionState State => ConnectionState.Open;

        public override IDbCommand CreateCommand() => new PropagationCommand(this);

        public void ExecutePropagationCommand(PropagationCommand command, byte[] payload)
        {
            if (this.publishingPropagation)
            {
                this.AttemptedRecursiveInjection = true;
                return;
            }

            this.InjectionCount++;
            using var provider = changeOptionsDuringInjection
                ? Sdk.CreateTracerProviderBuilder()
                    .AddSqlClientInstrumentation(options => options.EnableTraceContextPropagation = false)
                    .Build()
                : null;

            this.TraceParent = Encoding.UTF8.GetString(payload);

            // The underlying provider reports telemetry callbacks for the injected command too.
            this.publishingPropagation = true;
            try
            {
                this.publishCommand(command);
            }
            finally
            {
                this.publishingPropagation = false;
            }
        }
    }

    private sealed class PropagationCommand(PropagationConnection connection) : IDbCommand
    {
        private readonly SqlCommand parameters = new();

        [AllowNull]
        public string CommandText { get; set; } = string.Empty;

        public int CommandTimeout { get; set; }

        public CommandType CommandType { get; set; }

        public IDbConnection? Connection { get; set; } = connection;

        public IDataParameterCollection Parameters => this.parameters.Parameters;

        public IDbTransaction? Transaction { get; set; }

        public UpdateRowSource UpdatedRowSource { get; set; }

        public void Cancel() => throw new NotImplementedException();

        public IDbDataParameter CreateParameter() => this.parameters.CreateParameter();

        public void Dispose() => this.parameters.Dispose();

        public int ExecuteNonQuery()
        {
            var payload = Assert.IsType<byte[]>(this.parameters.Parameters[0].Value);
            connection.ExecutePropagationCommand(this, payload);
            return 0;
        }

        public IDataReader ExecuteReader() => throw new NotImplementedException();

        public IDataReader ExecuteReader(CommandBehavior behavior) => throw new NotImplementedException();

        public object? ExecuteScalar() => throw new NotImplementedException();

        public void Prepare() => throw new NotImplementedException();
    }
}
#endif
