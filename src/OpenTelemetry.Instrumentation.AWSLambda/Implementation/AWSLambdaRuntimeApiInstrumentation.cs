// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Instrumentation.AWSLambda.Implementation;

internal sealed class AWSLambdaRuntimeApiInstrumentation : IDisposable
{
    private readonly DiagnosticSourceSubscriber diagnosticSourceSubscriber;

    public AWSLambdaRuntimeApiInstrumentation(string runtimeApiHost, int runtimeApiPort)
    {
        var handler = new AWSLambdaRuntimeApiDiagnosticListener(runtimeApiHost, runtimeApiPort);
        this.diagnosticSourceSubscriber = new DiagnosticSourceSubscriber(
            handler,
            AWSLambdaRuntimeApiDiagnosticListener.IsEnabled,
            logUnknownException: static (_, _, _) => { });
        this.diagnosticSourceSubscriber.Subscribe();
    }

    public void Dispose() => this.diagnosticSourceSubscriber.Dispose();
}
