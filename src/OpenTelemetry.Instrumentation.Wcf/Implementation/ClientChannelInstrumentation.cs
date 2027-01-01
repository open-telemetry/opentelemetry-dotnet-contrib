// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.ServiceModel;
using System.ServiceModel.Channels;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal static class ClientChannelInstrumentation
{
    public static RequestTelemetryState BeforeSendRequest(Message request, Uri? remoteChannelAddress)
    {
        if (!ShouldInstrumentRequest(request, out var options))
        {
            var filteredState = new RequestTelemetryState(options?.SuppressDownstreamInstrumentation == true);
            if (filteredState.SuppressDownstreamInstrumentation)
            {
                filteredState.WasSuppressedAtStart = Sdk.SuppressInstrumentation;
                filteredState.EnterContext();
            }

            return filteredState;
        }

        var action = request.Headers.Action ?? string.Empty;
        var actionMetadata = GetActionMetadata(request, action);
        var remoteAddressUri = request.Headers.To ?? remoteChannelAddress;

        // Add RPC and network tags at span creation time so that they are available for sampling decisions.
        // See https://github.com/open-telemetry/semantic-conventions/blob/v1.42.0/docs/rpc/rpc-spans.md.
        var wasSuppressedAtStart = Sdk.SuppressInstrumentation;
        var activitySource = WcfInstrumentationActivitySource.Get(options);
        var activity = activitySource.StartActivity(
            WcfInstrumentationActivitySource.OutgoingRequestActivityName,
            ActivityKind.Client,
            parentContext: default,
            tags: CreateActivityTags(options, actionMetadata, remoteAddressUri));

        var state = new RequestTelemetryState(options?.SuppressDownstreamInstrumentation == true)
        {
            Activity = activity,
            IsOneWay = actionMetadata.IsOneWay,
            WasSuppressedAtStart = wasSuppressedAtStart,
        };

        if (activity != null || state.SuppressDownstreamInstrumentation)
        {
            state.EnterContext();
        }

        if (activity == null)
        {
            return state;
        }

        try
        {
            using var suppression = state.BeginDownstreamSuppression();
            if (!string.IsNullOrEmpty(action))
            {
                activity.DisplayName = action;
            }

            var activityBeforePropagation = Activity.Current;
            var baggageBeforePropagation = Baggage.Current;
            var rollbackHttpProperty = state.SuppressDownstreamInstrumentation && HttpRequestMessagePropertyWrapper.IsHttpFunctionalityEnabled;
            object? originalHttpProperty = null;
            var hadHttpProperty = rollbackHttpProperty && request.Properties.TryGetValue(HttpRequestMessagePropertyWrapper.Name, out originalHttpProperty);
            try
            {
                // Write HTTP headers into a copy owned by this message.
                TelemetryPropagationWriter.PrepareHttpRequestProperty(request);

                Propagators.DefaultTextMapPropagator.Inject(
                    new PropagationContext(activity.Context, Baggage.Current),
                    request,
                    WcfInstrumentationActivitySource.MessageHeaderValueSetter);
            }
            catch (Exception ex)
            {
                for (var headerIndex = request.Headers.Count - 1; headerIndex >= 0; headerIndex--)
                {
                    if (request.Headers[headerIndex] is TelemetryMessageHeader)
                    {
                        request.Headers.RemoveAt(headerIndex);
                    }
                }

                if (rollbackHttpProperty && hadHttpProperty)
                {
                    request.Properties[HttpRequestMessagePropertyWrapper.Name] = originalHttpProperty!;
                }
                else if (rollbackHttpProperty)
                {
                    request.Properties.Remove(HttpRequestMessagePropertyWrapper.Name);
                }

                Activity.Current = activityBeforePropagation;
                Baggage.Current = baggageBeforePropagation;
                WcfInstrumentationEventSource.Log.PropagationException(ex);
            }

            if (activity.IsAllDataRequested)
            {
                if (options?.SetSoapMessageVersion == true)
                {
                    activity.SetTag(WcfInstrumentationConstants.AttributeSoapMessageVersion, request.Version.ToString());
                }

                if (request.Properties.Via != null)
                {
                    activity.SetTag(WcfInstrumentationConstants.AttributeSoapVia, request.Properties.Via.ToString());
                }

                if (options?.Enrich is { } enrich)
                {
                    try
                    {
                        enrich(activity, WcfEnrichEventNames.BeforeSendRequest, request);
                    }
                    catch (Exception ex)
                    {
                        WcfInstrumentationEventSource.Log.EnrichmentException(ex);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            state.RequestBaggage = Baggage.Current;
            AfterRequestCompleted(null, state, ex);
            throw;
        }

        // Capture the immutable value before transport can complete the request in another context.
        state.RequestBaggage = Baggage.Current;
        return state;
    }

    public static void AfterRequestCompleted(Message? reply, RequestTelemetryState state, Exception? exception = null)
    {
        // A duplex request can complete through more than one path, such as a timeout and a late reply.
        if (!state.TryMarkCompleted())
        {
            state.RestoreOwningContextIfCompleted();
            return;
        }

        var requestBaggage = state.RequestBaggage;
        state.RequestBaggage = default;

        var canCompleteInCurrentContext = state.CanCompleteInCurrentContext;
        var completedInRequestContext = state.IsCurrentRequestContext || AsyncResultWithTelemetryState.IsInApplicationCallback(state);
        state.LeaveContext();

        if (state.Activity is not Activity activity)
        {
            return;
        }

        // Activity can flow even when baggage is thread-local. Scope the request baggage
        // while retaining inline activity completion for its owning context.
        ClientChannelExecutionContext.RunWithBaggageRestoration(
            () =>
            {
                Baggage.Current = requestBaggage;
                CompleteRequest(reply, state, activity, exception, completedInRequestContext);
            },
            isolateExecutionContext: !canCompleteInCurrentContext);
    }

    private static void CompleteRequest(
        Message? reply,
        RequestTelemetryState state,
        Activity activity,
        Exception? exception,
        bool completedInRequestContext)
    {
        if (activity.IsStopped)
        {
            state.RestoreActivityAfterCompletion(restoreStoppedParent: true);
            return;
        }

        // An enrichment callback or another execution context may have changed Activity.Current.
        // Stop the request as current so its completion is delivered to listeners. Foreign callers
        // are already isolated above, and their ambient activity is restored after this call.
        if (!ReferenceEquals(Activity.Current, activity))
        {
            Activity.Current = activity;
        }

        if (activity.IsAllDataRequested)
        {
            var options = WcfInstrumentationActivitySource.Options;

            if (exception is FaultException fault && options?.EmitNewRpcAttributes is true)
            {
                activity.SetTag(SemanticConventions.AttributeRpcResponseStatusCode, fault.Code.Name);
            }

            if (IsErrorResponse(exception, reply, state.IsOneWay))
            {
                activity.SetStatus(ActivityStatusCode.Error);

                if (options?.EmitNewRpcAttributes is true)
                {
                    // error.type is conditionally required when the operation has failed.
                    // See https://github.com/open-telemetry/semantic-conventions/blob/v1.42.0/docs/rpc/rpc-spans.md
                    var errorType = (exception as FaultException)?.Code.Name
                        ?? exception?.GetType().FullName
                        ?? WcfInstrumentationConstants.ErrorTypeOther;
                    activity.SetTag(SemanticConventions.AttributeErrorType, errorType);
                }

                if (options?.RecordException == true && exception != null)
                {
                    activity.AddException(exception);
                }
            }

            if (reply != null)
            {
                try
                {
                    activity.SetTag(WcfInstrumentationConstants.AttributeSoapReplyAction, reply.Headers.Action);
                }
                catch (MessageHeaderException)
                {
                    // This tag is optional. Leave reply validation to WCF.
                }

                if (options?.Enrich is { } enrich)
                {
                    try
                    {
                        enrich(activity, WcfEnrichEventNames.AfterReceiveReply, reply);
                    }
                    catch (Exception ex)
                    {
                        WcfInstrumentationEventSource.Log.EnrichmentException(ex);
                    }
                }
            }
        }

        // A transport callback can inherit downstream suppression. Stop this span with the
        // request's original suppression setting and restore the dispatcher's state afterward.
        var restoreRequestSuppression = completedInRequestContext
            && state.SuppressDownstreamInstrumentation
            && Sdk.SuppressInstrumentation != state.WasSuppressedAtStart;
        using (restoreRequestSuppression ? SuppressInstrumentationScope.Begin(state.WasSuppressedAtStart) : null)
        {
            activity.Stop();
        }

        state.RestoreActivityAfterCompletion(restoreStoppedParent: true);

        static bool IsErrorResponse(Exception? exception, Message? reply, bool isOneWay)
        {
            if (exception != null)
            {
                return true;
            }

            if (reply != null)
            {
                return reply.IsFault;
            }

            // Two-way calls without a reply or exception are treated as errors
            return !isOneWay;
        }
    }

    private static List<KeyValuePair<string, object?>> CreateActivityTags(
        WcfInstrumentationOptions? options,
        ActionMetadata actionMetadata,
        Uri? remoteAddressUri)
    {
        var tags = new List<KeyValuePair<string, object?>>(WcfRpcTagHelper.DefaultTagCapacity);
        WcfRpcTagHelper.AddRpcTags(tags, options, actionMetadata);

        if (remoteAddressUri != null)
        {
            // Not opting into the single-value cache: this is the target WCF service's port,
            // which can vary per call for a client that talks to multiple downstream services.
            var port = PortTelemetryHelper.GetBoxedPort(remoteAddressUri.Port);

            if (options?.EmitOldRpcAttributes is true)
            {
                tags.Add(new(SemanticConventions.AttributeNetPeerName, remoteAddressUri.Host));
                tags.Add(new(SemanticConventions.AttributeNetPeerPort, port));
            }

            if (options?.EmitNewRpcAttributes is true)
            {
                tags.Add(new(SemanticConventions.AttributeServerAddress, remoteAddressUri.Host));
                tags.Add(new(SemanticConventions.AttributeServerPort, port));

                if (remoteAddressUri.Host is { Length: > 0 } host)
                {
                    var uriHostNameType = Uri.CheckHostName(host);

                    if (uriHostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
                    {
                        tags.Add(new(SemanticConventions.AttributeNetworkPeerAddress, host));
                        tags.Add(new(SemanticConventions.AttributeNetworkPeerPort, port));
                    }
                }
            }

            tags.Add(new(WcfInstrumentationConstants.AttributeWcfChannelScheme, remoteAddressUri.Scheme));
            tags.Add(new(WcfInstrumentationConstants.AttributeWcfChannelPath, remoteAddressUri.LocalPath));
        }

        return tags;
    }

    private static ActionMetadata GetActionMetadata(Message request, string action)
    {
        ActionMetadata? actionMetadata = null;
        if (request.Properties.TryGetValue(TelemetryContextMessageProperty.Name, out var telemetryContextProperty))
        {
            var actionMappings = (telemetryContextProperty as TelemetryContextMessageProperty)?.ActionMappings;
            if (actionMappings != null && actionMappings.TryGetValue(action, out var metadata))
            {
                actionMetadata = metadata;
            }
        }

        return actionMetadata ?? new ActionMetadata(
            contractName: null,
            operationName: action);
    }

    private static bool ShouldInstrumentRequest(Message request, out WcfInstrumentationOptions? options)
    {
        options = WcfInstrumentationActivitySource.Options;

        try
        {
            if (options == null || options.OutgoingRequestFilter?.Invoke(request) == false)
            {
                WcfInstrumentationEventSource.Log.RequestIsFilteredOut();
                return false;
            }
        }
        catch (Exception ex)
        {
            WcfInstrumentationEventSource.Log.RequestFilterException(ex);
            return false;
        }

        return true;
    }
}
