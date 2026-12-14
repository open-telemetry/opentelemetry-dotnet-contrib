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
    [InlineData(false, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(true, true, true, true, false)]
    [InlineData(false, false, false, false, true)]
    [InlineData(false, true, true, true, true)]
    public void InterceptorCanUnwindItsOwnChildAfterCommandCompletion(
        bool stoppedCaller,
        bool nestedChild,
        bool twoProviders,
        bool detachChild,
        bool explicitParent)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        using var interceptorSource = new ActivitySource(new ActivitySourceOptions("EntityFrameworkCore.Tests.Interceptor"));
        using var interceptorListener = new ActivityListener
        {
            ShouldListenTo = source => ReferenceEquals(source, interceptorSource),
            Sample = (ref _) => ActivitySamplingResult.PropagationData,
        };
        ActivitySource.AddActivityListener(interceptorListener);

        var interceptor = new CommandActivityInterceptor(nestedChild, detachChild, explicitParent ? interceptorSource : null);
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

    private sealed class CommandActivityInterceptor(
        bool nestedChild,
        bool detachChild,
        ActivitySource? explicitParentSource) : DbCommandInterceptor
    {
        private Activity? child;
        private Activity? grandchild;

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            if (explicitParentSource != null)
            {
                var parent = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None);
                this.child = explicitParentSource.StartActivity("provider-operation", ActivityKind.Internal, parent);
                Assert.NotNull(this.child);
                Assert.Null(this.child.Parent);
                Assert.Equal(parent.SpanId, this.child.ParentSpanId);
            }
            else
            {
                this.child = new Activity("provider-operation").Start();
            }

            this.grandchild = nestedChild ? new Activity("driver-interceptor").Start() : null;
            return result;
        }

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            Assert.Same(this.grandchild ?? this.child, Activity.Current);
            this.grandchild?.Stop();
            if (detachChild)
            {
                if (this.child?.Parent is { } commandActivity)
                {
                    Activity.Current = commandActivity;
                    Assert.False(commandActivity.IsStopped);
                }

                Activity.Current = null;
            }

            this.child?.Stop();
            return result;
        }
    }
}
