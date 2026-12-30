// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.ServiceModel.Channels;
using OpenTelemetry.Instrumentation.Wcf.Implementation;
using OpenTelemetry.Instrumentation.Wcf.Tests.Tools;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

[Collection("WCF")]
public class InstrumentedRequestChannelTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Request_PreservesApplicationContextAndRestoresCallerTelemetry(bool filterOut, bool throwFromTransport)
    {
        const string BaggageKey = "test-baggage";
        var originalOptions = WcfInstrumentationActivitySource.Options;
        var originalBaggage = Baggage.Current;
        var filterContext = new AsyncLocal<string?>();
        var transportContext = new AsyncLocal<string?>();
        var transportException = new InvalidOperationException("Request failed.");
        using var caller = new Activity("Caller").Start();
        using var transportActivity = new Activity("Transport");
        using var suppression = SuppressInstrumentationScope.Begin(false);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == WcfInstrumentationActivitySource.ActivitySource.Name,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);

        try
        {
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                OutgoingRequestFilter = _ =>
                {
                    filterContext.Value = "filter";
                    return !filterOut;
                },
                SuppressDownstreamInstrumentation = true,
            };
            Baggage.Current = default(Baggage).SetBaggage(BaggageKey, "caller");
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:request");
            var transport = RequestChannelProbe.Create(() =>
            {
                Assert.True(Sdk.SuppressInstrumentation);
                transportContext.Value = "transport";
                Baggage.SetBaggage(BaggageKey, "transport");
                transportActivity.Start();
                if (throwFromTransport)
                {
                    throw transportException;
                }

                return Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
            });
            IRequestChannel channel = new InstrumentedRequestChannel(transport);

            if (throwFromTransport)
            {
                (Activity? Activity, string? Baggage, bool Suppressed) filterTelemetry = default;
                Assert.Same(transportException, Assert.Throws<InvalidOperationException>(() =>
                {
                    try
                    {
                        using var reply = channel.Request(request);
                    }
                    catch (InvalidOperationException) when (ObserveFilterTelemetry())
                    {
                        throw;
                    }
                }));

                Assert.Same(caller, filterTelemetry.Activity);
                Assert.Equal("caller", filterTelemetry.Baggage);
                Assert.False(filterTelemetry.Suppressed);

                bool ObserveFilterTelemetry()
                {
                    filterTelemetry = (Activity.Current, Baggage.GetBaggage(BaggageKey), Sdk.SuppressInstrumentation);
                    return false;
                }
            }
            else
            {
                using var reply = channel.Request(request);
            }

            Assert.Equal("filter", filterContext.Value);
            Assert.Equal("transport", transportContext.Value);
            Assert.Equal("caller", Baggage.GetBaggage(BaggageKey));
            Assert.Same(caller, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = originalOptions;
            Baggage.Current = originalBaggage;
            ClientChannelExecutionContext.RestoreActivity(caller);
        }
    }
}
