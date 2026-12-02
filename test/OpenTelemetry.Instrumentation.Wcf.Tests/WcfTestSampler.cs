// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

internal sealed class WcfTestSampler : Sampler
{
    public KeyValuePair<string, object?>[]? OutgoingRequestTags { get; private set; }

    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
    {
        if (samplingParameters.Name == WcfInstrumentationActivitySource.OutgoingRequestActivityName)
        {
            this.OutgoingRequestTags = samplingParameters.Tags?
                .Select(tag => new KeyValuePair<string, object?>(tag.Key, tag.Value))
                .ToArray();
        }

        return new SamplingResult(SamplingDecision.RecordAndSample);
    }
}
