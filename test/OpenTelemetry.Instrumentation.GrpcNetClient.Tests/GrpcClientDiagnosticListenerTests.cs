// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
#if NETFRAMEWORK
using System.Net.Http;
#endif
using OpenTelemetry.Instrumentation.GrpcNetClient;
using OpenTelemetry.Instrumentation.GrpcNetClient.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Grpc.Tests;

public class GrpcClientDiagnosticListenerTests
{
    public static TheoryData<string> RequestUris() =>
    [
        "http://localhost:1234/greet.Greeter/SayHello",
        "http://LOCALHOST/",
        "https://orders.default.svc.cluster.local/",
        "https://example.com./",
        "http://my-service:5000/",
        "http://my_service:5000/",
        "http://xn--bcher-kva.example/",
        "http://b\u00FCcher.example/",
        "http://127.0.0.1:1234/greet.Greeter/SayHello",
        "http://10.0.0.5:8080/",
        "http://0.0.0.0/",
        "http://255.255.255.255/",
        "http://user:password@127.0.0.1/",
        "http://127.1/",
        "http://0x7f.1/",
        "http://0177.0.0.1/",
        "http://2130706433/",
        "http://1.2.3.4.5/",
        "http://999.1.1.1/",
        "http://1.2.3.4a/",
        "http://[::1]:5000/",
        "https://[::1]/",
        "http://[::]/",
        "http://[2001:db8::1]/",
        "http://[2001:DB8:0:0:0:0:0:1]/",
        "http://[::ffff:127.0.0.1]/",
        "http://[fe80::1%25eth0]:5000/",
        "http://[fe80::1%2511]/",
    ];

    [Theory]
    [MemberData(nameof(RequestUris))]
    [InlineData("unix:///tmp/grpc.sock")]
    public void IsIPAddressMatchesCheckHostName(string requestUri)
    {
        var uri = new Uri(requestUri);
        var expected = Uri.CheckHostName(uri.Host);

        var actual = GrpcClientDiagnosticListener.IsIPAddress(uri);

        Assert.Equal(expected is UriHostNameType.IPv4 or UriHostNameType.IPv6, actual);

        if (actual)
        {
            Assert.Equal(expected, uri.HostNameType);
        }
    }

    [Theory]
    [MemberData(nameof(RequestUris))]
    public void NetworkPeerTagsAreSetOnlyForIPAddresses(string requestUri)
    {
        var uri = new Uri(requestUri);
        var isIPAddress = Uri.CheckHostName(uri.Host) is UriHostNameType.IPv4 or UriHostNameType.IPv6;

        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.SetTag(GrpcTagHelper.GrpcMethodTagName, "/greet.Greeter/SayHello");
        activity.SetTag(GrpcTagHelper.GrpcStatusCodeTagName, "0");
        activity.Start();

        listener.OnStartActivity(activity, new { Request = request });

        var expectedServerAddress = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host.Substring(1, uri.Host.Length - 2) : uri.Host;

        Assert.Equal(expectedServerAddress, activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Equal(uri.Port, activity.GetTagValue(SemanticConventions.AttributeServerPort));
        AssertNetworkPeerTags(activity, uri, isIPAddress);

        // Remove the tags so that the stop event is verified independently of the start event
        activity.SetTag(SemanticConventions.AttributeNetworkPeerAddress, null);
        activity.SetTag(SemanticConventions.AttributeNetworkPeerPort, null);

        listener.OnStopActivity(activity, new { Response = response });

        AssertNetworkPeerTags(activity, uri, isIPAddress);
        Assert.Equal("greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
        Assert.Equal("greet.Greeter/SayHello", activity.DisplayName);

        static void AssertNetworkPeerTags(Activity activity, Uri uri, bool isIPAddress)
        {
            if (isIPAddress)
            {
                Assert.Equal(uri.Host, activity.GetTagValue(SemanticConventions.AttributeNetworkPeerAddress));
                Assert.Equal(uri.Port, activity.GetTagValue(SemanticConventions.AttributeNetworkPeerPort));
            }
            else
            {
                Assert.Null(activity.GetTagValue(SemanticConventions.AttributeNetworkPeerAddress));
                Assert.Null(activity.GetTagValue(SemanticConventions.AttributeNetworkPeerPort));
            }
        }
    }

    [Theory]
    [InlineData("http://loadbalancer.temporary.invalid/greet.Greeter/SayHello")]
    [InlineData("https://loadbalancer.temporary.invalid/greet.Greeter/SayHello")]
    public void ServerTagsAreNotSetForLoadBalancerPlaceholderHost(string requestUri)
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.Start();

        listener.OnStartActivity(activity, new { Request = request });

        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeServerPort));

