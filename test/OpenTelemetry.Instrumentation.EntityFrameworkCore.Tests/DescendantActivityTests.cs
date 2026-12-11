// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Tests;

public class DescendantActivityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void InterceptorCanUnwindItsOwnChildAfterCommandCompletion(bool stoppedCaller, bool nestedChild)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var interceptor = new CommandActivityInterceptor(nestedChild);
        var options = new DbContextOptionsBuilder()
            .UseSqlite(connection)
            .AddInterceptors(interceptor)
            .Options;
        using var db = new DbContext(options);

        var activities = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddEntityFrameworkCoreInstrumentation()
            .AddInMemoryExporter(activities)
            .Build();

        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        caller.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        var callerContext = ExecutionContext.Capture()!;
        if (stoppedCaller)
        {
            caller.Stop();
        }

        ExecutionContext.Run(
            callerContext,
            _ =>
            {
                for (var i = 0; i < 3; i++)
                {
                    db.Database.ExecuteSqlRaw("select 1");
                    Assert.Same(caller, Activity.Current);
                }
            },
            null);

        Assert.Equal(3, activities.Count);
        Assert.All(activities, activity =>
        {
            Assert.True(activity.IsStopped);
            Assert.Same(caller, activity.Parent);
        });
    }

    private sealed class CommandActivityInterceptor(bool nestedChild) : DbCommandInterceptor
    {
        private Activity? child;
        private Activity? grandchild;

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            this.child = new Activity("provider-operation").Start();
            this.grandchild = nestedChild ? new Activity("driver-interceptor").Start() : null;
            return result;
        }

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            Assert.Same(this.grandchild ?? this.child, Activity.Current);
            this.grandchild?.Stop();
            this.child?.Stop();
            return result;
        }
    }
}
