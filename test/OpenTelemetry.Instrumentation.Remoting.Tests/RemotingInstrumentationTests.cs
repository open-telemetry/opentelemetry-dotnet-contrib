// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Remoting;
using System.Runtime.Remoting.Channels;
using System.Runtime.Remoting.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry.Instrumentation.Remoting.Implementation;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Remoting.Tests;

public class RemotingInstrumentationTests
{
    private const string ExpectedRpcMethod = "OpenTelemetry.Instrumentation.Remoting.Tests.RemotingInstrumentationTests+RemoteObject/DoStuff";

    private interface INestedCallTarget
    {
        void Outer();

        void Inner();
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "Exception message")]
    public void CrossDomainMessageTest(bool success, string? exceptionMessage)
    {
        var activities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(activities)
            .AddRemotingInstrumentation(
                options =>
                {
                    // xUnit runner uses AppDomains to execute tests.
                    // Without the Filter, we would start instrumenting all cross-domain messages, including the xUnit runner ones.
                    // We don't want this obviously, instead just inspect calls to our test object only.
                    options.Filter = message => message is IMethodMessage methodMsg && methodMsg.TypeName.Contains("RemoteObject");
                })
            .Build();

        var domainSetup = AppDomain.CurrentDomain.SetupInformation;
        var appDomain = AppDomain.CreateDomain("other-domain", null, domainSetup);

        try
        {
            var remoteObjectTypeName = typeof(RemoteObject).FullName;
            Assert.NotNull(remoteObjectTypeName);

            var obj = (RemoteObject)appDomain.CreateInstanceAndUnwrap(
                typeof(RemoteObject).Assembly.FullName,
                remoteObjectTypeName);

            if (success)
            {
                obj.DoStuff();
            }
            else
            {
                Assert.Throws<Exception>(() => obj.DoStuff(exceptionMessage));
            }
        }
        finally
        {
            AppDomain.Unload(appDomain);
        }

        Assert.Single(activities); // OnStart/OnEnd/OnShutdown/Dispose called.
        var activity = activities.FirstOrDefault(); // Get the OnEnd activity.
        Assert.Equal(ActivityKind.Client, activity.Kind);
        Assert.Equal("dotnet.remoting", activity.GetTagItem(SemanticConventions.AttributeRpcSystemName));
        Assert.Equal("OpenTelemetry.Instrumentation.Remoting.Tests.RemotingInstrumentationTests+RemoteObject/DoStuff", activity.GetTagItem(SemanticConventions.AttributeRpcMethod));

        Assert.Null(activity.GetTagItem(SemanticConventions.AttributeServerAddress));
        Assert.Null(activity.GetTagItem(SemanticConventions.AttributeServerPort));

        if (success)
        {
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
            Assert.Null(activity.GetTagItem(SemanticConventions.AttributeErrorType));
        }
        else
        {
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal(typeof(Exception).FullName, activity.GetTagItem(SemanticConventions.AttributeErrorType));
            Assert.Empty(activity.Events);
        }
    }

    [Fact]
    public void RemotingInstrumentation_RegisterDynamicProperty_OnlyOnce()
    {
        var options = new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions());

        // This will register the dynamic property on the current context
        using var i1 = new RemotingInstrumentation(options);
        Assert.Equal(1, RemotingInstrumentation.RegistrationCount);

        // Second call should increment count but NOT re-register the property
        using var i2 = new RemotingInstrumentation(options);
        Assert.Equal(2, RemotingInstrumentation.RegistrationCount);
    }

    [Fact]
    public void RemotingInstrumentation_HonorsReloadedOptions()
    {
        var activities = new List<Activity>();
        var optionsMonitor = new TestOptionsMonitor<RemotingInstrumentationOptions>(
            new RemotingInstrumentationOptions
            {
                Filter = _ => false,
            },
            updateCurrentValueOnSet: false);

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(activities)
            .ConfigureServices(services => services.AddSingleton<IOptionsMonitor<RemotingInstrumentationOptions>>(optionsMonitor))
            .AddRemotingInstrumentation()
            .Build();

        InvokeRemoteObject();

        Assert.Empty(activities);

        optionsMonitor.Set(new RemotingInstrumentationOptions
        {
            Filter = message => message is IMethodMessage methodMessage && methodMessage.TypeName.Contains("RemoteObject"),
        });

        InvokeRemoteObject();

        Assert.Single(activities);
    }

    [Fact]
    public void RemotingInstrumentation_EnrichCallbacks_HonorSpecificMessageTypes()
    {
        var activities = new List<Activity>();

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(activities)
            .AddRemotingInstrumentation(options =>
            {
                options.Filter = message => message is IMethodMessage methodMessage && methodMessage.TypeName.Contains("RemoteObject");
                options.EnrichWithMethodMessage = (activity, message) => activity.SetTag("remoting.start.method", message.MethodName);
                options.EnrichWithMethodReturnMessage = (activity, message) => activity.SetTag("remoting.finish.method", message.MethodName);
            })
            .Build();

        InvokeRemoteObject();

        var activity = Assert.Single(activities);
        Assert.Equal(TelemetryDynamicSinkProvider.ActivitySourceName, activity.Source.Name);
        Assert.StartsWith("https://opentelemetry.io/schemas/", activity.Source.TelemetrySchemaUrl);
        Assert.Equal("DoStuff", activity.GetTagItem("remoting.start.method"));
        Assert.Equal("DoStuff", activity.GetTagItem("remoting.finish.method"));
    }

    [Theory]
    [InlineData("SharedLib.IHelloServer, SharedLib, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null", "SharedLib.IHelloServer")]
    [InlineData("SharedLib.IHelloServer", "SharedLib.IHelloServer")]
    [InlineData("Company.Division.Library.MyClass", "Company.Division.Library.MyClass")]
    [InlineData("Company.Division.Library.MyClass, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c", "Company.Division.Library.MyClass")]
    [InlineData("Company.Division.Library.MyClass+AnotherNestedClass", "Company.Division.Library.MyClass+AnotherNestedClass")]
    [InlineData("Company.Division.Library.MyClass+AnotherNestedClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c", "Company.Division.Library.MyClass+AnotherNestedClass")]
    [InlineData("Company.Division.Library.MyClass+MyNestedClass`2+MyInnerNestedClass`2[[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass+AnotherNestedClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c]]", "Company.Division.Library.MyClass+MyNestedClass`2+MyInnerNestedClass`2[[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass+AnotherNestedClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c]]")]
    [InlineData("Company.Division.Library.MyClass+MyNestedClass`2+MyInnerNestedClass`2[[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass+AnotherNestedClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c]], Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c", "Company.Division.Library.MyClass+MyNestedClass`2+MyInnerNestedClass`2[[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass+AnotherNestedClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c],[Company.Division.Library.MyClass, Company.Division.Library, Version=1.0.0.0, Culture=neutral, PublicKeyToken=7bd6737fe5b67e3c]]")]
    public void TelemetryDynamicSinkProvider_ExtractServiceName_HandlesQualifiedAndPlainTypeNames(string typeName, string expectedServiceName) =>
        Assert.Equal(expectedServiceName, TelemetryDynamicSinkProvider.ExtractServiceName(typeName));

    [Theory]
    [InlineData("http://remote-host/RemoteObject.rem", "remote-host", 80)]
    [InlineData("https://remote-host:443/RemoteObject.rem", "remote-host", 443)]
    [InlineData("tcp://remote-host:8080/RemoteObject.rem", "remote-host", 8080)]
    [InlineData("tcp://remote-host/RemoteObject.rem", "remote-host", null)]
    public void TelemetryDynamicSink_SetsServerAddressAndPortWhenUriIsAbsolute(string uri, string expectedServerAddress, int? expectedServerPort)
    {
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var message = new FakeMethodMessage(uri, typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");

        sink.ProcessMessageStart(message, bCliSide: true, bAsync: false);
        var samplingParameters = sampler.LatestSamplingParameters;
        sink.ProcessMessageFinish(message, bCliSide: true, bAsync: false);

        Assert.NotNull(samplingParameters.Tags);
        var samplingTags = samplingParameters.Tags.ToDictionary(tag => tag.Key, tag => tag.Value);
        samplingTags.TryGetValue(SemanticConventions.AttributeServerPort, out var samplingServerPort);

        Assert.Equal(expectedServerAddress, Assert.Contains(SemanticConventions.AttributeServerAddress, samplingTags));
        Assert.Equal(expectedServerPort, (int?)samplingServerPort);

        var activity = Assert.Single(activities);
        Assert.Equal(expectedServerAddress, activity.GetTagItem(SemanticConventions.AttributeServerAddress));
        Assert.Equal(expectedServerPort, (int?)activity.GetTagItem(SemanticConventions.AttributeServerPort));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TelemetryDynamicSink_UsesMethodAsSpanNameAtCreation(bool clientSide)
    {
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var message = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");

        sink.ProcessMessageStart(message, bCliSide: clientSide, bAsync: false);
        var samplingParameters = sampler.LatestSamplingParameters;
        sink.ProcessMessageFinish(message, bCliSide: clientSide, bAsync: false);

        var activity = Assert.Single(activities);
        Assert.Equal(clientSide ? ActivityKind.Client : ActivityKind.Server, activity.Kind);
        Assert.Equal(ExpectedRpcMethod, samplingParameters.Name);
        Assert.Equal(ExpectedRpcMethod, activity.DisplayName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TelemetryDynamicSink_UsesMethodAsSpanNameAtCreationWhenServerHasParentActivity(bool sameTrace)
    {
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var message = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");

        using var parent = new Activity("parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        var remoteTraceId = sameTrace ? parent.TraceId : ActivityTraceId.CreateRandom();
        var remoteSpanId = ActivitySpanId.CreateRandom();
        message.LogicalCallContext.SetData("traceparent", $"00-{remoteTraceId}-{remoteSpanId}-01");

        sink.ProcessMessageStart(message, bCliSide: false, bAsync: false);
        var samplingParameters = sampler.LatestSamplingParameters;
        sink.ProcessMessageFinish(message, bCliSide: false, bAsync: false);

        var activity = Assert.Single(activities);
        Assert.Equal(ActivityKind.Server, activity.Kind);
        Assert.Equal(ExpectedRpcMethod, samplingParameters.Name);
        Assert.Equal(ExpectedRpcMethod, activity.DisplayName);
        Assert.Equal(remoteTraceId, activity.TraceId);
        Assert.Equal(sameTrace ? parent.SpanId : remoteSpanId, activity.ParentSpanId);
        Assert.Same(parent, Activity.Current);
    }

    [Fact]
    public void TelemetryDynamicSink_UsesRpcSystemNameAsSpanNameForNonMethodMessage()
    {
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var message = new FakeMessage();

        sink.ProcessMessageStart(message, bCliSide: true, bAsync: false);
        var samplingParameters = sampler.LatestSamplingParameters;
        sink.ProcessMessageFinish(message, bCliSide: true, bAsync: false);

        var activity = Assert.Single(activities);
        Assert.Equal("dotnet.remoting", samplingParameters.Name);
        Assert.Equal("dotnet.remoting", activity.DisplayName);

        Assert.NotNull(samplingParameters.Tags);
        var samplingTags = samplingParameters.Tags.ToDictionary(tag => tag.Key, tag => tag.Value);

        Assert.Equal("dotnet.remoting", Assert.Contains(SemanticConventions.AttributeRpcSystemName, samplingTags));
        Assert.Equal("dotnet.remoting", activity.GetTagItem(SemanticConventions.AttributeRpcSystemName));
    }

    [Fact]
    public void TelemetryDynamicSink_FinishStopsOnlyActivityStartedOnSameSide()
    {
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var message = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");

        sink.ProcessMessageStart(message, bCliSide: true, bAsync: false);
        sink.ProcessMessageFinish(message, bCliSide: false, bAsync: false);

        Assert.Empty(activities);

        sink.ProcessMessageFinish(message, bCliSide: true, bAsync: false);

        Assert.Single(activities);
    }

    [Fact]
    public void TelemetryDynamicSink_FinishOfDroppedNestedCallDoesNotStopOuterActivity()
    {
        var sampler = new TestSampler
        {
            SamplingAction = parameters => new SamplingResult(
                parameters.Name == ExpectedRpcMethod ? SamplingDecision.RecordAndSample : SamplingDecision.Drop),
        };
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var outerMessage = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");
        var innerMessage = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoOtherStuff");

        sink.ProcessMessageStart(outerMessage, bCliSide: true, bAsync: false);
        var outerActivity = Activity.Current;

        sink.ProcessMessageStart(innerMessage, bCliSide: true, bAsync: false);
        sink.ProcessMessageFinish(innerMessage, bCliSide: true, bAsync: false);

        Assert.Empty(activities);
        Assert.Same(outerActivity, Activity.Current);

        sink.ProcessMessageFinish(outerMessage, bCliSide: true, bAsync: false);

        Assert.Same(outerActivity, Assert.Single(activities));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TelemetryDynamicSink_FinishOfFilteredNestedCallDoesNotStopOuterActivity(bool finishInnerCall)
    {
        var activities = new List<Activity>();
        var outerMessage = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");
        var innerMessage = new FakeMethodMessage(outerMessage.Uri, outerMessage.TypeName, outerMessage.MethodName);
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions
            {
                Filter = message => ReferenceEquals(message, outerMessage),
            }));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        sink.ProcessMessageStart(outerMessage, bCliSide: true, bAsync: false);
        var outerActivity = Activity.Current;

        sink.ProcessMessageStart(innerMessage, bCliSide: true, bAsync: false);
        if (finishInnerCall)
        {
            sink.ProcessMessageFinish(innerMessage, bCliSide: true, bAsync: false);
        }

        Assert.Empty(activities);
        Assert.Same(outerActivity, Activity.Current);

        sink.ProcessMessageFinish(outerMessage, bCliSide: true, bAsync: false);

        Assert.Same(outerActivity, Assert.Single(activities));
    }

    [Fact]
    public void TelemetryDynamicSink_FinishOfDroppedNestedCallDoesNotStopOuterActivityWhenPropagatorThrows()
    {
        var sampler = new TestSampler
        {
            SamplingAction = parameters => new SamplingResult(
                parameters.Name == ExpectedRpcMethod ? SamplingDecision.RecordAndSample : SamplingDecision.Drop),
        };
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions
            {
                // Throws for the outer call too, whose start does create an activity.
                Propagator = new TestTextMapPropagator
                {
                    OnInject = (_, _, _) => throw new InvalidOperationException(),
                },
            }));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var outerMessage = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");
        var innerMessage = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoOtherStuff");

        sink.ProcessMessageStart(outerMessage, bCliSide: true, bAsync: false);
        var outerActivity = Activity.Current;

        sink.ProcessMessageStart(innerMessage, bCliSide: true, bAsync: false);
        sink.ProcessMessageFinish(innerMessage, bCliSide: true, bAsync: false);

        Assert.Empty(activities);
        Assert.Same(outerActivity, Activity.Current);

        sink.ProcessMessageFinish(outerMessage, bCliSide: true, bAsync: false);

        Assert.Same(outerActivity, Assert.Single(activities));
    }

    [Fact]
    public async Task TelemetryDynamicSink_OuterFinishStopsOuterActivityWhenDroppedCallOverlaps()
    {
        var sampler = new TestSampler
        {
            SamplingAction = parameters => new SamplingResult(
                parameters.Name == ExpectedRpcMethod ? SamplingDecision.RecordAndSample : SamplingDecision.Drop),
        };
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var outerMessage = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");
        var innerMessage = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoOtherStuff");
        var innerReply = new ReturnMessage(new InvalidOperationException(), null);

        using var innerStarted = new ManualResetEventSlim();
        using var outerFinished = new ManualResetEventSlim();

        sink.ProcessMessageStart(outerMessage, bCliSide: true, bAsync: false);
        var outerActivity = Activity.Current;

        // The inner call inherits the outer activity as current, and finishes after the outer call.
        var innerCall = Task.Run(
            () =>
            {
                sink.ProcessMessageStart(innerMessage, bCliSide: true, bAsync: false);
                innerStarted.Set();
                outerFinished.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                sink.ProcessMessageFinish(innerReply, bCliSide: true, bAsync: false);
            },
            TestContext.Current.CancellationToken);

        Assert.True(innerStarted.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        sink.ProcessMessageFinish(outerMessage, bCliSide: true, bAsync: false);
        var activitiesAfterOuterFinish = activities.ToArray();
        outerFinished.Set();
        await innerCall;

        var activity = Assert.Single(activitiesAfterOuterFinish);
        Assert.Same(outerActivity, activity);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemotingInstrumentation_FinishesOuterCallWhenFilteredNestedCallFails(bool throwFromInnerSink)
    {
        var activities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(activities)
            .AddRemotingInstrumentation(options =>
            {
                options.Filter = message => message is IMethodMessage methodMessage
                    && methodMessage.TypeName.Contains(nameof(INestedCallTarget))
                    && methodMessage.MethodName == nameof(INestedCallTarget.Outer);
            })
            .Build();

        var previous = Activity.Current;
        var channel = new NestedCallChannel(throwFromInnerSink);
        ChannelServices.RegisterChannel(channel, ensureSecurity: false);
        try
        {
            var proxy = (INestedCallTarget)RemotingServices.Connect(typeof(INestedCallTarget), channel.TargetUrl);
            channel.Target = proxy;

            proxy.Outer();

            var activity = Assert.Single(activities);
            Assert.EndsWith($"/{nameof(INestedCallTarget.Outer)}", activity.DisplayName, StringComparison.Ordinal);
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
            Assert.Same(previous, Activity.Current);
        }
        finally
        {
            ChannelServices.UnregisterChannel(channel);
            Activity.Current = previous;
        }
    }

    [Fact]
    public void TelemetryDynamicSink_FinishStopsActivityWhenProcessorThrowsOnStart()
    {
        var activities = new List<Activity>();
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(new RemotingInstrumentationOptions()));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(TelemetryDynamicSinkProvider.ActivitySourceName)
            .AddProcessor(new TestActivityProcessor
            {
                // Activity.Start makes the activity current before OnStart runs, so StartActivity throws and leaves it current.
                StartAction = _ => throw new InvalidOperationException(),
            })
            .AddInMemoryExporter(activities)
            .Build();

        var sink = provider.GetDynamicSink();
        var message = new FakeMethodMessage("tcp://remote-host:8080/RemoteObject.rem", typeof(RemoteObject).AssemblyQualifiedName!, "DoStuff");

        sink.ProcessMessageStart(message, bCliSide: true, bAsync: false);
        sink.ProcessMessageFinish(message, bCliSide: true, bAsync: false);

        Assert.Single(activities);
        Assert.Null(Activity.Current);
    }

    [Fact]
    public void TelemetryDynamicSinkProvider_BoundsServiceNameCache()
    {
        using var provider = new TelemetryDynamicSinkProvider(
            new TestOptionsMonitor<RemotingInstrumentationOptions>(
                new RemotingInstrumentationOptions()));

        string? lastResolvedServiceName = null;

        for (var i = 0; i < TelemetryDynamicSinkProvider.MaxCachedServiceNames + 32; i++)
        {
            lastResolvedServiceName = provider.GetServiceName($"Namespace.Type{i}, Assembly{i}, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");
        }

        Assert.Equal($"Namespace.Type{TelemetryDynamicSinkProvider.MaxCachedServiceNames + 31}", lastResolvedServiceName);
        Assert.Equal(TelemetryDynamicSinkProvider.MaxCachedServiceNames, provider.CachedServiceNameCount);
    }

    private static void InvokeRemoteObject()
    {
        var domainSetup = AppDomain.CurrentDomain.SetupInformation;
        var appDomain = AppDomain.CreateDomain("other-domain", null, domainSetup);

        try
        {
            var remoteObjectTypeName = typeof(RemoteObject).FullName;
            Assert.NotNull(remoteObjectTypeName);

            var obj = (RemoteObject)appDomain.CreateInstanceAndUnwrap(
                typeof(RemoteObject).Assembly.FullName,
                remoteObjectTypeName);

            obj.DoStuff();
        }
        finally
        {
            AppDomain.Unload(appDomain);
        }
    }

    private sealed class NestedCallChannel(bool throwFromInnerSink) : IChannelSender, IMessageSink
    {
        public string TargetUrl { get; } = $"nested-remoting-test://localhost/{Guid.NewGuid():N}";

        public INestedCallTarget Target { get; set; } = null!;

        public string ChannelName => "nested-remoting-test";

        public int ChannelPriority => 1;

        public IMessageSink? NextSink => null;

        public string? Parse(string url, out string? objectURI)
        {
            const string channelUrl = "nested-remoting-test://localhost";
            if (string.Equals(url, this.TargetUrl, StringComparison.Ordinal))
            {
                objectURI = this.TargetUrl.Substring(channelUrl.Length);
                return channelUrl;
            }

            objectURI = null;
            return null;
        }

        public IMessageSink? CreateMessageSink(string url, object remoteChannelData, out string? objectURI)
            => this.Parse(url, out objectURI) == null ? null : this;

        public IMessage SyncProcessMessage(IMessage msg)
        {
            var request = (IMethodCallMessage)msg;
            if (request.MethodName == nameof(INestedCallTarget.Inner))
            {
                var error = new InvalidOperationException("Nested call failed.");
                if (throwFromInnerSink)
                {
                    throw error;
                }

                return new ReturnMessage(error, request);
            }

            Assert.Throws<InvalidOperationException>(this.Target.Inner);
            return new ReturnMessage(null, null, 0, request.LogicalCallContext, request);
        }

        public IMessageCtrl AsyncProcessMessage(IMessage msg, IMessageSink replySink) => throw new NotSupportedException();
    }

    private class RemoteObject : ContextBoundObject
    {
        public void DoStuff(string? exceptionMessage = null)
        {
            if (exceptionMessage != null)
            {
                throw new Exception(exceptionMessage);
            }
        }
    }

    private sealed class FakeMethodMessage : IMethodMessage
    {
        public FakeMethodMessage(string uri, string typeName, string methodName)
        {
            this.Uri = uri;
            this.TypeName = typeName;
            this.MethodName = methodName;

            // LogicalCallContext has no accessible constructor; the runtime only ever hands out
            // instances it creates itself, so one is created reflectively for this fake message.
            this.LogicalCallContext = (LogicalCallContext)Activator.CreateInstance(typeof(LogicalCallContext), nonPublic: true);
            this.Properties = new Hashtable { ["__CallContext"] = this.LogicalCallContext };
        }

        public string Uri { get; }

        public string MethodName { get; }

        public string TypeName { get; }

        public object MethodSignature => Array.Empty<Type>();

        public MethodBase MethodBase => null!;

        public int ArgCount => 0;

        public object[] Args => [];

        public bool HasVarArgs => false;

        public LogicalCallContext LogicalCallContext { get; }

        public IDictionary Properties { get; }

        public object GetArg(int argNum) => throw new NotSupportedException();

        public string GetArgName(int index) => throw new NotSupportedException();
    }

    private sealed class FakeMessage : IMessage
    {
        public IDictionary Properties { get; } = new Hashtable
        {
            ["__CallContext"] = (LogicalCallContext)Activator.CreateInstance(typeof(LogicalCallContext), nonPublic: true),
        };
    }

    private sealed class TestOptionsMonitor<TOptions> : IOptionsMonitor<TOptions>
    {
        private readonly List<Action<TOptions, string?>> listeners = [];
        private readonly bool updateCurrentValueOnSet;

        public TestOptionsMonitor(TOptions currentValue, bool updateCurrentValueOnSet = true)
        {
            this.CurrentValue = currentValue;
            this.updateCurrentValueOnSet = updateCurrentValueOnSet;
        }

        public TOptions CurrentValue { get; private set; }

        public TOptions Get(string? name) => this.CurrentValue;

        public IDisposable OnChange(Action<TOptions, string?> listener)
        {
            this.listeners.Add(listener);
            return new CallbackDisposable(() => this.listeners.Remove(listener));
        }

        public void Set(TOptions value)
        {
            if (this.updateCurrentValueOnSet)
            {
                this.CurrentValue = value;
            }

            foreach (var listener in this.listeners)
            {
                listener(value, null);
            }
        }
    }

    private sealed class CallbackDisposable : IDisposable
    {
        private readonly Action callback;

        public CallbackDisposable(Action callback)
        {
            this.callback = callback;
        }

        public void Dispose() => this.callback();
    }
}
