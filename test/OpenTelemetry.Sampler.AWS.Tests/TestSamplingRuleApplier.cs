// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Trace;

namespace OpenTelemetry.Sampler.AWS.Tests;

public class TestSamplingRuleApplier
{
    [Fact]
    public void TestRuleMatchesWithAllAttributes()
    {
        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "localhost",
            httpMethod: "GET",
            resourceArn: "arn:aws:lambda:us-west-2:123456789012:function:my-function",
            serviceName: "myServiceName",
            serviceType: "AWS::Lambda::Function",
            urlPath: "/helloworld",
            version: 1,
            attributes: []);

        var activityTags = new Dictionary<string, string>
        {
            { "http.host", "localhost" },
            { "http.request.method", "GET" },
            { "url.full", @"http://127.0.0.1:5000/helloworld" },
            { "faas.id", "arn:aws:lambda:us-west-2:123456789012:function:my-function" },
        };

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.True(applier.Matches(Utils.CreateSamplingParametersWithTags(activityTags), Utils.CreateResource("myServiceName", "aws_lambda")));
    }

    [Fact]
    public void TestRuleMatchesWithWildcardAttributes()
    {
        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "*",
            httpMethod: "*",
            resourceArn: "*",
            serviceName: "myServiceName",
            serviceType: "*",
            urlPath: "/helloworld",
            version: 1,
            attributes: []);

        var activityTags = new Dictionary<string, string>
        {
            { "http.host", "localhost" },
            { "http.request.method", "GET" },
            { "url.full", @"http://127.0.0.1:5000/helloworld" },
        };

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.True(applier.Matches(Utils.CreateSamplingParametersWithTags(activityTags), Utils.CreateResource("myServiceName", "aws_ec2")));
    }

    [Fact]
    public void TestRuleMatchesWithNullRuleAttributes()
    {
        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "*",
            httpMethod: "*",
            resourceArn: "*",
            serviceName: "myServiceName",
            serviceType: "*",
            urlPath: "*",
            version: 1,
            attributes: null);

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.True(applier.Matches(Utils.CreateSamplingParametersWithTags([]), Utils.CreateResource("myServiceName", "aws_ec2")));
    }

    [Fact]
    public void TestRuleMatchesWithNoActivityAttributes()
    {
        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "*",
            httpMethod: "*",
            resourceArn: "*",
            serviceName: "myServiceName",
            serviceType: "*",
            urlPath: "/helloworld",
            version: 1,
            attributes: []);

        var activityTags = new Dictionary<string, string>();

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.False(applier.Matches(Utils.CreateSamplingParametersWithTags(activityTags), Utils.CreateResource("myServiceName", "aws_ec2")));
    }

    [Fact]
    public void TestRuleMatchesWithNoActivityAttributesAndWildcardRules()
    {
        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "*",
            httpMethod: "*",
            resourceArn: "*",
            serviceName: "myServiceName",
            serviceType: "*",
            urlPath: "*",
            version: 1,
            attributes: []);

        var activityTags = new Dictionary<string, string>();

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.True(applier.Matches(Utils.CreateSamplingParametersWithTags(activityTags), Utils.CreateResource("myServiceName", "aws_ec2")));
    }

    [Fact]
    public void TestRuleMatchesWithHttpTarget()
    {
        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "*",
            httpMethod: "*",
            resourceArn: "*",
            serviceName: "*",
            serviceType: "*",
            urlPath: "/hello*",
            version: 1,
            attributes: []);

        var activityTags = new Dictionary<string, string>
        {
            { "url.path", "/helloworld" },
        };

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.True(applier.Matches(Utils.CreateSamplingParametersWithTags(activityTags), Utils.CreateResource("myServiceName", string.Empty)));
    }

    [Fact]
    public void TestAttributeMatching()
    {
        var ruleAttributes = new Dictionary<string, string>
        {
            { "dog", "bark" },
            { "cat", "meow" },
        };

        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "*",
            httpMethod: "*",
            resourceArn: "*",
            serviceName: "*",
            serviceType: "*",
            urlPath: "*",
            version: 1,
            attributes: ruleAttributes);

        var activityTags = new Dictionary<string, string>
        {
            { "url.path", "/helloworld" },
            { "dog", "bark" },
            { "cat", "meow" },
        };

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.True(applier.Matches(Utils.CreateSamplingParametersWithTags(activityTags), Utils.CreateResource("myServiceName", "aws_ecs")));
    }

    [Fact]
    public void TestAttributeMatchingWithLessActivityTags()
    {
        var ruleAttributes = new Dictionary<string, string>
        {
            { "dog", "bark" },
            { "cat", "meow" },
        };

        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: "*",
            httpMethod: "*",
            resourceArn: "*",
            serviceName: "*",
            serviceType: "*",
            urlPath: "*",
            version: 1,
            attributes: ruleAttributes);

        var activityTags = new Dictionary<string, string>
        {
            { "url.path", "/helloworld" },
            { "dog", "bark" },
        };

        var applier = new SamplingRuleApplier("clientId", new TestClock(), rule, new Statistics());
        Assert.False(applier.Matches(Utils.CreateSamplingParametersWithTags(activityTags), Utils.CreateResource("myServiceName", "aws_ecs")));
    }

    [Theory]
    [InlineData(64, 10, 500, 64, 64, 128, 32, 32, true)]
    [InlineData(65, 10, 500, 64, 64, 128, 32, 32, false)]
    [InlineData(64, 11, 500, 64, 64, 128, 32, 32, false)]
    [InlineData(64, 10, 501, 64, 64, 128, 32, 32, false)]
    [InlineData(64, 10, 500, 65, 64, 128, 32, 32, false)]
    [InlineData(64, 10, 500, 64, 65, 128, 32, 32, false)]
    [InlineData(64, 10, 500, 64, 64, 129, 32, 32, false)]
    [InlineData(64, 10, 500, 64, 64, 128, 33, 32, false)]
    [InlineData(64, 10, 500, 64, 64, 128, 32, 33, false)]
    public void TestValidateRuleWithPatternLengths(
        int hostLength,
        int httpMethodLength,
        int resourceArnLength,
        int serviceNameLength,
        int serviceTypeLength,
        int urlPathLength,
        int attributeKeyLength,
        int attributeValueLength,
        bool valid)
    {
        var rule = new SamplingRule(
            ruleName: "testRule",
            priority: 1,
            fixedRate: 0.05,
            reservoirSize: 1,
            host: new string('*', hostLength),
            httpMethod: new string('*', httpMethodLength),
            resourceArn: new string('*', resourceArnLength),
            serviceName: new string('*', serviceNameLength),
            serviceType: new string('*', serviceTypeLength),
            urlPath: new string('*', urlPathLength),
            version: 1,
            attributes: new Dictionary<string, string>
            {
                { new string('k', attributeKeyLength), new string('*', attributeValueLength) },
                { "b", "*" },
                { "c", "*" },
                { "d", "*" },
                { "e", "*" },
            });

        Assert.Equal(valid, SamplingRuleApplier.ValidateRule(rule) == null);

        // One attribute more than the X-Ray API allows.
        rule.Attributes.Add("f", "*");
        Assert.NotNull(SamplingRuleApplier.ValidateRule(rule));
    }

    // fixed rate is 1.0 and reservoir is 0
    [Fact]
    public void TestFixedRateAlwaysSample()
    {
        var clock = new TestClock();
        var rule = new SamplingRule(
            "rule1",
            1,
            1.0, // fixed rate
            0, // reservoir
            "*",
            "*",
            "*",
            "*",
            "*",
            "*",
            1,
            []);

        var applier = new SamplingRuleApplier("clientId", clock, rule, new Statistics());

        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);

        // test if the snapshot was correctly captured
        var statistics = applier.Snapshot(clock.Now());
        Assert.Equal("clientId", statistics.ClientID);
        Assert.Equal("rule1", statistics.RuleName);
        Assert.Equal(clock.ToDouble(clock.Now()), statistics.Timestamp);
        Assert.Equal(1, statistics.RequestCount);
        Assert.Equal(1, statistics.SampledCount);
        Assert.Equal(0, statistics.BorrowCount);

        // reset statistics
        statistics = applier.Snapshot(clock.Now());
        Assert.Equal(0, statistics.RequestCount);
        Assert.Equal(0, statistics.SampledCount);
        Assert.Equal(0, statistics.BorrowCount);
    }

    // fixed rate is 0.0 and reservoir is 0
    [Fact]
    public void TestFixedRateNeverSample()
    {
        var clock = new TestClock();
        var rule = new SamplingRule(
            "rule1",
            1,
            0.0, // fixed rate
            0, // reservoir
            "*",
            "*",
            "*",
            "*",
            "*",
            "*",
            1,
            []);

        var applier = new SamplingRuleApplier("clientId", clock, rule, new Statistics());

        Assert.Equal(SamplingDecision.Drop, applier.ShouldSample(default).Decision);

        // test if the snapshot was correctly captured
        var statistics = applier.Snapshot(clock.Now());
        Assert.Equal("clientId", statistics.ClientID);
        Assert.Equal("rule1", statistics.RuleName);
        Assert.Equal(clock.ToDouble(clock.Now()), statistics.Timestamp);
        Assert.Equal(1, statistics.RequestCount);
        Assert.Equal(0, statistics.SampledCount);
        Assert.Equal(0, statistics.BorrowCount);
    }

    [Fact]
    public void TestBorrowFromReservoir()
    {
        var clock = new TestClock();
        var rule = new SamplingRule(
           "rule1",
           1,
           0.0, // fixed rate
           100, // reservoir
           "*",
           "*",
           "*",
           "*",
           "*",
           "*",
           1,
           []);

        var applier = new SamplingRuleApplier("clientId", clock, rule, new Statistics());

        // sampled by borrowing
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);

        // can only borrow 1 req/sec
        Assert.Equal(SamplingDecision.Drop, applier.ShouldSample(default).Decision);

        // test if the snapshot was correctly captured
        var statistics = applier.Snapshot(clock.Now());
        Assert.Equal("clientId", statistics.ClientID);
        Assert.Equal("rule1", statistics.RuleName);
        Assert.Equal(clock.ToDouble(clock.Now()), statistics.Timestamp);
        Assert.Equal(2, statistics.RequestCount);
        Assert.Equal(1, statistics.SampledCount);
        Assert.Equal(1, statistics.BorrowCount);
    }

    [Fact]
    public void TestWithTarget()
    {
        var clock = new TestClock();
        var rule = new SamplingRule(
           "rule1",
           1,
           0.0, // fixed rate
           100, // reservoir
           "*",
           "*",
           "*",
           "*",
           "*",
           "*",
           1,
           []);

        var applier = new SamplingRuleApplier("clientId", clock, rule, new Statistics());

        // no target assigned yet. so borrow 1 from reservoir every second
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);
        Assert.Equal(SamplingDecision.Drop, applier.ShouldSample(default).Decision);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);
        Assert.Equal(SamplingDecision.Drop, applier.ShouldSample(default).Decision);

        // get the target
        var target = new SamplingTargetDocument
        {
            FixedRate = 0.0,
            Interval = 10,
            ReservoirQuota = 2,
            ReservoirQuotaTTL = clock.ToDouble(clock.Now().Add(TimeSpan.FromSeconds(10))),
            RuleName = "rule1",
        };

        applier = applier.WithTarget(target, clock.Now());

        // 2 req/sec quota
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);
        Assert.Equal(SamplingDecision.Drop, applier.ShouldSample(default).Decision);
    }

    [Fact]
    public void TestWithTargetWithoutQuota()
    {
        var clock = new TestClock();
        var rule = new SamplingRule(
           "rule1",
           1,
           0.0, // fixed rate
           100, // reservoir
           "*",
           "*",
           "*",
           "*",
           "*",
           "*",
           1,
           []);

        var applier = new SamplingRuleApplier("clientId", clock, rule, new Statistics());

        // no target assigned yet. so borrow 1 from reservoir every second
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);
        Assert.Equal(SamplingDecision.Drop, applier.ShouldSample(default).Decision);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);
        Assert.Equal(SamplingDecision.Drop, applier.ShouldSample(default).Decision);

        var statistics = applier.Snapshot(clock.Now());
        Assert.Equal(4, statistics.RequestCount);
        Assert.Equal(2, statistics.SampledCount);
        Assert.Equal(2, statistics.BorrowCount);

        // get the target
        var target = new SamplingTargetDocument
        {
            FixedRate = 1.0,
            Interval = 10,
            ReservoirQuota = null,
            ReservoirQuotaTTL = null,
            RuleName = "rule1",
        };
        applier = applier.WithTarget(target, clock.Now());

        // no reservoir, sample using fixed rate (100% sample)
        Assert.Equal(SamplingDecision.RecordAndSample, applier.ShouldSample(default).Decision);
        statistics = applier.Snapshot(clock.Now());
        Assert.Equal(1, statistics.RequestCount);
        Assert.Equal(1, statistics.SampledCount);
        Assert.Equal(0, statistics.BorrowCount);
    }
}
