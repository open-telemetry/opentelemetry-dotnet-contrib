// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Sampler.AWS;

internal class SamplingRuleApplier
{
    // The limits of the X-Ray API on the patterns of a sampling rule. The time taken to match a pattern grows with
    // its length and the length of the value it is matched against, and this is done for every root span.
    private const int MaxHostLength = 64;
    private const int MaxHttpMethodLength = 10;
    private const int MaxResourceArnLength = 500;
    private const int MaxServiceNameLength = 64;
    private const int MaxServiceTypeLength = 64;
    private const int MaxUrlPathLength = 128;
    private const int MaxAttributeCount = 5;
    private const int MaxAttributeLength = 32;

    public SamplingRuleApplier(string clientId, Clock clock, SamplingRule rule, Statistics? statistics)
    {
        this.ClientId = clientId;
        this.Clock = clock;
        this.Rule = rule;
        this.RuleName = this.Rule.RuleName;
        this.Statistics = statistics ?? new Statistics();

        if (rule.ReservoirSize > 0)
        {
            // Until calling GetSamplingTargets, the default is to borrow 1/s if reservoir size is
            // positive.
            this.ReservoirSampler = new RateLimitingSampler(1, this.Clock);
            this.Borrowing = true;
        }
        else
        {
            // No reservoir sampling, we will always use the fixed rate.
            this.ReservoirSampler = new AlwaysOffSampler();
            this.Borrowing = false;
        }

        this.FixedRateSampler = new TraceIdRatioBasedSampler(rule.FixedRate);

        // We either have no reservoir sampling or borrow until we get a quota so have no end time.
        this.ReservoirEndTime = DateTimeOffset.MaxValue;

        // We don't have a SamplingTarget so are ready to report a snapshot right away.
        this.NextSnapshotTime = this.Clock.Now();
    }

    private SamplingRuleApplier(
        string clientId,
        SamplingRule rule,
        Clock clock,
        Trace.Sampler reservoirSampler,
        Trace.Sampler fixedRateSampler,
        bool borrowing,
        Statistics statistics,
        DateTimeOffset reservoirEndTime,
        DateTimeOffset nextSnapshotTime)
    {
        this.ClientId = clientId;
        this.Rule = rule;
        this.RuleName = rule.RuleName;
        this.Clock = clock;
        this.ReservoirSampler = reservoirSampler;
        this.FixedRateSampler = fixedRateSampler;
        this.Borrowing = borrowing;
        this.Statistics = statistics;
        this.ReservoirEndTime = reservoirEndTime;
        this.NextSnapshotTime = nextSnapshotTime;
    }

    internal string ClientId { get; set; }

    internal SamplingRule Rule { get; set; }

    internal string RuleName { get; set; }

    internal Clock Clock { get; set; }

    internal Statistics Statistics { get; set; }

    internal Trace.Sampler ReservoirSampler { get; set; }

    internal Trace.Sampler FixedRateSampler { get; set; }

    internal bool Borrowing { get; set; }

    internal DateTimeOffset ReservoirEndTime { get; set; }

    internal DateTimeOffset NextSnapshotTime { get; set; }

    public static string? ValidateRule(SamplingRule rule)
    {
        // Returns why a rule from the sampling endpoint cannot be applied, or null if it can.
        if (string.IsNullOrEmpty(rule.RuleName))
        {
            return "It has no RuleName.";
        }

        if (!IsValidRate(rule.FixedRate))
        {
            return "Its FixedRate is not between 0 and 1.";
        }

        if (rule.Host?.Length > MaxHostLength ||
            rule.HttpMethod?.Length > MaxHttpMethodLength ||
            rule.ResourceArn?.Length > MaxResourceArnLength ||
            rule.ServiceName?.Length > MaxServiceNameLength ||
            rule.ServiceType?.Length > MaxServiceTypeLength ||
            rule.UrlPath?.Length > MaxUrlPathLength)
        {
            return "Its Host, HTTPMethod, ResourceARN, ServiceName, ServiceType or URLPath is longer than the X-Ray API allows.";
        }

        if (rule.Attributes is { } attributes)
        {
            if (attributes.Count > MaxAttributeCount)
            {
                return "It has more Attributes than the X-Ray API allows.";
            }

            foreach (var attribute in attributes)
            {
                if (attribute.Key.Length > MaxAttributeLength || attribute.Value?.Length > MaxAttributeLength)
                {
                    return "One of its Attributes is longer than the X-Ray API allows.";
                }
            }
        }

        return null;
    }

