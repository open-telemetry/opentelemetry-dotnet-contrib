// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.Tracing;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

public class RpcScopeTests
{
    [Fact]
    public void ConcurrentRequestsAndResponsesDoNotExceedMessageEventLimit()
    {
        const int Limit = RpcScope<FoobarRequest, FoobarResponse>.MaxMessageEvents;

        using var source = new ActivitySource("OpenTelemetry.Instrumentation.GrpcCore.Tests.RpcScope");
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => ReferenceEquals(s, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded,
        };

        ActivitySource.AddActivityListener(activityListener);

        using var eventListener = new InMemoryEventListener(GrpcCoreInstrumentationEventSource.Log, EventLevel.Warning);
        using var activity = source.StartActivity("test");
        Assert.NotNull(activity);

        using var scope = new TestRpcScope(activity);

        // Request and response messages are recorded concurrently on duplex calls.
        Parallel.For(
            0,
            Limit * 20,
            i =>
            {
                if (i % 2 == 0)
                {
                    scope.RecordRequest(FoobarService.DefaultRequestMessage);
                }
                else
                {
                    scope.RecordResponse(FoobarService.DefaultResponseMessage);
                }
            });

        Assert.Equal(Limit, activity.Events.Count());

        // The event source is shared, so ignore warnings logged by calls in other tests.
        Assert.Single(eventListener.Events, e => e.EventId == 1 && (string?)e.Payload?[0] == "foobar/method");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("//Service/other", "/Service/other")]
    [InlineData("/Service/other/", "Service/other/")]
    [InlineData("//", "/")]
    public void UnrecognizedMethodSetsOtherRpcMethod(string? fullServiceName, string? expectedRpcMethodOriginal)
    {
        using var source = new ActivitySource("OpenTelemetry.Instrumentation.GrpcCore.Tests.RpcScope");
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => ReferenceEquals(s, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded,
        };

        ActivitySource.AddActivityListener(activityListener);

        using var activity = source.StartActivity("test");
        Assert.NotNull(activity);

        using var scope = new TestRpcScope(activity, fullServiceName);
        var tags = scope.CreateActivityTags();

        Assert.Equal(GrpcTagHelper.RpcSystemGrpc, activity.DisplayName);
        Assert.Equal(GrpcTagHelper.RpcMethodOther, Assert.Single(tags, t => t.Key == SemanticConventions.AttributeRpcMethod).Value);
        Assert.Equal(expectedRpcMethodOriginal, tags.SingleOrDefault(t => t.Key == SemanticConventions.AttributeRpcMethodOriginal).Value);
    }

    [Theory]
    [InlineData(null, GrpcTagHelper.RpcMethodOther)]
    [InlineData("//Service/other", GrpcTagHelper.RpcMethodOther)]
    [InlineData("/Service/other", "Service/other")]
    public void MessageEventLimitExceededLogsRpcMethod(string? fullServiceName, string expectedMethod)
    {
        using var source = new ActivitySource("OpenTelemetry.Instrumentation.GrpcCore.Tests.RpcScope");
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => ReferenceEquals(s, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded,
        };

        ActivitySource.AddActivityListener(activityListener);

        using var eventListener = new InMemoryEventListener(GrpcCoreInstrumentationEventSource.Log, EventLevel.Warning);
        using var activity = source.StartActivity("test");
        Assert.NotNull(activity);

        using var scope = new TestRpcScope(activity, fullServiceName);

        for (var i = 0; i <= RpcScope<FoobarRequest, FoobarResponse>.MaxMessageEvents; i++)
        {
            scope.RecordRequest(FoobarService.DefaultRequestMessage);
        }

        // The event source is shared, so ignore warnings logged by calls in other tests.
        Assert.Single(eventListener.Events, e => e.EventId == 1 && (string?)e.Payload?[0] == expectedMethod);
    }

    [Fact]
    public void DisposeKeepsTheActivitySelectedByACurrentChangedObserver()
    {
        using var start = new Activity("start").Start();
        using var activity = new Activity("rpc").Start();
        using var scope = new TestRpcScope(activity);

        Activity.Current = start;
        using var disposer = new Activity("disposer").Start();

        void OnCurrentChanged(object? sender, ActivityChangedEventArgs args)
        {
            if (args.Previous == start && args.Current == disposer)
            {
                Activity.Current = start;
            }
        }

        Activity.CurrentChanged += OnCurrentChanged;
        try
        {
            scope.Dispose();

            Assert.True(activity.IsStopped);
            Assert.Same(start, Activity.Current);
        }
        finally
        {
            Activity.CurrentChanged -= OnCurrentChanged;
        }
    }

    [Fact]
    public void CompleteClearsCurrentRpcActivityWhenStopObserverThrows()
    {
        var failure = new InvalidOperationException("The stop observer failed.");
        using var source = new ActivitySource("OpenTelemetry.Instrumentation.GrpcCore.Tests.RpcScope");
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => ReferenceEquals(s, source),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _ => throw failure,
        };

        ActivitySource.AddActivityListener(activityListener);

        var previous = Activity.Current;
        using var activity = source.StartActivity("test");
        Assert.NotNull(activity);
        using var scope = new TestRpcScope(activity);

        try
        {
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(scope.Complete));
            Assert.True(activity.IsStopped);
            Assert.Null(Activity.Current);
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    [Fact]
    public void CompleteWithExceptionStopsActivityWhenExceptionRecorderThrows()
    {
        var failure = new InvalidOperationException("The exception recorder failed.");
        using var source = new ActivitySource("OpenTelemetry.Instrumentation.GrpcCore.Tests.RpcScope");
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => ReferenceEquals(s, source),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ExceptionRecorder = (Activity _, Exception _, ref TagList _) => throw failure,
        };

        ActivitySource.AddActivityListener(activityListener);

        using var activity = source.StartActivity("test");
        Assert.NotNull(activity);
        using var scope = new TestRpcScope(activity, recordException: true);

        var exception = Assert.Throws<InvalidOperationException>(
            () => scope.CompleteWithException(new InvalidOperationException("The RPC failed.")));

        Assert.Same(failure, exception);
        Assert.True(activity.IsStopped);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
    }

    private sealed class TestRpcScope : RpcScope<FoobarRequest, FoobarResponse>
    {
        public TestRpcScope(Activity activity, string? fullServiceName = "foobar/method", bool recordException = false)
            : base("localhost", fullServiceName, recordMessageEvents: true, recordException)
        {
            this.SetActivity(activity);
        }

        public List<KeyValuePair<string, object?>> CreateActivityTags() => this.CreateActivityTags(null);
    }
}
