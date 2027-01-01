// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal.Services.Heartbeat;
using OpenTelemetry.OpAmp.Client.Internal.Utils;
using OpenTelemetry.OpAmp.Client.Messages;
using OpenTelemetry.OpAmp.Client.Settings;

namespace OpenTelemetry.OpAmp.Client.Internal;

internal sealed class FrameBuilder : IFrameBuilder
{
    private readonly OpAmpClientSettings settings;

    private AgentToServer currentMessage;
    private ByteString instanceUid;
    private ulong sequenceNum;

    public FrameBuilder(OpAmpClientSettings settings)
    {
        this.settings = settings;
        this.instanceUid = ByteString.CopyFrom(this.settings.InstanceUid.ToBigEndianByteArray());
        this.currentMessage = this.NextBaseMessage();
    }

    IFrameBuilder IFrameBuilder.AddAgentDescription()
    {
        this.currentMessage.AgentDescription = this.CreateAgentDescription();

        return this;
    }

    IFrameBuilder IFrameBuilder.AddHealth(HealthReport health)
    {
        this.currentMessage.Health = CreateComponentHealth(health);

        return this;
    }

    IFrameBuilder IFrameBuilder.AddAgentDisconnect()
    {
        this.currentMessage.AgentDisconnect = new AgentDisconnect();

        return this;
    }

    IFrameBuilder IFrameBuilder.AddCustomCapabilities(IEnumerable<string> capabilities)
    {
        this.currentMessage.CustomCapabilities = new CustomCapabilities();
        this.currentMessage.CustomCapabilities.Capabilities.Add(capabilities);

        return this;
    }

    IFrameBuilder IFrameBuilder.AddCustomMessage(string capability, string type, ReadOnlyMemory<byte> data)
    {
        this.currentMessage.CustomMessage = new CustomMessage
        {
            Capability = capability,
            Type = type,
            Data = ByteString.CopyFrom(data.Span),
        };

        return this;
    }

    IFrameBuilder IFrameBuilder.AddEffectiveConfig(IEnumerable<EffectiveConfigFile> files)
    {
        var configMap = new AgentConfigMap();
        var fileMap = new Dictionary<string, global::OpAmp.Proto.V1.AgentConfigFile>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (fileMap.ContainsKey(file.FileName))
            {
                throw new ArgumentException($"Multiple config files share the same FileName '{file.FileName}'. FileNames must be unique.", nameof(files));
            }

            fileMap.Add(file.FileName, new global::OpAmp.Proto.V1.AgentConfigFile()
            {
                Body = ByteString.CopyFrom(file.Content.Span),
                ContentType = file.ContentType,
            });
        }

        configMap.ConfigMap.Add(fileMap);

        var effectiveConfig = new EffectiveConfig
        {
            ConfigMap = configMap,
        };

        this.currentMessage.EffectiveConfig = effectiveConfig;

        return this;
    }

    IFrameBuilder IFrameBuilder.AddRemoteConfigStatus(RemoteConfigStatusReport status)
    {
        this.currentMessage.RemoteConfigStatus = status.ToRemoteConfigStatus();

        return this;
    }

    public int CalculateSize() => this.currentMessage.CalculateSize();

    public AgentToServer Build()
    {
        // OpAMP requires capabilities in every AgentToServer message, even when unchanged.
        var message = this.currentMessage;
        message.Capabilities = (ulong)this.GetCapabilities();
        this.currentMessage = this.NextBaseMessage();

        return message;
    }

    public void PopulateConnectionStatus(AgentToServer message, HealthReport? healthReport)
    {
        message.Capabilities = (ulong)this.GetCapabilities();
        message.AgentDescription ??= this.CreateAgentDescription();

        if (healthReport is not null && message.Health is null)
        {
            message.Health = CreateComponentHealth(healthReport);
        }
    }

    public AgentToServer BuildDisconnectFrame(ByteString? overrideInstanceUid = null)
    {
        var disconnectSequenceNum = this.currentMessage.SequenceNum;
        this.currentMessage.SequenceNum = this.sequenceNum++;

        return new AgentToServer
        {
            InstanceUid = overrideInstanceUid ?? this.instanceUid,
            SequenceNum = disconnectSequenceNum,
            Capabilities = (ulong)this.GetCapabilities(),
            AgentDisconnect = new AgentDisconnect(),
        };
    }

    private static ComponentHealth CreateComponentHealth(HealthReport health)
    {
        var componentHealth = new ComponentHealth
        {
            Healthy = health.IsHealthy,
            StartTimeUnixNano = health.StartTime,
            StatusTimeUnixNano = health.StatusTime,
        };

        if (health.Status != null)
        {
            componentHealth.Status = health.Status;
        }

        if (health.LastError != null)
        {
            componentHealth.LastError = health.LastError;
        }

        foreach (var item in health.Components)
        {
            var component = new ComponentHealth
            {
                Healthy = item.IsHealthy,
                StartTimeUnixNano = (ulong)item.StartTime.ToUnixTimeMilliseconds() * 1_000_000,
                StatusTimeUnixNano = (ulong)item.StatusTime.ToUnixTimeMilliseconds() * 1_000_000,
            };

            if (health.Status != null)
            {
                component.Status = health.Status;
            }

            if (health.LastError != null)
            {
                component.LastError = health.LastError;
            }

            componentHealth.ComponentHealthMap[item.ComponentName] = component;
        }

        return componentHealth;
    }

    private AgentDescription CreateAgentDescription()
    {
        var resources = this.settings.Identification;
        var description = new AgentDescription();

        foreach (var resource in resources.IdentifyingResources)
        {
            description.IdentifyingAttributes.Add(new KeyValue
            {
                Key = resource.Key,
                Value = resource.Value.ToAnyValue(),
            });
        }

        foreach (var resource in resources.NonIdentifyingResources)
        {
            description.NonIdentifyingAttributes.Add(new KeyValue
            {
                Key = resource.Key,
                Value = resource.Value.ToAnyValue(),
            });
        }

        return description;
    }

    private AgentCapabilities GetCapabilities()
    {
        var capabilities = AgentCapabilities.ReportsStatus;

        if (this.settings.Heartbeat.IsEnabled)
        {
            capabilities |= AgentCapabilities.ReportsHeartbeat | AgentCapabilities.ReportsHealth;
        }

        if (this.settings.RemoteConfiguration.AcceptsRemoteConfig)
        {
            capabilities |= AgentCapabilities.AcceptsRemoteConfig;
        }

        if (this.settings.RemoteConfiguration.ReportsRemoteConfigStatus)
        {
            capabilities |= AgentCapabilities.ReportsRemoteConfig;
        }

        if (this.settings.EffectiveConfigurationReporting.EnableReporting)
        {
            capabilities |= AgentCapabilities.ReportsEffectiveConfig;
        }

        return capabilities;
    }

    private AgentToServer NextBaseMessage()
    {
        var message = new AgentToServer()
        {
            InstanceUid = this.instanceUid,
            SequenceNum = this.sequenceNum++,
        };

        return message;
    }
}
