// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.Tracing;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Tests;

namespace OpenTelemetry.Extensions.Tests;

#pragma warning disable CA1873 // Avoid potentially expensive logging

public sealed class ActivityEventAttachingLogProcessorTests : IDisposable
{
    private const int Limit = 128;

    private readonly ActivitySource activitySource = new("Test");
    private readonly ActivityListener activityListener = new()
    {
        ShouldListenTo = source => true,
    };

    private bool sampled;

    public ActivityEventAttachingLogProcessorTests()
    {
        this.activityListener.Sample = (ref options) =>
            this.sampled
                ? ActivitySamplingResult.AllDataAndRecorded
                : ActivitySamplingResult.PropagationData;

        ActivitySource.AddActivityListener(this.activityListener);
    }

    public void Dispose()
    {
        this.activitySource.Dispose();
        this.activityListener.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true, 18, true, true)]
    [InlineData(true, 0, false, true, true)]
    [InlineData(true, 18, true, true, false, true)]
    [InlineData(true, 0, false, true, true, true)]
    public void AttachLogsToActivityEventTest(
        bool sampled,
        int eventId = 0,
        bool includeFormattedMessage = false,
        bool includeScopes = false,
        bool recordException = false,
        bool? filter = null)
    {
        this.sampled = sampled;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options =>
                {
                    options.IncludeScopes = includeScopes;
                    options.IncludeFormattedMessage = includeFormattedMessage;
                    options.AttachLogsToActivityEvent(x =>
                    {
                        x.Filter = filter switch
                        {
                            true => _ => true,
                            false => _ => false,
                            null => null,
                        };
                    });
                });
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();
        var activity = this.activitySource.StartActivity("Test");
        Assert.NotNull(activity);

        using var scope = logger.BeginScope("{NodeId}", 99);

        logger.LogInformation(eventId, "Hello OpenTelemetry {UserId}!", 8);

        Activity? innerActivity = null;
        if (recordException)
        {
            innerActivity = this.activitySource.StartActivity("InnerTest");
            Assert.NotNull(innerActivity);

            using var innerScope = logger.BeginScope("{RequestId}", "1234");

            logger.LogError(new InvalidOperationException("Goodbye OpenTelemetry."), "Exception event.");

            innerActivity.Dispose();
        }

        activity.Dispose();

        if (sampled)
        {
            ActivityEvent? logEvent = activity.Events.FirstOrDefault();

            Assert.NotNull(logEvent);
            Assert.Equal("log", logEvent.Value.Name);

            var tags = logEvent.Value.Tags?.ToDictionary(i => i.Key, i => i.Value);
            Assert.NotNull(tags);

            Assert.Equal("OpenTelemetry.Extensions.Tests.ActivityEventAttachingLogProcessorTests", tags[nameof(LogRecord.CategoryName)]);
#pragma warning disable CS0618 // Type or member is obsolete
            Assert.Equal(LogLevel.Information, tags[nameof(LogRecord.LogLevel)]);
#pragma warning restore CS0618 // Type or member is obsolete

            if (eventId != 0)
            {
                Assert.Equal((EventId)eventId, tags[nameof(LogRecord.EventId)]);
            }
            else
            {
                Assert.DoesNotContain(tags, kvp => kvp.Key == nameof(LogRecord.EventId));
            }

            if (includeFormattedMessage)
            {
                Assert.Equal("Hello OpenTelemetry 8!", tags[nameof(LogRecord.FormattedMessage)]);
            }
            else
            {
                Assert.DoesNotContain(tags, kvp => kvp.Key == nameof(LogRecord.FormattedMessage));
            }

            Assert.Equal(8, tags["state.UserId"]);

            if (includeScopes)
            {
                Assert.Equal(99, tags["scope[0].NodeId"]);
            }
            else
            {
                Assert.DoesNotContain(tags, kvp => kvp.Key == "scope[0].NodeId");
            }

            if (recordException)
            {
                Assert.NotNull(innerActivity);
                ActivityEvent? exLogEvent = innerActivity.Events.FirstOrDefault();

                Assert.NotNull(exLogEvent);
                Assert.Equal("log", exLogEvent.Value.Name);

                var exLogTags = exLogEvent.Value.Tags?.ToDictionary(i => i.Key, i => i.Value);
                Assert.NotNull(exLogTags);

                Assert.Equal(99, exLogTags["scope[0].NodeId"]);
                Assert.Equal("1234", exLogTags["scope[1].RequestId"]);

                ActivityEvent? exEvent = innerActivity.Events.Skip(1).FirstOrDefault();

                Assert.NotNull(exEvent);
                Assert.Equal("exception", exEvent.Value.Name);

                var exTags = exEvent.Value.Tags?.ToDictionary(i => i.Key, i => i.Value);
                Assert.NotNull(exTags);

                Assert.Equal("System.InvalidOperationException", exTags["exception.type"]);
                Assert.Equal("Goodbye OpenTelemetry.", exTags["exception.message"]);
                Assert.Contains(exTags, kvp => kvp.Key == "exception.stacktrace");
            }
        }
        else
        {
            Assert.Empty(activity.Events);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, true, 18, true, true, true)]
    [InlineData(true, true, 0, false, false, true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, false, 18, true, true, true)]
    [InlineData(true, false, 0, false, false, true, true)]
    public void AttachLogsToActivityEventTest_Filter(
        bool sampled,
        bool filterThrows,
        int eventId = 0,
        bool includeFormattedMessage = false,
        bool parseStateValues = false,
        bool includeScopes = false,
        bool recordException = false)
    {
        this.sampled = sampled;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options =>
                {
                    options.IncludeScopes = includeScopes;
                    options.IncludeFormattedMessage = includeFormattedMessage;
                    options.ParseStateValues = parseStateValues;
                    options.AttachLogsToActivityEvent(x => x.Filter = _ => filterThrows
                        ? throw new Exception()
                        : false);
                });
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();
        var activity = this.activitySource.StartActivity("Test");
        Assert.NotNull(activity);

        using var scope = logger.BeginScope("{NodeId}", 99);

        logger.LogInformation(eventId, "Hello OpenTelemetry {UserId}!", 8);

        if (recordException)
        {
            var innerActivity = this.activitySource.StartActivity("InnerTest");
            Assert.NotNull(innerActivity);

            using var innerScope = logger.BeginScope("{RequestId}", "1234");

            logger.LogError(new InvalidOperationException("Goodbye OpenTelemetry."), "Exception event.");

            innerActivity.Dispose();
        }

        activity.Dispose();

        if (sampled)
        {
            Assert.DoesNotContain(activity.Events, x => x.Name == "log");
        }
        else
        {
            Assert.Empty(activity.Events);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttachLogsToActivityEventTest_EventLimit(bool recordException)
    {
        this.sampled = true;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options => options.AttachLogsToActivityEvent());
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();

        // The event source is shared, so use names which identify the activities of this test.
        var activityName = $"EventLimit-{recordException}";
        var nextActivityName = $"EventLimit-{recordException}-Next";

        using var eventListener = new InMemoryEventListener(OpenTelemetryExtensionsEventSource.Log, EventLevel.Warning);

        using (var activity = this.activitySource.StartActivity(activityName))
        {
            Assert.NotNull(activity);

            for (var i = 0; i < Limit * 2; i++)
            {
                if (recordException)
                {
                    logger.LogError(new InvalidOperationException("Goodbye OpenTelemetry."), "Exception event {Index}.", i);
                }
                else
                {
                    logger.LogInformation("Hello OpenTelemetry {Index}!", i);
                }
            }

            Assert.Equal(Limit, activity.Events.Count());

            // The events attached are the first ones, and each exception takes one of them.
            var logEvents = activity.Events.Where(e => e.Name == "log").ToArray();
            Assert.Equal(recordException ? Limit / 2 : Limit, logEvents.Length);
            Assert.Equal(Enumerable.Range(0, logEvents.Length).Cast<object?>(), logEvents.Select(e => e.Tags.Single(t => t.Key == "state.Index").Value));
            Assert.Equal(recordException ? Limit / 2 : 0, activity.Events.Count(e => e.Name == "exception"));
        }

        Assert.Single(eventListener.Events, e => e.EventId == 8 && (string?)e.Payload?[1] == activityName);

        // The limit applies to each activity.
        using (var activity = this.activitySource.StartActivity(nextActivityName))
        {
            Assert.NotNull(activity);

            logger.LogInformation("Hello OpenTelemetry!");

            Assert.Single(activity.Events);
        }

        Assert.DoesNotContain(eventListener.Events, e => e.EventId == 8 && (string?)e.Payload?[1] == nextActivityName);
    }

    [Fact]
    public void AttachLogsToActivityEventTest_EventLimit_LogTakesLastSlotBeforeException()
    {
        const string ActivityName = "EventLimit-FinalSlot";

        this.sampled = true;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options => options.AttachLogsToActivityEvent());
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();
        using var eventListener = new InMemoryEventListener(OpenTelemetryExtensionsEventSource.Log, EventLevel.Warning);
        using var activity = this.activitySource.StartActivity(ActivityName);
        Assert.NotNull(activity);

        for (var i = 0; i < Limit - 1; i++)
        {
            logger.LogInformation("Hello OpenTelemetry {Index}!", i);
        }

        Assert.Equal(Limit - 1, activity.Events.Count());
        Assert.DoesNotContain(eventListener.Events, e => e.EventId == 8 && (string?)e.Payload?[1] == ActivityName);

        logger.LogError(new InvalidOperationException("Goodbye OpenTelemetry."), "Log event {Index}.", Limit - 1);

        Assert.Equal(Limit, activity.Events.Count());
        var lastEvent = activity.Events.Last();
        Assert.Equal("log", lastEvent.Name);
        Assert.Equal(Limit - 1, lastEvent.Tags.Single(t => t.Key == "state.Index").Value);
        Assert.DoesNotContain(activity.Events, e => e.Name == "exception");
        Assert.Single(eventListener.Events, e => e.EventId == 8 && (string?)e.Payload?[1] == ActivityName);
    }

    [Fact]
    public void AttachLogsToActivityEventTest_EventLimit_FilteredLogsAreNotCounted()
    {
        this.sampled = true;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options => options.AttachLogsToActivityEvent(x => x.Filter = record => record.EventId.Id != 0));
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();

        using var activity = this.activitySource.StartActivity("Test");
        Assert.NotNull(activity);

        for (var i = 0; i < Limit * 2; i++)
        {
            logger.LogInformation("Hello OpenTelemetry {Index}!", i);
        }

        Assert.Empty(activity.Events);

        for (var i = 0; i < Limit; i++)
        {
            logger.LogInformation(18, "Hello OpenTelemetry {Index}!", i);
        }

        Assert.Equal(Limit, activity.Events.Count());
    }

    [Fact]
    public void AttachLogsToActivityEventTest_EventLimit_ConcurrentLogs()
    {
        // The event source is shared, so use a name which identifies the activity of this test.
        const string ActivityName = "EventLimit-ConcurrentLogs";

        this.sampled = true;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options => options.AttachLogsToActivityEvent());
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();

        using var eventListener = new InMemoryEventListener(OpenTelemetryExtensionsEventSource.Log, EventLevel.Warning);
        using var activity = this.activitySource.StartActivity(ActivityName);
        Assert.NotNull(activity);

        // Log records can be written concurrently while the same activity is current.
        Parallel.For(
            0,
            Limit * 20,
            i =>
            {
                Assert.Same(activity, Activity.Current);
                logger.LogInformation("Hello OpenTelemetry {Index}!", i);
            });

        Assert.Equal(Limit, activity.Events.Count());
        Assert.Single(eventListener.Events, e => e.EventId == 8 && (string?)e.Payload?[1] == ActivityName);
    }

    [Fact]
    public void AttachLogsToActivityEventTest_PreservesExistingActivityProperty()
    {
        // The original counter property name is shared across loaded copies of the assembly.
        const string PropertyName = "OpenTelemetry.Extensions.ActivityEventAttachingLogProcessor.AttachedEventCounter";

        this.sampled = true;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options => options.AttachLogsToActivityEvent());
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();
        using var activity = this.activitySource.StartActivity("Test");
        Assert.NotNull(activity);

        var existingValue = new object();
        activity.SetCustomProperty(PropertyName, existingValue);

        logger.LogInformation("Hello OpenTelemetry!");

        Assert.Single(activity.Events);
        Assert.Same(existingValue, activity.GetCustomProperty(PropertyName));
    }

    [Fact]
    public void AttachLogsToActivityEventTest_StoppedActivityIsNotAttached()
    {
        this.sampled = true;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options => options.AttachLogsToActivityEvent());
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();

        var activity = this.activitySource.StartActivity("Test");
        Assert.NotNull(activity);

        logger.LogInformation("Hello OpenTelemetry while running!");

        // Capture the context while the activity is current, as a long-lived flow started in a request would.
        var context = ExecutionContext.Capture();
        Assert.NotNull(context);

        activity.Stop();

        Assert.True(activity.IsStopped);

        ExecutionContext.Run(
            context,
            _ =>
            {
                Assert.Same(activity, Activity.Current);
                logger.LogInformation("Hello OpenTelemetry after stopping!");
            },
            null);

        var activityEvent = Assert.Single(activity.Events);
        Assert.Equal("log", activityEvent.Name);
        Assert.Contains(activityEvent.Tags, t => t.Key == "FormattedMessage" || t.Key == "state.{OriginalFormat}");
    }

    [Fact]
    public void AttachLogsToActivityEventTest_ActivityStopsDuringConversion()
    {
        this.sampled = true;

        using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddOpenTelemetry(options => options.AttachLogsToActivityEvent(x =>
                    x.StateConverter = (_, _) => Activity.Current?.Stop()));
                builder.AddFilter(typeof(ActivityEventAttachingLogProcessorTests).FullName, LogLevel.Trace);
            });

        ILogger logger = loggerFactory.CreateLogger<ActivityEventAttachingLogProcessorTests>();
        using var activity = this.activitySource.StartActivity("Test");
        Assert.NotNull(activity);

        logger.LogError(new InvalidOperationException("Goodbye OpenTelemetry."), "Log event {Index}.", 0);

        Assert.True(activity.IsStopped);
        Assert.Empty(activity.Events);
    }
}
