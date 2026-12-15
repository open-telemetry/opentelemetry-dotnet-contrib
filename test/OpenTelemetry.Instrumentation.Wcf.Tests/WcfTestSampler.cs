// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

internal sealed class WcfTestSampler : Sampler
{
    /// <summary>
    /// Gets the tags supplied at sampling time for the most recent outgoing request span.
    /// </summary>
    public KeyValuePair<string, object?>[]? OutgoingRequestTags { get; private set; }

    /// <summary>
    /// Gets the tags supplied at sampling time for the most recent incoming request span.
    /// </summary>
    public KeyValuePair<string, object?>[]? IncomingRequestTags { get; private set; }

    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
    {
        if (samplingParameters.Name == WcfInstrumentationActivitySource.OutgoingRequestActivityName)
        {
            this.OutgoingRequestTags = CopyTags(samplingParameters.Tags);
        }
        else if (samplingParameters.Name == WcfInstrumentationActivitySource.IncomingRequestActivityName)
        {
            this.IncomingRequestTags = CopyTags(samplingParameters.Tags);
        }

        return new SamplingResult(SamplingDecision.RecordAndSample);
    }

    private static KeyValuePair<string, object?>[]? CopyTags(IEnumerable<KeyValuePair<string, object?>>? tags) =>
        tags?.Select(tag => new KeyValuePair<string, object?>(tag.Key, tag.Value)).ToArray();
}