    public static string? ValidateTarget(SamplingTargetDocument target)
    {
        // Returns why a sampling target from the sampling endpoint cannot be applied, or null if it can.
        if (target.FixedRate is { } fixedRate && !IsValidRate(fixedRate))
        {
            return "Its FixedRate is not between 0 and 1.";
        }

        return target.ReservoirQuotaTTL is { } reservoirQuotaTTL && !Clock.IsValidUnixTime(reservoirQuotaTTL)
            ? "Its ReservoirQuotaTTL is not a valid time."
            : null;
    }

    // check if this rule applier matches the request
    public bool Matches(SamplingParameters samplingParameters, Resource resource)
    {
        string? httpTarget = null;
        string? httpUrl = null;
        string? httpMethod = null;
        string? httpHost = null;

        if (samplingParameters.Tags is not null)
        {
            foreach (var tag in samplingParameters.Tags)
            {
                if (string.Equals(tag.Key, SemanticConventions.AttributeUrlPath, StringComparison.Ordinal))
                {
                    httpTarget = (string?)tag.Value;
                }
                else if (string.Equals(tag.Key, SemanticConventions.AttributeUrlFull, StringComparison.Ordinal))
                {
                    httpUrl = (string?)tag.Value;
                }
                else if (string.Equals(tag.Key, SemanticConventions.AttributeHttpRequestMethod, StringComparison.Ordinal))
                {
                    httpMethod = (string?)tag.Value;
                }
                else if (string.Equals(tag.Key, SemanticConventions.AttributeHttpHost, StringComparison.Ordinal))
                {
                    httpHost = (string?)tag.Value;
                }
            }
        }

        // URL path may be in either http.target or http.url
        if (httpTarget == null && httpUrl != null)
        {
            var schemeEndIndex = httpUrl.IndexOf("://", StringComparison.Ordinal);

            // Per spec, http.url is always populated with scheme://host/target. If scheme doesn't
            // match, assume it's bad instrumentation and ignore.
            if (schemeEndIndex > 0)
            {
#if NET11_0_OR_GREATER
                var pathIndex = httpUrl.IndexOf('/', schemeEndIndex + "://".Length, StringComparison.Ordinal);
#else
                var pathIndex = httpUrl.IndexOf('/', schemeEndIndex + "://".Length);
#endif
                httpTarget = pathIndex < 0 ? "/" : httpUrl.Substring(pathIndex);
            }
        }

        var serviceName = (string)resource.Attributes.FirstOrDefault(kvp =>
                string.Equals(kvp.Key, "service.name", StringComparison.Ordinal)).Value;

        return Matcher.AttributeMatch(samplingParameters.Tags, this.Rule.Attributes) &&
               Matcher.WildcardMatch(httpTarget, this.Rule.UrlPath) &&
               Matcher.WildcardMatch(httpMethod, this.Rule.HttpMethod) &&
               Matcher.WildcardMatch(httpHost, this.Rule.Host) &&
               Matcher.WildcardMatch(serviceName, this.Rule.ServiceName) &&
               Matcher.WildcardMatch(GetServiceType(resource), this.Rule.ServiceType) &&
               Matcher.WildcardMatch(GetArn(in samplingParameters, resource), this.Rule.ResourceArn);
    }

