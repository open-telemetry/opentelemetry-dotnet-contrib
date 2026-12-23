// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Services.Heartbeat;
using OpenTelemetry.OpAmp.Client.Messages;
using OpenTelemetry.OpAmp.Client.Settings;
using OpenTelemetry.OpAmp.Client.Tests.DataGenerators;

namespace OpenTelemetry.OpAmp.Client.Tests;

public class FrameBuilderTests
{
    [Fact]
    public void FrameBuilder_InitializesCorrectly()
    {
        var frameBuilder = new FrameBuilder(new());

        var frame = frameBuilder
            .Build();

        Assert.NotNull(frame);
        Assert.NotEmpty(frame.InstanceUid);
        Assert.Equal(0UL, frame.SequenceNum);
    }

    [Fact]
    public void FrameBuilder_Sequence()
    {
        var frameBuilder = new FrameBuilder(new());

        var frame1 = frameBuilder
            .Build();

        var frame2 = frameBuilder
            .Build();

        var frame3 = frameBuilder
            .Build();

        Assert.Equal(0UL, frame1.SequenceNum);
        Assert.Equal(1UL, frame2.SequenceNum);
        Assert.Equal(2UL, frame3.SequenceNum);
    }

    [Fact]
    public void FrameBuilder_UsesCurrentCapabilities()
    {
        var settings = new OpAmpClientSettings();
        settings.Heartbeat.IsEnabled = false;
        var frameBuilder = new FrameBuilder(settings);

        var frame1 = frameBuilder.Build();

        settings.Heartbeat.IsEnabled = true;
        settings.RemoteConfiguration.AcceptsRemoteConfig = true;
        settings.RemoteConfiguration.ReportsRemoteConfigStatus = true;
        settings.EffectiveConfigurationReporting.EnableReporting = true;

        var frame2 = frameBuilder.Build();

        settings.Heartbeat.IsEnabled = false;
        settings.RemoteConfiguration.AcceptsRemoteConfig = false;
        settings.RemoteConfiguration.ReportsRemoteConfigStatus = false;
        settings.EffectiveConfigurationReporting.EnableReporting = false;

        var frame3 = frameBuilder.Build();

        var expectedCapabilities = AgentCapabilities.ReportsStatus
            | AgentCapabilities.ReportsHeartbeat
            | AgentCapabilities.ReportsHealth
            | AgentCapabilities.AcceptsRemoteConfig
            | AgentCapabilities.ReportsRemoteConfig
            | AgentCapabilities.ReportsEffectiveConfig;

        Assert.Equal((ulong)AgentCapabilities.ReportsStatus, frame1.Capabilities);
        Assert.Equal((ulong)expectedCapabilities, frame2.Capabilities);
        Assert.Equal((ulong)AgentCapabilities.ReportsStatus, frame3.Capabilities);
    }

    [Fact]
    public void FrameBuilder_InstanceUid_IsBigEndian()
    {
        var settings = new OpAmpClientSettings
        {
            InstanceUid = new Guid("01234567-89ab-cdef-0123-456789abcdef"),
        };
        var frameBuilder = new FrameBuilder(settings);

        var frame = frameBuilder.Build();

        byte[] expected =
        [
            0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef,
            0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef,
        ];
        Assert.Equal(expected, frame.InstanceUid.ToByteArray());
    }

    [Fact]
    public void AddEffectiveConfig_DuplicateFileName_ThrowsArgumentException()
    {
        var frameBuilder = new FrameBuilder(new());
        var files = new[]
        {
            new EffectiveConfigFile(Array.Empty<byte>(), string.Empty, "config.yaml"),
            new EffectiveConfigFile(Array.Empty<byte>(), string.Empty, "config.yaml"),
        };

        Assert.Throws<ArgumentException>(() =>
            ((IFrameBuilder)frameBuilder).AddEffectiveConfig(files));
    }

