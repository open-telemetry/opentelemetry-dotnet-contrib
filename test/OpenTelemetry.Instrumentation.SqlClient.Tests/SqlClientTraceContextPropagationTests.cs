// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Data;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.Data.SqlClient;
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

    private sealed class PropagationConnection(bool changeOptionsDuringInjection) : FakeDbConnection
    {
        public string? TraceParent { get; private set; }

        public override ConnectionState State => ConnectionState.Open;

        public override IDbCommand CreateCommand() => new PropagationCommand(this);

        public void ExecutePropagationCommand(PropagationCommand command, byte[] payload)
        {
            using var provider = changeOptionsDuringInjection
                ? Sdk.CreateTracerProviderBuilder()
                    .AddSqlClientInstrumentation(options => options.EnableTraceContextPropagation = false)
                    .Build()
                : null;

            this.TraceParent = Encoding.UTF8.GetString(payload);

            // The underlying provider reports telemetry callbacks for the injected command too.
            MockCommandExecutor.ExecuteCommand(command, SqlClientLibrary.MicrosoftDataSqlClient, statistics: null);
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