        // A static resolver adds no Host header when the load balancer replaces the placeholder
        request.RequestUri = new UriBuilder(request.RequestUri!) { Host = "127.0.0.1", Port = 50051 }.Uri;

        listener.OnStopActivity(activity, new { Response = response, Request = request });

        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeServerPort));
    }

    [Theory]
    [InlineData("http://loadbalancer.temporary.invalid/greet.Greeter/SayHello", "localhost:50051", "localhost", 50051)]
    [InlineData("http://loadbalancer.temporary.invalid/greet.Greeter/SayHello", "example.com:8080", "example.com", 8080)]
    [InlineData("http://loadbalancer.temporary.invalid/greet.Greeter/SayHello", "grpc.io:80", "grpc.io", 80)]
    [InlineData("https://loadbalancer.temporary.invalid/greet.Greeter/SayHello", "grpc.io:443", "grpc.io", 443)]
    [InlineData("http://loadbalancer.temporary.invalid/greet.Greeter/SayHello", "[2001:db8::1]:50051", "2001:db8::1", 50051)]
    [InlineData("http://loadbalancer.temporary.invalid/greet.Greeter/SayHello", "example.com", "example.com", null)]
    [InlineData("http://1.2.3.4/greet.Greeter/SayHello", "grpc.io:50051", "grpc.io", 50051)]
    public void ServerTagsAreSetFromHostHeaderOnStop(string requestUri, string host, string expectedServerAddress, int? expectedServerPort)
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.Start();

        listener.OnStartActivity(activity, new { Request = request });

        request.RequestUri = new UriBuilder(request.RequestUri!) { Host = "127.0.0.1", Port = 50051 }.Uri;
        request.Headers.TryAddWithoutValidation("Host", host);

        listener.OnStopActivity(activity, new { Response = response, Request = request });

        Assert.Equal(expectedServerAddress, activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Equal(expectedServerPort, activity.GetTagValue(SemanticConventions.AttributeServerPort));
    }

    [Fact]
    public void ServerTagsAreSetFromHostHeaderOnStopWithoutResponse()
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var request = new HttpRequestMessage(HttpMethod.Post, "http://loadbalancer.temporary.invalid/greet.Greeter/SayHello");

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.Start();

        listener.OnStartActivity(activity, new { Request = request });

        request.RequestUri = new Uri("http://127.0.0.1:50051/greet.Greeter/SayHello");
        request.Headers.TryAddWithoutValidation("Host", "localhost:50051");

        // A call that fails after the load balancer picks an address, for example on a deadline, has no response
        listener.OnStopActivity(activity, new { Response = (HttpResponseMessage?)null, Request = request });

        Assert.Equal("localhost", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Equal(50051, activity.GetTagValue(SemanticConventions.AttributeServerPort));
    }

#if NET
    [Fact]
    public void ServerTagsAreSetFromFirstHostHeaderOnStop()
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var request = new HttpRequestMessage(HttpMethod.Post, "http://loadbalancer.temporary.invalid/greet.Greeter/SayHello");
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.Start();

        listener.OnStartActivity(activity, new { Request = request });

        // A "host" call metadata entry is added before the value of the load balancer
        request.RequestUri = new Uri("http://127.0.0.1:50051/greet.Greeter/SayHello");
        request.Headers.TryAddWithoutValidation("Host", "example.com");
        request.Headers.TryAddWithoutValidation("Host", "localhost:50051");

        listener.OnStopActivity(activity, new { Response = response, Request = request });

        Assert.Equal("example.com", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeServerPort));
    }
