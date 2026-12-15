// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.ServiceModel.Channels;

namespace OpenTelemetry.Instrumentation.Wcf.Tests.Tools;

public class RequestChannelProbe : DispatchProxy
{
    private Func<Message>? onRequest;

    public static IRequestChannel Create(Func<Message> onRequest)
    {
        var channel = Create<IRequestChannel, RequestChannelProbe>();
        ((RequestChannelProbe)channel).onRequest = onRequest;
        return channel;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        return targetMethod?.Name switch
        {
            "get_RemoteAddress" => null,
            nameof(IRequestChannel.Request) => this.onRequest!(),
            _ => throw new NotImplementedException(),
        };
    }
}
