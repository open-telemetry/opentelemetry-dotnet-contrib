// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.AWS;

// disable Style Warnings to improve readability of this specific file.
#pragma warning disable SA1124
#pragma warning disable SA1005
#pragma warning disable SA1514
#pragma warning disable SA1201
#pragma warning disable SA1516

internal partial class AWSSemanticConventions
{
    /// <summary>
    /// Open Telemetry Semantic Conventions as of 1.46.0:
    /// https://github.com/open-telemetry/semantic-conventions/releases/tag/v1.46.0.
    /// </summary>
    private class AWSSemanticConventions_V1_46_0 : AWSSemanticConventions_V1_45_0
    {
        // FAAS Attributes
        public override string AttributeFaasColdStart => "faas.invocation.cold_start";
        public override string AttributeFaasInstance => "faas.instance.id";
    }
}
