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
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, true)]
    [InlineData(true, true, true, true)]
    public void InterceptorCanUnwindItsOwnChildAfterCommandCompletion(
        bool stoppedCaller,
        bool nestedChild,
        bool twoProviders,
        bool detachChild)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var interceptor = new CommandActivityInterceptor(nestedChild, detachChild);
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
        using var secondProvider = twoProviders
            ? Sdk.CreateTracerProviderBuilder().AddEntityFrameworkCoreInstrumentation().Build()
            : null;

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

        Assert.Equal(twoProviders ? 6 : 3, activities.Count);
        Assert.All(activities, activity => Assert.True(activity.IsStopped));

        var outerActivities = activities.Where(activity => ReferenceEquals(activity.Parent, caller)).ToArray();
        Assert.Equal(3, outerActivities.Length);

        if (twoProviders)
        {
            foreach (var outer in outerActivities)
            {
                Assert.Single(activities, activity => ReferenceEquals(activity.Parent, outer));
            }
        }
    }

    private sealed class CommandActivityInterceptor(bool nestedChild, bool detachChild) : DbCommandInterceptor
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
            if (detachChild)
            {
                Activity.Current = null;
            }

            this.child?.Stop();
            return result;
        }
    }
}