#endif

    [Fact]
    public void ServerTagsFromStartAreKeptWhenStopHasNoHostHeader()
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var request = new HttpRequestMessage(HttpMethod.Post, "http://1.2.3.4/greet.Greeter/SayHello");

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.Start();

        listener.OnStartActivity(activity, new { Request = request });
        listener.OnStopActivity(activity, new { Response = (HttpResponseMessage?)null, Request = request });

        Assert.Equal("1.2.3.4", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Equal(80, activity.GetTagValue(SemanticConventions.AttributeServerPort));
    }

    [Fact]
    public void EnrichWithHttpResponseMessageOverridesServerTagsFromHostHeader()
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions
        {
            EnrichWithHttpResponseMessage = (activity, _) => activity.SetTag(SemanticConventions.AttributeServerAddress, "example.com"),
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, "http://loadbalancer.temporary.invalid/greet.Greeter/SayHello");
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.Start();

        listener.OnStartActivity(activity, new { Request = request });

        request.RequestUri = new Uri("http://127.0.0.1:50051/greet.Greeter/SayHello");
        request.Headers.TryAddWithoutValidation("Host", "localhost:50051");

        listener.OnStopActivity(activity, new { Response = response, Request = request });

        Assert.Equal("example.com", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
    }

    [Theory]
    [InlineData("/greet.Greeter/SayHello", "greet.Greeter/SayHello")]
    [InlineData("greet.Greeter/SayHello", "greet.Greeter/SayHello")]
    [InlineData("//greet.Greeter/SayHello//", "/greet.Greeter/SayHello//")]
    [InlineData("/other", "other")]
    [InlineData("other", "other")]
    [InlineData("/", "")]
    [InlineData("", "")]
    public void GetGrpcMethodWithoutLeadingSlashRemovesOnlyLeadingSlash(string grpcMethod, string expected)
    {
        // Use a copy so the same value is also looked up through a different string instance
        var other = new string(grpcMethod.ToCharArray());

        var first = GrpcClientDiagnosticListener.GetGrpcMethodWithoutLeadingSlash(grpcMethod);
        var second = GrpcClientDiagnosticListener.GetGrpcMethodWithoutLeadingSlash(grpcMethod);
        var third = GrpcClientDiagnosticListener.GetGrpcMethodWithoutLeadingSlash(other);

        Assert.Equal(expected, first);
        Assert.Equal(expected, second);
        Assert.Equal(expected, third);

#if NET
        Assert.Same(first, second);
#endif
    }

    [Theory]
    [InlineData("/greet.Greeter/SayHello", "greet.Greeter/SayHello", "greet.Greeter/SayHello", null)]
    [InlineData("/other", "grpc", "_OTHER", "other")]
    [InlineData("//greet.Greeter/SayHello", "grpc", "_OTHER", "/greet.Greeter/SayHello")]
    public void RpcMethodIsSetFromGrpcMethod(string grpcMethod, string expectedDisplayName, string expectedRpcMethod, string? expectedRpcMethodOriginal)
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:1234/");

        // Repeat the call to also verify the values returned for the same grpc.method instance
        for (var i = 0; i < 2; i++)
        {
            using var activity = new Activity("Grpc.Net.Client.GrpcOut");
            activity.SetTag(GrpcTagHelper.GrpcMethodTagName, grpcMethod);
            activity.Start();

            listener.OnStartActivity(activity, new { Request = request });

            Assert.Equal(expectedDisplayName, activity.DisplayName);
            Assert.Equal(expectedRpcMethod, activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
            Assert.Equal(expectedRpcMethodOriginal, activity.GetTagValue(SemanticConventions.AttributeRpcMethodOriginal));
            Assert.Null(activity.GetTagValue(GrpcTagHelper.GrpcMethodTagName));
        }
    }

    [Theory]
    [InlineData("0", "OK")]
    [InlineData("4", "DEADLINE_EXCEEDED")]
    [InlineData("14", "UNAVAILABLE")]
    [InlineData("99", "99")]
    public void RpcStatusCodeIsSetFromGrpcStatusCode(string grpcStatusCode, string expectedRpcStatusCode)
    {
        var listener = new GrpcClientDiagnosticListener(new GrpcClientTraceInstrumentationOptions());

        using var activity = new Activity("Grpc.Net.Client.GrpcOut");
        activity.SetTag(GrpcTagHelper.GrpcStatusCodeTagName, grpcStatusCode);
        activity.Start();

        listener.OnStopActivity(activity, null);

        Assert.Equal(expectedRpcStatusCode, activity.GetTagValue(SemanticConventions.AttributeRpcStatusCode));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeRpcResponseStatusCode));
    }
}