    public SamplingResult ShouldSample(in SamplingParameters samplingParameters)
    {
        Interlocked.Increment(ref this.Statistics.RequestCount);
        var reservoirExpired = this.Clock.Now() >= this.ReservoirEndTime;
        var result = !reservoirExpired
            ? this.ReservoirSampler.ShouldSample(in samplingParameters)
            : new SamplingResult(SamplingDecision.Drop);

        if (result.Decision != SamplingDecision.Drop)
        {
            if (this.Borrowing)
            {
                Interlocked.Increment(ref this.Statistics.BorrowCount);
            }

            Interlocked.Increment(ref this.Statistics.SampleCount);

            return result;
        }

        result = this.FixedRateSampler.ShouldSample(samplingParameters);
        if (result.Decision != SamplingDecision.Drop)
        {
            Interlocked.Increment(ref this.Statistics.SampleCount);
        }

        return result;
    }

    // take the snapshot and reset the statistics.
    public SamplingStatisticsDocument Snapshot(DateTimeOffset now)
    {
        var timestamp = this.Clock.ToDouble(now);

        var matchedRequests = Interlocked.Exchange(ref this.Statistics.RequestCount, 0L);
        var sampledRequests = Interlocked.Exchange(ref this.Statistics.SampleCount, 0L);
        var borrowedRequests = Interlocked.Exchange(ref this.Statistics.BorrowCount, 0L);

        var statiscticsDocument = new SamplingStatisticsDocument(
            this.ClientId,
            this.RuleName,
            matchedRequests,
            sampledRequests,
            borrowedRequests,
            timestamp);

        return statiscticsDocument;
    }

    public SamplingRuleApplier WithTarget(SamplingTargetDocument target, DateTimeOffset now)
    {
        var newFixedRateSampler = target.FixedRate != null
            ? new TraceIdRatioBasedSampler(target.FixedRate.Value)
            : this.FixedRateSampler;

        Trace.Sampler newReservoirSampler = new AlwaysOffSampler();
        var newReservoirEndTime = DateTimeOffset.MaxValue;
        if (target.ReservoirQuota != null && target.ReservoirQuotaTTL != null)
        {
            newReservoirSampler = target.ReservoirQuota > 0
                ? new RateLimitingSampler(target.ReservoirQuota.Value, this.Clock)
                : new AlwaysOffSampler();

            newReservoirEndTime = this.Clock.ToDateTime(target.ReservoirQuotaTTL.Value);
        }

        // Limit the interval, so that a malformed target cannot postpone the next target poll indefinitely.
        var newNextSnapshotTime = target.Interval is { } interval
            ? now.AddSeconds(Math.Min(Math.Max(interval, 0), AWSXRayRemoteSampler.MaxTargetInterval.TotalSeconds))
            : now.Add(AWSXRayRemoteSampler.DefaultTargetInterval);

        return new SamplingRuleApplier(
            this.ClientId,
            this.Rule,
            this.Clock,
            newReservoirSampler,
            newFixedRateSampler,
            false, // no need for borrow
            this.Statistics,
            newReservoirEndTime,
            newNextSnapshotTime);
    }

    private static bool IsValidRate(double rate) => rate is >= 0 and <= 1;

    private static string GetServiceType(Resource resource)
    {
        var cloudPlatform = (string)resource.Attributes.FirstOrDefault(kvp =>
            string.Equals(kvp.Key, "cloud.platform", StringComparison.Ordinal)).Value;

        return cloudPlatform == null
            ? string.Empty
            : Matcher.XRayCloudPlatform.TryGetValue(cloudPlatform, out var value) ? value : string.Empty;
    }

    private static string GetArn(in SamplingParameters samplingParameters, Resource resource)
    {
        // currently the aws resource detectors only capture ARNs for ECS and Lambda environments.
        var arn = (string?)resource.Attributes.FirstOrDefault(kvp =>
            string.Equals(kvp.Key, "aws.ecs.container.arn", StringComparison.Ordinal)).Value;

        if (arn != null)
        {
            return arn;
        }

        if (string.Equals(GetServiceType(resource), "AWS::Lambda::Function", StringComparison.Ordinal))
        {
            arn = (string?)samplingParameters.Tags?.FirstOrDefault(kvp => string.Equals(kvp.Key, "faas.id", StringComparison.Ordinal)).Value;

            if (arn != null)
            {
                return arn;
            }
        }

        return string.Empty;
    }
}