    [Fact]
    public void FrameBuilder_PopulateConnectionStatus_PopulatesMissingStatusAndPreservesExistingFields()
    {
        var settings = new OpAmpClientSettings();
        settings.Heartbeat.IsEnabled = true;
        settings.Identification.AddIdentifyingAttribute("service.name", "opamp-test");
        settings.Identification.AddNonIdentifyingAttribute("host.arch", "x64");

        var frameBuilder = new FrameBuilder(settings);
        var frame = frameBuilder.Build();

        var subComponent = new ComponentHealthStatus("receiver")
        {
            IsHealthy = true,
            StartTime = DateTimeOffset.FromUnixTimeMilliseconds(1_000),
            StatusTime = DateTimeOffset.FromUnixTimeMilliseconds(2_000),
        };
        var healthWithDetails = new HealthReport
        {
            IsHealthy = false,
            StartTime = 100,
            StatusTime = 200,
            Status = "Degraded",
            LastError = "Timeout",
        };
        healthWithDetails.Components.Add(subComponent);

        frameBuilder.PopulateConnectionStatus(frame, healthWithDetails);

        Assert.NotNull(frame.AgentDescription);
        Assert.Single(frame.AgentDescription.IdentifyingAttributes, a => a.Key == "service.name");
        Assert.Single(frame.AgentDescription.NonIdentifyingAttributes, a => a.Key == "host.arch");
        Assert.NotNull(frame.Health);
        Assert.False(frame.Health.Healthy);
        Assert.Equal("Degraded", frame.Health.Status);
        Assert.Equal("Timeout", frame.Health.LastError);
        Assert.True(frame.Health.ComponentHealthMap.ContainsKey("receiver"));

        // Existing AgentDescription and Health must not be overwritten when already populated.
        var existingDescription = frame.AgentDescription;
        var existingHealth = frame.Health;
        frameBuilder.PopulateConnectionStatus(frame, new HealthReport { IsHealthy = true });
        Assert.Same(existingDescription, frame.AgentDescription);
        Assert.Same(existingHealth, frame.Health);

        // Null health report leaves Health unset; HealthReport without Status/LastError leaves optional strings empty.
        var frameWithoutHealth = frameBuilder.Build();
        frameBuilder.PopulateConnectionStatus(frameWithoutHealth, healthReport: null);
        Assert.Null(frameWithoutHealth.Health);

        var minimalHealth = new HealthReport { IsHealthy = true, StartTime = 10, StatusTime = 20 };
        minimalHealth.Components.Add(new ComponentHealthStatus("exporter"));
        frameBuilder.PopulateConnectionStatus(frameWithoutHealth, minimalHealth);
        Assert.NotNull(frameWithoutHealth.Health);
        Assert.True(frameWithoutHealth.Health.ComponentHealthMap.ContainsKey("exporter"));
    }

    [Fact]
    public void FrameBuilder_BuildDisconnectFrame_UsesDefaultOrAssignedInstanceUidAndIncrementsSequence()
    {
        var settings = new OpAmpClientSettings
        {
            InstanceUid = new Guid("01234567-89ab-cdef-0123-456789abcdef"),
        };
        var frameBuilder = new FrameBuilder(settings);

        var defaultDisconnect = frameBuilder.BuildDisconnectFrame();
        Assert.Equal(0UL, defaultDisconnect.SequenceNum);
        Assert.NotNull(defaultDisconnect.AgentDisconnect);

        var overrideUid = ByteString.CopyFrom(new byte[16]);
        var overriddenDisconnect = frameBuilder.BuildDisconnectFrame(overrideUid);
        Assert.Equal(1UL, overriddenDisconnect.SequenceNum);
        Assert.Equal(overrideUid, overriddenDisconnect.InstanceUid);
        Assert.NotNull(overriddenDisconnect.AgentDisconnect);

        // Subsequent Build() must preserve strict monotonic SequenceNum ordering after standalone disconnect frames.
        var nextBuiltFrame = frameBuilder.Build();
        Assert.Equal(2UL, nextBuiltFrame.SequenceNum);
    }

    [Theory]
    [ClassData(typeof(FrameBuilderTestData))]
    internal void FrameBuilder_AddPartial(string testCaseName)
    {
        var (addMessage, propertyFetcher) = FrameBuilderTestData.GetTestCase(testCaseName);

        var frameBuilder = new FrameBuilder(new());
        addMessage(frameBuilder);

        var message = frameBuilder.Build();
        var property = propertyFetcher(message);

        Assert.NotNull(property);
    }
}
