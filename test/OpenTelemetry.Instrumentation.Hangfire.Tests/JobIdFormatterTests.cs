// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Hangfire;
using Hangfire.Common;
using OpenTelemetry.Instrumentation.Hangfire.Implementation;

namespace OpenTelemetry.Instrumentation.Hangfire.Tests;

public class JobIdFormatterTests
{
    [Fact]
    public void FormatJobId_Returns_FullTypeAndMethod_When_Job_Is_Resolved()
    {
        var job = Job.FromExpression<TestJob>(x => x.Execute());
        var backgroundJob = new BackgroundJob("job-id", job, DateTime.UtcNow);

        var name = backgroundJob.FormatJobId();

        Assert.Equal($"{typeof(TestJob).FullName}.Execute", name);
    }

    [Fact]
    public void FormatJobId_Returns_Unknown_When_Job_Is_Unresolvable()
    {
        // null! mimics Hangfire's runtime state for a job whose definition failed to deserialize.
        var backgroundJob = new BackgroundJob("job-id", job: null!, DateTime.UtcNow);

        var name = backgroundJob.FormatJobId();

        Assert.Equal("UNKNOWN", name);
    }
}
