// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore;

internal class EntityFrameworkInstrumentation : IDisposable
{
    private readonly DiagnosticSourceSubscriber diagnosticSourceSubscriber;

    public EntityFrameworkInstrumentation(EntityFrameworkInstrumentationOptions? options)
    {
        this.diagnosticSourceSubscriber = new DiagnosticSourceSubscriber(
            listener => listener.Name == EntityFrameworkDiagnosticListener.DiagnosticSourceName
                ? new EntityFrameworkDiagnosticListener(listener, options)
                : null,
            static (eventName, _, _) => EntityFrameworkDiagnosticListener.IsHandledEvent(eventName),
            EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent);
        this.diagnosticSourceSubscriber.Subscribe();
    }

    public void Dispose()
    {
        this.diagnosticSourceSubscriber?.Dispose();
    }
}
